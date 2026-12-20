using Laveyana.Audio.Analysis.Rhythm;

namespace Laveyana.Audio.Playback;

/// <summary>
/// A bounded second opinion on an already confirmed grid. An octave is
/// ambiguous by nature: only promote a stable section if both parities carry
/// sustained low/mid attack evidence, in excess of the intervening subdivisions.
/// No genre, metadata, manual taps, diagnostic export or reference grids are used.
/// </summary>
internal static class RhythmGridRefinement
{
    internal const int Version = 1;
    private const int MinimumIntervals = 12, MaximumBeats = 32768, MaximumScaleSamples = 32768;
    private const double HitThreshold = 1.15;

    internal static TrackBeatGrid Refine(TrackBeatGrid grid, IReadOnlyList<RhythmEnergy> energy,
        int hop, long totalFrames, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!grid.HasBeatGrid || grid.Sections.Length == 0 || grid.BeatFrames.Length < 8 ||
            hop <= 0 || energy.Count < 2)
            return grid;

        var sections = (TrackTempoSection[])grid.Sections.Clone();
        var beats = grid.BeatFrames;
        var ranges = new (int First, int End)[sections.Length];
        bool[]?[] midpoints = new bool[sections.Length][];
        var measured = new double[sections.Length];
        var estimates = grid.BeatEstimates;
        bool canInsert = estimates.Length > 0 && estimates.Length == grid.PredictedBeatFrames.Length &&
            hop <= PlaybackFormat.SampleRate / 50;
        int cursor = 0;
        for (int s = 0; s < sections.Length; s++)
        {
            token.ThrowIfCancellationRequested();
            var section = sections[s];
            while (cursor < beats.Length && beats[cursor] < section.StartFrame) cursor++;
            int first = cursor;
            while (cursor < beats.Length && beats[cursor] < section.EndFrame) cursor++;
            ranges[s] = (first, cursor);
            measured[s] = section.Bpm;
            var local = beats.AsSpan(first, cursor - first);
            if (!TryStableTempo(local, section.Bpm, out double bpm)) continue;
            measured[s] = bpm;

            // Avoid promoting common fast subdivisions near the upper tempo
            // search boundary; this stage is not a general 240 BPM detector.
            if (!canInsert || local.Length - 1 < MinimumIntervals || bpm * 2 > 220 ||
                section.Bpm * 2 > 222)
                continue;
            int startEstimate = Array.BinarySearch(grid.PredictedBeatFrames, local[0]);
            int endEstimate = Array.BinarySearch(grid.PredictedBeatFrames, local[^1]);
            // Never replace an existing uncertain prediction or bridge a gap.
            if (startEstimate < 0 || endEstimate - startEstimate != local.Length - 1)
                continue;
            bool complete = true;
            for (int i = 0; i < local.Length; i++)
            {
                var estimate = estimates[startEstimate + i];
                if (estimate.Frame != local[i] || !estimate.Confirmed || estimate.EnergyBreak)
                { complete = false; break; }
            }
            if (!complete) continue;
            midpoints[s] = MidpointEvidence(local, energy, hop, section, token);
        }

        // If adjacent sections originally agree on the same tempo, a weak
        // phase lane after a break must not create an artificial octave change.
        // Leave that family unchanged until both sides are independently supported.
        for (int first = 0; first < sections.Length;)
        {
            token.ThrowIfCancellationRequested();
            int end = first + 1;
            while (end < sections.Length &&
                Math.Abs(sections[end].Bpm / sections[first].Bpm - 1) <= .03) end++;
            bool all = true;
            for (int s = first; s < end; s++) all &= midpoints[s] is not null;
            if (!all) for (int s = first; s < end; s++) midpoints[s] = null;
            first = end;
        }

        int additional = midpoints.Sum(p => p?.Length ?? 0);
        if (additional > MaximumBeats - beats.Length ||
            additional > MaximumBeats - grid.PredictedBeatFrames.Length)
        {
            Array.Clear(midpoints);
            additional = 0;
        }
        var inserted = new List<TrackBeatEstimate>(additional);
        bool changed = false;
        int promoted = 0;
        for (int s = 0; s < sections.Length; s++)
        {
            token.ThrowIfCancellationRequested();
            var section = sections[s];
            double bpm = measured[s];
            if (midpoints[s] is { } supported)
            {
                var (first, end) = ranges[s];
                int estimateStart = Array.BinarySearch(grid.PredictedBeatFrames, beats[first]);
                int matched = 0;
                for (int i = first; i + 1 < end; i++)
                {
                    bool hit = supported[i - first];
                    if (hit) matched++;
                    int k = estimateStart + i - first;
                    long frame = beats[i] + (beats[i + 1] - beats[i]) / 2;
                    float confidence = Math.Min(estimates[k].Confidence, estimates[k + 1].Confidence) *
                        (hit ? .85f : .65f);
                    inserted.Add(new(frame, confidence, 0, hit, false, true));
                }
                bpm *= 2;
                section = section with
                {
                    MatchedBeats = section.MatchedBeats + matched,
                    SubdivisionFactor = Math.Max(1, section.SubdivisionFactor / 2)
                };
                promoted++;
            }
            changed |= Math.Abs(bpm - section.Bpm) > 1e-9;
            sections[s] = section with { Bpm = bpm };
        }
        if (!changed && inserted.Count == 0) return grid;

        // Recompute the public representative tempo from the actual sections,
        // never from the quantized search bins or across a breakdown.
        long covered = sections.Sum(s => s.EndFrame - s.StartFrame);
        long cumulative = 0;
        double representative = sections[0].Bpm;
        foreach (var section in sections.OrderBy(s => s.Bpm))
        {
            cumulative += section.EndFrame - section.StartFrame;
            representative = section.Bpm;
            if (cumulative >= covered / 2d) break;
        }

