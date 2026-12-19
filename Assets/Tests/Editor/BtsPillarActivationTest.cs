using System.Collections;
using System.Linq;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    // A Chroma-activated BTS laser must respond to targeted events without revealing the dormant sibling.
    public class BtsPillarActivationTest : TestBase
    {
        private const string LaserRId =
            "BTSEnvironment.[0]Environment.[18]PillarPair (1).[1]PillarR.[2]LaserR";
        private const string OtherLaserRId =
            "BTSEnvironment.[0]Environment.[20]PillarPair (2).[1]PillarR.[2]LaserR";

        private bool previousAnimations;
        private bool previousEmulateChromaAdvanced;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousEmulateChromaAdvanced = Settings.Instance.EmulateChromaAdvanced;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator ActiveEnhancementLetsTargetedLaserRender()
        {
            Settings.Instance.Animations = true;
            Settings.Instance.EmulateChromaAdvanced = true;
            yield return TestUtils.ReloadMap(2, Difficulty(), environmentName: "BTSEnvironment");

            var laser = MarkerTransform(LaserRId).GetComponent<ParametricBloomFogLightController>();
            Assert.That(laser.gameObject.activeInHierarchy, Is.True,
                "The _active enhancement must activate the dormant laser.");
            var renderer = laser.BoxLight.Renderer;
            var otherLaser = MarkerTransform(OtherLaserRId);
            var clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var colorId = Shader.PropertyToID("_Color");
            var block = new MaterialPropertyBlock();

            clock.MoveToJsonTime(4.5f);
            yield return null;
            yield return null;

            Assert.That(renderer.gameObject.activeInHierarchy && renderer.enabled, Is.True,
                "The revived laser renderer must be enabled after its targeted on event.");
            renderer.GetPropertyBlock(block);
            Assert.That(block.GetColor(colorId).a, Is.GreaterThan(0.01f),
                "Light ID 32 must drive the revived laser's rendered alpha.");
            Assert.That(otherLaser.gameObject.activeInHierarchy, Is.False,
                "The unmodified sibling must stay inactive during the targeted event.");

            clock.MoveToJsonTime(6.5f);
            yield return null;

            renderer.GetPropertyBlock(block);
            Assert.That(block.GetColor(colorId).a, Is.LessThanOrEqualTo(0.01f),
                "The targeted off event must clear the revived laser's rendered alpha.");
        }

        private static Transform MarkerTransform(string chromaId) => Object.FindAnyObjectByType<BeatmapRuntimeContext>()
            .Descriptor.ChromaIDMarkers.Single(marker => marker.ChromaID == chromaId).transform;

        private static JSONNode Difficulty() => JSON.Parse(@"{
            ""_version"": ""2.2.0"",
            ""_events"": [
                { ""_time"": 4, ""_type"": 1, ""_value"": 5, ""_customData"": { ""_lightID"": [32] } },
                { ""_time"": 6, ""_type"": 1, ""_value"": 0, ""_customData"": { ""_lightID"": [32] } }
            ],
            ""_notes"": [],
            ""_obstacles"": [],
            ""_waypoints"": [],
            ""_customData"": {
                ""_environment"": [
                    {
                        ""_id"": ""BTSEnvironment.[0]Environment.[18]PillarPair (1).[1]PillarR.[2]LaserR"",
                        ""_lookupMethod"": ""Exact"",
                        ""_active"": 1
                    }
                ],
                ""_customEvents"": []
            }
        }");

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.EmulateChromaAdvanced = previousEmulateChromaAdvanced;
            yield break;
        }
    }
}
