using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Renderer))]
// Shares the native draw order between displacement cores and later foreground renderers.
public sealed class ScreenDisplacementRenderer : MonoBehaviour
{
    private const string displacementShaderName = "ChroMapper/Object/Obstacle Distortion";

    private static readonly List<ScreenDisplacementRenderer> renderers = new();
    private static bool displacementEnabled = true;
    private static Shader displacementShader;

    [SerializeField, Range(0, 31)] private int displacementLayer = 31;
    // Native foreground renderers sort after obstacle cores and depth-test against the core's finished surface.
    [SerializeField] private bool renderAfterDisplacement;

    private Renderer targetRenderer;
    private MeshFilter meshFilter;
    private Transform cachedTransform;
    private bool hasMeshFilter;
    private Mesh instancingMesh;
    private bool hasInstancingMesh;
    private int cachedSortingLayerId;
    private int cachedSortingLayerValue;
    private int cachedSortingOrder;
    private Material cachedMaterial;
    private int cachedRenderQueue;
    private bool cachedMaterialInstancing;
    private MaterialPropertyBlockController mpbController;
    private int cachedPropertyVersion = -1;
    private Vector4 cachedColor;
    private Vector4 cachedTintColor;
    private Vector4 cachedAddColor;
    private float cachedCutout;
    private Vector4 cachedCutoutTexOffset;
    private Vector4 cachedUvScale;
    private int originalLayer;
    private bool usesDisplacementLayer;
    private int registryIndex = -1;

    public Renderer TargetRenderer => targetRenderer;
    public MeshFilter MeshFilter => meshFilter;
    internal Transform CachedTransform => cachedTransform;
    internal bool UsesDisplacementLayer => usesDisplacementLayer;
    internal bool HasInstancingMesh => hasInstancingMesh;
    internal Mesh InstancingMesh => instancingMesh;
    internal int SortingLayerId => cachedSortingLayerId;
    internal int SortingLayerValue => cachedSortingLayerValue;
    internal int SortingOrder => cachedSortingOrder;
    internal bool RequiresScreenCopy => !renderAfterDisplacement;
    public bool IsReady =>
        displacementEnabled
        && usesDisplacementLayer
        && isActiveAndEnabled
        && targetRenderer != null
        && targetRenderer.enabled
        && !targetRenderer.forceRenderingOff;

    internal bool IsReadyForCollection =>
        usesDisplacementLayer
        && targetRenderer.enabled
        && !targetRenderer.forceRenderingOff;

    public static IReadOnlyList<ScreenDisplacementRenderer> Renderers => renderers;
    internal static List<ScreenDisplacementRenderer> ActiveRenderers => renderers;

