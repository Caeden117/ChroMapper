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
    // PR #696 review criticism #21: a V3 head note matching an arc's head beat/color/position is
    // attached into arc.HeadNotes by NoteManager.Refresh(), which only runs on
    // LoadInitialMap.OnLevelLoaded (and LoadedDifficultySelectController.OnLoadedDifficultyChanged).
    // RefreshMapController's Ctrl+R -> Notes path replaces map.Notes/map.Arcs/map.Chains and rebinds
    // the collections through MapLoader.LoadObjects without ever firing OnLevelLoaded or calling
    // NoteManager.Refresh, so the reloaded arcs keep empty HeadNotes sets and
    // ArcContainer.GetSplineEndpoint loses the attached note's edge offset and angle offset.
    public class Review696_21_NotesReloadDropsArcAttachmentsReproTest : TestBase
    {
        private string mapDirectory;
        private string difficultyPath;

        [UnityTest]
        public IEnumerator NotesReloadKeepsHeadNoteAttachedToArc()
        {
            yield return LoadMapFromRealDirectory();

            var container = BeatSaberSongContainer.Instance;
            Assert.That(container.Map.Notes.Count, Is.EqualTo(1), "The fixture must load exactly one note.");
            Assert.That(container.Map.Arcs.Count, Is.EqualTo(1), "The fixture must load exactly one arc.");

            var initialArc = container.Map.Arcs[0];
            Assert.That(
                initialArc.HeadNotes.Count,
                Is.EqualTo(1),
                "Initial load must attach the head note through NoteManager.Refresh() on OnLevelLoaded.");

            BaseNote initialHeadNote = null;
            foreach (var note in initialArc.HeadNotes) initialHeadNote = note;
            Assert.That(
                initialHeadNote.AngleOffset,
                Is.EqualTo(20),
                "The attached head note must carry its 20-degree angle offset.");

            // Ctrl+R opens the refresh dialog; option 0 is "refreshmap.notes" and routes through
            // HandleFirstLayerConversation(0) exactly like the production shortcut path.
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

            Assert.That(
                container.Map.Arcs.Count,
                Is.EqualTo(1),
                "The notes reload must reload the same single arc from disk.");
            var reloadedArc = container.Map.Arcs[0];
            Assert.That(
                reloadedArc.HeadNotes.Count,
                Is.EqualTo(1),
                "Notes reload dropped the arc's head note attachment: RefreshMapController replaced "
                    + "map.Notes/map.Arcs and reloaded their collections without running NoteManager.Refresh(), "
                    + "so the reloaded arc keeps an empty HeadNotes set and the arc endpoint loses the "
                    + "attached note's offset/angle.");

            BaseNote reloadedHeadNote = null;
            foreach (var note in reloadedArc.HeadNotes) reloadedHeadNote = note;
            Assert.That(
                ReferenceEquals(reloadedHeadNote, container.Map.Notes[0]),
                Is.True,
                "The reloaded arc must attach the reloaded head note instance, not a stale object.");
            Assert.That(
                reloadedHeadNote.AngleOffset,
                Is.EqualTo(20),
                "The reloaded arc must keep the attached note's 20-degree angle offset.");
        }

        // Load a map whose Info.Directory and DirectoryAndFile point at a real unique directory, matching how
        // production refresh resolves the difficulty .dat through GetMapFromInfoFiles.
        private IEnumerator LoadMapFromRealDirectory()
        {
            // Red head note at beat 4 (x 1, y 0, down cut, +20-degree angle offset) stacked on a red arc
            // starting at the same beat/position/direction and ending at beat 6.
            var fixture = JSON.Parse(@"{
                ""version"":""3.3.0"",
                ""bpmEvents"":[{""b"":0,""m"":100}],
                ""colorNotes"":[{""b"":4,""x"":1,""y"":0,""c"":0,""d"":1,""a"":20}],
                ""sliders"":[{""b"":4,""c"":0,""x"":1,""y"":0,""d"":1,""mu"":1,""tb"":6,""tx"":2,""ty"":0,""tc"":1,""tmu"":1,""m"":0}]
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
                "Review696NotesReloadTests",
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

            if (!string.IsNullOrEmpty(mapDirectory) && Directory.Exists(mapDirectory))
                Directory.Delete(mapDirectory, true);

            // Drop the temp-directory metadata by reloading the canonical empty map into the baseline.
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
