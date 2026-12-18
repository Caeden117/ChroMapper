using System;
using System.Collections;
using System.IO;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.Editor.Review696
{
    // PR #696 review criticism 15 — "Resuming after Ctrl+R applies latency twice".
    // RefreshMapController.ReloadMap (lines 121-146) and LoadInitialMap.ReloadMapInPlace
    // (lines 101-150) capture atsc.CurrentSongBpmTime — which during playback is already the
    // latency-compensated visual beat — then call MoveToSongBpmTime(saved) followed by
    // TogglePlaying(), whose start path subtracts AudioLatencyCompensation a SECOND time.
    // At 120 BPM and 100 ms compensation (0.2 beats) playback resumes at 19.8 instead of 20.0.
    public class Review696_15_ReloadWhilePlayingDoubleLatencyReproTest : TestBase
    {
        private const float resumeBeat = 20f;

        private string directory;
        private string difficultyPath;
        private AudioTimeSyncController clock;
        private bool previousClockEnabled;
        private int previousLatencyCompensation;

        protected override IEnumerator OnMapLoaded()
        {
            previousLatencyCompensation = Settings.Instance.AudioLatencyCompensation;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator NotesReloadWhilePlayingDoesNotApplyLatencyTwice() => CheckResumeAfterRefresh(0);

        [UnityTest]
        public IEnumerator FullReloadWhilePlayingDoesNotApplyLatencyTwice() => CheckResumeAfterRefresh(4);

        private IEnumerator CheckResumeAfterRefresh(int option)
        {
            yield return LoadLatencyFixture();
            Assert.That(clock.IsPlaying, Is.True, "Fixture must be playing before refresh.");
            Assert.That(
                clock.CurrentSongBpmTime,
                Is.EqualTo(resumeBeat).Within(0.01f),
                "Playback must sit at visual beat 20 before refresh.");

            var loaded = false;
            void OnLoaded() => loaded = true;
            LoadInitialMap.OnLevelLoaded += OnLoaded;
            try
            {
                yield return TriggerRefresh(option);
                if (option >= 3)
                {
                    var deadline = Time.realtimeSinceStartup + 30f;
                    while (!loaded && Time.realtimeSinceStartup < deadline)
                        yield return null;

                    Assert.That(loaded, Is.True, "Full reload did not finish loading the environment.");
                }
            }
            finally
            {
                LoadInitialMap.OnLevelLoaded -= OnLoaded;
            }

            // Partial reloads run synchronously today; if the coroutine ever yields mid-flight,
            // wait for the resume instead of racing its intermediate paused state.
            var resumeDeadline = Time.realtimeSinceStartup + 10f;
            while (!clock.IsPlaying && Time.realtimeSinceStartup < resumeDeadline)
                yield return null;

            // Re-pin the production playing state deterministically (same contract as
            // TestUtils playback helpers) so a headless audio backend cannot auto-stop it.
            if (clock.IsPlaying)
            {
                clock.SongAudioSource.Stop();
                clock.StopScheduled = true;
            }

            yield return null;
            yield return null;

            Assert.That(clock.IsPlaying, Is.True, "Refresh must resume the playback it paused.");
            // On unfixed code the resume lands at ~19.8: the visual beat shifted backwards by
            // exactly the 0.2-beat latency compensation. A fixed resume holds ~20.0 (real
            // wall-clock playback may advance it a fraction of a beat, never backwards).
            Assert.That(
                clock.CurrentSongBpmTime,
                Is.EqualTo(resumeBeat).Within(0.05f),
                "Resuming applied AudioLatencyCompensation a second time — the visual beat shifted backwards to ~19.8 instead of holding 20.0.");
        }

        private IEnumerator LoadLatencyFixture()
        {
            Settings.Instance.AudioLatencyCompensation = 100;
            // 1x song speed, matching the criticism's reproduction setup.
            Settings.ManuallyNotifySettingUpdatedEvent("SongSpeed", 10f);

            var serialized = Fixture().ToString();
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(serialized),
                beatsPerMinute: 120f,
                songLengthSeconds: 60,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 14f,
                    BeatmapFileName = "ExpertPlusLawless.dat",
                    LightshowFileName = "MissingTestLightshow.dat"
                });

            // RefreshMapController re-reads the difficulty from disk via
            // BeatSaberSongUtils.GetMapFromInfoFiles — give it a real file on a real path.
            directory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "Review696",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            difficultyPath = PathUtils.Combine(directory, "ExpertPlusLawless.dat");
            File.WriteAllText(difficultyPath, serialized);
            BeatSaberSongContainer.Instance.Info.Directory = directory;
            BeatSaberSongContainer.Instance.Map.DirectoryAndFile = difficultyPath;
            TestUtils.CaptureCurrentMapAsSharedBaseline();

            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();

            // 100 ms at 120 BPM = 0.2 beats: seek to 20.2 so the play path's single latency
            // subtraction lands the visual cursor on 20.0 — the resume point the bug must keep.
            clock.MoveToSongBpmTime(resumeBeat + 0.2f);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, resumeBeat);
        }

        private IEnumerator TriggerRefresh(int option)
        {
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "Refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));
            ((Button)buttons[option].Selectable).onClick.Invoke();
        }

        private static JSONNode Fixture() => JSON.Parse(@"{
            ""version"":""3.2.0"",
            ""bpmEvents"":[{""b"":0,""m"":120}],
            ""colorNotes"":[{""b"":16,""x"":0,""y"":0,""c"":0,""d"":8,""customData"":{""fake"":true}}],
            ""obstacles"":[{""b"":2,""x"":0,""y"":0,""d"":20,""w"":1,""h"":1,""customData"":{""fake"":true}}]
        }");

        [UnityTearDown]
        public IEnumerator RestoreLatencyFixture()
        {
            foreach (var dialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                dialog.Close();

            if (clock != null)
            {
                if (clock.IsPlaying)
                    TestUtils.PauseDeterministicPlayback(clock);

                clock.enabled = previousClockEnabled;
            }

            Settings.Instance.AudioLatencyCompensation = previousLatencyCompensation;

            if (directory != null)
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (Exception)
                {
                    // Best-effort cleanup; the Scratch directory is disposable.
                }

                directory = null;
            }

            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
