using System.Collections;
using System.Linq;
using Beatmap.Containers;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.SceneManagement;

namespace Tests.Editor
{
    public class MapReloadLifetimeTest : TestBase
    {
        private const string EnvironmentSceneName = "DefaultEnvironment";
        private const string MapperSceneName = "03_Mapper";
        private const string RootTrackName = "envRoot";
        private const string ParentTrackName = "parent";

        [UnityTest]
        public IEnumerator ReloadStopsMirrorsBeforeDestroyingTrackParentedPlanes()
        {
            yield return CheckMirrorDestruction(false);
        }

        [UnityTest]
        public IEnumerator DifficultySwitchStopsMirrorsBeforeDestroyingTrackParentedPlanes()
        {
            yield return CheckMirrorDestruction(true);
        }

        [UnityTest]
        public IEnumerator DifficultySwitchKeepsUnchangedEnvironmentMirrorsActive()
        {
            yield return TestUtils.ReloadMap(
                3,
                new JSONObject { ["version"] = "3.2.0" },
                environmentName: "FitBeatEnvironment");
            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            var descriptor = context.Descriptor;
            var mirrors = descriptor.GetComponentsInChildren<PlanarReflection>();
            Assert.That(mirrors, Is.Not.Empty);

            yield return TestUtils.SwitchToEmptyDifficulty();

            Assert.That(context.Descriptor, Is.SameAs(descriptor));
            foreach (var mirror in mirrors)
                Assert.That(
                    mirror.isActiveAndEnabled,
                    Is.True,
                    "A difficulty switch that reuses the environment must leave its mirrors running.");
        }

        private static IEnumerator CheckMirrorDestruction(bool switchDifficulty)
        {
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(@"{
                ""version"":""3.2.0"",
                ""customData"":{
                    ""customEvents"":[{
                        ""b"":0,""t"":""AssignTrackParent"",
                        ""d"":{""parentTrack"":""mirrorParent"",""childrenTracks"":[""mirrorPlane""]}
                    }],
                    ""environment"":[{
                        ""id"":""FitBeatEnvironment.[0]Environment.[4]TrackMirror"",
                        ""lookupMethod"":""Exact"",""track"":""mirrorPlane""
                    }]
                }
            }"),
                environmentName: "FitBeatEnvironment");

            var descriptor = Object.FindAnyObjectByType<BeatmapRuntimeContext>().Descriptor;
            var mirror = Object.FindObjectsByType<PlanarReflection>(FindObjectsSortMode.None)
                .Single(
                    reflection => reflection.gameObject.scene == descriptor.gameObject.scene
                        && reflection.PlaneTransform != reflection.transform);
            var plane = mirror.PlaneTransform;
            Assert.That(
                plane.GetComponentInParent<Track>(),
                Is.Not.Null,
                "The mirror plane must be reparented out of the environment by AssignTrackParent.");
            Assert.That(mirror.isActiveAndEnabled, Is.True);

            var observedDestruction = false;
            var mirrorWasActive = false;
            var probe = plane.gameObject.AddComponent<EnvironmentTargetDestructionProbe>();
            probe.OnTargetDestroyed = () =>
            {
                observedDestruction = true;
                mirrorWasActive = mirror != null && mirror.isActiveAndEnabled && mirror.Renderer.enabled;
            };

            if (switchDifficulty)
                yield return TestUtils.SwitchToEmptyDifficulty();
            else
                yield return TestUtils.ReloadMap(
                    3,
                    new JSONObject { ["version"] = "3.2.0" },
                    environmentName: "FitBeatEnvironment");

            Assert.That(observedDestruction, Is.True);
            Assert.That(
                mirrorWasActive,
                Is.False,
                "The outgoing mirror could render after track cleanup destroyed its plane.");
            var incoming = Object.FindAnyObjectByType<BeatmapRuntimeContext>().Descriptor;
            Assert.That(
                incoming.GetComponentsInChildren<PlanarReflection>().Any(reflection => reflection.isActiveAndEnabled),
                Is.True,
                "The replacement environment must still have active mirrors.");
        }

