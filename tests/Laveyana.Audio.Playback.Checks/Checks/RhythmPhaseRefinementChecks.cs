using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckRhythmPhaseRefinement()
    {
        const int hop = RhythmPhaseRefinement.Hop;
        const int radius = RhythmPhaseRefinement.Radius;
        const int states = RhythmPhaseRefinement.StateCount;
        const double penalty = RhythmPhaseRefinement.StepPenalty;
        Span<double> previous = stackalloc double[states];
        Span<double> actual = stackalloc double[states];
        Span<byte> source = stackalloc byte[states];
        var random = new Random(23069);
        for (int trial = 0; trial < 128; trial++)
        {
            for (int i = 0; i < previous.Length; i++)
                previous[i] = random.Next(4) == 0 ? double.NegativeInfinity : random.NextDouble();
            RhythmPhaseRefinement.MaxTransitions(previous, actual, source);
            for (int i = 0; i < actual.Length; i++)
            {
                double expected = double.NegativeInfinity;
                for (int j = 0; j < previous.Length; j++)
                    expected = Math.Max(expected, previous[j] - penalty * Math.Abs(i - j));
                Require(actual[i] == expected && actual[i] == previous[source[i]] - penalty * Math.Abs(i - source[i]),
                    "Phase distance transform did not reproduce the dense transition.");
            }
        }
        previous.Fill(double.NegativeInfinity);
        previous[radius - 1] = previous[radius + 1] = 0;
        RhythmPhaseRefinement.MaxTransitions(previous, actual, source);
        Require(source[radius] == radius - 1, "An exact phase tie did not prefer the earlier state.");

        int ticks = 1200;
        long[] beats = Enumerable.Range(0, 20).Select(i => (long)(30 + 50 * i) * hop + 37).ToArray();
        var raw = new RhythmSpectrumFrame[ticks];
        var signal = new float[ticks];
        foreach (long beat in beats) signal[beat / hop + 3] = 1;
        for (int i = 0; i < ticks; i++)
        {
            float value = signal[i];
            raw[i] = new RhythmSpectrumFrame(i * (long)hop, value, value, value, value, value);
        }
        var broadband = RhythmPhaseRefinement.BuildBroadbandSignal(raw);
        long[] corrected = RhythmPhaseRefinement.Refine(beats, broadband, ticks * (long)hop);
        Require(corrected.SequenceEqual(beats.Select(beat => beat + 3 * hop)),
            "A grid offset by 30 ms was not aligned without rounding the original frame coordinate.");

        long[] crowded = [0, hop, 2 * hop + 1, 6 * hop, ticks * (long)hop - 1];
        corrected = RhythmPhaseRefinement.Refine(crowded, broadband, ticks * (long)hop);
        Require(corrected.Length == crowded.Length && corrected[0] >= 0 && corrected[^1] < ticks * (long)hop &&
            corrected.Zip(corrected.Skip(1)).All(pair => pair.First < pair.Second) &&
            corrected.Zip(crowded).All(pair => Math.Abs(pair.First - pair.Second) <= radius * hop),
            "The local phase correction reordered, removed, or moved beats outside the track.");
        Require(RhythmPhaseRefinement.Refine(beats, new float[ticks], ticks * (long)hop).SequenceEqual(beats),
            "Silence shifted an otherwise valid grid.");
        Console.WriteLine("OK: local phase distance transform, clock, and beat continuity.");
    }
}
