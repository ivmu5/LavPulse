using Laveyana.Audio.Analysis.Rhythm;

namespace Laveyana.Audio.Playback;

/// <summary>Local clock inferred from confirmed beat coordinates, not rounded tempo bins.
/// A gap is never itself evidence of a beat, meter or unchanged tempo.</summary>
internal static class RhythmPhaseClock
{
    internal const int MaximumIntervals = 16;
    internal const double MaximumGapSeconds = 12;
    internal readonly record struct Clock(double Period, double Error, double SlopeError);

    // Fit a local least-squares line and reject unstable or discontinuous
    // endpoints. Error is a conservative residual, measured in PCM frames.
    internal static bool TryFit(ReadOnlySpan<TrackBeatEstimate> beats, bool tail, out Clock clock)
    {
        clock = default;
        int n = Math.Min(beats.Length, MaximumIntervals + 1);
        if (n < 8) return false;
        var local = tail ? beats[^n..] : beats[..n];
        double meanX = (n - 1) / 2d;
        long origin = local[0].Frame;
        double meanY = 0, xx = 0, xy = 0, absoluteX = 0;
        int matched = 0;
        for (int i = 0; i < n; i++)
        {
            if (!local[i].Confirmed || local[i].EnergyBreak ||
                i > 0 && local[i].Frame <= local[i - 1].Frame)
                return false;
            if (local[i].MatchedOnset) matched++;
            double x = i - meanX;
            double y = local[i].Frame - (double)origin;
            meanY += y / n;
            xx += x * x;
            xy += x * y;
            absoluteX += Math.Abs(x);
        }
        if (matched < .55 * n) return false;
        double period = xy / xx;
        if (!double.IsFinite(period) || period < PlaybackFormat.SampleRate / 4d ||
            period > PlaybackFormat.SampleRate * 1.5) return false;
        double residual = 0;
        for (int i = 0; i < n; i++)
        {
            if (i > 0 && Math.Abs((local[i].Frame - local[i - 1].Frame) / period - 1) > .12)
                return false;
            residual = Math.Max(residual, Math.Abs(local[i].Frame - (double)origin -
                (meanY + (i - meanX) * period)));
        }
        if (residual > .08 * period) return false;
        int middle = n / 2;
        double early = (local[middle].Frame - local[0].Frame) / (double)middle;
        double late = (local[^1].Frame - local[middle].Frame) / (double)(n - 1 - middle);
        if (Math.Abs(early - late) > .015 * period) return false;
        // Worst-case slope sensitivity for bounded residual perturbations.
        // Propagate this heuristic error over the gap, not just at the anchor.
        clock = new(period, residual, residual * absoluteX / xx);
        return true;
    }

    // Only reward phase agreement when its extrapolated uncertainty remains
    // smaller than a meaningful portion of a beat. This cannot force a reset
    // or a new metric level when the local acoustic evidence disagrees.
    internal static double TransitionCost(TrackBeatEstimate[] left, TrackBeatEstimate[] right,
        double nominalPeriod)
    {
        if (left.Length == 0 || right.Length == 0) return 0;
        double distance = right[0].Frame - (double)left[^1].Frame;
        if (distance <= 0 || !double.IsFinite(nominalPeriod) || nominalPeriod <= 0) return .09;
        if (!TryFit(left, true, out var a) || !TryFit(right, false, out var b))
        {
            // Short sections have insufficient samples for a fit. The old
            // coarse clock is useful near the join, but not across a long break.
            if (distance > 2 * nominalPeriod) return 0;
            double cycles = distance / nominalPeriod;
            return .18 * Math.Abs(cycles - Math.Round(cycles));
        }

        double period = (a.Period + b.Period) / 2;
        if (Math.Abs(period / nominalPeriod - 1) > .04) return 0;
        double steps = distance / period;
        double uncertainty = Uncertainty(a, b, steps);
        if (uncertainty >= .30) return 0;
        double error = Math.Abs(steps - Math.Round(steps));
        return .18 * error * Math.Clamp(1 - uncertainty / .30, 0, 1);
    }

    internal static double Uncertainty(Clock a, Clock b, double steps)
    {
        double period = (a.Period + b.Period) / 2;
        double extrapolation = (Math.Abs(a.Period - b.Period) + a.SlopeError + b.SlopeError) * steps / 2;
        return (a.Error + b.Error + extrapolation) / period;
    }

