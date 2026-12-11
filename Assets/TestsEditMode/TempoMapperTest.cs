using System;
using System.Linq;
using System.Reflection;
using Beatmap.Base;
using Beatmap.Base.Customs;
using Beatmap.Info;
using Beatmap.V2;
using Beatmap.V3;
using Beatmap.V4;
using NUnit.Framework;
using SimpleJSON;
using UnityEditor;
using UnityEngine;

namespace TestsEditMode
{
    public class TempoDetectorTest
    {
        [TestCase("steady")]
        [TestCase("steady with a late hit")]
        [TestCase("drift")]
        [TestCase("change")]
        [TestCase("slowdown")]
        [TestCase("half time")]
        [TestCase("half time", 120)]
        [TestCase("offset")]
        public void DetectBpmFollowsTheAudioGrid(string pattern, int hint = 110)
        {
            const int frequency = 8000;
            var times = new double[pattern == "half time" ? 121 : 80];
            times[0] = pattern == "offset" ? 0.24 : 0;
            for (var beat = 1; beat < times.Length; beat++)
            {
                var period = pattern switch
                {
                    "drift" => 0.5 + 0.05 * Math.Sin(beat * Math.PI / 40),
                    "change" when beat > 40 => 60d / 162,
                    "slowdown" when beat > 40 => 60d / 90,
                    "half time" when beat > 40 => 1,
                    _ => 0.5
                };
                times[beat] = times[beat - 1] + period;
            }
            if (pattern == "steady with a late hit") times[30] += 0.035;

            var audio = PulseTrain(times, frequency);

            var detected = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, hint);
            Assert.That(detected, Is.Not.Null);
            for (var beat = 2; beat < times.Length; beat++)
            {
                var actualBeat = detected.BeatAt((int)Math.Round(times[beat] * frequency));
                Assert.That(actualBeat, Is.EqualTo(beat).Within(0.12), $"Beat {beat} at {times[beat]:F3}s");
            }

            if (pattern.StartsWith("steady", StringComparison.Ordinal))
            {
                Assert.That(detected.Regions, Has.Count.EqualTo(1));
                Assert.That(detected.Bpm(0), Is.EqualTo(120).Within(0.1));
            }
            if (pattern == "change")
                Assert.That(detected.Bpm(detected.RegionAt(audio.Length - 1)), Is.EqualTo(162).Within(0.5));
            if (pattern == "slowdown")
                Assert.That(detected.Bpm(detected.RegionAt(audio.Length - 1)), Is.EqualTo(90).Within(0.5));
            if (pattern == "half time")
                Assert.That(detected.Bpm(detected.RegionAt(audio.Length - 1)), Is.EqualTo(60).Within(0.5));
        }

        [TestCase(105, 2)]
        [TestCase(322, 1)]
        [TestCase(322, 1, 329)]
        public void DetectBpmKeepsAPhaseLockedBeatOrItsOctave(double bpm, int pulsesPerBeat, double hint = 0)
        {
            const int frequency = 8000;
            var times = Enumerable.Range(0, 240).Select(pulse => pulse * 60 / (bpm * pulsesPerBeat)).ToArray();
            var audio = PulseTrain(times, frequency);
            var detected = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, hint > 0 ? hint : bpm);

