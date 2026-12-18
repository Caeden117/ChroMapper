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
    // PR #696 review criticism #1: a V2 map at 120 BPM with a legacy _customData._BPMChanges entry
    // (240 BPM at beat 4) and a note at _time 6 converts on open into a 240 BPM event at JsonTime 4
    // and a note at JsonTime 8 (the note keeps its 3-second position: SongBpmTime stays 6 song-BPM
    // beats). Ctrl+R -> Notes on the unchanged map calls RefreshMapController.ReloadMap, which copies
    // reloaded.BpmEvents into the retained map before the reloaded map's BpmChanges are converted.
    // The retained map's BpmChanges were already consumed by the initial load, so
    // MapLoader.UpdateMapData -> ConvertCustomBpmToOfficial is a no-op and the merge silently drops
    // the 240 BPM event and reverts the note to its raw JsonTime 6.
    public class Review696_01_NotesReloadLegacyBpmReproTest : TestBase
    {
        private const string DifficultyFileName = "ExpertPlusLawless.dat";

        private const string InfoDatJson =
            "{\"_version\":\"2.1.0\"," +
            "\"_songName\":\"test\",\"_songSubName\":\"\",\"_songAuthorName\":\"test\"," +
            "\"_levelAuthorName\":\"test\",\"_beatsPerMinute\":120," +
            "\"_songTimeOffset\":0,\"_shuffle\":0,\"_shufflePeriod\":0.5," +
            "\"_previewStartTime\":0,\"_previewDuration\":10," +
            "\"_songFilename\":\"song.ogg\",\"_coverImageFilename\":\"cover.jpg\"," +
            "\"_environmentName\":\"DefaultEnvironment\",\"_difficultyBeatmapSets\":[]}";

        // Wall _time 3 _duration 4 spans the beat-4 BPM change like the original map's objects do;
        // the note at _time 6 is the object the criticism follows across the reload.
        private const string DifficultyJson =
            "{\"_version\":\"2.6.0\"," +
            "\"_notes\":[{\"_time\":6,\"_lineIndex\":1,\"_lineLayer\":0,\"_type\":0,\"_cutDirection\":1}]," +
            "\"_obstacles\":[{\"_time\":3,\"_lineIndex\":0,\"_type\":0,\"_duration\":4,\"_width\":1}]," +
            "\"_events\":[]," +
            "\"_customData\":{\"_BPMChanges\":[" +
                "{\"_time\":4,\"_BPM\":240,\"_beatsPerBar\":4,\"_metronomeOffset\":4}]}}";

        private string mapDirectory;
        private string difficultyPath;

        [UnityTest]
        public IEnumerator NotesReloadKeepsTheConvertedLegacyBpmTimeline()
        {
            yield return LoadLegacyBpmMapFromRealDirectory();

            var container = BeatSaberSongContainer.Instance;
            var map = container.Map;
            Assert.That(map, Is.Not.Null);
            Assert.That(
                map.BpmChanges,
                Is.Empty,
                "Initial load must consume the legacy _BPMChanges list.");
            var convertedChange = map.BpmEvents.SingleOrDefault(evt => Mathf.Approximately(evt.Bpm, 240f));
            Assert.That(
                convertedChange,
                Is.Not.Null,
                "Initial load must convert the legacy _BPMChanges entry into an official bpm event.");
            Assert.That(
                convertedChange.JsonTime,
                Is.EqualTo(4f).Within(0.001f),
                "The converted BPM event must sit on grid beat 4.");
            var note = map.Notes.Single();
            Assert.That(
                note.JsonTime,
                Is.EqualTo(8f).Within(0.001f),
                "The legacy note at _time 6 must convert to grid beat 8 under the 240 BPM section.");
            Assert.That(
                note.SongBpmTime,
                Is.EqualTo(6f).Within(0.001f),
                "Conversion must preserve the note's 3-second position (6 beats at 120 BPM).");

            // Ctrl+R opens the refresh dialog; option 0 is "refreshmap.notes".
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));
            ((Button)buttons[0].Selectable).onClick.Invoke();

            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var deadline = Time.realtimeSinceStartup + 30f;
            while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                yield return null;

            yield return null;
            yield return null;

            // The on-disk difficulty still carries _BPMChanges, so a correct notes reload must rebuild
            // the same converted timeline: the 240 BPM event survives and the note stays on grid beat 8.
            map = container.Map;
            var retainedChange = map.BpmEvents.SingleOrDefault(evt => Mathf.Approximately(evt.Bpm, 240f));
            Assert.That(
                retainedChange,
                Is.Not.Null,
                "Notes reload dropped the converted 240 BPM event instead of re-converting _BPMChanges.");
            Assert.That(
                retainedChange.JsonTime,
                Is.EqualTo(4f).Within(0.001f),
                "The retained BPM event must sit on grid beat 4.");
            var reloadedNote = map.Notes.Single();
            Assert.That(
                reloadedNote.JsonTime,
                Is.EqualTo(8f).Within(0.001f),
                "Notes reload reverted the converted note back to its raw _time 6.");
            Assert.That(
                reloadedNote.SongBpmTime,
                Is.EqualTo(6f).Within(0.001f),
                "Notes reload moved the note off its 3-second position.");
        }

        // Load a real V2 map folder through the production reload path so RefreshMapController resolves
        // the difficulty .dat through BeatSaberSongUtils.GetMapFromInfoFiles exactly like a Ctrl+R press.
        private IEnumerator LoadLegacyBpmMapFromRealDirectory()
        {
            var fixture = JSON.Parse(DifficultyJson);
            // The importer removes consumed _customData sections from the node it parses, so the disk
            // copy must be serialized before the map loads.
            var serialized = fixture.ToString();
            yield return TestUtils.ReloadMap(
                2,
                fixture,
                beatsPerMinute: 120f,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 14f,
                    BeatmapFileName = DifficultyFileName,
                    LightshowFileName = "MissingTestLightshow.dat"
                });
            mapDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "Review696NotesReloadLegacyBpmTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapDirectory);
            File.WriteAllText(PathUtils.Combine(mapDirectory, "Info.dat"), InfoDatJson);
            difficultyPath = PathUtils.Combine(mapDirectory, DifficultyFileName);
            File.WriteAllText(difficultyPath, serialized);
            BeatSaberSongContainer.Instance.Info.Directory = mapDirectory;
            BeatSaberSongContainer.Instance.Map.DirectoryAndFile = difficultyPath;
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }

        [UnityTearDown]
        public IEnumerator RestoreLiveMap()
        {
            foreach (var dialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                dialog.Close();

            if (!string.IsNullOrEmpty(mapDirectory) && Directory.Exists(mapDirectory))
                Directory.Delete(mapDirectory, true);

            // Drop the temp-directory metadata by reloading the canonical empty map into the baseline.
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
