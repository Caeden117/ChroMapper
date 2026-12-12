using System.Collections;
using System.IO;
using System.Linq;
using Beatmap.Containers;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    // Fixture source: "Heliov", mapped by Swifter (BeatSaver ID: 27ade).
    // The fixture keeps the opening rain and cliff, the beat-41 beam, and the fog changes
    // sampled at the valley, mountain, and powerline cuts. Heliov drives fog through AssignFogTrack.
    public class HeliovMapParityTest : TestBase
    {
        private bool animationsBeforeTest;
        private bool colorFakeWallsBeforeTest;
        private float playerCameraOffsetZBeforeTest;
        private UIMode uiMode;
        private CameraManager cameraManager;

        private static string FixturePath => Path.Combine(
            Application.dataPath,
            "Tests",
            "Fixtures",
            "HeliovEnvironmentFixture.json");

        protected override IEnumerator OnMapLoaded()
        {
            animationsBeforeTest = Settings.Instance.Animations;
            colorFakeWallsBeforeTest = Settings.Instance.ColorFakeWalls;
            playerCameraOffsetZBeforeTest = Settings.Instance.PlayerCameraOffsetZ;
            Settings.Instance.Animations = true;
            Settings.Instance.ColorFakeWalls = true;
            Settings.Instance.PlayerCameraOffsetZ = 0f;

            yield return TestUtils.ReloadMap(
                2,
                JSON.Parse(File.ReadAllText(FixturePath)),
                beatsPerMinute: 150,
                environmentName: "BTSEnvironment",
                songLengthSeconds: 215);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            uiMode = Object.FindAnyObjectByType<UIMode>();
            cameraManager = Object.FindAnyObjectByType<CameraManager>();
        }

        protected override void CleanupTestObjects()
        {
        }

        [SetUp]
        public void EnableReportedPreviewSettings()
        {
            Settings.Instance.Animations = true;
            Settings.Instance.ColorFakeWalls = true;
            Settings.Instance.PlayerCameraOffsetZ = 0f;
        }

        // RainWallsUseAuthoredColorInPlayingMode: the beat-7.5 rain obstacles have negative
        // duration but carry an explicit gray/transparent custom color. The editor's fake-wall
        // diagnostic tint must not replace that gameplay color when Playing renders the rain.
        [UnityTest]
        public IEnumerator RainWallsUseAuthoredColorInPlayingMode()
        {
            EnterPlayingMode();
            yield return SeekTo(7.5f);

            var rain = Object.FindObjectsByType<ObstacleContainer>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None)
                .FirstOrDefault(wall => wall.ObstacleData != null
                    && Mathf.Abs(wall.ObstacleData.JsonTime - 7.5f) < 0.0001f);
            Assert.That(rain, Is.Not.Null, "The first authored rain wall did not load.");
            Assert.That(rain.ObstacleData.Duration, Is.LessThan(0f));
            Assert.That(rain.ObstacleData.CustomColor, Is.Not.Null);
            var actual = rain.MpbController.Mpb.GetColor(Shader.PropertyToID("_Color"));
            var authored = rain.ObstacleData.CustomColor.Value;
            Assert.That(actual.r, Is.EqualTo(authored.r).Within(0.0001f));
            Assert.That(actual.g, Is.EqualTo(authored.g).Within(0.0001f));
            Assert.That(actual.b, Is.EqualTo(authored.b).Within(0.0001f));
            Assert.That(actual.a, Is.EqualTo(authored.a).Within(0.0001f));
        }

        // The opening cliff combines duplicated pillar geometry with an elevated camera and a fog height override.
        [UnityTest]
        public IEnumerator CliffSceneAtFirstNotesUsesFogTrackAndEnvironment()
        {
            EnterPlayingMode();
            yield return SeekTo(6.1f);

            var camera = cameraManager.CameraControllers[1].transform;
            Assert.That(camera.position.y, Is.GreaterThan(500f),
                "AssignPlayerToTrack did not move the camera to the elevated first-note cliff.");
            var constructed = Object.FindObjectsByType<GeometryContainer>(
                    FindObjectsInactive.Include,
                    FindObjectsSortMode.None)
                .Count(container => container.EnvironmentEnhancement?.Track?.StartsWith("blenderEnv0_") == true);
            Assert.That(constructed, Is.EqualTo(2),
                "The map's duplicated pillar scenery was not constructed from environment enhancements.");
            AssertFog(3e-06f, 200f, 277.73256f, "first-note cliff");
        }

        // ValleyAndMountainFogFollowAuthoredTrack covers both reported distant views. The beat-102
        // values place a 200-unit fog layer below the new valley camera; beat 454 moves the 300-unit
        // layer for the mountain visible at beat 457. A stale fog state hides distant scenery.
        [UnityTest]
        public IEnumerator ValleyAndMountainFogFollowAuthoredTrack()
        {
            EnterPlayingMode();
            yield return SeekTo(103f);
            AssertFog(1e-05f, 200f, -32.931479f, "beat-102 valley");

            yield return SeekTo(457f);
            AssertFog(3e-06f, 300f, 49.320374f, "beat-457 mountain");
        }

        // PowerlineWaterFogUsesBeat518Values: the water scene intentionally sets height to zero
        // and moves the fog start far below the camera while increasing attenuation. Dropping the
        // height/startY animation leaves an opaque fog plane in front of the powerlines.
        [UnityTest]
        public IEnumerator PowerlineWaterFogUsesBeat518Values()
        {
            EnterPlayingMode();
            yield return SeekTo(518.1f);
            AssertFog(1e-04f, 0f, -69765.12657f, "beat-518 powerline water");

            // The shared Heliov fixture must also restore the earlier cliff's fog on a reverse
            // seek; retaining the powerline layer would black out the opening after scrubbing.
            yield return SeekTo(6.1f);
            AssertFog(3e-06f, 200f, 277.73256f, "first-note cliff after reverse seek");
        }

        // Compare the same frame with and without Heliov's solidLaser5 beam so a bright fog
        // background cannot make a missing left segment pass the regression.
        [UnityTest]
        public IEnumerator Beat41LaserReachesLeftSideOfPlayingView()
        {
            EnterPlayingMode();
            yield return SeekTo(6.1f);
            yield return SeekTo(41.5f);

            var camera = cameraManager.CameraControllers[1].Camera;
            var enhancements = Object.FindObjectsByType<GeometryContainer>(FindObjectsSortMode.None)
                .Where(container => container.EnvironmentEnhancement?.Track == "solidLaser5")
                .ToArray();
            Assert.That(enhancements, Has.Length.EqualTo(1), "Expected one Heliov solidLaser5 environment enhancement.");
            var bindings = enhancements[0].GetComponents<Beatmap.Animations.ObjectAnimator>()
                .Where(animator => animator.enabled && animator.LocalTarget != null)
                .ToArray();
            Assert.That(bindings, Has.Length.EqualTo(1), "Expected one environment target bound to solidLaser5.");
            var controllers = bindings[0].LocalTarget.GetComponentsInChildren<ParametricBloomFogLightController>()
                .Where(controller => controller.BoxLight != null)
                .ToArray();
            Assert.That(controllers, Has.Length.EqualTo(1), "Expected one physical light on solidLaser5.");
            var beam = controllers[0];
            // The original clone order assigned light key 105 to solidLaser5. The fixture requests it directly.
            Assert.That(beam.BoxLight.Renderer, Is.Not.Null, "The authored beam has no physical beam.");
            Assert.That(beam.IsPhysical, Is.True,
                "The authored beam controller must classify its live BoxLight as physical — " +
                "a copied HasInitialized flag leaves hasBoxLight latched false and the beam dark.");
            var previousTarget = camera.targetTexture;
            var sceneTexture = new RenderTexture(1024, 512, 24, RenderTextureFormat.ARGB32);
            var withBeam = new Texture2D(1024, 512, TextureFormat.RGBA32, false);
            var withoutBeam = new Texture2D(1024, 512, TextureFormat.RGBA32, false);
            try
            {
                camera.targetTexture = sceneTexture;
                camera.Render();
                ReadRenderTexture(sceneTexture, withBeam);

                // Keep fog and every other light unchanged while measuring the box itself.
                beam.BoxLight.Renderer.enabled = false;
                try
                {
                    camera.Render();
                    ReadRenderTexture(sceneTexture, withoutBeam);
                }
                finally
                {
                    beam.BoxLight.Renderer.enabled = true;
                }

                var leftBeamMaxDifference = 0;
                var leftBeamPixelCount = 0;
                for (var y = 256; y < 450; y++)
                {
                    for (var x = 256; x < 512; x++)
                    {
                        var withColor = withBeam.GetPixel(x, y);
                        var withoutColor = withoutBeam.GetPixel(x, y);
                        var difference = Mathf.RoundToInt(255f * Mathf.Max(
                            withColor.r - withoutColor.r,
                            Mathf.Max(withColor.g - withoutColor.g, withColor.b - withoutColor.b)));
                        leftBeamMaxDifference = Mathf.Max(leftBeamMaxDifference, difference);
                        if (difference >= 8) leftBeamPixelCount++;
                    }
                }

                Assert.That(leftBeamMaxDifference, Is.GreaterThanOrEqualTo(8),
                    "The beat-41.5 physical beam should contribute visible pixels on the left side of the frame.");
                Assert.That(leftBeamPixelCount, Is.GreaterThan(12),
                    "The beat-41.5 beam should continue across the left sky, not stop in the upper right.");
            }
            finally
            {
                camera.targetTexture = previousTarget;
                Object.Destroy(sceneTexture);
                Object.Destroy(withBeam);
                Object.Destroy(withoutBeam);
            }
        }

        private static void ReadRenderTexture(RenderTexture source, Texture2D destination)
        {
            var previousActive = RenderTexture.active;
            try
            {
                RenderTexture.active = source;
                destination.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                destination.Apply();
            }
            finally
            {
                RenderTexture.active = previousActive;
            }
        }

        private static void AssertFog(float attenuation, float height, float startY, string view)
        {
            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            Assert.That(context, Is.Not.Null);
            Assert.That(context.Descriptor, Is.Not.Null);
            var fog = context.Descriptor.BloomFogParams;
            Assert.That(fog.Attenuation, Is.EqualTo(attenuation).Within(1e-09f),
                $"{view}: authored fog attenuation did not reach the descriptor.");
            Assert.That(fog.Height, Is.EqualTo(height).Within(0.001f),
                $"{view}: authored fog height did not reach the descriptor.");
            Assert.That(fog.StartY, Is.EqualTo(startY).Within(0.1f),
                $"{view}: authored fog start Y did not reach the descriptor.");
            Assert.That(Shader.GetGlobalFloat("_CustomFogAttenuation"),
                Is.EqualTo(attenuation).Within(1e-09f),
                $"{view}: fog attenuation did not reach the renderer.");
            Assert.That(Shader.GetGlobalFloat("_CustomFogHeightFogHeight"),
                Is.EqualTo(height).Within(0.001f),
                $"{view}: fog height did not reach the renderer.");
            Assert.That(Shader.GetGlobalFloat("_CustomFogHeightFogStartY"),
                Is.EqualTo(startY).Within(0.1f),
                $"{view}: fog start Y did not reach the renderer.");
        }

        private void EnterPlayingMode()
        {
            uiMode.SetUIMode(UIModeType.Playing, false);
            cameraManager.SelectCamera(CameraType.Playing);
        }

        private static IEnumerator SeekTo(float beat)
        {
            Object.FindAnyObjectByType<AudioTimeSyncController>().MoveToJsonTime(beat);
            yield return null;
            yield return null;
        }

        // Restore preview mode and settings even after a failed assertion; otherwise the next
        // mapper scene Start runs with a stale Playing camera and can hang the Unity test runner.
        [UnityTearDown]
        public IEnumerator RestoreEditingMode()
        {
            if (uiMode != null)
            {
                uiMode.SetUIMode(UIModeType.Normal, false);
            }

            if (cameraManager != null)
            {
                cameraManager.SelectCamera(CameraType.Editing);
            }

            Settings.Instance.Animations = animationsBeforeTest;
            Settings.Instance.ColorFakeWalls = colorFakeWallsBeforeTest;
            Settings.Instance.PlayerCameraOffsetZ = playerCameraOffsetZBeforeTest;
            yield break;
        }

        // Clear the full Heliov fixture after the class so later tests get their ordinary shared map.
        [UnityOneTimeTearDown]
        public IEnumerator RestoreEmptySharedMap()
        {
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
