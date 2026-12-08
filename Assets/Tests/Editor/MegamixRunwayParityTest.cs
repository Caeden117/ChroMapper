using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beatmap.Containers;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class MegamixRunwayParityTest : TestBase
    {
        private bool previousAnimations;
        private bool previousChroma;
        private bool previousClockEnabled;
        private float previousFov;
        private float previousOffset;
        private int previousMirrorQuality;
        private bool previousScreenDisplacement;
        private AudioTimeSyncController clock;
        private UIMode mode;
        private CameraManager cameras;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousChroma = Settings.Instance.EmulateChromaLite;
            previousFov = Settings.Instance.PlayerCameraFOV;
            previousOffset = Settings.Instance.PlayerCameraOffsetZ;
            previousMirrorQuality = Settings.Instance.MirrorQuality;
            previousScreenDisplacement = Settings.Instance.ScreenDisplacement;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator LowMirrorPresetUsesTheNativeRunwaySurface()
        {
            Settings.ApplyOptionByName(nameof(Settings.MirrorQuality), (int)MirrorRendererSO.MirrorQuality.High);
            foreach (var preset in new int?[] { 1, 0, null })
            {
                if (mode != null)
                    mode.SetUIMode(UIModeType.Normal, false);
                if (cameras != null)
                    cameras.SelectCamera(CameraType.Editing);

                var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
                {
                    Difficulty = "ExpertPlus",
                    CustomData = new JSONObject()
                };
                if (preset.HasValue)
                    difficulty.CustomData["_settings"]["_graphics"]["_mirrorGraphicsSettings"] = preset.Value;
                yield return TestUtils.ReloadMap(
                    3,
                    new JSONObject { ["version"] = "3.3.0" },
                    beatsPerMinute: 160f,
                    environmentName: "BigMirrorEnvironment",
                    songLengthSeconds: 120,
                    difficultyInfo: difficulty);
                TestUtils.CaptureCurrentMapAsSharedBaseline();
                mode = Object.FindAnyObjectByType<UIMode>();
                cameras = Object.FindAnyObjectByType<CameraManager>();
                mode.SetUIMode(UIModeType.Playing, false);
                cameras.SelectCamera(CameraType.Playing);
                Object.FindAnyObjectByType<AudioTimeSyncController>().MoveToJsonTime(281.718f);
                yield return null;

                var runway = Object.FindObjectsByType<PlanarReflection>(FindObjectsSortMode.None)
                    .Single(mirror => mirror.NoMirrorMaterial.name.StartsWith(
                        "PlayersPlaceReflectionProbeBlurry", System.StringComparison.Ordinal));
                var camera = cameras.SelectedCameraController.Camera;
                var previousTarget = camera.targetTexture;
                var target = RenderTexture.GetTemporary(320, 180, 24);
                try
                {
                    camera.targetTexture = target;
                    camera.Render();
                    Assert.That(
                        runway.Renderer.sharedMaterial,
                        Is.SameAs(preset.HasValue ? runway.NoMirrorMaterial : runway.MirrorMaterial),
                        "Native Low uses the exported runway material; the next difficulty must restore the normal render.");
                    // BigMirrorEnvironment exports its only mask on FloorSetDepth, a child of the Floor
                    // mirror rather than the PlayersPlace runway, so look the component up scene-wide.
                    var mask = Object
                        .FindObjectsByType<DisableWhenMirrorIsEnabled>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                        .Single();
                    Assert.That(mask.Mirror, Is.SameAs(mask.GetComponentInParent<PlanarReflection>()));
                    Assert.That(runway.IsRenderingReflection, Is.EqualTo(!preset.HasValue));
                    Assert.That(mask.Mirror.IsRenderingReflection, Is.EqualTo(!preset.HasValue));
                    Assert.That(
                        mask.gameObject.activeSelf,
                        Is.EqualTo(preset.HasValue),
                        "Low and Off both retain the mask; a real planar reflection hides it.");
                    Assert.That(Settings.Instance.MirrorQuality, Is.EqualTo((int)MirrorRendererSO.MirrorQuality.High));
                }
                finally
                {
                    camera.targetTexture = previousTarget;
                    RenderTexture.ReleaseTemporary(target);
                }
            }
        }

        [UnityTest]
        public IEnumerator SameEnvironmentDifficultySwitchUpdatesGraphicsOverrides()
        {
            Settings.ApplyOptionByName(nameof(Settings.MirrorQuality), (int)MirrorRendererSO.MirrorQuality.High);
            Settings.ApplyOptionByName(nameof(Settings.ScreenDisplacement), true);
            var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
            {
                Difficulty = "ExpertPlus",
                CustomData = new JSONObject()
            };
            difficulty.CustomData["_settings"]["_graphics"]["_mirrorGraphicsSettings"] = 1;
            difficulty.CustomData["_settings"]["_graphics"]["_screenDisplacementEffectsEnabled"] = false;
            yield return TestUtils.ReloadMap(
                3,
                new JSONObject { ["version"] = "3.3.0" },
                environmentName: "BigMirrorEnvironment",
                difficultyInfo: difficulty);
            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            var descriptor = context.Descriptor;
            var originalScene = descriptor.gameObject.scene;
            cameras = Object.FindAnyObjectByType<CameraManager>();
            var camera = cameras.SelectedCameraController.Camera;
            Assert.That(context.UsesFakeMirror, Is.True);
            Assert.That(context.ScreenDisplacementEnabled, Is.False);
            Assert.That(HasDisplacementPass(camera), Is.False);
            yield return TestUtils.SwitchToEmptyDifficulty();
            Assert.That(context.Descriptor, Is.SameAs(descriptor));
            Assert.That(context.Descriptor.gameObject.scene, Is.EqualTo(originalScene));
            Assert.That(context.UsesFakeMirror, Is.False, "The new difficulty has no Low mirror override.");
            Assert.That(context.ScreenDisplacementEnabled, Is.True);
            Assert.That(HasDisplacementPass(camera), Is.True);
            yield return TestUtils.SwitchToEmptyDifficulty(difficulty.CustomData);
            Assert.That(context.Descriptor, Is.SameAs(descriptor));
            Assert.That(context.UsesFakeMirror, Is.True);
            Assert.That(context.ScreenDisplacementEnabled, Is.False);
            Assert.That(HasDisplacementPass(camera), Is.False);
            Assert.That(Settings.Instance.ScreenDisplacement, Is.True);
            Assert.That(Settings.Instance.MirrorQuality, Is.EqualTo((int)MirrorRendererSO.MirrorQuality.High));
        }

        private static bool HasDisplacementPass(Camera camera) =>
            camera.GetCommandBuffers(UnityEngine.Rendering.CameraEvent.AfterForwardAlpha)
                .Any(buffer => buffer.name == "ChroMapper Screen Displacement");

        [UnityTest]
        public IEnumerator RunwayAndPillarLightsUseNativeAxisRotation()
        {
            yield return LoadPlayingFixture("MegamixRunwayFixture.json");
            yield return CheckRunwayLightRotation();
        }

        [UnityTest]
        public IEnumerator ColumnsRestoreTheirAuthoredTransformsAfterRewinding()
        {
            yield return LoadPlayingFixture("MegamixColumnSeekFixture.json");
            var columns = Object.FindObjectsByType<GeometryContainer>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(column => column.EnvironmentEnhancement.Track is "eA0" or "eA10").ToArray();
            Assert.That(columns, Has.Length.EqualTo(2));

            clock.MoveToJsonTime(112f);
            yield return null;
            AssertAuthoredColumnTransforms(columns);

            foreach (var animatedBeat in new[] { 182f, 222f })
            {
                clock.MoveToJsonTime(animatedBeat);
                yield return null;
                Assert.That(columns.Any(column => Vector3.Distance(
                    column.MpbController.Renderers.Single().bounds.center,
                    column.EnvironmentEnhancement.Position.Value) > 10f), Is.True);

                clock.MoveToJsonTime(112f);
                AssertAuthoredColumnTransforms(columns);
                yield return null;
                AssertAuthoredColumnTransforms(columns);
            }

            mode.SetUIMode(UIModeType.Normal, false);
            cameras.SelectCamera(CameraType.Editing);
            yield return null;
            mode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 111.9f);
            yield return TestUtils.AdvanceDeterministicPlaybackAndSettle(clock, 112.015625f);
            AssertAuthoredColumnTransforms(columns);
        }

        private static void AssertAuthoredColumnTransforms(GeometryContainer[] columns)
        {
            foreach (var column in columns)
            {
                var enhancement = column.EnvironmentEnhancement;
                var expected = Matrix4x4.TRS(enhancement.Position.Value,
                    Quaternion.Euler(enhancement.Rotation.Value), enhancement.Scale.Value);
                var actual = column.MpbController.Renderers.Single().localToWorldMatrix;
                for (var i = 0; i < 16; i++)
                    Assert.That(actual[i], Is.EqualTo(expected[i]).Within(0.02f), $"{enhancement.Track}, matrix element {i}");
            }
        }

        private IEnumerator LoadPlayingFixture(string fixtureName)
        {
            Settings.Instance.Animations = true;
            Settings.Instance.EmulateChromaLite = true;
            Settings.Instance.PlayerCameraFOV = 90f;
            Settings.Instance.PlayerCameraOffsetZ = 0f;
            var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
            {
                Difficulty = "ExpertPlus",
                NoteJumpSpeed = 18f,
                NoteStartBeatOffset = -0.75f,
                CustomRequirements = new List<string> { "Chroma", "Noodle Extensions" },
                LightshowFileName = "MissingTestLightshow.dat"
            };
            var path = PathUtils.Combine(Application.dataPath, "Tests", "Fixtures", fixtureName);
            yield return TestUtils.ReloadMap(3, JSON.Parse(File.ReadAllText(path)), beatsPerMinute: 160f,
                environmentName: "BigMirrorEnvironment", songLengthSeconds: 120, forceSceneReload: true,
                difficultyInfo: difficulty);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
        }

        private IEnumerator CheckRunwayLightRotation()
        {
            clock.MoveToJsonTime(163.109f);
            yield return null;
            yield return null;
            var camera = cameras.CameraControllers[1].Camera;
            var directory = PathUtils.Combine(Application.dataPath, "..", "TestResults", "Megamix",
                System.DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
            Directory.CreateDirectory(directory);
            var pixels = LinearRenderCapture.Capture(camera, PathUtils.Combine(directory, "actual.png"));
            // The retained floor fan covers this lower-left region. The Euler control leaves it dim blue.
            var blue = 0f;
            for (var y = 20; y < 290; y++)
            {
                for (var x = 0; x < 480; x++)
                    blue += pixels[y * 1280 + x].b;
            }
            Assert.That(blue / (480 * 270), Is.GreaterThan(0.12f),
                "The runway-side floor must receive the native side-light illumination.");

            var visuals = Object.FindObjectsByType<LightRotation>(FindObjectsSortMode.None)
                .Where(visual => visual.name == "LightWrapper0" || visual.name == "LightWrapper1").ToArray();
            Assert.That(visuals.Length, Is.EqualTo(2), "Both oblique side-light wrappers must be present.");
            foreach (var beat in new[] { 163.109f, 163.125f, 163.09375f, 112f, 163.109f })
            {
                clock.MoveToJsonTime(beat);
                yield return null;
                yield return null;
                foreach (var visual in visuals)
                {
                    var direction = visual.name == "LightWrapper0" ? 1f : -1f;
                    var seconds = clock.GetSecondsFromBeat(beat);
                    var callbackSeconds = TimeHelper.GetPreviewCallbackSeconds(clock.GetSecondsFromBeat(112f));
                    var angle = (seconds - callbackSeconds) * 200f * direction;
                    var reference = new GameObject("Native side-light rotation reference");
                    Quaternion expected;
                    try
                    {
                        reference.transform.localRotation = visual.StartRotation;
                        reference.transform.Rotate(visual.RotationVector, angle, Space.Self);
                        expected = reference.transform.localRotation;
                    }
                    finally
                    {
                        Object.DestroyImmediate(reference);
                    }
                    Assert.That(Quaternion.Angle(visual.Transform.localRotation, expected), Is.LessThan(0.05f),
                        visual.name + " must rotate about its native oblique axis rather than applying three Euler rotations.");
                }
            }
        }

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            if (mode != null)
            {
                mode.SetUIMode(UIModeType.Normal, false);
            }
            if (cameras != null)
            {
                cameras.SelectCamera(CameraType.Editing);
            }
            if (clock != null)
            {
                if (clock.IsPlaying)
                {
                    TestUtils.PauseDeterministicPlayback(clock);
                }
                clock.enabled = previousClockEnabled;
            }
            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.EmulateChromaLite = previousChroma;
            Settings.Instance.PlayerCameraFOV = previousFov;
            Settings.Instance.PlayerCameraOffsetZ = previousOffset;
            Settings.ApplyOptionByName(nameof(Settings.MirrorQuality), previousMirrorQuality);
            Settings.ApplyOptionByName(nameof(Settings.ScreenDisplacement), previousScreenDisplacement);
            yield break;
        }

        [UnityOneTimeTearDown]
        public IEnumerator RestoreSharedMap()
        {
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" }, forceSceneReload: true);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
