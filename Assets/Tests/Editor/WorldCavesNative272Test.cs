using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Beatmap.Containers;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    // Beat Saber 1.44.1, World Caves Standard ExpertPlus, frame 26154 (20261205T213122200-beat272.35).
    public class WorldCavesNative272Test : TestBase
    {
        private static readonly PropertyInfo playbackSeconds = typeof(AudioTimeSyncController)
            .GetProperty(nameof(AudioTimeSyncController.CurrentSeconds));

        private bool previousAnimations;
        private bool previousChroma;
        private bool previousClockEnabled;
        private AudioTimeSyncController clock;
        private CameraManager cameras;
        private UIMode mode;
        private JSONNode native;
        private float capturedSeconds;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousChroma = Settings.Instance.EmulateChromaLite;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator DirectNotesAndAuthoredFakesMatchDuringPlaybackAndAfterPause()
        {
            yield return LoadCapturedFrame();
            var failures = new List<string>();
            CheckNotePositions("Playing", failures);

            TestUtils.PauseDeterministicPlayback(clock);
            clock.MoveToTimeInSeconds(capturedSeconds);
            yield return null;
            yield return null;
            AssertCapturedBeat(false);
            CheckNotePositions("Paused playing camera", failures);
            Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
        }

        [UnityTest]
        public IEnumerator PlayerPlatformFeetMatchNativeSpriteTint()
        {
            yield return LoadCapturedFrame();
            var feet = Object.FindObjectsByType<SpriteLightController>(FindObjectsSortMode.None)
                .Where(light => light.name == "Feet")
                .ToArray();
            Assert.That(feet.Length, Is.EqualTo(native["feet"]["count"].AsInt),
                "The capture contains the stock platform and every map-authored platform duplicate.");
            var rgba = native["feet"]["tint"];
            var expected = new Vector4(rgba[0].AsFloat, rgba[1].AsFloat, rgba[2].AsFloat, rgba[3].AsFloat);
            foreach (var light in feet)
            {
                Assert.That(light.Renderer, Is.Not.Null, "The feet light needs its exported sprite renderer.");
                Vector4 tint = light.Renderer.color;
                Assert.That(Vector4.Distance(tint, expected), Is.LessThan(0.003f),
                    $"{light.transform.parent.name} Feet tint {tint.ToString("F6")}, native {expected.ToString("F6")}, "
                    + $"light input {light.Color.ToString("F6")}, shader {light.Renderer.sharedMaterial.shader.name}.");
            }
        }

        private IEnumerator LoadCapturedFrame()
        {
            var path = PathUtils.Combine(Application.dataPath, "Tests", "Fixtures", "WorldCavesFrame272Fixture.json");
            var fixture = JSON.Parse(File.ReadAllText(path));
            native = fixture["native"];
            capturedSeconds = BitConverter.Int32BitsToSingle(native["secondsFloatBits"].AsInt);
            var difficulty = fixture["difficulty"];
            var customData = difficulty["customData"].AsObject;
            Settings.Instance.Animations = true;
            Settings.Instance.EmulateChromaLite = true;
            yield return TestUtils.ReloadMap(
                2,
                fixture["map"],
                beatsPerMinute: difficulty["beatsPerMinute"].AsFloat,
                environmentName: "TimbalandEnvironment",
                songLengthSeconds: 150,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = difficulty["jumpSpeed"].AsFloat,
                    NoteStartBeatOffset = difficulty["jumpOffset"].AsFloat,
                    CustomData = customData,
                    CustomRequirements = customData["_requirements"].AsArray.Children
                        .Select(requirement => requirement.Value).ToList()
                });
            TestUtils.CaptureCurrentMapAsSharedBaseline();

            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            cameras.SelectCamera(CameraType.Playing);
            mode.SetUIMode(UIModeType.Playing, false);

            // Start before both the platform's light gradient and the player/note track motion.
            clock.MoveToJsonTime(265.9f);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 265.9f);
            foreach (var beat in new[] { 266f, 266.08f, 267f, 268f, 269f, 270f, 271f, 272f })
            {
                TestUtils.AdvanceDeterministicPlaybackAtSongBpmTime(clock, beat);
                yield return null;
            }

            var delta = native["lastFrameSeconds"].AsFloat;
            for (var index = 8; index >= 0; index--)
            {
                playbackSeconds.SetValue(clock, capturedSeconds - index * delta);
                yield return null;
            }

            // Yield once more so LateUpdate publishes the pose for the just-written clock value.
            yield return null;
            AssertCapturedBeat(true);
        }

        private void AssertCapturedBeat(bool playing)
        {
            Assert.That(clock.IsPlaying, Is.EqualTo(playing));
            Assert.That(BitConverter.SingleToInt32Bits(clock.CurrentSeconds), Is.EqualTo(native["secondsFloatBits"].AsInt));
            Assert.That(BitConverter.SingleToInt32Bits(clock.CurrentJsonTime), Is.EqualTo(native["beatFloatBits"].AsInt));
        }

        private void CheckNotePositions(string state, List<string> failures)
        {
            var loaded = Object.FindAnyObjectByType<NoteGridContainer>().LoadedContainers.Values.OfType<NoteContainer>().ToArray();
            foreach (var expected in native["notes"].AsArray.Values)
            {
                var firstOffset = Vector(expected["firstOffset"]);
                var matches = loaded.Where(note => note.NoteData.JsonTime == expected["beat"].AsFloat
                    && note.NoteData.PosX == expected["x"].AsInt && note.NoteData.PosY == expected["y"].AsInt
                    && note.NoteData.Type == expected["color"].AsInt && note.NoteData.CutDirection == expected["cut"].AsInt
                    && note.NoteData.CustomFake == expected["fake"].AsBool
                    && Vector(note.NoteData.CustomData["_animation"]["_position"][0]) == firstOffset).ToArray();
                var identifier = $"{state}: note beat {expected["beat"]}, lane {expected["x"]}/{expected["y"]}, "
                    + $"color {expected["color"]}, fake {expected["fake"]}, first offset {firstOffset}";
                if (matches.Length != 1)
                {
                    failures.Add($"{identifier}: matched {matches.Length} live containers, expected 1.");
                    continue;
                }

                var actual = matches[0].Animator.LocalTarget.position;
                var position = Vector(expected["position"]);
                var error = Vector3.Distance(actual, position);
                if (error >= 0.02f)
                    failures.Add($"{identifier}: CM {actual.ToString("F5")}, native {position.ToString("F5")}, error {error:F5}m.");
            }
        }

        private static Vector3 Vector(JSONNode coordinates) => new(
            coordinates[0].AsFloat,
            coordinates[1].AsFloat,
            coordinates[2].AsFloat);

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            if (clock != null)
            {
                if (clock.IsPlaying)
                    TestUtils.PauseDeterministicPlayback(clock);

                clock.enabled = previousClockEnabled;
            }

            if (mode != null)
                mode.SetUIMode(UIModeType.Normal, false);

            if (cameras != null)
                cameras.SelectCamera(CameraType.Editing);

            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.EmulateChromaLite = previousChroma;
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
