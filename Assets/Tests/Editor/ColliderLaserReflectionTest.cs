using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    public class ColliderLaserReflectionTest : BasicEventChunkingTestBase
    {
        private const string fixtureEnvironment = "ColliderEnvironment";
        private const float fixtureBpm = 126f;
        private const int fixtureSongLengthSeconds = 30;
        private const int innerLaserGroupLeft = 11;
        private const int innerLaserGroupRight = 12;
        private const int colliderGroupLeft = 21;
        private const int colliderGroupRight = 22;
        private const float targetJsonTime = 1.390f;
        private const float collisionTolerance = 0.02f;

        private GameObject helperObject;
        private DeterministicSecondsDriver driver;
        private ReflectionFrameObserver observer;
        private bool previousAnimations;
        private bool capturedAnimations;

        [UnityTest]
        public IEnumerator FirstActivationBounceLaserEnablesSpriteRendererOnInitialPlaythrough()
        {
            yield return ReloadColliderReflectionMap();
            var context = PrepareColliderContext();
            foreach (var laser in context.Lasers)
            {
                Assert.That(
                    laser.ParametricLightReflection[0].Light.gameObject.activeSelf,
                    Is.False,
                    $"initial state: {Describe(laser)} bounce light must start inactive.");
            }

            CreateObserver(context, false);
            driver = helperObject.AddComponent<DeterministicSecondsDriver>();
            driver.Atsc = context.Atsc;
            driver.SecondsPerFrame = 1f / 60f;

            var startSongBpmTime = (float)context.Map.JsonTimeToSongBpmTime(0f);
            var endSongBpmTime = (float)context.Map.JsonTimeToSongBpmTime(targetJsonTime);
            var endSeconds = context.Atsc.GetSecondsFromBeat(endSongBpmTime);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(context.Atsc, startSongBpmTime);
            context.Atsc.enabled = false;
            driver.Seconds = context.Atsc.CurrentSeconds;
            driver.TargetSeconds = endSeconds;
            driver.Running = true;

            var frames = 0;
            const int frameLimit = 300;
            while (driver.Running && frames < frameLimit)
            {
                frames++;
                yield return null;
            }

            driver.Running = false;
            context.Atsc.enabled = true;
            var previousGridMeasureSnapping = context.Atsc.GridMeasureSnapping;
            context.Atsc.GridMeasureSnapping = 1000;
            TestUtils.PauseDeterministicPlayback(context.Atsc);
            context.Atsc.GridMeasureSnapping = previousGridMeasureSnapping;
            Assert.That(
                frames,
                Is.LessThan(frameLimit),
                $"playback did not reach beat {targetJsonTime} within {frameLimit} frames.");
            yield return null;
            yield return null;

            Physics.SyncTransforms();
            var reflectiveHits = FindReflectiveHits(context.Lasers)
                .Where(hit => hit.Laser.MainParametricLight.Light.EnabledRenderers)
                .ToList();
            Assert.That(
                reflectiveHits.Count,
                Is.GreaterThanOrEqualTo(4),
                $"beat {targetJsonTime}: expected at least 4 enabled group-11/12 lasers to hit a reflective collider, "
                + $"found {reflectiveHits.Count}; actual beat {context.Atsc.CurrentJsonTime}.\n"
                + DescribeRaycastStates(context.Lasers));

            foreach (var reflectiveHit in reflectiveHits)
            {
                var laser = reflectiveHit.Laser;
                var bounce = laser.ParametricLightReflection[0];
                var label = $"beat {targetJsonTime}: {Describe(laser)}";
                Assert.That(bounce.Light.gameObject.activeSelf, Is.True, $"{label} bounce GameObject must activate.");
                Assert.That(bounce.Light.HasInitialized, Is.True, $"{label} bounce light must initialize.");
                Assert.That(bounce.Light.EnabledRenderers, Is.True, $"{label} bounce EnabledRenderers must be true.");
                Assert.That(
                    bounce.Light.SpriteLight.Renderer.enabled,
                    Is.True,
                    $"{label} bounce sprite renderer must be enabled.");
                Assert.That(
                    laser.MainParametricLight.Light.CollisionLength,
                    Is.EqualTo(reflectiveHit.Hit.distance).Within(collisionTolerance),
                    $"{label} main collision length must match the synced raycast distance "
                    + $"{reflectiveHit.Hit.distance.ToString("R", CultureInfo.InvariantCulture)}.");
            }
        }

        [UnityTest]
        public IEnumerator PausedScrubOntoMovingMirrorRefreshesReflectionAndHitPointSameFrame()
        {
            yield return ReloadColliderReflectionMap();
            var context = PrepareColliderContext();
            CreateObserver(context, false);
            yield return null;
            yield return null;

            Assert.That(context.Atsc.IsPlaying, Is.False, "paused scrub: playback must remain paused.");
            observer.CaptureSnapshots = true;
            observer.OneShot = true;
            context.Atsc.MoveToJsonTime(targetJsonTime);
            yield return null;

            Assert.That(
                observer.Frames.Count,
                Is.GreaterThan(0),
                "paused scrub: the selected camera did not render and capture the first post-scrub frame.");
            var frame = observer.Frames[0];

            Physics.SyncTransforms();
            var reflectiveHits = FindReflectiveHits(context.Lasers).ToList();
            Assert.That(
                reflectiveHits.Count,
                Is.GreaterThanOrEqualTo(4),
                $"paused scrub: expected at least 4 group-11/12 lasers to hit a reflective collider at beat "
                + $"{targetJsonTime}, found {reflectiveHits.Count}.\n{DescribeRaycastStates(context.Lasers)}");

            foreach (var reflectiveHit in reflectiveHits)
            {
                var laser = reflectiveHit.Laser;
                var snapshot = frame.Lasers.FirstOrDefault(candidate => candidate.Laser == laser);
                var label = $"paused scrub first frame: {Describe(laser)}";
                Assert.That(snapshot, Is.Not.Null, $"{label} missing from the post-render snapshot.");
                Assert.That(snapshot.MainUseCollision, Is.True, $"{label} main useCollision must be true.");
                Assert.That(
                    snapshot.MainCollisionLength,
                    Is.EqualTo(reflectiveHit.Hit.distance).Within(collisionTolerance),
                    $"{label} main collision length must match the synced raycast distance "
                    + $"{reflectiveHit.Hit.distance.ToString("R", CultureInfo.InvariantCulture)}.");
                Assert.That(snapshot.BounceActive, Is.True, $"{label} bounce GameObject must activate.");
                Assert.That(snapshot.BounceHasInitialized, Is.True, $"{label} bounce light must initialize.");
                Assert.That(
                    snapshot.BounceSpriteRendererEnabled,
                    Is.True,
                    $"{label} bounce sprite renderer must be enabled.");
                Assert.That(
                    snapshot.MainHitPointIntensity,
                    Is.GreaterThan(0f),
                    $"{label} hit point intensity must be positive.");
                Assert.That(
                    snapshot.MainHitPointAppliedAlpha,
                    Is.GreaterThan(0f),
                    $"{label} hit point applied alpha must be positive.");
            }
        }

        [UnityTest]
        public IEnumerator SpriteOnlyLightDisablesInitiallyEnabledRendererAtZeroAlpha()
        {
            yield return ReloadColliderReflectionMap();
            var context = PrepareColliderContext();
            CreateObserver(context, false);
            yield return null;
            yield return null;

            foreach (var laser in context.Lasers)
            {
                var main = laser.MainParametricLight.Light;
                var label = $"initial zero-alpha state: {Describe(laser)}";
                Assert.That(main.EnabledRenderers, Is.False, $"{label} EnabledRenderers must be false.");
                Assert.That(
                    main.SpriteLight.Renderer.enabled,
                    Is.False,
                    $"{label} sprite renderer must be disabled at zero alpha.");
            }
        }

        private static IEnumerator ReloadColliderReflectionMap() =>
            TestUtils.ReloadMap(
                3,
                BuildMinimalColliderReflectionMapJson(),
                MinimalEditorState(),
                fixtureBpm,
                fixtureEnvironment,
                fixtureSongLengthSeconds);

        private ColliderContext PrepareColliderContext()
        {
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var lightshow = Object.FindAnyObjectByType<LightshowController>();
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            var map = BeatSaberSongContainer.Instance.Map;
            Assert.That(atsc, Is.Not.Null, "AudioTimeSyncController missing.");
            Assert.That(lightshow, Is.Not.Null, "LightshowController missing.");
            Assert.That(uiMode, Is.Not.Null, "UIMode missing.");
            Assert.That(cameraManager, Is.Not.Null, "CameraManager missing.");
            Assert.That(map, Is.Not.Null, "map missing.");

            if (lightshow.Mode != LightshowMode.Full)
                lightshow.SetMode(LightshowMode.Full);

            if (!capturedAnimations)
            {
                previousAnimations = Settings.Instance.Animations;
                capturedAnimations = true;
            }

            Settings.Instance.Animations = true;
            InitializeVirtualInput(false);
            uiMode.SetUIMode(UIModeType.Playing, false);
            cameraManager.SelectCamera(CameraType.Playing);

            var lasers = FindInnerLaserReflections();
            Assert.That(
                lasers.Count,
                Is.EqualTo(20),
                $"expected the 20 group-{innerLaserGroupLeft}/group-{innerLaserGroupRight} LightReflection lasers "
                + $"in {fixtureEnvironment}, found {lasers.Count}.");
            foreach (var laser in lasers)
            {
                Assert.That(
                    laser.MainParametricLight.Light.SpriteLight,
                    Is.Not.Null,
                    $"{Describe(laser)} must use a sprite parametric light.");
                Assert.That(
                    laser.ParametricLightReflection.Length,
                    Is.GreaterThan(0),
                    $"{Describe(laser)} must have a reflection bounce light.");
                Assert.That(
                    laser.ParametricLightReflection[0].Light.SpriteLight,
                    Is.Not.Null,
                    $"{Describe(laser)} reflection must use a sprite parametric light.");
            }

            return new ColliderContext
            {
                Atsc = atsc,
                CameraManager = cameraManager,
                Map = map,
                Lasers = lasers
            };
        }

        private void CreateObserver(ColliderContext context, bool captureSnapshots)
        {
            helperObject = new GameObject("Collider laser reflection render observer");
            observer = helperObject.AddComponent<ReflectionFrameObserver>();
            observer.Atsc = context.Atsc;
            observer.CameraManager = context.CameraManager;
            observer.Lasers = context.Lasers;
            observer.Recording = true;
            observer.CaptureSnapshots = captureSnapshots;
        }

        internal static List<LightReflection> FindInnerLaserReflections() =>
            Object
                .FindObjectsByType<LightReflection>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(laser => laser.MainParametricLight != null
                    && laser.MainParametricLight.Light != null
                    && laser.MainParametricLight.Light.Kind == LightController.LightKind.Group
                    && (laser.MainParametricLight.Light.Type == innerLaserGroupLeft
                        || laser.MainParametricLight.Light.Type == innerLaserGroupRight))
                .OrderBy(laser => laser.MainParametricLight.Light.Type)
                .ThenBy(laser => laser.MainParametricLight.Light.ID)
                .ToList();

        private static List<ReflectiveHit> FindReflectiveHits(List<LightReflection> lasers)
        {
            var hits = new List<ReflectiveHit>();
            foreach (var laser in lasers)
            {
                var light = laser.MainParametricLight.Light;
                if (!Physics.Raycast(
                    new Ray(laser.transform.position, laser.transform.up),
                    out var hit,
                    light.Length,
                    laser.EnvironmentLayerMask))
                {
                    continue;
                }

                if (laser.Repository.TryGet(hit.collider, out var fx) && fx.Value > 0f)
                    hits.Add(new ReflectiveHit(laser, hit));
            }

            return hits;
        }

        private static string DescribeRaycastStates(List<LightReflection> lasers)
        {
            var descriptions = new List<string>();
            foreach (var laser in lasers)
            {
                var light = laser.MainParametricLight.Light;
                var ray = new Ray(laser.transform.position, laser.transform.up);
                var hitText = "no hit";
                if (Physics.Raycast(ray, out var hit, light.Length, laser.EnvironmentLayerMask))
                {
                    var hasFx = laser.Repository.TryGet(hit.collider, out var fx);
                    hitText = $"hit {hit.distance:R} {ChromaId(hit.collider.transform)} fx="
                        + $"{(hasFx ? fx.Value.ToString("R", CultureInfo.InvariantCulture) : "missing")}";
                }

                descriptions.Add(
                    $"type {light.Type} id {light.ID} enabled={light.EnabledRenderers} alpha={light.Color.a:R} "
                    + $"pos={ray.origin} up={ray.direction} len={light.Length:R} {hitText}");
            }

            var colliderDescriptions = Object
                .FindObjectsByType<ColliderFx>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(fx => fx.Collider != null && fx.transform.position.y > 50f)
                .OrderBy(fx => fx.transform.position.z)
                .Select(fx => $"collider pos={fx.transform.position} value={fx.Value:R} {ChromaId(fx.transform)}")
                .ToList();
            return string.Join("\n", descriptions) + "\ncolliders y>50:\n" + string.Join("\n", colliderDescriptions);
        }

        private static JSONNode BuildMinimalColliderReflectionMapJson()
        {
            var rotationGroups = new JSONArray();
            var translationGroups = new JSONArray();
            var colorGroups = new JSONArray();
            foreach (var group in new[] { colliderGroupLeft, colliderGroupRight })
            {
                translationGroups.Add(CreateBoxGroup(
                    0f,
                    group,
                    CreateTranslationBox(1, 0f, -10000f)));
                rotationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateRotationBox(0, 15f, 248.5f),
                    CreateRotationBox(1, -50f, 212.5f),
                    CreateRotationBox(2, 50f, 168f)));
                translationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateTranslationBox(
                        0,
                        0f,
                        2.615f,
                        CreateIndexFilter(2, 0, 1, chunks: 3, limit: 0.01f)),
                    CreateTranslationBox(
                        0,
                        -0.25f,
                        2.5f,
                        CreateIndexFilter(2, 0, 1)),
                    CreateTranslationBox(
                        1,
                        0f,
                        -0.095f,
                        CreateIndexFilter(2, 0, 1, reverse: 1, chunks: 1, limit: 0.01f)),
                    CreateTranslationBox(
                        1,
                        1.2f,
                        -1.07f,
                        CreateIndexFilter(2, 0, 1),
                        3),
                    CreateTranslationBox(
                        2,
                        4f,
                        -0.665f,
                        CreateIndexFilter(2, 0, 1))));
            }

            foreach (var group in new[] { 7, 8 })
            {
                rotationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateRotationBox(0, 0f, 0f),
                    CreateRotationBox(1, 0f, 180f),
                    CreateRotationBox(2, 0f, 0f)));
                translationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateTranslationBox(0, 0f, 0f),
                    CreateTranslationBox(1, 0f, 0f),
                    CreateTranslationBox(2, 0f, 0f)));
            }

            foreach (var group in new[] { 9, 10 })
            {
                translationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateTranslationBox(0, 0f, 0f),
                    CreateTranslationBox(1, 0f, -16.375f),
                    CreateTranslationBox(2, 0f, 0f)));
            }

            foreach (var group in new[] { innerLaserGroupLeft, innerLaserGroupRight })
            {
                colorGroups.Add(CreateBoxGroup(
                    0.5f,
                    group,
                    CreateColorBox(
                        0.5f,
                        false,
                        CreateColorEvent(0f, 1, 0.45f, 0),
                        CreateColorEvent(0.25f, 1, 0f, 1))));
                rotationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateRotationBox(0, 0f, 210f),
                    CreateRotationBox(1, 0f, 30f),
                    CreateRotationBox(2, -90f, 120f)));
                translationGroups.Add(CreateBoxGroup(
                    1f,
                    group,
                    CreateTranslationBox(
                        0,
                        0f,
                        -0.5f,
                        CreateIndexFilter(2, 0, 2)),
                    CreateTranslationBox(
                        0,
                        0f,
                        1f,
                        CreateIndexFilter(2, 1, 2)),
                    CreateTranslationBox(1, 0f, -14.9f),
                    CreateTranslationBox(2, 4f, -2f)));
                colorGroups.Add(CreateBoxGroup(
                    1.125f,
                    group,
                    CreateColorBox(
                        0.5f,
                        true,
                        CreateColorEvent(0f, 1, 0f, 1),
                        CreateColorEvent(0.125f, 1, 0.45f, 1),
                        CreateColorEvent(0.625f, 1, 0f, 1))));
            }

            var bpmEvents = new JSONArray();
            bpmEvents.Add(new JSONObject { ["b"] = 0f, ["m"] = fixtureBpm });
            return new JSONObject
            {
                ["version"] = "3.3.0",
                ["bpmEvents"] = bpmEvents,
                ["lightRotationEventBoxGroups"] = rotationGroups,
                ["lightTranslationEventBoxGroups"] = translationGroups,
                ["lightColorEventBoxGroups"] = colorGroups
            };
        }

        private static JSONObject CreateBoxGroup(float beat, int group, params JSONObject[] boxes)
        {
            var boxArray = new JSONArray();
            foreach (var box in boxes)
                boxArray.Add(box);
            return new JSONObject
            {
                ["b"] = beat,
                ["g"] = group,
                ["e"] = boxArray
            };
        }

        private static JSONObject CreateRotationBox(int axis, float distribution, float rotation) =>
            new()
            {
                ["f"] = CreateFilter(false),
                ["w"] = 0f,
                ["d"] = 1,
                ["s"] = distribution,
                ["t"] = 1,
                ["b"] = distribution != 0f ? 1 : 0,
                ["a"] = axis,
                ["r"] = 0,
                ["i"] = 0,
                ["l"] = SingleEvent(new JSONObject
                {
                    ["b"] = 0f,
                    ["r"] = rotation,
                    ["o"] = 0,
                    ["e"] = -1,
                    ["l"] = 0,
                    ["p"] = 0
                })
            };

        private static JSONObject CreateTranslationBox(
            int axis,
            float distribution,
            float translation,
            JSONObject filter = null,
            int boxEasing = 0) =>
            new()
            {
                ["f"] = filter ?? CreateFilter(false),
                ["w"] = 0f,
                ["d"] = 1,
                ["s"] = distribution,
                ["t"] = 1,
                ["b"] = distribution != 0f ? 1 : 0,
                ["a"] = axis,
                ["r"] = 0,
                ["i"] = boxEasing,
                ["l"] = SingleEvent(new JSONObject
                {
                    ["b"] = 0f,
                    ["p"] = 0,
                    ["e"] = -1,
                    ["t"] = translation
                })
            };

        private static JSONObject CreateColorBox(
            float duration,
            bool reverseFilter,
            params JSONObject[] events)
        {
            var eventArray = new JSONArray();
            foreach (var evt in events)
                eventArray.Add(evt);
            return new JSONObject
            {
                ["f"] = CreateFilter(reverseFilter),
                ["w"] = duration,
                ["d"] = 1,
                ["r"] = 0,
                ["t"] = 1,
                ["b"] = 0,
                ["i"] = 0,
                ["e"] = eventArray
            };
        }

        private static JSONObject CreateColorEvent(float beat, int color, float brightness, int transitionType) =>
            new()
            {
                ["b"] = beat,
                ["c"] = color,
                ["s"] = brightness,
                ["i"] = transitionType
            };

        private static JSONArray SingleEvent(JSONObject evt)
        {
            var events = new JSONArray();
            events.Add(evt);
            return events;
        }

        private static JSONObject CreateIndexFilter(
            int type,
            int param0,
            int param1,
            int reverse = 0,
            int chunks = 0,
            float limit = 0f) =>
            new()
            {
                ["f"] = type,
                ["p"] = param0,
                ["t"] = param1,
                ["r"] = reverse,
                ["c"] = 0,
                ["n"] = chunks,
                ["s"] = 0,
                ["l"] = limit,
                ["d"] = 0
            };

        private static JSONObject CreateFilter(bool reverse) =>
            new()
            {
                ["f"] = 1,
                ["p"] = 1,
                ["t"] = 0,
                ["r"] = reverse ? 1 : 0,
                ["c"] = 0,
                ["n"] = 0,
                ["s"] = 0,
                ["l"] = 0,
                ["d"] = 0
            };

        internal static JSONObject MinimalEditorState() =>
            new()
            {
                ["components"] = new JSONObject
                {
                    ["currentJsonTime"] = new JSONObject { ["value"] = 0f },
                },
            };

        internal static string HierarchyPath(Transform transform)
        {
            var names = new List<string>();
            for (var node = transform; node != null; node = node.parent)
                names.Add(node.name);

            names.Reverse();
            return string.Join("/", names);
        }

        internal static string ChromaId(Transform transform) =>
            transform.GetComponentInParent<ChromaIDMarker>() is { } marker
                ? marker.ChromaID
                : HierarchyPath(transform);

        internal static string Describe(LightReflection laser) =>
            $"type {laser.MainParametricLight.Light.Type} id {laser.MainParametricLight.Light.ID} {ChromaId(laser.transform)}";

        [UnityTearDown]
        public IEnumerator RestoreAfterColliderReflectionTest()
        {
            if (driver != null)
                driver.Running = false;

            if (observer != null)
                observer.Recording = false;

            if (helperObject != null)
            {
                Object.Destroy(helperObject);
                helperObject = null;
                driver = null;
                observer = null;
            }

            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            if (atsc != null)
            {
                atsc.enabled = true;
                if (atsc.IsPlaying)
                    atsc.CancelPlaying();
            }

            var uiMode = Object.FindAnyObjectByType<UIMode>();
            if (uiMode != null)
                uiMode.SetUIMode(UIModeType.Normal, false);

            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            if (cameraManager != null && cameraManager.SelectedCameraController != null)
                cameraManager.SelectCamera(CameraType.Editing);

            if (capturedAnimations)
            {
                Settings.Instance.Animations = previousAnimations;
                capturedAnimations = false;
            }

            TearDownVirtualInput();

            if (SceneManager.GetActiveScene().name.StartsWith("03"))
            {
                yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
                TestUtils.CaptureCurrentMapAsSharedBaseline();
            }
        }

        private sealed class ColliderContext
        {
            public AudioTimeSyncController Atsc;
            public CameraManager CameraManager;
            public Beatmap.Base.BaseDifficulty Map;
            public List<LightReflection> Lasers;
        }

        private sealed class ReflectiveHit
        {
            public readonly LightReflection Laser;
            public readonly RaycastHit Hit;

            public ReflectiveHit(LightReflection laser, RaycastHit hit)
            {
                Laser = laser;
                Hit = hit;
            }
        }

        [DefaultExecutionOrder(10000)]
        private class ReflectionFrameObserver : MonoBehaviour
        {
            private static MaterialPropertyBlock hitPointProperties;

            public AudioTimeSyncController Atsc;
            public CameraManager CameraManager;
            public List<LightReflection> Lasers = new();
            public readonly List<FrameSnapshot> Frames = new();
            public bool Recording;
            public bool CaptureSnapshots;
            public bool OneShot;

            public class LaserSnapshot
            {
                public LightReflection Laser;
                public string LaserId;
                public bool MainUseCollision;
                public float MainCollisionLength;
                public bool BounceActive;
                public bool BounceHasInitialized;
                public bool BounceSpriteRendererEnabled;
                public float MainHitPointIntensity;
                public float MainHitPointAppliedAlpha;
            }

            public class FrameSnapshot
            {
                public int Frame;
                public float JsonTime;
                public readonly List<LaserSnapshot> Lasers = new();
            }

            private void OnEnable() => Camera.onPostRender += HandleCameraPostRender;

            private void OnDisable() => Camera.onPostRender -= HandleCameraPostRender;

            private void LateUpdate()
            {
                if (!Recording || Lasers.Count == 0)
                    return;

                var camera = SelectedCamera();
                if (camera == null || !camera.isActiveAndEnabled)
                    return;

                camera.Render();
            }

            private Camera SelectedCamera()
            {
                var selectedCameraController = CameraManager != null
                    ? CameraManager.SelectedCameraController
                    : null;
                return selectedCameraController != null
                    ? selectedCameraController.Camera
                    : null;
            }

            private void HandleCameraPostRender(Camera cam)
            {
                if (!Recording || !CaptureSnapshots || Lasers.Count == 0 || cam != SelectedCamera())
                    return;

                var frame = new FrameSnapshot
                {
                    Frame = Time.frameCount,
                    JsonTime = Atsc.CurrentJsonTime,
                };
                foreach (var laser in Lasers)
                {
                    var main = laser.MainParametricLight;
                    var bounce = laser.ParametricLightReflection[0];
                    var snapshot = new LaserSnapshot
                    {
                        Laser = laser,
                        LaserId = Describe(laser),
                        MainUseCollision = main.Light.UseCollision,
                        MainCollisionLength = main.Light.CollisionLength,
                        BounceActive = bounce.Light.gameObject.activeSelf,
                        BounceHasInitialized = bounce.Light.HasInitialized,
                        BounceSpriteRendererEnabled = bounce.Light.SpriteLight != null
                            && bounce.Light.SpriteLight.Renderer != null
                            && bounce.Light.SpriteLight.Renderer.enabled,
                        MainHitPointIntensity = main.HitPointLightWithId != null
                            ? main.HitPointLightWithId.Intensity
                            : 0f,
                        MainHitPointAppliedAlpha = ReadHitPointAppliedAlpha(main)
                    };
                    frame.Lasers.Add(snapshot);
                }

                Frames.Add(frame);
                if (OneShot)
                    CaptureSnapshots = false;
            }

            private static float ReadHitPointAppliedAlpha(LightReflection.ParametricLightWithHitPoint light)
            {
                var setter = light.HitPointLightWithId != null
                    ? light.HitPointLightWithId.MpbColorSetter
                    : null;
                var renderer = setter != null && setter.Controller != null
                    ? setter.Controller.Renderers.FirstOrDefault(candidate => candidate != null)
                    : null;
                if (renderer == null)
                    return 0f;

                hitPointProperties ??= new MaterialPropertyBlock();
                hitPointProperties.Clear();
                renderer.GetPropertyBlock(hitPointProperties);
                return hitPointProperties.GetColor(setter.Property).a;
            }
        }
    }
}
