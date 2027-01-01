using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckAdaptiveMixAudio(string directory)
    {
        const int fade = 2 * Rate, total = 10 * Rate;
        const double frequency = 440;
        string path = Path.Combine(directory, "adaptive-mix-tone.pcm");
        short Tone(int frame) => (short)Math.Round(12000 * Math.Sin(2 * Math.PI * frequency * frame / Rate));
        using (var stream = new BinaryWriter(File.Create(path)))
        {
            for (int i = 0; i < total; i++)
            {
                short sample = Tone(i);
                stream.Write(sample);
                stream.Write((short)-sample);
            }
        }

        var incoming = new CachedTrack("adaptive-mix-tone", path, new TrackWaveform([], total, Rate));
        foreach (double rate in new[] { .8, .91, 1.12, 1.2 })
        {
            const int entry = Rate + 17;
            var audio = AdaptiveMixAudio.TryPrepare(incoming, fade, rate, entry);
            Require(audio is not null, "Bounded adaptive tone was not prepared.");
            var prepared = audio!;
            int release = AdaptiveMixAudio.MaximumReleaseFrames;
            long expectedEnd = entry + (long)Math.Round(fade * rate + release * (1 + rate) / 2);
            Require(prepared.SourceFrameAt(0) == entry && prepared.FadeFrames == fade &&
                prepared.OutputFrames == fade + release && prepared.EndSourceFrame == expectedEnd,
                "Adaptive source timing or release was incorrect.");
            int crossings = 0;
            int first = Rate / 4, last = fade - Rate / 4;
            for (int i = 1; i < prepared.OutputFrames; i++)
            {
                float left = prepared.Samples[i * 2], right = prepared.Samples[i * 2 + 1];
                Require(float.IsFinite(left) && Math.Abs(left + right) < .000001f &&
                    prepared.SourceFrameAt(i) >= prepared.SourceFrameAt(i - 1),
                    "Adaptive stereo or monotone source timing changed.");
                if (i >= first && i < last && left > 0 && prepared.Samples[(i - 1) * 2] <= 0) crossings++;
            }
            double measured = crossings * (double)Rate / (last - first);
            Require(Math.Abs(measured - frequency) < 6,
                "Adaptive time-stretch did not preserve the synthetic tone's pitch.");
            for (int i = 0; i < Rate / 50; i++)
            {
                Require(prepared.Samples[i * 2] == Tone(entry + i) / 32768f,
                    "The adaptive intro skipped its initial native samples.");
                int outputFrame = prepared.OutputFrames - Rate / 50 + i;
                int sourceFrame = (int)expectedEnd - Rate / 50 + i;
                Require(prepared.Samples[outputFrame * 2] == Tone(sourceFrame) / 32768f,
                    "Adaptive release did not end on contiguous native PCM.");
            }
        }
        Require(AdaptiveMixAudio.TryPrepare(incoming, fade, 1.3) is null &&
            AdaptiveMixAudio.TryPrepare(incoming, fade, 1, total - Rate) is null &&
            AdaptiveMixAudio.TryPrepare(incoming, 12 * Rate, 1.2) is null &&
            new FileInfo(path).Length == total * 4L,
            "Adaptive preparation exceeded bounds or changed the source PCM file.");
        Console.WriteLine("OK: adaptive pitch-preserving intro, stereo phase, bounded release and exact native handoff.");
        CheckStreamingMasterTempo(path, total, frequency);
    }

    private static void CheckEnhancedAutomix(string directory)
    {
        CheckMasterTempoChain(directory);
        var a = MakeTrack(directory, "adaptive-outgoing", 8192, 0);
        var b = MakeTrack(directory, "adaptive-incoming", 0, 8192);
        var outgoing = new CachedTrack(a.Name, a.Path, a.Waveform with { Rhythm = MixTestRhythm(a.Waveform.TotalFrames, 6000) });
        var incoming = new CachedTrack(b.Name, b.Path, b.Waveform with { Rhythm = MixTestRhythm(b.Waveform.TotalFrames, 0, 26400) });
        var half = new CachedTrack(b.Name, b.Path, b.Waveform with { Rhythm = MixTestRhythm(b.Waveform.TotalFrames, 0, 48000) });
        var equal = new CachedTrack(b.Name, b.Path, b.Waveform with { Rhythm = MixTestRhythm(b.Waveform.TotalFrames, 0) });
        const int fade = 4 * Rate;
        var plan = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, incoming, outgoing.EffectiveRhythm,
            incoming.EffectiveRhythm, fade, null, out _);
        Require(plan is { Enhanced: true, OutgoingStride: 1, IncomingStride: 1 } &&
            Math.Abs(plan.IncomingRate - 1.1) < .001, "Adaptive tempo plan was not selected.");
        var metric = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, half, outgoing.EffectiveRhythm,
            half.EffectiveRhythm, fade, null, out _);
        Require(metric is { Enhanced: true, OutgoingStride: 2, IncomingStride: 1, IncomingRate: 1 },
            "Half-tempo evidence was not accepted.");

        using var queue = new QueueSource();
        queue.SetFirst(outgoing);
        queue.SetCrossfadeDuration(4000);
        queue.SetEnhancedIntelligentAutoMix(true);
        queue.SetIntelligentAutoMix(true);
        queue.SetIntelligentAutoMixTraceEnabled(true);
        Require(queue.SetNext(incoming), "Could not stage adaptive successor.");
        Require(SpinWait.SpinUntil(() => queue.MixStatus.Availability != IntelligentMixAvailability.Preparing,
            TimeSpan.FromSeconds(10)) && queue.MixPreview is not null,
            "Adaptive PCM was not prepared off the renderer.");
        Require(queue.TrySeek(outgoing, plan!.StartFrame - BlockSize), "Could not seek before planned boundary.");
        var samples = new float[BlockSize * PlaybackFormat.Channels];
        void Render(int frames)
        {
            while (frames > 0)
            {
                int count = Math.Min(frames, BlockSize);
                Require(queue.Read(samples.AsSpan(0, count * PlaybackFormat.Channels)) == count, "Adaptive PCM gap.");
                frames -= count;
            }
        }
        Render(BlockSize);
        Require(queue.Snapshot.Incoming is null, "Automatic overlap began too early.");
        Render(BlockSize);
        Require(queue.Snapshot.Current?.Speed == 1 && queue.Snapshot.Incoming is { Speed: > 1 },
            "Automatic transition changed the playing deck or failed to speed up the incoming deck.");
        Render(plan.FadeFrames - BlockSize);
        long fadeEnd = (long)Math.Round(plan.FadeFrames * plan.IncomingRate);
        Require(queue.Snapshot.Current is { } promoted && ReferenceEquals(promoted.Track, incoming) &&
            promoted.Position == fadeEnd, "Adaptive promotion reported an incorrect source position.");
        int release = AdaptiveMixAudio.GetReleaseFrames(incoming.Waveform.TotalFrames, 0, plan.FadeFrames, plan.IncomingRate);
        Render(release / 2);
        Require(queue.Snapshot.Current is { Speed: > 1 and < 1.1 }, "Release did not gradually restore tempo.");
        Render(release - release / 2);
        long sourceEnd = (long)Math.Round(plan.FadeFrames * plan.IncomingRate + release * (1 + plan.IncomingRate) / 2);
        Require(queue.Snapshot.Current?.Speed == 1, "Incoming deck did not return to native speed.");
        Require(queue.Snapshot.Current?.Position == sourceEnd, "Adaptive release did not reach native source clock.");
        Render(1);
        Require(queue.Snapshot.Current?.Position == sourceEnd + 1 && samples[0] == 0 && Math.Abs(samples[1] - .25f) < .00001,
            "Native reader did not resume the exact next PCM frame.");
        var start = queue.CaptureIntelligentAutoMixDiagnostics().RecentStarts.Single();
        Require(start is { Reason: IntelligentAutoMixStartReason.Aligned, Enhanced: true, CompletionObserved: true,
            Manual: false } && Math.Abs(start.AppliedIncomingRate - 1.1) < .001,
            "Adaptive start did not emit execution evidence.");

        using var manual = new QueueSource();
        manual.SetFirst(outgoing);
        manual.SetCrossfadeDuration(4000);
        manual.SetEnhancedIntelligentAutoMix(true);
        manual.SetIntelligentAutoMix(true);
        manual.SetIntelligentAutoMixTraceEnabled(true);
        manual.SetAutoMix(false);
        Require(manual.SetNext(equal) && manual.TrySeek(outgoing, Rate) && manual.RequestMix(),
            "Could not request an intelligent manual transition.");
        var manualPlan = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, equal, outgoing.EffectiveRhythm,
            equal.EffectiveRhythm, fade, Rate, out _);
        Require(manualPlan is { Manual: true } && manualPlan.StartFrame > Rate && manualPlan.StartFrame <= 2 * Rate,
            "Manual plan did not respect the bounded wait.");
        int left = (int)(manualPlan!.StartFrame - Rate);
        while (left > 0)
        {
            int count = Math.Min(left, BlockSize);
            Require(manual.Read(samples.AsSpan(0, count * PlaybackFormat.Channels)) == count, "Manual wait dropped PCM.");
            left -= count;
        }
        Require(manual.Snapshot.Incoming is null, "Manual overlap began before its planned beat.");
        Require(manual.Read(samples) == BlockSize, "Manual intelligent overlap did not render.");
        var manualStart = manual.CaptureIntelligentAutoMixDiagnostics().RecentStarts.Single();
        Require(manualStart is { Reason: IntelligentAutoMixStartReason.Aligned, Manual: true, Enhanced: true } &&
            manualStart.OutgoingStartFrame == manualPlan.StartFrame, "Manual start did not use the planned boundary.");
        var delayed = new CachedTrack(b.Name, b.Path, b.Waveform with
        { Rhythm = MixTestRhythm(b.Waveform.TotalFrames, 2 * Rate, 21600) });
        var late = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, delayed, outgoing.EffectiveRhythm,
            delayed.EffectiveRhythm, fade, null, out _);
        Require(late is { IncomingStartFrame: >= 2 * Rate, Enhanced: true } &&
            Math.Abs(late.IncomingRate - .9) < .001, "A later supported beat with slower playback was not selected.");
        using var delayedQueue = new QueueSource();
        delayedQueue.SetFirst(outgoing);
        delayedQueue.ConfigureMix(true, true, 4000);
        delayedQueue.SetIntelligentAutoMixTraceEnabled(true);
        Require(delayedQueue.SetNext(delayed) && SpinWait.SpinUntil(() => delayedQueue.MixPreview is not null,
            TimeSpan.FromSeconds(10)), "Delayed entry PCM was not prepared.");
        // A manual request near the natural boundary reuses the already prepared buffer.
        Require(delayedQueue.TrySeek(outgoing, late!.StartFrame - BlockSize) && delayedQueue.RequestMix(),
            "Could not reuse automatic delayed entry on manual skip.");
        int RenderDelayed(int count) => delayedQueue.Read(samples.AsSpan(0, count * PlaybackFormat.Channels));
        Require(RenderDelayed(BlockSize) == BlockSize && delayedQueue.Snapshot.Incoming is null,
            "Manual reuse started before the selected beat.");
        Require(RenderDelayed(BlockSize) == BlockSize && delayedQueue.Snapshot.Current?.Speed == 1 &&
            delayedQueue.Snapshot.Incoming is { Speed: < 1 } entered &&
            entered.Position > late.IncomingStartFrame, "Late entry did not use the slowed incoming deck.");
        var lateTrace = delayedQueue.CaptureIntelligentAutoMixDiagnostics().RecentStarts.Single();
        Require(lateTrace is { Reason: IntelligentAutoMixStartReason.Aligned, Manual: true } &&
            lateTrace.IncomingStartFrame == late.IncomingStartFrame &&
            lateTrace.PlannedIncomingStartFrame == late.IncomingStartFrame,
            "Trace did not record the actual nonzero source entry.");
        using var explicitMix = new QueueSource();
        explicitMix.SetFirst(outgoing);
        explicitMix.ConfigureMix(false, true, 4000);
        explicitMix.SetIntelligentAutoMixTraceEnabled(true);
        var explicitPlan = IntelligentAutoMixPlanner.PlanEnhanced(outgoing, delayed, outgoing.EffectiveRhythm,
            delayed.EffectiveRhythm, fade, Rate, out _);
        Require(explicitPlan is { Manual: true, IncomingStartFrame: > 0 } &&
            explicitPlan.IncomingRate < 1, "Manual skip did not find a delayed, tempo-adjusted entry.");
        Require(explicitMix.SetNext(delayed) && explicitMix.TrySeek(outgoing, Rate) && explicitMix.RequestMix() &&
            SpinWait.SpinUntil(() => explicitMix.MixStatus is { Availability: IntelligentMixAvailability.Evaluated,
                Reason: IntelligentAutoMixStartReason.Aligned }, TimeSpan.FromSeconds(10)),
            "Explicit skip did not prepare tempo-adjusted audio independently of end-of-track advance.");
        int waitFrames = (int)(explicitPlan!.StartFrame - Rate);
        while (waitFrames > 0)
        {
            int count = Math.Min(waitFrames, BlockSize);
            Require(explicitMix.Read(samples.AsSpan(0, count * PlaybackFormat.Channels)) == count, "Explicit skip wait lost PCM.");
            waitFrames -= count;
        }
        Require(explicitMix.Read(samples) == BlockSize && explicitMix.Snapshot.Current?.Speed == 1 &&
            explicitMix.Snapshot.Incoming is { Speed: < 1 }, "Explicit skip did not apply only incoming tempo.");
        Require(explicitMix.CaptureIntelligentAutoMixDiagnostics().RecentStarts.Single() is
            { Reason: IntelligentAutoMixStartReason.Aligned, Manual: true, IncomingStartFrame: > 0 },
            "Explicit tempo-adjusted skip was not observed.");
        using var noAuto = new QueueSource();
        noAuto.SetFirst(outgoing);
        noAuto.ConfigureMix(false, true, 4000);
        Require(noAuto.SetNext(equal) && noAuto.TrySeek(outgoing, outgoing.Waveform.TotalFrames - 1) &&
            noAuto.Read(samples) == 1 && ReferenceEquals(noAuto.Snapshot.Current?.Track, outgoing),
            "Disabling automatic advance should stop at the current track's end.");
        Console.WriteLine("OK: adaptive rate, half-tempo, exact source handoff and bounded manual automix.");
    }
}


