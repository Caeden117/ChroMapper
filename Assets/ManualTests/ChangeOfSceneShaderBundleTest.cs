using System.Collections;
using System.IO;
using NUnit.Framework;
using Tests.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace ManualTests
{
    public class ChangeOfSceneShaderBundleTest : ChangeOfSceneScaffoldingTestBase
    {
        [UnityTest]
        [PrebuildSetup(typeof(ChangeOfSceneShaderBundleSetup))]
        [Explicit("Compiles a shader-only AssetBundle to reproduce player variant stripping.")]
        public IEnumerator BuiltConcreteShaderRetainsAuthoredBraceVariant() =>
            CheckReducedScaffolding(useBuiltShader: true);
    }

    public class ChangeOfSceneShaderBundleSetup : IPrebuildSetup
    {
        public void Setup()
        {
            var output = PathUtils.Combine(Application.dataPath, "..", "..", "Scratch", "ChangeOfSceneScaffolding", "shader-bundle");
            Directory.CreateDirectory(output);
            NativeSimpleLitVariantBuilder.ValidateVariants();
            BuildPipeline.BuildAssetBundles(
                output,
                new[]
                {
                    new AssetBundleBuild
                    {
                        assetBundleName = "concrete",
                        assetNames = new[] { "Assets/_Graphics/Materials/Environments/Interscope/Concrete2.mat", NativeSimpleLitVariantBuilder.VariantsPath }
                    }
                },
                BuildAssetBundleOptions.ForceRebuildAssetBundle,
                EditorUserBuildSettings.activeBuildTarget);
        }
    }
}
