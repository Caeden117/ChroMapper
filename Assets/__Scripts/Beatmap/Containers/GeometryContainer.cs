using Beatmap.Animations;
using Beatmap.Appearances;
using Beatmap.Base;
using Beatmap.Base.Customs;
using Beatmap.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Beatmap.Containers
{
    public class GeometryContainer : ObjectContainer
    {
        private static Mesh triangleMesh = null;

        public override BaseObject ObjectData
        {
            get => EnvironmentEnhancement;
            set => EnvironmentEnhancement = (BaseEnvironmentEnhancement)value;
        }

        public BeatmapRuntimeContext Context;

        public BaseEnvironmentEnhancement EnvironmentEnhancement;

        public ObjectAnimator MaterialAnimator;

        internal BaseMaterial MaterialDefinition;
        internal int MaterialUpdateVersion;

        // Transform and material tracks share this block, so either writer invalidates the other's cached state.
        internal override void UpdateMaterials()
        {
            MaterialUpdateVersion++;
            base.UpdateMaterials();
        }

        internal enum GeometryType
        {
            Sphere,
            Capsule,
            Cylinder,
            Cube,
            Plane,
            Quad,
            Triangle
        }

        internal sealed class RegexLookup
        {
            private readonly Dictionary<string, RegexMatches> patterns = new();

            internal RegexMatches GetOrCreate(string pattern)
            {
                if (patterns.TryGetValue(pattern, out var matches))
                    return matches;

                matches = new RegexMatches(pattern);
                patterns.Add(pattern, matches);
                return matches;
            }
        }

        internal sealed class RegexMatches
        {
            private readonly Regex regex;
            private readonly List<(ChromaIDMarker, ChromaIDMarker)> matches = new();
            private int evaluatedCount;

            internal RegexMatches(string pattern) => regex = new Regex(
                pattern,
                RegexOptions.CultureInvariant | RegexOptions.ECMAScript | RegexOptions.Compiled);

            internal List<(ChromaIDMarker, ChromaIDMarker)> Match(List<ChromaIDMarker> markers)
            {
                // Replay appends clones with final IDs, so only those new markers need testing.
                for (; evaluatedCount < markers.Count; evaluatedCount++)
                {
                    var marker = markers[evaluatedCount];
                    if (regex.IsMatch(marker.ChromaID))
                        matches.Add((marker, marker));
                }

                return matches;
            }
        }

        public override void UpdateGridPosition()
        {
        }

        public static GeometryContainer SpawnGeometry(
            BaseEnvironmentEnhancement eh,
            ref GameObject prefab,
            BeatmapRuntimeContext context,
            TracksManager tracksManager) =>
            SpawnGeometry(eh, ref prefab, context, tracksManager, null);

        internal static GeometryContainer SpawnGeometry(
            BaseEnvironmentEnhancement eh,
            ref GameObject prefab,
            BeatmapRuntimeContext context,
            TracksManager tracksManager,
            RegexLookup regexLookup)
        {
            RegexMatches lookupRegex = null;
            if (eh.Geometry == null && eh.LookupMethod == EnvironmentLookupMethod.Regex)
            {
                try
                {
                    lookupRegex = regexLookup != null
                        ? regexLookup.GetOrCreate(eh.ID)
                        : new RegexMatches(eh.ID);
                }
                catch (ArgumentException exception)
                {
                    Debug.LogError($"Error processing environment data for: ID [\"{eh.ID}\"] using method [Regex]. "
                        + $"{BeatmapLogContext.Describe(eh)}\n{exception.Message}");
                    return null;
                }
            }
            var container = Instantiate(prefab).GetComponent<GeometryContainer>();
            if (context.Descriptor != null)
                SceneManager.MoveGameObjectToScene(container.gameObject, context.Descriptor.gameObject.scene);
            container.Context = context;
            container.Animator.Context = context;
            container.Animator.TracksManager = tracksManager;

            // Material animation needs a separate ObjectAnimator because AttachToMaterial resets state used
            // by transform animation. Give it a child transform so position properties on a material track
            // cannot move the geometry itself or access a missing LocalTarget. Keep it disabled until a
            // material is attached.
            var materialAnimatorTarget = new GameObject("AnimationTarget");
            materialAnimatorTarget.layer = container.gameObject.layer;
            materialAnimatorTarget.transform.SetParent(container.transform, false);
            var materialAnimator = materialAnimatorTarget.AddComponent<ObjectAnimator>();
            materialAnimator.LocalTarget = materialAnimatorTarget.transform;
            materialAnimator.WorldTarget = materialAnimatorTarget.transform;
            materialAnimator.Context = context;
            materialAnimator.TracksManager = tracksManager;
            materialAnimator.enabled = false;
            container.MaterialAnimator = materialAnimator;

            container.EnvironmentEnhancement = eh;

            if (eh.Geometry != null)
            {
                // Continue with geometry generation if the Geometry object is defined
                if (!GeneratePrimitiveGeometry(container, eh, context))
                {
                    DestroyImmediate(container.gameObject);
                    return null;
                }

                // Primitive geometry is owned by this container, so its existing single-target animator remains valid.
                container.Animator.AttachToGeometry(eh);
            }
            else
            {
                // EnvironmentEnhancementWith*Track* regression tests require OEM hierarchies to remain intact; each
                // matched object receives a data-only track controller instead of sharing the container transform.
                GenerateEnvironmentEnhancement(container, eh, context, tracksManager, lookupRegex);
                container.Animator.enabled = false;
            }

            container.gameObject.SetActive(eh.Geometry == null || eh.Active == null || eh.Active.AsBool);
            container.UpdateCollisionGroups();

            return container;
        }

        private static bool GeneratePrimitiveGeometry(
            GeometryContainer container,
            BaseEnvironmentEnhancement eh,
            BeatmapRuntimeContext ctx)
        {
            if (!Enum.TryParse(eh.Geometry[eh.GeometryKeyType].Value, out GeometryType geometryType)
                || !Enum.IsDefined(typeof(GeometryType), geometryType))
            {
                Debug.LogError($"Invalid geometry type '{(string)eh.Geometry[eh.GeometryKeyType]}'! {BeatmapLogContext.Describe(eh)}");
                return false;
            }

            container.MaterialDefinition = GeometryAppearanceSO.ResolveMaterial(eh);
            var shader = GeometryAppearanceSO.ResolveShader(container.MaterialDefinition, eh);
            var primitiveType = geometryType == GeometryType.Triangle
                ? PrimitiveType.Quad
                : (PrimitiveType)geometryType;
            var shape = GameObject.CreatePrimitive(primitiveType);
            shape.transform.SetParent(container.transform);
            shape.layer = container.gameObject.layer;
            container.MpbController.Renderers = new() { shape.GetComponent<MeshRenderer>() };

            var collider = shape.GetComponent<Collider>();
            var collisionKey = Settings.Instance.MapVersion == 2
                ? "_collision"
                : "collision";
            var collision = eh.Geometry.GetValueOrDefault(collisionKey, null)?.AsBool ?? false;
            // Physical colliders shorten preview light beams. Selection uses the container's separate IntersectionCollider.
            if (!collision && collider != null)
            {
                DestroyImmediate(collider);
                collider = null;
            }

            if (geometryType == GeometryType.Triangle)
            {
                if (triangleMesh == null)
                    triangleMesh = CreateTriangleMesh();

                shape.GetComponent<MeshFilter>().sharedMesh = triangleMesh;
                if (collision && collider is MeshCollider meshCollider)
                    meshCollider.sharedMesh = triangleMesh;

            }

            // Editor picking and outlines use the visible mesh even when physical light collision is disabled.
            var mesh = shape.GetComponent<MeshFilter>().sharedMesh;
            container.SelectionMpbController.Renderers[0].GetComponent<MeshFilter>().sharedMesh = mesh;
            // Assign the mesh before OnEnable registers the selection collider.
            shape.SetActive(false);
            var selectionCollider = shape.AddComponent<IntersectionCollider>();
            selectionCollider.Mesh = mesh;
            container.Colliders.Add(selectionCollider);
            shape.SetActive(true);

            var descriptor = ctx.Descriptor;
            var explicitLight = eh.Components?.HasKey("ILightWithId") ?? false;
            // Chroma's light presets own their physical and fog light components even without a components payload.
            ParametricBloomFogLightController controller = null;
            if (GeometryAppearanceSO.IsLightType(shader) || explicitLight)
            {
                shape.SetActive(false);
                controller = shape.AddComponent<ParametricBloomFogLightController>();
                var light = shape.AddComponent<ParametricBoxLight>();
                light.UpdateTransform = false;
                light.Renderer = container.MpbController.Renderers[0];
                controller.BoxLight = light;

                var bf = shape.AddComponent<BloomFogObject>();
                controller.BloomFog = bf;

                // Native generated lights keep the unregistered ID -1 until ILightWithId supplies a group.
                controller.Type = eh.LightType ?? (explicitLight
                    ? 0
                    : -1);
                if (descriptor != null && controller.Type >= 0)
                    descriptor.Register(controller, eh.LightID);

                shape.SetActive(true);
            }

            if (eh.Components?.HasKey("TubeBloomPrePassLight") ?? false)
            {
                var ppLight = eh.Components["TubeBloomPrePassLight"];
                if (controller != null && ppLight["colorAlphaMultiplier"] != null)
                    controller.SetColorAlphaMultiplier(ppLight["colorAlphaMultiplier"]);

                if (controller != null && ppLight["bloomFogIntensityMultiplier"] != null)
                    controller.SetBloomFogIntensityMultiplier(ppLight["bloomFogIntensityMultiplier"]);

            }

            return true;
        }

        private static void GenerateEnvironmentEnhancement(
            GeometryContainer container,
            BaseEnvironmentEnhancement eh,
            BeatmapRuntimeContext ctx,
            TracksManager tracksManager,
            RegexMatches lookupRegex)
        {
            // Get descriptor of currently loaded environment
            var descriptor = ctx.Descriptor;

            // No environment? No enhancement.
            if (descriptor == null) return;

            // Use the ID / Lookup method to find our target marker
            var chromaIDMarkers = descriptor.ChromaIDMarkers;
            // Yes, all the matching IDs, don't ask me why
            var targetObjects = lookupRegex != null
                ? lookupRegex.Match(chromaIDMarkers)
                : chromaIDMarkers.Where(marker => FindMarker(marker, eh)).Select(x => (x, x)).ToList();

            // Mirror Chroma's lookup warning format so missing enhancements can be compared between the editor
            // and game.
            if (targetObjects.Count == 0)
            {
                Debug.LogWarning(
                    $"Environment enhancement ID [\"{eh.ID}\"] using method [{eh.LookupMethod:G}] found nothing. {BeatmapLogContext.Describe(eh)}");
            }

            if (eh.Duplicate != null)
            {
                // Cap the number of matched source objects before cloning each source's hierarchy.
                if (targetObjects.Count > 100)
                {
                    Debug.LogError(
                        $"Skipped environment duplication with {targetObjects.Count} source objects (limit 100). "
                        + BeatmapLogContext.Describe(eh));
                    return;
                }

                var newTargetObjects = new List<(ChromaIDMarker, ChromaIDMarker)>();
                var duplicates = eh.Duplicate.Value;
                foreach (var (original, _) in targetObjects)
                {
                    for (var i = 0; i < duplicates; i++)
                    {
                        // Instantiate the clone as a root so it can be moved into the original environment
                        // scene before parenting. Parenting during Instantiate can place it in the mapper
                        // scene, where it would survive an environment reload.
                        var duplicateObject = Instantiate(original.gameObject);
                        descriptor.EnhancementState?.AddClone(duplicateObject);
                        SceneManager.MoveGameObjectToScene(duplicateObject, original.gameObject.scene);
                        duplicateObject.transform.SetParent(original.transform.parent, true);
                        var duplicate = duplicateObject.GetComponent<ChromaIDMarker>();
                        var originalParentId = duplicate.ChromaID;
                        var nameStart = original.ChromaID.Length - original.name.Length;
                        var siblingIndexStart = original.ChromaID.LastIndexOf('[', nameStart - 1);
                        var parentId = original.ChromaID[..siblingIndexStart];
                        var siblingIndex = descriptor.AllocateCloneSiblingIndex(parentId);
                        duplicate.ChromaID = parentId + $"[{siblingIndex}]" + duplicate.name;
                        descriptor.CopyCloneChildCount(originalParentId, duplicate.ChromaID);
                        // GetComponentsInChildren includes the root marker, whose final ChromaID was assigned
                        // above. Rewrite only child IDs to avoid appending a second "(Clone)" to the root.
                        foreach (var childMarker in duplicateObject.GetComponentsInChildren<ChromaIDMarker>())
                        {
                            // Exported native object order describes the source hierarchy, not newly created clones.
                            childMarker.NativeTransformInstanceId = 0;
                            if (childMarker != duplicate)
                            {
                                var childId = childMarker.ChromaID.Replace(originalParentId, duplicate.ChromaID);
                                descriptor.CopyCloneChildCount(childMarker.ChromaID, childId);
                                childMarker.ChromaID = childId;
                            }

                            descriptor.ChromaIDMarkers.Add(childMarker);
                        }

                        newTargetObjects.Add((original, duplicate));
                    }
                }

                targetObjects = newTargetObjects;
            }

            // Apply fog overrides only when the matched objects contain the fog component. Its preview state
            // lives on the environment descriptor root.
            var ownsFog = targetObjects.Any(pair =>
                pair.Item2.transform == descriptor.transform
                || descriptor.transform.IsChildOf(pair.Item2.transform));
            if (!ownsFog && (eh.Components?.HasKey("BloomFogEnvironment") ?? false))
                Debug.LogWarning($"BloomFogEnvironment enhancement ID [{eh.ID}] matched no fog component. {BeatmapLogContext.Describe(eh)}");
            if (ownsFog && (eh.Components?.HasKey("BloomFogEnvironment") ?? false))
            {
                var bloomFog = eh.Components["BloomFogEnvironment"];
                if (bloomFog["attenuation"] != null) descriptor.BloomFogParams.Attenuation = bloomFog["attenuation"];
                if (bloomFog["offset"] != null) descriptor.BloomFogParams.Offset = bloomFog["offset"];
                if (bloomFog["startY"] != null) descriptor.BloomFogParams.StartY = bloomFog["startY"];
                if (bloomFog["height"] != null) descriptor.BloomFogParams.Height = bloomFog["height"];

                ctx.NotifyBloomFogParamsChanged();
            }

            // Cache the map-version decision once because every matched marker uses the same V2 unit conversion.
            var v2 = BeatSaberSongContainer.Instance.Map.MajorVersion == 2;
            var adjustScale = v2
                ? BeatmapConstant.LaneSize
                : 1f;
            // Apply enhancements to each target object (original or duplicates)
            foreach (var (original, target) in targetObjects)
            {
                if (eh.Active != null)
                {
                    target.gameObject.SetActive(eh.Active.AsBool);
                    // Scene builds skip lights under objects that start inactive; _active:true
                    // revives such branches (BTS's PillarPairs). Registering before the
                    // post-enhancement Reinitialize lets the event insert cover them. Only
                    // scene originals are swept: clones' lights are registered by the
                    // enhancement's own controller loop below.
                    if (eh.Active.AsBool && ReferenceEquals(target, original))
                        descriptor.RegisterUnregisteredLights(target.gameObject);
                }

                var boxLight = eh.Position != null || eh.LocalPosition != null || eh.Scale != null || eh.TrackNames.Count > 0
                    ? target.GetComponentInChildren<ParametricBoxLight>(true)
                    : null;
                if (boxLight != null)
                    boxLight.InitIfNeeded();

                // Chroma applies authored enhancement transforms before attaching a track and never reparents the
                // matched object, which preserves nested BigTrackLaneRing renderers in all four parity cases.
                if (eh.Scale != null) target.transform.localScale = eh.Scale.Value;
                if (eh.LocalPosition != null)
                    target.transform.localPosition = eh.LocalPosition.Value * adjustScale;
                else if (eh.Position != null) target.transform.position = eh.Position.Value * adjustScale;
                if (eh.LocalRotation != null)
                    target.transform.localRotation = Quaternion.Euler(eh.LocalRotation.Value);
                else if (eh.Rotation != null) target.transform.rotation = Quaternion.Euler(eh.Rotation.Value);

                // Capture the box mesh after applying the enhancement so later light refreshes preserve only
                // the position and scale overrides.
                if (boxLight != null)
                {
                    if (eh.Position != null || eh.LocalPosition != null)
                        boxLight.CaptureAuthoredPosition();
                    if (eh.Scale != null)
                        boxLight.CaptureAuthoredScale();
                }

                // A track with no transform property must be inert; a present property is applied directly to each
                // matched transform by its own animator, matching Chroma without flattening the OEM hierarchy.
                if (eh.TrackNames.Count > 0)
                {
                    var animator = tracksManager.CreateEnvironmentAnimator(container.gameObject, target.transform);
                    animator.Context = ctx;
                    animator.TracksManager = tracksManager;
                    animator.AttachToEnvironmentObject(
                        target.transform,
                        eh.TrackNames,
                        v2,
                        boxLight);
                    tracksManager.BindEnvironmentAnimatorHierarchy(target.transform);
                    if (target.transform == descriptor.transform
                        || descriptor.transform.IsChildOf(target.transform))
                    {
                        foreach (var name in eh.TrackNames)
                        {
                            tracksManager.BindFogComponentTarget(name);
                        }
                    }
                }

                if (eh.Duplicate != null) HandleDuplicateComponents(target.transform, target.transform);

                foreach (var controller in target.GetComponentsInChildren<LightController>(true))
                {
                    var customized = eh.LightType.HasValue || eh.LightID.HasValue;
                    if (eh.Duplicate != null || customized)
                    {
                        if (eh.Duplicate == null) descriptor.Unregister(controller);
                        if (controller.Kind == LightController.LightKind.Basic)
                            controller.Type = eh.LightType ?? controller.Type;

                        descriptor.Register(controller, eh.LightID);
                    }

                    if (eh.Components?.HasKey("TubeBloomPrePassLight") ?? false)
                    {
                        var ppLight = eh.Components["TubeBloomPrePassLight"];
                        if (controller is not ParametricBloomFogLightController pbflc) continue;
                        if (ppLight["colorAlphaMultiplier"] != null)
                            pbflc.SetColorAlphaMultiplier(ppLight["colorAlphaMultiplier"]);
                        if (ppLight["bloomFogIntensityMultiplier"] != null)
                            pbflc.SetBloomFogIntensityMultiplier(ppLight["bloomFogIntensityMultiplier"]);
                    }
                }

            }

            return;

            void HandleDuplicateComponents(Transform target, Transform duplicateRoot)
            {
                var targetComponents = target.GetComponents<MonoBehaviour>();

                for (var i = 0; i < targetComponents.Length; i++)
                {
                    var targetComponent = targetComponents[i];

                    switch (targetComponent)
                    {
                        case TrackLaneRing trackLaneRing:
                            if (trackLaneRing.ParentManager != null && !trackLaneRing.ParentManager.SpawnAsChildren)
                                trackLaneRing.ParentManager.Rings.Add(trackLaneRing);

                            break;

                        case DisableWhenMirrorIsEnabled mask:
                            mask.RestoreClonedActivation(duplicateRoot);
                            break;

                        case StateManager<BaseEvent> effect:
                            descriptor.BasicEventEffectManager.Register(effect.ID, effect);
                            break;
                    }
                }

                foreach (Transform newTarget in target)
                    HandleDuplicateComponents(newTarget, duplicateRoot);
            }
        }

        private static bool FindMarker(ChromaIDMarker marker, BaseEnvironmentEnhancement eh) =>
            eh.LookupMethod switch
            {
                EnvironmentLookupMethod.Exact => marker.ChromaID == eh.ID,
                EnvironmentLookupMethod.StartsWith => marker.ChromaID.StartsWith(eh.ID),
                EnvironmentLookupMethod.EndsWith => marker.ChromaID.EndsWith(eh.ID),
                EnvironmentLookupMethod.Contains => marker.ChromaID.Contains(eh.ID),
                _ => throw new ArgumentException($"Unknown lookup method {eh.LookupMethod}"),
            };

        /// <summary>
        /// https://answers.unity.com/questions/1594750/is-there-a-premade-triangle-asset.html
        /// </summary>
        private static Mesh CreateTriangleMesh()
        {
            Vector3[] vertices = { new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0f, 0.5f, 0) };
            Vector2[] uv = { new Vector3(0, 0), new Vector3(1, 0), new Vector3(0.5f, 1) };
            int[] triangles = { 0, 1, 2 };

            var mesh = new Mesh { vertices = vertices, uv = uv, triangles = triangles };
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            return mesh;
        }
    }
}