        var refined = grid with { Bpm = representative, Sections = sections };
        if (inserted.Count > 0)
        {
            // The input and additions are each ordered and disjoint. Merge
            // once; existing confirmed and unconfirmed evidence is unchanged.
            var merged = new TrackBeatEstimate[estimates.Length + inserted.Count];
            int a = 0, b = 0;
            for (int i = 0; i < merged.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                merged[i] = b == inserted.Count ||
                    a < estimates.Length && estimates[a].Frame < inserted[b].Frame
                    ? estimates[a++] : inserted[b++];
            }
            var confirmed = merged.Where(e => e.Confirmed).Select(e => e.Frame).ToArray();
            refined = refined with
            {
                FirstBeatFrame = confirmed[0],
                BeatFrames = confirmed,
                BeatEstimates = merged,
                PredictedBeatFrames = merged.Select(e => e.Frame).ToArray(),
                AnalysisStatus = grid.AnalysisStatus + $"; уточнён метрический уровень: {promoted}"
            };
        }
        // Keep the original result on invariant failure. Never publish an
        // invalid grid to the mixer/cache.
        return RhythmAnalyzer.IsValid(refined, totalFrames) ? refined : grid;
    }

    private static bool TryStableTempo(ReadOnlySpan<long> beats, double nominal, out double bpm)
    {
        bpm = nominal;
        if (beats.Length < 8) return false;
        var intervals = new double[beats.Length - 1];
        for (int i = 0; i < intervals.Length; i++)
            intervals[i] = beats[i + 1] - beats[i];
        int half = intervals.Length / 2;
        double early = Median(intervals[..half]), late = Median(intervals[half..]);
        if (early <= 0 || late <= 0 || Math.Abs(early / late - 1) > .03) return false;
        double period = Median(intervals);
        if (period <= 0 || intervals.Any(d => Math.Abs(d - period) > .20 * period) ||
            intervals.Count(d => Math.Abs(d - period) <= .08 * period) < .90 * intervals.Length)
            return false;
        double actual = 60d * PlaybackFormat.SampleRate * intervals.Length / (beats[^1] - beats[0]);
        if (!double.IsFinite(actual) || actual < 40 || actual > 240 ||
            Math.Abs(actual / nominal - 1) > .03) return false;
        bpm = actual;
        return true;
    }

    private static bool[]? MidpointEvidence(ReadOnlySpan<long> beats,
        IReadOnlyList<RhythmEnergy> energy, int hop, TrackTempoSection section, CancellationToken token)
    {
        int start = (int)Math.Clamp(section.StartFrame / hop, 0, energy.Count - 1);
        int end = (int)Math.Clamp(section.EndFrame / hop, start, energy.Count);
        int length = end - start;
        if (length < 16) return null;
        int n = Math.Min(length, MaximumScaleSamples);
        var low = new double[n];
        var mid = new double[n];
        for (int i = 0; i < n; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            int index = start + (int)((long)i * length / n);
            (low[i], mid[i]) = Flux(energy, index);
        }
        double lowScale = Scale(low), midScale = Scale(mid);
        if (Math.Max(lowScale, midScale) <= 1e-8) return null;
        int radius = Math.Max(1, (int)Math.Round(.03 * PlaybackFormat.SampleRate / hop));
        double Peak(double frame)
        {
            int center = (int)Math.Round(frame / hop);
            double best = 0;
            for (int i = Math.Max(start, center - radius); i < Math.Min(end, center + radius + 1); i++)
            {
                var (l, m) = Flux(energy, i);
                best = Math.Max(best, Math.Max(l / (lowScale + 1e-8), m / (midScale + 1e-8)));
            }
            return best;
        }

        int count = beats.Length - 1, half = count / 2;
        var supported = new bool[count];
        var values = new double[count];
        int baseHits = 0, firstQuarter = 0, lastQuarter = 0, firstHalf = 0, secondHalf = 0;
        for (int i = 0; i < count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            long a = beats[i], interval = beats[i + 1] - a;
            if (Peak(a) >= HitThreshold) baseHits++;
            if (Peak(a + .25 * interval) >= HitThreshold) firstQuarter++;
            if (Peak(a + .75 * interval) >= HitThreshold) lastQuarter++;
            values[i] = Peak(a + .50 * interval);
            supported[i] = values[i] >= HitThreshold;
            if (supported[i]) { if (i < half) firstHalf++; else secondHalf++; }
        }
        int hits = firstHalf + secondHalf;
        // Repeated low/mid attacks on both parities, not a regular hi-hat
        // subdivision or a single local flourish. Both halves must contribute.
        return baseHits >= .55 * count && hits >= .55 * count &&
            hits >= .5 * (firstQuarter + lastQuarter) + .20 * count &&
            firstHalf >= .40 * half && secondHalf >= .40 * (count - half) &&
            Median(values) >= 1.3 ? supported : null;
    }

    private static (double Low, double Mid) Flux(IReadOnlyList<RhythmEnergy> energy, int index)
    {
        if (index <= 0) return (0, 0);
        var a = energy[index - 1]; var b = energy[index];
        return (Math.Max(0, Math.Sqrt(Math.Max(0, b.Low)) - Math.Sqrt(Math.Max(0, a.Low))),
            Math.Max(0, Math.Sqrt(Math.Max(0, b.Mid)) - Math.Sqrt(Math.Max(0, a.Mid))));
    }

    private static double Scale(double[] values)
    {
        Array.Sort(values);
        double q = .95 * (values.Length - 1);
        int i = (int)q;
        double p95 = values[i] + (values[Math.Min(i + 1, values.Length - 1)] - values[i]) * (q - i);
        return Math.Max(p95, .15 * values[^1]);
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
    }
}
