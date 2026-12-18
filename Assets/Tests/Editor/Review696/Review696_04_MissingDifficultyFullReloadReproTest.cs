using System;
using System.Collections;
using System.IO;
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
    // PR #696 review criticism #4: when the difficulty .dat is renamed/deleted on disk and the user picks
    // Ctrl+R -> Full, BeatSaberSongUtils.GetMapFromInfoFiles returns null. RefreshMapController then assigns
    // BeatSaberSongContainer.Instance.Map = null before validating, and MapLoader.UpdateMapData throws a
    // NullReferenceException, leaving the open map corrupted. A failed reload must keep the live map.
    public class Review696_04_MissingDifficultyFullReloadReproTest : TestBase
    {
        private string mapDirectory;
        private string difficultyPath;
        private BaseDifficulty liveMap;

        [UnityTest]
        public IEnumerator FullReloadWithMissingDifficultyFileKeepsTheLiveMap()
        {
            yield return LoadMapFromRealDirectory();

            var container = BeatSaberSongContainer.Instance;
            liveMap = container.Map;
            Assert.That(liveMap, Is.Not.Null);
            Assert.That(liveMap.Notes.Count, Is.GreaterThanOrEqualTo(1), "The fixture must load with at least one note.");
            Assert.That(File.Exists(difficultyPath), Is.True, "The on-disk difficulty file must exist before the rename.");

            // An external rename/deletion removes the file the live map was loaded from.
            File.Move(difficultyPath, difficultyPath + ".renamed");
            Assert.That(File.Exists(difficultyPath), Is.False);

            // Ctrl+R opens the refresh dialog; option 4 is "refreshmap.full".
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));

            Exception reloadError = null;
            try
            {
                ((Button)buttons[4].Selectable).onClick.Invoke();
            }
            catch (Exception e)
            {
                // The coroutine runs synchronously to its first yield, so UpdateMapData's
                // NullReferenceException on the null map propagates back through the button click.
                reloadError = e;
            }

            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var deadline = Time.realtimeSinceStartup + 30f;
            while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                yield return null;

            yield return null;
            yield return null;

            Assert.That(
                reloadError,
                Is.Null,
                "Full reload propagated an exception instead of handling the missing difficulty file.");
            Assert.That(
                container.Map,
                Is.Not.Null,
                "A missing difficulty file must not replace the live map with null.");
            Assert.That(
                ReferenceEquals(container.Map, liveMap),
                Is.True,
                "The failed reload swapped out the open map instead of keeping it usable.");
        }

        // Load a map whose Info.Directory and DirectoryAndFile point at a real unique directory, matching how
        // production refresh resolves the difficulty .dat through GetMapFromInfoFiles.
        private IEnumerator LoadMapFromRealDirectory()
        {
            var fixture = JSON.Parse(@"{
                ""version"":""3.3.0"",
                ""bpmEvents"":[{""b"":0,""m"":100}],
                ""colorNotes"":[{""b"":2,""x"":1,""y"":1,""c"":0,""d"":1}]
            }");
            var serialized = fixture.ToString();
            yield return TestUtils.ReloadMap(
                3,
                fixture,
                beatsPerMinute: 100f,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 14f,
                    BeatmapFileName = "ExpertPlusLawless.dat",
                    LightshowFileName = "MissingTestLightshow.dat"
                });
            mapDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "Review696MissingDifficultyTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapDirectory);
            difficultyPath = PathUtils.Combine(mapDirectory, "ExpertPlusLawless.dat");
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

            var container = BeatSaberSongContainer.Instance;
            if (container != null && container.Map == null && liveMap != null)
            {
                // The unfixed Full reload nulls the live map and leaves MapLoader's cached map null too;
                // restore both so shared cleanup and later fixtures do not inherit the corrupted state.
                container.Map = liveMap;
                var mapLoader = Object.FindAnyObjectByType<MapLoader>();
                if (mapLoader != null)
                    mapLoader.UpdateMapData(liveMap);
            }

            if (!string.IsNullOrEmpty(mapDirectory) && Directory.Exists(mapDirectory))
                Directory.Delete(mapDirectory, true);

            // Drop the temp-directory metadata by reloading the canonical empty map into the baseline.
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
