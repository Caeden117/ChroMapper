using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beatmap.Base.Customs;
using Beatmap.Containers;
using Beatmap.Info;
using Beatmap.V2.Customs;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class LowMirrorNoteReflectionTest : TestBase
    {
        private const int Width = 640;
        private const int Height = 360;
        private AudioTimeSyncController clock;
        private UIMode mode;
        private CameraManager cameras;
        private bool previousClockEnabled;
        private bool previousAnimations;
        private int previousMirrorQuality;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousMirrorQuality = Settings.Instance.MirrorQuality;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator LowPresetReflectsTheNoteOnTheRunway([Values(false, true)] bool megamix)
        {
            var environment = megamix ? "BigMirrorEnvironment" : "TimbalandEnvironment";
            var version = megamix ? 3 : 2;
            var seekBeat = megamix ? 280.8f : 23f;
            var sampleEnd = megamix ? 286f : 60f;
            var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = megamix ? "Lawless" : "Standard" })
            {
                Difficulty = "ExpertPlus",
                NoteJumpSpeed = 18f,
                NoteStartBeatOffset = megamix ? -0.75f : 1.961111f,
                CustomData = JSON.Parse(@"{""_settings"":{""_graphics"":{""_mirrorGraphicsSettings"":1}}}").AsObject
            };
            var map = JSON.Parse(megamix
                ? @"{""version"":""3.3.0"",""colorNotes"":[{""b"":282,""x"":1,""y"":2,""a"":0,""c"":1,""d"":1,""customData"":{""disableSpawnEffect"":true}}]}"
                : @"{""_version"":""2.0.0"",""_notes"":[{""_time"":24.5,""_lineIndex"":1,""_lineLayer"":0,""_type"":1,""_cutDirection"":6,""_customData"":{""_disableSpawnEffect"":true}}]}");
            Settings.Instance.Animations = true;
            yield return TestUtils.ReloadMap(
                version,
                map,
                beatsPerMinute: megamix ? 160f : 124f,
                environmentName: environment,
                songLengthSeconds: megamix ? 120 : 60,
                difficultyInfo: difficulty);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            clock.MoveToJsonTime(seekBeat);
            yield return null;
            yield return null;

            var camera = cameras.SelectedCameraController.Camera;
            var notes = Object.FindAnyObjectByType<NoteGridContainer>().LoadedContainers;
            var note = notes.Values.OfType<NoteContainer>().Single();
            var position = note.Animator.LocalTarget.position;
            var direct = camera.WorldToViewportPoint(position);
            // Native fake mirror reflects the rendered note about y=0.
            var reflected = camera.WorldToViewportPoint(new Vector3(position.x, -position.y, position.z));
            Assert.That(direct.y - reflected.y, Is.GreaterThan(16f / Height));
            var runway = Object.FindObjectsByType<PlanarReflection>(FindObjectsSortMode.None)
                .Single(mirror => mirror.NoMirrorMaterial.name.StartsWith("PlayersPlaceReflectionProbeBlurry",
                    System.StringComparison.Ordinal));
            var directory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "WorldCavesLowMirror23",
                environment);
            Directory.CreateDirectory(directory);
            var withNote = LinearRenderCapture.Capture(camera, PathUtils.Combine(directory, "with-note.png"), Width, Height);
            Assert.That(
                runway.Renderer.sharedMaterial,
                Is.SameAs(runway.NoMirrorMaterial),
                "The original map selects the fake-mirror rather than the rendered-scene route.");
            clock.MoveToJsonTime(sampleEnd);
            yield return null;
            yield return null;
            Assert.That(notes, Is.Empty);
            var withoutNote = LinearRenderCapture.Capture(camera, PathUtils.Combine(directory, "no-note.png"), Width, Height);
            var directPixels = CountChangedPixels(withNote, withoutNote, direct);
            var reflectedPixels = CountChangedPixels(withNote, withoutNote, reflected);
            Debug.Log($"{environment} beat {seekBeat}: direct={directPixels}, reflected={reflectedPixels}");
            Assert.That(directPixels, Is.GreaterThan(2), "The direct note must appear in the control image.");
            Assert.That(reflectedPixels, Is.GreaterThan(2), "Low mirror should show a reflected note below the runway.");
        }

        [UnityTest]
        public IEnumerator LowPresetRestoresClonedRunwayMask([Values(false, true)] bool renderSourceReflection)
        {
            var quality = renderSourceReflection ? MirrorRendererSO.MirrorQuality.High : MirrorRendererSO.MirrorQuality.None;
            Settings.ApplyOptionByName(nameof(Settings.MirrorQuality), (int)quality);
            var difficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
            {
                Difficulty = "ExpertPlus",
                CustomData = JSON.Parse(@"{""_settings"":{""_graphics"":{""_mirrorGraphicsSettings"":1}}}").AsObject
            };
            yield return TestUtils.ReloadMap(2, JSON.Parse(@"{""_version"":""2.2.0""}"),
                beatsPerMinute: 124f, environmentName: "TimbalandEnvironment", difficultyInfo: difficulty);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            var sourceMask = Object.FindObjectsByType<DisableWhenMirrorIsEnabled>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single();
            var source = sourceMask.Mirror;
            // Emulate the first enhancement load, before any rollback snapshot can restore the source mask.
            Object.FindAnyObjectByType<GeometryGridContainer>().ClearSpawnedGeometry();
            var editingCamera = cameras.SelectedCameraController.Camera;
            editingCamera.transform.SetPositionAndRotation(source.transform.position + new Vector3(0f, 2f, -4f),
                Quaternion.Euler(15f, 0f, 0f));
            editingCamera.Render();
            Assert.That(source.IsRenderingReflection, Is.EqualTo(renderSourceReflection));
            Assert.That(sourceMask.gameObject.activeSelf, Is.EqualTo(!renderSourceReflection),
                "The editing camera must establish the source mask state before duplicating the runway.");

            // World Caves duplicates TrackMirror while editing, before the player camera applies the Low override.
            var cloneInstruction = V2EnvironmentEnhancement.GetFromJson(JSON.Parse(
                @"{""_id"":""TrackMirror$"",""_lookupMethod"":""Regex"",""_duplicate"":1}"));
            Object.FindAnyObjectByType<MapLoader>().LoadEnvironmentEnhancements(new List<BaseEnvironmentEnhancement> { cloneInstruction });
            var cloneMask = Object.FindObjectsByType<DisableWhenMirrorIsEnabled>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Single(mask => mask != sourceMask);
            var clone = cloneMask.GetComponentInParent<PlanarReflection>();
            Assert.That(cloneMask.Mirror, Is.SameAs(clone), "The cloned mask must retain its remapped mirror reference.");
            Assert.That(sourceMask.gameObject.activeSelf, Is.EqualTo(!renderSourceReflection),
                "Duplicating the runway must not reset the source mask before the clone is created.");

            cameras.SelectCamera(CameraType.Playing);
            mode.SetUIMode(UIModeType.Playing, false);
            yield return null;
            var playerCamera = cameras.PlayerCameraController.Camera;
            playerCamera.transform.SetPositionAndRotation(editingCamera.transform.position, editingCamera.transform.rotation);
            playerCamera.Render();
            Assert.That(clone.Renderer.sharedMaterial, Is.SameAs(clone.NoMirrorMaterial));
            Assert.That(cloneMask.gameObject.activeInHierarchy, Is.True,
                "The cloned runway needs its stencil mask when the map selects Low mirrors.");

            mode.SetUIMode(UIModeType.Normal, false);
            cameras.SelectCamera(CameraType.Editing);
            editingCamera.Render();
            Assert.That(clone.IsRenderingReflection, Is.EqualTo(renderSourceReflection));
            Assert.That(cloneMask.gameObject.activeSelf, Is.EqualTo(!renderSourceReflection),
                "The cloned mask must still hide when its own planar mirror starts rendering again.");
        }

        private static int CountChangedPixels(Color[] withNote, Color[] withoutNote, Vector3 viewport)
        {
            Assert.That(viewport.z, Is.GreaterThan(0f));
            var centerX = Mathf.FloorToInt(viewport.x * Width);
            var centerY = Mathf.FloorToInt(viewport.y * Height);
            const int radius = 6;
            Assert.That(centerX, Is.InRange(radius, Width - 1 - radius));
            Assert.That(centerY, Is.InRange(radius, Height - 1 - radius));
            var count = 0;
            for (var y = centerY - radius; y <= centerY + radius; y++)
            {
                for (var x = centerX - radius; x <= centerX + radius; x++)
                {
                    var index = y * Width + x;
                    var difference = withNote[index] - withoutNote[index];
                    if (Mathf.Max(Mathf.Abs(difference.r), Mathf.Abs(difference.g), Mathf.Abs(difference.b)) > 0.012f)
                        count++;
                }
            }
            return count;
        }

        [UnityTest]
        public IEnumerator ReflectedArrowUsesSquaredNativeOpacity()
        {
            const float transparency = 0.15f;
            var cameraObject = new GameObject("Reflected arrow opacity");
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var material = new Material(UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(
                "Assets/_Graphics/Materials/Object/ReflectedNoteArrow.mat"));
            try
            {
                // Isolate the material blend; the map-level test separately covers the runway stencil.
                material.SetFloat("_StencilComp", (float)UnityEngine.Rendering.CompareFunction.Always);
                material.SetFloat("_MirrorTransparency", transparency);
                quad.layer = 30;
                quad.GetComponent<MeshRenderer>().sharedMaterial = material;
                var camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = 1f;
                camera.cullingMask = 1 << quad.layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.transform.position = Vector3.back * 3f;
                var directory = PathUtils.Combine(Application.dataPath, "..", "TestResults", "ReflectedArrowOpacity");
                Directory.CreateDirectory(directory);
                camera.backgroundColor = Color.black;
                var dark = LinearRenderCapture.Capture(camera, PathUtils.Combine(directory, "black.png"), 64, 64);
                camera.backgroundColor = Color.white;
                var light = LinearRenderCapture.Capture(camera, PathUtils.Combine(directory, "white.png"), 64, 64);
                const int center = 32 * 64 + 32;
                Assert.That(light[center].r - dark[center].r, Is.EqualTo(1f - transparency * transparency).Within(0.004f));
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(quad);
                Object.DestroyImmediate(cameraObject);
            }

            yield break;
        }

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            if (mode != null)
                mode.SetUIMode(UIModeType.Normal, false);
            if (cameras != null)
                cameras.SelectCamera(CameraType.Editing);
            if (clock != null)
                clock.enabled = previousClockEnabled;
            Settings.Instance.Animations = previousAnimations;
            Settings.ApplyOptionByName(nameof(Settings.MirrorQuality), previousMirrorQuality);
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
