using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

// Raw taps remain independent. Only local, supported spans are replaced.
internal sealed record AdaptiveTapMatch(long RawFrame, long OnsetFrame, float Accent)
{
    public Guid? PassId { get; init; }
    public DateTimeOffset PressedAtUtc { get; init; }
}
internal sealed record AdaptiveGridResult(int Version, long TotalFrames, TrackBeatGrid? OriginalGrid,
    TrackBeatGrid Grid, AdaptiveTapMatch[] Matches, TrackTempoSection[] AdaptedSections);

internal static class AdaptiveGridAnalyzer
{
    public const int Version = 3;
    private const int MaxTaps = 12;
    private const int Rate = PlaybackFormat.SampleRate;
    private const double Minute = 60d * Rate;

    public static AdaptiveGridResult? Analyze(TrackWaveform waveform, IReadOnlyList<ManualBeatTap> taps)
    {
        var original = waveform.Rhythm;
        if (taps.Count < 4 || original is null || waveform.TotalFrames <= 0) return null;
        // These persisted 10 ms onset candidates favor low/mid attacks. They
        // are not ground-truth kicks. Avoid snapping to the display waveform peaks.
        var events = original.OnsetDiagnostics.Where(x => x.Frame >= 0 && x.Frame < waveform.TotalFrames &&
            float.IsFinite(x.Accent) && x.Accent >= .20f).OrderBy(x => x.Frame).ToArray();
        if (events.Length < 4) return null;
        var regions = new List<(TrackTempoSection Section, long[] Beats, AdaptiveTapMatch[] Matches)>();
        foreach (var pass in ManualTapPasses.Split(taps))
        {
            var valid = pass.Where(t => t.Frame >= 0 && t.Frame < waveform.TotalFrames).ToArray();
            for (int from = 0; from + 4 <= valid.Length; )
            {
                int end = Math.Min(from + MaxTaps, valid.Length);
                var run = valid[from..end].ToList();
                if (Fit(run, events, waveform.TotalFrames) is { } region) Replace(region);
                if (end == valid.Length) break;
                from = end - 4;
            }
        }
        if (regions.Count == 0) return null;
        regions.Sort((a,b) => a.Section.StartFrame.CompareTo(b.Section.StartFrame));
        var sections = new List<TrackTempoSection>();
        var beats = new List<long>();
        var autoSections = original.HasBeatGrid ? original.Sections : [];
        if (original.HasBeatGrid && autoSections.Length == 0)
            autoSections = [new(0, waveform.TotalFrames, original.Bpm, original.Confidence, 0, original.BeatFrames.Length)];
        foreach (var section in autoSections)
        {
            long cursor = section.StartFrame;
            foreach (var region in regions)
            {
                if (region.Section.EndFrame <= cursor || region.Section.StartFrame >= section.EndFrame) continue;
                AddOriginal(cursor, Math.Min(section.EndFrame, region.Section.StartFrame), section);
                cursor = Math.Max(cursor, region.Section.EndFrame);
                if (cursor >= section.EndFrame) break;
            }
            AddOriginal(cursor, section.EndFrame, section);
        }
        foreach (var region in regions) { sections.Add(region.Section); beats.AddRange(region.Beats); }
        long[] sorted = beats.Distinct().Order().ToArray();
        sections.Sort((a,b) => a.StartFrame.CompareTo(b.StartFrame));
        if (sorted.Length < 4) return null;
        double bpm = regions.Select(x => x.Section.Bpm).Order().ElementAt(regions.Count / 2);
        var grid = new TrackBeatGrid(bpm, sorted[0], regions.Average(x => x.Section.Confidence), original.TransientFrames)
        {
            BeatFrames = sorted, Sections = sections.ToArray(), AnalysisStatus = "User-assisted local grid"
        };
        return new(Version, waveform.TotalFrames, original, grid,
            regions.SelectMany(x => x.Matches).ToArray(), regions.Select(x => x.Section).ToArray());

        void AddOriginal(long start, long end, TrackTempoSection section)
        {
            if (end <= start) return;
            int index = Array.BinarySearch(original.BeatFrames, start);
            if (index < 0) index = ~index;
            int before = beats.Count;
            while (index < original.BeatFrames.Length && original.BeatFrames[index] < end)
                beats.Add(original.BeatFrames[index++]);
            int retained = beats.Count - before;
            if (retained > 0) sections.Add(section with { StartFrame = start, EndFrame = end,
                MatchedBeats = Math.Min(section.MatchedBeats, retained) });
        }

        void Replace((TrackTempoSection Section, long[] Beats, AdaptiveTapMatch[] Matches) region)
        {
            // Replace only the overlap; a later pass never erases previously
            // corrected, non-overlapping portions of a track.
            var old = regions.ToArray();
            regions.Clear();
            foreach (var item in old)
            {
                if (item.Section.EndFrame <= region.Section.StartFrame ||
                    item.Section.StartFrame >= region.Section.EndFrame)
                {
                    regions.Add(item);
                    continue;
                }
                Keep(item, item.Section.StartFrame, region.Section.StartFrame);
                Keep(item, region.Section.EndFrame, item.Section.EndFrame);
            }
            regions.Add(region);
        }

        void Keep((TrackTempoSection Section, long[] Beats, AdaptiveTapMatch[] Matches) item, long start, long end)
        {
            if (end <= start) return;
            var retained = item.Beats.Where(b => b >= start && b < end).ToArray();
            if (retained.Length == 0) return;
            var matches = item.Matches.Where(m => m.OnsetFrame >= start && m.OnsetFrame < end).ToArray();
            regions.Add((item.Section with { StartFrame = start, EndFrame = end,
                OnsetCount = matches.Length, MatchedBeats = Math.Min(matches.Length, retained.Length) }, retained, matches));
        }
    }