            Assert.That(detected, Is.Not.Null);
            var measured = detected.Bpm(detected.Regions.Count - 1);
            Assert.That(new[] { bpm / 2, bpm, bpm * 2 }.Any(rate => Math.Abs(measured - rate) < 0.5), Is.True);
            for (var start = 2; (start + 4) * frequency <= detected.EndSample; start += 2)
            {
                var windowBpm = 15 * (detected.BeatAt((start + 4) * frequency) - detected.BeatAt(start * frequency));
                Assert.That(windowBpm, Is.EqualTo(measured).Within(0.5), $"Window starting at {start}s");
            }
        }

        [Test]
        public void DetectBpmExtrapolatesAQuietTailAtTheEstablishedTempo()
        {
            const int frequency = 8000;
            var times = new double[71];
            for (var beat = 1; beat < times.Length; beat++)
                times[beat] = times[beat - 1] + (beat < 25 ? 0.4 : 0.5);
            times[^1] += 0.1;
            var audio = PulseTrain(times, frequency);
            Array.Resize(ref audio, (int)Math.Round((times[^1] + 6) * frequency));

            var detected = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 120);

            Assert.That(detected, Is.Not.Null);
            var tail = detected.Regions[^1];
            Assert.That(tail.StartSampleIndex / (double)frequency, Is.EqualTo(times[^1]).Within(0.02));
            Assert.That(detected.Bpm(detected.Regions.Count - 1), Is.EqualTo(120).Within(0.5));
        }

        [TestCase(164.02, 164)]
        [TestCase(164.10, 164.10)]
        public void DetectBpmPrefersAnEquallySupportedMetadataOctave(double pulseBpm, double expectedBpm)
        {
            const int frequency = 8000;
            var times = Enumerable.Range(0, 520).Select(beat => beat * 60 / pulseBpm).ToArray();
            var audio = PulseTrain(times, frequency);
            var detected = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 82);

            Assert.That(detected, Is.Not.Null);
            Assert.That(detected.Bpm(detected.Regions.Count - 1), Is.EqualTo(expectedBpm).Within(0.005));
        }

        [Test]
        public void DetectBpmTracksThePulseThroughAlternatingAccents()
        {
            const int frequency = 8000;
            var times = new double[121];
            for (var beat = 1; beat < times.Length; beat++)
                times[beat] = times[beat - 1] + 0.49 + 0.015 * Math.Sin(beat / 12d);

            var audio = PulseTrain(times, frequency, alternateAccents: true);
            var detected = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 122);
            Assert.That(detected, Is.Not.Null);
            for (var beat = 0; beat + 8 < times.Length; beat += 4)
            {
                var start = (int)Math.Round(times[beat] * frequency);
                var end = (int)Math.Round(times[beat + 8] * frequency);
                var bpmPerBeat = 60d * frequency / (end - start);
                var expectedBpm = 8 * bpmPerBeat;
                var measuredBpm = (detected.BeatAt(end) - detected.BeatAt(start)) * bpmPerBeat;
                Assert.That(measuredBpm, Is.EqualTo(expectedBpm).Within(5), $"Window starting at beat {beat}");
            }
        }

        [TestCase(0, 120, 120)]
        [TestCase(16, 180, 120)]
        [TestCase(48, 180, 180)]
        public void DetectBpmFollowsMeterChangesOverTheSameUnderlyingPulse(int compoundStart,
            double openingBpm, double closingBpm)
        {
            const int frequency = 8000;
            const int subdivisionsPerSecond = 6;
            var audio = new float[48 * frequency];
            for (var tick = 0; tick < 48 * subdivisionsPerSecond; tick++)
            {
                var compound = tick >= compoundStart * subdivisionsPerSecond;
                var gain = compound
                    ? (tick % 6) switch { 0 => 1, 3 => 0.62, 2 or 4 => 0.34, _ => 0 }
                    : (tick % 8) switch { 0 => 1, 2 or 4 or 6 => 0.23, _ => 0 };
                var sample = (int)Math.Round(tick * frequency / (double)subdivisionsPerSecond);
                for (var i = 0; i < 160; i++)
                    audio[sample + i] = (float)(gain * Math.Sin(i * 0.3) * Math.Exp(-i / 25d));
            }

            var map = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 135);
            Assert.That(map, Is.Not.Null);
            double AverageBpm(int start) => 15 * (map.BeatAt((start + 4) * frequency) - map.BeatAt(start * frequency));
            Assert.That(AverageBpm(4), Is.EqualTo(openingBpm).Within(2));
            Assert.That(AverageBpm(32), Is.EqualTo(closingBpm).Within(2));
        }

        [TestCase(0, 105.33)]
        [TestCase(0.1, 79)]
        public void DetectBpmRequiresIndependentEvidenceForAnAlternateCrossPulse(double alternateGain,
            double expectedBpm)
        {
            const int frequency = 8000;
            const double period = 60d / 79;
            var audio = new float[62 * frequency];
            for (var time = 0d; time < 11; time += period) AddPulse(time, 1);
            for (var time = 47d; time < 61; time += period) AddPulse(time, 1);
            for (var span = 0; span < 12; span++)
            {
                var start = 11 + span * 3 * period + 0.03 * Math.Sin(span * 0.5);
                for (var beat = 0; beat < 4; beat++) AddPulse(start + beat * 0.75 * period, beat == 0 ? 1 : 0.62);
                for (var beat = 1; beat < 3; beat++) AddPulse(start + beat * period, alternateGain);
            }

            var map = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 79);
            Assert.That(map, Is.Not.Null);
            var averageBpm = 15 * (map.BeatAt(26 * frequency) - map.BeatAt(22 * frequency));
            Assert.That(averageBpm, Is.EqualTo(expectedBpm).Within(2));

            void AddPulse(double time, double gain)
            {
                var sample = (int)Math.Round(time * frequency);
                for (var i = 0; i < 160; i++)
                    audio[sample + i] += (float)(gain * Math.Sin(0.31 * i) * Math.Exp(-i / 25d));
            }
        }

        [Test]
        public void RefineWeakPulseRequiresContextAndPreservesAnEstablishedMeter()
        {
            var onsets = new double[3400];
            for (var frame = 0; frame < onsets.Length; frame += 49) onsets[frame] = 0.3;
            var original = Enumerable.Repeat(45, 68).ToArray();
            var periods = (int[])original.Clone();
            periods[35] = 67;

            TempoDetector.RefineWeakPulse(onsets, periods, original, default);

            Assert.That(periods[30], Is.EqualTo(49));
            Assert.That(periods[35], Is.EqualTo(67));
            Assert.That(periods[0], Is.EqualTo(45));
            Assert.That(periods[^1], Is.EqualTo(45));
        }

        [TestCase(0.035, false)]
        [TestCase(0.035, true)]
        [TestCase(0.3, false)]
        public void DetectBpmAlignsSupportedReferenceAndRejectsAnOffbeatGrid(double shift, bool fastSubdivision)
        {
            const int frequency = 8000;
            var times = new double[61];
            for (var beat = 1; beat < times.Length; beat++)
            {
                var period = beat <= 30 ? 0.5 : 0.75 + 0.02 * Math.Sin(beat / 4d);
                if (fastSubdivision && beat == 31) period = 0.18;
                times[beat] = times[beat - 1] + period;
            }

            var audio = PulseTrain(times, frequency);
            var endSample = audio.Length - 1;
            var boundaries = fastSubdivision ? new[] { 0, 20, 30, 31, 40, 60 } : new[] { 0, 20, 30, 40, 60 };
            var regions = new BpmInfoBpmRegion[boundaries.Length - 1];
            for (var i = 0; i < regions.Length; i++)
            {
                var beat = boundaries[i];
                var nextBeat = boundaries[i + 1];
                // A stale grid has extra beats as well as an offset.
                var startBeat = shift < 0.1 ? beat : beat * 1.2f;
                var endBeat = shift < 0.1 ? nextBeat : nextBeat * 1.2f;
                regions[i] = new BpmInfoBpmRegion
                {
                    StartSampleIndex = i == 0 ? 0 : regions[i - 1].EndSampleIndex,
                    EndSampleIndex = i == regions.Length - 1 ? endSample
                        : (int)Math.Round((times[nextBeat] + shift) * frequency),
                    StartBeat = startBeat,
                    EndBeat = endBeat
                };
            }

            var reference = new TempoMap(regions, frequency);
            var detected = TempoDetector.Detect(audio, frequency, frequency, endSample, 120, reference: reference);
            Assert.That(detected, Is.Not.Null);
            if (shift < 0.1)
            {
                Assert.That(detected.Regions[^1].EndBeat, Is.EqualTo(reference.Regions[^1].EndBeat));
                foreach (var beat in new[] { 20, 40 })
                {
                    var anchor = detected.Regions.Single(region => region.StartBeat == beat);
                    Assert.That(anchor.StartSampleIndex / (double)frequency, Is.EqualTo(times[beat]).Within(0.02));
                }
                if (fastSubdivision)
                {
                    var sample = (int)Math.Round((times[30] + times[31]) / 2 * frequency);
                    Assert.That(detected.Bpm(detected.RegionAt(sample)), Is.GreaterThan(240));
                }
            }
            else
            {
                var independent = TempoDetector.Detect(audio, frequency, frequency, endSample, 120);
                Assert.That(independent, Is.Not.Null);
                Assert.That(detected.Regions, Is.EqualTo(independent.Regions));
            }
        }

        [Test]
        public void SameSampleTempoEventsOpenAndSurviveDetection()
        {
            const int frequency = 8000;
            const float markerBeat = 40;
            const float nextBeat = 40.01f;
            var info = new BaseInfo { Version = "2.0.0", BeatsPerMinute = 120 };
            var difficulty = new BaseDifficulty { Version = "2.0.0" };
            difficulty.BpmEvents.Add(new BaseBpmEvent(0, 120));
            difficulty.BpmEvents.Add(new BaseBpmEvent(4, 60));
            difficulty.BpmEvents.Add(new BaseBpmEvent(4, 120));
            difficulty.BpmEvents.Add(new BaseBpmEvent(markerBeat, 100000));
            difficulty.BpmEvents.Add(new BaseBpmEvent(nextBeat, 120));

            var times = Enumerable.Range(0, 81).Select(beat => beat * 0.5 + (beat == 4 ? 0.035 : 0)).ToArray();
            var audio = PulseTrain(times, frequency);
            var reference = TempoMapFileStore.Load(info, difficulty, audio.Length - 1, frequency);
            Assert.That(reference.ToEvents().Select(evt => evt.Bpm), Is.EqualTo(new[] { 120f, 120f, 100000f, 120f }));
            var marker = reference.Regions.Single(region => region.StartBeat == markerBeat);
            Assert.That(marker.EndBeat, Is.EqualTo(nextBeat));
            Assert.That(marker.EndSampleIndex - marker.StartSampleIndex, Is.EqualTo(1));

            var detected = TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 120, reference: reference);
            Assert.That(detected.Regions, Is.Not.EqualTo(reference.Regions));
            Assert.That(detected.Regions.Single(region => region.StartBeat == markerBeat), Is.EqualTo(marker));
            Assert.That(detected.ToEvents().Single(evt => evt.JsonTime == markerBeat).Bpm, Is.EqualTo(100000));
            Assert.That(detected.Regions[^1].EndBeat, Is.EqualTo(reference.Regions[^1].EndBeat));
        }

        [TestCase(26, 75)]
        [TestCase(34, 75)]
        [TestCase(34, 55)]
        public void TempoBoundaryFollowsOnsetEvidenceOnEachSide(int estimatedBoundary, int nextPeriod)
        {
            const int actualBoundary = 30;
            const int step = 50;
            var onsets = new double[60 * step];
            for (var frame = 0; frame < actualBoundary * step; frame += 50) onsets[frame] = 1;
            for (var frame = actualBoundary * step; frame < onsets.Length; frame += nextPeriod) onsets[frame] = 1;
            var periods = Enumerable.Range(0, 60).Select(window => window < estimatedBoundary ? 50 : nextPeriod).ToArray();
            var unsupported = (int[])periods.Clone();

            TempoDetector.RefineTempoBoundaries(new double[onsets.Length], unsupported, default);
            Assert.That(unsupported, Is.EqualTo(periods));

            TempoDetector.RefineTempoBoundaries(onsets, periods, default);
            Assert.That(Array.IndexOf(periods, nextPeriod), Is.EqualTo(actualBoundary).Within(1));
            Assert.That(periods.Count(period => period != 50 && period != nextPeriod), Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ShortTempoTransitionNeedsOnsetSupportForACommonAnchor(bool directSwitch)
        {
            const double frameSeconds = 0.01;
            const double split = 7.2;
            var periods = Enumerable.Range(0, 30).Select(window => window < 12 ? 30 : window < 17 ? 40 : 36).ToArray();
            var beforeFill = Enumerable.Range(0, 21).Select(beat => beat * 0.30);
            var afterFill = Enumerable.Range(5, 16).Select(beat => split + beat * 0.36);
            var trackedFill = Enumerable.Range(1, 6).Select(beat => 6 + beat * 0.40);
            var beats = beforeFill.Concat(trackedFill).Concat(afterFill).ToList();
            var original = beats.ToArray();
            var direct = Enumerable.Range(0, 25).Select(beat => beat * 0.30)
                .Concat(Enumerable.Range(1, 20).Select(beat => split + beat * 0.36)).ToArray();
            var onsets = new double[1500];
            foreach (var beat in directSwitch ? direct : original)
                onsets[(int)Math.Round(beat / frameSeconds)] = 1;

            TempoDetector.RefineShortTempoTransitions(beats, onsets, periods, frameSeconds, default);

            Assert.That(beats, Is.EqualTo(directSwitch ? direct : original).Within(frameSeconds));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MeterSwitchRefinementPreservesTheBeatCount(bool lateSwitches)
        {
            const double frameSeconds = 0.01;
            const double firstSwitch = 12;
            const double secondSwitch = 24;
            const double commonCycle = 2.4;
            var delay = lateSwitches ? commonCycle : 0;
            var expected = BeatGrid(firstSwitch, secondSwitch);
            var detected = BeatGrid(firstSwitch + delay, secondSwitch + delay);
            var end = detected[^1];
            var count = detected.Count;
            var onsets = new double[4400];
            foreach (var beat in expected) onsets[(int)Math.Round(beat / frameSeconds)] = 1;
            var periods = Enumerable.Range(0, 88).Select(window =>
                window * 0.5 >= firstSwitch + delay && window * 0.5 < secondSwitch + delay ? 80 : 120).ToArray();

            TempoDetector.RefineMeterSwitches(detected, onsets, periods, frameSeconds, default);

            Assert.That(detected, Has.Count.EqualTo(count));
            Assert.That(detected[0], Is.Zero);
            Assert.That(detected[^1], Is.EqualTo(end));
            for (var beat = 0; beat < count; beat++)
                Assert.That(detected[beat], Is.EqualTo(expected[beat]).Within(0.05), $"Beat {beat}");

            static System.Collections.Generic.List<double> BeatGrid(double first, double second) =>
                Enumerable.Range(0, (int)Math.Round(first / 1.2)).Select(beat => 1.2 * beat)
                    .Concat(Enumerable.Range(0, (int)Math.Round((second - first) / 0.8)).Select(beat => first + 0.8 * beat))
                    .Concat(Enumerable.Range(0, (int)Math.Round((42 - second) / 1.2) + 1).Select(beat => second + 1.2 * beat))
                    .ToList();
        }

        private static float[] PulseTrain(double[] times, int frequency, bool alternateAccents = false)
        {
            var audio = new float[(int)((times[^1] + 1) * frequency)];
            for (var beat = 0; beat < times.Length; beat++)
            {
                var sample = (int)Math.Round(times[beat] * frequency);
                var gain = alternateAccents && beat % 2 != 0 ? 0.2 : 1;
                for (var i = 0; i < 200; i++)
                    audio[sample + i] = (float)(gain * Math.Sin(i * 0.3) * Math.Exp(-i / 30d));
            }
            return audio;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DetectBpmRejectsAudioWithoutAPulse(bool noise)
        {
            const int frequency = 8000;
            var audio = new float[frequency * 10];
            if (noise)
            {
                var random = new System.Random(42);
                for (var i = 0; i < audio.Length; i++) audio[i] = (float)(random.NextDouble() * 2 - 1);
            }
            Assert.That(TempoDetector.Detect(audio, frequency, frequency, audio.Length - 1, 120), Is.Null);
        }

        [Test]
        public void TempoMapperPrefabHasOneDetectBpmButton()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Prefabs/UI/Tempo Mapper.prefab");
            var view = prefab.GetComponent<TempoMapperView>();
            var button = new SerializedObject(view).FindProperty("detectBpmButton").objectReferenceValue;
            Assert.That(button, Is.SameAs(prefab.GetComponentsInChildren<ButtonComponent>(true)
                .Single(component => component.name == "Detect BPM")));
        }
    }

    public class TempoMapperTest
    {
        private int previousMapVersion;
        private BeatSaberSongContainer previousContainer;
        private GameObject testContainer;

        [SetUp]
        public void SetUp() => previousMapVersion = Settings.Instance.MapVersion;

        [TearDown]
        public void TearDown()
        {
            Settings.Instance.MapVersion = previousMapVersion;
            if (testContainer != null)
            {
                typeof(BeatSaberSongContainer).GetProperty(nameof(BeatSaberSongContainer.Instance)).SetValue(null, previousContainer);
                UnityEngine.Object.DestroyImmediate(testContainer);
            }
        }

        private void SetSongInfo(BaseInfo info)
        {
            previousContainer = BeatSaberSongContainer.Instance;
            testContainer = new GameObject("Tempo Save Test");
            testContainer.SetActive(false);
            var container = testContainer.AddComponent<BeatSaberSongContainer>();
            container.Info = info;
            typeof(BeatSaberSongContainer).GetProperty(nameof(BeatSaberSongContainer.Instance)).SetValue(null, container);
        }

        private static TempoMap Tempo() => new(new[]
        {
            new BpmInfoBpmRegion { StartSampleIndex = 0, EndSampleIndex = 4000, StartBeat = 0, EndBeat = 8 },
            new BpmInfoBpmRegion { StartSampleIndex = 4000, EndSampleIndex = 12000, StartBeat = 8, EndBeat = 40 }
        }, 1000);

        [TestCase(2, false)]
        [TestCase(3, false)]
        [TestCase(2, true)]
        [TestCase(3, true)]
        public void LegacyMigrationPrecedesEditsForNotesLightsAndObstacleEndpoints(int version, bool editTempo)
        {
            Settings.Instance.MapVersion = version;
            var json = version == 2
                ? @"{""_version"":""2.6.0"",""_notes"":[{""_time"":12,""_lineIndex"":0,""_lineLayer"":0,""_type"":0,""_cutDirection"":1}],""_obstacles"":[{""_time"":6,""_duration"":8,""_lineIndex"":0,""_type"":0,""_width"":1}],""_events"":[{""_time"":12,""_type"":0,""_value"":1}],""_customData"":{""_BPMChanges"":[{""_time"":8,""_BPM"":240}],""keep"":""yes""}}"
                : @"{""version"":""3.3.0"",""colorNotes"":[{""b"":12,""x"":0,""y"":0,""c"":0,""d"":1}],""obstacles"":[{""b"":6,""d"":8,""x"":0,""y"":0,""w"":1,""h"":5}],""basicBeatmapEvents"":[{""b"":12,""et"":0,""i"":1,""f"":1}],""customData"":{""BPMChanges"":[{""b"":8,""m"":240}],""keep"":""yes""}}";
            var tempo = Tempo();
            if (editTempo)
            {
                tempo.SetBpm(0, 150);
                tempo.SetBpm(1, 180);
            }
            var output = TempoMapFileStore.WithTempo(JSON.Parse(json), tempo, 120);
            var migrated = TempoMapFileStore.WithTempo(JSON.Parse(json), Tempo(), 120);
            var migratedThenEdited = TempoMapFileStore.WithTempo(migrated, tempo, 120);
            Assert.That(output.ToString(), Is.EqualTo(migratedThenEdited.ToString()),
                "First-save edits must behave exactly like edits after an unedited migration save.");
            // Go through serialized JSON and the normal difficulty parser, rather than only checking patched values.
            var reloaded = version == 2
                ? V2Difficulty.GetFromJson(JSON.Parse(output.ToString()), "test.dat")
                : V3Difficulty.GetFromJson(JSON.Parse(output.ToString()), "test.dat");
            Assert.That(reloaded, Is.Not.Null);
            reloaded.BootstrapBpmEvents(120);
            Assert.That(reloaded.BpmChanges, Is.Empty);
            Assert.That(reloaded.Notes[0].JsonTime, Is.EqualTo(16));
            Assert.That(reloaded.Events[0].JsonTime, Is.EqualTo(16));
            var wall = reloaded.Obstacles[0];
            Assert.That(wall.JsonTime, Is.EqualTo(6));
            Assert.That(wall.JsonTime + wall.Duration, Is.EqualTo(20));
            if (!editTempo)
            {
                Assert.That(reloaded.JsonTimeToSongBpmTime(reloaded.Notes[0].JsonTime) / 2, Is.EqualTo(6).Within(0.00001));
                Assert.That(reloaded.JsonTimeToSongBpmTime(reloaded.Events[0].JsonTime) / 2, Is.EqualTo(6).Within(0.00001));
                Assert.That(reloaded.JsonTimeToSongBpmTime(wall.JsonTime) / 2, Is.EqualTo(3).Within(0.00001));
                Assert.That(reloaded.JsonTimeToSongBpmTime(wall.JsonTime + wall.Duration) / 2, Is.EqualTo(7).Within(0.00001));
            }
            Assert.That(output[version == 2 ? "_customData" : "customData"]["keep"].Value, Is.EqualTo("yes"));
            var again = TempoMapFileStore.WithTempo(JSON.Parse(output.ToString()), tempo, 120);
            Assert.That(again.ToString(), Is.EqualTo(output.ToString()), "Repeated saves must not convert timestamps again.");
        }

        [Test]
        public void ChangedV3TempoSurvivesReopeningWithoutLegacyGridOverridingIt()
        {
            Settings.Instance.MapVersion = 3;
            var tempo = Tempo();
            tempo.SetBpm(1, 180);
            var node = JSON.Parse(@"{""version"":""3.3.0"",""customData"":{""BPMChanges"":[{""b"":8,""m"":240}]}}");
            var output = TempoMapFileStore.WithTempo(node, tempo, 120);
            var reloaded = V3Difficulty.GetFromJson(JSON.Parse(output.ToString()), "test.dat");
            Assert.That(reloaded.BpmChanges, Is.Empty);
            Assert.That(reloaded.BpmEvents[1].Bpm, Is.EqualTo(180).Within(0.001));
        }

        [Test]
        public void LoadingPrefersLegacyGridOverStaleOfficialEventsAndSidecar()
        {
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = directory, BeatsPerMinute = 120 };
                SetSongInfo(info);
                var stale = Tempo();
                stale.SetBpm(1, 180);
                TempoMapFileStore.Save(info, stale, Array.Empty<DifficultySettings>());
                var map = new BaseDifficulty { BpmEvents = stale.ToEvents() };
                map.BpmChanges.Add(new BaseBpmChange { JsonTime = 8, Bpm = 240 });
                var loaded = TempoMapFileStore.Load(info, map, 12000, 1000);
                Assert.That(loaded.Bpm(1), Is.EqualTo(240).Within(0.001));
                Assert.That(loaded.BeatAt(6000), Is.EqualTo(16).Within(0.001));
            }
            finally { System.IO.Directory.Delete(directory, true); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LoadingWithoutSelectionUsesSharedGridOrRequiresSourceForExistingDifficulties(bool hasDifficulties)
        {
            var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N")));
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = folder.FullName, BeatsPerMinute = 120 };
                SetSongInfo(info);

                void AssertFallback()
                {
                    var map = TempoMapFileStore.LoadWithoutDifficulty(info, hasDifficulties, 12000, 1000);
                    if (hasDifficulties) Assert.That(map, Is.Null);
                    else
                    {
                        Assert.That(map.Regions.Count, Is.EqualTo(1));
                        Assert.That(map.Bpm(0), Is.EqualTo(120).Within(0.001));
                    }
                }

                AssertFallback();
                TempoMapFileStore.Save(info, Tempo(), Array.Empty<DifficultySettings>());
                var shared = TempoMapFileStore.LoadWithoutDifficulty(info, hasDifficulties, 12000, 1000);
                Assert.That(shared.Regions.Count, Is.EqualTo(2));
                Assert.That(shared.Bpm(1), Is.EqualTo(240).Within(0.001));

                var path = System.IO.Path.Combine(folder.FullName, V2BpmInfo.FileName);
                var metadata = JSON.Parse(System.IO.File.ReadAllText(path));
                metadata["_songSampleCount"] = 2000;
                System.IO.File.WriteAllText(path, metadata.ToString());
                AssertFallback();

                System.IO.File.WriteAllText(path, "}");
                AssertFallback();
            }
            finally { folder.Delete(true); }
        }

        [TestCase(2)]
        [TestCase(3)]
        public void SelectedDifficultyLoadsWhenTrimmedAudioEndsBeforeBpmEvent(int version)
        {
            Settings.Instance.MapVersion = version;
            var map = new BaseDifficulty
            {
                Version = version == 2 ? "2.6.0" : "3.3.0",
                BpmEvents = new() { new(0, 120), new(4, 180), new(10, 240) }
            };
            var info = new BaseInfo { Version = "2.1.0", BeatsPerMinute = 120 };

            var tempo = TempoMapFileStore.Load(info, map, 3000, 1000);

            Assert.That(tempo.EndSample, Is.EqualTo(3000));
            Assert.That(tempo.Regions.Count, Is.EqualTo(2));
            Assert.That(tempo.Regions[1].StartSampleIndex, Is.EqualTo(2000));
            Assert.That(tempo.Regions[1].EndBeat, Is.EqualTo(7));
            Assert.That(tempo.ToEvents()[1].Bpm, Is.EqualTo(180));
            Assert.That(map.BpmEvents.Count, Is.EqualTo(3));
        }

        [TestCase(24000, 2000, 8000, 40f)] // Resampled
        [TestCase(6000, 1000, 4000, 16f)] // Trimmed within the final region
        [TestCase(3000, 1000, 0, 6f)] // Trimmed before the second anchor
        [TestCase(14000, 1000, 4000, 48f)] // Padded
        public void SharedGridRecoversAfterAudioReplacement(int samples, int frequency, int anchor, float endBeat)
        {
            var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N")));
            try
            {
                var info = new BaseInfo { Version = "4.0.0", Directory = folder.FullName, BeatsPerMinute = 120 };
                SetSongInfo(info);
                TempoMapFileStore.Save(info, Tempo(), Array.Empty<DifficultySettings>());
                var path = System.IO.Path.Combine(folder.FullName, V4AudioData.FileName);
                var original = System.IO.File.ReadAllText(path);

                var recovered = TempoMapFileStore.LoadWithoutDifficulty(info, true, samples, frequency);

                Assert.That(recovered.RecoveredFromAudioChange, Is.True);
                Assert.That(recovered.Frequency, Is.EqualTo(frequency));
                Assert.That(recovered.EndSample, Is.EqualTo(samples));
                Assert.That(recovered.Regions.Count, Is.EqualTo(anchor == 0 ? 1 : 2));
                Assert.That(recovered.Regions[^1].StartSampleIndex, Is.EqualTo(anchor));
                Assert.That(recovered.Regions[^1].StartBeat, Is.EqualTo(anchor == 0 ? 0 : 8));
                Assert.That(recovered.Regions[^1].EndBeat, Is.EqualTo(endBeat).Within(0.0001));
                Assert.That(System.IO.File.ReadAllText(path), Is.EqualTo(original));

                TempoMapFileStore.Save(info, recovered, Array.Empty<DifficultySettings>());
                var reloaded = TempoMapFileStore.LoadWithoutDifficulty(info, true, samples, frequency);
                Assert.That(reloaded.RecoveredFromAudioChange, Is.False);
                Assert.That(reloaded.Regions, Is.EqualTo(recovered.Regions));
            }
            finally { folder.Delete(true); }
        }

        [TestCase(120f)]
        [TestCase(120.001f)]
        public void UneditedTempoSavePreservesExactSourceBpm(float bpm)
        {
            Settings.Instance.MapVersion = 3;
            var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N")));
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = folder.FullName, BeatsPerMinute = 120 };
                SetSongInfo(info);
                const string filename = "Expert.dat";
                var path = System.IO.Path.Combine(folder.FullName, filename);
                var node = JSON.Parse(@"{""version"":""3.3.0"",""bpmEvents"":[{""b"":0,""m"":120},{""b"":1.00002,""m"":150}]}");
                node["bpmEvents"][0]["m"] = bpm;
                System.IO.File.WriteAllText(path, node.ToString());
                var difficulty = new DifficultySettings(new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                    { Difficulty = "Expert", BeatmapFileName = filename });

                var tempo = TempoMapFileStore.Load(info, difficulty.Map, 48000, 48000).Copy();
                Assert.That((float)tempo.Bpm(0), Is.Not.EqualTo(bpm), "The fixture must exercise sample quantization.");
                TempoMapFileStore.Save(info, tempo, new[] { difficulty });

                var saved = JSON.Parse(System.IO.File.ReadAllText(path));
                Assert.That(saved["bpmEvents"][0]["m"].AsFloat, Is.EqualTo(bpm));
            }
            finally { folder.Delete(true); }
        }

        [Test]
        public void SharedGridRecoversIntegerBpmFromSampleQuantization()
        {
            var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N")));
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = folder.FullName, BeatsPerMinute = 120 };
                SetSongInfo(info);
                var original = new TempoMap(new[]
                {
                    new BpmInfoBpmRegion { EndSampleIndex = 24000, EndBeat = 1.00002f },
                    new BpmInfoBpmRegion { StartSampleIndex = 24000, EndSampleIndex = 48000,
                        StartBeat = 1.00002f, EndBeat = 2.25252f }
                }, 48000);
                TempoMapFileStore.Save(info, original, Array.Empty<DifficultySettings>());

                var loaded = TempoMapFileStore.LoadWithoutDifficulty(info, true, 48000, 48000);
                var events = loaded.ToEvents();
                Assert.That(events[0].Bpm, Is.EqualTo(120f));
                Assert.That(events[1].Bpm, Is.EqualTo(150.3f).Within(0.0001));
            }
            finally { folder.Delete(true); }
        }

        [Test]
        public void SavingWithFormatJsonDisabledWritesCompactDifficultyAndSharedGrid()
        {
            var previousFormatJson = Settings.Instance.FormatJson;
            var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N")));
            try
            {
                Settings.Instance.FormatJson = false;
                Settings.Instance.MapVersion = 3;
                var info = new BaseInfo { Version = "2.1.0", Directory = folder.FullName, BeatsPerMinute = 120 };
                SetSongInfo(info);
                const string difficultyFile = "Expert.dat";
                var difficultyPath = System.IO.Path.Combine(folder.FullName, difficultyFile);
                System.IO.File.WriteAllText(difficultyPath, @"{""version"":""3.3.0""}");
                var difficulty = new DifficultySettings(new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                    { Difficulty = "Expert", BeatmapFileName = difficultyFile });

                TempoMapFileStore.Save(info, Tempo(), new[] { difficulty });

                var difficultyJson = System.IO.File.ReadAllText(difficultyPath);
                var sharedJson = System.IO.File.ReadAllText(System.IO.Path.Combine(folder.FullName, V2BpmInfo.FileName));
                var difficultyNode = JSON.Parse(difficultyJson);
                var sharedNode = JSON.Parse(sharedJson);
                Assert.That(difficultyNode["bpmEvents"].Count, Is.EqualTo(2));
                Assert.That(sharedNode["_regions"].Count, Is.EqualTo(2));
                Assert.That(difficultyJson, Is.EqualTo(difficultyNode.ToString()));
                Assert.That(sharedJson, Is.EqualTo(sharedNode.ToString()));
            }
            finally
            {
                Settings.Instance.FormatJson = previousFormatJson;
                folder.Delete(true);
            }
        }

        [Test]
        public void SavingDoesNotCreatePermanentBackupDirectories()
        {
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = directory, BeatsPerMinute = 120 };
                SetSongInfo(info);
                TempoMapFileStore.Save(info, Tempo(), Array.Empty<DifficultySettings>());
                TempoMapFileStore.Save(info, Tempo(), Array.Empty<DifficultySettings>());
                Assert.That(System.IO.Directory.GetDirectories(directory), Is.Empty);
                Assert.That(System.IO.Directory.GetFiles(directory, "*.tempo-tmp"), Is.Empty);
                Assert.That(System.IO.File.Exists(System.IO.Path.Combine(directory, BaseBpmInfo.GetOutputFileName(2, info))), Is.True);
            }
            finally { System.IO.Directory.Delete(directory, true); }
        }

        [Test]
        public void LegacyConversionPreservesSliderHeadAndTailAndDoesNotRewriteUnknownData()
        {
            var node = JSON.Parse(@"{""version"":""3.3.0"",""sliders"":[{""b"":6,""tb"":14}],""burstSliders"":[{""b"":12,""tb"":16}],""customData"":{""BPMChanges"":[{""b"":8,""m"":240}],""unknown"":{""b"":99}}}");
            TempoMapFileStore.WithTempo(node, Tempo(), 120);
            Assert.That(node["sliders"][0]["b"].AsDouble, Is.EqualTo(6));
            Assert.That(node["sliders"][0]["tb"].AsDouble, Is.EqualTo(20));
            Assert.That(node["burstSliders"][0]["b"].AsDouble, Is.EqualTo(16));
            Assert.That(node["burstSliders"][0]["tb"].AsDouble, Is.EqualTo(24));
            Assert.That(node["customData"]["unknown"]["b"].AsInt, Is.EqualTo(99));
        }

        [TestCase(2, false)]
        [TestCase(3, false)]
        [TestCase(2, true)]
        [TestCase(3, true)]
        public void SavingLegacyDifficultyToDiskInvalidatesCacheAndDoesNotConvertTwice(int version, bool editTempo)
        {
            Settings.Instance.MapVersion = version;
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = directory, BeatsPerMinute = 120 };
                SetSongInfo(info);
                var path = System.IO.Path.Combine(directory, "Expert.dat");
                System.IO.File.WriteAllText(path, version == 2
                    ? @"{""_version"":""2.6.0"",""_notes"":[{""_time"":12,""_lineIndex"":0,""_lineLayer"":0,""_type"":0,""_cutDirection"":1}],""_customData"":{""_BPMChanges"":[{""_time"":8,""_BPM"":240}]}}"
                    : @"{""version"":""3.3.0"",""colorNotes"":[{""b"":12,""x"":0,""y"":0,""c"":0,""d"":1}],""customData"":{""BPMChanges"":[{""b"":8,""m"":240}]}}");
                var infoDifficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                    { Difficulty = "Expert", BeatmapFileName = "Expert.dat" };
                var settings = new DifficultySettings(infoDifficulty);
                var original = settings.Map;
                Assert.That(original.BpmChanges, Has.Count.EqualTo(1));
                var tempo = TempoMapFileStore.Load(info, original, 12000, 1000);
                if (editTempo) tempo.SetBpm(1, 180);
                TempoMapFileStore.Save(info, tempo, new[] { settings });
                var reloaded = settings.Map;
                Assert.That(reloaded, Is.Not.SameAs(original));
                Assert.That(reloaded.BpmChanges, Is.Empty);
                Assert.That(reloaded.Notes[0].JsonTime, Is.EqualTo(16).Within(0.00001));
                Assert.That(reloaded.Notes[0].SongBpmTime / 2, Is.EqualTo(editTempo ? 20d / 3 : 6).Within(0.00001));
                var firstSave = System.IO.File.ReadAllText(path);
                TempoMapFileStore.Save(info, tempo, new[] { settings });
                Assert.That(System.IO.File.ReadAllText(path), Is.EqualTo(firstSave));
                // After migration, official edits retain migrated stored beats.
                tempo.SetBpm(1, 300);
                TempoMapFileStore.Save(info, tempo, new[] { settings });
                Assert.That(settings.Map.Notes[0].JsonTime, Is.EqualTo(16).Within(0.00001));
                Assert.That(System.IO.Directory.GetDirectories(directory), Is.Empty);
            }
            finally { System.IO.Directory.Delete(directory, true); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TempoSaveMatchesMapperLegacyStoredBeatsAndConsumesEditorOffset(bool includeBpmChange)
        {
            Settings.Instance.MapVersion = 2;
            var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N")));
            try
            {
                var info = new BaseInfo { Version = "2.1.0", Directory = folder.FullName, BeatsPerMinute = 120 };
                SetSongInfo(info);
                var infoDifficulty = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                    { Difficulty = "Expert", BeatmapFileName = "Expert.dat" };
                infoDifficulty.CustomData["_editorOffset"] = 125;
                infoDifficulty.CustomData["_editorOldOffset"] = 100;
                infoDifficulty.CustomData["keep"] = true;
                var infoPath = System.IO.Path.Combine(folder.FullName, "Info.dat");
                System.IO.File.WriteAllText(infoPath,
                    @"{""_difficultyBeatmapSets"":[{""_difficultyBeatmaps"":[{""_beatmapFilename"":""Expert.dat"",""_customData"":{""_editorOffset"":125,""_editorOldOffset"":100,""keep"":true}}]}]}");

                var node = JSON.Parse(@"{""_version"":""2.6.0"",""_notes"":[{""_time"":0.25,""_lineIndex"":0,""_lineLayer"":0,""_type"":0,""_cutDirection"":1},{""_time"":2.5,""_lineIndex"":1,""_lineLayer"":0,""_type"":1,""_cutDirection"":1},{""_time"":4,""_lineIndex"":0,""_lineLayer"":0,""_type"":0,""_cutDirection"":1}]}");
                if (includeBpmChange)
                    node["_customData"]["_BPMChanges"] = JSON.Parse(@"[{""_time"":2.5,""_BPM"":180}]");
                var path = System.IO.Path.Combine(folder.FullName, "Expert.dat");
                System.IO.File.WriteAllText(path, node.ToString());
                var mapper = V2Difficulty.GetFromJson(node.Clone(), "Expert.dat");
                var mapperCustomData = infoDifficulty.CustomData.Clone().AsObject;
                Assert.That(mapper.ConvertCustomBpmToOfficial(120, mapperCustomData), Is.True);
                Assert.That(mapper.Notes[0].JsonTime, Is.EqualTo(1));
                if (includeBpmChange) Assert.That(mapper.Notes[1].JsonTime, Is.EqualTo(4));

                var difficulty = new DifficultySettings(infoDifficulty);
                var tempo = TempoMapFileStore.Load(info, difficulty.Map, 480000, 48000, infoDifficulty.CustomData);
                Assert.That(TempoMapFileStore.Save(info, tempo, new[] { difficulty }), Is.True);
                var saved = difficulty.Map;
                for (var i = 0; i < mapper.Notes.Count; i++)
                    Assert.That(saved.Notes[i].JsonTime, Is.EqualTo(mapper.Notes[i].JsonTime).Within(0.00001));

                var persistedCustomData = JSON.Parse(System.IO.File.ReadAllText(infoPath))
                    ["_difficultyBeatmapSets"][0]["_difficultyBeatmaps"][0]["_customData"];
                Assert.That(persistedCustomData.ToString(), Is.EqualTo(mapperCustomData.ToString()));
                Assert.That(infoDifficulty.CustomData.ToString(), Is.EqualTo(mapperCustomData.ToString()));
                Assert.That(TempoMapFileStore.Save(info, tempo, new[] { difficulty }), Is.False);
            }
            finally { folder.Delete(true); }
        }

        [TestCase(125)]
        [TestCase(180)]
        [TestCase(100)]
        public void FractionalLegacyV2MigrationPrecedesFirstTempoEdit(int bpm)
        {
            Settings.Instance.MapVersion = 2;
            // Representative fractional grid and note positions from Zero Visibility (10a28).
            var node = JSON.Parse(@"{""_version"":""2.0.0"",""_notes"":[{""_time"":20.647484,""_lineIndex"":1,""_lineLayer"":0,""_type"":1,""_cutDirection"":6},{""_time"":119.215309,""_lineIndex"":0,""_lineLayer"":0,""_type"":0,""_cutDirection"":1}],""_customData"":{""_BPMChanges"":[{""_time"":20,""_BPM"":139},{""_time"":117.122292,""_BPM"":129},{""_time"":119.215309,""_BPM"":121}]}}");
            var original = V2Difficulty.GetFromJson(node.Clone(), "test.dat");
            var originalTempo = TempoMapFileStore.Load(new BaseInfo
                { Version = "2.1.0", Directory = System.IO.Path.GetTempPath(), BeatsPerMinute = 135 },
                original, 120000000, 1000000);
            var migrated = TempoMapFileStore.WithTempo(node.Clone(), originalTempo, 135);
            var tempo = new TempoMap(new[] { new BpmInfoBpmRegion
                { StartSampleIndex = 0, EndSampleIndex = 120000000, StartBeat = 0, EndBeat = bpm * 2 } }, 1000000);
            var edited = TempoMapFileStore.WithTempo(node.Clone(), tempo, 135);
            var editedAfterMigration = TempoMapFileStore.WithTempo(migrated.Clone(), tempo, 135);
            Assert.That(edited.ToString(), Is.EqualTo(editedAfterMigration.ToString()));
            var map = V2Difficulty.GetFromJson(migrated, "test.dat");
            map.BootstrapBpmEvents(135);
            Assert.That(map.JsonTimeToSongBpmTime(map.Notes[0].JsonTime) * 60 / 135,
                Is.EqualTo(20.647484 * 60 / 135).Within(0.00002));
            Assert.That(map.JsonTimeToSongBpmTime(map.Notes[1].JsonTime) * 60 / 135,
                Is.EqualTo(119.215309 * 60 / 135).Within(0.00002));
        }

        [TestCase(2)]
        [TestCase(3)]
        public void OfficialEditsPreserveAllObjectDataAcrossRepeatedSaves(int version)
        {
            var node = JSON.Parse(version == 2
                ? @"{""_version"":""2.6.0"",""_notes"":[{""_time"":12.125}],""_obstacles"":[{""_time"":6,""_duration"":8}],""_events"":[{""_time"":12,""_type"":0,""_value"":1},{""_time"":0,""_type"":100,""_floatValue"":120}],""_customData"":{""_bookmarks"":[{""_time"":16}]}}"
                : @"{""version"":""3.3.0"",""colorNotes"":[{""b"":12.125}],""obstacles"":[{""b"":6,""d"":8}],""basicBeatmapEvents"":[{""b"":12}],""bpmEvents"":[{""b"":0,""m"":120}],""customData"":{""bookmarks"":[{""b"":16}]}}");
            JSONNode ObjectsOnly(JSONNode source)
            {
                var result = source.Clone();
                if (version == 2)
                {
                    var lights = new JSONArray();
                    foreach (JSONNode evt in result["_events"])
                        if (evt["_type"].AsInt != 100) lights.Add(evt);
                    result["_events"] = lights;
                }
                else result.Remove("bpmEvents");
                return result;
            }
            var before = ObjectsOnly(node).ToString();
            var tempo = Tempo();
            foreach (var bpm in new[] { 180, 300, 120 })
            {
                tempo.SetBpm(1, bpm);
                node = JSON.Parse(TempoMapFileStore.WithTempo(node, tempo, 120).ToString());
                Assert.That(ObjectsOnly(node).ToString(), Is.EqualTo(before));
                var events = node[version == 2 ? "_events" : "bpmEvents"];
                JSONNode lastBpm = null;
                foreach (JSONNode evt in events)
                    if (version == 3 || evt["_type"].AsInt == 100) lastBpm = evt;
                Assert.That(lastBpm, Is.Not.Null);
                Assert.That(lastBpm[version == 2 ? "_floatValue" : "m"].AsFloat, Is.EqualTo(bpm));
            }
        }

        [Test]
        public void OfficialV3EditPreservesStoredEndpointsAndRelativeLightingTimes()
        {
            var node = JSON.Parse(@"{""version"":""3.3.0"",""bpmEvents"":[{""b"":0,""m"":120},{""b"":8,""m"":240}],""sliders"":[{""b"":6,""tb"":20}],""burstSliders"":[{""b"":16,""tb"":24}],""lightColorEventBoxGroups"":[{""b"":6,""e"":[{""w"":0,""e"":[{""b"":10}]}]}],""customData"":{""bookmarksUseOfficialBpmEvents"":true,""bookmarks"":[{""b"":16}]}}");
            var tempo = Tempo();
            tempo.SetBpm(1, 180);
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node["sliders"][0]["b"].AsDouble, Is.EqualTo(6));
            Assert.That(node["sliders"][0]["tb"].AsDouble, Is.EqualTo(20));
            Assert.That(node["burstSliders"][0]["b"].AsDouble, Is.EqualTo(16));
            Assert.That(node["burstSliders"][0]["tb"].AsDouble, Is.EqualTo(24));
            Assert.That(node["lightColorEventBoxGroups"][0]["e"][0]["e"][0]["b"].AsDouble, Is.EqualTo(10));
            Assert.That(node["customData"]["bookmarks"][0]["b"].AsDouble, Is.EqualTo(16));
        }

        [TestCase(2)]
        [TestCase(3)]
        public void OfficialGridWithoutBpmEventsPreservesStoredBeats(int version)
        {
            var node = JSON.Parse(version == 2
                ? @"{""_version"":""2.0.0"",""_notes"":[{""_time"":20}]}"
                : @"{""version"":""3.3.0"",""colorNotes"":[{""b"":20}]}");
            TempoMapFileStore.WithTempo(node, Tempo(), 120);
            var beat = node[version == 2 ? "_notes" : "colorNotes"][0][version == 2 ? "_time" : "b"].AsDouble;
            Assert.That(beat, Is.EqualTo(20), "Official edits must retain stored object beats.");
        }

        [Test]
        public void LegacyBookmarksAndNestedLightingUseTheConvertedGrid()
        {
            var node = JSON.Parse(@"{""version"":""3.3.0"",""lightColorEventBoxGroups"":[{""b"":6,""e"":[{""w"":0,""e"":[{""b"":6}]}]}],""customData"":{""BPMChanges"":[{""b"":8,""m"":240}],""bookmarks"":[{""b"":12}]}}");
            TempoMapFileStore.WithTempo(node, Tempo(), 120);
            Assert.That(node["lightColorEventBoxGroups"][0]["e"][0]["e"][0]["b"].AsDouble, Is.EqualTo(10));
            Assert.That(node["customData"]["bookmarks"][0]["b"].AsDouble, Is.EqualTo(16));
            Assert.That(node["customData"]["bookmarksUseOfficialBpmEvents"].AsBool, Is.True);
        }

        [Test]
        public void LegacyDistributedLightingFailsSafelyInsteadOfWritingIncorrectTiming()
        {
            var node = JSON.Parse(@"{""version"":""3.3.0"",""lightColorEventBoxGroups"":[{""b"":6,""e"":[{""w"":4,""d"":1,""e"":[{""b"":0}]}]}],""customData"":{""BPMChanges"":[{""b"":8,""m"":240}]}}");
            Assert.Throws<System.IO.InvalidDataException>(() => TempoMapFileStore.WithTempo(node, Tempo(), 120));
            Assert.That(node["customData"].HasKey("BPMChanges"), Is.True);
        }

        [Test]
        public void LegacyGridWithoutConversionContextFailsBeforeRemovingData()
        {
            var node = JSON.Parse(@"{""version"":""3.3.0"",""customData"":{""BPMChanges"":[{""b"":8,""m"":240}]}}");
            var original = node.ToString();
            Assert.Throws<System.IO.InvalidDataException>(() => TempoMapFileStore.WithTempo(node, Tempo()));
            Assert.That(node.ToString(), Is.EqualTo(original));
        }

        [Test]
        public void V4OfficialEditsPreserveNotesEndpointsAndSharedDurations()
        {
            var node = JSON.Parse(@"{""version"":""4.1.0"",""colorNotes"":[{""b"":16,""i"":0}],""colorNotesData"":[{""x"":1,""y"":2,""c"":0,""d"":1}],""arcs"":[{""hb"":6,""tb"":20}],""chains"":[{""hb"":16,""tb"":24}],""obstacles"":[{""b"":6,""i"":0},{""b"":16,""i"":0}],""obstaclesData"":[{""d"":4,""x"":1,""w"":2,""h"":3}],""keep"":""yes""}");
            var tempo = Tempo();
            tempo.SetBpm(1, 180);
            var before = node.ToString();
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node.ToString(), Is.EqualTo(before));
            tempo.SetBpm(1, 300);
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node.ToString(), Is.EqualTo(before));
        }

        [Test]
        public void V4OfficialEditsPreserveSharedLightshowData()
        {
            var node = JSON.Parse(@"{""version"":""4.0.0"",""basicEvents"":[{""b"":16}],""lightColorEventBoxes"":[{""w"":2,""d"":1,""r"":0.5}],""eventBoxGroups"":[{""b"":2,""t"":1,""e"":[{""e"":0,""f"":0,""l"":[{""b"":0,""i"":0}]}]},{""b"":16,""t"":1,""e"":[{""e"":0,""f"":0,""l"":[{""b"":0,""i"":0}]}]}]}");
            var tempo = Tempo();
            tempo.SetBpm(1, 180);
            var before = node.ToString();
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node.ToString(), Is.EqualTo(before));
            tempo.SetBpm(1, 300);
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node.ToString(), Is.EqualTo(before));
        }

        [TestCase(1)]
        [TestCase(2)]
        public void OfficialEditsPreserveStoredWaveAndStepLightingDistributions(int distributionType)
        {
            var node = JSON.Parse(@"{""version"":""3.3.0"",""bpmEvents"":[{""b"":0,""m"":120}],""lightColorEventBoxGroups"":[{""b"":10,""e"":[{""w"":4,""e"":[{""b"":2},{""b"":6}]}]}]}");
            node["lightColorEventBoxGroups"][0]["e"][0]["d"] = distributionType;
            var tempo = new TempoMap(new[] { new BpmInfoBpmRegion
                { StartSampleIndex = 0, EndSampleIndex = 12000, StartBeat = 0, EndBeat = 48 } }, 1000);
            TempoMapFileStore.WithTempo(node, tempo, 120);
            var group = node["lightColorEventBoxGroups"][0];
            Assert.That(group["b"].AsDouble, Is.EqualTo(10));
            Assert.That(group["e"][0]["w"].AsDouble, Is.EqualTo(4).Within(0.00001));
            Assert.That(group["e"][0]["e"][0]["b"].AsDouble, Is.EqualTo(2));
            Assert.That(group["e"][0]["e"][1]["b"].AsDouble, Is.EqualTo(6));
        }

        [TestCase("bpm")]
        [TestCase("beats")]
        public void FocusedRegionFieldShowsThePausedRegionsValue(string name)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Prefabs/UI/Tempo Mapper.prefab");
            var view = UnityEngine.Object.Instantiate(prefab).GetComponent<TempoMapperView>();
            AudioClip clip = null;
            try
            {
                typeof(TempoMapperView).GetProperty(nameof(TempoMapperView.Map)).SetValue(view, Tempo());
                var field = (TextBoxFloatComponent)typeof(TempoMapperView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view);
                var input = (TMPro.TMP_InputField)field.Selectable;
                var music = (AudioSource)typeof(TempoMapperView).GetField("music", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view);
                clip = AudioClip.Create("Region Focus Test", 12000, 1, 1000, false);
                music.clip = clip;
                music.timeSamples = 6000;
                input.SetTextWithoutNotify("120");
                typeof(TMPro.TMP_InputField).GetField("m_AllowInput", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(input, true);
                typeof(TempoMapperView).GetMethod("BindRegionFields", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(view, null);
                typeof(TextBoxNumberComponent<float>).GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(field, null);
                input.onSelect.Invoke("120");
                Assert.That(music.isPlaying, Is.False);
                Assert.That(view.SelectedRegion, Is.EqualTo(1));
                Assert.That(input.text, Is.EqualTo(name == "bpm" ? "240" : "32"));
                Assert.That(input.isFocused, Is.True);
            }
            finally
            {
                foreach (var field in view.GetComponentsInChildren<TextBoxFloatComponent>(true)) field.OnEndEdit(null);
                UnityEngine.Object.DestroyImmediate(view.gameObject);
                if (clip != null) UnityEngine.Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void V4DiskSavePreservesDifficultyLightshowAndBookmarkTimestamps()
        {
            Settings.Instance.MapVersion = 4;
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ChroMapper-Tempo-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                var info = new BaseInfo { Version = "4.0.1", Directory = directory, BeatsPerMinute = 120, AudioDataFilename = "AudioData.dat" };
                SetSongInfo(info);
                var audio = new BaseBpmInfo { Version = "4.0.0", AudioFrequency = 1000, AudioSamples = 12000, BpmRegions = Tempo().Regions };
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "AudioData.dat"), V4AudioData.GetOutputJson(audio).ToString());
                const string mapJson = @"{""version"":""4.1.0"",""colorNotes"":[{""b"":16,""i"":0}],""colorNotesData"":[{""x"":1,""y"":2,""c"":0,""d"":1}]}";
                var settings = new System.Collections.Generic.List<DifficultySettings>();
                foreach (var name in new[] { "Expert", "Hard" })
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(directory, name + ".dat"), mapJson);
                    var diff = new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                        { Difficulty = name, BeatmapFileName = name + ".dat", LightshowFileName = "Lightshow.dat" };
                    settings.Add(new DifficultySettings(diff));
                }
                var lightshowPath = System.IO.Path.Combine(directory, "Lightshow.dat");
                System.IO.File.WriteAllText(lightshowPath, @"{""version"":""4.0.0"",""basicEvents"":[{""b"":16,""i"":0}],""basicEventsData"":[{""t"":0,""i"":1,""f"":1}]}" );
                var bookmarksDir = System.IO.Path.Combine(directory, "Bookmarks");
                System.IO.Directory.CreateDirectory(bookmarksDir);
                var bookmarksPath = System.IO.Path.Combine(bookmarksDir, settings[0].InfoDifficulty.BookmarkFileName);
                System.IO.File.WriteAllText(bookmarksPath, @"{""color"":""#ffffff"",""bookmarks"":[{""beat"":16,""text"":""Keep me""}]}" );
                var unchangedFiles = new System.Collections.Generic.Dictionary<string, string>();
                foreach (var path in new[] { lightshowPath, bookmarksPath,
                             System.IO.Path.Combine(directory, "Expert.dat"), System.IO.Path.Combine(directory, "Hard.dat") })
                    unchangedFiles[path] = System.IO.File.ReadAllText(path);
                var tempo = Tempo();
                tempo.SetBpm(1, 180);
                TempoMapFileStore.Save(info, tempo, settings);
                var lights = JSON.Parse(System.IO.File.ReadAllText(lightshowPath));
                Assert.That(lights["basicEvents"][0]["b"].AsDouble, Is.EqualTo(16));
                var bookmarks = JSON.Parse(System.IO.File.ReadAllText(bookmarksPath));
                Assert.That(bookmarks["bookmarks"][0]["beat"].AsDouble, Is.EqualTo(16));
                Assert.That(bookmarks["bookmarks"][0]["text"].Value, Is.EqualTo("Keep me"));
                foreach (var diff in settings)
                {
                    Assert.That(diff.Map.Notes[0].JsonTime, Is.EqualTo(16));
                    Assert.That(diff.Map.Events[0].JsonTime, Is.EqualTo(16));
                }
                tempo.SetBpm(1, 300);
                TempoMapFileStore.Save(info, tempo, settings);
                foreach (var diff in settings)
                    Assert.That(diff.Map.Notes[0].JsonTime, Is.EqualTo(16));
                foreach (var file in unchangedFiles)
                    Assert.That(System.IO.File.ReadAllText(file.Key), Is.EqualTo(file.Value));
            }
            finally { System.IO.Directory.Delete(directory, true); }
        }

        [Test]
        public void V4OfficialEditsDoNotQuantizeObjectTimestamps()
        {
            var tempo = new TempoMap(new[]
            {
                new BpmInfoBpmRegion { StartSampleIndex = 0, EndSampleIndex = 23415, StartBeat = 0, EndBeat = 1 },
                new BpmInfoBpmRegion { StartSampleIndex = 23415, EndSampleIndex = 480000, StartBeat = 1, EndBeat = 19 }
            }, 48000);
            var node = JSON.Parse(@"{""version"":""4.1.0"",""colorNotes"":[{""b"":12,""i"":0}]}");
            var before = node.ToString();
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node.ToString(), Is.EqualTo(before));
            tempo.SetBpm(1, 300);
            TempoMapFileStore.WithTempo(node, tempo, 120);
            Assert.That(node.ToString(), Is.EqualTo(before));
        }

        [Test]
        public void KnownRegionBeatCalculationMatchesSearchingAtBoundariesAndFractionalSamples()
        {
            var tempo = Tempo();
            foreach (var sample in new[] { 0, 3999, 4000, 4001, 11999, 12000 })
                Assert.That(tempo.BeatAt(tempo.RegionAt(sample), sample), Is.EqualTo(tempo.BeatAt(sample)));
            Assert.That(tempo.BeatAt(1, 4000.5), Is.EqualTo(8.002).Within(0.000001));
        }

        [Test]
        public void PlaybackRegionChangeRefreshesFieldsWithoutOverwritingEditsWithinSameRegion()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Prefabs/UI/Tempo Mapper.prefab");
            var view = UnityEngine.Object.Instantiate(prefab).GetComponent<TempoMapperView>();
            try
            {
                typeof(TempoMapperView).GetProperty(nameof(TempoMapperView.Map)).SetValue(view, Tempo());
                var refresh = typeof(TempoMapperView).GetMethod("RefreshRegionFields", BindingFlags.NonPublic | BindingFlags.Instance);
                TextBoxFloatComponent Field(string name) => (TextBoxFloatComponent)typeof(TempoMapperView)
                    .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(view);
                refresh.Invoke(view, new object[] { false });
                Assert.That(Field("bpm").Value, Is.EqualTo(120));
                Field("bpm").SetValueWithoutNotify(123);
                refresh.Invoke(view, new object[] { false });
                Assert.That(Field("bpm").Value, Is.EqualTo(123));
                typeof(TempoMapperView).GetProperty(nameof(TempoMapperView.SelectedRegion)).SetValue(view, 1);
                refresh.Invoke(view, new object[] { false });
                Assert.That(Field("bpm").Value, Is.EqualTo(240));
                Assert.That(Field("beats").Value, Is.EqualTo(32));
            }
            finally { UnityEngine.Object.DestroyImmediate(view.gameObject); }
        }
    }
}
