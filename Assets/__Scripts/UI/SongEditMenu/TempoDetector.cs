using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Beatmap.Info;

/// <summary>Estimates a local pulse from spectral onsets and fits a continuous tempo grid to the beat times.</summary>
internal static partial class TempoDetector
{
    // Analysis audio is decimated to roughly 8–16 kHz. A 100 Hz onset envelope keeps
    // the beat search inexpensive while retaining enough resolution for the tempo grid.
    private const int FftSize = 512;
    private const int FramesPerSecond = 100;
    private const int TempoWindowStep = FramesPerSecond / 2;
    private const int MinPeriod = 25; // 240 BPM
    private const int MaxPeriod = 150; // 40 BPM
    private const double GridTolerance = 0.022;

    internal static TempoMap Detect(float[] audio, double sampleRate, int frequency, int endSample,
        double bpmHint, CancellationToken cancellation = default, TempoMap reference = null)
    {
        var hop = (int)Math.Round(sampleRate / FramesPerSecond);
        var frameSeconds = hop / sampleRate;
        var onsets = SpectralFlux(audio, hop, cancellation);
        if (onsets.Length < 2 * FramesPerSecond || onsets.Max() < 0.00001) return null;

        Normalize(onsets);
        if (!(bpmHint > 0) || double.IsInfinity(bpmHint)) bpmHint = 120;
        // An audio-supported grid can disambiguate which pulse the mapper counted
        // in passages with multiple plausible metrical levels, such as 3 against 2.
        if (reference != null && reference.Regions.Count > 1 && reference.Frequency == frequency
            && reference.EndSample == endSample)
        {
            var aligned = AlignReference(onsets, frameSeconds, reference, cancellation);
            if (aligned != null) return aligned;
        }

        var steady = DetectSteadyPulse(onsets, frameSeconds, bpmHint, frequency, endSample, cancellation);
        var hintPeriod = Math.Clamp(60 / (bpmHint * frameSeconds), MinPeriod, MaxPeriod);
        int[] periods;
        int[] periodsBeforePulseRefinement = null;
        if (steady != null)
        {
            var bpm = steady.Bpm(steady.Regions.Count - 1);
            var pulse = 60 / (bpm * frameSeconds);
            var period = (int)Math.Round(pulse);
            // A coherent double-time pulse is an octave of the song tempo.
            // Grouping it into dotted beats would introduce a different rate.
            if (Math.Abs(bpm / bpmHint - 2) < 0.04) return steady;
            // Check a coherent fast pulse for compound meter when the dotted
            // beat is a closer fit to the song BPM.
            if (period < MinPeriod || period * 1.5 > MaxPeriod
                || Math.Abs(Math.Log(pulse * 1.5 / hintPeriod)) >= Math.Abs(Math.Log(pulse / hintPeriod)))
                return steady;
            periods = Enumerable.Repeat(period, (onsets.Length + TempoWindowStep - 1) / TempoWindowStep).ToArray();
            if (!RegroupCompoundMeter(onsets, periods, hintPeriod, cancellation, steadyPulse: true)) return steady;
        }
        else
        {
            periods = EstimatePeriods(onsets, hintPeriod, cancellation);
            if (periods == null) return null;
            var originalPeriods = (int[])periods.Clone();
            RegroupCompoundMeter(onsets, periods, hintPeriod, cancellation);
            RefineWeakPulse(onsets, periods, originalPeriods, cancellation);
            periodsBeforePulseRefinement = (int[])periods.Clone();
            ResolveCrossPulse(onsets, periods, originalPeriods, hintPeriod, cancellation);
        }
        RefineTempoBoundaries(onsets, periods, cancellation);
        var beats = TrackBeats(onsets, periods, periodsBeforePulseRefinement, frameSeconds, cancellation);
        RefineMeterSwitches(beats, onsets, periods, frameSeconds, cancellation);
        RefineShortTempoTransitions(beats, onsets, periods, frameSeconds, cancellation);
        if (beats.Count < 5) return steady;

        var lastWindow = Math.Min(periods.Length - 1, (int)(beats[^1] / (frameSeconds * TempoWindowStep)));
        return BuildMap(beats, frequency, endSample, periods[lastWindow] * frameSeconds);
    }

    private static TempoMap DetectSteadyPulse(double[] onsets, double frameSeconds, double hint,
        int frequency, int endSample, CancellationToken cancellation)
    {
        // A single pulse must stay in phase across sections. A tempogram alone
        // can prefer half-time whenever the arrangement accents every other beat.
        var size = FftSize;
        while (size < onsets.Length * 4L) size *= 2;
        var real = new double[size];
        var imaginary = new double[size];
        var transform = new FourierTransform(size);
        transform.Forward(onsets, real, imaginary);
        cancellation.ThrowIfCancellationRequested();

        var bpmPerBin = 60 / (size * frameSeconds);
        var first = Math.Max(1, (int)Math.Ceiling(6000d / MaxPeriod / bpmPerBin));
        var last = (int)Math.Floor(6000d / MinPeriod / bpmPerBin);
        var magnitudes = new double[last + 2];
        for (var bin = first - 1; bin <= last + 1; bin++)
            magnitudes[bin] = Magnitude(bin);
        var weight = onsets.Sum();
        var peaks = Enumerable.Range(first, last - first + 1)
            .Where(bin => magnitudes[bin] > weight * 0.15
                && magnitudes[bin] > magnitudes[bin - 1] && magnitudes[bin] >= magnitudes[bin + 1])
            .Select(bin => (Bin: bin, Score: magnitudes[bin] * Math.Exp(-0.65 * Math.Abs(Math.Log(bin * bpmPerBin / hint)))))
            .OrderByDescending(peak => peak.Score)
            .ToArray();
        foreach (var peak in peaks)
        {
            // A weaker subharmonic can remain coherent across a genuine tempo
            // change. Don't let it become the fallback for a failed steady fit.
            if (peak.Score < 0.8 * peaks[0].Score) break;
            var bpm = (peak.Bin + PeakOffset(magnitudes, peak.Bin)) * bpmPerBin;
            bpm = SnapBpm(bpm);
            if (!TryGetCoherentPhase(onsets, bpm * frameSeconds / 60, out var phase, out var strength)) continue;

            // A slightly stronger spectral peak can come from attacks shifting
            // within the beat. Keep the chart's tempo (or octave) when it fits
            // nearly as well and the centered grids stay within our timing tolerance.
            var hintedBpm = bpm < 0.75 * hint ? hint / 2 : bpm > 1.5 * hint ? hint * 2 : hint;
            var centeredDrift = Math.Abs(bpm - hintedBpm) / hintedBpm * onsets.Length * frameSeconds / 2;
            if (bpm != hintedBpm && centeredDrift <= GridTolerance
                && TryGetCoherentPhase(onsets, hintedBpm * frameSeconds / 60, out var hintedPhase, out var hintedStrength)
                && hintedStrength >= 0.99 * strength)
                (bpm, phase) = (hintedBpm, hintedPhase);

            var map = SteadyMap(bpm, phase);
            if (map != null) return map;
        }

        // A steady track may rarely accent the beat itself. Near the song BPM,
        // check the same pulse at half speed and down to sixteenth notes. A
        // candidate needs phase agreement across nearly the whole recording.
        const double searchBand = 0.025;
        var subdivisionBpm = 0d;
        var subdivisionPhase = 0d;
        var bestScore = 0d;
        for (var harmonic = 0.5; harmonic <= 4; harmonic *= 2)
        {
            cancellation.ThrowIfCancellationRequested();
            var center = harmonic * hint / bpmPerBin;
            if (center * (1 + searchBand) >= size / 2) break;
            var edge = (int)Math.Floor(center * (1 + searchBand));
            for (var bin = Math.Max(1, (int)Math.Ceiling(center * (1 - searchBand))); bin <= edge; bin++)
            {
                var magnitude = Magnitude(bin);
                var before = Magnitude(bin - 1);
                var after = Magnitude(bin + 1);
                if (magnitude < 0.08 * weight || magnitude <= before || magnitude < after) continue;
                var score = magnitude / Math.Pow(Math.Max(harmonic, 1 / harmonic), 0.18);
                if (score <= bestScore) continue;

                var rate = (bin + PeakOffset(new[] { before, magnitude, after }, 1)) * bpmPerBin;
                if (!TryGetCoherentPhase(onsets, rate * frameSeconds / 60, out var phase, out _, subdivision: true)) continue;
                subdivisionBpm = rate / harmonic;
                subdivisionPhase = phase / harmonic;
                bestScore = score;
            }
        }
        if (subdivisionBpm <= 0 || HasSustainedHalfTimeChange(onsets, subdivisionBpm * frameSeconds / 60, cancellation))
            return null;
        return SteadyMap(SnapBpm(subdivisionBpm), subdivisionPhase - Math.Round(subdivisionPhase));

        double Magnitude(int bin) => Math.Sqrt(real[bin] * real[bin] + imaginary[bin] * imaginary[bin]);

        // Snap only when rounding changes the last beat by a small fraction of a beat.
        double SnapBpm(double bpm) => Math.Abs(bpm - Math.Round(bpm)) * onsets.Length * frameSeconds / 60 < 0.025
            ? Math.Round(bpm) : bpm;

        TempoMap SteadyMap(double bpm, double phase)
        {
            var period = 60 / bpm;
            var endTime = endSample / (double)frequency;
            var start = Math.Abs(phase) <= 0.075 ? 0 : phase * period;
            var lastBeat = Math.Floor((endTime - start) / period);
            if (lastBeat < 4) return null;
            return BuildMap(new List<double> { start, start + period, start + 2 * period,
                start + 3 * period, start + 4 * period }, frequency, endSample);
        }
    }

