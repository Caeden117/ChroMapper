using Beatmap.Base.Customs;
using Beatmap.V2;
using Beatmap.V3;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor.Review696
{
    // PR #696 review criticism #2: GeometryGridContainer keeps MapObjects in FileOrder, but
    // BeatmapObjectContainerCollection.DeleteObject binary-searches by JsonTime. The paste clone
    // inherits the source cube's FileOrder, so a beat-4 paste inserts it ahead of later-authored
    // instructions and out of JsonTime order. SelectionPastedAction.Undo then misses the entry,
    // logs a ghost-object error, and leaves the pasted cube in MapObjects and the exported map.
    // This test drives the real select/copy/paste/undo editor path and asserts the correct
    // contract: undoing the paste returns the map to the three authored instructions.
    public class Review696_02_GeometryPasteUndoReproTest : TestBase
    {
        private static GeometryGridContainer Collection => Object.FindAnyObjectByType<GeometryGridContainer>();

        private static BaseEnvironmentEnhancement SpawnCube(float x)
        {
            var cube = new BaseEnvironmentEnhancement
            {
                Geometry = new JSONObject { ["type"] = "Cube", ["material"] = "standard" },
                Position = new Vector3(x, 0f, 0f)
            };
            Collection.SpawnObject(cube, removeConflicting: false, refreshesPool: false);
            return cube;
        }

        [Test]
        public void UndoAfterBeat4PasteRestoresThreeGeometryInstructions()
        {
            var first = SpawnCube(0f);
            SpawnCube(1f);
            SpawnCube(2f);
            Assert.That(Collection.MapObjects, Has.Count.EqualTo(3),
                "Setup must load three Chroma geometry instructions at beat 0.");

            var selection = Object.FindAnyObjectByType<SelectionController>();
            var actions = Object.FindAnyObjectByType<BeatmapActionContainer>();
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();

            try
            {
                SelectionController.Select(first);
                selection.Copy();
                Assert.That(SelectionController.CopiedObjects, Has.Count.EqualTo(1),
                    "Copying the selected cube must place one instruction on the clipboard.");

                atsc.MoveToJsonTime(4f);
                selection.Paste();
                Assert.That(Collection.MapObjects, Has.Count.EqualTo(4),
                    "Pasting the copied cube at beat 4 must add a fourth instruction.");

                // Unfixed code reports a ghost object here while the pasted cube survives undo;
                // suppress the log so the map-state assertions carry the regression signal.
                var ignoreFailingMessages = LogAssert.ignoreFailingMessages;
                LogAssert.ignoreFailingMessages = true;
                try
                {
                    actions.Undo();
                }
                finally
                {
                    LogAssert.ignoreFailingMessages = ignoreFailingMessages;
                }

                Assert.That(Collection.MapObjects, Has.Count.EqualTo(3),
                    "Undoing the paste must remove the pasted cube and restore the three authored instructions.");

                var map = BeatSaberSongContainer.Instance.Map;
                var previousVersion = Settings.Instance.MapVersion;
                try
                {
                    Settings.Instance.MapVersion = 3;
                    var v3 = V3Difficulty.GetOutputJson(map);
                    Assert.That(
                        v3["customData"]["environment"].AsArray.Count,
                        Is.EqualTo(3),
                        "V3 save output must not retain the undone paste.");

                    Settings.Instance.MapVersion = 2;
                    var v2 = V2Difficulty.GetOutputJson(map);
                    Assert.That(
                        v2["_customData"]["_environment"].AsArray.Count,
                        Is.EqualTo(3),
                        "V2 save output must not retain the undone paste.");
                }
                finally
                {
                    Settings.Instance.MapVersion = previousVersion;
                }
            }
            finally
            {
                ClipboardJsonController.ResetTextClipboardAfterTests();
                SelectionController.CopiedObjects.Clear();
            }
        }
    }
}