    private readonly record struct Anchor(int Cycle, int Tap, int Event);
    private readonly record struct TapLattice(int Bpm, long Phase, double Cost);

    public static bool IsDisplayCompatible(int version) => version is 2 or Version;

    // A report may outlive its cached machine analysis. Equal duration alone
    // cannot establish that its local corrections still refer to the current
    // baseline. Check the rhythm inputs used by Analyze (not object identity),
    // since persisted reports and waveforms are deserialized independently.
    // This resolves a compatible snapshot; the caller decides whether it is
    // a diagnostic preview or an independently accepted working selection.
    public static TrackBeatGrid? GetDisplayGrid(TrackWaveform waveform, AdaptiveGridResult? result, bool enabled)
    {
        if (!enabled || result is null || result.TotalFrames != waveform.TotalFrames ||
            !IsDisplayCompatible(result.Version) ||
            waveform.Rhythm is not { } current || result.OriginalGrid is not { } baseline)
            return null;

        return ReferenceEquals(current, baseline) ||
            (current.Bpm == baseline.Bpm && current.FirstBeatFrame == baseline.FirstBeatFrame &&
             current.Confidence == baseline.Confidence &&
             baseline.BeatFrames is not null && current.BeatFrames.SequenceEqual(baseline.BeatFrames) &&
             baseline.TransientFrames is not null && current.TransientFrames.SequenceEqual(baseline.TransientFrames) &&
             baseline.Sections is not null && current.Sections.SequenceEqual(baseline.Sections) &&
             baseline.OnsetDiagnostics is not null && current.OnsetDiagnostics.SequenceEqual(baseline.OnsetDiagnostics))
            ? result.Grid : null;
    }

