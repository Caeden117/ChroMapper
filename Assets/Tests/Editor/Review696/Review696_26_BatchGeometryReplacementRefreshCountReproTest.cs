using System;
using System.Collections;
using System.Collections.Generic;
using Beatmap.Base;
using Beatmap.Base.Customs;
using Beatmap.Helper;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor.Review696
{
    // PR #696 review criticism #26 (optional performance simplification): a Node Editor multi-edit of
    // geometry instructions is recorded as a BeatmapObjectModifiedCollectionAction, whose Undo/Redo
    // deletes every original instruction and respawns every edited clone. BeatmapAction.DeleteObject
    // passes affectsSeveralObjects (false here) as inCollectionOfDeletes, so
    // GeometryGridContainer.HandleObjectDelete sees a standalone delete and runs a full
    // RefreshPool(true) environment restore + instruction replay for EACH of the three deletions,
    // then RefreshPools(Data) rebuilds once more: four rebuilds per Undo/Redo instead of one.
    // GeometryGridContainer.RefreshPool publishes BeatmapRuntimeContext.OnBloomFogParamsChanged when
    // a rebuild completes, so counting those notifications during the real action measures the
    // rebuild count directly. This test reproduces the redundant rebuilds; the fix must batch the
    // replacement into a single refresh.
    public class Review696_26_BatchGeometryReplacementRefreshCountReproTest : TestBase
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

        [UnityTest]
        public IEnumerator MultiInstructionEditBatchesTheGeometryEnvironmentRebuild()
        {
            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            var actions = Object.FindAnyObjectByType<BeatmapActionContainer>();
            Assert.That(
                context.Descriptor,
                Is.Not.Null,
                "The default test environment must be loaded for RefreshPool(true) to run a rebuild.");

            var instructions = new List<BaseEnvironmentEnhancement>();
            for (var i = 0; i < 6; i++)
                instructions.Add(SpawnCube(i));
            Assert.That(
                Collection.MapObjects,
                Has.Count.EqualTo(6),
                "Setup must load six Chroma cube geometry instructions.");

            // NodeEditor_EndEdit replaces the selected originals with edited clones in one action.
            var first = instructions[0];
            var third = instructions[2];
            var fifth = instructions[4];
            var editedFirst = BeatmapFactory.Clone(first);
            editedFirst.Position = new Vector3(10f, 0f, 0f);
            var editedThird = BeatmapFactory.Clone(third);
            editedThird.Position = new Vector3(0f, 10f, 0f);
            var editedFifth = BeatmapFactory.Clone(fifth);
            editedFifth.Position = new Vector3(0f, 0f, 10f);
            var action = new BeatmapObjectModifiedCollectionAction(
                new List<BaseObject> { editedFirst, editedThird, editedFifth },
                new List<BaseObject> { first, third, fifth },
                "Edited (3) objects with Node Editor.");

            var refreshCount = 0;
            Action<BloomFogParams> onGeometryRebuilt = _ => refreshCount++;
            context.OnBloomFogParamsChanged += onGeometryRebuilt;
            try
            {
                // AddAction(perform: true) executes the first Redo exactly like the Node Editor does.
                BeatmapActionContainer.AddAction(action, true);
                Assert.That(
                    refreshCount,
                    Is.LessThanOrEqualTo(1),
                    "Replacing 3 of 6 geometry instructions must batch into one environment rebuild; "
                    + $"RefreshPool(true) ran {refreshCount} times during Redo.");
                Assert.That(Collection.MapObjects, Has.Count.EqualTo(6));
                Assert.That(Collection.MapObjects[0], Is.SameAs(editedFirst));
                Assert.That(Collection.MapObjects[2], Is.SameAs(editedThird));
                Assert.That(Collection.MapObjects[4], Is.SameAs(editedFifth));

                refreshCount = 0;
                Assert.That(actions.Undo(), Is.SameAs(action), "The recorded edit must be the undone action.");
                Assert.That(
                    refreshCount,
                    Is.LessThanOrEqualTo(1),
                    "Restoring 3 geometry instructions must batch into one environment rebuild; "
                    + $"RefreshPool(true) ran {refreshCount} times during Undo.");
                Assert.That(Collection.MapObjects[0], Is.SameAs(first));
                Assert.That(Collection.MapObjects[2], Is.SameAs(third));
                Assert.That(Collection.MapObjects[4], Is.SameAs(fifth));

                refreshCount = 0;
                Assert.That(actions.Redo(), Is.SameAs(action), "The recorded edit must be the redone action.");
                Assert.That(
                    refreshCount,
                    Is.LessThanOrEqualTo(1),
                    "Reapplying 3 geometry instructions must batch into one environment rebuild; "
                    + $"RefreshPool(true) ran {refreshCount} times during Redo.");
                Assert.That(Collection.MapObjects[0], Is.SameAs(editedFirst));
                Assert.That(Collection.MapObjects[2], Is.SameAs(editedThird));
                Assert.That(Collection.MapObjects[4], Is.SameAs(editedFifth));
            }
            finally
            {
                context.OnBloomFogParamsChanged -= onGeometryRebuilt;
            }

            yield return null;
        }
    }
}
