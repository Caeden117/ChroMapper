using System;
using System.Collections;
using System.IO;
using System.Linq;
using Beatmap.Base;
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
    public class Review696_22_EventsReloadRetimesOldParticleEventsReproTest : TestBase
    {
        private const string DifficultyFileName = "ExpertPlusLawless.dat";

        private bool previousAnimations;
        private bool previousClockEnabled;
        private AudioTimeSyncController clock;
        private UIMode mode;
        private CameraManager cameras;
        private string tempDirectory;
        private string difficultyPath;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        // PR #696 review criticism #22: an events-only Ctrl+R reload replaces map.Events with freshly
        // parsed objects, but BasicEventEffectManager.RecomputeSongBpmTimes only retimes the stale
        // event references still held by IBpmTimingEffect timelines (ParticleLightTimeline) and skips
        // inserting their replacements, so the Dragons particle emitter keeps the old color.
        [UnityTest]
        public IEnumerator EventsReloadMustUpdateParticleTimelineToReplacementEvents()
        {
            yield return LoadDragonsFixture();

            var particleTimeline = FindTypeTwoParticleTimeline();
            var scheme = particleTimeline.Visual.ColorSchemeProvider.ColorScheme;

            // Beat 2 event value 1 turns the type-2 particle emitter on with the left (red) color.
            yield return Seek(3f);
            AssertColor(
                particleTimeline.Visual.ParticleSystem.main.startColor.color,
                scheme.EnvironmentLeftColor,
                "The initial type-2 value-1 event did not light the Dragons particles with the left color.");

            // Mirror the reported repro: the same difficulty file is edited on disk (value 1 -> 5),
            // then Ctrl+R -> Events asks RefreshMapController to reload only the events collection.
            var updated = JSON.Parse(File.ReadAllText(difficultyPath));
            updated["basicBeatmapEvents"][0]["i"] = 5;
            File.WriteAllText(difficultyPath, updated.ToString());
            yield return ReloadFromDialog(2);

            yield return Seek(3f);
            var reloadedEvent = BeatSaberSongContainer.Instance.Map.Events.Single(evt => evt.Type == 2);
            Assert.That(
                reloadedEvent.Value,
                Is.EqualTo(5),
                "The events reload did not install the edited difficulty event.");
            // On unfixed code this still reports EnvironmentLeftColor: RecomputeSongBpmTimes retimed the
            // old event object retained by ParticleLightTimeline and never inserted its replacement.
            AssertColor(
                particleTimeline.Visual.ParticleSystem.main.startColor.color,
                scheme.EnvironmentRightColor,
                "The Dragons particle emitter kept the stale value-1 event after the events reload.");
        }

        private IEnumerator LoadDragonsFixture()
        {
            Settings.Instance.Animations = true;
            var fixture = JSON.Parse(@"{""version"":""3.3.0"",""basicBeatmapEvents"":[
                {""b"":2,""et"":2,""i"":1,""f"":1}
            ]}");
            // The importer consumes the parsed JSON, so the disk copy needs an independent serialization.
            var serialized = fixture.ToString();
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(serialized),
                beatsPerMinute: 120f,
                environmentName: "DragonsEnvironment",
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    BeatmapFileName = DifficultyFileName,
                    LightshowFileName = "MissingTestLightshow.dat"
                });
            tempDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "Review696EventsReloadTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            difficultyPath = PathUtils.Combine(tempDirectory, DifficultyFileName);
            File.WriteAllText(difficultyPath, serialized);
            BeatSaberSongContainer.Instance.Info.Directory = tempDirectory;
            BeatSaberSongContainer.Instance.Map.DirectoryAndFile = difficultyPath;
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(UIModeType.Preview, false);
            cameras.SelectCamera(CameraType.Playing);
            clock.MoveToJsonTime(0f);
            yield return null;
        }

        // DragonsEnvironment registers DragonsSidePSL's ParticleLightTimeline under basic event type 2.
        private static ParticleLightTimeline FindTypeTwoParticleTimeline()
        {
            var timeline = Object.FindAnyObjectByType<BeatmapRuntimeContext>()
                .Descriptor.BasicEventEffectManager.GetEffect<ParticleLightTimeline>(2);
            Assert.That(timeline, Is.Not.Null, "DragonsEnvironment has no type-2 particle light timeline.");
            Assert.That(timeline.Visual, Is.Not.Null);
            Assert.That(timeline.Visual.ParticleSystem, Is.Not.Null);
            return timeline;
        }

        private IEnumerator ReloadFromDialog(int option)
        {
            var mapperScene = clock.gameObject.scene;
            var previousTime = clock.CurrentSongBpmTime;
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "Ctrl+R did not open the refresh dialog.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));
            Assert.DoesNotThrow(
                () => ((Button)buttons[option].Selectable).onClick.Invoke(),
                "The events reload must not throw while retiming the map.");
            yield return null;
            yield return null;
            Assert.That(clock.gameObject.scene, Is.EqualTo(mapperScene), "Events reload replaced the mapper scene.");
            Assert.That(
                clock.CurrentSongBpmTime,
                Is.EqualTo(previousTime).Within(0.001f),
                "Events reload moved the cursor.");
        }

        private IEnumerator Seek(float beat)
        {
            clock.MoveToJsonTime(beat);
            yield return null;
            yield return null;
        }

        private static void AssertColor(Color actual, Color expected, string message)
        {
            Assert.That(actual.r, Is.EqualTo(expected.r).Within(0.00001f), message);
            Assert.That(actual.g, Is.EqualTo(expected.g).Within(0.00001f), message);
            Assert.That(actual.b, Is.EqualTo(expected.b).Within(0.00001f), message);
            Assert.That(actual.a, Is.EqualTo(expected.a).Within(0.00001f), message);
        }

        [UnityTearDown]
        public IEnumerator RestoreMap()
        {
            foreach (var dialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                dialog.Close();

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

            // Delete after the reload so no autosave or load path still points into the temp map folder.
            if (tempDirectory != null)
            {
                if (Directory.Exists(tempDirectory))
                    Directory.Delete(tempDirectory, true);

                tempDirectory = null;
                difficultyPath = null;
            }
        }
    }
}
