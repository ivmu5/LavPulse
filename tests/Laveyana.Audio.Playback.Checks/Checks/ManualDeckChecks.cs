using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static TrackBeatGrid ManualTestGrid(long total, long first, long period)
    {
        long[] beats = Enumerable.Range(0, (int)((total - 1 - first) / period + 1))
            .Select(i => first + i * period).ToArray();
        return new TrackBeatGrid(60d * Rate / period, first, 1, beats) { BeatFrames = beats };
    }

    private static void CheckManualDeckPreparation(string directory)
    {
        var a = MakeTrack(directory, "manual-a", 8192, 0);
        var b = MakeTrack(directory, "manual-b", 0, 8192);
        var c = MakeTrack(directory, "manual-c", 4096, 4096);
        long total = a.Waveform.TotalFrames;
        var outgoing = new CachedTrack(a.Name, a.Path, a.Waveform with { Rhythm = ManualTestGrid(total, 0, Rate / 2) });
        var incoming = new CachedTrack(b.Name, b.Path, b.Waveform with { Rhythm = ManualTestGrid(total, 6000, 26400) });
        var third = new CachedTrack(c.Name, c.Path, c.Waveform with { Rhythm = ManualTestGrid(total, 0, Rate / 2) });
        using var queue = new QueueSource();
        queue.SetFirst(outgoing);
        queue.SetCrossfadeDuration(1000);
        // Even when legacy AutoMix is enabled, manual mode never starts by itself.
        Require(queue.SetManualDeckMode(true) && queue.SetNext(incoming), "Unable to arm silent deck.");
        Require(queue.PreparedDeck is { } ready && ready.Position == 6000 && Math.Abs(ready.Speed - 1.1) < .001 &&
            !queue.Snapshot.IsMixing, "Silent deck did not expose a matched tempo and its cue.");
        var samples = new float[BlockSize * PlaybackFormat.Channels];
        void Render(int frames, bool silentIncoming)
        {
            while (frames > 0)
            {
                int wanted = Math.Min(frames, BlockSize);
                Require(queue.Read(samples.AsSpan(0, wanted * 2)) == wanted, "Manual queue returned an unexpected gap.");
                if (silentIncoming)
                    for (int i = 0; i < wanted; i++)
                        Require(Math.Abs(samples[i * 2] - .25f) < .00001f && samples[i * 2 + 1] == 0,
                            "Prepared deck leaked audio before Enter.");
                frames -= wanted;
            }
        }
        Render(Rate / 4, true);
        Require(queue.TrySeek(incoming, 32400) && queue.TrySetPreparedRate(incoming, 1.1), "Could not edit silent cue or tempo.");
        Render(Rate / 4, true);
        Require(queue.PreparedDeck is { Position: 32400 } && queue.Snapshot.Current?.Position == Rate / 2,
            "Silent preparation advanced its cursor or changed current playback.");
        Require(queue.SetNext(third) && queue.PreparedDeck is { Position: 0 } &&
            queue.SetNext(incoming) && queue.PreparedDeck is { Position: 6000 },
            "Replacing the silent track leaked old cue state.");
        Require(queue.TrySeek(incoming, 32400), "Could not restore a deliberate entry point.");
        Render(Rate / 4, true);
        Require(queue.RequestMix() && !queue.RequestMix() && !queue.TrySeek(incoming, 0) && !queue.SetNext(third, outgoing),
            "An accepted manual mix did not lock preparation.");
        // Enter between beats: only the outgoing deck renders up to the next beat.
        Render(Rate / 4, true);
        Render(Rate, false);
        Require(queue.Snapshot.Current is { } promoted && ReferenceEquals(promoted.Track, incoming) &&
            promoted.Position >= 32400 + Rate && Math.Abs(promoted.Speed - 1.1) < .001 &&
            queue.PreparedDeck is null && !queue.Snapshot.IsMixing,
            "Promotion did not preserve the manual cue and tempo.");
        Require(queue.SetNext(third) && queue.PreparedDeck is { } next && Math.Abs(next.Speed - 1) < .001,
            "Next preparation did not inherit the settled master tempo.");
        Require(queue.TrySeek(incoming, total - Rate / 4), "Could not test natural end.");
        Render(Rate / 10, false);
        while (queue.Read(samples) > 0) { }
        Require(ReferenceEquals(queue.Snapshot.Current?.Track, incoming) && queue.PreparedDeck?.Track == third,
            "Manual mode advanced to the successor without Enter.");
        Require(queue.RequestMix(), "Could not start the prepared deck after natural end.");
        Render(Rate / 4, false);
        Require(queue.Snapshot.Current is { } native && ReferenceEquals(native.Track, third) &&
            Math.Abs(native.Speed - 1) < .001 &&
            Math.Abs(queue.MasterTempo.GoalRate - 1) < .001,
            "A native-rate promotion inherited the previous deck's stretch ratio.");
        Console.WriteLine("OK: manual deck silence, cue edits, rate matching, promotion, and no automatic advancement.");
    }
}
