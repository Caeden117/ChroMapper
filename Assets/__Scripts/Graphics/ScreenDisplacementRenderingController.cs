using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// After transparent rendering, copies the camera color into a temporary source and
// redraws obstacle cores and foreground sprites in their native sorting order.
public sealed class ScreenDisplacementRenderingController : MonoBehaviour
{
    private const int maxInstancedRenderers = 1023;
    private const CameraEvent displacementCameraEvent = CameraEvent.AfterForwardAlpha;

    private static readonly int grabTextureId = Shader.PropertyToID("_ScreenDisplacementGrabTexture");
    private static readonly int grabTextureTexelSizeId =
        Shader.PropertyToID("_ScreenDisplacementGrabTexture_TexelSize");
    [SerializeField, Range(0, 31)] private int displacementLayer = 31;
    [SerializeField] private BeatmapRuntimeContext context;

    private RendererSortData[] sortedRenderers = new RendererSortData[64];
    private int sortedRendererCount;
    private readonly Plane[] frustumPlanes = new Plane[6];

    private struct RendererSortData : System.IComparable<RendererSortData>
    {
        public ScreenDisplacementRenderer Component;
        public Material Material;
        public int SortingLayerId;
        public int SortingLayerValue;
        public int SortingOrder;
        public int RenderQueue;
        public float Depth;
        public bool MaterialEnableInstancing;

        public int CompareTo(RendererSortData other)
        {
            if (SortingLayerValue != other.SortingLayerValue)
                return SortingLayerValue < other.SortingLayerValue ? -1 : 1;
            if (SortingOrder != other.SortingOrder)
                return SortingOrder < other.SortingOrder ? -1 : 1;
            if (RenderQueue != other.RenderQueue)
                return RenderQueue < other.RenderQueue ? -1 : 1;
            return Depth < other.Depth ? -1 : Depth > other.Depth ? 1 : 0;
        }
    }
    private readonly Matrix4x4[] instanceMatrices = new Matrix4x4[maxInstancedRenderers];
    private readonly List<Vector4> instanceColors = new(maxInstancedRenderers);
    private readonly List<Vector4> instanceTintColors = new(maxInstancedRenderers);
    private readonly List<Vector4> instanceAddColors = new(maxInstancedRenderers);
    private readonly List<float> instanceCutouts = new(maxInstancedRenderers);
    private readonly List<Vector4> instanceCutoutTexOffsets = new(maxInstancedRenderers);
    private readonly List<Vector4> instanceUvScales = new(maxInstancedRenderers);
    private MaterialPropertyBlock sourcePropertyBlock;
    private MaterialPropertyBlock instancedPropertyBlock;

    private static readonly int colorId = Shader.PropertyToID("_Color");
    private static readonly int tintColorId = Shader.PropertyToID("_TintColor");
    private static readonly int addColorId = Shader.PropertyToID("_AddColor");
    private static readonly int cutoutId = Shader.PropertyToID("_Cutout");
    private static readonly int cutoutTexOffsetId = Shader.PropertyToID("_CutoutTexOffset");
    private static readonly int uvScaleId = Shader.PropertyToID("_UVScale");

    private Camera activeCamera;
    private CommandBuffer commandBuffer;
    private int previousDisplacementLayerMask;
    private bool active;
    private bool commandBufferAttached;
    private bool supportsInstancing;

    private void Awake() => supportsInstancing = SystemInfo.supportsInstancing;

    public void AssignToCamera(CameraController cameraController)
    {
        DetachCommandBuffer();
        activeCamera = cameraController == null ? null : cameraController.Camera;
        AttachCommandBuffer();
    }

    private void OnEnable()
    {
        context.OnDifficultyGraphicsChanged += RefreshDisplacement;
        Settings.NotifyBySettingName(nameof(Settings.ScreenDisplacement), UpdateScreenDisplacement);
        RefreshDisplacement();
    }

    private void OnDisable()
    {
        context.OnDifficultyGraphicsChanged -= RefreshDisplacement;
        Settings.StopNotifyingBySettingName(nameof(Settings.ScreenDisplacement), UpdateScreenDisplacement);
        Deactivate();
    }

    private void OnDestroy()
    {
        if (commandBuffer != null)
        {
            commandBuffer.Release();
            commandBuffer = null;
        }
    }

