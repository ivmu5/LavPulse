using Laveyana.Audio.Playback;
using Laveyana.Audio.Processing.Transitions;

internal static partial class Program
{
    // Frame-coded stereo test data, not a musical recording or a listening test.
    // The sample oracle independently reconstructs input coordinates and uses
    // the public scalar fade contract, never the planner's chosen coordinates.
    private static void CheckAutomixRenderAcceptance(string directory)
    {
        const int total = 14 * Rate, phase = 6000;
        string firstPath = Path.Combine(directory, "automix-acceptance-a.pcm");
        string secondPath = Path.Combine(directory, "automix-acceptance-b.pcm");
        WriteSignal(firstPath, 0, total);
        WriteSignal(secondPath, 1, total);

        var outgoing = Track(firstPath, total, MixTestRhythm(total, phase));
        var incoming = Track(secondPath, total, MixTestRhythm(total, 0));
        int cases = 0;
        long checkedFrames = 0;
        foreach (int milliseconds in new[] { 2500, 4000, 6000, 8000, 12000 })
        {
            // The frozen 120 BPM fixture has its first admissible outgoing
            // beat 6000 frames after each nominal tail boundary.
            int maximum = milliseconds * Rate / 1000;
            Verify(outgoing, incoming, milliseconds, maximum - phase,
                IntelligentAutoMixStartReason.Aligned);
        }
        foreach (int milliseconds in new[] { 2500, 4000 })
        {
            int maximum = milliseconds * Rate / 1000;
            Verify(outgoing, incoming, milliseconds, maximum, null);
            Verify(outgoing, Track(secondPath, total, null), milliseconds, maximum,
                IntelligentAutoMixStartReason.MissingOrInvalidGrid);
        }

        // A valid earlier rhythmic region does not establish a metered tail.
        var tail = MixTestRhythm(total, phase);
        long[] retainedBeats = tail.BeatFrames[..^1];
        tail = tail with
        {
            BeatFrames = retainedBeats,
            TransientFrames = retainedBeats,
            Sections = [new(0, total - Rate / 2, 120, .9f, retainedBeats.Length, retainedBeats.Length)]
        };
        var unmetered = Track(firstPath, total, tail);
        Require(unmetered.HasMixRhythm, "The unmetered-tail control lost its earlier rhythm evidence.");
        Verify(unmetered, incoming, 4000, 4 * Rate, IntelligentAutoMixStartReason.UnmeteredBoundary);
        Verify(outgoing, Track(secondPath, total, MixTestRhythm(total, 0, confidence: .2f)),
            2500, 5 * Rate / 2, IntelligentAutoMixStartReason.WeakLocalRhythm);
        Verify(outgoing, incoming, 0, 0, IntelligentAutoMixStartReason.UnsupportedOverlap);

        // R16's known centered-only geometry must still render the ordinary
        // fade today. This detects an accidental production promotion.
        const int shortTotal = 8 * Rate;
        var driftA = Track(firstPath, shortTotal, MixTestRhythm(shortTotal, phase));
        var driftB = Track(secondPath, shortTotal, MixTestRhythm(shortTotal, 0, 24700));
        Require(IntelligentAutoMixPlanner.PlanCenteredForResearch(driftA, driftB,
            driftA.EffectiveRhythm, driftB.EffectiveRhythm, 2 * Rate, out _) is { FadeFrames: 91400 },
            "The centered-only control no longer exercises the R16 hypothesis.");
        Verify(driftA, driftB, 2000, 2 * Rate, IntelligentAutoMixStartReason.PhaseMismatch);

        Console.WriteLine($"OK: R17 frame-level automix acceptance, cases={cases}, frames={checkedFrames}.");

        void Verify(CachedTrack a, CachedTrack b, int milliseconds, int fade,
            IntelligentAutoMixStartReason? expectedReason)
        {
            int maximum = milliseconds * Rate / 1000;
            long end = a.Waveform.TotalFrames;
            long start = end - fade;
            long initial = end - maximum - 271;
            const int continuation = 347;
            long stop = end + continuation;
            int[] blockFrames = [1, 257, BlockSize - 1, BlockSize + 83, 17, BlockSize * 2 + 9];
            var samples = new float[blockFrames.Max() * PlaybackFormat.Channels];
            using var queue = new QueueSource();
            queue.SetFirst(a);
            queue.SetCrossfadeDuration(milliseconds);
            Require(queue.SetNext(b), "Cannot stage the R17 successor.");
            queue.SetIntelligentAutoMix(expectedReason.HasValue);
            queue.SetIntelligentAutoMixTraceEnabled(true);
            Require(queue.TrySeek(a, initial), "Cannot position the R17 fixture.");
            long position = initial;
            int block = 0;
            while (position < stop)
            {
                int count = (int)Math.Min(stop - position, blockFrames[block++ % blockFrames.Length]);
                Require(queue.Read(samples.AsSpan(0, count * PlaybackFormat.Channels)) == count,
                    "Unexpected PCM gap or early EOF in a synchronous R17 transition.");
                for (int frame = 0; frame < count; frame++)
                {
                    long at = position + frame;
                    bool mixing = at >= start && at < end;
                    (float enter, float leave) = mixing
                        ? HyperbolicFade.Gains((float)(at - start) / (fade - 1))
                        : (at < end ? 0f : 1f, at < end ? 1f : 0f);
                    for (int channel = 0; channel < PlaybackFormat.Channels; channel++)
                    {
                        float first = at < end ? Signal(at, channel, 0) / 32768f : 0f;
                        float second = at >= start ? Signal(at - start, channel, 1) / 32768f : 0f;
                        float expected = first * leave + second * enter;
                        float actual = samples[frame * PlaybackFormat.Channels + channel];
                        // Outside the overlap there is no float gain arithmetic
                        // other than unity. Inside, allow scalar/SIMD rounding.
                        if (!(Math.Abs(actual - expected) <= (mixing ? .000002f : 0f)))
                            throw new InvalidOperationException(
                                $"R17 PCM mismatch at {milliseconds} ms, {expectedReason}, frame {at}, channel {channel}: {actual:R} != {expected:R}.");
                    }
                }
                checkedFrames += count;
                position += count;
            }

            var snapshot = queue.Snapshot;
            Require(snapshot is { Incoming: null, IsMixing: false } &&
                snapshot.Current is { } current && current.Track == b && current.Deck == Deck.B &&
                current.Speed == 1 && current.Position == fade + continuation,
                "R17 transition changed source speed, dropped PCM or promoted the wrong deck.");
            var trace = queue.CaptureIntelligentAutoMixDiagnostics();
            if (expectedReason is null)
                Require(trace.AlignedStarted == 0 && trace.FallbackStarted == 0 &&
                    trace.TraceCount == 0 && trace.RecentStarts.Length == 0,
                    "The disabled intelligent mode produced an intelligent start.");
            else
            {
                bool aligned = expectedReason == IntelligentAutoMixStartReason.Aligned;
                Require(trace.AlignedStarted == (aligned ? 1 : 0) &&
                    trace.FallbackStarted == (aligned ? 0 : 1) &&
                    trace.TraceCount == 1 && trace.RecentStarts.Length == 1,
                    "The R17 rendered boundary was not counted exactly once.");
                var row = trace.RecentStarts[0];
                Require(row.Reason == expectedReason && row.ConfiguredFadeFrames == maximum &&
                    row.ActualFadeFrames == fade && row.OutgoingStartFrame == start &&
                    row.OutgoingTotalFrames == end && row.IncomingStartFrame == 0 &&
                    row.Speed == 1 && row.PlannedFadeFrames == (aligned ? fade : (int?)null) &&
                    !row.WaitedForAlignedSuccessor && row.CompletionObserved &&
                    row.CompletedReplacedFrames == 0 && row.CompletedStarvedReads == 0,
                    "The recorded R17 start does not match the sample-level oracle.");
            }
            cases++;
        }

        static CachedTrack Track(string path, int frames, TrackBeatGrid? grid) =>
            new(Path.GetFileNameWithoutExtension(path), path, new TrackWaveform([], frames, 1920)
            { Rhythm = grid });

        static short Signal(long frame, int channel, int source) =>
            (short)((frame * (source == 0 ? 73 : 137) + channel * 1733 + source * 811) % 16381 - 8190);

        static void WriteSignal(string path, int source, int frames)
        {
            using var writer = new BinaryWriter(File.Create(path));
            for (int frame = 0; frame < frames; frame++)
            for (int channel = 0; channel < PlaybackFormat.Channels; channel++)
                writer.Write(Signal(frame, channel, source));
        }
    }
}
