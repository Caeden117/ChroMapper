using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Beatmap.Base;
using Beatmap.Helper;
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
        private const int MaxPreparationWaitFrames = 240;

        private BeatmapRuntimeContext context;
        private AudioTimeSyncController clock;
        private InfoDifficulty previousDifficulty;
        private BaseDifficulty previousMap;
        private AudioClip previousClip;
        private AudioClip ownedClip;
        private readonly List<GameObject> disabledByRemoval = new();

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

        [UnityTest]
        public IEnumerator LegacyEnvironmentRemovalDoesNotBlockSpectrumPreparation()
        {
            // Establish a clean DefaultEnvironment load before installing the removal metadata.
            yield return TestUtils.ReloadMap(
                3, new JSONObject { ["version"] = "3.2.0" }, environmentName: "DefaultEnvironment");

            var container = BeatSaberSongContainer.Instance;
            context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            clock = context.Atsc;
            var descriptor = context.Descriptor;
            previousDifficulty = container.MapDifficultyInfo;
            previousMap = container.Map;
            previousClip = clock.SongAudioSource.clip;

            // V2 difficulty metadata requesting removal of the "Environment" root object.
            var removals = new JSONArray();
            removals.Add("Environment");
            var removalDifficulty = new InfoDifficulty(previousDifficulty.ParentSet)
            {
                BeatmapFileName = "ExpertLawless.dat",
                Difficulty = "Expert",
                EnvironmentNameIndex = previousDifficulty.EnvironmentNameIndex,
                ColorSchemeIndex = previousDifficulty.ColorSchemeIndex,
                LightshowFileName = "MissingTestLightshow.dat",
                CustomData = new JSONObject { ["_environmentRemoval"] = removals }
            };
            container.MapDifficultyInfo = removalDifficulty;
            container.Map = BeatmapFactory.GetDifficultyFromJson(
                new JSONObject { ["_version"] = "2.6.0" }, "testmap", container.Info, removalDifficulty);

            // A different clip forces SpectrogramDataProvider.Initialize to launch a fresh
            // PrepareSpectrum() coroutine instead of keeping the completed one.
            ownedClip = CreateTone();
            clock.SongAudioSource.clip = ownedClip;

            var markers = descriptor.ChromaIDMarkers;
            var previouslyInactive = new HashSet<GameObject>(
                markers.Where(marker => !marker.gameObject.activeSelf).Select(marker => marker.gameObject));

            // Production order inside SetEnvironment: Descriptor.Initialize() starts PrepareSpectrum(),
            // then the legacy removal's SetActive(false) kills the coroutine while `preparation` stays
            // non-null, so WaitForPreparation() can never observe it completing.
            context.SetEnvironment(descriptor);
            disabledByRemoval.AddRange(markers
                .Where(marker => !marker.gameObject.activeSelf && !previouslyInactive.Contains(marker.gameObject))
                .Select(marker => marker.gameObject));
            yield return null;

            Assert.That(
                context.HasLegacyEnvironmentRemoval,
                Is.True,
                "The V2 _environmentRemoval metadata must engage the legacy removal path.");

            // LoadInitialMap awaits WaitForPreparation() as a Unity coroutine; pump the same iterator
            // manually with a bounded frame budget so a regression fails instead of hanging the run.
            var provider = descriptor.SpectrogramDataProvider;
            var waitRoutine = provider.WaitForPreparation();
            var completed = false;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            for (var frame = 0; frame < MaxPreparationWaitFrames && elapsed.Elapsed.TotalSeconds < 30; frame++)
            {
                if (!waitRoutine.MoveNext())
                {
                    completed = true;
                    break;
                }

                yield return null;
            }

            Assert.That(
                completed,
                Is.True,
                $"WaitForPreparation() still has not completed after {MaxPreparationWaitFrames} frames; "
                + "the removal deactivated the provider mid-preparation while `preparation` stayed "
                + "non-null, so LoadInitialMap would wait for it forever.");

            // A fix may defer the deactivation until preparation resolves; settle before verifying the
            // removal still took down the environment root that hosts the provider.
            yield return null;
            yield return null;
            Assert.That(
                provider.gameObject.activeInHierarchy,
                Is.False,
                "The legacy removal must deactivate the environment root that hosts the spectrum provider.");
        }

        private static AudioClip CreateTone()
        {
            const int frequency = 8000;
            const int seconds = 5;
            var clip = AudioClip.Create("spectrum preparation test tone", frequency * seconds, 1, frequency, false);
            var pcm = new float[clip.samples];
            for (var index = 0; index < pcm.Length; index++)
            {
                pcm[index] = (float)(0.5 * System.Math.Sin(2.0 * System.Math.PI * 440.0 * index / frequency));
            }

            clip.SetData(pcm, 0);
            return clip;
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
            var container = BeatSaberSongContainer.Instance;
            if (container != null)
            {
                if (previousDifficulty != null)
                    container.MapDifficultyInfo = previousDifficulty;
                if (previousMap != null)
                    container.Map = previousMap;
            }

            if (clock != null && previousClip != null)
                clock.SongAudioSource.clip = previousClip;

            foreach (var root in disabledByRemoval)
                if (root != null)
                    root.SetActive(true);
            disabledByRemoval.Clear();
            if (context != null && context.Descriptor != null)
            {
                foreach (var marker in context.Descriptor.ChromaIDMarkers)
                    if (marker != null && !marker.gameObject.activeSelf)
                        marker.gameObject.SetActive(true);

                context.SetEnvironment(context.Descriptor);
            }

            context = null;
            clock = null;
            previousDifficulty = null;
            previousMap = null;
            previousClip = null;

            yield return null;

            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();

            if (ownedClip != null)
            {
                Object.Destroy(ownedClip);
                ownedClip = null;
            }
        }
    }
}