    /// <summary>Extend the *unconfirmed* lattice through bounded gaps only
    /// when both surrounding clocks agree. Existing predictions are retained;
    /// conflicting predictions prevent filling that gap.</summary>
    internal static TrackBeatGrid PredictGaps(TrackBeatGrid grid, long totalFrames, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (grid.Sections.Length < 2 || grid.BeatEstimates.Length == 0 ||
            grid.BeatEstimates.Length != grid.PredictedBeatFrames.Length ||
            grid.PredictedBeatFrames.Length >= 32768) return grid;
        var sections = grid.Sections;
        var ranges = new (int First, int End)[sections.Length];
        int cursor = 0;
        for (int i = 0; i < sections.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            while (cursor < grid.BeatEstimates.Length && grid.BeatEstimates[cursor].Frame < sections[i].StartFrame) cursor++;
            int start = cursor;
            while (cursor < grid.BeatEstimates.Length && grid.BeatEstimates[cursor].Frame < sections[i].EndFrame) cursor++;
            ranges[i] = (start, cursor);
        }
        var added = new List<TrackBeatEstimate>();
        for (int i = 1; i < sections.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var left = sections[i - 1]; var right = sections[i];
            long gap = right.StartFrame - left.EndFrame;
            if (gap <= 0 || gap > MaximumGapSeconds * PlaybackFormat.SampleRate ||
                Math.Min(left.Confidence, right.Confidence) < .35f ||
                Math.Abs(left.Bpm - right.Bpm) > .025 * Math.Min(left.Bpm, right.Bpm)) continue;
            var l = ranges[i - 1]; var r = ranges[i];
            var leftBeats = grid.BeatEstimates.AsSpan(l.First, l.End - l.First);
            var rightBeats = grid.BeatEstimates.AsSpan(r.First, r.End - r.First);
            // Do not infer a clock from unconfirmed observations at the edges.
            if (!TryFit(leftBeats, true, out var a) || !TryFit(rightBeats, false, out var b)) continue;
            long first = leftBeats[^1].Frame, last = rightBeats[0].Frame;
            double period = (a.Period + b.Period) / 2;
            if (Math.Abs(a.Period - b.Period) > .01 * period) continue;
            double cycles = (last - first) / period;
            int steps = (int)Math.Round(cycles);
            if (steps < 2 || steps > 50 || Math.Abs(cycles - steps) > .12 ||
                Uncertainty(a, b, cycles) > .15) continue;
            double spacing = (last - first) / (double)steps;
            var pending = new List<TrackBeatEstimate>();
            int existing = l.End;
            bool compatible = true;
            for (int k = 1; k < steps; k++)
            {
                long frame = first + (long)Math.Round(k * spacing);
                if (frame < left.EndFrame || frame >= right.StartFrame) continue;
                double tolerance = .10 * spacing;
                if (existing < r.First && grid.BeatEstimates[existing].Frame < frame - tolerance)
                { compatible = false; break; }
                if (existing < r.First && Math.Abs(grid.BeatEstimates[existing].Frame - frame) <= tolerance)
                { existing++; continue; }
                // A predicted gap is not a confirmed beat and must never be
                // used for mixing. No assertion about acoustic activity is made.
                float confidence = Math.Min(left.Confidence, right.Confidence) * .35f;
                pending.Add(new(frame, confidence, 0, false, false, false));
            }
            if (!compatible || existing != r.First ||
                grid.BeatEstimates.Length + added.Count + pending.Count > 32768) continue;
            added.AddRange(pending);
        }
        if (added.Count == 0) return grid;
        // Both sequences are ordered and disjoint. Merge without moving
        // or overwriting any measured or previously predicted coordinate.
        var merged = new TrackBeatEstimate[grid.BeatEstimates.Length + added.Count];
        int x = 0, y = 0;
        for (int i = 0; i < merged.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            merged[i] = y == added.Count || x < grid.BeatEstimates.Length &&
                grid.BeatEstimates[x].Frame < added[y].Frame ? grid.BeatEstimates[x++] : added[y++];
        }
        var result = grid with
        {
            BeatEstimates = merged,
            PredictedBeatFrames = merged.Select(e => e.Frame).ToArray()
        };
        return RhythmAnalyzer.IsValid(result, totalFrames) ? result : grid;
    }
}