    public static void SetEnabled(bool enabled)
    {
        if (displacementEnabled == enabled)
            return;

        displacementEnabled = enabled;
        foreach (var renderer in renderers)
        {
            if (renderer != null)
            {
                renderer.RefreshLayer();
            }
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRegistry()
    {
        foreach (var renderer in renderers)
        {
            renderer.registryIndex = -1;
        }
        renderers.Clear();
        displacementEnabled = true;
        displacementShader = Shader.Find(displacementShaderName);
    }

    private void Awake()
    {
        targetRenderer = GetComponent<Renderer>();
        cachedTransform = transform;
        if (targetRenderer is MeshRenderer)
        {
            meshFilter = GetComponent<MeshFilter>();
            hasMeshFilter = meshFilter != null;
        }
        originalLayer = gameObject.layer;
        RefreshMeshCache();
        RefreshSortingState();
    }

    private void OnEnable()
    {
        cachedPropertyVersion = -1;
        RefreshMeshCache();
        RefreshSortingState();
        registryIndex = renderers.Count;
        renderers.Add(this);
        RefreshLayer();
    }

    // Material owners notify shader switches so pooled walls need no per-frame material polling.
    public void RefreshMaterial()
    {
        RefreshSortingState();
        RefreshLayer();
    }

    // Environment importers mark native foreground renderers that must draw after the cores.
    public void ConfigureAfterDisplacement() => renderAfterDisplacement = true;

    private void OnDisable()
    {
        Unregister();
        RestoreLayer();
    }

    private void OnDestroy()
    {
        Unregister();
        RestoreLayer();
    }

    private void Unregister()
    {
        if (registryIndex < 0)
        {
            return;
        }

        // Wall pools enable and disable thousands of renderers. Drawing sorts its own copy,
        // so removing a renderer can swap in the last entry without shifting the registry.
        var lastIndex = renderers.Count - 1;
        var last = renderers[lastIndex];
        renderers[registryIndex] = last;
        last.registryIndex = registryIndex;
        renderers.RemoveAt(lastIndex);
        registryIndex = -1;
    }

    internal void BindPropertyBlockController(MaterialPropertyBlockController controller)
    {
        mpbController = controller;
        cachedPropertyVersion = -1;
    }

    internal void SyncMaterialCache(Material material, out int renderQueue, out bool enableInstancing)
    {
        if (!ReferenceEquals(material, cachedMaterial))
        {
            cachedMaterial = material;
            cachedRenderQueue = material != null ? material.renderQueue : 0;
            cachedMaterialInstancing = material != null && material.enableInstancing;
            cachedPropertyVersion = -1;
        }

        renderQueue = cachedRenderQueue;
        enableInstancing = cachedMaterialInstancing;
    }

    internal bool TryGetCachedInstanceProperties(
        Material material,
        int colorId,
        int tintColorId,
        int addColorId,
        int cutoutId,
        int cutoutTexOffsetId,
        int uvScaleId,
        out Vector4 color,
        out Vector4 tintColor,
        out Vector4 addColor,
        out float cutout,
        out Vector4 cutoutTexOffset,
        out Vector4 uvScale)
    {
        if (mpbController == null)
        {
            color = default;
            tintColor = default;
            addColor = default;
            cutout = 0f;
            cutoutTexOffset = default;
            uvScale = default;
            return false;
        }

        var version = mpbController.AppliedVersion;
        if (cachedPropertyVersion != version)
        {
            var block = mpbController.Mpb;
            cachedColor = block.HasProperty(colorId)
                ? block.GetVector(colorId)
                : (Vector4)material.GetColor(colorId);
            cachedTintColor = block.HasProperty(tintColorId)
                ? block.GetVector(tintColorId)
                : (Vector4)material.GetColor(tintColorId);
            cachedAddColor = block.HasProperty(addColorId)
                ? block.GetVector(addColorId)
                : (Vector4)material.GetColor(addColorId);
            cachedCutout = block.HasProperty(cutoutId)
                ? block.GetFloat(cutoutId)
                : material.GetFloat(cutoutId);
            cachedCutoutTexOffset = block.HasProperty(cutoutTexOffsetId)
                ? block.GetVector(cutoutTexOffsetId)
                : material.GetVector(cutoutTexOffsetId);
            cachedUvScale = block.HasProperty(uvScaleId)
                ? block.GetVector(uvScaleId)
                : material.GetVector(uvScaleId);
            cachedPropertyVersion = version;
        }

        color = cachedColor;
        tintColor = cachedTintColor;
        addColor = cachedAddColor;
        cutout = cachedCutout;
        cutoutTexOffset = cachedCutoutTexOffset;
        uvScale = cachedUvScale;
        return true;
    }

    private void RefreshMeshCache()
    {
        instancingMesh = hasMeshFilter ? meshFilter.sharedMesh : null;
        hasInstancingMesh = instancingMesh != null && instancingMesh.subMeshCount > 0;
    }

    private void RefreshSortingState()
    {
        cachedSortingLayerId = targetRenderer.sortingLayerID;
        cachedSortingLayerValue = SortingLayer.GetLayerValueFromID(cachedSortingLayerId);
        cachedSortingOrder = targetRenderer.sortingOrder;
    }

    private void RefreshLayer()
    {
        if (!displacementEnabled)
        {
            RestoreLayer();
            return;
        }

        var material = targetRenderer.sharedMaterial;
        var shouldUseDisplacementLayer =
            renderAfterDisplacement || (material != null && material.shader == displacementShader);
        if (shouldUseDisplacementLayer == usesDisplacementLayer)
        {
            return;
        }

        usesDisplacementLayer = shouldUseDisplacementLayer;
        gameObject.layer = usesDisplacementLayer ? displacementLayer : originalLayer;
    }

    private void RestoreLayer()
    {
        if (!usesDisplacementLayer)
        {
            return;
        }
        gameObject.layer = originalLayer;
        usesDisplacementLayer = false;
    }
}
