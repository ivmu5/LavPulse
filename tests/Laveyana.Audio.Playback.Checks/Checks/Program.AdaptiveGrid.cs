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
        Console.WriteLine("OK: local user-assisted grid, missed beats, immutable baseline and independent capture passes.");
    }
}
