using System.Buffers.Binary;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Processing.Transitions;

internal static partial class Program
{
    private enum ReadinessCase { LateSuccessor, BothBlocked, DuringFade }

    // Exercise the real read-ahead worker with explicitly held pages, not an
    // artificial ReadyFor override or a timing-dependent disk slowdown.
    private static async Task CheckAutomixReadinessAsync(string directory)
    {
        const int total = 8 * Rate, fade = 5 * Rate / 2 - 6000;
        const int boundary = total - fade;
        const int recovery = 128;
        var outgoingBytes = CreateSignal(0, total);
        var incomingBytes = CreateSignal(1, total);
        string firstPath = Path.Combine(directory, "automix-readiness-first.pcm");
        File.WriteAllBytes(firstPath, outgoingBytes);
        var outgoing = new CachedTrack("readiness-first", firstPath,
            new TrackWaveform([], total, 1920) { Rhythm = MixTestRhythm(total, 6000) });
        var incoming = new CachedTrack("readiness-second", Path.Combine(directory, "automix-readiness-second.pcm"),
            new TrackWaveform([], total, 1920) { Rhythm = MixTestRhythm(total, 0) });

        foreach (var scenario in Enum.GetValues<ReadinessCase>())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token = timeout.Token;
            var incomingStream = new HeldPcmStream(incomingBytes,
                scenario == ReadinessCase.DuringFade ? BlockSize : 0, token);
            var outgoingStream = scenario == ReadinessCase.BothBlocked
                ? new HeldPcmStream(outgoingBytes, 0, token) : null;
            CachedPcmSource? firstSource = null, secondSource = null;
            using var queue = new QueueSource(true, (track, cursor) =>
            {
                if (ReferenceEquals(track, outgoing))
                    return firstSource = outgoingStream is null
                        ? new CachedPcmSource(track.Path, cursor)
                        : new CachedPcmSource(outgoingStream, cursor);
                Require(ReferenceEquals(track, incoming), "Unexpected readiness fixture voice.");
                return secondSource = new CachedPcmSource(incomingStream, cursor);
            });
            var buffer = new float[BlockSize * PlaybackFormat.Channels];
            int actualFade = fade;
            int start = boundary;
            int progress = 0;
            int recoveryLeft = 0;
            int expectedLifetimeGaps = 0;
            int expectedCompletedGaps = 0;
            bool waited = scenario != ReadinessCase.DuringFade;
            var expectedReason = IntelligentAutoMixStartReason.Aligned;
            try
            {
                queue.SetFirst(outgoing);
                queue.SetCrossfadeDuration(2500);
                queue.SetIntelligentAutoMix(true);
                queue.SetIntelligentAutoMixTraceEnabled(true);
                Require(queue.SetNext(incoming) && queue.TrySeek(outgoing, boundary),
                    "Could not stage gated automix.");
                await incomingStream.Entered.Task.WaitAsync(token);
                if (outgoingStream is not null) await outgoingStream.Entered.Task.WaitAsync(token);

                if (scenario == ReadinessCase.LateSuccessor)
                {
                    Require(queue.Read(buffer) == BlockSize, "An unready successor interrupted a ready outgoing voice.");
                    CheckDry(boundary, 0, BlockSize);
                    Require(queue.Snapshot is { Incoming: null, IsMixing: false } &&
                        queue.Snapshot.Current?.Position == boundary + BlockSize &&
                        queue.IntelligentAutoMixCounts == (0L, 0L),
                        "Waiting at the aligned boundary consumed successor data or counted a start.");
                    start += BlockSize;
                    actualFade -= BlockSize;
                    expectedReason = IntelligentAutoMixStartReason.SuccessorNotReadyAtBoundary;
                }
                else if (scenario == ReadinessCase.BothBlocked)
                {
                    ReadGap();
                    Require(queue.Snapshot is { Incoming: null, IsMixing: false } &&
                        queue.Snapshot.Current?.Position == boundary &&
                        queue.IntelligentAutoMixCounts == (0L, 0L),
                        "A pre-start gap moved a deck or counted an intelligent start.");
                    recoveryLeft = recovery;
                    expectedLifetimeGaps = BlockSize;
                }
                else
                {
                    // Page zero is published before the worker enters the
                    // held second page. The first overlap block must be real.
                    Require(secondSource!.ReadyFor(BlockSize, 1), "First successor page was not published.");
                    ReadMixed(BlockSize);
                    var before = queue.Snapshot;
                    Require(before.Current?.Position == boundary + BlockSize &&
                        before.Incoming?.Position == BlockSize, "Aligned overlap did not begin at the expected cursors.");
                    ReadGap();
                    Require(queue.Snapshot == before && queue.IntelligentAutoMixCounts == (1L, 0L),
                        "A gap inside a fade advanced its cursors or started another transition.");
                    var pending = queue.CaptureIntelligentAutoMixDiagnostics().RecentStarts.Single();
                    Require(!pending.CompletionObserved && pending.CompletedStarvedReads is null,
                        "An in-progress fade was reported as completed.");
                    recoveryLeft = recovery;
                    expectedLifetimeGaps = expectedCompletedGaps = BlockSize;
                }

                incomingStream.Release.TrySetResult();
                outgoingStream?.Release.TrySetResult();
                while (progress < actualFade)
                {
                    int count = Math.Min(BlockSize, actualFade - progress);
                    // The test is the sole render owner: wait outside Read
                    // for the deliberately released real worker to publish
                    // pages, then assert the next block. No sleeps simulate gaps.
                    await WaitForPrefetch(() => firstSource!.ReadyFor(count, 1) &&
                        secondSource!.ReadyFor(count, 1), token);
                    ReadMixed(count);
                }
                var end = queue.Snapshot;
                Require(end.Current is { } current && current.Track == incoming &&
                    current.Position == actualFade && current.Deck == Deck.B && current.Speed == 1 &&
                    end.Incoming is null && !end.IsMixing,
                    "Recovered automix did not finish and promote the correct exact cursor.");

                const int continuation = 347;
                await WaitForPrefetch(() => secondSource!.ReadyFor(continuation, 1), token);
                Require(queue.Read(buffer.AsSpan(0, continuation * PlaybackFormat.Channels)) == continuation,
                    "The promoted source did not resume.");
                CheckDry(actualFade, 1, continuation);
                Require(queue.Snapshot.Current?.Position == actualFade + continuation,
                    "The promoted source repeated or skipped PCM.");
                var stats = queue.PrefetchStatistics;
                Require(stats.SilenceFrames == expectedLifetimeGaps &&
                    stats.StarvedReads == (expectedLifetimeGaps == 0 ? 0 : 1),
                    "Injected starvation did not match lifetime PCM accounting.");
                var trace = queue.CaptureIntelligentAutoMixDiagnostics();
                Require(trace.TraceCount == 1 && trace.RecentStarts.Length == 1 &&
                    trace.AlignedStarted == (expectedReason == IntelligentAutoMixStartReason.Aligned ? 1 : 0) &&
                    trace.FallbackStarted == (expectedReason == IntelligentAutoMixStartReason.Aligned ? 0 : 1),
                    "Readiness recovery recorded the wrong outcome count.");
                var row = trace.RecentStarts[0];
                Require(row.Reason == expectedReason && row.OutgoingStartFrame == start &&
                    row.ActualFadeFrames == actualFade && row.PlannedFadeFrames == fade &&
                    row.IncomingStartFrame == 0 && row.WaitedForAlignedSuccessor == waited &&
                    row.CompletionObserved && row.CompletedReplacedFrames == expectedCompletedGaps &&
                    row.CompletedStarvedReads == (expectedCompletedGaps == 0 ? 0 : 1),
                    "The traced start/completion disagrees with controlled readiness and PCM evidence.");
            }
            finally
            {
                // A failed assertion must not strand the background worker.
                incomingStream.Release.TrySetResult();
                outgoingStream?.Release.TrySetResult();
                queue.Dispose();
                if (secondSource is null) incomingStream.Dispose();
                if (firstSource is null) outgoingStream?.Dispose();
                await incomingStream.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (outgoingStream is not null)
                    await outgoingStream.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }

            void ReadGap()
            {
                Array.Fill(buffer, 1f);
                Require(queue.Read(buffer) == BlockSize && buffer.All(sample => sample == 0f),
                    "A starved block leaked PCM or returned false EOF.");
            }

            void ReadMixed(int count)
            {
                Require(queue.Read(buffer.AsSpan(0, count * PlaybackFormat.Channels)) == count,
                    "Expected real PCM after the held page was available.");
                for (int i = 0; i < count; i++)
                {
                    var (enter, leave) = HyperbolicFade.Gains((float)(progress + i) / (actualFade - 1));
                    float ramp = recoveryLeft == 0 ? 1f : (recovery - --recoveryLeft) / (float)recovery;
                    for (int channel = 0; channel < PlaybackFormat.Channels; channel++)
                    {
                        float a = Sample(start + progress + i, channel, 0) / 32768f;
                        float b = Sample(progress + i, channel, 1) / 32768f;
                        VerifySample(buffer[i * PlaybackFormat.Channels + channel], (a * leave + b * enter) * ramp);
                    }
                }
                progress += count;
            }

            void CheckDry(int frame, int source, int count)
            {
                for (int i = 0; i < count; i++)
                for (int channel = 0; channel < PlaybackFormat.Channels; channel++)
                    VerifySample(buffer[i * PlaybackFormat.Channels + channel],
                        Sample(frame + i, channel, source) / 32768f);
            }

            void VerifySample(float actual, float expected)
            {
                if (!(Math.Abs(actual - expected) <= .000002f))
                    throw new InvalidOperationException($"Readiness {scenario}: PCM mismatch at progress {progress}, {actual:R} != {expected:R}.");
            }
        }
        Console.WriteLine("OK: 3 gated automix readiness cases, exact fallback/recovery PCM, completion evidence and worker teardown.");

        static short Sample(int frame, int channel, int source) =>
            (short)((frame * (source == 0 ? 73 : 137) + channel * 1733 + source * 811) % 16381 - 8190);

        static byte[] CreateSignal(int source, int frames)
        {
            var bytes = new byte[frames * PlaybackFormat.Pcm16FrameBytes];
            for (int frame = 0; frame < frames; frame++)
            for (int channel = 0; channel < PlaybackFormat.Channels; channel++)
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(frame * PlaybackFormat.Pcm16FrameBytes + channel * 2),
                    Sample(frame, channel, source));
            return bytes;
        }
    }

    private sealed class HeldPcmStream(byte[] bytes, int heldFrame, CancellationToken token) : MemoryStream(bytes, writable: false)
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override int Read(Span<byte> buffer)
        {
            if (Position == (long)heldFrame * PlaybackFormat.Pcm16FrameBytes && Entered.TrySetResult())
                Release.Task.WaitAsync(token).GetAwaiter().GetResult();
            return base.Read(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Closed.TrySetResult();
        }
    }
}
