using System;
using System.Collections;
using System.Collections.Generic;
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
    // PR #696 review criticism #3: Full reload assigns BeatSaberSongContainer.Instance.Map to the file-backed
    // replacement before ReloadCurrentMapInPlace finishes. During the environment unload/load window the grid
    // collections still alias the outgoing map lists and BeatmapContext.Descriptor can be null, while the dialog has
    // already restored input. A Paste in that window must either be rejected or apply coherently to the active map;
    // it must not mutate the outgoing map, throw, or leave selection pointing at data outside the collection.
    public class Review696_03_FullReloadMidFlightPasteReproTest : TestBase
    {
        private string mapDirectory;
        private string difficultyPath;
        private bool previousIgnoreFailingMessages;

        [UnityTest]
        public IEnumerator FullReloadMidFlightPasteCannotMutateOutgoingMapOrLeaveStaleSelection()
        {
            previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = false;
            yield return LoadOneNoteMapFromRealDirectory();

            var noteGrid = Object.FindAnyObjectByType<NoteGridContainer>();
            var selection = Object.FindAnyObjectByType<SelectionController>();
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var outgoingMap = BeatSaberSongContainer.Instance.Map;
            var originalNote = noteGrid.MapObjects.Single();

            Assert.That(outgoingMap.Notes.Count, Is.EqualTo(1), "The repro fixture must contain exactly one note.");
            Assert.That(noteGrid.MapObjects, Is.SameAs(outgoingMap.Notes),
                "The loaded note collection must alias the outgoing map before refresh.");

            SelectionController.Select(originalNote);
            selection.Copy();
            Assert.That(SelectionController.CopiedObjects.Count, Is.EqualTo(1),
                "The real Copy path must place the note in CopiedObjects for Paste.");

            // Ctrl+R -> Full through the real DialogBox path. Closing the dialog restores input while the nested
            // ReloadCurrentMapInPlace coroutine continues unloading and loading the environment scene.
            foreach (var existingDialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                existingDialog.Close();

            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));

            var levelLoaded = false;
            Action onLevelLoaded = () => levelLoaded = true;
            var reloadingAfterClick = false;
            var reloadingAtPaste = false;
            Exception clickFailure = null;
            Exception pasteFailure = null;

            LoadInitialMap.OnLevelLoaded += onLevelLoaded;
            try
            {
                try
                {
                    ((Button)buttons[4].Selectable).onClick.Invoke();
                }
                catch (Exception exception)
                {
                    clickFailure = exception;
                }

                reloadingAfterClick = initialMapLoader.IsReloading;
                yield return null;
                reloadingAtPaste = initialMapLoader.IsReloading;

                // Reproduce the restored-input race with the same public entry point reached by Ctrl+V.
                try
                {
                    selection.Paste();
                }
                catch (Exception exception)
                {
                    pasteFailure = exception;
                }

                var deadline = Time.realtimeSinceStartup + 30f;
                while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                    yield return null;

                yield return null;
                yield return null;
            }
            finally
            {
                LoadInitialMap.OnLevelLoaded -= onLevelLoaded;
            }

            Assert.That(clickFailure, Is.Null, $"Starting the Full reload threw unexpectedly: {clickFailure}");
            Assert.That(reloadingAfterClick, Is.True,
                "The Full reload must already be in-flight immediately after the Full dialog result.");
            Assert.That(reloadingAtPaste, Is.True,
                "The paste did not execute while ReloadCurrentMapInPlace was in-flight, so it did not reproduce the race.");
            Assert.That(levelLoaded, Is.True, "The in-place reload did not finish loading the replacement environment.");
            Assert.That(pasteFailure, Is.Null,
                $"A user paste during an in-flight Full reload threw instead of being gated or applied safely: {pasteFailure}");

            var activeMap = BeatSaberSongContainer.Instance.Map;
            Assert.That(activeMap, Is.Not.Null, "The completed Full reload must leave a live map installed.");
            Assert.That(ReferenceEquals(activeMap, outgoingMap), Is.False,
                "The completed Full reload should install the file-backed replacement map.");
            Assert.That(noteGrid.MapObjects, Is.SameAs(activeMap.Notes),
                "The completed Full reload must rebind the note collection to the active map's list.");

            // This is the exact outgoing-map mutation described by the review: the paste inserted a cloned note into
            // NoteGridContainer.MapObjects while that list still belonged to the map being unloaded.
            Assert.That(outgoingMap.Notes.Count, Is.EqualTo(1),
                "The in-flight paste mutated the outgoing map's note list from 1 note to 2.");

            if (activeMap.Notes.Count == 1)
            {
                Assert.That(noteGrid.MapObjects.Count, Is.EqualTo(1));
                Assert.That(SelectionController.SelectedObjects, Is.Empty,
                    "A rejected in-flight paste left a selected object that is not part of the active map.");
            }
            else
            {
                Assert.That(activeMap.Notes.Count, Is.EqualTo(2),
                    "If the paste is not rejected, it must be applied only to the active replacement map.");
                Assert.That(noteGrid.MapObjects.Count, Is.EqualTo(activeMap.Notes.Count),
                    "The active map and its note collection diverged after the in-flight paste.");
                Assert.That(SelectionController.SelectedObjects.Count, Is.EqualTo(1),
                    "A coherently applied paste should retain only the pasted note as selected.");
                var selectedNote = (BaseNote)SelectionController.SelectedObjects.Single();
                Assert.That(activeMap.Notes.Contains(selectedNote), Is.True,
                    "The selected pasted note is absent from the active map.");
                Assert.That(noteGrid.MapObjects.Contains(selectedNote), Is.True,
                    "The selected pasted note is absent from the active note collection.");
            }
        }

        // RefreshMapController resolves the replacement through GetMapFromInfoFiles, so both Info.Directory and
        // MapDifficultyInfo.BeatmapFileName must point at a real saved difficulty file.
        private IEnumerator LoadOneNoteMapFromRealDirectory()
        {
            var fixture = JSON.Parse(@"{
                ""version"":""3.3.0"",
                ""bpmEvents"":[{""b"":0,""m"":100}],
                ""colorNotes"":[{""b"":4,""x"":1,""y"":1,""c"":0,""d"":8}]
            }");
            var serialized = fixture.ToString();
            yield return TestUtils.ReloadMap(
                3,
                fixture,
                beatsPerMinute: 100f,
                environmentName: "DefaultEnvironment",
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 14f,
                    CustomRequirements = new List<string>(),
                    BeatmapFileName = "ExpertPlusLawless.dat",
                    LightshowFileName = "MissingTestLightshow.dat"
                });

            mapDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "Review696FullReloadPasteTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapDirectory);
            difficultyPath = PathUtils.Combine(mapDirectory, "ExpertPlusLawless.dat");
            File.WriteAllText(difficultyPath, serialized);
            BeatSaberSongContainer.Instance.Info.Directory = mapDirectory;
            BeatSaberSongContainer.Instance.Map.DirectoryAndFile = difficultyPath;
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            Object.FindAnyObjectByType<AudioTimeSyncController>().MoveToJsonTime(0f);
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTearDown]
        public IEnumerator RestoreLiveMap()
        {
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var deadline = Time.realtimeSinceStartup + 30f;
            while (initialMapLoader != null
                && initialMapLoader.IsReloading
                && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            foreach (var dialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                dialog.Close();

            SelectionController.DeselectAll();
            SelectionController.CopiedObjects.Clear();

            if (!string.IsNullOrEmpty(mapDirectory) && Directory.Exists(mapDirectory))
            {
                try
                {
                    Directory.Delete(mapDirectory, true);
                }
                catch (Exception)
                {
                    // Best-effort cleanup; the Scratch directory is disposable.
                }

                mapDirectory = null;
            }

            try
            {
                // Drop the temp-directory metadata and any race-induced collection state by restoring the canonical map.
                yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
                TestUtils.CaptureCurrentMapAsSharedBaseline();
            }
            finally
            {
                LogAssert.ignoreFailingMessages = previousIgnoreFailingMessages;
            }
        }
    }
}