    private void Activate()
    {
        if (active)
            return;
        active = true;
        ScreenDisplacementRenderer.SetEnabled(true);
        Camera.onPreRender += OnCameraPreRender;
        AttachCommandBuffer();
    }

    private void Deactivate()
    {
        if (active)
        {
            active = false;
            Camera.onPreRender -= OnCameraPreRender;
        }
        DetachCommandBuffer();
        ScreenDisplacementRenderer.SetEnabled(false);
    }

    private void AttachCommandBuffer()
    {
        if (!active || activeCamera == null || commandBufferAttached) return;

        commandBuffer ??= new CommandBuffer { name = "ChroMapper Screen Displacement" };
        var layerBit = 1 << displacementLayer;
        // The command buffer becomes the sole draw path for the displacement layer.
        previousDisplacementLayerMask = activeCamera.cullingMask & layerBit;
        activeCamera.cullingMask &= ~layerBit;
        activeCamera.AddCommandBuffer(displacementCameraEvent, commandBuffer);
        commandBufferAttached = true;
    }

    private void DetachCommandBuffer()
    {
        if (!commandBufferAttached) return;

        if (activeCamera != null)
        {
            activeCamera.RemoveCommandBuffer(displacementCameraEvent, commandBuffer);
            var layerBit = 1 << displacementLayer;
            activeCamera.cullingMask =
                (activeCamera.cullingMask & ~layerBit) | previousDisplacementLayerMask;
        }

        commandBufferAttached = false;
        commandBuffer?.Clear();
        Shader.SetGlobalTexture(grabTextureId, null);
        Shader.SetGlobalVector(grabTextureTexelSizeId, Vector4.zero);
    }

    private void OnCameraPreRender(Camera renderingCamera)
    {
        if (renderingCamera != activeCamera || commandBuffer == null) return;

        commandBuffer.Clear();
        var requiresScreenCopy = CollectRenderers();
        if (sortedRendererCount == 0) return;

        var cameraTarget = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);

        // Foreground renderers are excluded from the copy and drawn after the obstacle cores.
        // A frame containing only those renderers needs no grab texture.
        if (requiresScreenCopy)
        {
            var grabDescriptor = GetGrabDescriptor();
            commandBuffer.GetTemporaryRT(grabTextureId, grabDescriptor, FilterMode.Bilinear);
            commandBuffer.Blit(cameraTarget, grabTextureId);
            commandBuffer.SetGlobalTexture(grabTextureId, grabTextureId);
            commandBuffer.SetGlobalVector(grabTextureTexelSizeId,
                new Vector4(1f / grabDescriptor.width, 1f / grabDescriptor.height,
                    grabDescriptor.width, grabDescriptor.height));
        }
        commandBuffer.SetRenderTarget(cameraTarget);

        DrawRenderers();
        System.Array.Clear(sortedRenderers, 0, sortedRendererCount);

