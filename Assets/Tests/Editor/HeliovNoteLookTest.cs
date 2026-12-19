using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beatmap.Containers;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class HeliovNoteLookTest : TestBase
    {
        private bool previousAnimations;
        private bool previousClockEnabled;
        private float previousCameraOffset;
        private AudioTimeSyncController clock;
        private UIMode mode;
        private CameraManager cameras;
        private RenderedArrowProbe probe;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousCameraOffset = Settings.Instance.PlayerCameraOffsetZ;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator ApproachingUpArrowStaysUprightDuringScrubs() => CheckArrow(false);

        [UnityTest]
        public IEnumerator ApproachingUpArrowStaysUprightDuringPlayback() => CheckArrow(true);

        private IEnumerator CheckArrow(bool playback)
        {
            // Heliov (27ade), Expert+ Lawless: the b86 arrow and b86.062 dot share the animated player parent.
            yield return LoadHeliovPose(
                JSON.Parse(File.ReadAllText(PathUtils.Combine(
                    Application.dataPath,
                    "Tests",
                    "Fixtures",
                    "HeliovNoteLookFixture.json"))),
                playback,
                45);
            var grid = Object.FindAnyObjectByType<NoteGridContainer>();
            clock.MoveToJsonTime(82f);
            yield return null;
            yield return null;
            if (playback)
            {
                TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 82f);
            }
            var beats = playback
                ? new[] { 82.5f, 84f, 85.75f, 85.98f }
                : new[] { 82.5f, 84f, 85.75f, 85.98f, 82.5f, 85.75f };
            var failures = new List<string>();
            foreach (var beat in beats)
            {
                if (playback)
                {
                    TestUtils.AdvanceDeterministicPlaybackAtSongBpmTime(clock, beat);
                }
                else
                {
                    clock.MoveToJsonTime(beat);
                }
                yield return null;
                var note = grid.LoadedContainers.Values
                    .OfType<NoteContainer>()
                    .Single(n => n.NoteData.JsonTime == 86f);
                probe.Arrow = note.DirectionTarget;
                yield return null;
                var roll = probe.Roll;
                if (Mathf.Abs(roll) > 15f)
                {
                    failures.Add($"b{beat}: the up arrow rolled {roll:F1} degrees on screen.");
                }
            }
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        private IEnumerator LoadHeliovPose(JSONNode map, bool playback, int songLengthSeconds)
        {
            Settings.Instance.Animations = true;
            Settings.Instance.PlayerCameraOffsetZ = 0f;
            yield return TestUtils.ReloadMap(
                2,
                map,
                beatsPerMinute: 150f,
                songLengthSeconds: songLengthSeconds,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 14f,
                    NoteStartBeatOffset = -0.5f,
                    CustomRequirements = new List<string> { "Noodle Extensions" }
                });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(playback ? UIModeType.Playing : UIModeType.Preview, false);
            cameras.SelectCamera(CameraType.Playing);
            probe = new GameObject("Heliov rendered arrow probe").AddComponent<RenderedArrowProbe>();
            probe.Camera = cameras.PlayerCameraController.Camera;
        }

        // Heliov (27ade), Expert+ Lawless: the b294 pair shares the rapidly descending player parent.
        [UnityTest]
        public IEnumerator Beat294PairFacesTheCameraDuringPlayerTrackDrop()
        {
            yield return LoadHeliovPose(JSON.Parse(File.ReadAllText(PathUtils.Combine(
                Application.dataPath, "Tests", "Fixtures", "HeliovBeat294NoteLookFixture.json"))), true, 120);
            var grid = Object.FindAnyObjectByType<NoteGridContainer>();
            clock.MoveToJsonTime(293.4f);
            yield return null;
            yield return null;
            var firstHeight = probe.Camera.transform.position.y;
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 293.4f);
            yield return TestUtils.AdvanceDeterministicPlaybackAndSettle(clock, 293.75f);
            var currentHeight = probe.Camera.transform.position.y;
            Assert.That(
                firstHeight - currentHeight,
                Is.GreaterThan(30f),
                $"The test must exercise the authored player-track drop. "
                + $"clock.CurrentJsonTime={clock.CurrentJsonTime} firstHeight={firstHeight:F3} currentHeight={currentHeight:F3}");
            var failures = new List<string>();
            yield return CheckPairFacing(grid, failures, "playing b293.75");
            yield return TestUtils.AdvanceDeterministicPlaybackAndSettle(clock, 293.875f);
            yield return CheckPairFacing(grid, failures, "playing b293.875");
            TestUtils.PauseDeterministicPlayback(clock);
            clock.MoveToJsonTime(293.75f);
            yield return null;
            yield return CheckPairFacing(grid, failures, "paused reverse seek b293.75");
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        private IEnumerator CheckPairFacing(NoteGridContainer grid, List<string> failures, string sample)
        {
            var pair = grid.LoadedContainers.Values.OfType<NoteContainer>()
                .Where(note => note.NoteData.JsonTime == 294f).ToArray();
            Assert.That(pair, Has.Length.EqualTo(2));
            foreach (var note in pair)
            {
                probe.Arrow = note.DirectionTarget;
                yield return null;
                TestContext.WriteLine($"{sample}, lane {note.NoteData.PosX}: {probe.FacePitchError:F1} degrees.");
                if (Mathf.Abs(probe.FacePitchError) > 10f)
                {
                    failures.Add(
                        $"{sample}, lane {note.NoteData.PosX}: face pitch differs from the height-adjusted camera ray "
                        + $"by {probe.FacePitchError:F1} degrees.");
                }
            }
        }

        // Track.UpdateTime writes the jump turn before ObjectAnimator applies the look in LateUpdate.
        [DefaultExecutionOrder(1000)]
        private sealed class RenderedArrowProbe : MonoBehaviour
        {
            internal Transform Arrow;
            internal Camera Camera;
            internal float Roll;
            internal float FacePitchError;

            private void LateUpdate()
            {
                if (Arrow == null)
                    return;

                var face = Arrow.position - Arrow.forward * 0.25f;
                var bottom = Camera.WorldToScreenPoint(face + Arrow.up * 0.05f);
                var tip = Camera.WorldToScreenPoint(face - Arrow.up * 0.05f);
                var direction = tip - bottom;
                Roll = Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg;
                var cameraTransform = Camera.transform;
                var normal = cameraTransform.InverseTransformDirection(Arrow.forward);
                var ray = cameraTransform.InverseTransformDirection(Arrow.position - cameraTransform.position);
                // Native aims from a height interpolated 80% from the head toward the note.
                FacePitchError = Vector2.SignedAngle(new Vector2(ray.z, ray.y * 0.2f), new Vector2(normal.z, normal.y));
            }
        }

        [UnityTearDown]
        public IEnumerator RestoreMap()
        {
            if (probe != null)
                Object.DestroyImmediate(probe.gameObject);

            if (clock != null)
            {
                if (clock.IsPlaying)
                {
                    TestUtils.PauseDeterministicPlayback(clock);
                }
                clock.enabled = previousClockEnabled;
            }
            if (mode != null)
            {
                mode.SetUIMode(UIModeType.Normal, false);
            }
            if (cameras != null)
            {
                cameras.SelectCamera(CameraType.Editing);
            }
            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.PlayerCameraOffsetZ = previousCameraOffset;
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
