using System;
using System.Collections;
using System.Collections.Generic;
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
    // PR #696 review criticism #5: "Removing the final point definition or material can be undone by saving".
    // V3Difficulty.LoadCustom leaves the raw "pointDefinitions" and "materials" keys inside map.CustomData.
    // RefreshMapController's Other reload replaces only the typed PointDefinitions/Materials dictionaries,
    // and V3Difficulty.GetOutputCustomJsonData only overwrites the raw keys when the typed dictionaries are
    // non-empty — so deleting the last point definition/material on disk, reloading, and saving writes the
    // deleted sections back from the stale raw customData.
    public class Review696_05_OtherReloadResurrectsDeletedCustomDataReproTest : TestBase
    {
        private const string difficultyFileName = "ExpertPlusLawless.dat";

        private string mapDirectory;
        private string difficultyPath;

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator OtherReloadThenSaveDoesNotResurrectDeletedCustomDataSections()
        {
            yield return LoadMapFromRealDirectory();

            var map = BeatSaberSongContainer.Instance.Map;
            Assert.That(map, Is.Not.Null);
            Assert.That(map.PointDefinitions.Count, Is.EqualTo(1), "The fixture must load one point definition.");
            Assert.That(map.Materials.Count, Is.EqualTo(1), "The fixture must load one material.");

            // The mapper deletes the only point definition and material from the .dat on disk,
            // while the unrelated customData key stays intact.
            var edited = JSON.Parse(File.ReadAllText(difficultyPath));
            edited["customData"].Remove("pointDefinitions");
            edited["customData"].Remove("materials");
            File.WriteAllText(difficultyPath, edited.ToString());

            yield return TriggerOtherReload();

            map = BeatSaberSongContainer.Instance.Map;
            Assert.That(
                map.PointDefinitions.Count,
                Is.EqualTo(0),
                "Other reload must drop the point definition deleted on disk.");
            Assert.That(
                map.Materials.Count,
                Is.EqualTo(0),
                "Other reload must drop the material deleted on disk.");

            Assert.That(map.Save(), Is.True, "The reloaded map failed to serialize.");
            var saved = JSON.Parse(File.ReadAllText(difficultyPath));
            var savedCustomData = saved["customData"];
            Assert.That(
                savedCustomData["_customKeep"].AsInt,
                Is.EqualTo(123),
                "Saving must preserve unrelated customData keys.");
            // On unfixed code the stale raw keys survive inside map.CustomData, so the save
            // resurrects the deleted sections with one entry each.
            Assert.That(
                savedCustomData["pointDefinitions"].Count,
                Is.EqualTo(0),
                "Saving resurrected the deleted pointDefinitions section from stale raw customData.");
            Assert.That(
                savedCustomData["materials"].Count,
                Is.EqualTo(0),
                "Saving resurrected the deleted materials section from stale raw customData.");
        }

        // Load a real V3 map whose Info.Directory and DirectoryAndFile point at a unique on-disk
        // .dat, matching how RefreshMapController re-reads the file through GetMapFromInfoFiles.
        private IEnumerator LoadMapFromRealDirectory()
        {
            var fixture = JSON.Parse(@"{
                ""version"":""3.3.0"",
                ""bpmEvents"":[{""b"":0,""m"":100}],
                ""customData"":{
                    ""pointDefinitions"":{""resurrectPoint"":[[0,0,0,0],[1,1,1,1]]},
                    ""materials"":{""resurrectMaterial"":{""shader"":""Standard"",""color"":[1,1,1,1]}},
                    ""_customKeep"":123
                }
            }");
            // The importer consumes customData sections it parses. Keep the disk copy independent of the loaded map.
            var serialized = fixture.ToString();
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(serialized),
                beatsPerMinute: 100f,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 14f,
                    CustomRequirements = new List<string> { "Chroma", "Noodle Extensions" },
                    BeatmapFileName = difficultyFileName,
                    LightshowFileName = "MissingTestLightshow.dat"
                });

            mapDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "Review696",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapDirectory);
            difficultyPath = PathUtils.Combine(mapDirectory, difficultyFileName);
            File.WriteAllText(difficultyPath, serialized);
            BeatSaberSongContainer.Instance.Info.Directory = mapDirectory;
            BeatSaberSongContainer.Instance.Map.DirectoryAndFile = difficultyPath;
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }

        // Ctrl+R opens the refresh dialog; option 3 is "refreshmap.other". The Other path assigns the
        // reloaded typed collections onto the live map, then waits for ReloadCurrentMapInPlace.
        private IEnumerator TriggerOtherReload()
        {
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var loaded = false;
            Action onLoaded = () => loaded = true;
            LoadInitialMap.OnLevelLoaded += onLoaded;
            try
            {
                Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
                yield return null;
                var dialog = Object.FindAnyObjectByType<DialogBox>();
                Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
                var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
                Assert.That(buttons.Length, Is.EqualTo(6));
                ((Button)buttons[3].Selectable).onClick.Invoke();

                var deadline = Time.realtimeSinceStartup + 30f;
                while ((!loaded || initialMapLoader.IsReloading) && Time.realtimeSinceStartup < deadline)
                    yield return null;

                Assert.That(loaded, Is.True, "Other reload did not finish loading its environment.");
            }
            finally
            {
                LoadInitialMap.OnLevelLoaded -= onLoaded;
            }

            yield return null;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator RestoreSharedMap()
        {
            foreach (var dialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                dialog.Close();

            if (!string.IsNullOrEmpty(mapDirectory))
            {
                try
                {
                    if (Directory.Exists(mapDirectory))
                        Directory.Delete(mapDirectory, true);
                }
                catch (Exception)
                {
                    // Best-effort cleanup; the Scratch directory is disposable.
                }

                mapDirectory = null;
                difficultyPath = null;
            }

            // Drop the temp-directory metadata by reloading the canonical empty map into the baseline.
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
