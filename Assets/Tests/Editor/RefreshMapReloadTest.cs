using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Beatmap.Base;
using Beatmap.Enums;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    public class RefreshMapReloadTest : TestBase
    {
        private const string DifficultyFileName = "ExpertPlusLawless.dat";
        private const float ResumeBeat = 20f;

        private const string InfoDatJson =
            "{\"_version\":\"2.1.0\"," +
            "\"_songName\":\"test\",\"_songSubName\":\"\",\"_songAuthorName\":\"test\"," +
            "\"_levelAuthorName\":\"test\",\"_beatsPerMinute\":120," +
            "\"_songTimeOffset\":0,\"_shuffle\":0,\"_shufflePeriod\":0.5," +
            "\"_previewStartTime\":0,\"_previewDuration\":10," +
            "\"_songFilename\":\"song.ogg\",\"_coverImageFilename\":\"cover.jpg\"," +
            "\"_environmentName\":\"DefaultEnvironment\",\"_difficultyBeatmapSets\":[]}";

        private const string LegacyBpmDifficultyJson =
            "{\"_version\":\"2.6.0\"," +
            "\"_notes\":[{\"_time\":6,\"_lineIndex\":1,\"_lineLayer\":0,\"_type\":0,\"_cutDirection\":1}]," +
            "\"_obstacles\":[{\"_time\":3,\"_lineIndex\":0,\"_type\":0,\"_duration\":4,\"_width\":1}]," +
            "\"_events\":[]," +
            "\"_customData\":{\"_BPMChanges\":[" +
                "{\"_time\":4,\"_BPM\":240,\"_beatsPerBar\":4,\"_metronomeOffset\":4}]}}";

        private string mapDirectory;
        private string difficultyPath;
        private BaseDifficulty liveMap;
        private bool previousIgnoreFailingMessages;
        private bool restoreIgnoreFailingMessages;
        private AudioTimeSyncController clock;
        private bool previousClockEnabled;
        private int previousLatencyCompensation;
        private float previousSongSpeed = 10f;
        private bool previousAnimations;
        private UIMode mode;
        private CameraManager cameras;
        private bool skipSharedObjectCleanup;

        protected override IEnumerator OnMapLoaded()
        {
            previousLatencyCompensation = Settings.Instance.AudioLatencyCompensation;
            previousAnimations = Settings.Instance.Animations;
            if (Settings.NonPersistentSettings.TryGetValue("SongSpeed", out var songSpeed))
                previousSongSpeed = Convert.ToSingle(songSpeed);
            yield break;
        }

        protected override void CleanupTestObjects()
        {
            if (!skipSharedObjectCleanup)
                base.CleanupTestObjects();
        }

        private static InfoDifficulty CreateDifficultyInfo(
            List<string> customRequirements = null,
            float? noteJumpSpeed = 14f)
        {
            var info = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Lawless" })
            {
                Difficulty = "ExpertPlus",
                BeatmapFileName = DifficultyFileName,
                LightshowFileName = "MissingTestLightshow.dat"
            };
            if (noteJumpSpeed.HasValue)
                info.NoteJumpSpeed = noteJumpSpeed.Value;
            if (customRequirements != null)
                info.CustomRequirements = customRequirements;
            return info;
        }

        private void CreateTempSongFolder(string serializedDifficulty, bool writeInfoDat = false)
        {
            mapDirectory = PathUtils.Combine(
                Application.dataPath,
                "..",
                "..",
                "Scratch",
                "RefreshMapReloadTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapDirectory);
            if (writeInfoDat)
                File.WriteAllText(PathUtils.Combine(mapDirectory, "Info.dat"), InfoDatJson);
            difficultyPath = PathUtils.Combine(mapDirectory, DifficultyFileName);
            File.WriteAllText(difficultyPath, serializedDifficulty);
            BeatSaberSongContainer.Instance.Info.Directory = mapDirectory;
            BeatSaberSongContainer.Instance.Map.DirectoryAndFile = difficultyPath;
        }

        private IEnumerator LoadRealDirectoryMap(
            int version,
            JSONNode fixture,
            float beatsPerMinute = 100f,
            string environmentName = null,
            List<string> customRequirements = null,
            float? noteJumpSpeed = 14f,
            bool writeInfoDat = false,
            int songLengthSeconds = 60)
        {
            var serialized = fixture.ToString();
            yield return TestUtils.ReloadMap(
                version,
                JSON.Parse(serialized),
                beatsPerMinute: beatsPerMinute,
                environmentName: environmentName,
                songLengthSeconds: songLengthSeconds,
                difficultyInfo: CreateDifficultyInfo(customRequirements, noteJumpSpeed));
            CreateTempSongFolder(serialized, writeInfoDat);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }

        private IEnumerator LoadLegacyBpmMapFromRealDirectory()
        {
            yield return LoadRealDirectoryMap(
                2,
                JSON.Parse(LegacyBpmDifficultyJson),
                beatsPerMinute: 120f,
                writeInfoDat: true);
        }

        private IEnumerator LoadOneNoteMapFromRealDirectory()
        {
            yield return LoadRealDirectoryMap(
                3,
                JSON.Parse(@"{
                    ""version"":""3.3.0"",
                    ""bpmEvents"":[{""b"":0,""m"":100}],
                    ""colorNotes"":[{""b"":4,""x"":1,""y"":1,""c"":0,""d"":8}]
                }"),
                environmentName: "DefaultEnvironment",
                customRequirements: new List<string>());
            Object.FindAnyObjectByType<AudioTimeSyncController>().MoveToJsonTime(0f);
        }

        private IEnumerator LoadMissingDifficultyMapFromRealDirectory()
        {
            yield return LoadRealDirectoryMap(
                3,
                JSON.Parse(@"{
                    ""version"":""3.3.0"",
                    ""bpmEvents"":[{""b"":0,""m"":100}],
                    ""colorNotes"":[{""b"":2,""x"":1,""y"":1,""c"":0,""d"":1}]
                }"));
        }

        private IEnumerator LoadDeletedCustomDataMapFromRealDirectory()
        {
            yield return LoadRealDirectoryMap(
                3,
                JSON.Parse(@"{
                    ""version"":""3.3.0"",
                    ""bpmEvents"":[{""b"":0,""m"":100}],
                    ""customData"":{
                        ""pointDefinitions"":{""resurrectPoint"":[[0,0,0,0],[1,1,1,1]]},
                        ""materials"":{""resurrectMaterial"":{""shader"":""Standard"",""color"":[1,1,1,1]}},
                        ""_customKeep"":123
                    }
                }"),
                customRequirements: new List<string> { "Chroma", "Noodle Extensions" });
        }

        private IEnumerator LoadArcMapFromRealDirectory()
        {
            yield return LoadRealDirectoryMap(
                3,
                JSON.Parse(@"{
                    ""version"":""3.3.0"",
                    ""bpmEvents"":[{""b"":0,""m"":100}],
                    ""colorNotes"":[{""b"":4,""x"":1,""y"":0,""c"":0,""d"":1,""a"":20}],
                    ""sliders"":[{""b"":4,""c"":0,""x"":1,""y"":0,""d"":1,""mu"":1,""tb"":6,""tx"":2,""ty"":0,""tc"":1,""tmu"":1,""m"":0}]
                }"));
        }

        private IEnumerator LoadLatencyFixture()
        {
            Settings.Instance.AudioLatencyCompensation = 100;
            Settings.ManuallyNotifySettingUpdatedEvent("SongSpeed", 10f);
            yield return LoadRealDirectoryMap(
                3,
                LatencyFixture(),
                beatsPerMinute: 120f,
                songLengthSeconds: 60);

            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            clock.MoveToSongBpmTime(ResumeBeat + 0.2f);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, ResumeBeat);
        }

        private static JSONNode LatencyFixture() => JSON.Parse(@"{
            ""version"":""3.2.0"",
            ""bpmEvents"":[{""b"":0,""m"":120}],
            ""colorNotes"":[{""b"":16,""x"":0,""y"":0,""c"":0,""d"":8,""customData"":{""fake"":true}}],
            ""obstacles"":[{""b"":2,""x"":0,""y"":0,""d"":20,""w"":1,""h"":1,""customData"":{""fake"":true}}]
        }");

        private IEnumerator LoadDragonsFixture()
        {
            Settings.Instance.Animations = true;
            yield return LoadRealDirectoryMap(
                3,
                JSON.Parse(@"{""version"":""3.3.0"",""basicBeatmapEvents"":[
                    {""b"":2,""et"":2,""i"":1,""f"":1}
                ]}"),
                beatsPerMinute: 120f,
                environmentName: "DragonsEnvironment",
                noteJumpSpeed: null);
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            mode.SetUIMode(UIModeType.Preview, false);
            cameras.SelectCamera(CameraType.Playing);
            clock.MoveToJsonTime(0f);
            yield return null;
        }

        private IEnumerator OpenRefreshDialogAndClick(int option)
        {
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));
            ((Button)buttons[option].Selectable).onClick.Invoke();
        }

        private IEnumerator WaitForReloadComplete()
        {
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var deadline = Time.realtimeSinceStartup + 30f;
            while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                yield return null;

            yield return null;
            yield return null;
        }

        private IEnumerator TriggerRefreshAndWait(int option, bool requireLevelLoaded = false)
        {
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var loaded = false;
            Action onLoaded = () => loaded = true;
            if (requireLevelLoaded)
                LoadInitialMap.OnLevelLoaded += onLoaded;
            try
            {
                yield return OpenRefreshDialogAndClick(option);
                var deadline = Time.realtimeSinceStartup + 30f;
                if (requireLevelLoaded)
                {
                    while ((!loaded || initialMapLoader.IsReloading) && Time.realtimeSinceStartup < deadline)
                        yield return null;

                    Assert.That(loaded, Is.True, "Reload did not finish loading its environment.");
                }
                else
                {
                    while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                        yield return null;
                }

                yield return null;
                yield return null;
            }
            finally
            {
                if (requireLevelLoaded)
                    LoadInitialMap.OnLevelLoaded -= onLoaded;
            }
        }

        private static string TrackLaneFixtureJson(string track) => @"{
            ""version"":""3.3.0"",
            ""bpmEvents"":[{""b"":0,""m"":100}],
            ""colorNotes"":[{""b"":2,""x"":1,""y"":1,""c"":0,""d"":1,""customData"":{""track"":""" + track + @"""}}]
        }";

        private static CustomEventGridContainer Collection() =>
            BeatmapObjectContainerCollection.GetCollectionForType<CustomEventGridContainer>(ObjectType.CustomEvent);

        private static ParticleLightTimeline FindTypeTwoParticleTimeline()
        {
            var timeline = Object.FindAnyObjectByType<BeatmapRuntimeContext>()
                .Descriptor.BasicEventEffectManager.GetEffect<ParticleLightTimeline>(2);
            Assert.That(timeline, Is.Not.Null, "DragonsEnvironment has no type-2 particle light timeline.");
            Assert.That(timeline.Visual, Is.Not.Null);
            Assert.That(timeline.Visual.ParticleSystem, Is.Not.Null);
            return timeline;
        }

        private IEnumerator ReloadEventsFromDialog()
        {
            var mapperScene = clock.gameObject.scene;
            var previousTime = clock.CurrentSongBpmTime;
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "Ctrl+R did not open the refresh dialog.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));
            Assert.DoesNotThrow(
                () => ((Button)buttons[2].Selectable).onClick.Invoke(),
                "The events reload must not throw while retiming the map.");
            yield return null;
            yield return null;
            Assert.That(clock.gameObject.scene, Is.EqualTo(mapperScene), "Events reload replaced the mapper scene.");
            Assert.That(
                clock.CurrentSongBpmTime,
                Is.EqualTo(previousTime).Within(0.001f),
                "Events reload moved the cursor.");
        }

        private IEnumerator Seek(float beat)
        {
            clock.MoveToJsonTime(beat);
            yield return null;
            yield return null;
        }

        private static void AssertColor(Color actual, Color expected, string message)
        {
            Assert.That(actual.r, Is.EqualTo(expected.r).Within(0.00001f), message);
            Assert.That(actual.g, Is.EqualTo(expected.g).Within(0.00001f), message);
            Assert.That(actual.b, Is.EqualTo(expected.b).Within(0.00001f), message);
            Assert.That(actual.a, Is.EqualTo(expected.a).Within(0.00001f), message);
        }

        [UnityTest]
        public IEnumerator NotesReloadKeepsConvertedV2BpmChanges()
        {
            yield return LoadLegacyBpmMapFromRealDirectory();

            var container = BeatSaberSongContainer.Instance;
            var map = container.Map;
            Assert.That(map, Is.Not.Null);
            Assert.That(
                map.BpmChanges,
                Is.Empty,
                "Initial load must consume the legacy _BPMChanges list.");
            var convertedChange = map.BpmEvents.SingleOrDefault(evt => Mathf.Approximately(evt.Bpm, 240f));
            Assert.That(
                convertedChange,
                Is.Not.Null,
                "Initial load must convert the legacy _BPMChanges entry into an official bpm event.");
            Assert.That(
                convertedChange.JsonTime,
                Is.EqualTo(4f).Within(0.001f),
                "The converted BPM event must sit on grid beat 4.");
            var note = map.Notes.Single();
            Assert.That(
                note.JsonTime,
                Is.EqualTo(8f).Within(0.001f),
                "The legacy note at _time 6 must convert to grid beat 8 under the 240 BPM section.");
            Assert.That(
                note.SongBpmTime,
                Is.EqualTo(6f).Within(0.001f),
                "Conversion must preserve the note's 3-second position (6 beats at 120 BPM).");
            yield return TriggerRefreshAndWait(0);

            // The on-disk difficulty still carries _BPMChanges, so a correct notes reload must rebuild
            // the same converted timeline: the 240 BPM event survives and the note stays on grid beat 8.
            map = container.Map;
            var retainedChange = map.BpmEvents.SingleOrDefault(evt => Mathf.Approximately(evt.Bpm, 240f));
            Assert.That(
                retainedChange,
                Is.Not.Null,
                "Notes reload dropped the converted 240 BPM event instead of re-converting _BPMChanges.");
            Assert.That(
                retainedChange.JsonTime,
                Is.EqualTo(4f).Within(0.001f),
                "The retained BPM event must sit on grid beat 4.");
            var reloadedNote = map.Notes.Single();
            Assert.That(
                reloadedNote.JsonTime,
                Is.EqualTo(8f).Within(0.001f),
                "Notes reload reverted the converted note back to its raw _time 6.");
            Assert.That(
                reloadedNote.SongBpmTime,
                Is.EqualTo(6f).Within(0.001f),
                "Notes reload moved the note off its 3-second position.");
        }

        [UnityTest]
        public IEnumerator MidFlightPasteDuringFullReloadDoesNotSurviveOrMutateReloadedMap()
        {
            skipSharedObjectCleanup = true;
            previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            restoreIgnoreFailingMessages = true;
            LogAssert.ignoreFailingMessages = false;
            yield return LoadOneNoteMapFromRealDirectory();

            var noteGrid = Object.FindAnyObjectByType<NoteGridContainer>();
            var selection = Object.FindAnyObjectByType<SelectionController>();
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var outgoingMap = BeatSaberSongContainer.Instance.Map;
            var originalNote = noteGrid.MapObjects.Single();

            Assert.That(outgoingMap.Notes.Count, Is.EqualTo(1), "The fixture must contain exactly one note.");
            Assert.That(noteGrid.MapObjects, Is.SameAs(outgoingMap.Notes),
                "The loaded note collection must alias the outgoing map before refresh.");

            SelectionController.Select(originalNote);
            selection.Copy();
            Assert.That(SelectionController.CopiedObjects.Count, Is.EqualTo(1),
                "The real Copy path must place the note in CopiedObjects for Paste.");

            // Ctrl+R -> Full through the real DialogBox path. Closing the dialog restores input while the nested
            // ReloadCurrentMapInPlace coroutine continues unloading and loading the environment scene.
            foreach (var existingDialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                existingDialog.Close();

            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));

            var levelLoaded = false;
            Action onLevelLoaded = () => levelLoaded = true;
            var reloadingAfterClick = false;
            var reloadingAtPaste = false;
            Exception clickFailure = null;
            Exception pasteFailure = null;

            LoadInitialMap.OnLevelLoaded += onLevelLoaded;
            try
            {
                try
                {
                    ((Button)buttons[4].Selectable).onClick.Invoke();
                }
                catch (Exception exception)
                {
                    clickFailure = exception;
                }

                reloadingAfterClick = initialMapLoader.IsReloading;
                yield return null;
                reloadingAtPaste = initialMapLoader.IsReloading;

                // Reproduce the restored-input race with the same public entry point reached by Ctrl+V.
                try
                {
                    selection.Paste();
                }
                catch (Exception exception)
                {
                    pasteFailure = exception;
                }

                var deadline = Time.realtimeSinceStartup + 30f;
                while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                    yield return null;

                yield return null;
                yield return null;
            }
            finally
            {
                LoadInitialMap.OnLevelLoaded -= onLevelLoaded;
            }

            Assert.That(clickFailure, Is.Null, $"Starting the Full reload threw unexpectedly: {clickFailure}");
            Assert.That(reloadingAfterClick, Is.True,
                "The Full reload must already be in-flight immediately after the Full dialog result.");
            Assert.That(reloadingAtPaste, Is.True,
                "The paste did not execute while ReloadCurrentMapInPlace was in-flight, so it did not reproduce the race.");
            Assert.That(levelLoaded, Is.True, "The in-place reload did not finish loading the replacement environment.");
            Assert.That(pasteFailure, Is.Null,
                $"A user paste during an in-flight Full reload threw instead of being gated or applied safely: {pasteFailure}");

            var activeMap = BeatSaberSongContainer.Instance.Map;
            Assert.That(activeMap, Is.Not.Null, "The completed Full reload must leave a live map installed.");
            Assert.That(ReferenceEquals(activeMap, outgoingMap), Is.False,
                "The completed Full reload should install the file-backed replacement map.");
            Assert.That(noteGrid.MapObjects, Is.SameAs(activeMap.Notes),
                "The completed Full reload must rebind the note collection to the active map's list.");

            // The paste must never mutate the outgoing map while the reload is replacing it.
            Assert.That(outgoingMap.Notes.Count, Is.EqualTo(1),
                "The in-flight paste mutated the outgoing map's note list from 1 note to 2.");

            if (activeMap.Notes.Count == 1)
            {
                Assert.That(noteGrid.MapObjects.Count, Is.EqualTo(1));
                Assert.That(SelectionController.SelectedObjects, Is.Empty,
                    "A rejected in-flight paste left a selected object that is not part of the active map.");
            }
            else
            {
                Assert.That(activeMap.Notes.Count, Is.EqualTo(2),
                    "If the paste is not rejected, it must be applied only to the active replacement map.");
                Assert.That(noteGrid.MapObjects.Count, Is.EqualTo(activeMap.Notes.Count),
                    "The active map and its note collection diverged after the in-flight paste.");
                Assert.That(SelectionController.SelectedObjects.Count, Is.EqualTo(1),
                    "A coherently applied paste should retain only the pasted note as selected.");
                var selectedNote = (BaseNote)SelectionController.SelectedObjects.Single();
                Assert.That(activeMap.Notes.Contains(selectedNote), Is.True,
                    "The selected pasted note is absent from the active map.");
                Assert.That(noteGrid.MapObjects.Contains(selectedNote), Is.True,
                    "The selected pasted note is absent from the active note collection.");
            }
        }

        [UnityTest]
        public IEnumerator FullReloadWithMissingDifficultyFilePreservesLiveMap()
        {
            yield return LoadMissingDifficultyMapFromRealDirectory();

            var container = BeatSaberSongContainer.Instance;
            liveMap = container.Map;
            Assert.That(liveMap, Is.Not.Null);
            Assert.That(liveMap.Notes.Count, Is.GreaterThanOrEqualTo(1), "The fixture must load with at least one note.");
            Assert.That(File.Exists(difficultyPath), Is.True, "The on-disk difficulty file must exist before the rename.");

            // An external rename/deletion removes the file the live map was loaded from.
            File.Move(difficultyPath, difficultyPath + ".renamed");
            Assert.That(File.Exists(difficultyPath), Is.False);

            // Ctrl+R opens the refresh dialog; option 4 is "refreshmap.full".
            Object.FindAnyObjectByType<RefreshMapController>().InitiateRefreshConversation();
            yield return null;
            var dialog = Object.FindAnyObjectByType<DialogBox>();
            Assert.That(dialog, Is.Not.Null, "The refresh dialog did not open.");
            var buttons = dialog.GetComponentsInChildren<ButtonComponent>();
            Assert.That(buttons.Length, Is.EqualTo(6));

            Exception reloadError = null;
            try
            {
                ((Button)buttons[4].Selectable).onClick.Invoke();
            }
            catch (Exception e)
            {
                // The coroutine runs synchronously to its first yield, so UpdateMapData's
                // NullReferenceException on the null map propagates back through the button click.
                reloadError = e;
            }

            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var deadline = Time.realtimeSinceStartup + 30f;
            while (initialMapLoader.IsReloading && Time.realtimeSinceStartup < deadline)
                yield return null;

            yield return null;
            yield return null;

            Assert.That(
                reloadError,
                Is.Null,
                "Full reload propagated an exception instead of handling the missing difficulty file.");
            Assert.That(
                container.Map,
                Is.Not.Null,
                "A missing difficulty file must not replace the live map with null.");
            Assert.That(
                ReferenceEquals(container.Map, liveMap),
                Is.True,
                "The failed reload swapped out the open map instead of keeping it usable.");
        }

        [UnityTest]
        public IEnumerator OtherReloadDoesNotResurrectDeletedV3CustomData()
        {
            skipSharedObjectCleanup = true;
            yield return LoadDeletedCustomDataMapFromRealDirectory();

            var map = BeatSaberSongContainer.Instance.Map;
            Assert.That(map, Is.Not.Null);
            Assert.That(map.PointDefinitions.Count, Is.EqualTo(1), "The fixture must load one point definition.");
            Assert.That(map.Materials.Count, Is.EqualTo(1), "The fixture must load one material.");

            // The mapper deletes the only point definition and material from the .dat on disk,
            // while the unrelated customData key stays intact.
            var edited = JSON.Parse(File.ReadAllText(difficultyPath));
            edited["customData"].Remove("pointDefinitions");
            edited["customData"].Remove("materials");
            File.WriteAllText(difficultyPath, edited.ToString());

            yield return TriggerRefreshAndWait(3, true);

            map = BeatSaberSongContainer.Instance.Map;
            Assert.That(
                map.PointDefinitions.Count,
                Is.EqualTo(0),
                "Other reload must drop the point definition deleted on disk.");
            Assert.That(
                map.Materials.Count,
                Is.EqualTo(0),
                "Other reload must drop the material deleted on disk.");

            Assert.That(map.Save(), Is.True, "The reloaded map failed to serialize.");
            var saved = JSON.Parse(File.ReadAllText(difficultyPath));
            var savedCustomData = saved["customData"];
            Assert.That(
                savedCustomData["_customKeep"].AsInt,
                Is.EqualTo(123),
                "Saving must preserve unrelated customData keys.");
            Assert.That(
                savedCustomData["pointDefinitions"].Count,
                Is.EqualTo(0),
                "Saving resurrected the deleted pointDefinitions section from stale raw customData.");
            Assert.That(
                savedCustomData["materials"].Count,
                Is.EqualTo(0),
                "Saving resurrected the deleted materials section from stale raw customData.");
        }

        [UnityTest]
        public IEnumerator ReloadWhilePlayingResumesWithoutDoubleLatencyCompensation([Values(0, 4)] int option)
        {
            skipSharedObjectCleanup = true;
            yield return LoadLatencyFixture();
            Assert.That(clock.IsPlaying, Is.True, "Fixture must be playing before refresh.");
            Assert.That(
                clock.CurrentSongBpmTime,
                Is.EqualTo(ResumeBeat).Within(0.01f),
                "Playback must sit at visual beat 20 before refresh.");

            yield return TriggerRefreshAndWait(option, option >= 3);

            // Partial reloads run synchronously today; if the coroutine ever yields mid-flight,
            // wait for the resume instead of racing its intermediate paused state.
            var resumeDeadline = Time.realtimeSinceStartup + 10f;
            while (!clock.IsPlaying && Time.realtimeSinceStartup < resumeDeadline)
                yield return null;

            // Re-pin the production playing state deterministically (same contract as
            // TestUtils playback helpers) so a headless audio backend cannot auto-stop it.
            if (clock.IsPlaying)
            {
                clock.SongAudioSource.Stop();
                clock.StopScheduled = true;
            }

            yield return null;
            yield return null;

            Assert.That(clock.IsPlaying, Is.True, "Refresh must resume the playback it paused.");
            Assert.That(
                clock.CurrentSongBpmTime,
                Is.EqualTo(ResumeBeat).Within(0.05f),
                "Resuming applied AudioLatencyCompensation a second time — the visual beat shifted backwards to ~19.8 instead of holding 20.0.");
        }

        [UnityTest]
        public IEnumerator NotesReloadPreservesArcHeadAndTailAttachments()
        {
            yield return LoadArcMapFromRealDirectory();

            var container = BeatSaberSongContainer.Instance;
            Assert.That(container.Map.Notes.Count, Is.EqualTo(1), "The fixture must load exactly one note.");
            Assert.That(container.Map.Arcs.Count, Is.EqualTo(1), "The fixture must load exactly one arc.");

            var initialArc = container.Map.Arcs[0];
            Assert.That(
                initialArc.HeadNotes.Count,
                Is.EqualTo(1),
                "Initial load must attach the head note through NoteManager.Refresh() on OnLevelLoaded.");

            BaseNote initialHeadNote = null;
            foreach (var note in initialArc.HeadNotes)
                initialHeadNote = note;
            Assert.That(
                initialHeadNote.AngleOffset,
                Is.EqualTo(20),
                "The attached head note must carry its 20-degree angle offset.");

            yield return TriggerRefreshAndWait(0);

            Assert.That(
                container.Map.Arcs.Count,
                Is.EqualTo(1),
                "The notes reload must reload the same single arc from disk.");
            var reloadedArc = container.Map.Arcs[0];
            Assert.That(
                reloadedArc.HeadNotes.Count,
                Is.EqualTo(1),
                "Notes reload dropped the arc's head note attachment: RefreshMapController replaced "
                    + "map.Notes/map.Arcs and reloaded their collections without running NoteManager.Refresh(), "
                    + "so the reloaded arc keeps an empty HeadNotes set and the arc endpoint loses the "
                    + "attached note's offset/angle.");

            BaseNote reloadedHeadNote = null;
            foreach (var note in reloadedArc.HeadNotes)
                reloadedHeadNote = note;
            Assert.That(
                ReferenceEquals(reloadedHeadNote, container.Map.Notes[0]),
                Is.True,
                "The reloaded arc must attach the reloaded head note instance, not a stale object.");
            Assert.That(
                reloadedHeadNote.AngleOffset,
                Is.EqualTo(20),
                "The reloaded arc must keep the attached note's 20-degree angle offset.");
        }

        [UnityTest]
        public IEnumerator EventsReloadUpdatesParticleLightTimelineToNewEvents()
        {
            skipSharedObjectCleanup = true;
            yield return LoadDragonsFixture();

            var particleTimeline = FindTypeTwoParticleTimeline();
            var scheme = particleTimeline.Visual.ColorSchemeProvider.ColorScheme;

            // Beat 2 event value 1 turns the type-2 particle emitter on with the left (red) color.
            yield return Seek(3f);
            AssertColor(
                particleTimeline.Visual.ParticleSystem.main.startColor.color,
                scheme.EnvironmentLeftColor,
                "The initial type-2 value-1 event did not light the Dragons particles with the left color.");

            // Edit the difficulty file on disk (value 1 -> 5), then reload only the events collection.
            var updated = JSON.Parse(File.ReadAllText(difficultyPath));
            updated["basicBeatmapEvents"][0]["i"] = 5;
            File.WriteAllText(difficultyPath, updated.ToString());
            yield return ReloadEventsFromDialog();

            yield return Seek(3f);
            var reloadedEvent = BeatSaberSongContainer.Instance.Map.Events.Single(evt => evt.Type == 2);
            Assert.That(
                reloadedEvent.Value,
                Is.EqualTo(5),
                "The events reload did not install the edited difficulty event.");
            AssertColor(
                particleTimeline.Visual.ParticleSystem.main.startColor.color,
                scheme.EnvironmentRightColor,
                "The Dragons particle emitter kept the stale value-1 event after the events reload.");
        }

        [UnityTest]
        public IEnumerator NotesReloadRetargetsTrackLanesToRenamedTrack()
        {
            var previousSplit = Settings.Instance.SplitCustomEventsByTrack;
            Settings.ApplyOptionByName(nameof(Settings.SplitCustomEventsByTrack), true);
            try
            {
                yield return LoadRealDirectoryMap(
                    3,
                    JSON.Parse(TrackLaneFixtureJson("before")));

                Object.FindAnyObjectByType<EditModeContext>().EditingMode = EditingMode.Gameplay;
                var collection = Collection();
                yield return null;

                Assert.That(
                    collection.Lanes.Any(lane => lane.Type == "AnimateTrack" && lane.Label == "before"),
                    Is.True,
                    "Split lanes must expose the loaded note's track \"before\".");

                File.WriteAllText(difficultyPath, TrackLaneFixtureJson("after"));
                yield return TriggerRefreshAndWait(0);

                var container = BeatSaberSongContainer.Instance;
                Assert.That(container.Map.Notes.Count, Is.EqualTo(1));
                Assert.That(
                    container.Map.Notes[0].CustomTrack?.Value,
                    Is.EqualTo("after"),
                    "The notes reload must install the externally edited track name.");
                Assert.That(
                    collection.Lanes.Any(lane => lane.Type == "AnimateTrack" && lane.Label == "after"),
                    Is.True,
                    "The lane index must gain a lane for the reloaded note's track \"after\".");
                Assert.That(
                    collection.Lanes.Any(lane => lane.Label == "before"),
                    Is.False,
                    "The replaced note's \"before\" lane must be dropped with its owner.");
            }
            finally
            {
                Settings.ApplyOptionByName(nameof(Settings.SplitCustomEventsByTrack), previousSplit);
            }
        }


        [UnityTearDown]
        public IEnumerator RestoreLiveMap()
        {
            var initialMapLoader = Object.FindAnyObjectByType<LoadInitialMap>();
            var deadline = Time.realtimeSinceStartup + 30f;
            while (initialMapLoader != null
                && initialMapLoader.IsReloading
                && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            foreach (var dialog in Object.FindObjectsByType<DialogBox>(FindObjectsSortMode.None))
                dialog.Close();

            SelectionController.DeselectAll();
            SelectionController.CopiedObjects.Clear();

            var container = BeatSaberSongContainer.Instance;
            if (container != null && container.Map == null && liveMap != null)
            {
                container.Map = liveMap;
                var mapLoader = Object.FindAnyObjectByType<MapLoader>();
                if (mapLoader != null)
                    mapLoader.UpdateMapData(liveMap);
            }

            if (clock != null)
            {
                if (clock.IsPlaying)
                    TestUtils.PauseDeterministicPlayback(clock);

                clock.enabled = previousClockEnabled;
            }

            if (mode != null)
                mode.SetUIMode(UIModeType.Normal, false);

            if (cameras != null)
                cameras.SelectCamera(CameraType.Editing);

            Settings.Instance.AudioLatencyCompensation = previousLatencyCompensation;
            Settings.Instance.Animations = previousAnimations;
            Settings.ManuallyNotifySettingUpdatedEvent("SongSpeed", previousSongSpeed);

            try
            {
                yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
                TestUtils.CaptureCurrentMapAsSharedBaseline();

                if (!string.IsNullOrEmpty(mapDirectory))
                {
                    try
                    {
                        if (Directory.Exists(mapDirectory))
                            Directory.Delete(mapDirectory, true);
                    }
                    catch (Exception)
                    {
                        // Best-effort cleanup; the Scratch directory is disposable.
                    }

                    mapDirectory = null;
                    difficultyPath = null;
                }
            }
            finally
            {
                if (restoreIgnoreFailingMessages)
                {
                    LogAssert.ignoreFailingMessages = previousIgnoreFailingMessages;
                    restoreIgnoreFailingMessages = false;
                }

                skipSharedObjectCleanup = false;
                liveMap = null;
                clock = null;
                mode = null;
                cameras = null;
            }
        }
    }
}
