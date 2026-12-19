using System.Collections;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    // Nutella (BeatSaver 5512e) ColliderEnvironment beat 140-142: the inner pentagon lasers idle at
    // brightness 0.02 with the HDR orange custom color [12, 7, 0], so the distant beams only render
    // through the deep mip levels of LaserGlowSprite1. Beat Saber imports that sprite with
    // borderMipMap enabled, which collapses deep-mip alpha to the transparent border and fades those
    // distant low-brightness lasers into the fog instead of leaving visible lines.
    // Fixture: only the groups 7-12 beat-140 box events needed for the beat-142.296 laser state,
    // spectral custom data stripped because the test loads no audio.
    public class ColliderLaserMipmapTest : BasicEventChunkingTestBase
    {
        private const string fixtureEnvironment = "ColliderEnvironment";
        private const float fixtureBpm = 126f;
        private const int fixtureSongLengthSeconds = 90;
        private const int innerLaserGroupRight = 12;
        private const float observeBeat = 142.296f;
        private const float laserBeamLengthMeters = 150f;
        private const int captureWidth = 2560;
        private const int captureHeight = 1440;

        private bool previousAnimations;
        private bool capturedAnimations;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            capturedAnimations = true;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator LaserGlowSpriteMip5CollapsesToBorderAlpha()
        {
            yield return ReloadNutellaLaserMap();
            var laser = ColliderLaserReflectionTest.FindInnerLaserReflections()
                .FirstOrDefault(candidate => candidate.MainParametricLight.Light.Type == innerLaserGroupRight);
            Assert.That(laser, Is.Not.Null, "no group-12 inner laser found in ColliderEnvironment.");
            var texture = laser.MainParametricLight.Light.SpriteLight.Renderer.sharedMaterial.mainTexture as Texture2D;
            Assert.That(texture, Is.Not.Null, "group-12 inner laser sprite material has no readable main texture.");
            Assert.That(texture.name, Is.EqualTo("LaserGlowSprite1"), "unexpected inner laser glow sprite.");
            Assert.That(texture.width, Is.EqualTo(64), "LaserGlowSprite1 width changed; mip expectations no longer apply.");
            Assert.That(texture.height, Is.EqualTo(128), "LaserGlowSprite1 height changed; mip expectations no longer apply.");

            var mip4MaxAlpha = SampleBlittedMaxAlpha(texture, 4, 8);
            var mip5MaxAlpha = SampleBlittedMaxAlpha(texture, 2, 4);
            Assert.That(
                mip4MaxAlpha,
                Is.GreaterThan(0.50f),
                $"mip 4 (4x8) max alpha {mip4MaxAlpha.ToString("R", CultureInfo.InvariantCulture)} must retain the glow "
                + $"(native 168/255); mip 5 max alpha {mip5MaxAlpha.ToString("R", CultureInfo.InvariantCulture)}.");
            Assert.That(
                mip5MaxAlpha,
                Is.LessThan(0.05f),
                $"mip 5 (2x4) max alpha {mip5MaxAlpha.ToString("R", CultureInfo.InvariantCulture)} must collapse to the "
                + "transparent border (native 4/255); borderMipMap disabled leaves ~0.34 and keeps distant thin lasers visible. "
                + $"mip 4 max alpha {mip4MaxAlpha.ToString("R", CultureInfo.InvariantCulture)}.");
        }

        [UnityTest]
        public IEnumerator LowBrightnessHdrColliderPentagonLasersFadeIntoFogAtDistance()
        {
            yield return ReloadNutellaLaserMap();
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            Assert.That(atsc, Is.Not.Null, "AudioTimeSyncController missing.");
            Assert.That(uiMode, Is.Not.Null, "UIMode missing.");
            Assert.That(cameraManager, Is.Not.Null, "CameraManager missing.");
            var lasers = ColliderLaserReflectionTest.FindInnerLaserReflections()
                .Where(candidate => candidate.MainParametricLight.Light.Type == innerLaserGroupRight)
                .ToList();
            var nearLaser = lasers.FirstOrDefault(candidate => candidate.MainParametricLight.Light.ID == 6);
            var farLaser = lasers.FirstOrDefault(candidate => candidate.MainParametricLight.Light.ID == 4);
            Assert.That(nearLaser, Is.Not.Null, "group-12 id-6 lower-left laser missing.");
            Assert.That(farLaser, Is.Not.Null, "group-12 id-4 upper-left laser missing.");

            atsc.MoveToJsonTime(observeBeat);
            uiMode.SetUIMode(UIModeType.Playing, false);
            cameraManager.SelectCamera(CameraType.Playing);
            yield return null;
            yield return null;

            var cam = cameraManager.SelectedCameraController.Camera;
            var nearEnd = nearLaser.transform.position + nearLaser.transform.up * laserBeamLengthMeters;
            var farEnd = farLaser.transform.position + farLaser.transform.up * laserBeamLengthMeters;

            var target = new RenderTexture(captureWidth, captureHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            target.antiAliasing = 4;
            var image = new Texture2D(captureWidth, captureHeight, TextureFormat.RGBA32, false);
            var previousTarget = cam.targetTexture;
            var previousFieldOfView = cam.fieldOfView;
            var previousPosition = cam.transform.position;
            var previousRotation = cam.transform.rotation;
            var previousActive = RenderTexture.active;
            Vector2 nearPixel;
            Vector2 farPixel;
            float nearDeltaR;
            float farDeltaR;
            try
            {
                cam.targetTexture = target;
                cam.fieldOfView = 100f;
                cam.transform.position = new Vector3(0f, 1.7f, 0f);
                cam.transform.rotation = Quaternion.identity;
                cam.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, captureWidth, captureHeight), 0, 0);
                image.Apply();
                var pixels = image.GetPixels32();
                var nearP0 = ViewportPixel(cam.WorldToViewportPoint(nearEnd));
                var nearP1 = ViewportPixel(cam.WorldToViewportPoint(
                    nearLaser.transform.position + nearLaser.transform.up * (laserBeamLengthMeters + 10f)));
                var farP0 = ViewportPixel(cam.WorldToViewportPoint(farEnd));
                var farP1 = ViewportPixel(cam.WorldToViewportPoint(
                    farLaser.transform.position + farLaser.transform.up * (laserBeamLengthMeters + 10f)));
                nearDeltaR = MeasureBeamSpikeR(pixels, nearP0, nearP1);
                farDeltaR = MeasureBeamSpikeR(pixels, farP0, farP1);
                nearPixel = nearP0;
                farPixel = farP0;
            }
            finally
            {
                cam.targetTexture = previousTarget;
                cam.fieldOfView = previousFieldOfView;
                cam.transform.position = previousPosition;
                cam.transform.rotation = previousRotation;
                RenderTexture.active = previousActive;
                Object.DestroyImmediate(image);
                Object.DestroyImmediate(target);
            }

            var geometry = $"nearEnd={nearEnd} farEnd={farEnd} nearPixel={nearPixel} farPixel={farPixel} "
                + $"nearPos={nearLaser.transform.position} nearUp={nearLaser.transform.up} "
                + $"farPos={farLaser.transform.position} farUp={farLaser.transform.up} "
                + $"nearDeltaR={nearDeltaR.ToString("R", CultureInfo.InvariantCulture)} "
                + $"farDeltaR={farDeltaR.ToString("R", CultureInfo.InvariantCulture)}";
            Assert.That(
                nearDeltaR,
                Is.GreaterThan(0.15f),
                $"the near lower-left laser beam must keep a clear visible spike. {geometry}");
            Assert.That(
                farDeltaR,
                Is.LessThan(0.04f),
                $"the distant upper-left laser must collapse into the fog; borderMipMap disabled leaves a ~0.12 line. {geometry}");
        }

        private static Vector2 ViewportPixel(Vector3 viewport) =>
            new(viewport.x * captureWidth, viewport.y * captureHeight);

        // Symmetric perpendicular cross-section across the beam: the BloomFog radial gradient is locally
        // linear, so averaging the two ±12px background samples cancels it and isolates the beam spike.
        private static float MeasureBeamSpikeR(Color32[] pixels, Vector2 p0, Vector2 p1)
        {
            var normal = new Vector2(-(p1.y - p0.y), p1.x - p0.x).normalized;
            var peak = 0f;
            var peakOffset = 0f;
            for (var t = -6; t <= 6; t++)
            {
                var sample = p0 + normal * t;
                var value = SampleR(pixels, Mathf.RoundToInt(sample.x), Mathf.RoundToInt(sample.y));
                if (value > peak)
                {
                    peak = value;
                    peakOffset = t;
                }
            }

            var peakCenter = p0 + normal * peakOffset;
            var plus = peakCenter + normal * 12f;
            var minus = peakCenter - normal * 12f;
            var background = 0.5f * (SampleR(pixels, Mathf.RoundToInt(plus.x), Mathf.RoundToInt(plus.y))
                + SampleR(pixels, Mathf.RoundToInt(minus.x), Mathf.RoundToInt(minus.y)));
            return peak - background;
        }

        private static float SampleR(Color32[] pixels, int x, int y)
        {
            if (x < 0 || x >= captureWidth || y < 0 || y >= captureHeight)
                return 0f;

            return pixels[(y * captureWidth) + x].r / 255f;
        }

        // Stretching the 64x128 sprite across a render target sized like one mip level makes the GPU's
        // automatic mip selection sample exactly that mip, so the readback measures the imported mip chain.
        private static float SampleBlittedMaxAlpha(Texture2D texture, int width, int height)
        {
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.filterMode = FilterMode.Point;
            var readback = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var previousActive = RenderTexture.active;
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                readback.Apply();
                var pixels = readback.GetPixels32();
                var maxAlpha = 0;
                foreach (var pixel in pixels)
                {
                    if (pixel.a > maxAlpha)
                        maxAlpha = pixel.a;
                }

                return maxAlpha / 255f;
            }
            finally
            {
                RenderTexture.active = previousActive;
                Object.DestroyImmediate(readback);
                Object.DestroyImmediate(target);
            }
        }

        private static IEnumerator ReloadNutellaLaserMap() =>
            TestUtils.ReloadMap(
                3,
                JSON.Parse(MinimalNutellaLaserJson),
                ColliderLaserReflectionTest.MinimalEditorState(),
                fixtureBpm,
                fixtureEnvironment,
                fixtureSongLengthSeconds);

        [UnityTearDown]
        public IEnumerator RestoreAfterColliderLaserMipmapTest()
        {
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            if (atsc != null)
            {
                atsc.enabled = true;
                if (atsc.IsPlaying)
                    atsc.CancelPlaying();
            }

            var uiMode = Object.FindAnyObjectByType<UIMode>();
            if (uiMode != null)
                uiMode.SetUIMode(UIModeType.Normal, false);

            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            if (cameraManager != null && cameraManager.SelectedCameraController != null)
                cameraManager.SelectCamera(CameraType.Editing);

            if (capturedAnimations)
            {
                Settings.Instance.Animations = previousAnimations;
                capturedAnimations = false;
            }

            TearDownVirtualInput();

            if (SceneManager.GetActiveScene().name.StartsWith("03"))
            {
                yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
                TestUtils.CaptureCurrentMapAsSharedBaseline();
            }
        }

        private const string MinimalNutellaLaserJson =
            @"{""version"":""3.3.0"",""bpmEvents"":[{""b"":0,""m"":126}],""lightColorEventBoxGroups"":[{""b"":140,""g"":7,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""r"":0,""t"":1,""b"":0,""i"":0,""e"":[{""b"":0,""c"":0,""s"":0,""i"":0,""f"":0,""sb"":0.5,""sf"":0,""customData"":{""color"":[0.265,0,0.529]}}]}]},{""b"":140,""g"":8,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""r"":0,""t"":1,""b"":0,""i"":0,""e"":[{""b"":0,""c"":0,""s"":0,""i"":0,""f"":0,""sb"":0.5,""sf"":0,""customData"":{""color"":[0.265,0,0.529]}}]}]},{""b"":140,""g"":11,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""r"":0,""t"":1,""b"":0,""i"":0,""e"":[{""b"":0,""c"":0,""s"":0.02,""i"":0,""f"":0,""sb"":1,""sf"":0,""customData"":{""color"":[20,20,23]}},{""b"":2,""c"":0,""s"":0.02,""i"":1,""f"":0,""sb"":1,""sf"":0,""customData"":{""color"":[12,7,0]}}]}]},{""b"":140,""g"":12,""e"":[{""f"":{""f"":2,""p"":0,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""r"":0,""t"":1,"
            + @"""b"":0,""i"":0,""e"":[{""b"":0,""c"":0,""s"":0.02,""i"":0,""f"":0,""sb"":1,""sf"":0,""customData"":{""color"":[20,20,23]}},{""b"":2,""c"":0,""s"":0.02,""i"":1,""f"":0,""sb"":1,""sf"":0,""customData"":{""color"":[12,7,0]}}]},{""f"":{""f"":2,""p"":1,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""r"":0,""t"":1,""b"":0,""i"":0,""e"":[{""b"":0,""c"":0,""s"":0.02,""i"":0,""f"":0,""sb"":1,""sf"":0,""customData"":{""color"":[20,20,23]}},{""b"":2,""c"":0,""s"":0.02,""i"":1,""f"":0,""sb"":1,""sf"":0,""customData"":{""color"":[12,7,0]}}]}]}],""lightRotationEventBoxGroups"":[{""b"":140,""g"":7,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,"
            + @"""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]}]},{""b"":140,""g"":8,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]}]},{""b"":140,""g"":9,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""r"":60,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""r"":30,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"""
            + @":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":72,""t"":2,""b"":1,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0},{""b"":31.969,""r"":0,""o"":0,""e"":0,""l"":4,""p"":0}]}]},{""b"":140,""g"":10,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""r"":60,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""r"":30,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":72,""t"":2,""b"":1,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0},{""b"":31.969,""r"":0,""o"":0,""e"":0,""l"":4,""p"":0}]}]},{""b"":140,""g"":11,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]"
            + @"},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]}]},{""b"":140,""g"":12,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""r"":0,""o"":0,""e"":-1,""l"":0,""p"":0}]}]}],""lightTranslationEventBoxGroups"":[{""b"":140,""g"":7,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,"""
            + @"s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-0.7}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":0.475}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":54}]}]},{""b"":140,""g"":8,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-0.7}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":0.475}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":54}]}]},{""b"":140,""g"":9,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,"""
            + @"r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-5}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-1}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":18.11}]}]},{""b"":140,""g"":10,""e"":[{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-5}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-1}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":18.11}]}]},{""b"":140,""g"":11,""e"":[{""f"":{""f"""
            + @":2,""p"":0,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-0.75}]},{""f"":{""f"":2,""p"":1,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":1,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-0.75}]},{""f"":{""f"":2,""p"":0,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":1.375}]},{""f"":{""f"":2,""p"":1,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":1.375}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":54.05}]}]},{""b"":140,""g"":12,""e"":[{""f"":{""f"":2,""p"":0,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-0.75}]},{""f"""
            + @":{""f"":2,""p"":1,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":0,""r"":1,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":-0.75}]},{""f"":{""f"":2,""p"":0,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":1.375}]},{""f"":{""f"":2,""p"":1,""t"":2,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":1,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":1.375}]},{""f"":{""f"":1,""p"":1,""t"":0,""r"":0,""c"":0,""n"":0,""s"":0,""l"":0,""d"":0},""w"":0,""d"":1,""s"":0,""t"":1,""b"":0,""a"":2,""r"":0,""i"":0,""l"":[{""b"":0,""p"":0,""e"":-1,""t"":54.05}]}]}]}";
    }
}
