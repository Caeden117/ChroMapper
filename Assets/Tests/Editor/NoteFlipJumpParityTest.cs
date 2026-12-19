using System.Collections;
using System.Collections.Generic;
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
    public class NoteFlipJumpParityTest : TestBase
    {
        private bool previousAnimations;
        private bool previousClockEnabled;
        private AudioTimeSyncController clock;
        private UIMode mode;
        private CameraManager cameras;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            yield break;
        }

        protected override void CleanupTestObjects() { }

        [UnityTest]
        public IEnumerator V2CustomFlipAnimatesHorizontalAndVerticalArcAtPeak()
        {
            yield return LoadFixture(
                2,
                CreateV2Map(),
                100,
                new List<string> { "Chroma", "Noodle Extensions" });

            yield return Seek(183.5f);
            var lower = Find(185f, 3, 1);
            Assert.That(
                lower.JumpStartX,
                Is.EqualTo((2.25f + 0.5f) * BeatmapConstant.LaneSize).Within(0.0001f),
                "V2 flip[0] must override the jump's horizontal start lane.");
            Assert.That(
                lower.JumpYAvoidance,
                Is.EqualTo(1.5f * 0.45f).Within(0.0001f),
                "V2 flip[1] must override the jump's vertical avoidance side.");
            Assert.That(
                lower.Animator.LocalTarget.position.x,
                Is.EqualTo(Mathf.LerpUnclamped(1.65f, 0.9f, 0.5f)).Within(0.002f));
            Assert.That(
                lower.Animator.LocalTarget.position.y,
                Is.EqualTo(0.25f + (0.525f * 1f + 0.858333f - 0.25f) * 0.4375f + 0.675f).Within(0.002f));

            var upper = Find(185f, 3, 2);
            Assert.That(upper.JumpStartX, Is.EqualTo(1.65f).Within(0.0001f));
            Assert.That(upper.JumpYAvoidance, Is.EqualTo(2f * 0.45f).Within(0.0001f));
            Assert.That(
                upper.Animator.LocalTarget.position.y,
                Is.EqualTo(0.85f + (0.525f * 2f + 0.858333f - 0.85f) * 0.4375f + 0.9f).Within(0.002f));

            yield return Seek(183f);
            var early = Find(184.5f, 0, 1);
            Assert.That(early.JumpStartX, Is.EqualTo((-3.25f + 0.5f) * BeatmapConstant.LaneSize).Within(0.0001f));
            Assert.That(early.JumpYAvoidance, Is.EqualTo(-1f * 0.15f).Within(0.0001f));
            Assert.That(
                early.Animator.LocalTarget.position.x,
                Is.EqualTo(Mathf.LerpUnclamped(-1.65f, -0.9f, 0.5f)).Within(0.002f));
            Assert.That(
                early.Animator.LocalTarget.position.y,
                Is.EqualTo(0.25f + (0.525f * 1f + 0.858333f - 0.25f) * 0.4375f - 0.15f).Within(0.002f));

            yield return Seek(184f);
            Assert.That(
                Find(185f, 3, 1).Animator.LocalTarget.position.x,
                Is.EqualTo(0.9f).Within(0.002f),
                "The flip must finish on the authored lane after its first quarter.");
        }

        [UnityTest]
        public IEnumerator V3CustomFlipPartialOverrideAndBombSemanticsMatchNoodle()
        {
            yield return LoadFixture(
                3,
                CreateV3Map(),
                60,
                new List<string> { "Noodle Extensions" });

            yield return Seek(8.5f);
            var color = Find(10f, 3, 1);
            Assert.That(color.JumpStartX, Is.EqualTo(1.65f).Within(0.0001f));
            Assert.That(color.JumpEndX, Is.EqualTo(0.9f).Within(0.0001f));
            Assert.That(color.JumpYAvoidance, Is.EqualTo(0.675f).Within(0.0001f));
            Assert.That(color.Animator.LocalTarget.position.x, Is.EqualTo(1.275f).Within(0.002f));
            Assert.That(
                color.Animator.LocalTarget.position.y,
                Is.EqualTo(0.25f + (0.525f * 1f + 0.858333f - 0.25f) * 0.4375f + 0.675f).Within(0.002f));

            var bomb = Find(10f, 1, 0);
            Assert.That(
                bomb.JumpStartX,
                Is.EqualTo(-0.3f).Within(0.0001f),
                "Noodle ignores flip[0] for bombs.");
            Assert.That(bomb.JumpEndX, Is.EqualTo(-0.3f).Within(0.0001f));
            Assert.That(
                bomb.JumpYAvoidance,
                Is.EqualTo(0.675f).Within(0.0001f),
                "Noodle still applies flip[1] to bombs.");
            Assert.That(bomb.Animator.LocalTarget.position.x, Is.EqualTo(-0.3f).Within(0.002f));
            Assert.That(
                bomb.Animator.LocalTarget.position.y,
                Is.EqualTo(0.25f + (0.858333f - 0.25f) * 0.4375f + 0.675f).Within(0.002f));

            yield return Seek(9.5f);
            var red = Find(11f, 3, 0);
            Assert.That(
                red.JumpStartX,
                Is.EqualTo(1.5f).Within(0.0001f),
                "A partial flip must override only its supplied horizontal component.");
            Assert.That(
                red.JumpYAvoidance,
                Is.EqualTo(0.45f).Within(0.0001f),
                "A partial flip must preserve the natural crossed-pair vertical side.");

            var blue = Find(11f, 0, 0);
            Assert.That(
                blue.JumpStartX,
                Is.EqualTo(0.9f).Within(0.0001f),
                "A null horizontal component must preserve the natural crossed-pair start lane.");
            Assert.That(
                blue.JumpYAvoidance,
                Is.EqualTo(0.9f).Within(0.0001f),
                "A partial flip must override only its supplied vertical component.");
        }

        private IEnumerator LoadFixture(
            int version,
            JSONNode map,
            int songLengthSeconds,
            List<string> customRequirements)
        {
            Settings.Instance.Animations = true;
            yield return TestUtils.ReloadMap(
                version,
                map,
                beatsPerMinute: 180f,
                songLengthSeconds: songLengthSeconds,
                environmentName: "TimbalandEnvironment",
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 18f,
                    NoteStartBeatOffset = 0f,
                    CustomRequirements = customRequirements
                });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            cameras.SelectCamera(CameraType.Playing);
            mode.SetUIMode(UIModeType.Preview, false);
        }

        private IEnumerator Seek(float beat)
        {
            clock.MoveToJsonTime(beat);
            yield return null;
            yield return null;
        }

        private static NoteContainer Find(float beat, int x, int y) =>
            Object.FindAnyObjectByType<NoteGridContainer>().LoadedContainers.Values.OfType<NoteContainer>()
                .Single(note => note.NoteData.JsonTime == beat && note.NoteData.PosX == x && note.NoteData.PosY == y);

        private static JSONObject CreateV2Map()
        {
            var notes = new JSONArray();
            notes.Add(CreateV2Note(184.5f, 0, 1, 0, new JSONArray { [0] = -3.25f, [1] = -1f }));
            notes.Add(CreateV2Note(185f, 3, 1, 1, new JSONArray { [0] = 2.25f, [1] = 1.5f }));
            notes.Add(CreateV2Note(185f, 3, 2, 1, new JSONArray { [0] = 2.25f, [1] = 2f }));
            return new JSONObject
            {
                ["_version"] = "2.2.0",
                ["_notes"] = notes,
                ["_obstacles"] = new JSONArray(),
                ["_events"] = new JSONArray()
            };
        }

        private static JSONObject CreateV2Note(float time, int lineIndex, int lineLayer, int type, JSONArray flip) =>
            new()
            {
                ["_time"] = time,
                ["_lineIndex"] = lineIndex,
                ["_lineLayer"] = lineLayer,
                ["_type"] = type,
                ["_cutDirection"] = 0,
                ["_customData"] = new JSONObject
                {
                    ["_noteJumpMovementSpeed"] = 18,
                    ["_noteJumpStartBeatOffset"] = 0,
                    ["_flip"] = flip
                }
            };

        private static JSONObject CreateV3Map()
        {
            var colorNotes = new JSONArray();
            colorNotes.Add(CreateV3ColorNote(10f, 3, 1, 1, new JSONArray { [0] = 2.25f, [1] = 1.5f }));
            colorNotes.Add(CreateV3ColorNote(11f, 3, 0, 0, new JSONArray { [0] = 2f }));
            colorNotes.Add(CreateV3ColorNote(11f, 0, 0, 1, new JSONArray { [0] = null, [1] = 2f }));
            var bombNotes = new JSONArray();
            bombNotes.Add(new JSONObject
            {
                ["b"] = 10f,
                ["x"] = 1,
                ["y"] = 0,
                ["customData"] = new JSONObject
                {
                    ["flip"] = new JSONArray { [0] = 2.25f, [1] = 1.5f }
                }
            });
            return new JSONObject
            {
                ["version"] = "3.3.0",
                ["colorNotes"] = colorNotes,
                ["bombNotes"] = bombNotes
            };
        }

        private static JSONObject CreateV3ColorNote(float beat, int x, int y, int color, JSONArray flip) =>
            new()
            {
                ["b"] = beat,
                ["x"] = x,
                ["y"] = y,
                ["c"] = color,
                ["d"] = 0,
                ["customData"] = new JSONObject
                {
                    ["flip"] = flip
                }
            };

        [UnityTearDown]
        public IEnumerator Restore()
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
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
