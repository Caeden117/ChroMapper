using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static partial class TempoDetector
{
    internal static void RefineMeterSwitches(List<double> beats, double[] onsets, int[] periods, double frameSeconds,
        CancellationToken cancellation)
    {
        var transitions = new List<double>();
        for (var window = 1; window < periods.Length; window++)
            if (IsCompoundRatio(periods[window - 1], periods[window]))
                transitions.Add(window * TempoWindowStep * frameSeconds);
        if (transitions.Count < 2 || beats.Count < 18) return;

        const int maxBeatAdjustment = 2;
        var plans = new Dictionary<int, (double Score, MeterEdit LastEdit)> { [0] = (0, null) };
        var onsetStrength = new double[onsets.Length];
        for (var frame = 0; frame < onsets.Length; frame++)
        {
            var peak = 0d;
            for (var neighbor = Math.Max(0, frame - 3); neighbor <= Math.Min(onsets.Length - 1, frame + 3); neighbor++)
                peak = Math.Max(peak, onsets[neighbor]);
            // A strong accent still helps, but quieter attacks also carry timing information.
            onsetStrength[frame] = Math.Sqrt(peak);
        }

        for (var boundary = 0; boundary < transitions.Count; boundary++)
        {
            cancellation.ThrowIfCancellationRequested();
            var time = transitions[boundary];
            var first = AtOrNext(time - 4.5) - 1;
            var last = AtOrNext(time + 4.5);
            // Adjacent switches can share an anchor, but their edits must not overlap.
            if (boundary > 0) first = Math.Max(first, Closest((transitions[boundary - 1] + time) / 2));
            if (boundary + 1 < transitions.Count) last = Math.Min(last, Closest((transitions[boundary + 1] + time) / 2));
            if (first < 4 || last + 4 >= beats.Count || last - first < 6) continue;

            var start = beats[first];
            var end = beats[last];
            var leftPeriod = MedianPeriod(first - 4);
            var rightPeriod = MedianPeriod(last - 1);
            if (!IsCompoundRatio(leftPeriod, rightPeriod)) continue;

            var originalCount = last - first;
            var fits = new List<MeterFit>();
            var firstFrame = Math.Max(1, (int)Math.Ceiling((time - 3.2) / frameSeconds));
            var lastFrame = Math.Min(onsets.Length - 2, (int)Math.Floor((time + 1.8) / frameSeconds));
            for (var frame = firstFrame; frame <= lastFrame; frame++)
            {
                var split = frame * frameSeconds;
                for (var leftCount = 2; leftCount <= (int)((split - start) / leftPeriod) + 1; leftCount++)
                for (var rightCount = 2; rightCount <= (int)((end - split) / rightPeriod) + 1; rightCount++)
                {
                    if (Math.Abs(leftCount + rightCount - originalCount) > maxBeatAdjustment) continue;
                    var left = (split - start) / leftCount;
                    var right = (end - split) / rightCount;
                    var periodError = Math.Abs(Math.Log(left / leftPeriod)) + Math.Abs(Math.Log(right / rightPeriod));
                    if (periodError > 0.14) continue;
                    var support = (MeanOnset(start + left, left, leftCount) + MeanOnset(split, right, rightCount)) / 2;
                    fits.Add(new MeterFit(leftCount, rightCount, split, support - 1.25 * periodError));
                }
            }

            // Compare with the best fit at the original beat count. The centered
            // tempo estimate can lag the start of the incoming grouping.
            var baseline = fits.Where(fit => fit.BeatCount == originalCount).OrderByDescending(fit => fit.Score).FirstOrDefault();
            if (baseline.Score < 0.2) continue;
            var alternatives = fits.Where(fit => fit.BeatCount != originalCount
                    && fit.Time < baseline.Time - Math.Min(leftPeriod, rightPeriod) && fit.Score >= 0.74 * baseline.Score)
                .GroupBy(fit => fit.BeatCount).Select(group => group.OrderByDescending(fit => fit.Score).First());
            var next = new Dictionary<int, (double Score, MeterEdit LastEdit)>(plans);
            foreach (var fit in alternatives)
            foreach (var (count, plan) in plans)
            {
                var balance = count + fit.BeatCount - originalCount;
                if (Math.Abs(balance) > maxBeatAdjustment) continue;
                var score = plan.Score + (fit.Score - baseline.Score) / baseline.Score;
                if (next.TryGetValue(balance, out var current) && current.Score >= score) continue;
                next[balance] = (score, new MeterEdit(first, last, fit, plan.LastEdit));
            }
            plans = next;
        }

        // A plausible earlier switch can add or remove a beat locally. Only
        // apply a set of switches whose changes balance across the song.
        var chosen = plans[0];
        if (chosen.Score < 0.03) return;
        for (var edit = chosen.LastEdit; edit != null; edit = edit.Previous)
        {
            var fit = edit.Fit;
            var start = beats[edit.First];
            var end = beats[edit.Last];
            var replacement = new List<double>(fit.BeatCount - 1);
            for (var beat = 1; beat < fit.LeftCount; beat++) replacement.Add(start + (fit.Time - start) * beat / fit.LeftCount);
            replacement.Add(fit.Time);
            for (var beat = 1; beat < fit.RightCount; beat++) replacement.Add(fit.Time + (end - fit.Time) * beat / fit.RightCount);
            beats.RemoveRange(edit.First + 1, edit.Last - edit.First - 1);
            beats.InsertRange(edit.First + 1, replacement);
        }

        double MeanOnset(double first, double period, int count)
        {
            var sum = 0d;
            for (var beat = 0; beat < count; beat++) sum += onsetStrength[(int)Math.Round((first + beat * period) / frameSeconds)];
            return sum / count;
        }

        double MedianPeriod(int start)
        {
            var lags = new double[5];
            for (var i = 0; i < lags.Length; i++) lags[i] = beats[start + i + 1] - beats[start + i];
            Array.Sort(lags);
            return lags[2];
        }

        int AtOrNext(double time)
        {
            var index = beats.BinarySearch(time);
            return index >= 0 ? index : ~index;
        }

        int Closest(double time)
        {
            var index = Math.Min(beats.Count - 1, AtOrNext(time));
            return index > 0 && time - beats[index - 1] < beats[index] - time ? index - 1 : index;
        }

        static bool IsCompoundRatio(double left, double right) => Math.Max(left, right) / Math.Min(left, right) is >= 1.38 and <= 1.67;
    }

    private readonly struct MeterFit
    {
        public readonly int LeftCount;
        public readonly int RightCount;
        public readonly double Time;
        public readonly double Score;
        public int BeatCount => LeftCount + RightCount;

        public MeterFit(int leftCount, int rightCount, double time, double score) =>
            (LeftCount, RightCount, Time, Score) = (leftCount, rightCount, time, score);
    }

    private sealed class MeterEdit
    {
        public readonly int First;
        public readonly int Last;
        public readonly MeterFit Fit;
        public readonly MeterEdit Previous;

        public MeterEdit(int first, int last, MeterFit fit, MeterEdit previous) =>
            (First, Last, Fit, Previous) = (first, last, fit, previous);
    }
}
