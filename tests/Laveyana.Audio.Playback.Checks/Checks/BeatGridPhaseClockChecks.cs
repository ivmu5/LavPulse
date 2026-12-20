using Laveyana.Audio.Analysis.Rhythm;

using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckBeatGridPhaseClock()
    {
        CheckIntegratedTempoTrajectory();
        const double bpm = 174.37;
        double period = 60d * PlaybackFormat.SampleRate / bpm;
        long Frame(int i) => 12000 + (long)Math.Round(i * period);
        TrackBeatEstimate[] Make(int start, int count, double shift = 0) =>
            Enumerable.Range(start, count).Select(i =>
                new TrackBeatEstimate(Frame(i) + (long)Math.Round(shift), .9f, 0, true, false, true)).ToArray();
        var left = Make(0, 32);
        var right = Make(64, 32);
        var shifted = Make(64, 32, period / 2);
        double nominal = 60d * PlaybackFormat.SampleRate / 176;
        Require(RhythmPhaseClock.TryFit(left, true, out var clock) &&
            Math.Abs(clock.Period - period) < 1 &&
            RhythmPhaseClock.TransitionCost(left, right, nominal) < .001 &&
            RhythmPhaseClock.TransitionCost(left, shifted, nominal) > .08,
            "Measured endpoint clock preferred a false half-beat phase after a fractional-tempo break.");

        long total = Frame(96);
        TrackBeatGrid Grid(TrackBeatEstimate[] end, TrackBeatEstimate[]? existing = null)
        {
            var estimates = left.Concat(existing ?? []).Concat(end).OrderBy(e => e.Frame).ToArray();
            return new TrackBeatGrid(bpm, left[0].Frame, .9f, [])
            {
                BeatFrames = estimates.Where(e => e.Confirmed).Select(e => e.Frame).ToArray(),
                BeatEstimates = estimates,
                PredictedBeatFrames = estimates.Select(e => e.Frame).ToArray(),
                Sections =
                [
                    new(0, Frame(31) + (long)(period / 2), bpm, .9f, 32, 32),
                    new(end[0].Frame - (long)(period / 2), total, bpm, .9f, 32, 32)
                ]
            };
        }
        var original = Grid(right);
        var result = RhythmPhaseClock.PredictGaps(original, total, default);
        Require(RhythmAnalyzer.IsValid(result, total) &&
            result.BeatFrames.SequenceEqual(original.BeatFrames) &&
            result.Sections.SequenceEqual(original.Sections) &&
            result.BeatEstimates.Count(e => !e.Confirmed) == 32 &&
            result.BeatEstimates.Where(e => !e.Confirmed).All(e => !e.MatchedOnset && e.Confidence < .4f) &&
            result.PredictedBeatFrames.Zip(Enumerable.Range(0, 96).Select(Frame))
                .All(pair => Math.Abs(pair.First - pair.Second) <= 1) &&
            result.BpmAt(Frame(48)) == 0,
            "A stable break did not retain an exact unconfirmed grid or created mixing beats.");
        var known = new TrackBeatEstimate(Frame(48) + 10, .1f, 0, false, true, false);
        var partial = RhythmPhaseClock.PredictGaps(Grid(right, [known]), total, default);
        Require(partial.BeatEstimates.Contains(known) && partial.PredictedBeatFrames.Length == 96 &&
            partial.BeatEstimates.Count(e => !e.Confirmed) == 32,
            "Gap prediction overwrote an existing compatible estimate.");
        var conflict = Grid(right, [known with { Frame = Frame(48) + (long)(period / 2) }]);
        Require(ReferenceEquals(RhythmPhaseClock.PredictGaps(conflict, total, default), conflict),
            "Gap prediction ignored a contradictory existing phase.");
        var reset = Grid(shifted);
        Require(ReferenceEquals(RhythmPhaseClock.PredictGaps(reset, total, default), reset),
            "An actual phase reset was replaced by speculative predictions.");
        var ramp = left.Select((e, i) => e with { Frame = e.Frame + 50L * i * i }).ToArray();
        Require(!RhythmPhaseClock.TryFit(ramp, true, out _),
            "A changing tempo was treated as a stable extrapolation clock.");
        var noSupport = left.Select(e => e with { MatchedOnset = false }).ToArray();
        Require(!RhythmPhaseClock.TryFit(noSupport, true, out _),
            "Predicted-only rhythm was accepted as an independent clock.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            RhythmPhaseClock.PredictGaps(original, total, cancelled.Token);
            throw new InvalidOperationException("Phase prediction ignored cancellation.");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("OK: fractional phase clock, bounded unconfirmed gap predictions and reset preservation.");
    }

    private static void CheckIntegratedTempoTrajectory()
    {
        const double rate = 100;
        const int stride = 200;
        double Spacing(double position, double[] bpm, int first = 0, int end = 2) =>
            RhythmAnalyzer.NextBeatSpacing(position, bpm, stride, first, end, rate);

        Require(Math.Abs(Spacing(175, [120, 120]) - 50) < 1e-10 &&
            Math.Abs(Spacing(-25, [120, 120]) - 50) < 1e-10 &&
            Math.Abs(Spacing(500, [120, 120]) - 50) < 1e-10,
            "Integrating constant tempo changed the fixed lattice.");

        double ascending = Spacing(0, [100, 140]);
        Require(ascending < 60 && Math.Abs(100 * ascending + .1 * ascending * ascending - 6000) < 1e-8,
            "Accelerando did not advance by exactly one integrated beat.");
        double descending = Spacing(0, [140, 100]);
        Require(descending > 6000d / 140 &&
            Math.Abs(140 * descending - .1 * descending * descending - 6000) < 1e-8,
            "Ritardando did not advance by exactly one integrated beat.");

        // From hop 180 to 200 the tempo grows from 136 to 140.
        // After the boundary the next window continues at a new slope.
        double across = Spacing(180, [100, 140, 180], end: 3);
        double tail = across - 20;
        Require(tail > 0 && Math.Abs(2760 + 140 * tail + .1 * tail * tail - 6000) < 1e-8,
            "Beat integration did not carry the remaining phase into the next window.");
        double past = Spacing(180, [100, 140]);
        Require(Math.Abs(past - (20 + 3240d / 140)) < 1e-8,
            "Beat integration extrapolated a slope outside the available tempo trajectory.");
        Require(Math.Abs(Spacing(20, [90, 150, 210], first: 1, end: 2) - 40) < 1e-10,
            "A single-window tempo was not held constant.");
        Console.WriteLine("OK: exact integrated tempo trajectory, window boundaries and constant-tempo equivalence.");
    }
}
