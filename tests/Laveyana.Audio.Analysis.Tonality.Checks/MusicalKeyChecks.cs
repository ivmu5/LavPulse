using System.Text.Json;
using Laveyana.Audio.Analysis.Tonality;
using Laveyana.Audio.Playback;

internal static class MusicalKeyChecks
{
    public static TrackMusicalKey Run()
    {
        var c = Estimate([60, 64, 67], [60, 65, 69], [59, 62, 67], [60, 64, 67]);
        var a = Estimate([57, 60, 64], [57, 62, 65], [56, 59, 64], [57, 60, 64]);
        Require(c is { Tonic: 0, Mode: MusicalMode.Major, Camelot: "8B" }, "C major was not identified.");
        Require(a is { Tonic: 9, Mode: MusicalMode.Minor, Camelot: "8A" }, "A minor was not identified.");
        var silence = new MusicalKeyAnalyzer(48000);
        var single = new MusicalKeyAnalyzer(48000);
        var block = new float[8192];
        for (int n = 0; n < 48; n++)
        {
            Array.Clear(block);
            silence.Add(block, default);
            for (int i = 0; i < block.Length / 2; i++)
                block[2*i] = block[2*i+1] = (float)Math.Sin(Math.Tau * 440 * (n * 4096L + i) / 48000);
            single.Add(block, default);
        }
        Require(silence.Finish() is null && single.Finish() is null, "Non-tonal evidence produced a key.");
        var aliasOnly = Estimate([ [60, 64, 67], [60, 65, 69], [59, 62, 67], [60, 64, 67] ], alias: true);
        Require(aliasOnly is null, $"A tone above the decimated Nyquist limit produced {aliasOnly}.");
        var quietTonal = Estimate([ [60, 64, 67], [60, 65, 69], [59, 62, 67], [60, 64, 67] ], gain: .01);
        Require(quietTonal is { Tonic: 0, Mode: MusicalMode.Major },
            "A quiet band-limited chord progression lost its key.");
        int[][] major = [[60, 64, 67], [60, 65, 69], [59, 62, 67], [60, 64, 67]];
        int[][] minor = [[57, 60, 64], [57, 62, 65], [56, 59, 64], [57, 60, 64]];
        Require(Estimate(major, compensateTuning: true) == c && Estimate(minor, compensateTuning: true) == a,
            "Already tuned examples should use the normal chroma weighting.");
        foreach (double cents in new[] { -42d, -39, 39, 42 })
        {
            Require(Estimate(major, cents: cents) is null && Estimate(minor, cents: cents) is null,
                "Control must expose loss of near-boundary semitone evidence.");
            Require(Estimate(major, cents: cents, compensateTuning: true) is { Tonic: 0, Mode: MusicalMode.Major } &&
                Estimate(minor, cents: cents, compensateTuning: true) is { Tonic: 9, Mode: MusicalMode.Minor },
                "Coherent tuning compensation did not recover both detuned progressions.");
        }
        Require(Estimate(major, alias: true, cents: 42, compensateTuning: true) is null,
            "Tuning compensation assigned a key to filtered alias-only input.");
        for(int tonic=0;tonic<12;tonic++)
            foreach(var mode in new[]{MusicalMode.Major,MusicalMode.Minor})
            {
                var key=new TrackMusicalKey(tonic,mode,.8f,.9f,.2f,8,10);
                Require(key.CamelotNumber is >=1 and <=12 &&
                    key.Camelot.StartsWith(key.CamelotNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal),
                    "Numeric and displayed Camelot identities disagree.");
            }
        // The same samples with irregular whole-frame blocks must yield the
        // same global and local key results as the normal PCM chunk size.
        var chunked = Analyze(major, chunkFrames: 123);
        Require(chunked.Finish() == c, "Tonal estimate depended on PCM chunk boundaries.");
        var timeline = chunked.FinishLocal();
        Require(timeline is [{ StartFrame: 0, EndFrame: 262144, Key: var local }] && local == c &&
            chunked.FinishLocal().SequenceEqual(timeline),
            "Local key coverage changed or finalization duplicated sections.");
        // Inspecting a partially filled local group must not reset its
        // accumulation or change the 12-window boundary on later input.
        var uninterrupted = Analyze(major);
        var inspected = chunked;
        var snapshot = inspected.FinishLocal();
        Require(snapshot.SequenceEqual(timeline) &&
            inspected.FinishLocal().SequenceEqual(snapshot),
            "Repeated partial local snapshots changed the result.");
        Array.Clear(block);
        for (int n = 0; n < 32; n++) // four more complete analysis windows
        {
            uninterrupted.Add(block, default);
            inspected.Add(block, default);
        }
        var completed = uninterrupted.FinishLocal();
        Require(completed is [{ StartFrame: 0, EndFrame: 393216 }] &&
            inspected.FinishLocal().SequenceEqual(completed) &&
            inspected.Finish() == uninterrupted.Finish() &&
            snapshot.SequenceEqual(timeline),
            "An early local snapshot split a later completed 12-window group.");
        // Cancellation before accepting another block must leave prior
        // snapshots and the completed stream unchanged.
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try
            {
                inspected.Add(block, stop.Token);
                throw new InvalidOperationException("Cancelled tonal input accepted.");
            }
            catch (OperationCanceledException) { }
        }
        Require(inspected.FinishLocal().SequenceEqual(completed) &&
            inspected.Finish() == uninterrupted.Finish(),
            "Cancellation changed the committed key timeline.");
        var serialized = JsonSerializer.Serialize(c);
        Require(JsonSerializer.Deserialize<TrackMusicalKey>(serialized) == c &&
            !serialized.Contains("CamelotNumber", StringComparison.Ordinal),
            "Persisted key schema or value changed.");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try { silence.Add([],cancelled.Token); throw new InvalidOperationException("Empty tonal block ignored cancellation."); }
        catch(OperationCanceledException) { }
        try { single.Add([.2f],default); throw new InvalidOperationException("Partial stereo frame accepted."); }
        catch(ArgumentException) { }
        Console.WriteLine("OK: tonal PCM, relative major/minor, anti-phase stereo, local keys, chunking and JSON.");
        return c!;
    }

    private static TrackMusicalKey? Estimate(params int[][] chords) => Estimate(chords, alias: false);

    private static TrackMusicalKey? Estimate(int[][] chords, bool alias = false, double gain = 1,
        double cents = 0, bool compensateTuning = false) =>
        Analyze(chords, alias, gain, cents, compensateTuning).Finish();

    private static MusicalKeyAnalyzer Analyze(int[][] chords, bool alias = false, double gain = 1,
        double cents = 0, bool compensateTuning = false, int chunkFrames = 4096)
    {
        var analyzer = new MusicalKeyAnalyzer(48000, compensateTuning);
        var block = new float[4096 * 2];
        // Each chord is held for two analysis windows; anti-phase channels
        // deliberately exercise the packed stereo FFT.
        long frame = 0;
        foreach (var chord in chords)
            for (int n = 0; n < 16; n++)
            {
                for (int i = 0; i < 4096; i++, frame++)
                {
                    double value = 0;
                    for (int k = 0; k < chord.Length; k++)
                    {
                        double frequency = 440 * Math.Pow(2, (chord[k] - 69 + cents / 100) / 12d);
                        if (alias) frequency = 12000 - frequency;
                        value += gain * (k == 0 ? .24 : .16) * Math.Sin(Math.Tau * frequency * frame / 48000);
                    }
                    block[2*i] = (float)value;
                    block[2*i+1] = (float)-value;
                }
                for (int offset = 0; offset < block.Length; offset += 2 * chunkFrames)
                    analyzer.Add(block.AsSpan(offset, Math.Min(2 * chunkFrames, block.Length - offset)), default);
            }
        return analyzer;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