    private static (TrackTempoSection Section, long[] Beats, AdaptiveTapMatch[] Matches)? Fit(
        List<ManualBeatTap> taps, TrackOnsetDiagnostic[] events, long total)
    {
        var first = FitTapLattice(taps, 40, 240);
        var matched = MatchLattice(taps, events, total, first);
        if (matched is not null) return matched;

        // If the raw winner explains repeated presses as subdivisions, its
        // acoustic coverage can be too sparse. Test the adjacent metric level
        // only in this case, using the same acoustic acceptance rules.
        int slower = first.Bpm / 2, faster = first.Bpm * 2;
        if (slower >= 40)
            matched = MatchLattice(taps, events, total, FitNear(slower));
        if (matched is null && faster <= 240)
            matched = MatchLattice(taps, events, total, FitNear(faster));
        return matched;

        TapLattice FitNear(int bpm) =>
            FitTapLattice(taps, Math.Max(40, bpm - 5), Math.Min(240, bpm + 5));
    }

    private static (TrackTempoSection Section, long[] Beats, AdaptiveTapMatch[] Matches)? MatchLattice(
        List<ManualBeatTap> taps, TrackOnsetDiagnostic[] events, long total, TapLattice lattice)
    {
        // Assign each press to an absolute lattice. A stray or duplicate
        // press may drop out without renumbering all of the following beats.
        if (lattice.Cost / (taps.Count - 1) > .32) return null;
        double period = Minute / lattice.Bpm;
        long phaseFrame = lattice.Phase;
        Span<int> cycles = stackalloc int[MaxTaps];
        Span<double> radii = stackalloc double[MaxTaps];
        for (int i = 0; i < taps.Count; i++)
        {
            cycles[i] = (int)Math.Round((taps[i].Frame - phaseFrame) / period);
            radii[i] = Math.Min(Math.Clamp(taps[i].TimingToleranceMilliseconds, 30, 180) * (Rate / 1000d), period * .48);
        }

        Span<Anchor> best = stackalloc Anchor[MaxTaps];
        Span<Anchor> trial = stackalloc Anchor[MaxTaps];
        int bestCount = 0;
        double bestScore = double.NegativeInfinity;
        double phaseRadius = Math.Min(period * .23, .095 * Rate);
        for (int offset = -180; offset <= 180; offset += 10)
        {
            double phase = phaseFrame + offset * (Rate / 1000d);
            int count = 0;
            double score = 0, lastValue = 0;
            for (int i = 0; i < taps.Count; i++)
            {
                long raw = taps[i].Frame;
                double predicted = phase + cycles[i] * period;
                double lo = Math.Max(raw - radii[i], predicted - phaseRadius);
                double hi = Math.Min(raw + radii[i], predicted + phaseRadius);
                if (lo > hi) continue;
                int selected = -1;
                double value = 0;
                for (int j = FirstEventAtOrAfter(events, lo); j < events.Length && events[j].Frame <= hi; j++)
                {
                    var e = events[j];
                    double candidate = 1 + .25 * Math.Min(1, e.Accent) -
                        Math.Abs(e.Frame - predicted) / (.12 * Rate) -
                        .20 * Math.Abs(e.Frame - raw) / radii[i];
                    if (candidate > value) { selected = j; value = candidate; }
                }
                if (selected < 0) continue;
                // Phase windows for distinct cycles cannot overlap. Keep just
                // one tap/onset pair for each cycle, including duplicate taps.
                if (count != 0 && trial[count - 1].Cycle == cycles[i])
                {
                    if (value <= lastValue) continue;
                    score -= lastValue;
                    count--;
                }
                trial[count++] = new(cycles[i], i, selected);
                lastValue = value;
                score += value;
            }
            if (score <= bestScore) continue;
            bestScore = score;
            bestCount = count;
            trial[..count].CopyTo(best);
        }

        int minimumSupport = Math.Max(4, (int)Math.Ceiling(taps.Count * .65));
        if (bestCount < minimumSupport) return null;
        Span<double> slopes = stackalloc double[MaxTaps * (MaxTaps - 1) / 2];
        int slopeCount = 0;
        for (int i = 0; i < bestCount; i++)
            for (int j = i + 1; j < bestCount; j++)
                slopes[slopeCount++] = (events[best[j].Event].Frame - events[best[i].Event].Frame) /
                    (double)(best[j].Cycle - best[i].Cycle);
        double fitted = Median(slopes[..slopeCount]);
        if (fitted < Minute / 240 || fitted > Minute / 40 || Math.Abs(fitted / period - 1) > .12) return null;

        Span<double> phases = stackalloc double[MaxTaps];
        for (int i = 0; i < bestCount; i++) phases[i] = events[best[i].Event].Frame - best[i].Cycle * fitted;
        double origin = Median(phases[..bestCount]);
        int supported = 0;
        double residual = 0;
        const double fitRadius = .045 * Rate;
        foreach (var anchor in best[..bestCount])
        {
            double error = Math.Abs(events[anchor.Event].Frame - (origin + anchor.Cycle * fitted));
            if (error > fitRadius) continue;
            if (supported > 0 && anchor.Cycle - best[supported - 1].Cycle > 4) return null;
            residual += error;
            best[supported++] = anchor;
        }
        if (supported < minimumSupport) return null;
        int durationBeats = best[supported - 1].Cycle - best[0].Cycle + 1;
        if (3 * supported < 2 * durationBeats) return null;

        var beats = new List<long>();
        for (int i = best[0].Cycle; i <= best[supported - 1].Cycle; i++)
        {
            long frame = (long)Math.Round(origin + i * fitted);
            if (frame >= 0 && frame < total) beats.Add(frame);
        }
        if (beats.Count < 4) return null;
        long start = Math.Max(0, beats[0] - (long)(fitted * .45));
        long end = beats[^1] + Math.Min(total - beats[^1], (long)(fitted * .45) + 1);
        float confidence = (float)(.5 * supported / taps.Count * (1 - .5 * residual / (supported * fitRadius)));
        var section = new TrackTempoSection(start, end, Minute / fitted, confidence, supported, supported);
        var matches = new AdaptiveTapMatch[supported];
        for (int i = 0; i < matches.Length; i++)
        {
            var anchor = best[i];
            var tap = taps[anchor.Tap];
            var onset = events[anchor.Event];
            matches[i] = new(tap.Frame, onset.Frame, onset.Accent)
                { PassId = tap.PassId, PressedAtUtc = tap.PressedAtUtc };
        }
        return (section, beats.ToArray(), matches);
    }

