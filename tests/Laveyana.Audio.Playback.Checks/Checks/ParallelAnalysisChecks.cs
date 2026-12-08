using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

internal static class ParallelAnalysisChecks
{
    public static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            TrackWaveform.Analyze(new ToneSource(sampleRate:44100), timeout.Token);
            throw new InvalidOperationException("A noncanonical PCM rate was accepted.");
        }
        catch (ArgumentException ex) when (ex.ParamName == "source") { }
        await Task.Run(() =>
        {
            var serial = TrackWaveform.Analyze(new ToneSource(), timeout.Token);
            var parallel = TrackWaveform.Analyze(new ToneSource(), timeout.Token, null, parallelKey: true);
            Require(serial.TotalFrames == parallel.TotalFrames &&
                serial.FramesPerPoint == parallel.FramesPerPoint && serial.Points.SequenceEqual(parallel.Points) &&
                serial.MusicalKey == parallel.MusicalKey &&
                serial.MusicProfile!.LocalKeys.SequenceEqual(parallel.MusicProfile!.LocalKeys) &&
                serial.MusicProfile.Energy.SequenceEqual(parallel.MusicProfile.Energy) &&
                serial.MusicProfile.Loudness!.IntegratedLufs == parallel.MusicProfile.Loudness!.IntegratedLufs &&
                serial.MusicProfile.Loudness.ShortTerm.SequenceEqual(parallel.MusicProfile.Loudness.ShortTerm) &&
                serial.MusicProfile.Loudness.SamplePeakDbfs == parallel.MusicProfile.Loudness.SamplePeakDbfs &&
                serial.MusicProfile.LocalKeys[^1].EndFrame == serial.TotalFrames &&
                serial.MusicProfile.LocalKeys[^1].Key is null &&
                serial.Rhythm!.BeatFrames.SequenceEqual(parallel.Rhythm!.BeatFrames) &&
                serial.Rhythm.PredictedBeatFrames.SequenceEqual(parallel.Rhythm.PredictedBeatFrames),
                "Parallel analysis changed ordered PCM evidence.");
            using var pipeline = new ParallelKeyAnalysis((_, _, _) => throw new InvalidDataException("worker fault"),
                () => null, timeout.Token);
            try
            {
                for (int i = 0; i < 32; i++) pipeline.Submit(new float[32]);
                pipeline.CompleteInput();
            }
            catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
            try { pipeline.Join(); throw new InvalidOperationException("Worker fault was hidden."); }
            catch (InvalidDataException ex) when (ex.Message == "worker fault") { }
        }, timeout.Token).WaitAsync(timeout.Token);

        // Cancellation must release a producer blocked on a full buffer,
        // and disposal must wait for the consumer before returning pooled PCM.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var entered = new ManualResetEventSlim();
        using var full = new ManualResetEventSlim();
        using var pipeline2 = new ParallelKeyAnalysis((_, _, token) =>
        {
            entered.Set();
            token.WaitHandle.WaitOne();
            token.ThrowIfCancellationRequested();
        }, () => null, cancellation.Token);
        var producer = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 32; i++)
                {
                    pipeline2.Submit(new float[32]);
                    if (i == ParallelKeyAnalysis.Capacity) full.Set();
                }
                throw new InvalidOperationException("A full buffer ignored cancellation.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        });
        try
        {
            Require(entered.Wait(TimeSpan.FromSeconds(5)), "The key worker did not start.");
            Require(full.Wait(TimeSpan.FromSeconds(5)), "The bounded buffer did not fill.");
        }
        finally
        {
            cancellation.Cancel();
            await producer;
        }
        try { pipeline2.Join(); throw new InvalidOperationException("The consumer ignored cancellation."); }
        catch (OperationCanceledException) { }

        // Source failure must not strand the consumer waiting for more PCM.
        await Task.Run(() =>
        {
            try
            {
                TrackWaveform.Analyze(new ToneSource(fail: true), timeout.Token, null, parallelKey: true);
                throw new InvalidOperationException("Decoder fault was hidden.");
            }
            catch (IOException ex) when (ex.Message == "decoder fault") { }
        }).WaitAsync(timeout.Token);
        await CheckTrackGatesAsync(timeout.Token);
        await CheckScanResourceOrderAsync(timeout.Token);
        await CheckPriorityAdmissionAsync(timeout.Token);
        await CheckSlotLifecycleAsync(timeout.Token);
        await CheckSharedComputeBudgetAsync(timeout.Token);
        await CheckPrioritizedComputeAsync(timeout.Token);
        int submitted = 0;
        using (var emptyPipeline = new ParallelKeyAnalysis((_, _, _) => Interlocked.Increment(ref submitted), () => null, timeout.Token))
        {
            emptyPipeline.Submit([]);
            emptyPipeline.CompleteInput();
            emptyPipeline.Join();
            emptyPipeline.Dispose();
            emptyPipeline.Dispose();
            Require(submitted == 0, "Empty PCM was transferred to the worker.");
            try { emptyPipeline.Submit([0,0]); throw new InvalidOperationException("Disposed worker accepted PCM."); }
            catch (ObjectDisposedException) { }
        }
        Console.WriteLine("OK: two-lane analysis equivalence, bounded buffer, consumer and producer failures, cancellation and track identity.");
    }

    private static async Task CheckTrackGatesAsync(CancellationToken token)
    {
        var gates = new TrackOperationGates();
        var first = TrackFile.FromPath("same-track.mp3");
        var second = TrackFile.FromPath(Path.GetFullPath("same-track.mp3"));
        var other = TrackFile.FromPath("other-track.mp3");
        using (var lease = await gates.AcquireAsync(first, token))
        {
            using var independent = await gates.AcquireAsync(other, token);
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
            var waiting = gates.AcquireAsync(second, cancelled.Token).AsTask();
            Require(!waiting.IsCompleted, "Different TrackFile instances for the same path did not serialize.");
            cancelled.Cancel();
            try
            {
                using var unexpected = await waiting;
                throw new InvalidOperationException("Cancelled track-gate wait succeeded.");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        }
        using (var next = await gates.AcquireAsync(second, token)) { }
        Require(gates.ActiveKeys == 0, "Track-gate entries leaked after cancellation or release.");
    }

    private static async Task CheckScanResourceOrderAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        var gates = new TrackOperationGates();
        var file = TrackFile.FromPath("resource-order.mp3");
        var alias = TrackFile.FromPath(Path.GetFullPath("resource-order.mp3"));
        var other = TrackFile.FromPath("resource-independent.mp3");

        using var occupied = await slots.AcquireAuxiliaryAsync(token);
        var scan = gates.AcquireScanAsync(slots, file, token).AsTask();
        Require(!scan.IsCompleted && gates.ActiveKeys == 0,
            "A scan waiting for compute pinned the track needed for playback.");
        using var preparation = await gates.AcquireAsync(alias, token);
        await slots.AcquireAsync(false, token);
        try
        {
            // The first scan cannot get its track. A different scan must
            // nevertheless get the ordinary slot while preparation is active.
            var independent = gates.AcquireScanAsync(slots, other, token).AsTask();
            occupied.Dispose();
            using (var admitted = await independent.WaitAsync(token))
            {
                Require(!scan.IsCompleted && slots.UsageSnapshot().OrdinaryActive == 1,
                    "A busy track held ordinary admission or bypassed its gate.");
            }
            preparation.Dispose();
            using (var admitted = await scan.WaitAsync(token))
                Require(slots.UsageSnapshot().Scans == 1, "The original scan lost admission after retry.");
        }
        finally { slots.Release(false); }

        // Cancellation in the compute queue must leave no track-gate entries.
        using (var busy = await slots.AcquireAuxiliaryAsync(token))
        using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var pending = gates.AcquireScanAsync(slots, file, cancelled.Token).AsTask();
            cancelled.Cancel();
            try { using var unexpected = await pending; throw new InvalidOperationException("Cancelled scan admitted."); }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
            Require(gates.ActiveKeys == 0 && slots.UsageSnapshot().WaitingOrdinary == 0,
                "Cancellation while waiting for compute leaked a track or waiter.");
        }

        // Cancellation while waiting for the track must not consume compute.
        using (var pinned = await gates.AcquireAsync(alias, token))
        using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var pending = gates.AcquireScanAsync(slots, file, cancelled.Token).AsTask();
            using (var independent = await gates.AcquireScanAsync(slots, other, token))
                Require(!pending.IsCompleted, "Scan entered a pinned track.");
            cancelled.Cancel();
            try { using var unexpected = await pending; throw new InvalidOperationException("Cancelled track wait admitted."); }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        }
        Require(gates.ActiveKeys == 0 && slots.UsageSnapshot().OrdinaryActive == 0 &&
            slots.UsageSnapshot().WaitingOrdinary == 0, "Combined admission leaked resources.");
    }

    private static async Task CheckPriorityAdmissionAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        await slots.AcquireAsync(false, token);
        await slots.AcquireAsync(false, token);
        var scan = slots.AcquireAsync(true, token).AsTask();
        var preparations = Enumerable.Range(0, 4).Select(_ => slots.AcquireAsync(false, token).AsTask()).ToArray();
        Require(!slots.TryAcquireHelper(8), "An optional CPU lane overtook pending playback preparation.");

        for (int i = 0; i < 3; i++)
        {
            slots.Release(false);
            await preparations[i].WaitAsync(token);
            Require(!scan.IsCompleted && !preparations[i + 1].IsCompleted,
                "Decoder grants lost FIFO priority or exceeded capacity.");
        }

        slots.Release(false);
        await scan.WaitAsync(token);
        Require(!preparations[3].IsCompleted, "An eligible scan starved behind preparations.");
        slots.Release(true);
        await preparations[3].WaitAsync(token);
        slots.Release(false);
        slots.Release(false);
    }

    private static async Task CheckSlotLifecycleAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        try { slots.SetParallelism(0); throw new InvalidOperationException("Zero decoder limit accepted."); }
        catch (ArgumentOutOfRangeException) { }
        try { slots.Release(true); throw new Exception("Unmatched scan release accepted."); }
        catch (InvalidOperationException) { }
        await slots.AcquireAsync(true, token);
        try { slots.Release(false); throw new Exception("Unmatched preparation release accepted."); }
        catch (InvalidOperationException) { }
        await slots.AcquireAsync(false, token); // reserved playback slot
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var blocked = slots.AcquireAsync(true, cancelled.Token).AsTask();
        Require(!blocked.IsCompleted, "Decoder limit was exceeded.");
        cancelled.Cancel();
        try { await blocked; throw new InvalidOperationException("Cancelled slot wait succeeded."); }
        catch (OperationCanceledException) { }
        slots.Release(false);
        slots.Release(true);
        await slots.AcquireAsync(true, token);
        slots.Release(true);
    }

    private static async Task CheckSharedComputeBudgetAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        using var auxiliary = await slots.AcquireAuxiliaryAsync(token);
        Require(slots.UsageSnapshot().OrdinaryActive == 1 && !slots.TryAcquireHelper(8),
            "An auxiliary job failed to consume the shared budget.");
        var scan = slots.AcquireAsync(true, token).AsTask();
        Require(!scan.IsCompleted, "Scan exceeded the shared budget.");
        await slots.AcquireAsync(false, token); // PCM reserve must remain available.
        var secondPreparation = slots.AcquireAsync(false, token).AsTask();
        Require(!secondPreparation.IsCompleted, "Only one preparation may use the reserve.");

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pendingAux = slots.AcquireAuxiliaryAsync(cancelled.Token).AsTask();
        cancelled.Cancel();
        try
        {
            using var unexpected = await pendingAux;
            throw new InvalidOperationException("Cancelled auxiliary request was admitted.");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }

        auxiliary.Dispose();
        auxiliary.Dispose(); // A second disposal must not release another task.
        await secondPreparation.WaitAsync(token);
        Require(!scan.IsCompleted, "Scan bypassed the ordinary budget occupied by preparation.");
        slots.Release(false);
        await scan.WaitAsync(token);
        slots.Release(true);
        slots.Release(false);

        slots.SetParallelism(3);
        await slots.AcquireAsync(true, token);
        await slots.AcquireAsync(true, token);
        Require(slots.TryAcquireHelper(8), "A free ordinary lane did not admit the optional helper.");
        var thumbnail = slots.AcquireAuxiliaryAsync(token).AsTask();
        Require(!thumbnail.IsCompleted, "Optional helper escaped compute accounting.");
        slots.SetParallelism(1);
        await slots.AcquireAsync(false, token); // must not wait behind three existing lanes
        slots.ReleaseHelper();
        slots.Release(true);
        Require(!thumbnail.IsCompleted, "Budget decrease admitted an auxiliary task too early.");
        slots.Release(true);
        using (var granted = await thumbnail.WaitAsync(token))
        {
            Require(slots.UsageSnapshot().OrdinaryActive == 1, "Released slots were not accounted for.");
        }
        slots.Release(false);
        var usage = slots.UsageSnapshot();
        Require(usage.OrdinaryActive == 0 && usage.Preparations == 0 && usage.WaitingOrdinary == 0 &&
            usage.WaitingPreparations == 0, "Compute slots remained occupied after all work completed.");
        Console.WriteLine("OK: shared compute accounting, PCM reserve, helper, cancellation and live reduction.");
    }

    private static async Task CheckPrioritizedComputeAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        await slots.AcquireAsync(true, token);
        var bulk = slots.AcquireAsync(true, token).AsTask();
        var priority = Enumerable.Range(0, 4)
            .Select(_ => slots.AcquireAuxiliaryAsync(token, prioritized: true).AsTask()).ToArray();
        Require(slots.UsageSnapshot().WaitingPriority == 4 && !slots.TryAcquireHelper(8),
            "Priority requests were not accounted for or were bypassed by a helper.");
        await slots.AcquireAsync(false, token); // PCM reserve must remain independent.
        slots.Release(true);
        for (int i = 0; i < 3; i++)
        {
            using var lease = await priority[i].WaitAsync(token);
            Require(!bulk.IsCompleted && !priority[i + 1].IsCompleted,
                "Priority FIFO or shared capacity was violated.");
        }
        await bulk.WaitAsync(token);
        Require(!priority[3].IsCompleted, "Bulk work starved behind prioritized requests.");
        slots.Release(true);
        using (var last = await priority[3].WaitAsync(token)) { }
        slots.Release(false);
        Require(slots.UsageSnapshot().OrdinaryActive == 0, "Prioritized admission leaked a slot.");

        await slots.AcquireAsync(true, token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var request = slots.AcquireAuxiliaryAsync(cancelled.Token, prioritized: true).AsTask();
        cancelled.Cancel();
        try { using var unexpected = await request; throw new InvalidOperationException("Cancelled priority was admitted."); }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        Require(slots.UsageSnapshot().WaitingPriority == 0, "Cancellation leaked a priority waiter.");
        slots.Release(true);
    }

    private sealed class ToneSource(bool fail = false, int sampleRate = 48000) : IPcmSource
    {
        private int _position;
        public int SampleRate => sampleRate;
        public int Read(Span<float> destination)
        {
            if (fail && _position >= 16384) throw new IOException("decoder fault");
            int frames = Math.Min(destination.Length / 2, 48000 * 6 - _position);
            for (int i = 0; i < frames; i++, _position++)
            {
                double t = _position / 48000d;
                float sample = (float)(.2 * Math.Sin(Math.Tau * 261.6256 * t) +
                    .15 * Math.Sin(Math.Tau * 329.6276 * t) + .15 * Math.Sin(Math.Tau * 391.9954 * t));
                destination[i * 2] = sample;
                destination[i * 2 + 1] = -sample;
            }
            return frames;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
