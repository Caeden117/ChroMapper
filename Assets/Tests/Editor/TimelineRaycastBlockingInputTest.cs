using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    public class TimelineRaycastBlockingInputTest : InputTestBase
    {
        private const float StartingJsonTime = 4f;
        private const float TargetJsonTime = 45f;
        private bool previousAnimations;
        private LightshowMode previousLightshowMode;
        private GameObject blockingCollider;
        private GameObject inputEventsRoot;
        private DefaultInputActions uiInput;
        private readonly List<EventSystem> disabledEventSystems = new();

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousLightshowMode = Object.FindAnyObjectByType<LightshowController>().Mode;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTearDown]
        public IEnumerator RestoreMapperUi()
        {
            TearDownScenePointerInput();
            TearDownVirtualInput();
            if (blockingCollider != null)
            {
                Object.DestroyImmediate(blockingCollider);
                blockingCollider = null;
                Physics.SyncTransforms();
            }

            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            if (atsc != null && atsc.IsPlaying)
                TestUtils.PauseDeterministicPlayback(atsc);

            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Normal, false);
            Object.FindAnyObjectByType<CameraManager>().SelectCamera(CameraType.Editing);
            Settings.Instance.Animations = previousAnimations;
            Object.FindAnyObjectByType<LightshowController>().Mode = previousLightshowMode;
            yield return TestUtils.ReloadMap(3, null);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }

        [UnityTest]
        public IEnumerator ColliderEnvironmentTranslationDoesNotBlockTimelineScrubbing()
        {
            Settings.Instance.Animations = true;
            Object.FindAnyObjectByType<LightshowController>().Mode = LightshowMode.Full;
            yield return TestUtils.ReloadMap(
                3,
                CreateColliderTranslationMap(),
                beatsPerMinute: 60f,
                environmentName: "ColliderEnvironment",
                songLengthSeconds: 60);
            TestUtils.CaptureCurrentMapAsSharedBaseline();

            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var cameras = Object.FindAnyObjectByType<CameraManager>();
            var timeline = Object.FindAnyObjectByType<SongTimelineController>();
            var slider = timeline.GetComponentInChildren<Slider>();
            var timelineCanvas = timeline.GetComponentInParent<Canvas>();
            var timelineGroup = timeline.GetComponentInParent<CanvasGroup>();
            Assert.That(slider, Is.Not.Null, "Song Timeline must contain its scrub slider.");
            Assert.That(timelineCanvas, Is.Not.Null, "Song Timeline must belong to a canvas.");
            Assert.That(
                timelineCanvas.worldCamera,
                Is.Not.Null,
                "Timeline Canvas must render through a screen-space camera.");
            Assert.That(timelineGroup, Is.Not.Null, "Song Timeline must have a visibility CanvasGroup.");
            var uiCamera = timelineCanvas.worldCamera;

            atsc.MoveToJsonTime(StartingJsonTime);
            Physics.SyncTransforms();
            yield return null;

            Canvas.ForceUpdateCanvases();
            var screenPoint = SliderScreenPoint(slider, uiCamera, 0.75f);
            var targetRay = uiCamera.ScreenPointToRay(screenPoint);
            var targetGraphicDistance = GraphicDistance(targetRay, slider.transform);
            var hasBlockingHit = Physics.Raycast(targetRay, out var blockingHit, 100f);
            var blockingHitDescription = hasBlockingHit
                ? blockingHit.collider.name
                    + $" path={HierarchyPath(blockingHit.collider.transform)}"
                    + $", hit.distance={blockingHit.distance:0.###}"
                : "no 3D collider hit";
            Assert.That(
                hasBlockingHit && blockingHit.distance <= targetGraphicDistance,
                Is.True,
                "The ColliderEnvironment repro must place a scene collider at or before the timeline graphic. "
                + $"{blockingHitDescription}, canvasGraphicDistance={targetGraphicDistance:0.###}.");
            yield return InitializeScenePointerInput();

            uiMode.SetUIMode(UIModeType.Normal, false);
            cameras.SelectCamera(CameraType.Editing);
            Canvas.ForceUpdateCanvases();
            var normalResults = RaycastUi(screenPoint);
            var normalBefore = atsc.CurrentJsonTime;
            yield return ClickAt(screenPoint);
            var normalAfter = atsc.CurrentJsonTime;

            atsc.MoveToJsonTime(StartingJsonTime);
            uiMode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(atsc, atsc.CurrentSongBpmTime);
            TestUtils.PauseDeterministicPlayback(atsc);
            yield return null;
            Canvas.ForceUpdateCanvases();
            var playingResults = RaycastUi(screenPoint);
            var pausedTimelineInteractable = timelineGroup.interactable && timelineGroup.blocksRaycasts;
            var playingBefore = atsc.CurrentJsonTime;
            yield return ClickAt(screenPoint);
            var playingAfter = atsc.CurrentJsonTime;

            Assert.That(
                RaycastHitsTimeline(normalResults, timeline),
                Is.True,
                "Normal-mode scrub-bar UI raycast did not hit Song Timeline. "
                + $"screenPoint={screenPoint}, UI hits: {DescribeResults(normalResults)}. "
                + $"3D blocking hit: {blockingHitDescription}, canvasGraphicDistance={targetGraphicDistance:0.###}.");
            Assert.That(
                pausedTimelineInteractable,
                Is.True,
                "Paused Playing mode must keep Song Timeline visible and interactable.");
            Assert.That(
                RaycastHitsTimeline(playingResults, timeline),
                Is.True,
                "Paused Playing-mode scrub-bar UI raycast did not hit Song Timeline. "
                + $"screenPoint={screenPoint}, UI hits: {DescribeResults(playingResults)}. "
                + $"3D blocking hit: {blockingHitDescription}, canvasGraphicDistance={targetGraphicDistance:0.###}.");
            Assert.That(
                Mathf.Abs(TargetJsonTime - normalAfter),
                Is.LessThan(Mathf.Abs(TargetJsonTime - normalBefore) - 10f),
                "A real Normal-mode scrub-bar click did not move the song cursor toward the clicked beat. "
                + $"before={normalBefore}, after={normalAfter}, target={TargetJsonTime}.");
            Assert.That(
                Mathf.Abs(TargetJsonTime - playingAfter),
                Is.LessThan(Mathf.Abs(TargetJsonTime - playingBefore) - 10f),
                "A real paused Playing-mode scrub-bar click did not move the song cursor toward the clicked beat. "
                + $"before={playingBefore}, after={playingAfter}, target={TargetJsonTime}.");
        }

        [UnityTest]
        public IEnumerator SceneCollidersDoNotBlockMapperHudCanvases()
        {
            blockingCollider = new GameObject("UI raycast blocking regression collider");
            blockingCollider.transform.position = new Vector3(0f, 0f, 0.65f);
            var collider = blockingCollider.AddComponent<BoxCollider>();
            collider.size = new Vector3(40f, 20f, 0.2f);
            Physics.SyncTransforms();
            yield return null;

            var blockingCanvases = new List<string>();
            var raycasters = Object.FindObjectsByType<GraphicRaycaster>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);
            foreach (var raycaster in raycasters)
            {
                var canvas = raycaster.GetComponentInParent<Canvas>();
                if (canvas == null || canvas.renderMode != RenderMode.ScreenSpaceCamera)
                    continue;

                if (raycaster.blockingObjects != GraphicRaycaster.BlockingObjects.None)
                    blockingCanvases.Add($"{canvas.name} ({raycaster.blockingObjects})");
            }

            Assert.That(
                blockingCanvases.Count,
                Is.Zero,
                "Screen-space-camera mapper HUD canvases must not be blocked by 3D scene colliders: "
                + string.Join(", ", blockingCanvases));

            var timeline = Object.FindAnyObjectByType<SongTimelineController>();
            var slider = timeline.GetComponentInChildren<Slider>();
            var timelineCanvas = timeline.GetComponentInParent<Canvas>();
            var screenPoint = SliderScreenPoint(slider, timelineCanvas.worldCamera, 0.5f);
            var results = RaycastUi(screenPoint);
            Assert.That(
                RaycastHitsTimeline(results, timeline),
                Is.True,
                "A scene collider between UI Camera and Timeline Canvas hid the scrub bar from UI raycasts. "
                + $"screenPoint={screenPoint}, UI hits: {DescribeResults(results)}.");
        }

        private static JSONNode CreateColliderTranslationMap() =>
            JSON.Parse(
                @"{
                    'version': '3.3.0',
                    'bpmEvents': [{ 'b': 0, 'm': 60 }],
                    'lightRotationEventBoxGroups': [{
                        'b': 2,
                        'g': 0,
                        'e': [
                            {
                                'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 0, 'r': 0, 'i': 0,
                                'l': [{ 'b': 0, 'r': 180, 'o': 0, 'e': -1, 'l': 0, 'p': 0 }]
                            },
                            {
                                'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 1, 'r': 0, 'i': 0,
                                'l': [{ 'b': 0, 'r': 0, 'o': 0, 'e': -1, 'l': 0, 'p': 0 }]
                            },
                            {
                                'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 2, 'r': 0, 'i': 0,
                                'l': [{ 'b': 0, 'r': 0, 'o': 0, 'e': -1, 'l': 0, 'p': 0 }]
                            }
                        ]
                    }],
                    'lightTranslationEventBoxGroups': [
                        {
                            'b': 2,
                            'g': 0,
                            'e': [
                                {
                                    'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                    'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 0, 'r': 0, 'i': 0,
                                    'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': 0 }]
                                },
                                {
                                    'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                    'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 1, 'r': 0, 'i': 0,
                                    'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': -1.65 }]
                                },
                                {
                                    'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                    'w': 0, 'd': 1, 's': 0.5, 't': 2, 'b': 1, 'a': 2, 'r': 0, 'i': 0,
                                    'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': -2.65 }]
                                }
                            ]
                        },
                        {
                            'b': 2,
                            'g': 1,
                            'e': [
                                {
                                    'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                    'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 0, 'r': 0, 'i': 0,
                                    'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': 0 }]
                                },
                                {
                                    'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                    'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 1, 'r': 0, 'i': 0,
                                    'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': -0.15 }]
                                },
                                {
                                    'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                    'w': 0, 'd': 1, 's': 0, 't': 1, 'b': 0, 'a': 2, 'r': 0, 'i': 0,
                                    'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': 0 }]
                                }
                            ]
                        },
                        {
                            'b': 2.75,
                            'g': 1,
                            'e': [{
                                'f': { 'f': 1, 'p': 1, 't': 0, 'r': 0, 'c': 0, 'n': 0, 's': 0, 'l': 0, 'd': 0 },
                                'w': 0.09, 'd': 2, 's': 0, 't': 1, 'b': 0, 'a': 1, 'r': 0, 'i': 0,
                                'l': [{ 'b': 0, 'p': 0, 'e': -1, 't': -0.3 }]
                            }]
                        }
                    ]
                }".Replace('\'', '"'));

        private IEnumerator InitializeScenePointerInput()
        {
            foreach (var events in Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None))
            {
                if (!events.enabled)
                    continue;

                disabledEventSystems.Add(events);
                events.enabled = false;
            }

            InitializeVirtualInput(includeKeyboard: false);
            inputEventsRoot = new GameObject("Timeline raycast input events");
            inputEventsRoot.SetActive(false);
            inputEventsRoot.AddComponent<EventSystem>();
            var module = inputEventsRoot.AddComponent<InputSystemUIInputModule>();
            uiInput = new DefaultInputActions();
            uiInput.asset.devices = new InputDevice[] { VirtualMouse };
            module.actionsAsset = uiInput.asset;
            module.point = InputActionReference.Create(uiInput.UI.Point);
            module.leftClick = InputActionReference.Create(uiInput.UI.Click);
            inputEventsRoot.SetActive(true);
            InputSystem.Update();
            Assert.That(
                module.point.action.controls.Any(control => control.device == VirtualMouse),
                Is.True,
                "The test UI Point action did not bind to the virtual mouse.");
            Assert.That(
                module.leftClick.action.controls.Any(control => control.device == VirtualMouse),
                Is.True,
                "The test UI Click action did not bind to the virtual mouse.");
            yield return null;
        }

        private void TearDownScenePointerInput()
        {
            if (inputEventsRoot != null)
            {
                if (EventSystem.current != null)
                    EventSystem.current.SetSelectedGameObject(null);

                Object.DestroyImmediate(inputEventsRoot);
                inputEventsRoot = null;
            }

            if (uiInput != null)
            {
                uiInput.Disable();
                Object.DestroyImmediate(uiInput.asset);
                uiInput = null;
            }

            foreach (var events in disabledEventSystems)
            {
                if (events != null)
                    events.enabled = true;
            }

            disabledEventSystems.Clear();
        }

        private IEnumerator ClickAt(Vector2 screenPoint)
        {
            SetVirtualControl(VirtualMouse.position, screenPoint, queueEventOnly: true);
            InputSystem.Update();
            yield return null;
            PressVirtualButton(VirtualMouse.leftButton, queueEventOnly: true);
            InputSystem.Update();
            yield return null;
            ReleaseVirtualButton(VirtualMouse.leftButton, queueEventOnly: true);
            InputSystem.Update();
            yield return null;
        }

        private static Vector2 SliderScreenPoint(Slider slider, Camera camera, float fraction)
        {
            var rect = slider.GetComponent<RectTransform>();
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            var lower = Vector3.Lerp(corners[0], corners[3], fraction);
            var upper = Vector3.Lerp(corners[1], corners[2], fraction);
            return RectTransformUtility.WorldToScreenPoint(camera, (lower + upper) * 0.5f);
        }

        private static List<RaycastResult> RaycastUi(Vector2 screenPoint)
        {
            Assert.That(EventSystem.current, Is.Not.Null, "The mapper scene must contain an active EventSystem.");
            var eventData = new PointerEventData(EventSystem.current) { position = screenPoint };
            var results = new List<RaycastResult>();
            EventSystem.current.RaycastAll(eventData, results);
            return results;
        }

        private static bool RaycastHitsTimeline(List<RaycastResult> results, SongTimelineController timeline) =>
            results.Any(
                result =>
                    result.gameObject != null
                    && result.gameObject.GetComponentInParent<SongTimelineController>() == timeline);

        private static float GraphicDistance(Ray ray, Transform transform)
        {
            var forward = transform.forward;
            return Vector3.Dot(forward, transform.position - ray.origin) / Vector3.Dot(forward, ray.direction);
        }

        private static string DescribeResults(List<RaycastResult> results)
        {
            if (results.Count == 0)
                return "none";

            return string.Join(
                "; ",
                results.Take(8).Select(
                    result =>
                        result.gameObject == null
                            ? "<null>"
                            : $"{result.gameObject.name} path={HierarchyPath(result.gameObject.transform)}, "
                                + $"module={(result.module == null ? "<null>" : result.module.GetType().Name)}, "
                                + $"distance={result.distance:0.###}"));
        }

        private static string HierarchyPath(Transform transform)
        {
            var path = transform.name;
            while (transform.parent != null)
            {
                transform = transform.parent;
                path = transform.name + "/" + path;
            }

            return path;
        }
    }
}
