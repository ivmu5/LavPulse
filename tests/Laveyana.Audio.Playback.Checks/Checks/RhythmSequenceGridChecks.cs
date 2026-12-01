internal static partial class Program
{
    private static void CheckRhythmSequenceGrid()
    {
        const int hop = 480;
        var activation = new float[1200];
        for (int i = 11; i < activation.Length; i += 50) activation[i] = .9f;
        long[] guide = Enumerable.Range(0, 24).Select(i => (long)(22 + 50 * i) * hop).ToArray();
        long[] actual = RhythmSequenceGrid.Decode(activation, guide, activation.Length * hop);
        Require(actual.Length == guide.Length && actual.Select((beat, i) => Math.Abs(beat - (11 + i * 50) * hop))
            .Max() < hop, "The native sequence decoder lost a stable phase or beat.");
        Require(RhythmSequenceGrid.Decode(new float[activation.Length], guide, activation.Length * hop).Length == 0,
            "A silent observation generated a beat grid.");
        Require(RhythmSequenceGrid.Decode([.9f], [0], hop).Length == 0,
            "A single observation generated a beat grid.");
        Require(RhythmSequenceGrid.Decode(activation, guide.AsSpan(0, 4), activation.Length * hop)
            .SequenceEqual(guide.Take(4)), "A short valid guide lost its beats.");
        var trueBeats = new List<long>();
        for (int frame = 19, step = 68; frame < 5000; frame += step, step = Math.Max(48, step - 1))
            trueBeats.Add(hop * (long)frame);
        var accelerating = new float[(int)(trueBeats[^1] / hop) + 20];
        foreach (long frame in trueBeats)
        {
            accelerating[(int)(frame / hop)] = .9f;
        }
        long[] offsetGuide = trueBeats.Select(beat => beat + 6 * hop).ToArray();
        long[] variable = RhythmSequenceGrid.Decode(accelerating, offsetGuide, accelerating.Length * hop);
        Require(variable.Length == trueBeats.Count && variable.Zip(trueBeats).All(pair => Math.Abs(pair.First - pair.Second) <= hop),
            "The native sequence decoder lost a gradually increasing tempo.");
        Parallel.For(0, 8, index =>
        {
            long[] replay = index % 2 == 0
                ? RhythmSequenceGrid.Decode(activation, guide, activation.Length * hop)
                : RhythmSequenceGrid.Decode(accelerating, offsetGuide, accelerating.Length * hop);
            Require(replay.AsSpan().SequenceEqual(index % 2 == 0 ? actual : variable),
                "Concurrent sequence decoders shared mutable scratch.");
        });
        var cancelled = new CancellationToken(canceled: true);
        try
        {
            RhythmSequenceGrid.Decode(activation, guide, activation.Length * hop, cancelled);
            throw new InvalidOperationException("Cancelled sequence analysis continued.");
        }
        catch (OperationCanceledException) { }
        RequireInvalidGrid(activation, [0, 0], activation.Length * hop);
        RequireInvalidGrid(activation, [-1], activation.Length * hop);
        RequireInvalidGrid(activation, [], long.MaxValue);
        activation[12] = float.NaN;
        RequireInvalidGrid(activation, guide, activation.Length * hop);
        activation[12] = float.PositiveInfinity;
        RequireInvalidGrid(activation, guide, activation.Length * hop);
        Console.WriteLine("OK: native beat generation, variable tempo, cycle smoothing, cancellation and observation validation.");
    }

    private static void RequireInvalidGrid(float[] signal, long[] guide, long total)
    {
        try
        {
            RhythmSequenceGrid.Decode(signal, guide, total);
            throw new InvalidOperationException("Invalid input entered the sequence lattice.");
        }
        catch (InvalidDataException) { }
    }
}
