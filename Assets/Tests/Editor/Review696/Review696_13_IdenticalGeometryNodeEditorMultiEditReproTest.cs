using System.Collections;
using Beatmap.Helper;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor.Review696
{
    // PR #696 review criticism #13: two distinct but content-identical Chroma geometry instructions must be
    // editable together in the Node Editor. SelectionController.SelectedObjects is keyed by reference
    // identity, so both cubes stay selected, but NodeEditorController.NodeEditor_EndEdit keys
    // editingObjects.ToDictionary() and the recursive dictionaries inside ApplyJson by BaseObject content
    // equality. Committing the shared edit throws a duplicate-key ArgumentException, which EndEdit catches
    // and reports through Debug.LogError, leaving both cubes at their original position.
    public class Review696_13_IdenticalGeometryNodeEditorMultiEditReproTest : TestBase
    {
        private const string IdenticalCubeJson =
            @"{""geometry"":{""type"":""Cube"",""material"":""standard""},""position"":[1,1,1]}";

        private static readonly Vector3 EditedPosition = new(2f, 2f, 2f);

        private bool previousNodeEditorKeybind;

        protected override IEnumerator OnMapLoaded()
        {
            previousNodeEditorKeybind = Settings.Instance.NodeEditor_UseKeybind;
            // A keybind-driven Node Editor survives Update() with an empty selection, matching NodeEditorTest.
            Settings.Instance.NodeEditor_UseKeybind = true;
            NodeEditorController.IsActive = true;
            Settings.Instance.MapVersion = 3;
            yield break;
        }

        protected override void OnReturnSettings()
        {
            Settings.Instance.NodeEditor_UseKeybind = previousNodeEditorKeybind;
            NodeEditorController.IsActive = false;
        }

        [UnityTest]
        public IEnumerator NodeEditingSharedPositionMovesBothIdenticalGeometryCubes()
        {
            var collection = Object.FindAnyObjectByType<GeometryGridContainer>();
            var nodeEditor = Object.FindAnyObjectByType<NodeEditorController>();
            var inputField = nodeEditor.GetComponentInChildren<TMP_InputField>();

            var first = BeatmapFactory.EnvironmentEnhancement(JSON.Parse(IdenticalCubeJson));
            var second = BeatmapFactory.EnvironmentEnhancement(JSON.Parse(IdenticalCubeJson));
            collection.SpawnObject(first, removeConflicting: false, refreshesPool: false);
            collection.SpawnObject(second, removeConflicting: false, refreshesPool: false);
            Assert.AreNotSame(first, second, "The repro requires two distinct instruction objects.");
            Assert.That(second, Is.EqualTo(first), "The repro requires content-identical instructions.");
            Assert.That(collection.MapObjects, Has.Count.EqualTo(2));

            SelectionController.Select(first);
            SelectionController.Select(second, true);
            Assert.That(
                SelectionController.SelectedObjects,
                Has.Count.EqualTo(2),
                "Reference-identity selection must retain both identical instructions.");

            try
            {
                // Replay the real commit path: edit the merged JSON the Node Editor produced for the
                // multi-selection, moving the shared position from [1,1,1] to [2,2,2].
                var editedJson = JSON.Parse(inputField.text);
                Assert.AreEqual(1f, editedJson["position"][0].AsFloat, "The merged JSON must show the shared position.");
                Assert.AreEqual(1f, editedJson["position"][1].AsFloat, "The merged JSON must show the shared position.");
                Assert.AreEqual(1f, editedJson["position"][2].AsFloat, "The merged JSON must show the shared position.");

                editedJson["position"] = JSON.Parse("[2,2,2]");
                nodeEditor.NodeEditor_EndEdit(editedJson.ToString());

                // Unfixed code throws a duplicate-key ArgumentException inside ToDictionary, which EndEdit
                // catches and reports through Debug.LogError before showing an error dialog.
                LogAssert.NoUnexpectedReceived();
                yield return null;

                Assert.That(collection.MapObjects, Has.Count.EqualTo(2));
                Assert.That(
                    collection.MapObjects[0].Position,
                    Is.EqualTo(EditedPosition),
                    "The first identical cube must receive the shared position edit.");
                Assert.That(
                    collection.MapObjects[1].Position,
                    Is.EqualTo(EditedPosition),
                    "The second identical cube must receive the shared position edit.");
            }
            finally
            {
                nodeEditor.Close();
                NodeEditorController.IsActive = true;
            }
        }
    }
}
