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
        Console.WriteLine("OK: local user-assisted rhythm grid, missed beats, and immutable automatic baseline.");
    }
}