        [UnityTest]
        public IEnumerator EnvironmentCleanupReleasesRegisteredGeometryBeforeSceneUnload()
        {
            yield return TestUtils.ReloadMap(3, JSON.Parse(@"{
                ""version"":""3.2.0"",
                ""customData"":{""environment"":[
                    {""geometry"":{""type"":""Cube"",""material"":""standard""}},
                    {""geometry"":{""type"":""Cube"",""material"":""standard""},""track"":""reloadLifetime""}
                ]}
            }"));
            var collection = Object.FindAnyObjectByType<GeometryGridContainer>();
            var containers = collection.LoadedContainers.Values.Cast<GeometryContainer>().ToArray();
            Assert.That(containers.Length, Is.EqualTo(2));
            var track = Object.FindAnyObjectByType<TracksManager>().GetAnimationTrack("reloadLifetime");
            Assert.That(track.Children.Count, Is.GreaterThan(0));

            Object.FindAnyObjectByType<MapLoader>().DestroyTrackBoundEnvironmentObjects();

            Assert.That(collection.LoadedContainers, Is.Empty,
                "Environment unload must not leave registered geometry pointing at destroyed scene objects.");
            Assert.That(collection.ObjectsWithContainers, Is.Empty);
            foreach (var container in containers)
            {
                Assert.That(container == null, Is.True, "Cleanup retained an outgoing geometry object.");
            }

            Assert.That(track.Children, Is.Empty, "Destroyed geometry remained subscribed to its animation track.");
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
            Assert.That(collection.LoadedContainers, Is.Empty);
        }

        [UnityTest]
        public IEnumerator RepeatedTestMapReloadsReleaseSupersededAudioClips()
        {
            for (var i = 0; i < 4; i++)
            {
                var previousClip = BeatSaberSongContainer.Instance.LoadedSong;
                yield return TestUtils.ReloadMap(3,
                    new JSONObject { ["version"] = "3.2.0" }, songLengthSeconds: 60 + i);
                Assert.That(previousClip == null, Is.True,
                    "A completed test-map reload retained the superseded native audio clip.");
                Assert.That(Object.FindAnyObjectByType<AudioTimeSyncController>().SongAudioSource.clip,
                    Is.SameAs(BeatSaberSongContainer.Instance.LoadedSong));
            }
        }

        [UnityTest]
        public IEnumerator TrackParentedEnvironmentTargetIsDestroyedBeforeGeometryControllers()
        {
            yield return TestUtils.ReloadMap(3, JSON.Parse(@"{
                ""version"":""3.2.0"",
                ""customData"":{ ""customEvents"": [{
                    ""b"": 0,
                    ""t"":""AssignTrackParent"",
                    ""d"":{ ""parentTrack"":""reloadLifetimeParent"", ""childrenTracks"":[""reloadLifetimeChild""] }
                }] }
            }"));
            var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
            var loader = Object.FindAnyObjectByType<MapLoader>();
            var tracks = Object.FindAnyObjectByType<TracksManager>();
            var marker = context.Descriptor.ChromaIDMarkers.First(item =>
                item.transform.parent != null && item.GetComponent<MeshRenderer>() != null);
            var target = marker.gameObject;
            try
            {
                var enhancement = new Beatmap.Base.Customs.BaseEnvironmentEnhancement
                {
                    ID = marker.ChromaID,
                    LookupMethod = Beatmap.Enums.EnvironmentLookupMethod.Exact,
                    Track = "reloadLifetimeChild"
                };
                loader.LoadEnvironmentEnhancements(
                    new System.Collections.Generic.List<Beatmap.Base.Customs.BaseEnvironmentEnhancement> { enhancement });
                var geometry = Object.FindAnyObjectByType<GeometryGridContainer>();
                var child = tracks.GetAnimationTrack("reloadLifetimeChild");
                Assert.That(geometry.LoadedContainers.Count, Is.EqualTo(1));
                Assert.That(target.transform.parent, Is.SameAs(child.Track.ObjectParentTransform));
                Assert.That(child.Children.Any(animator => animator.LocalTarget == target.transform), Is.True);
                loader.DestroyTrackBoundEnvironmentObjects();
                Assert.That(target == null, Is.True,
                    "Environment cleanup lost its reparented target when it destroyed the track controller first.");
                Assert.That(geometry.LoadedContainers, Is.Empty);
                Assert.That(child.Children, Is.Empty);
            }
            finally
            {
                loader.DestroyTrackBoundEnvironmentObjects();
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator TrackParentedEnvironmentRootReloadKeepsMapperSceneAlive()
        {
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(@"{
                    ""version"":""3.2.0"",
                    ""customData"":{
                        ""customEvents"":[{
                            ""b"":0,""t"":""AssignTrackParent"",
                            ""d"":{""parentTrack"":""parent"",""childrenTracks"":[""envRoot""]}
                        }],
                        ""environment"":[{
                            ""id"":""DefaultEnvironment.[0]Environment"",
                            ""lookupMethod"":""Exact"",""track"":""envRoot""
                        }]
                    }
                }"),
                environmentName: EnvironmentSceneName);

            // The beat-0 AssignTrackParent applies inside LoadAll, and the environment enhancement
            // binds the descriptor root during LoadEnvironmentEnhancements; settle a frame at the
            // loaded beat-0 cursor before inspecting the resulting ownership.
            yield return null;
            yield return null;

            try
            {
                var context = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
                var descriptor = context.Descriptor;
                Assert.That(descriptor, Is.Not.Null, "The DefaultEnvironment descriptor did not load.");
                Assert.That(descriptor.ID, Is.EqualTo(EnvironmentSceneName));

                var environmentScene = SceneManager.GetSceneByName(EnvironmentSceneName);
                Assert.That(
                    environmentScene.IsValid() && environmentScene.isLoaded,
                    Is.True,
                    $"The additive {EnvironmentSceneName} scene must remain loaded alongside {MapperSceneName}.");
                var mapperScene = SceneManager.GetSceneByName(MapperSceneName);
                Assert.That(
                    mapperScene.IsValid() && mapperScene.isLoaded,
                    Is.True,
                    $"The live {MapperSceneName} scene must be loaded before the reload.");

                // Non-vacuity: the reported bindings must actually engage. envRoot has a parent from
                // AssignTrackParent, and the enhancement bound the descriptor root transform to envRoot.
                var tracks = Object.FindAnyObjectByType<TracksManager>();
                Assert.That(
                    tracks.TryGetAnimationTrack(RootTrackName, out var rootTrack),
                    Is.True,
                    "The envRoot animation track was not created.");
                Assert.That(
                    tracks.TryGetAnimationTrack(ParentTrackName, out var parentTrack),
                    Is.True,
                    "The parent animation track was not created.");
                Assert.That(
                    rootTrack.Parents.Contains(parentTrack),
                    Is.True,
                    "AssignTrackParent did not bind envRoot under parent at beat 0.");
                Assert.That(
                    rootTrack.Children.Any(child => child.LocalTarget == descriptor.transform),
                    Is.True,
                    "The environment enhancement did not bind the environment root to envRoot.");
                Assert.That(
                    descriptor.gameObject.scene,
                    Is.EqualTo(mapperScene),
                    "The test requires track parenting to move the descriptor root physically into 03_Mapper.");

                // Ownership remains the additive scene even though the hierarchy moved.
                Assert.That(
                    descriptor.OwnedScene,
                    Is.EqualTo(environmentScene),
                    "EnvironmentDescriptor must retain explicit ownership of its additive environment scene.");

                var previousDescriptor = descriptor;
                yield return TestUtils.ReloadMap(
                    3,
                    new JSONObject { ["version"] = "3.2.0" },
                    environmentName: EnvironmentSceneName);
                yield return null;

                mapperScene = SceneManager.GetSceneByName(MapperSceneName);
                Assert.That(
                    mapperScene.IsValid() && mapperScene.isLoaded,
                    Is.True,
                    $"The in-place reload must not unload the live {MapperSceneName} scene.");
                Assert.That(
                    previousDescriptor == null,
                    Is.True,
                    "The track-parented previous descriptor must be destroyed cleanly during environment cleanup.");
                Assert.That(
                    context.Descriptor != null,
                    Is.True,
                    "The reload did not create a replacement EnvironmentDescriptor.");
                Assert.That(
                    context.Descriptor != previousDescriptor,
                    Is.True,
                    "The reload reused the previous descriptor instead of loading a fresh environment.");

                var reloadedEnvironmentScene = SceneManager.GetSceneByName(EnvironmentSceneName);
                Assert.That(
                    reloadedEnvironmentScene.IsValid() && reloadedEnvironmentScene.isLoaded,
                    Is.True,
                    $"The replacement {EnvironmentSceneName} scene must be valid and loaded.");
                Assert.That(
                    context.Descriptor.OwnedScene,
                    Is.EqualTo(reloadedEnvironmentScene),
                    "The replacement descriptor must own the freshly loaded additive environment scene.");
            }
            finally
            {
                var cleanupContext = Object.FindAnyObjectByType<BeatmapRuntimeContext>();
                var cleanupDescriptor = cleanupContext != null ? cleanupContext.Descriptor : null;
                if (cleanupDescriptor != null && cleanupDescriptor.transform.parent != null)
                {
                    var ownedScene = SceneManager.GetSceneByName(cleanupDescriptor.ID);

                    cleanupDescriptor.transform.SetParent(null);
                    if (ownedScene.IsValid() && ownedScene.isLoaded)
                    {
                        if (cleanupDescriptor.gameObject.scene != ownedScene)
                            SceneManager.MoveGameObjectToScene(cleanupDescriptor.gameObject, ownedScene);
                    }
                    else
                    {
                        if (cleanupContext != null)
                            cleanupContext.SetEnvironment(null);
                        Object.DestroyImmediate(cleanupDescriptor.gameObject);
                    }
                }
            }
        }

        [UnityOneTimeTearDown]
        public IEnumerator RestoreEmptyMap()
        {
            yield return TestUtils.ReloadMap(3,
                new JSONObject { ["version"] = "3.2.0" }, forceSceneReload: true);
        }
    }

    public class EnvironmentTargetDestructionProbe : MonoBehaviour
    {
        public System.Action OnTargetDestroyed;

        private void OnDestroy() => OnTargetDestroyed?.Invoke();
    }
}
