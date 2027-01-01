using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckStreamingMasterTempo(string path, long total, double frequency)
    {
        foreach (double rate in new[] { .9, 1.1, 1.2 })
        {
            var cursor = new DeckCursor(total, Rate / 2);
            using var source = new CachedPcmSource(path, cursor);
            var tempo = new StreamingTempoAudio();
            tempo.Begin(source, Rate / 2, rate);
            var samples = new float[BlockSize * PlaybackFormat.Channels];
            int crosses = 0, rendered = 0;
            float prior = 0;
            long previous = cursor.Position;
            while (rendered < 3 * Rate)
            {
                int wanted = Math.Min(BlockSize, 3 * Rate - rendered);
                Require(tempo.ReadyFor(source, cursor, wanted, rate) && cursor.Position == previous,
                    "Streaming tempo readiness moved the audible cursor.");
                int read = tempo.Read(source, cursor, samples.AsSpan(0, wanted * 2), rate);
                Require(read == wanted && cursor.Position >= previous, "Streaming tempo dropped PCM or reversed the audible clock.");
                previous = cursor.Position;
                for (int i = 0; i < read; i++)
                {
                    float sample = samples[i * 2];
                    Require(float.IsFinite(sample) && Math.Abs(sample + samples[i * 2 + 1]) < .000001f,
                        "Streaming time stretch changed stereo phase.");
                    if (rendered + i >= Rate)
                    {
                        if (sample > 0 && prior <= 0) crosses++;
                    }
                    prior = sample;
                }
                rendered += read;
            }
            Require(Math.Abs(crosses / 2d - frequency) < 8,
                "Sustained streaming tempo did not preserve synthetic pitch.");
            Require(Math.Abs(cursor.Position - (Rate / 2 + rendered * rate)) < 3,
                "Sustained streaming source clock did not hold the selected rate.");
            double before = tempo.Speed;
            int ramp = 0;
            while (ramp < Rate)
            {
                int wanted = Math.Min(BlockSize, Rate - ramp);
                Require(tempo.Read(source, cursor, samples.AsSpan(0, wanted * 2), 1) == wanted,
                    "Streaming master tempo ramp dropped PCM.");
                ramp += wanted;
            }
            Require(Math.Abs(tempo.Speed - 1) < Math.Abs(before - 1) && Math.Abs(tempo.Speed - before) <= .011,
                "Streaming tempo convergence jumped or did not move toward the target.");
        }
    }

    private static void CheckMasterTempoChain(string directory)
    {
        var a = MakeTrack(directory, "master-outgoing", 8192, 0);
        var b = MakeTrack(directory, "master-incoming", 0, 8192);
        var c = MakeTrack(directory, "master-third", 4096, 4096);
        var outgoing = new CachedTrack(a.Name, a.Path, a.Waveform with { Rhythm = MixTestRhythm(a.Waveform.TotalFrames, 6000) });
        var incoming = new CachedTrack(b.Name, b.Path, b.Waveform with { Rhythm = MixTestRhythm(b.Waveform.TotalFrames, 0, 26400) });
        var third = new CachedTrack(c.Name, c.Path, c.Waveform with { Rhythm = MixTestRhythm(c.Waveform.TotalFrames, 0) });
        const int fade = 4 * Rate;
        var first = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, incoming, outgoing.EffectiveRhythm,
            incoming.EffectiveRhythm, fade, null, out _, 1, true);
        Require(first is { MasterTempo: true } && Math.Abs(first.IncomingRate - 1.1) < .001,
            "Master mode did not choose direct tempo adaptation.");
        var second = IntelligentAutoMixPlanner.PlanEnhanced(incoming, third, incoming.EffectiveRhythm,
            third.EffectiveRhythm, fade, null, out _, 1.1, true);
        Require(second is { MasterTempo: true } && Math.Abs(second.OutgoingRate - 1.1) < .001 &&
            Math.Abs(second.IncomingRate - 1) < .001,
            "Second master transition was not planned against the actual retained outgoing tempo.");

        var assessed = MixRecommendationRanker.Assess(incoming, third.Waveform, null, 4000, 120, 1.1, true);
        Require(assessed.IsEligible && Math.Abs(assessed.IncomingRate - 1) < .001 &&
            assessed.OutgoingStartFrame == second!.StartFrame,
            "Recommendation assessment diverged from the actual master tempo planner.");
        var unmetered = MixRecommendationRanker.Assess(incoming, third.Waveform with { Rhythm = null },
            null, 4000, 120, 1.1, true);
        Require(!unmetered.IsEligible, "Unanalyzed rhythm was recommended for a verified beat transition.");
        using var queue = new QueueSource();
        queue.SetFirst(outgoing);
        queue.SetCrossfadeDuration(4000);
        queue.SetEnhancedIntelligentAutoMix(true);
        queue.SetIntelligentAutoMix(true);
        queue.SetMasterTempoEnabled(true);
        queue.SetIntelligentAutoMixTraceEnabled(true);
        Require(queue.SetNext(incoming) && SpinWait.SpinUntil(() => queue.MixPreview is not null, TimeSpan.FromSeconds(10)),
            "Master transition was not prepared.");
        Require(queue.TrySeek(outgoing, first!.StartFrame), "Could not seek to planned master transition.");
        var samples = new float[BlockSize * PlaybackFormat.Channels];
        void Render(int frames)
        {
            while (frames > 0)
            {
                int count = Math.Min(frames, BlockSize);
                Require(queue.Read(samples.AsSpan(0, count * 2)) == count, "Master tempo playback had a PCM gap.");
                frames -= count;
            }
        }
        Render(first.FadeFrames);
        Require(queue.Snapshot.Current is { } promoted && ReferenceEquals(promoted.Track, incoming) &&
            Math.Abs(promoted.Speed - 1.1) < .001, "Master tempo was reset during promotion.");
        Render(Rate);
        Require(queue.Snapshot.Current is { } retained && ReferenceEquals(retained.Track, incoming) &&
            Math.Abs(retained.Speed - 1.1) < .001 &&
            queue.MasterTempo is { Enabled: true, IsConverging: false, PitchPreserved: true },
            "Master tempo drifted back to native rate after a small tempo correction.");

        // The real second plan uses the current source rate, not either track's
        // global native BPM. Seek just before the tail to check the output clock.
        Require(queue.SetNext(third) && queue.TrySeek(incoming, second!.StartFrame),
            "Could not stage second master transition.");
        Render(second.FadeFrames);
        Require(queue.Snapshot.Current is { } result && ReferenceEquals(result.Track, third),
            "Second master transition failed to promote.");
        var trace = queue.CaptureIntelligentAutoMixDiagnostics().RecentStarts;
        Require(trace.Length == 2 && trace.All(x => x.MasterTempo && x.Reason == IntelligentAutoMixStartReason.Aligned) &&
            trace[1].PlannedOutgoingRate is double rate && Math.Abs(rate - 1.1) < .001,
            "Master diagnostics did not record two actual aligned transitions.");
        Console.WriteLine("OK: master tempo, sustained pitch-preserving stereo streaming and chained non-unit outgoing alignment.");
    }
}