        if (requiresScreenCopy)
        {
            commandBuffer.SetGlobalTexture(grabTextureId, Texture2D.blackTexture);
            commandBuffer.SetGlobalVector(grabTextureTexelSizeId, Vector4.zero);
            commandBuffer.ReleaseTemporaryRT(grabTextureId);
        }
    }

    private void DrawRenderers()
    {
        // A script reload can preserve this component without rerunning field initializers.
        // Recreate native-backed blocks at their use boundary.
        sourcePropertyBlock ??= new MaterialPropertyBlock();
        instancedPropertyBlock ??= new MaterialPropertyBlock();

        var instanceCount = 0;
        Mesh batchMesh = null;
        Material batchMaterial = null;
        var batchSortingLayer = 0;
        var batchSortingOrder = 0;
        var batchRenderQueue = 0;

        for (var i = 0; i < sortedRendererCount; i++)
        {
            ref readonly var entry = ref sortedRenderers[i];
            var renderer = entry.Component.TargetRenderer;
            var material = entry.Material;
            var canInstance = supportsInstancing
                && entry.MaterialEnableInstancing
                && entry.Component.RequiresScreenCopy
                && entry.Component.HasInstancingMesh;
            var mesh = canInstance ? entry.Component.InstancingMesh : null;
            if (mesh == null)
            {
                FlushInstancedBatch(ref instanceCount, ref batchMesh, ref batchMaterial);
                commandBuffer.DrawRenderer(renderer, material, 0, -1);
                continue;
            }

            var compatible = instanceCount == 0
                || (mesh == batchMesh
                    && material == batchMaterial
                    && entry.SortingLayerId == batchSortingLayer
                    && entry.SortingOrder == batchSortingOrder
                    && entry.RenderQueue == batchRenderQueue);
            if (!compatible)
            {
                FlushInstancedBatch(ref instanceCount, ref batchMesh, ref batchMaterial);
            }

            if (instanceCount == 0)
            {
                batchMesh = mesh;
                batchMaterial = material;
                batchSortingLayer = entry.SortingLayerId;
                batchSortingOrder = entry.SortingOrder;
                batchRenderQueue = entry.RenderQueue;
            }

            AddInstancedRenderer(entry.Component, material, instanceCount++);
            if (instanceCount == maxInstancedRenderers)
            {
                FlushInstancedBatch(ref instanceCount, ref batchMesh, ref batchMaterial);
            }
        }

        FlushInstancedBatch(ref instanceCount, ref batchMesh, ref batchMaterial);
    }

    private void AddInstancedRenderer(ScreenDisplacementRenderer component, Material material, int index)
    {
        if (index >= maxInstancedRenderers)
            throw new System.ArgumentOutOfRangeException(nameof(index));

        instanceMatrices[index] = component.CachedTransform.localToWorldMatrix;
        if (component.TryGetCachedInstanceProperties(
            material,
            colorId,
            tintColorId,
            addColorId,
            cutoutId,
            cutoutTexOffsetId,
            uvScaleId,
            out var color,
            out var tintColor,
            out var addColor,
            out var cutout,
            out var cutoutTexOffset,
            out var uvScale))
        {
            instanceColors.Add(color);
            instanceTintColors.Add(tintColor);
            instanceAddColors.Add(addColor);
            instanceCutouts.Add(cutout);
            instanceCutoutTexOffsets.Add(cutoutTexOffset);
            instanceUvScales.Add(uvScale);
            return;
        }

        var renderer = component.TargetRenderer;
        sourcePropertyBlock.Clear();
        renderer.GetPropertyBlock(sourcePropertyBlock);
        // Preserve the active-space RGB stored by SetColor when uploading raw vector arrays.
        instanceColors.Add(sourcePropertyBlock.HasProperty(colorId)
            ? sourcePropertyBlock.GetVector(colorId)
            : (Vector4)material.GetColor(colorId));
        instanceTintColors.Add(sourcePropertyBlock.HasProperty(tintColorId)
            ? sourcePropertyBlock.GetVector(tintColorId)
            : (Vector4)material.GetColor(tintColorId));
        instanceAddColors.Add(sourcePropertyBlock.HasProperty(addColorId)
            ? sourcePropertyBlock.GetVector(addColorId)
            : (Vector4)material.GetColor(addColorId));
        instanceCutouts.Add(sourcePropertyBlock.HasProperty(cutoutId)
            ? sourcePropertyBlock.GetFloat(cutoutId)
            : material.GetFloat(cutoutId));
        instanceCutoutTexOffsets.Add(sourcePropertyBlock.HasProperty(cutoutTexOffsetId)
            ? sourcePropertyBlock.GetVector(cutoutTexOffsetId)
            : material.GetVector(cutoutTexOffsetId));
        instanceUvScales.Add(sourcePropertyBlock.HasProperty(uvScaleId)
            ? sourcePropertyBlock.GetVector(uvScaleId)
            : material.GetVector(uvScaleId));
    }

    private void FlushInstancedBatch(
        ref int instanceCount, ref Mesh batchMesh, ref Material batchMaterial)
    {
        if (instanceCount == 0) return;
        if (instanceCount > maxInstancedRenderers)
            throw new System.InvalidOperationException("Screen displacement instance batch exceeds Unity's 1023 limit.");

        // The list overloads copy only this batch's values, not the backing capacity.
        instancedPropertyBlock.Clear();
        instancedPropertyBlock.SetVectorArray(colorId, instanceColors);
        instancedPropertyBlock.SetVectorArray(tintColorId, instanceTintColors);
        instancedPropertyBlock.SetVectorArray(addColorId, instanceAddColors);
        instancedPropertyBlock.SetFloatArray(cutoutId, instanceCutouts);
        instancedPropertyBlock.SetVectorArray(cutoutTexOffsetId, instanceCutoutTexOffsets);
        instancedPropertyBlock.SetVectorArray(uvScaleId, instanceUvScales);
        commandBuffer.DrawMeshInstanced(
            batchMesh, 0, batchMaterial, -1, instanceMatrices, instanceCount, instancedPropertyBlock);
        instanceColors.Clear();
        instanceTintColors.Clear();
        instanceAddColors.Clear();
        instanceCutouts.Clear();
        instanceCutoutTexOffsets.Clear();
        instanceUvScales.Clear();
        instanceCount = 0;
        batchMesh = null;
        batchMaterial = null;
    }

    private bool CollectRenderers()
    {
        var requiresScreenCopy = false;
        sortedRendererCount = 0;
        GeometryUtility.CalculateFrustumPlanes(activeCamera, frustumPlanes);
        var cameraTransform = activeCamera.transform;
        var cameraPosition = cameraTransform.position;
        var cameraForward = cameraTransform.forward;
        var activeRenderers = ScreenDisplacementRenderer.ActiveRenderers;
        for (var i = 0; i < activeRenderers.Count; i++)
        {
            var displacementRenderer = activeRenderers[i];
            if (!displacementRenderer.IsReadyForCollection)
                continue;

            var renderer = displacementRenderer.TargetRenderer;
            var bounds = renderer.bounds;
            // Command-buffer draws bypass Unity's renderer culling. Offscreen walls need no
            // property-block copies, sorting, or instance uploads for this camera.
            if (!GeometryUtility.TestPlanesAABB(frustumPlanes, bounds))
            {
                continue;
            }

            var material = renderer.sharedMaterial;
            displacementRenderer.SyncMaterialCache(material, out var renderQueue, out var enableInstancing);
            requiresScreenCopy |= displacementRenderer.RequiresScreenCopy;
            if (sortedRendererCount == sortedRenderers.Length)
            {
                System.Array.Resize(ref sortedRenderers, sortedRenderers.Length * 2);
            }

            sortedRenderers[sortedRendererCount++] = new RendererSortData
            {
                Component = displacementRenderer,
                Material = material,
                SortingLayerId = displacementRenderer.SortingLayerId,
                SortingLayerValue = displacementRenderer.SortingLayerValue,
                SortingOrder = displacementRenderer.SortingOrder,
                RenderQueue = renderQueue,
                Depth = Vector3.Dot(bounds.center - cameraPosition, cameraForward),
                MaterialEnableInstancing = enableInstancing
            };
        }

        System.Array.Sort(sortedRenderers, 0, sortedRendererCount);
        return requiresScreenCopy;
    }

    private void UpdateScreenDisplacement(object _) => RefreshDisplacement();

    private void RefreshDisplacement()
    {
        if (context.ScreenDisplacementEnabled && isActiveAndEnabled)
            Activate();
        else
            Deactivate();
    }

    private RenderTextureDescriptor GetGrabDescriptor()
    {
        var descriptor = GetCameraTargetDescriptor();
        descriptor.depthBufferBits = 0;
        descriptor.depthStencilFormat = GraphicsFormat.None;
        descriptor.msaaSamples = 1;
        descriptor.useDynamicScale = false;
        descriptor.useDynamicScaleExplicit = false;
        return descriptor;
    }

    private RenderTextureDescriptor GetCameraTargetDescriptor()
    {
        if (activeCamera.targetTexture != null)
        {
            var descriptor = activeCamera.targetTexture.descriptor;
            descriptor.width = Mathf.Max(activeCamera.scaledPixelWidth, 1);
            descriptor.height = Mathf.Max(activeCamera.scaledPixelHeight, 1);
            return descriptor;
        }

        return new RenderTextureDescriptor(
            Mathf.Max(activeCamera.scaledPixelWidth, 1),
            Mathf.Max(activeCamera.scaledPixelHeight, 1),
            activeCamera.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default,
            0)
        {
            sRGB = QualitySettings.activeColorSpace == ColorSpace.Linear
        };
    }

}
