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
    public const int Version = 2;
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
                int end = Math.Min(from + 12, valid.Length);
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
        double bpm = regions.Select(x => x.Section.Bpm).Order().ElementAt(regions.Count / 2);
        var grid = new TrackBeatGrid(bpm, sorted[0], .5f, original.TransientFrames)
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
            if (beats.Count > before) sections.Add(section with { StartFrame = start, EndFrame = end });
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
                OnsetCount = matches.Length, MatchedBeats = matches.Length }, retained, matches));
        }
    }

    private static (TrackTempoSection Section, long[] Beats, AdaptiveTapMatch[] Matches)? Fit(
        List<ManualBeatTap> taps, TrackOnsetDiagnostic[] events, long total)
    {
        // Prefer one tap per beat, allowing up to three missing taps. Search
        // tempo first, then refine using acoustically matched anchors.
        double period = 0, best = double.PositiveInfinity;
        for (int bpm = 40; bpm <= 240; bpm++)
        {
            double p = Minute / bpm, cost = 0;
            for (int i = 1; i < taps.Count; i++)
            {
                double cycles = (taps[i].Frame - taps[i-1].Frame) / p;
                int n = Math.Clamp((int)Math.Round(cycles), 1, 4);
                cost += Math.Min(1, Math.Pow(cycles - n, 2) * 5) + .08 * (n - 1);
            }
            if (cost < best) { best = cost; period = p; }
        }
        if (period <= 0 || best / (taps.Count - 1) > .32) return null;
        var indices = new int[taps.Count];
        for (int i = 1; i < taps.Count; i++)
            indices[i] = indices[i-1] + Math.Clamp((int)Math.Round((taps[i].Frame - taps[i-1].Frame) / period), 1, 4);
        // Test a small set of common phase shifts. Select a sequence rather
        // than snapping independently to the loudest nearby bass event.
        var bestMatches = new List<(int Index, AdaptiveTapMatch Match)>();
        double bestScore = double.NegativeInfinity;
        for (int offset = -180; offset <= 180; offset += 10)
        {
            double phase = taps[0].Frame + offset * (Rate / 1000d);
            var matches = new List<(int Index, AdaptiveTapMatch Match)>();
            double score = 0;
            long last = -1;
            for (int i = 0; i < taps.Count; i++)
            {
                long raw = taps[i].Frame;
                double radius = Math.Min(Math.Clamp(taps[i].TimingToleranceMilliseconds, 30, 180) * (Rate / 1000d), period * .48);
                double predicted = phase + indices[i] * period;
                int lo = 0, hi = events.Length;
                while (lo < hi) { int mid = lo + (hi - lo) / 2; if (events[mid].Frame < raw - radius) lo = mid + 1; else hi = mid; }
                int selected = -1;
                double value = 0;
                for (int j = lo; j < events.Length && events[j].Frame <= raw + radius; j++)
                {
                    var e = events[j];
                    if (e.Frame <= last || Math.Abs(e.Frame - predicted) > Math.Min(period * .23, .095 * Rate)) continue;
                    double candidate = 1 + .25 * Math.Min(1, e.Accent) -
                        Math.Abs(e.Frame - predicted) / (.12 * Rate) -
                        .20 * Math.Abs(e.Frame - raw) / radius;
                    if (candidate > value) { selected = j; value = candidate; }
                }
                if (selected < 0) continue;
                var hit = events[selected];
                last = hit.Frame;
                matches.Add((indices[i], new(raw, hit.Frame, hit.Accent)
                { PassId = taps[i].PassId, PressedAtUtc = taps[i].PressedAtUtc }));
                score += value;
            }
            if (score > bestScore) { bestScore = score; bestMatches = matches; }
        }
        if (bestMatches.Count < Math.Max(4, (int)Math.Ceiling(taps.Count * .65))) return null;
        var slopes = new List<double>();
        for (int i = 0; i < bestMatches.Count; i++)
            for (int j = i + 1; j < bestMatches.Count; j++)
                slopes.Add((bestMatches[j].Match.OnsetFrame - bestMatches[i].Match.OnsetFrame) /
                    (double)(bestMatches[j].Index - bestMatches[i].Index));
        slopes.Sort();
        double fitted = slopes[slopes.Count / 2];
        if (fitted < Minute / 240 || fitted > Minute / 40 || Math.Abs(fitted / period - 1) > .12) return null;
        var phases = bestMatches.Select(x => x.Match.OnsetFrame - x.Index * fitted).Order().ToArray();
        double origin = phases[phases.Length / 2];
        var supported = bestMatches.Where(x => Math.Abs(x.Match.OnsetFrame - (origin + x.Index * fitted)) <= .045 * Rate).ToArray();
        if (supported.Length < Math.Max(4, (int)Math.Ceiling(taps.Count * .65))) return null;
        var beats = new List<long>();
        for (int i = supported[0].Index; i <= supported[^1].Index; i++)
        {
            long frame = (long)Math.Round(origin + i * fitted);
            if (frame >= 0 && frame < total) beats.Add(frame);
        }
        if (beats.Count < 4) return null;
        long start = Math.Max(0, beats[0] - (long)(fitted * .45));
        long end = Math.Min(total, beats[^1] + (long)(fitted * .45) + 1);
        var section = new TrackTempoSection(start, end, Minute / fitted, .5f, supported.Length, supported.Length);
        return (section, beats.ToArray(), supported.Select(x => x.Match).ToArray());
    }
}
