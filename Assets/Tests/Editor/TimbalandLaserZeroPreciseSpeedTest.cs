using System.Collections;
using System.Linq;
using Beatmap.Base;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class TimbalandLaserZeroPreciseSpeedTest : TestBase
    {
        private bool previousAnimations;
        private UIMode uiMode;
        private CameraManager cameraManager;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator PositiveValueWithZeroPreciseSpeedFansTimbalandLaserPairs()
        {
            var events = new JSONArray();
            events.Add(V2RotationEvent(1f, 12, 1, 0f));
            events.Add(V2RotationEvent(1f, 13, 1, 0f));
            events.Add(new JSONObject
            {
                ["_time"] = 2f,
                ["_type"] = 0,
                ["_value"] = 1,
                ["_customData"] = new JSONObject
                {
                    ["_color"] = JSON.Parse("[0.337, 0.118, 1, 0.266]"),
                    ["_lightID"] = JSON.Parse("[5, 6, 7, 8, 9, 10, 11, 12]")
                }
            });
            var data = new JSONObject
            {
                ["_version"] = "2.2.0",
                ["_notes"] = new JSONArray(),
                ["_obstacles"] = new JSONArray(),
                ["_events"] = events
            };

            yield return LoadTimbaland(2, data);
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var pairs = FindTimbalandPairs();
            var callbackFrame = TimeHelper.GetPreviewRenderIndex(atsc.GetSecondsFromBeat(1f));

            foreach (var beat in new[] { 3f, 5f })
            {
                yield return SeekToBeat(atsc, beat);
                for (var pairIndex = 0; pairIndex < pairs.Length; pairIndex++)
                {
                    var pair = pairs[pairIndex];
                    for (var sideIndex = 0; sideIndex < 2; sideIndex++)
                    {
                        var sign = sideIndex == 0 ? 1f : -1f;
                        var angle = sign * ((callbackFrame % 360)
                            + pair.transform.position.z * pair.ZPositionAngleOffsetScale);
                        AssertSideAngle(
                            pair,
                            pair.Transforms[sideIndex],
                            angle,
                            $"V2 zero preciseSpeed beat {beat} pair {pairIndex} side {sideIndex}");
                    }
                }

                var adjacentAngle = Quaternion.Angle(
                    pairs[2].Transforms[0].Transform.localRotation,
                    pairs[3].Transforms[0].Transform.localRotation);
                Assert.That(adjacentAngle, Is.GreaterThan(10f),
                    $"V2 zero preciseSpeed beat {beat} collapsed adjacent pair Z offsets.");
            }
        }

        [UnityTest]
        public IEnumerator PositiveValueWithV3ZeroAndNegativeSpeedMatchesChroma()
        {
            var events = new JSONArray();
            events.Add(V3RotationEvent(1f, 12, 1, new JSONObject { ["speed"] = 0f }));
            events.Add(V3RotationEvent(1f, 13, 1, new JSONObject
            {
                ["speed"] = -2f,
                ["direction"] = 1
            }));
            events.Add(V3RotationEvent(1.5f, 12, 1, new JSONObject
            {
                ["speed"] = 0f,
                ["lockRotation"] = true
            }));
            events.Add(V3RotationEvent(1.75f, 12, -1, null));
            events.Add(V3RotationEvent(2f, 12, 0, null));
            var data = new JSONObject
            {
                ["version"] = "3.2.0",
                ["colorNotes"] = new JSONArray(),
                ["obstacles"] = new JSONArray(),
                ["basicBeatmapEvents"] = events
            };

            yield return LoadTimbaland(3, data);
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var pairs = FindTimbalandPairs();
            var beat1CallbackSeconds = TimeHelper.GetPreviewCallbackSeconds(atsc.GetSecondsFromBeat(1f));
            var beat1CallbackFrame = TimeHelper.GetPreviewRenderIndex(atsc.GetSecondsFromBeat(1f));

            yield return SeekToBeat(atsc, 1.6f);
            AssertV3Rotations(
                pairs,
                atsc,
                1.6f,
                beat1CallbackSeconds,
                beat1CallbackFrame,
                false);

            yield return SeekToBeat(atsc, 1.85f);
            AssertV3Rotations(
                pairs,
                atsc,
                1.85f,
                beat1CallbackSeconds,
                beat1CallbackFrame,
                false);

            yield return SeekToBeat(atsc, 2.5f);
            AssertV3Rotations(
                pairs,
                atsc,
                2.5f,
                beat1CallbackSeconds,
                beat1CallbackFrame,
                true);
        }

        [UnityTest]
        public IEnumerator RingZoomBeforeRotationEventDeterminesTimbalandLaserZOffset()
        {
            var events = new JSONArray();
            events.Add(V2Event(0f, 9, 1));
            events.Add(V2Event(1f, 9, 1));
            events.Add(V2RotationEvent(2f, 12, 1, 0f));
            events.Add(V2RotationEvent(2f, 13, 1, 0f));
            var data = new JSONObject
            {
                ["_version"] = "2.2.0",
                ["_notes"] = new JSONArray(),
                ["_obstacles"] = new JSONArray(),
                ["_events"] = events
            };

            yield return LoadTimbaland(2, data);
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var pairs = FindTimbalandPairs();
            var initialZ = new float[pairs.Length];
            for (var pairIndex = 0; pairIndex < pairs.Length; pairIndex++)
            {
                initialZ[pairIndex] = 32f + 1.5f * pairIndex;
                Assert.That(pairs[pairIndex].transform.position.z,
                    Is.EqualTo(initialZ[pairIndex]).Within(0.001f),
                    $"Timbaland pair {pairIndex} does not start at its ring Z.");
            }

            var fixedDeltaTime = TrackLaneRingsRotationEffect.EmulatedFixedDeltaTime;
            var callbackSeconds = TimeHelper.GetPreviewCallbackSeconds(atsc.GetSecondsFromBeat(2f));
            var callbackFrame = TimeHelper.GetPreviewRenderIndex(atsc.GetSecondsFromBeat(2f));
            TrackLaneRingsRotationEffect.GetPreviewRenderState(
                callbackSeconds,
                fixedDeltaTime,
                out _,
                out var fixedFrame,
                out var interpolation);
            var beat1AssignmentFrame = TrackLaneRingsRotationEffect.GetFirstAssignmentFrame(
                atsc.GetSecondsFromBeat(1f),
                fixedDeltaTime);

            yield return SeekToBeat(atsc, 4f);
            var expectedZ = new float[pairs.Length];
            for (var pairIndex = 0; pairIndex < pairs.Length; pairIndex++)
            {
                expectedZ[pairIndex] = CalculateRingZ(
                    initialZ[pairIndex],
                    32f + 3f * pairIndex,
                    beat1AssignmentFrame,
                    fixedFrame,
                    interpolation);
            }

            AssertPairRotationsForZ(pairs, callbackFrame, expectedZ, "unedited ring zoom");

            var effectManager = Object.FindAnyObjectByType<BasicEventEffectManager>();
            Assert.That(effectManager, Is.Not.Null);
            var insertedEvent = new BaseEvent
            {
                JsonTime = 0.5f,
                songBpmTime = 0.5f,
                Type = 9,
                Value = 1
            };
            Assert.That(effectManager.InsertData(insertedEvent), Is.True);
            effectManager.Refresh();

            yield return SeekToBeat(atsc, 4f);
            var halfAssignmentFrame = TrackLaneRingsRotationEffect.GetFirstAssignmentFrame(
                atsc.GetSecondsFromBeat(0.5f),
                fixedDeltaTime);
            var editedBeat1AssignmentFrame = TrackLaneRingsRotationEffect.GetFirstAssignmentFrame(
                atsc.GetSecondsFromBeat(1f),
                fixedDeltaTime);
            for (var pairIndex = 0; pairIndex < pairs.Length; pairIndex++)
            {
                expectedZ[pairIndex] = CalculateTwoPhaseRingZ(
                    initialZ[pairIndex],
                    32f + 3f * pairIndex,
                    halfAssignmentFrame,
                    initialZ[pairIndex],
                    editedBeat1AssignmentFrame,
                    fixedFrame,
                    interpolation);
            }

            AssertPairRotationsForZ(pairs, callbackFrame, expectedZ, "edited ring zoom");
        }

        private IEnumerator LoadTimbaland(int version, JSONObject data)
        {
            Settings.Instance.Animations = true;
            yield return TestUtils.ReloadMap(
                version,
                data,
                beatsPerMinute: 180f,
                environmentName: "TimbalandEnvironment",
                songLengthSeconds: 10);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            uiMode = Object.FindAnyObjectByType<UIMode>();
            cameraManager = Object.FindAnyObjectByType<CameraManager>();
            uiMode.SetUIMode(UIModeType.Playing, false);
            cameraManager.SelectCamera(CameraType.Playing);
        }

        private static LightPairRotation[] FindTimbalandPairs()
        {
            var pairs = Object.FindObjectsByType<LightPairRotation>(FindObjectsSortMode.None)
                .Where(pair => pair.name.StartsWith("RotatingLasersPair"))
                .OrderBy(pair => pair.transform.position.z)
                .ToArray();
            Assert.That(pairs.Length, Is.EqualTo(10));
            return pairs;
        }

        private static IEnumerator SeekToBeat(AudioTimeSyncController atsc, float beat)
        {
            atsc.MoveToJsonTime(beat);
            yield return null;
            yield return null;
        }

        private static JSONObject V2Event(float time, int type, int value) =>
            new()
            {
                ["_time"] = time,
                ["_type"] = type,
                ["_value"] = value
            };

        private static float CalculateRingZ(
            float startZ,
            float targetZ,
            int assignmentFrame,
            int fixedFrame,
            float interpolation) =>
            CalculateTwoPhaseRingZ(
                startZ,
                targetZ,
                assignmentFrame,
                targetZ,
                int.MaxValue,
                fixedFrame,
                interpolation);

        private static float CalculateTwoPhaseRingZ(
            float startZ,
            float firstTargetZ,
            int firstAssignmentFrame,
            float secondTargetZ,
            int secondAssignmentFrame,
            int fixedFrame,
            float interpolation)
        {
            var previous = startZ;
            var current = startZ;
            for (var tickFrame = firstAssignmentFrame; tickFrame <= fixedFrame; tickFrame++)
            {
                previous = current;
                var targetZ = tickFrame < secondAssignmentFrame ? firstTargetZ : secondTargetZ;
                current = Mathf.Lerp(
                    current,
                    targetZ,
                    TrackLaneRingsRotationEffect.EmulatedFixedDeltaTime * 5f);
            }

            return previous + (current - previous) * interpolation;
        }

        private static void AssertPairRotationsForZ(
            LightPairRotation[] pairs,
            int callbackFrame,
            float[] expectedZ,
            string context)
        {
            for (var pairIndex = 0; pairIndex < pairs.Length; pairIndex++)
            {
                var pair = pairs[pairIndex];
                for (var sideIndex = 0; sideIndex < 2; sideIndex++)
                {
                    var sign = sideIndex == 0 ? 1f : -1f;
                    var angle = sign * ((callbackFrame % 360)
                        + expectedZ[pairIndex] * pair.ZPositionAngleOffsetScale);
                    AssertSideAngle(
                        pair,
                        pair.Transforms[sideIndex],
                        angle,
                        $"{context} pair {pairIndex} side {sideIndex} z {expectedZ[pairIndex]}");
                }
            }
        }

        private static JSONObject V2RotationEvent(float time, int type, int value, float preciseSpeed) =>
            new()
            {
                ["_time"] = time,
                ["_type"] = type,
                ["_value"] = value,
                ["_customData"] = new JSONObject { ["_preciseSpeed"] = preciseSpeed }
            };

        private static JSONObject V3RotationEvent(float beat, int type, int value, JSONObject customData)
        {
            var evt = new JSONObject
            {
                ["b"] = beat,
                ["et"] = type,
                ["i"] = value,
                ["f"] = 1f
            };
            if (customData != null)
                evt["customData"] = customData;

            return evt;
        }

        private static void AssertV3Rotations(
            LightPairRotation[] pairs,
            AudioTimeSyncController atsc,
            float beat,
            float beat1CallbackSeconds,
            int beat1CallbackFrame,
            bool leftReset)
        {
            var currentSeconds = atsc.GetSecondsFromBeat(beat);
            for (var pairIndex = 0; pairIndex < pairs.Length; pairIndex++)
            {
                var pair = pairs[pairIndex];
                var beat1Offset = (beat1CallbackFrame % 360)
                    + pair.transform.position.z * pair.ZPositionAngleOffsetScale;
                AssertSideAngle(
                    pair,
                    pair.Transforms[0],
                    leftReset ? 0f : beat1Offset,
                    $"V3 speed zero left beat {beat} pair {pairIndex}");
                var rightAngle = -beat1Offset + (currentSeconds - beat1CallbackSeconds) * 40f;
                AssertSideAngle(
                    pair,
                    pair.Transforms[1],
                    rightAngle,
                    $"V3 negative speed right beat {beat} pair {pairIndex}");
            }
        }

        private static void AssertSideAngle(
            LightPairRotation pair,
            LightPairRotation.TransformContainer side,
            float angle,
            string message)
        {
            var expected = side.Start * Quaternion.Euler(pair.RotationVector * angle);
            var error = Quaternion.Angle(side.Transform.localRotation, expected);
            Assert.That(error, Is.LessThan(0.1f),
                $"{message}: expected angle {angle}, actual error {error}.");
        }

        [UnityTearDown]
        public IEnumerator RestorePreview()
        {
            if (uiMode != null)
                uiMode.SetUIMode(UIModeType.Normal, false);

            if (cameraManager != null)
                cameraManager.SelectCamera(CameraType.Editing);

            Settings.Instance.Animations = previousAnimations;
            yield break;
        }

        [UnityOneTimeTearDown]
        public IEnumerator RestoreSharedMap()
        {
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
        }
    }
}
