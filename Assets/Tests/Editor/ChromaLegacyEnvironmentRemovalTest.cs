using System.Collections;
using System.Linq;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class ChromaLegacyEnvironmentRemovalTest : TestBase
    {
        [UnityTest]
        public IEnumerator LegacyTrackLaneRingRemovalPreservesBigRings()
        {
            yield return Load("TrackLaneRing", false);
            var markers = Object.FindAnyObjectByType<BeatmapRuntimeContext>().Descriptor.ChromaIDMarkers;
            var small = markers.Where(marker => marker.name == "SmallTrackLaneRing(Clone)").ToArray();
            var big = markers.Where(marker => marker.name == "BigTrackLaneRing(Clone)").ToArray();
            Assert.That(small, Is.Not.Empty, "The native legacy request requires the small-ring family.");
            Assert.That(big, Is.Not.Empty, "The exclusion control requires the big-ring family.");
            Assert.That(small.All(marker => !marker.gameObject.activeSelf), Is.True);
            Assert.That(
                big.All(marker => marker.gameObject.activeSelf),
                Is.True,
                "Native TrackLaneRing removal excludes names containing Big.");
        }

        [UnityTest]
        public IEnumerator PresentLegacyRemovalSkipsEnhancementInstructions()
        {
            yield return Load("NoSuchLegacyObject", true);
            var big = Object.FindAnyObjectByType<BeatmapRuntimeContext>().Descriptor.ChromaIDMarkers
                .Where(marker => marker.name == "BigTrackLaneRing(Clone)").ToArray();
            Assert.That(big, Is.Not.Empty);
            Assert.That(
                big.All(marker => marker.gameObject.activeSelf),
                Is.True,
                "Native legacy removal returns before processing enhancements, even when its request matches nothing.");
        }

        [UnityTest]
        public IEnumerator SameEnvironmentDifficultySwitchClearsOutgoingLegacyRemoval()
        {
            yield return Load("TrackLaneRing", false);
            yield return TestUtils.SwitchToEmptyDifficulty();

            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            var smallRings = context.Descriptor.ChromaIDMarkers
                .Where(marker => marker.name == "SmallTrackLaneRing(Clone)").ToArray();
            Assert.That(smallRings, Is.Not.Empty);
            Assert.That(smallRings.All(marker => marker.gameObject.activeSelf), Is.True);
            Assert.That(context.HasLegacyEnvironmentRemoval, Is.False);
        }

        [UnityTest]
        public IEnumerator SameEnvironmentDifficultySwitchUsesIncomingLegacyVersion()
        {
            yield return TestUtils.ReloadMap(3, JSON.Parse(@"{
                ""version"": ""3.2.0"",
                ""customData"": {
                    ""environment"": [{
                        ""id"": ""BigTrackLaneRing(Clone)"", ""lookupMethod"": ""EndsWith"", ""active"": false
                    }]
                }
            }"), environmentName: "DefaultEnvironment");
            Assert.That(BeatSaberSongContainer.Instance.Map.MajorVersion, Is.EqualTo(3));
            var removals = new JSONArray();
            removals.Add("TrackLaneRing");
            var customData = new JSONObject { ["_environmentRemoval"] = removals };
            yield return TestUtils.SwitchToEmptyDifficulty(customData, 2);

            Assert.That(BeatSaberSongContainer.Instance.Map.MajorVersion, Is.EqualTo(2));
            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            var markers = context.Descriptor.ChromaIDMarkers;
            var small = markers.Where(marker => marker.name == "SmallTrackLaneRing(Clone)").ToArray();
            var big = markers.Where(marker => marker.name == "BigTrackLaneRing(Clone)").ToArray();
            Assert.That(small, Is.Not.Empty);
            Assert.That(big, Is.Not.Empty);
            Assert.That(small.All(marker => !marker.gameObject.activeSelf), Is.True);
            Assert.That(big.All(marker => marker.gameObject.activeSelf), Is.True);
            Assert.That(context.HasLegacyEnvironmentRemoval, Is.True);
        }

        private static IEnumerator Load(string removal, bool includeEnhancement)
        {
            var info = new InfoDifficulty(new InfoDifficultySet());
            var removals = new JSONArray();
            removals.Add(removal);
            info.CustomData["_environmentRemoval"] = removals;
            var enhancements = new JSONArray();
            if (includeEnhancement)
                enhancements.Add(
                    new JSONObject
                    {
                        ["_id"] = "BigTrackLaneRing(Clone)", ["_lookupMethod"] = "EndsWith", ["_active"] = false
                    });

            var data = new JSONObject
            {
                ["_version"] = "2.6.0",
                ["_customData"] = new JSONObject { ["_environment"] = enhancements }
            };
            yield return TestUtils.ReloadMap(2, data, environmentName: "DefaultEnvironment", difficultyInfo: info);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
