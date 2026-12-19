using Beatmap.Appearances;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Tests.Editor
{
    public class NativeShaderVariantsTest
    {
        private static NativeShaderVariants LoadCatalog() => new(
            AssetDatabase.LoadAssetAtPath<TextAsset>(
                "Assets/_Graphics/Shaders/ShaderLibrary/NativeSimpleLitVariants.json").text);

        [Test]
        public void EveryRetainedNativeCombinationResolvesWithoutLosingFeatures()
        {
            var catalog = LoadCatalog();
            foreach (var keywords in catalog.GetVariants())
                Assert.That(catalog.Resolve(keywords), Is.EquivalentTo(keywords), string.Join(" ", keywords));

        }

        [Test]
        public void BuildPreprocessingRejectsStaleSeedsWithoutRegeneratingThem()
        {
            var builder = new NativeSimpleLitVariantBuilder();
            Assert.DoesNotThrow(() => builder.OnPreprocessBuild(null));
            var seeds = AssetDatabase.LoadAssetAtPath<NativeShaderVariantSeeds>(NativeSimpleLitVariantBuilder.VariantsPath);
            var material = seeds.Materials[0];
            var previousInstancing = material.enableInstancing;
            material.enableInstancing = false;
            try
            {
                Assert.Throws<BuildFailedException>(() => builder.OnPreprocessBuild(null));
                Assert.That(material.enableInstancing, Is.False);
            }
            finally
            {
                material.enableInstancing = previousInstancing;
            }
        }

        [Test]
        public void UnsupportedConcreteRequestUsesNativeEmptyFallback()
        {
            Assert.That(
                LoadCatalog().Resolve(new[] { "DIFFUSE", "DIRT", "FOG", "REFLECTION_PROBE_BOX_PROJECTION" }),
                Is.Empty);
        }

        [Test]
        public void CompleteNativeDiffuseRequestKeepsFog()
        {
            var keywords = new[] { "DIFFUSE", "FOG", "MULTIPLY_REFLECTIONS", "REFLECTION_PROBE_BOX_PROJECTION" };
            Assert.That(LoadCatalog().Resolve(keywords), Is.EquivalentTo(keywords));
        }

    }
}