    private static bool TryGetCoherentPhase(double[] onsets, double cyclesPerFrame, out double phase, out double magnitude,
        bool subdivision = false)
    {
        const int blockSize = 8 * FramesPerSecond;
        var blocks = new List<(double Real, double Imaginary, double Weight)>();
        double totalReal = 0, totalImaginary = 0, totalMagnitude = 0;
        for (var start = 0; start < onsets.Length; start += blockSize)
        {
            var end = Math.Min(start + blockSize, onsets.Length);
            double real = 0, imaginary = 0, weight = 0;
            for (var i = start; i < end; i++)
            {
                var angle = 2 * Math.PI * cyclesPerFrame * i;
                real += onsets[i] * Math.Cos(angle);
                imaginary += onsets[i] * Math.Sin(angle);
                weight += onsets[i];
            }
            totalReal += real;
            totalImaginary += imaginary;
            totalMagnitude += Math.Sqrt(real * real + imaginary * imaginary);
            if (end - start >= blockSize / 2 || start == 0)
                blocks.Add((real, imaginary, weight));
        }

        var strength = Math.Sqrt(totalReal * totalReal + totalImaginary * totalImaginary);
        magnitude = strength;
        phase = Math.Atan2(totalImaginary, totalReal) / (2 * Math.PI);
        if (strength <= 0 || strength < 0.9 * totalMagnitude) return false;
        if (subdivision && blocks.Count < 3) return false;
        var minContrast = subdivision ? 0.06 : 0.15;
        var coherentBlocks = blocks.Count(block => block.Weight > 0
            && (block.Real * totalReal + block.Imaginary * totalImaginary) / strength >= minContrast * block.Weight);
        if (coherentBlocks < blocks.Count * (subdivision ? 0.85 : 0.8)) return false;
        if (subdivision) return true;

        var supported = 0;
        var completeGroups = 0;
        var localPulses = 0;
        var localHits = 0;
        var framePeriod = 1 / cyclesPerFrame;
        for (var beat = phase; beat * framePeriod < onsets.Length; beat++)
        {
            var frame = beat * framePeriod;
            if (frame < 0) continue;
            var center = (int)Math.Round(frame);
            var radius = Math.Max(2, (int)Math.Round(0.095 * framePeriod));
            var peak = 0d;
            for (var i = Math.Max(0, center - radius); i <= Math.Min(onsets.Length - 1, center + radius); i++)
                peak = Math.Max(peak, onsets[i]);
            if (peak >= 0.12) localHits++;
            localPulses++;
            if (localPulses < 8) continue;
            completeGroups++;
            if (localHits >= 6) supported++;
            localPulses = localHits = 0;
        }
        // A double-time harmonic can also be coherent. Check that the ticks it
        // adds have onsets, so a true change to half tempo stays distinguishable.
        return supported >= Math.Max(1, completeGroups * 0.8);
    }

    private static bool HasSustainedHalfTimeChange(double[] onsets, double cyclesPerFrame,
        CancellationToken cancellation)
    {
        const int blockSize = 8 * FramesPerSecond;
        var angle = Math.PI * cyclesPerFrame;
        var steadyBlocks = 0;
        var halfTimeBlocks = 0;
        var steadySection = false;
        var halfTimeSection = false;
        for (var start = 0; start + blockSize <= onsets.Length; start += blockSize)
        {
            cancellation.ThrowIfCancellationRequested();
            double real = 0, imaginary = 0, halfReal = 0, halfImaginary = 0, weight = 0;
            for (var frame = start; frame < start + blockSize; frame++)
            {
                var onset = onsets[frame];
                var cosine = Math.Cos(angle * frame);
                var sine = Math.Sin(angle * frame);
                halfReal += onset * cosine;
                halfImaginary += onset * sine;
                real += onset * (cosine * cosine - sine * sine);
                imaginary += onset * 2 * sine * cosine;
                weight += onset;
            }
            var strength = Math.Sqrt(real * real + imaginary * imaginary);
            var halfStrength = Math.Sqrt(halfReal * halfReal + halfImaginary * halfImaginary);
            var clearPulse = weight > 0 && strength >= 0.30 * weight;
            steadyBlocks = clearPulse && halfStrength <= 0.25 * strength ? steadyBlocks + 1 : 0;
            halfTimeBlocks = clearPulse && halfStrength >= 0.85 * strength ? halfTimeBlocks + 1 : 0;
            steadySection |= steadyBlocks >= 2;
            halfTimeSection |= halfTimeBlocks >= 2;
            // A shared subdivision can stay phase locked across a real half-time
            // change. Require a sustained contrast before rejecting a steady fit.
            if (steadySection && halfTimeSection) return true;
        }
        return false;
    }