    private static TapLattice FitTapLattice(List<ManualBeatTap> taps, int minBpm, int maxBpm)
    {
        const double rejectCost = .7;
        double bestCost = double.PositiveInfinity;
        int bestBpm = minBpm;
        long phase = 0;
        for (int bpm = minBpm; bpm <= maxBpm; bpm++)
        {
            double cyclesPerFrame = bpm / Minute;
            double radius = Math.Min(.27, .095 * Rate * cyclesPerFrame);
            foreach (var pivot in taps)
            {
                double value = rejectCost * taps.Count, lastLoss = 0;
                int last = int.MinValue;
                foreach (var tap in taps)
                {
                    double phaseCycles = (tap.Frame - pivot.Frame) * cyclesPerFrame;
                    int cycle = (int)Math.Round(phaseCycles);
                    double distance = phaseCycles - cycle;
                    if (Math.Abs(distance) > radius) continue;
                    double loss = 5 * distance * distance;
                    if (cycle == last)
                    {
                        if (loss < lastLoss) { value += loss - lastLoss; lastLoss = loss; }
                        continue;
                    }
                    if (last != int.MinValue) value += .08 * (cycle - last - 1);
                    value += loss - rejectCost;
                    lastLoss = loss;
                    last = cycle;
                }
                if (value >= bestCost) continue;
                bestCost = value;
                bestBpm = bpm;
                phase = pivot.Frame;
            }
        }
        return new(bestBpm, phase, bestCost);
    }

    private static int FirstEventAtOrAfter(TrackOnsetDiagnostic[] events, double frame)
    {
        int lo = 0, hi = events.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (events[mid].Frame < frame) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static double Median(Span<double> values)
    {
        values.Sort();
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) * .5;
    }
}

