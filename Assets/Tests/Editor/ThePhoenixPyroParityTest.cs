using System;
using System.Collections;
using System.IO;
using System.Linq;
using Beatmap.Containers;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    // Fixture source: "The Phoenix" Standard Expert+ by Kival Evan (BeatSaver ID: 3d69b, map hash
    // 5ae35050958bc813d9f8a095af6a17e74c67c9e0744a7ada25111c92842d3e64). The b204 reduction keeps
    // lighting history/next records and every enhancement definition.
    public class ThePhoenixPyroParityTest : TestBase
    {
        private const int CaptureWidth = 1024;
        private const int CaptureHeight = 576;

        private bool previousAnimations;
        private bool previousBloom;
        private float previousCameraOffset;
        private float previousCameraFov;
        private UIMode uiMode;
        private CameraManager cameras;
        private Camera camera;
        private DeterministicPlaybackClock playback;
        private string captureDirectory;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousBloom = Settings.Instance.Bloom;
            previousCameraOffset = Settings.Instance.PlayerCameraOffsetZ;
            previousCameraFov = Settings.Instance.PlayerCameraFOV;
            ConfigurePreview();
            var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
            {
                Difficulty = "ExpertPlus",
                NoteJumpSpeed = 15.432f,
                NoteStartBeatOffset = -0.483f,
                LightshowFileName = "MissingTestLightshow.dat",
                CustomColorLeft = new Color(1f, .498f, 0f),
                CustomColorRight = new Color(0f, .5294f, 1f),
                CustomEnvColorLeft = new Color(.75f, .12f, .162f),
                CustomEnvColorRight = new Color(.95f, .582f, .1615f),
                CustomEnvColorBoostLeft = new Color(.8941f, .1608f, .749f),
                CustomEnvColorBoostRight = new Color(.1961f, .5843f, .7961f),
                CustomColorObstacle = new Color(.902f, .4471f, .0667f)
            };
            difficulty.CustomSuggestions.Add("Chroma");

            var fixturePath = PathUtils.Combine(
                Application.dataPath,
                "Tests",
                "Fixtures",
                "ThePhoenixPyroFixture.json");
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(File.ReadAllText(fixturePath)),
                beatsPerMinute: 138f,
                environmentName: "PyroEnvironment",
                songLengthSeconds: 245,
                difficultyInfo: difficulty);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            captureDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "PhoenixParity",
                "cm-render",
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
            uiMode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
        }

        [SetUp]
        public void ConfigurePreview()
        {
            Settings.Instance.Animations = true;
            Settings.ApplyOptionByName(nameof(Settings.Bloom), true);
            Settings.Instance.PlayerCameraOffsetZ = 0f;
            Settings.Instance.PlayerCameraFOV = 90f;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator FallOutBoyLogoContributesRedAtBeatOnePointTwoFive()
        {
            yield return BeginPlayback(1.25f);
            camera = cameras.SelectedCameraController.Camera;

            var marker = Object.FindAnyObjectByType<BeatmapRuntimeContext>().Descriptor.ChromaIDMarkers
                .Single(m => m.ChromaID == "PyroEnvironment.[0]Environment.[28]PyroLogo");
            var renderer = marker.GetComponent<MeshRenderer>();
            var pass = marker.GetComponent<BloomPrePassBackgroundNonLightRenderer>();
            Assert.That(renderer, Is.Not.Null);
            Assert.That(pass, Is.Not.Null);
            var rgb = MeasureContribution("b1.250-fob", new Renderer[] { renderer }, new Behaviour[] { pass });
            Assert.That(rgb.x, Is.GreaterThan(8f), "The animated logo must be visible at b1.250.");
            Assert.That(
                Mathf.Max(rgb.y, rgb.z),
                Is.LessThan(rgb.x * .65f),
                $"The FoB logo should contribute red, not a neutral tint, at b1.250; delta RGB={rgb}.");

            var light = marker.GetComponent<MaterialLightController>();
            var properties = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(properties);
            var actual = properties.GetColor(light.Property);
            var expected = renderer.sharedMaterial.GetColor(light.Property);
            Assert.That(actual.r, Is.EqualTo(expected.r).Within(.0001f));
            Assert.That(actual.g, Is.EqualTo(expected.g).Within(.0001f));
            Assert.That(actual.b, Is.EqualTo(expected.b).Within(.0001f));
            Assert.That(actual.a, Is.GreaterThan(0f).And.LessThan(1f), "The basic light should animate only material alpha.");
        }

        [UnityTest]
        public IEnumerator PhoenixOpaqueLightsContributeRedDuringOnset([Values(199.468f, 199.515f)] float beat)
        {
            yield return BeginPlayback(199.40f);
            yield return Sample(beat);
            camera = cameras.SelectedCameraController.Camera;

            var targets = Object.FindAnyObjectByType<GeometryGridContainer>().LoadedContainers.Values
                .OfType<GeometryContainer>()
                .Where(g => g.EnvironmentEnhancement.Geometry != null && g.EnvironmentEnhancement.LightType == 1)
                .ToArray();
            Assert.That(targets.Length, Is.EqualTo(383), "The authored Pyro OpaqueLight geometry set changed.");
            var controllers = new ParametricBloomFogLightController[targets.Length];
            var renderers = new Renderer[targets.Length];
            var fog = new Behaviour[targets.Length];
            for (var index = 0; index < targets.Length; index++)
            {
                var controller = targets[index].GetComponentInChildren<ParametricBloomFogLightController>(true);
                Assert.That(controller, Is.Not.Null, $"Phoenix opaque light {index} lost its light controller.");
                Assert.That(controller.BoxLight, Is.Not.Null, $"Phoenix opaque light {index} lost its box light.");
                Assert.That(controller.BoxLight.Renderer, Is.Not.Null,
                    $"Phoenix opaque light {index} lost its box renderer.");
                Assert.That(controller.BloomFog, Is.Not.Null, $"Phoenix opaque light {index} lost its bloom fog.");
                controllers[index] = controller;
                renderers[index] = controller.BoxLight.Renderer;
                fog[index] = controller.BloomFog;
            }

            var diagnosticIndex = Array.FindIndex(
                targets, target => target.EnvironmentEnhancement.TrackNames.Contains("3"));
            Assert.That(diagnosticIndex, Is.GreaterThanOrEqualTo(0));
            var diagnostic = targets[diagnosticIndex];
            var diagnosticController = controllers[diagnosticIndex];
            var diagnosticBlock = new MaterialPropertyBlock();
            diagnosticController.BoxLight.Renderer.GetPropertyBlock(diagnosticBlock);
            TestContext.WriteLine(
                $"[PhoenixParity] phoenix track sample: name={diagnosticController.name} " +
                $"tracks=[{string.Join(", ", diagnostic.EnvironmentEnhancement.TrackNames)}] " +
                $"mpbColor={diagnosticBlock.GetColor("_Color")} controllerColor={diagnosticController.Color} " +
                $"colorAlphaMultiplier={diagnosticController.ColorAlphaMultiplier} " +
                $"bloomFogIntensityMultiplier={diagnosticController.BloomFogIntensityMultiplier}");

            var rgb = MeasureContribution(
                FormattableString.Invariant($"b{beat:F3}-phoenix"), renderers, fog);
            Assert.That(
                rgb.x,
                Is.GreaterThan(beat > 199.5f ? 110f : 24f),
                $"The Phoenix must contribute a bright red glow at b{beat:F3}; delta RGB={rgb}.");
            Assert.That(
                Mathf.Max(rgb.y, rgb.z),
                Is.LessThan(rgb.x * .68f),
                $"Expected red, not a pale-orange contribution at b{beat:F3}; delta RGB={rgb}.");

            var color = diagnosticController.Color;
            Assert.That(color.r, Is.EqualTo(1f).Within(.0001f));
            Assert.That(color.g, Is.EqualTo(.328878045f).Within(.0001f));
            Assert.That(color.b, Is.EqualTo(0f).Within(.0001f));
            var expectedAlpha = 1.2f * (beat - 199.4375f) / (199.625f - 199.4375f);
            Assert.That(color.a, Is.EqualTo(expectedAlpha).Within(.002f));
        }

        private IEnumerator BeginPlayback(float beat)
        {
            uiMode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            playback = new DeterministicPlaybackClock(Object.FindAnyObjectByType<AudioTimeSyncController>());
            playback.StartAtJsonTime(beat);
            yield return null;
            yield return null;
        }

        private IEnumerator Sample(float beat)
        {
            playback.AdvanceToJsonTime(beat);
            yield return null;
            yield return null;
        }

        private Vector3 MeasureContribution(
            string stem, Renderer[] subject, Behaviour[] auxiliary)
        {
            var with = Capture(camera, stem + "-with");
            var disabledRenderers = new Renderer[subject.Length];
            var disabledBehaviours = new Behaviour[auxiliary.Length];
            var disabledRendererCount = 0;
            var disabledBehaviourCount = 0;
            Color32[] without;
            try
            {
                foreach (var renderer in subject)
                {
                    if (renderer == null || !renderer.enabled)
                        continue;

                    renderer.enabled = false;
                    disabledRenderers[disabledRendererCount++] = renderer;
                }

                foreach (var behaviour in auxiliary)
                {
                    if (behaviour == null || !behaviour.enabled)
                        continue;

                    behaviour.enabled = false;
                    disabledBehaviours[disabledBehaviourCount++] = behaviour;
                }

                without = Capture(camera, stem + "-without");
            }
            finally
            {
                for (var index = 0; index < disabledRendererCount; index++)
                    disabledRenderers[index].enabled = true;

                for (var index = 0; index < disabledBehaviourCount; index++)
                    disabledBehaviours[index].enabled = true;
            }

            return MeasureTopDelta(with, without, stem);
        }

        private static Vector3 MeasureTopDelta(Color32[] with, Color32[] without, string stem)
        {
            var deltas = new Vector3[with.Length];
            var secondary = new float[with.Length];
            var changedPixels = 0;
            var redPixels = 0;
            var greenPixels = 0;
            var bluePixels = 0;
            for (var index = 0; index < with.Length; index++)
            {
                var delta = new Vector3(
                    Mathf.Max(0, with[index].r - without[index].r),
                    Mathf.Max(0, with[index].g - without[index].g),
                    Mathf.Max(0, with[index].b - without[index].b));
                deltas[index] = delta;
                secondary[index] = delta.x + delta.y + delta.z;
                if (delta.x > 0f) redPixels++;
                if (delta.y > 0f) greenPixels++;
                if (delta.z > 0f) bluePixels++;
                if (delta != Vector3.zero) changedPixels++;
            }

            var order = new int[with.Length];
            for (var index = 0; index < order.Length; index++)
                order[index] = index;

            Array.Sort(order, (a, b) =>
            {
                var comparison = deltas[b].x.CompareTo(deltas[a].x);
                return comparison != 0 ? comparison : secondary[b].CompareTo(secondary[a]);
            });

            var sampleCount = Math.Min(32, order.Length);
            var sum = Vector3.zero;
            for (var index = 0; index < sampleCount; index++)
                sum += deltas[order[index]];

            var result = sum / sampleCount;

            TestContext.WriteLine(
                $"[PhoenixParity] {stem}: delta RGB=({result.x:F2},{result.y:F2},{result.z:F2}) " +
                $"changedPixels={changedPixels} redPixels={redPixels} greenPixels={greenPixels} " +
                $"bluePixels={bluePixels}");
            return result;
        }

        private Color32[] Capture(Camera camera, string name)
        {
            var previousTarget = camera.targetTexture;
            var previousActive = RenderTexture.active;
            var target = new RenderTexture(CaptureWidth, CaptureHeight, 24, RenderTextureFormat.ARGB32);
            var texture = new Texture2D(CaptureWidth, CaptureHeight, TextureFormat.RGBA32, false);
            try
            {
                camera.targetTexture = target;
                Render(camera);
                RenderTexture.active = target;
                texture.ReadPixels(new Rect(0, 0, CaptureWidth, CaptureHeight), 0, 0);
                texture.Apply();
                Directory.CreateDirectory(captureDirectory);
                File.WriteAllBytes(PathUtils.Combine(captureDirectory, name + ".png"), texture.EncodeToPNG());
                return texture.GetPixels32();
            }
            finally
            {
                camera.targetTexture = previousTarget;
                RenderTexture.active = previousActive;
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(target);
            }
        }

        private static void Render(Camera camera)
        {
            var unexpected = new System.Collections.Generic.List<string>();
            void CheckRenderLog(string message, string stackTrace, LogType type)
            {
                if (type != LogType.Assert && type != LogType.Error && type != LogType.Exception)
                    return;

                if (type == LogType.Assert && message is
                    "Instancing: Property '_EmissionGradientIntensity' shares the same constant buffer offset with '_SpectrogramData'. Ignoring." or
                    "Instancing: Property '_SDFNoiseIntensity' shares the same constant buffer offset with '_EmissionGradientIntensity'. Ignoring." or
                    "Instancing: Property '_SDFNoiseScale' shares the same constant buffer offset with '_SDFNoiseIntensity'. Ignoring." or
                    "Instancing: Property '_DistortionStrength' shares the same constant buffer offset with '_SDFNoiseScale'. Ignoring.")
                    return;

                unexpected.Add($"{type}: {message}\n{stackTrace}");
            }

            // Unity reports these specific Pyro instancing conflicts on offscreen renders.
            // Keep all other capture errors visible to the test.
            var previousIgnore = LogAssert.ignoreFailingMessages;
            Application.logMessageReceived += CheckRenderLog;
            try
            {
                LogAssert.ignoreFailingMessages = true;
                camera.Render();
            }
            finally
            {
                Application.logMessageReceived -= CheckRenderLog;
                LogAssert.ignoreFailingMessages = previousIgnore;
            }

            Assert.That(unexpected, Is.Empty, string.Join("\n", unexpected));
        }

        [UnityTearDown]
        public IEnumerator RestorePreview()
        {
            playback?.Dispose();
            playback = null;
            if (uiMode != null)
                uiMode.SetUIMode(UIModeType.Normal, false);

            if (cameras != null)
                cameras.SelectCamera(CameraType.Editing);

            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.PlayerCameraOffsetZ = previousCameraOffset;
            Settings.Instance.PlayerCameraFOV = previousCameraFov;
            Settings.ApplyOptionByName(nameof(Settings.Bloom), previousBloom);
            yield break;
        }

        [UnityOneTimeTearDown]
        public IEnumerator RestoreSharedMap()
        {
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