    private static double PeakOffset(double[] values, int peak)
    {
        if (peak <= 0 || peak >= values.Length - 1) return 0;
        var curvature = values[peak - 1] - 2 * values[peak] + values[peak + 1];
        return curvature < 0 ? Math.Clamp(0.5 * (values[peak - 1] - values[peak + 1]) / curvature, -0.5, 0.5) : 0;
    }

    private static TempoMap AlignReference(double[] onsets, double frameSeconds, TempoMap reference,
        CancellationToken cancellation)
    {
        var beatNumbers = new List<float> { 0 };
        var times = new List<double> { 0 };
        var boundaries = new List<int> { 0 };
        foreach (var region in reference.Regions)
        {
            var period = (region.EndSampleIndex - region.StartSampleIndex)
                / (reference.Frequency * (double)(region.EndBeat - region.StartBeat));
            var start = region.StartSampleIndex / (double)reference.Frequency;
            // Sample-sized timing corrections remain anchors. The onset
            // envelope cannot resolve separate beats inside them.
            for (var beat = Math.Ceiling(region.StartBeat + 0.001);
                period >= frameSeconds && beat < region.EndBeat - 0.001; beat++)
            {
                times.Add(start + (beat - region.StartBeat) * period);
                beatNumbers.Add((float)beat);
            }
            times.Add(region.EndSampleIndex / (double)reference.Frequency);
            beatNumbers.Add(region.EndBeat);
            boundaries.Add(times.Count - 1);
        }

        // Validate the grid against local onset contrast before using its beat
        // numbering. A stale map that falls between the audible pulses should
        // fall through to independent detection.
        var alignedTimes = times.ToArray();
        double beatEnergy = 0, offbeatEnergy = 0;
        var checkedBeats = 0;
        var supported = 0;
        for (var i = 1; i < times.Count - 1; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var nominal = times[i] / frameSeconds;
            var spacing = Math.Min(times[i] - times[i - 1], times[i + 1] - times[i]) / frameSeconds;
            if (spacing < 1) continue;
            var radius = Math.Min(0.08 / frameSeconds, 0.22 * spacing);
            var peak = -1;
            var best = 0.12;
            for (var frame = Math.Max(1, (int)Math.Ceiling(nominal - radius));
                frame <= Math.Min(onsets.Length - 2, nominal + radius); frame++)
            {
                if (onsets[frame] < onsets[frame - 1] || onsets[frame] < onsets[frame + 1]) continue;
                var distance = (frame - nominal) / radius;
                var score = onsets[frame] * Math.Exp(-0.75 * distance * distance);
                if (score <= best) continue;
                peak = frame;
                best = score;
            }

            if (peak >= 0)
            {
                // The spectral flux measures a change across centered windows;
                // an attack contributes to the envelope before its sample time.
                var attack = (peak + PeakOffset(onsets, peak) + 1) * frameSeconds;
                var limit = 0.2 * spacing * frameSeconds;
                alignedTimes[i] = Math.Clamp(attack, times[i] - limit, times[i] + limit);
            }
            if (Math.Abs(beatNumbers[i] - Math.Round(beatNumbers[i])) > 0.001 || spacing < 15) continue;

            checkedBeats++;
            if (peak >= 0) supported++;
            var center = (int)Math.Round(nominal);
            var offbeat = (int)Math.Round(0.3 * spacing);
            var bandwidth = Math.Min(5, offbeat / 2);
            for (var offset = -bandwidth; offset <= bandwidth; offset++)
            {
                beatEnergy += At(center + offset);
                offbeatEnergy += (At(center - offbeat + offset) + At(center + offbeat + offset)) * 0.5;
            }
        }

        if (supported < 5 || supported < 0.6 * checkedBeats || beatEnergy < 1.45 * offbeatEnergy) return null;
        var anchors = SimplifyGrid(alignedTimes, boundaries, beatNumbers);
        var regions = new List<BpmInfoBpmRegion>();
        var previous = 0;
        foreach (var index in anchors.Skip(1))
        {
            var sample = (int)Math.Round(alignedTimes[index] * reference.Frequency);
            var start = (int)Math.Round(alignedTimes[previous] * reference.Frequency);
            regions.Add(new BpmInfoBpmRegion
            {
                StartSampleIndex = start, EndSampleIndex = sample,
                StartBeat = beatNumbers[previous], EndBeat = beatNumbers[index]
            });
            previous = index;
        }
        return reference.WithAlignedRegions(regions);

        double At(int frame) => frame >= 0 && frame < onsets.Length ? onsets[frame] : 0;
    }

    private static double[] SpectralFlux(float[] audio, int hop, CancellationToken cancellation)
    {
        var flux = new double[audio.Length / hop];
        var real = new double[FftSize];
        var imaginary = new double[FftSize];
        var previous = new double[FftSize / 2];
        var window = new double[FftSize];
        var input = new double[FftSize];
        var transform = new FourierTransform(FftSize);
        for (var i = 0; i < FftSize; i++)
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize);

