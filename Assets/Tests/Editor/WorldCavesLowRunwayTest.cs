using System.Collections;
using System.IO;
using System.Linq;
using Beatmap.Animations;
using Beatmap.Containers;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    // World Caves (BeatSaver 210e3) beat 9: verify the duplicated Low runway draws in front of the
    // playing camera and occludes geometry behind its surface.
    public class WorldCavesLowRunwayTest : TestBase
    {
        private const int Width = 640;
        private const int Height = 360;
        private bool previousAnimations;
        private bool previousChroma;
        private float previousFov;
        private float previousOffset;
        private UIMode mode;
        private CameraManager cameras;

        [UnitySetUp]
        public IEnumerator SaveSettings()
        {
            previousAnimations = Settings.Instance.Animations;
            previousChroma = Settings.Instance.EmulateChromaLite;
            previousFov = Settings.Instance.PlayerCameraFOV;
            previousOffset = Settings.Instance.PlayerCameraOffsetZ;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator LowRunwayOccludesGeometryBehindItAtBeatNine()
        {
            var fixturePath = PathUtils.Combine(Application.dataPath, "Tests", "Fixtures", "WorldCavesLowRunwayFixture.json");
            var map = JSON.Parse(File.ReadAllText(fixturePath));
            var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
            {
                Difficulty = "ExpertPlus",
                CustomData = JSON.Parse(
                    @"{""_requirements"":[""Chroma"",""Noodle Extensions""],""_settings"":{""_graphics"":{""_mirrorGraphicsSettings"":1}}}").AsObject
            };
            Settings.Instance.Animations = true;
            Settings.Instance.EmulateChromaLite = true;
            Settings.Instance.PlayerCameraFOV = 90f;
            Settings.Instance.PlayerCameraOffsetZ = 0f;
            yield return TestUtils.ReloadMap(
                2,
                map,
                beatsPerMinute: 124,
                environmentName: "TimbalandEnvironment",
                songLengthSeconds: 60,
                difficultyInfo: difficulty);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            Object.FindAnyObjectByType<AudioTimeSyncController>().MoveToJsonTime(9f);
            yield return null;
            yield return null;

            // The TrackMirror1 enhancement duplicates the runway once, so its single environment animator's
            // LocalTarget is the clone's TrackMirror transform carrying the PlanarReflection surface.
            var runway = Object.FindObjectsByType<GeometryContainer>(FindObjectsSortMode.None)
                .Single(container => container.EnvironmentEnhancement?.Track == "TrackMirror1")
                .GetComponents<ObjectAnimator>().Single(animator => animator.LocalTarget != null)
                .LocalTarget.GetComponent<PlanarReflection>();
            var camera = cameras.SelectedCameraController.Camera;
            Assert.That(runway.gameObject.activeInHierarchy, Is.True);
            Assert.That(runway.Renderer.enabled, Is.True);
            Assert.That(runway.transform.position.z - camera.transform.position.z, Is.InRange(5f, 12f));

            // Depth probe: a small magenta cube offset from the runway surface inside the playing view.
            // The covered capture must hide it behind the runway's depth write; the uncovered capture with
            // the renderer disabled is the control proving the probe pixel is otherwise visible.
            var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var material = new Material(Shader.Find("Unlit/Color")) { color = Color.magenta, renderQueue = 2012 };
            try
            {
                probe.layer = runway.gameObject.layer;
                probe.transform.position = runway.transform.TransformPoint(new Vector3(0f, -0.5f, 10f));
                probe.transform.localScale = Vector3.one * 0.4f;
                probe.GetComponent<Renderer>().sharedMaterial = material;
                var viewport = camera.WorldToViewportPoint(probe.transform.position);
                Assert.That(viewport.z, Is.GreaterThan(0f));
                Assert.That(viewport.x, Is.InRange(0.05f, 0.95f));
                Assert.That(viewport.y, Is.InRange(0.05f, 0.95f));
                var directory = PathUtils.Combine(Application.dataPath, "..", "TestResults", "WorldCavesLowRunway");
                Directory.CreateDirectory(directory);
                var covered = LinearRenderCapture.Capture(
                    camera,
                    PathUtils.Combine(directory, "covered.png"),
                    Width,
                    Height);
                var usingLow = runway.Renderer.sharedMaterial == runway.NoMirrorMaterial;
                runway.Renderer.enabled = false;
                var uncovered = LinearRenderCapture.Capture(
                    camera,
                    PathUtils.Combine(directory, "uncovered.png"),
                    Width,
                    Height);
                var pixel = Mathf.FloorToInt(viewport.y * Height) * Width + Mathf.FloorToInt(viewport.x * Width);
                Assert.That(
                    MagentaSignal(uncovered[pixel]),
                    Is.GreaterThan(0.4f),
                    "The depth control should be visible with the runway removed.");
                Assert.That(usingLow, Is.True, "The clone must use the exported Low runway surface.");
                Assert.That(
                    MagentaSignal(covered[pixel]),
                    Is.LessThan(0.1f),
                    "The Low runway must hide geometry behind its surface.");
            }
            finally
            {
                runway.Renderer.enabled = true;
                Object.DestroyImmediate(probe);
                Object.DestroyImmediate(material);
            }
        }

        private static float MagentaSignal(Color color) => Mathf.Min(color.r, color.b) - color.g;

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            if (mode != null)
                mode.SetUIMode(UIModeType.Normal, false);
            if (cameras != null)
                cameras.SelectCamera(CameraType.Editing);
            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.EmulateChromaLite = previousChroma;
            Settings.Instance.PlayerCameraFOV = previousFov;
            Settings.Instance.PlayerCameraOffsetZ = previousOffset;
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
