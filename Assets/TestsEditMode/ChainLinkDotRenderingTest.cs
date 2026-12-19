using Beatmap.Containers;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.Editor
{
    public class ChainLinkDotRenderingTest
    {
        [TestCase(false)]
        [TestCase(true)]
        public void LinkDotHasNativeWhiteBoostOverOrange(bool enableFog)
        {
            const int size = 128;
            const int probeLayer = 30;
            var chain = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_Prefabs/MapEditor/Beatmap/Chain.prefab")).GetComponent<ChainContainer>();
            var dot = chain.Prefab.DotMpbController.gameObject;
            var cameraObject = new GameObject("Chain dot render probe");
            var camera = cameraObject.AddComponent<Camera>();
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var image = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var previousActive = RenderTexture.active;
            var preview = Shader.IsKeywordEnabled("CM_PREVIEW_MODE");
            var fog = Shader.IsKeywordEnabled("BLOOM_FOG");
            var previousBoost = Shader.GetGlobalFloat("_BaseColorBoost");
            var previousThreshold = Shader.GetGlobalFloat("_BaseColorBoostThreshold");
            var previousAttenuation = Shader.GetGlobalFloat("_CustomFogAttenuation");
            var previousOffset = Shader.GetGlobalFloat("_CustomFogOffset");
            var previousPrePass = Shader.GetGlobalTexture("_BloomPrePassTexture");
            var previousRatio = Shader.GetGlobalVector("_CustomFogTextureToScreenRatio");
            try
            {
                // The native glow adds squared texture alpha * fog transmittance * base boost to all three channels.
                chain.Prefab.gameObject.SetActive(true);
                dot.layer = probeLayer;
                camera.enabled = false;
                camera.cullingMask = 1 << probeLayer;
                camera.orthographic = true;
                camera.orthographicSize = 0.064f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.42f, 0.08f, 0f, 1f);
                camera.transform.SetPositionAndRotation(
                    enableFog
                        ? dot.transform.position - Vector3.forward * Mathf.Sqrt(52f)
                        : dot.transform.position - Vector3.forward,
                    Quaternion.identity);
                camera.targetTexture = target;
                chain.Nodes.Add(chain.Prefab);
                chain.SetNodeColor(0, Color.blue);
                chain.Prefab.DotMpbController.ApplyChanges();
                Shader.EnableKeyword("CM_PREVIEW_MODE");
                if (enableFog)
                {
                    Shader.EnableKeyword("BLOOM_FOG");
                    Shader.SetGlobalFloat("_CustomFogAttenuation", 1f);
                    Shader.SetGlobalFloat("_CustomFogOffset", 0f);
                    Shader.SetGlobalTexture("_BloomPrePassTexture", Texture2D.blackTexture);
                    Shader.SetGlobalVector("_CustomFogTextureToScreenRatio", Vector4.one);
                }
                else
                {
                    Shader.DisableKeyword("BLOOM_FOG");
                }
                Shader.SetGlobalFloat("_BaseColorBoostThreshold", 0f);
                Shader.SetGlobalFloat("_BaseColorBoost", 0f);
                var unboosted = Render(camera, target, image);
                Shader.SetGlobalFloat("_BaseColorBoost", 1f);
                var boosted = Render(camera, target, image);

                var center = size / 2 + size * (size / 2);
                var shoulder = center + 19;
                // Neither the orange surface nor the black fog contributes blue.
                var coverageTimesTransmittance = unboosted[shoulder].b;
                Assert.That(unboosted[center].b, Is.EqualTo(enableFog ? 0.25f : 1f).Within(0.005f),
                    "The probe should see the opaque native-size core and the expected fog transmittance.");
                Assert.That(coverageTimesTransmittance, Is.InRange(0.025f, 0.25f),
                    "The shoulder should sample the baked texture falloff of a 0.1-unit quad.");
                TestContext.WriteLine($"Shoulder white boost: RGB delta ({boosted[shoulder].r - unboosted[shoulder].r:F4}, "
                    + $"{boosted[shoulder].g - unboosted[shoulder].g:F4}, {boosted[shoulder].b - unboosted[shoulder].b:F4}); "
                    + $"expected {coverageTimesTransmittance:F4} per channel.");
                Assert.That(boosted[shoulder].b - unboosted[shoulder].b,
                    Is.EqualTo(coverageTimesTransmittance).Within(0.003f), "The baked shoulder must get its native white boost.");
                Assert.That(boosted[shoulder].r - unboosted[shoulder].r, Is.EqualTo(coverageTimesTransmittance).Within(0.003f));
                Assert.That(boosted[shoulder].g - unboosted[shoulder].g, Is.EqualTo(coverageTimesTransmittance).Within(0.003f));
            }
            finally
            {
                if (!preview)
                    Shader.DisableKeyword("CM_PREVIEW_MODE");
                if (fog)
                    Shader.EnableKeyword("BLOOM_FOG");
                else
                    Shader.DisableKeyword("BLOOM_FOG");
                Shader.SetGlobalFloat("_BaseColorBoost", previousBoost);
                Shader.SetGlobalFloat("_BaseColorBoostThreshold", previousThreshold);
                Shader.SetGlobalFloat("_CustomFogAttenuation", previousAttenuation);
                Shader.SetGlobalFloat("_CustomFogOffset", previousOffset);
                Shader.SetGlobalTexture("_BloomPrePassTexture", previousPrePass);
                Shader.SetGlobalVector("_CustomFogTextureToScreenRatio", previousRatio);
                RenderTexture.active = previousActive;
                Object.DestroyImmediate(chain.gameObject);
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(image);
            }
        }

        private static Color[] Render(Camera camera, RenderTexture target, Texture2D image)
        {
            camera.Render();
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            image.Apply();
            return image.GetPixels();
        }
    }
}
