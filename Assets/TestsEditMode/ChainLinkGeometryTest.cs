using Beatmap.Containers;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.Editor
{
    public class ChainLinkGeometryTest
    {
        // Beat Saber 1.44.1 BurstSliderNote / NoteCube mesh bounds are -0.04 to +0.04 on Y.
        private const float nativeBodyHeight = 0.08f;
        private const float tolerance = 0.0001f;

        [TestCase("Standard")]
        [TestCase("Simple")]
        public void StockLinkBodyMatchesNativeHeight(string modelName)
        {
            var model = AssetDatabase.LoadAssetAtPath<NoteModelSO>($"Assets/_Prefabs/MapEditor/Visuals/Notes/{modelName}.asset");
            var link = Object.Instantiate(model.BurstSliderLeft.Prefab);
            try
            {
                var renderers = link.GetComponentsInChildren<MeshRenderer>();
                Assert.That(renderers, Is.Not.Empty);
                foreach (var renderer in renderers)
                {
                    Assert.That(
                        renderer.bounds.size.y,
                        Is.EqualTo(nativeBodyHeight).Within(tolerance),
                        $"{modelName}/{renderer.name} body height");
                }
            }
            finally
            {
                Object.DestroyImmediate(link);
            }
        }

        [Test]
        public void DefaultLinkOutlineMatchesBodyHeight()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Prefabs/MapEditor/Beatmap/Chain.prefab");
            var chain = Object.Instantiate(prefab).GetComponent<ChainContainer>();
            try
            {
                var link = chain.Prefab;
                Assert.That(
                    link.OutlineController.Renderer.bounds.size.y,
                    Is.EqualTo(nativeBodyHeight).Within(tolerance),
                    "The default selection outline should fit the native-height link.");
                Assert.That(
                    link.ModelController.Renderers[0].bounds.size.y,
                    Is.EqualTo(nativeBodyHeight).Within(tolerance),
                    "The nested default model should retain its stock height.");
            }
            finally
            {
                Object.DestroyImmediate(chain.gameObject);
            }
        }
    }
}
