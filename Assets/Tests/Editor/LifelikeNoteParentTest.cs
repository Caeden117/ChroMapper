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
    public class LifelikeNoteParentTest : TestBase
    {
        // Lifelike NormalStandard b87.75: the note's second track NoteTrack is parented to the animated
        // PlayerTrack while the first track Note Outline Black stays unparented.
        private const string LifelikeNoteMap = @"
{
    ""version"": ""3.2.0"",
    ""colorNotes"": [
        {
            ""b"": 87.75,
            ""x"": 2,
            ""y"": 0,
            ""c"": 1,
            ""d"": 0,
            ""customData"": {
                ""track"": [""Note Outline Black"", ""NoteTrack""],
                ""disableNoteGravity"": true,
                ""noteJumpMovementSpeed"": 12,
                ""noteJumpStartBeatOffset"": 1
            }
        }
    ],
    ""customData"": {
        ""customEvents"": [
            { ""b"": 0, ""t"": ""AssignPlayerToTrack"", ""d"": { ""track"": ""PlayerTrack"" } },
            {
                ""b"": 0,
                ""t"": ""AssignTrackParent"",
                ""d"": {
                    ""childrenTracks"": [""NoteTrack""],
                    ""parentTrack"": ""PlayerTrack""
                }
            },
            {
                ""b"": 72,
                ""t"": ""AnimateTrack"",
                ""d"": {
                    ""track"": ""PlayerTrack"",
                    ""duration"": 50,
                    ""position"": [[0, 0, 0, 0], [0, 0, 100, 1, ""easeInOutSine""]]
                }
            }
        ]
    }
}";

        private bool previousAnimations;
        private bool previousHideSpawnEffect;
        private bool previousClockEnabled;
        private float previousCameraOffsetZ;
        private AudioTimeSyncController clock;
        private UIMode mode;
        private CameraManager cameras;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousHideSpawnEffect = Settings.Instance.HideNoteSpawnEffect;
            previousCameraOffsetZ = Settings.Instance.PlayerCameraOffsetZ;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator NoteAndSpawnFlashFollowTheParentOfTheSecondTrack()
        {
            Settings.Instance.Animations = true;
            Settings.Instance.HideNoteSpawnEffect = false;
            Settings.Instance.PlayerCameraOffsetZ = 0f;
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(LifelikeNoteMap),
                beatsPerMinute: 100.72f,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                {
                    Difficulty = "Normal",
                    NoteJumpSpeed = 16f,
                    CustomRequirements = new List<string> { "Noodle Extensions" }
                });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(UIModeType.Preview, false);
            cameras.SelectCamera(CameraType.Playing);
            var grid = Object.FindAnyObjectByType<NoteGridContainer>();
            var camera = cameras.PlayerCameraController.transform;

            clock.MoveToSongBpmTime(87f);
            yield return null;
            yield return null;
            var note = grid.LoadedContainers.Values.OfType<NoteContainer>().Single();
            var data = note.NoteData;
            var cameraZ = camera.position.z;
            var noteZ = note.Animator.LocalTarget.position.z;
            Assert.That(
                Mathf.Abs(cameraZ - PlayerZ(87f)),
                Is.LessThan(0.01f),
                $"Camera world Z at b87: {cameraZ}, expected {PlayerZ(87f)}.");

            clock.MoveToTimeInSeconds(note.SpawnEffect.SpawnSeconds + 0.12f);
            yield return null;
            yield return null;
            note = grid.LoadedContainers.Values.OfType<NoteContainer>().Single();
            var flash = note.SpawnEffect;
            Assert.That(
                flash.SpriteRenderer.enabled,
                Is.True,
                "The spawn flash must still be active at birth + 0.12s.");
            var flashZ = flash.transform.position.z;
            var expectedFlashZ = PlayerZ(data.SpawnSongBpmTime)
                + data.HalfJumpDistance + BeatmapConstant.NoteZOffset;
            var expectedNoteZ = PlayerZ(87f)
                + (data.SongBpmTime - 87f) * data.HalfJumpDistance / data.HalfJumpDuration
                + BeatmapConstant.NoteZOffset;
            Assert.That(
                new[] { Mathf.Abs(flashZ - expectedFlashZ), Mathf.Abs(noteZ - expectedNoteZ) },
                Is.All.LessThan(0.01f),
                $"Flash world Z: {flashZ}, expected {expectedFlashZ}; note world Z: {noteZ}, expected {expectedNoteZ}.");
        }

        // easeInOutSine over the AnimateTrack's 50-beat span from z0 to z100 is 50 * (1 - cos(pi * t)).
        private static float PlayerZ(float beat) =>
            50f * (1f - Mathf.Cos(Mathf.PI * (beat - 72f) / 50f));

        [UnityTearDown]
        public IEnumerator RestoreMap()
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
            Settings.Instance.HideNoteSpawnEffect = previousHideSpawnEffect;
            Settings.Instance.PlayerCameraOffsetZ = previousCameraOffsetZ;
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
