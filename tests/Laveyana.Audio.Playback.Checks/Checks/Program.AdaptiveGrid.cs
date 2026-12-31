using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

internal static partial class Program
{
    private static void CheckAdaptiveGrid()
    {
        const int period = 24000;
        long[] actual = Enumerable.Range(1, 12).Select(i => (long)i * period).ToArray();
        long[] wrong = actual.Select(x => x + 4800).ToArray();
        var original = new TrackBeatGrid(120, wrong[0], .9f, actual)
        {
            BeatFrames = wrong,
            Sections = [new(0, 400000, 120, .9f, 12, 12)],
            OnsetDiagnostics = actual.Select(x => new TrackOnsetDiagnostic(x, .9f, .9f)).ToArray()
        };
        var waveform = new TrackWaveform([], 400000, 1920) { Rhythm = original };
        var start = DateTimeOffset.UtcNow;
        var taps = actual.Take(9).Where((_, i) => i != 4).Select((x,i) =>
            new ManualBeatTap(x + 2400 + (i % 2 == 0 ? 480 : -480), start.AddMilliseconds(i * 500))).ToArray();
        var result = AdaptiveGridAnalyzer.Analyze(waveform, taps);
        Require(result is not null && result.Matches.Length >= 7, "Adaptive grid did not find consistent acoustic anchors.");
        Require(actual.Take(9).All(x => result!.Grid.BeatFrames.Contains(x)), "Adaptive grid did not recover the missed beat or correct phase.");
        Require(result!.Grid.BeatFrames.Contains(wrong[^1]) && original.BeatFrames.SequenceEqual(wrong),
            "Adaptive grid changed the automatic data outside the observed region.");
        // A stored preview can be restored from an equivalent, separately
        // materialized baseline, but not after same-duration machine reanalysis.
        var restoredBaseline = original with
        {
            BeatFrames = [.. original.BeatFrames], TransientFrames = [.. original.TransientFrames],
            OnsetDiagnostics = [.. original.OnsetDiagnostics], Sections = original.Sections.Select(x => x with { }).ToArray()
        };
        Require(ReferenceEquals(AdaptiveGridAnalyzer.GetDisplayGrid(waveform with { Rhythm = restoredBaseline },
            result, true), result.Grid), "Equivalent stored baseline failed to restore the preview.");
        var movedBeat = restoredBaseline with { BeatFrames = wrong.Select(x => x + 120).ToArray() };
        var changedOnsets = restoredBaseline with { OnsetDiagnostics = actual.Select(x => new TrackOnsetDiagnostic(x, .9f, .8f)).ToArray() };
        var changedSections = restoredBaseline with { Sections = [new(0, 400000, 110, .9f, 12, 12)] };
        foreach (var changed in new[] { movedBeat, changedOnsets, changedSections })
            Require(AdaptiveGridAnalyzer.GetDisplayGrid(waveform with { Rhythm = changed }, result, true) is null,
                "Same-duration changed rhythm evidence must invalidate an old proposal.");
        Require(AdaptiveGridAnalyzer.GetDisplayGrid(waveform, result, false) is null &&
            AdaptiveGridAnalyzer.GetDisplayGrid(waveform with { Rhythm = null }, result, true) is null &&
            AdaptiveGridAnalyzer.GetDisplayGrid(waveform with { TotalFrames = waveform.TotalFrames + 1 }, result, true) is null &&
            AdaptiveGridAnalyzer.GetDisplayGrid(waveform, result with { Version = int.MaxValue }, true) is null &&
            AdaptiveGridAnalyzer.GetDisplayGrid(waveform, result with { OriginalGrid = null }, true) is null &&
            ReferenceEquals(AdaptiveGridAnalyzer.GetDisplayGrid(waveform, result with { Version = 2 }, true), result.Grid),
            "Display selection ignored preference, source timeline, or version compatibility.");
        Require(AdaptiveGridAnalyzer.Analyze(waveform, taps.Take(3).ToArray()) is null, "Insufficient taps must not change the grid.");
        Require(AdaptiveGridAnalyzer.Analyze(waveform with { Rhythm = original with { OnsetDiagnostics = [] } }, taps) is null,
            "No acoustic evidence must not produce an adapted grid.");
        var firstPass = Guid.NewGuid();
        var secondPass = Guid.NewGuid();
        var earlier = taps.Select(t => t with { PassId = firstPass }).ToArray();
        // Repeat just part of the prior region, even with wall-clock rollback.
        var later = actual.Skip(2).Take(4).Select((x, i) =>
            new ManualBeatTap(x + 960, start.AddSeconds(-60 + i)) { PassId = secondPass }).ToArray();
        ManualBeatTap[] history = [.. earlier, .. later];
        var effective = ManualTapPasses.Effective(history);
        Require(ManualTapPasses.Split(history).Count() == 2 &&
            effective.Count(t => t.PassId == secondPass) == 4 &&
            effective.All(t => t.PassId == secondPass || t.Frame < later[0].Frame - 8640 ||
                t.Frame > later[^1].Frame + 8640) && history.Length == earlier.Length + later.Length,
            "Overlapping rhythm passes were mixed or raw history was lost.");
        var revised = AdaptiveGridAnalyzer.Analyze(waveform, history);
        Require(revised is not null && revised.Matches.Any(m => m.PassId == secondPass) &&
            revised.Grid.BeatFrames.Contains(actual[0]) && revised.Grid.BeatFrames.Contains(actual[8]),
            "Local replacement lost untouched corrected beats.");
        CheckAdaptiveTapOutliers();
        Console.WriteLine("OK: local user-assisted grid, missed beats, immutable baseline and independent capture passes.");
    }

    private static void CheckAdaptiveTapOutliers()
    {
        foreach (int period in new[] { 16000, 24000, 32000 })
        {
            long[] truth = Enumerable.Range(1, 10).Select(i => 96000L + i * period).ToArray();
            var baseline = new TrackBeatGrid(60d * PlaybackFormat.SampleRate / period, truth[0] + 4000, .75f, [])
            {
                BeatFrames = truth.Select(frame => frame + 4000).ToArray(),
                OnsetDiagnostics = truth.Select(frame => new TrackOnsetDiagnostic(frame, .95f, .9f)).ToArray()
            };
            var track = new TrackWaveform([], 96000 + period * 12, 1920) { Rhythm = baseline };
            long[] extra = [truth[2] + period / 3, truth[6] + period / 2];
            var taps = truth.Where((_, i) => i != 5).Select((frame, i) => frame + 2700 + (i % 2 == 0 ? 360 : -360))
                .Concat(extra.Select(frame => frame + 2700)).Order()
                .Select((frame, i) => new ManualBeatTap(frame, DateTimeOffset.UnixEpoch.AddMilliseconds(i * 300))).ToArray();

            var adapted = AdaptiveGridAnalyzer.Analyze(track, taps);
            Require(adapted is not null && truth.All(frame => adapted.Grid.BeatFrames.Contains(frame)),
                $"Repeated/stray presses corrupted the entire local phase at period {period}.");
            Require(adapted!.Matches.Length == 9 && adapted.Matches.All(hit => !extra.Contains(hit.RawFrame - 2700)),
                "Only independent acoustic beats should support the fitted lattice.");
        }
    }
}