        for (var frame = 0; frame < flux.Length; frame++)
        {
            cancellation.ThrowIfCancellationRequested();
            var start = frame * hop - FftSize / 2;
            for (var i = 0; i < FftSize; i++)
            {
                var sample = start + i;
                input[i] = sample >= 0 && sample < audio.Length ? audio[sample] * window[i] : 0;
            }

            transform.Forward(input, real, imaginary);

            for (var bin = 1; bin < previous.Length; bin++)
            {
                var magnitude = Math.Log(1 + Math.Sqrt(real[bin] * real[bin] + imaginary[bin] * imaginary[bin]));
                // Give low-frequency transients a voice alongside the much larger number of treble bins.
                flux[frame] += Math.Max(0, magnitude - previous[bin]) / Math.Sqrt(bin);
                previous[bin] = magnitude;
            }
        }
        return flux;
    }

    private sealed class FourierTransform
    {
        private readonly int size;
        private readonly double[] cosine;
        private readonly double[] sine;
        private readonly int[] reversed;

        public FourierTransform(int size)
        {
            this.size = size;
            cosine = new double[size / 2];
            sine = new double[size / 2];
            reversed = new int[size];
            for (var i = 0; i < size; i++)
                reversed[i] = (reversed[i >> 1] >> 1) | ((i & 1) * (size / 2));
            for (var i = 0; i < size / 2; i++)
            {
                cosine[i] = Math.Cos(2 * Math.PI * i / size);
                sine[i] = -Math.Sin(2 * Math.PI * i / size);
            }
        }

        public void Forward(double[] input, double[] real, double[] imaginary)
        {
            for (var i = 0; i < size; i++)
            {
                real[reversed[i]] = i < input.Length ? input[i] : 0;
                imaginary[i] = 0;
            }
            for (var length = 2; length <= size; length *= 2)
            {
                var half = length / 2;
                for (var block = 0; block < size; block += length)
                for (var i = 0; i < half; i++)
                {
                    var left = block + i;
                    var right = left + half;
                    var twiddle = i * (size / length);
                    var re = real[right] * cosine[twiddle] - imaginary[right] * sine[twiddle];
                    var im = real[right] * sine[twiddle] + imaginary[right] * cosine[twiddle];
                    real[right] = real[left] - re;
                    imaginary[right] = imaginary[left] - im;
                    real[left] += re;
                    imaginary[left] += im;
                }
            }
        }
    }

    private static void Normalize(double[] onsets)
    {
        var sum = new double[onsets.Length + 1];
        for (var i = 0; i < onsets.Length; i++) sum[i + 1] = sum[i] + onsets[i];
        var floor = onsets.Max() * 0.05;
        for (var i = 0; i < onsets.Length; i++)
        {
            var start = Math.Max(0, i - FramesPerSecond);
            var end = Math.Min(onsets.Length, i + FramesPerSecond + 1);
            var mean = (sum[end] - sum[start]) / (end - start);
            onsets[i] = Math.Clamp((onsets[i] - mean) / Math.Max(floor, 4 * mean), 0, 1);
        }
    }

    private static int[] EstimatePeriods(double[] onsets, double hint, CancellationToken cancellation)
    {
        // Use short-window evidence for shifts and long-window evidence for
        // sustained pulses. The song BPM helps choose the metrical level.
        const int radius = 275;
        const int shortRadius = 112;
        const double shortWeight = 0.45;
        const double hintBand = 0.42;
        var count = (onsets.Length + TempoWindowStep - 1) / TempoWindowStep;
        var back = new int[count, MaxPeriod + 1];
        var evidence = new double[count, MaxPeriod + 1];
        var scores = new double[MaxPeriod + 1];
        var next = new double[MaxPeriod + 1];
        var correlation = new double[2 * MaxPeriod + 1];
        var logDistance = new double[MaxPeriod + 1, MaxPeriod + 1];
        var tempoPenalty = new double[MaxPeriod + 1];
        for (var period = MinPeriod; period <= MaxPeriod; period++)
        {
            var distance = Math.Abs(Math.Log(period / hint));
            // Drift and modest section changes remain plausible around the song
            // BPM. Apply more pressure beyond that band, where half/double-time
            // aliases have been winning over the intended beat.
            tempoPenalty[period] = 0.43 * distance + 1.1 * Math.Max(0, distance - hintBand);
            for (var prior = MinPeriod; prior <= MaxPeriod; prior++)
                logDistance[period, prior] = Math.Abs(Math.Log((double)period / prior));
        }

        for (var window = 0; window < count; window++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var lag = MinPeriod; lag <= 2 * MaxPeriod; lag++)
            {
                // Center each pair around the window time, regardless of lag.
                // This compares periods over the same song section.
                var center = window * TempoWindowStep + lag / 2;
                var start = Math.Max(lag, center - radius);
                var end = Math.Min(onsets.Length, center + radius);
                var shortStart = center - shortRadius;
                var shortEnd = center + shortRadius;
                double cross = 0, leftEnergy = 0, rightEnergy = 0;
                double shortCross = 0, shortLeftEnergy = 0, shortRightEnergy = 0;
                for (var i = start; i < end; i++)
                {
                    var left = onsets[i - lag];
                    var right = onsets[i];
                    var product = left * right;
                    var leftPower = left * left;
                    var rightPower = right * right;
                    cross += product;
                    leftEnergy += leftPower;
                    rightEnergy += rightPower;
                    if (i < shortStart || i > shortEnd) continue;
                    shortCross += product;
                    shortLeftEnergy += leftPower;
                    shortRightEnergy += rightPower;
                }
                correlation[lag] = (1 - shortWeight) * cross / Math.Max(1, Math.Sqrt(leftEnergy * rightEnergy))
                    + shortWeight * shortCross / Math.Max(1, Math.Sqrt(shortLeftEnergy * shortRightEnergy));
            }

            for (var period = MinPeriod; period <= MaxPeriod; period++)
            {
                var best = double.NegativeInfinity;
                for (var prior = MinPeriod; prior <= MaxPeriod; prior++)
                {
                    // Cap the transition penalty so a sustained new pulse can win after a jump.
                    var score = scores[prior] - Math.Min(0.8, 4 * logDistance[period, prior]);
                    if (score <= best) continue;
                    best = score;
                    back[window, period] = prior;
                }
                evidence[window, period] = correlation[period];
                // When the intervening beats are nearly as repetitive as the
                // longer interval, let that stronger pulse override a close BPM hint.
                var half = period / 2;
                var intervening = half >= MinPeriod && Math.Abs(Math.Log(half / hint)) <= hintBand
                    ? Math.Max(correlation[half], correlation[(period + 1) / 2])
                    : 0;
                // Alternating accents weaken this correlation even when both
                // beats are audible. Start penalizing the slower octave at
                // moderate support for the intervening beat.
                var halfTimePenalty = 1.3 * Math.Max(0, intervening - 0.45);
                next[period] = best + correlation[period] + 0.35 * correlation[2 * period]
                    - tempoPenalty[period] - halfTimePenalty;
            }
            (scores, next) = (next, scores);
        }

        var chosen = MinPeriod;
        for (var period = MinPeriod + 1; period <= MaxPeriod; period++)
            if (scores[period] > scores[chosen]) chosen = period;
        var periods = new int[count];
        var supportedWindows = 0;
        for (var window = count - 1; window >= 0; window--)
        {
            periods[window] = chosen;
            if (evidence[window, chosen] >= 0.25) supportedWindows++;
            chosen = back[window, chosen];
        }
        return supportedWindows >= 3 ? periods : null;
    }

    private static bool RegroupCompoundMeter(double[] onsets, int[] periods, double hint,
        CancellationToken cancellation, bool steadyPulse = false)
    {
        const double minimumContrast = 0.03;
        const double minimumCorrelation = 0.20;
        const int minimumWindows = 7;
        // Smooth over sub-frame timing differences before comparing harmonic
        // lags. Otherwise an integer lag can win just for landing on a frame.
        var accents = new double[onsets.Length];
        accents[0] = onsets[0];
        accents[^1] = onsets[^1];
        for (var i = 1; i < onsets.Length - 1; i++)
            accents[i] = (onsets[i - 1] + 2 * onsets[i] + onsets[i + 1]) / 4;
        var accentContrast = new double[periods.Length];
        var dottedPeriods = new int[periods.Length];
        for (var window = 0; window < periods.Length; window++)
        {
            cancellation.ThrowIfCancellationRequested();
            var period = periods[window];
            var dottedPeriod = period * 1.5;
            if (dottedPeriod > MaxPeriod) continue;
            dottedPeriods[window] = (int)Math.Round(dottedPeriod, MidpointRounding.AwayFromZero);

            var center = window * TempoWindowStep;
            var pulse = MeasureAccentCorrelation(accents, center, period);
            var triple = MeasureAccentCorrelation(accents, center, 3 * period);
            if (pulse.Value < minimumCorrelation || triple.Value < minimumCorrelation) continue;

            // In 6/8, six eighths can be heard as three quarter-note pulses
            // or two dotted-quarter beats. Look for a shared accent every
            // third fast pulse and compare it with even groupings nearby.
            var twice = MeasureAccentCorrelation(accents, center, 2 * period);
            var fourTimes = MeasureAccentCorrelation(accents, center, 4 * period);
            var hintGain = Math.Abs(Math.Log(period / hint)) - Math.Abs(Math.Log(dottedPeriod / hint));
            // A repeating accent every third beat can also occur in simple
            // meter. Require direct evidence when the dotted beat would move
            // considerably farther from the BPM hint.
            var minimumDottedCorrelation = hintGain < -0.12 ? Math.Max(0.18, 0.9 * pulse.Value) : 0.18;
            if (hintGain >= 0.03
                || MeasureAccentCorrelation(accents, center, dottedPeriods[window]).Value >= minimumDottedCorrelation)
                accentContrast[window] = triple.Value - (twice.Value + fourTimes.Value) / 2;
            dottedPeriods[window] = (int)Math.Round(triple.Lag / 2d, MidpointRounding.AwayFromZero);
        }

        // When the underlying pulse never changes speed, it can still change
        // meter. Follow sustained changes in accent instead of assigning one
        // grouping to the entire song.
        if (steadyPulse) return TrackGroupingChanges(periods, dottedPeriods, accentContrast, minimumContrast);

        var regrouped = false;
        for (var start = 0; start < periods.Length;)
        {
            var period = periods[start];
            var end = start + 1;
            while (end < periods.Length && Math.Abs(period - periods[end]) <= 0.12 * period) end++;

            // A short fill can obscure the accents without changing the meter.
            // Make one decision across a sustained pulse instead of changing
            // the grouping whenever an individual window loses the accents.
            if (end - start >= minimumWindows)
            {
                var sum = 0d;
                var supported = 0;
                for (var i = start; i < end; i++)
                {
                    sum += accentContrast[i];
                    if (accentContrast[i] >= minimumContrast) supported++;
                }
                if (sum >= minimumContrast * (end - start) && supported >= 0.35 * (end - start))
                {
                    for (var i = start; i < end; i++)
                    {
                        if (dottedPeriods[i] < MinPeriod || dottedPeriods[i] > MaxPeriod) continue;
                        periods[i] = dottedPeriods[i];
                        regrouped = true;
                    }
                }
            }
            start = end;
        }
        return regrouped;
    }

    internal static void RefineWeakPulse(double[] onsets, int[] periods, int[] originalPeriods,
        CancellationToken cancellation)
    {
        const int radius = 9 * FramesPerSecond / 2;
        const double maxPeriodChange = 0.13;
        var needsRefinement = new bool[periods.Length];
        for (var window = 0; window < periods.Length; window++)
        {
            cancellation.ThrowIfCancellationRequested();
            var center = window * TempoWindowStep;
            // Keep the existing meter choices and leave the edges to the beat
            // tracker. A quiet pulse needs sustained evidence on both sides.
            if (periods[window] != originalPeriods[window] || center < 2 * radius
                || onsets.Length - center < 2 * radius) continue;
            needsRefinement[window] = MeasureAccentCorrelation(onsets, center, periods[window]).Value < 0.28;
        }
        if (!needsRefinement.Any(value => value)) return;

        var coherence = MeasurePulseCoherence(onsets, needsRefinement, radius, cancellation);
        var proposed = (int[])periods.Clone();
        for (var window = 0; window < periods.Length; window++)
        {
            if (!needsRefinement[window]) continue;
            var period = periods[window];
            var best = period;
            var minimum = Math.Max(MinPeriod, (int)Math.Ceiling(period * (1 - maxPeriodChange)));
            var maximum = Math.Min(MaxPeriod, (int)Math.Floor(period * (1 + maxPeriodChange)));
            for (var candidate = minimum; candidate <= maximum; candidate++)
                if (coherence[window, candidate] > coherence[window, best]) best = candidate;

            if (coherence[window, best] >= 0.25 && coherence[window, best] - coherence[window, period] >= 0.12)
                proposed[window] = best;
        }

        // Preserve the selected beat level. Require nearby windows to agree
        // before changing the period within that level.
        for (var window = 0; window < periods.Length; window++)
        {
            var period = proposed[window];
            if (period == periods[window]) continue;
            var supported = 0;
            for (var i = Math.Max(0, window - 3); i <= Math.Min(periods.Length - 1, window + 3); i++)
                if (proposed[i] != originalPeriods[i] && Math.Abs(proposed[i] - period) <= 1) supported++;
            if (supported >= 3) periods[window] = period;
        }
    }

    private static double[,] MeasurePulseCoherence(double[] onsets, bool[] windows, int radius,
        CancellationToken cancellation)
    {
        var real = new double[onsets.Length + 1];
        var imaginary = new double[onsets.Length + 1];
        var strength = new double[onsets.Length + 1];
        for (var i = 0; i < onsets.Length; i++) strength[i + 1] = strength[i] + onsets[i];
        var coherence = new double[windows.Length, MaxPeriod + 1];
        for (var period = MinPeriod; period <= MaxPeriod; period++)
        {
            cancellation.ThrowIfCancellationRequested();
            var angle = 2 * Math.PI / period;
            var cosine = Math.Cos(angle);
            var sine = Math.Sin(angle);
            double phaseReal = 1, phaseImaginary = 0;
            // Prefix sums let overlapping windows share the Fourier projection.
            for (var i = 0; i < onsets.Length; i++)
            {
                real[i + 1] = real[i] + onsets[i] * phaseReal;
                imaginary[i + 1] = imaginary[i] + onsets[i] * phaseImaginary;
                (phaseReal, phaseImaginary) = (phaseReal * cosine - phaseImaginary * sine,
                    phaseImaginary * cosine + phaseReal * sine);
            }
            for (var window = 0; window < windows.Length; window++)
            {
                if (!windows[window]) continue;
                var center = window * TempoWindowStep;
                var start = center - radius;
                var end = center + radius;
                var x = real[end] - real[start];
                var y = imaginary[end] - imaginary[start];
                coherence[window, period] = Math.Sqrt(x * x + y * y) / Math.Max(5, strength[end] - strength[start]);
            }
        }
        return coherence;
    }

    private static void ResolveCrossPulse(double[] onsets, int[] periods, int[] originalPeriods, double hint,
        CancellationToken cancellation)
    {
        const double minimumHintGain = 0.14;
        for (var start = 0; start < periods.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var period = periods[start];
            if (period != originalPeriods[start])
            {
                start++;
                continue;
            }

            var end = start + 1;
            while (end < periods.Length && periods[end] == originalPeriods[end]
                && Math.Abs(periods[end] - period) < 0.13 * period) end++;

            // Both pulse groupings can share a repeating span: three longer
            // pulses take the same time as four shorter ones.
            var faster = HintDistance(period * 0.75) < HintDistance(period * (4d / 3));
            var ratio = faster ? 0.75 : 4d / 3;
            var alternate = period * ratio;
            var hintGain = HintDistance(period) - HintDistance(alternate);
            if (end - start >= 7 && alternate >= MinPeriod && alternate <= MaxPeriod
                && hintGain >= (faster ? 0.035 : minimumHintGain))
            {
                var supported = 0;
                var proposed = new int[end - start];
                for (var i = start; i < end; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var from = periods[i];
                    var to = (int)Math.Round(from * ratio);
                    var center = i * TempoWindowStep;
                    proposed[i - start] = to >= MinPeriod && to <= MaxPeriod ? to : from;

                    // The faster grouping can have a weak beat but audible
                    // subdivisions. Check that its subdivisions, twice its
                    // beat period, and the shared span all recur.
                    if (faster && HintDistance(to) < 0.18
                        && TryFindFasterCrossPulse(onsets, center, from, hint, out var refined))
                    {
                        proposed[i - start] = refined;
                        supported++;
                        continue;
                    }

                    if (HintDistance(from) - HintDistance(to) < minimumHintGain) continue;
                    var target = MeasureAccentCorrelation(onsets, center, to);
                    var source = MeasureAccentCorrelation(onsets, center, from);
                    var common = MeasureAccentCorrelation(onsets, center, from * (faster ? 3 : 4));
                    if (target.Value < 0.19 || target.Value < 0.42 * source.Value || common.Value < 0.23) continue;
                    var sharedPeriod = (int)Math.Round(common.Lag / (faster ? 4d : 3d));
                    if (sharedPeriod >= MinPeriod && sharedPeriod <= MaxPeriod) proposed[i - start] = sharedPeriod;
                    supported++;
                }

                // A short ambiguous span can continue a compound grouping already
                // supported by the neighboring accent pattern.
                var continuesCompound = (end - start) * TempoWindowStep <= 6 * period
                    && (ContinuesCompoundPulse(start - 1, -1, period) || ContinuesCompoundPulse(end, 1, period));
                if (supported >= (end - start) * 0.52 && !continuesCompound)
                    Array.Copy(proposed, 0, periods, start, proposed.Length);
            }

            start = end;
        }

        double HintDistance(double period) => Math.Abs(Math.Log(period / hint));

        bool ContinuesCompoundPulse(int window, int direction, int period)
        {
            for (var count = 0; count < 3; count++, window += direction)
            {
                if (window < 0 || window >= periods.Length
                    || Math.Abs((double)periods[window] / originalPeriods[window] - 1.5) > 0.12
                    || Math.Abs(periods[window] - period) > 0.08 * period) return false;
            }
            return true;
        }
    }

    private static bool TryFindFasterCrossPulse(double[] onsets, int center, int period, double hint, out int alternate)
    {
        alternate = 0;
        var bestScore = 0d;
        for (var source = (int)Math.Round(0.98 * period); source <= 1.10 * period; source++)
        {
            var candidate = (int)Math.Round(source * 0.75);
            if (candidate < MinPeriod || candidate > MaxPeriod) continue;
            var distance = Math.Abs(Math.Log(candidate / hint));
            if (distance > 0.13) continue;
            var subdivisions = MeasureAccentCorrelation(onsets, center, candidate / 2).Value;
            var pair = MeasureAccentCorrelation(onsets, center, candidate * 2).Value;
            var common = MeasureAccentCorrelation(onsets, center, source * 3).Value;
            if (subdivisions < 0.26 || pair < 0.23 || common < 0.30) continue;
            var score = subdivisions + pair + 0.8 * common - 1.1 * distance;
            if (score <= bestScore) continue;
            bestScore = score;
            alternate = candidate;
        }
        return alternate > 0 && Math.Abs(Math.Log(period / hint)) - Math.Abs(Math.Log(alternate / hint)) >= 0.085;
    }

    private static bool TrackGroupingChanges(int[] periods, int[] dottedPeriods, double[] contrast, double threshold)
    {
        const double switchCost = 0.28;
        var simpleFromCompound = new bool[periods.Length];
        var compoundFromSimple = new bool[periods.Length];
        var simpleScore = 0d;
        var compoundScore = -switchCost;
        for (var i = 0; i < periods.Length; i++)
        {
            var priorSimple = simpleScore;
            var priorCompound = compoundScore;
            simpleFromCompound[i] = priorCompound - switchCost > priorSimple;
            compoundFromSimple[i] = priorSimple - switchCost > priorCompound;
            simpleScore = Math.Max(priorSimple, priorCompound - switchCost);
            compoundScore = Math.Max(priorCompound, priorSimple - switchCost)
                + (contrast[i] == 0 ? 0 : contrast[i] - threshold);
        }

        var regrouped = false;
        var compound = compoundScore > simpleScore;
        for (var i = periods.Length - 1; i >= 0; i--)
        {
            if (compound && dottedPeriods[i] >= MinPeriod && dottedPeriods[i] <= MaxPeriod)
            {
                periods[i] = dottedPeriods[i];
                regrouped = true;
            }
            compound = compound ? !compoundFromSimple[i] : simpleFromCompound[i];
        }
        return regrouped;
    }

    private static (double Value, int Lag) MeasureAccentCorrelation(double[] onsets, int center, int nominalLag)
    {
        const int radius = 3 * FramesPerSecond;
        var best = 0d;
        var bestLag = nominalLag;
        for (var lag = nominalLag - 2; lag <= nominalLag + 2; lag++)
        {
            var midpoint = center + lag / 2;
            var start = Math.Max(lag, midpoint - radius);
            var end = Math.Min(onsets.Length, midpoint + radius);
            double cross = 0, leftEnergy = 0, rightEnergy = 0;
            for (var i = start; i < end; i++)
            {
                var left = onsets[i - lag];
                var right = onsets[i];
                cross += left * right;
                leftEnergy += left * left;
                rightEnergy += right * right;
            }
            var correlation = cross / Math.Max(1, Math.Sqrt(leftEnergy * rightEnergy));
            if (correlation <= best) continue;
            best = correlation;
            bestLag = lag;
        }
        return (best, bestLag);
    }

    internal static void RefineTempoBoundaries(double[] onsets, int[] periods, CancellationToken cancellation)
    {
        const int searchWindows = 6;
        const int edgeFrames = 10 * FramesPerSecond;
        const double minimumTempoChange = 0.08;
        const double minimumEvidenceGain = 0.055;
        var estimated = (int[])periods.Clone();
        for (var boundary = 1; boundary < estimated.Length; boundary++)
        {
            cancellation.ThrowIfCancellationRequested();
            var frame = boundary * TempoWindowStep;
            if (frame < edgeFrames || onsets.Length - frame < edgeFrames) continue;

            var before = estimated[boundary - 1];
            var after = estimated[boundary];
            var ratio = (double)Math.Max(before, after) / Math.Min(before, after);
            // An octave can match the same transients on both sides. The
            // onset correlation here cannot reliably place that transition.
            if (Math.Log(ratio) < minimumTempoChange || Math.Abs(ratio - 2) < 0.08) continue;

            // Only move a boundary between two established pulses. Keep a
            // short run of each pulse and leave gradual drift to the tempogram.
            var first = boundary - 1;
            var last = boundary;
            while (first > 0 && Math.Abs(estimated[first - 1] - before) <= 0.08 * before) first--;
            while (last + 1 < estimated.Length && Math.Abs(estimated[last + 1] - after) <= 0.08 * after) last++;
            if (boundary - first < 3 || last + 1 - boundary < 3) continue;

            // The centered tempo estimate can place a jump late or early.
            // Evaluate matches wholly before or after each candidate split.
            var beforeFrames = EvidenceFrames(before);
            var afterFrames = EvidenceFrames(after);
            var bestBoundary = boundary;
            var originalEvidence = EvidenceAt(boundary);
            var bestEvidence = originalEvidence;
            for (var candidate = Math.Max(first + 2, boundary - searchWindows);
                candidate <= Math.Min(last - 1, boundary + searchWindows); candidate++)
            {
                var evidence = EvidenceAt(candidate);
                if (evidence <= bestEvidence) continue;
                bestBoundary = candidate;
                bestEvidence = evidence;
            }

            if (bestEvidence - originalEvidence < minimumEvidenceGain) continue;
            if (Math.Log(ratio) < 0.13)
            {
                // Nearby tempi can both match the same attacks. For small changes,
                // require each pulse to win clearly on its own side of the split.
                var split = bestBoundary * TempoWindowStep;
                var left = MatchPeriod(before, split - beforeFrames, split);
                var right = MatchPeriod(after, split, split + afterFrames);
                if (Math.Min(left, right) < 0.25
                    || left < 1.3 * MatchPeriod(after, split - beforeFrames, split)
                    || right < 1.3 * MatchPeriod(before, split, split + afterFrames)) continue;
            }

            for (var window = Math.Min(boundary, bestBoundary); window < Math.Max(boundary, bestBoundary); window++)
                periods[window] = window < bestBoundary ? before : after;

            double EvidenceAt(int window)
            {
                var split = window * TempoWindowStep;
                return MatchPeriod(before, split - beforeFrames, split)
                    + MatchPeriod(after, split, split + afterFrames);
            }
        }

        // Use several repeats of each pulse, including at slow tempi.
        int EvidenceFrames(int period) => Math.Clamp(11 * period / 2, 150, 450);

        double MatchPeriod(int period, int start, int end)
        {
            double product = 0, energy = 0;
            for (var i = start; i < end; i++)
            {
                var onset = onsets[i];
                energy += onset * onset;
                if (i >= start + period) product += onset * onsets[i - period];
            }
            return product / Math.Max(0.001, energy);
        }
    }

    internal static void RefineShortTempoTransitions(List<double> beats, double[] onsets, int[] periods,
        double frameSeconds, CancellationToken cancellation)
    {
        const int contextWindows = 6;
        const int contextBeats = 5;
        var windowSeconds = TempoWindowStep * frameSeconds;
        for (var start = contextWindows; start + contextWindows < periods.Length; start++)
        {
            cancellation.ThrowIfCancellationRequested();
            var middle = periods[start];
            var before = periods[start - 1];
            if (middle < 1.15 * before) continue;

            var end = start + 1;
            while (end < periods.Length && Math.Abs(periods[end] - middle) <= 0.05 * middle) end++;
            if (end - start is < 4 or > 12 || end + contextWindows > periods.Length) continue;
            var after = periods[end];
            if (middle < 1.10 * after || Math.Abs(Math.Log((double)after / before)) < 0.08
                || !Stable(start - contextWindows, before) || !Stable(end, after)) continue;

            var first = AtOrAfter((start - 2) * windowSeconds) - 1;
            var last = AtOrAfter((end + 2) * windowSeconds);
            if (first < contextBeats || last - first < 2 || last + contextBeats >= beats.Count) continue;
            var left = MedianPeriod(first - contextBeats);
            var right = MedianPeriod(last);
            if (Math.Abs(left / frameSeconds - before) > 0.07 * before
                || Math.Abs(right / frameSeconds - after) > 0.07 * after) continue;

            // A brief fill can emphasize a competing pulse. The adjacent grids
            // can continue through it if both predict the same accented switch.
            var origin = beats[first];
            var finish = beats[last];
            var originalSupport = 0d;
            for (var i = first + 1; i < last; i++) originalSupport += OnsetAt(beats[i]);
            var best = 0d;
            List<double> replacement = null;
            for (var count = 1; ; count++)
            {
                var fromLeft = origin + count * left;
                if (fromLeft >= Math.Min(finish, (end + 1) * windowSeconds)) break;
                if (fromLeft < (start - 1) * windowSeconds) continue;
                var rightCount = (int)Math.Round((finish - fromLeft) / right);
                if (rightCount < 1) continue;
                var fromRight = finish - rightCount * right;
                if (Math.Abs(fromLeft - fromRight) > 0.04) continue;

                var split = (fromLeft + fromRight) / 2;
                var accent = OnsetAt(split);
                if (accent < 0.18) continue;
                var candidate = new List<double>(count + rightCount - 1);
                for (var i = 1; i <= count; i++) candidate.Add(origin + (split - origin) * i / count);
                for (var i = 1; i < rightCount; i++) candidate.Add(split + (finish - split) * i / rightCount);
                var support = candidate.Average(OnsetAt);
                if (support < 0.72 * originalSupport / (last - first - 1)) continue;
                var score = support + 0.25 * accent;
                if (score <= best) continue;
                best = score;
                replacement = candidate;
            }

            if (replacement == null) continue;
            beats.RemoveRange(first + 1, last - first - 1);
            beats.InsertRange(first + 1, replacement);
            start = end - 1;
        }

        bool Stable(int window, int period)
        {
            for (var i = window; i < window + contextWindows; i++)
                if (Math.Abs(periods[i] - period) > 0.05 * period) return false;
            return true;
        }

        int AtOrAfter(double time)
        {
            var index = beats.BinarySearch(time);
            return index >= 0 ? index : ~index;
        }

        double MedianPeriod(int start)
        {
            var lags = new double[contextBeats];
            for (var i = 0; i < lags.Length; i++) lags[i] = beats[start + i + 1] - beats[start + i];
            Array.Sort(lags);
            return lags[lags.Length / 2];
        }

        double OnsetAt(double time)
        {
            var frame = (int)Math.Round(time / frameSeconds);
            var peak = 0d;
            for (var i = Math.Max(0, frame - 2); i <= Math.Min(onsets.Length - 1, frame + 2); i++)
                peak = Math.Max(peak, onsets[i]);
            return peak;
        }
    }

    private static List<double> TrackBeats(double[] onsets, int[] periods, int[] periodsBeforePulseRefinement,
        double frameSeconds, CancellationToken cancellation)
    {
        var score = new double[onsets.Length];
        var back = new int[onsets.Length];
        var refinedPulse = periodsBeforePulseRefinement == null ? null
            : periods.Select((period, index) => Math.Abs(periodsBeforePulseRefinement[index] - period) >= 0.17 * period).ToArray();
        var transition = new double[MaxPeriod + 1, MaxPeriod + 1];
        for (var period = MinPeriod; period <= MaxPeriod; period++)
        for (var lag = MinPeriod; lag <= MaxPeriod; lag++)
        {
            var error = Math.Log((double)lag / period);
            transition[period, lag] = 12 * error * error;
        }

        var last = 0;
        for (var i = 0; i < onsets.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var currentWindow = i / TempoWindowStep;
            var currentPeriod = periods[currentWindow];
            var nextPeriod = periods[Math.Min(currentWindow + 1, periods.Length - 1)];
            var best = 0d;
            back[i] = -1;
            for (var lag = MinPeriod; lag <= Math.Min(i, MaxPeriod); lag++)
            {
                var previous = i - lag;
                var previousWindow = previous / TempoWindowStep;
                var previousPeriod = periods[previousWindow];
                var earlierPeriod = periods[Math.Max(0, previousWindow - 1)];
                // The tempogram averages both sides of a transition. Give the
                // onset path a small window in which to place the actual change.
                var penalty = Math.Min(transition[currentPeriod, lag], transition[previousPeriod, lag]);
                var adjacentPenalty = Math.Min(transition[earlierPeriod, lag], transition[nextPeriod, lag]);
                penalty = Math.Min(penalty, adjacentPenalty + 0.12);
                // Once both ends agree on a refined pulse, a loud subdivision
                // has less opportunity to pull the path onto a different phase.
                var middleWindow = (previous + lag / 2) / TempoWindowStep;
                if (refinedPulse != null && refinedPulse[middleWindow]
                    && Math.Abs(previousPeriod - currentPeriod) < 0.05 * currentPeriod)
                    penalty *= 2;
                var candidate = score[previous] - penalty;
                if (candidate <= best) continue;
                best = candidate;
                back[i] = previous;
            }

            // Skipping an onset is allowed. Silent stretches can carry the grid forward,
            // but have a small cost so the path ends near the last supported beat.
            score[i] = best + onsets[i] - 0.08;
            if (score[i] > score[last]) last = i;
        }

        var frames = new List<int>();
        for (var i = last; i >= 0; i = back[i]) frames.Add(i);
        frames.Reverse();
        var supported = frames.Count(i => onsets[i] >= 0.2);
        if (supported < 5 || supported < frames.Count * 0.25) return new List<double>();

        // A loud, isolated onset can precede the rhythmic passage. Use only the
        // supported span and extrapolate its edge tempi when building the grid.
        var start = frames.FindIndex(i => onsets[i] >= 0.2);
        var end = frames.FindLastIndex(i => onsets[i] >= 0.2);
        var beats = new List<double>(end - start + 1);
        for (var index = start; index <= end; index++)
        {
            var frame = frames[index];
            beats.Add((frame + PeakOffset(onsets, frame)) * frameSeconds);
        }
        return beats;
    }

    private static TempoMap BuildMap(List<double> beats, int frequency, int endSample, double? expectedTailPeriod = null)
    {
        FitSteadyPulse(beats);
        var anchors = SimplifyGrid(beats, new[] { 0, beats.Count - 1 });
        var firstEnd = anchors.Skip(1).First();
        var firstPeriod = (beats[firstEnd] - beats[0]) / firstEnd;
        var firstBeat = (int)Math.Round(beats[0] / firstPeriod);
        var phase = beats[0] - firstBeat * firstPeriod;
        var regions = new List<BpmInfoBpmRegion>();
        var startSample = 0;
        var startBeat = 0f;
        void Add(int sample, float beat)
        {
            regions.Add(new BpmInfoBpmRegion
            {
                StartSampleIndex = startSample, EndSampleIndex = sample,
                StartBeat = startBeat, EndBeat = beat
            });
            startSample = sample;
            startBeat = beat;
        }

        // The file format fixes beat zero at sample zero. If the audio has an
        // offset, use a short lead-in up to the first extrapolated positive beat.
        if (Math.Abs(phase) > GridTolerance)
            Add((int)Math.Round((firstPeriod + phase) * frequency), 1);

        var prior = 0;
        foreach (var index in anchors.Skip(1))
        {
            var sample = (int)Math.Round(beats[index] * frequency);
            var beat = firstBeat + index;
            if (index == beats.Count - 1)
            {
                var period = (beats[index] - beats[prior]) / (index - prior);
                var tail = endSample / (double)frequency - beats[index];
                // Keep the last measured beat. If its short region disagrees
                // with both the recent pulse and the tempo estimate, extrapolate
                // the quiet ending at the established rate.
                if (expectedTailPeriod.HasValue && index - prior <= 2 && index >= 9 && tail >= 4 * period)
                {
                    var recent = Enumerable.Range(index - 8, 8).Select(i => beats[i] - beats[i - 1]).OrderBy(lag => lag).ToArray();
                    var typical = (recent[3] + recent[4]) / 2;
                    if (Math.Abs(period - typical) > 0.12 * typical && recent[6] - recent[1] < 0.08 * typical
                        && Math.Abs(expectedTailPeriod.Value - typical) < 0.08 * typical)
                    {
                        Add(sample, beat);
                        period = typical;
                    }
                }
                Add(endSample, (float)(beat + tail / period));
            }
            else if (sample > startSample && beat > startBeat) Add(sample, beat);
            prior = index;
        }
        return new TempoMap(regions, frequency);
    }

    private static SortedSet<int> SimplifyGrid(IReadOnlyList<double> times, IReadOnlyList<int> boundaries,
        IReadOnlyList<float> beatNumbers = null)
    {
        // Split where a straight grid would miss a tracked beat by more than the
        // tolerance. Keep the explicit boundaries of an audio-supported reference.
        var anchors = new SortedSet<int>(boundaries);
        var pending = new Stack<(int Start, int End)>();
        for (var i = 1; i < boundaries.Count; i++) pending.Push((boundaries[i - 1], boundaries[i]));
        double BeatAt(int index) => beatNumbers == null ? index : beatNumbers[index];
        while (pending.Count > 0)
        {
            var (start, end) = pending.Pop();
            var startBeat = BeatAt(start);
            var period = (times[end] - times[start]) / (BeatAt(end) - startBeat);
            var maxError = GridTolerance;
            var split = -1;
            for (var i = start + 1; i < end; i++)
            {
                var error = Math.Abs(times[i] - (times[start] + (BeatAt(i) - startBeat) * period));
                if (error <= maxError) continue;
                maxError = error;
                split = i;
            }
            if (split < 0) continue;
            anchors.Add(split);
            pending.Push((start, split));
            pending.Push((split, end));
        }

        return anchors;
    }

    private static void FitSteadyPulse(List<double> beats)
    {
        // A few late or early transients can occur in an otherwise steady track.
        // Fit all beats before introducing extra regions to accommodate those outliers.
        var center = (beats.Count - 1) / 2d;
        var mean = beats.Average();
        double covariance = 0, variance = 0;
        for (var i = 0; i < beats.Count; i++)
        {
            var index = i - center;
            covariance += index * (beats[i] - mean);
            variance += index * index;
        }

        var period = covariance / variance;
        var aligned = 0;
        for (var i = 0; i < beats.Count; i++)
        {
            var error = Math.Abs(beats[i] - (mean + (i - center) * period));
            if (error > 0.05) return;
            if (error <= GridTolerance) aligned++;
        }
        if (aligned < beats.Count * 0.9) return;

        for (var i = 0; i < beats.Count; i++)
            beats[i] = mean + (i - center) * period;
    }
}
