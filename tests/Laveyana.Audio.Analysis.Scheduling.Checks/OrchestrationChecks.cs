using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.Audio.Playback;

internal static class OrchestrationChecks
{
    internal static async Task RunAsync()
    {
        await CheckInterruptedQueueAnalysis();
        await CheckCompactAnalysisPassAsync();
        await CheckQueueOwnershipAsync();
        await CheckBatchLifecycleAsync();
        await CheckSkipRetirementRaceAsync();
        Console.WriteLine("OK: independent orchestration ownership, lookahead and scan cancellation.");
    }

    private static async Task CheckInterruptedQueueAnalysis()
    {
        var file = TrackFile.FromPath("interrupted.mp3");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int attempts = 0;
        bool prepared = false;
        var analysis = new QueueTrackAnalysis(_ => prepared, _ =>
        {
            if (++attempts == 1) return Task.FromCanceled(new CancellationToken(canceled: true));
            prepared = true;
            return Task.CompletedTask;
        }, () => { }, stop.Token);

        await ObserveAsync(analysis, analysis.Update([file], allowed: true, pcmLookahead: 1, analysisLookahead: 0)!, stop.Token);
        Require(prepared && attempts == 2, "A superseded foreground decode prevented the background retry.");
        attempts = 0;
        var cancelled = new QueueTrackAnalysis(_ => false, _ =>
        {
            attempts++;
            return Task.FromCanceled(new CancellationToken(true));
        }, () => { }, stop.Token);
        await ObserveAsync(cancelled, cancelled.Update([file], true, 1, 0)!, stop.Token);
        Require(attempts == 3 && cancelled.Update([file], true, 1, 0) is null,
            "Persistent cancellation caused unbounded retry.");
        var missing = new QueueTrackAnalysis(_ => false, _ => Task.CompletedTask, () => { }, stop.Token);
        await ObserveAsync(missing, missing.Update([file], true, 1, 0)!, stop.Token);
        Require(missing.Update([file], true, 1, 0) is null,
            "A missing published preparation caused unbounded retry.");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ready = false;
        var progressFailure = new QueueTrackAnalysis(_ => ready, async _ =>
        {
            await completed.Task.ConfigureAwait(false);
            ready = true;
        }, () => { completed.TrySetResult(); throw new InvalidOperationException("progress callback fault"); }, stop.Token);
        await ObserveAsync(progressFailure, progressFailure.Update([file], true, 1, 0)!, stop.Token);
        Require(ready && progressFailure.Update([file], true, 1, 0) is null,
            "A failing progress observer abandoned the active preparation.");
        // The scheduler owns the supplied array across asynchronous work.
        var mutable = new[] { file, TrackFile.FromPath("second-owned.mp3") };
        var expectedSecond = mutable[1];
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedFiles = new System.Collections.Concurrent.ConcurrentDictionary<TrackFile,bool>();
        var owned = new QueueTrackAnalysis(completedFiles.ContainsKey, async next =>
        {
            if (next == file) { firstEntered.TrySetResult(); await releaseFirst.Task.WaitAsync(stop.Token); }
            completedFiles[next] = true;
        }, () => {}, stop.Token);
        var ownedWork = owned.Update(mutable,true,2,0)!;
        await firstEntered.Task.WaitAsync(stop.Token);
        mutable[1] = TrackFile.FromPath("unexpected.mp3");
        releaseFirst.TrySetResult();
        await ownedWork.WaitAsync(stop.Token);
        Require(owned.TryAcknowledgeCompletion(ownedWork), "Owned worker could not be acknowledged.");
        Require(completedFiles.ContainsKey(expectedSecond) && !completedFiles.ContainsKey(mutable[1]),
            "Mutating the caller array changed the active scheduler snapshot.");
        bool pcmReady=false;
        int scanAttempts=0;
        var separate=new QueueTrackAnalysis(_=>pcmReady,_=>{pcmReady=true;return Task.CompletedTask;},
            ()=>{},stop.Token,_=>false,_=>{scanAttempts++;return Task.FromException(new IOException("compact failure"));});
        await ObserveAsync(separate, separate.Update([file],true,0,1)!, stop.Token);
        await ObserveAsync(separate, separate.Update([file],true,1,1)!, stop.Token);
        Require(pcmReady&&scanAttempts==1,"A failed compact scan blocked PCM preparation.");
        Console.WriteLine("OK: background analysis retries, bounded cancellation, missing results and progress isolation.");
    }

    private static async Task CheckCompactAnalysisPassAsync()
    {
        var queue = Enumerable.Range(0, 515).Select(i => TrackFile.FromPath($"compact-{i}.mp3")).ToArray();
        var analyzed = queue[..512].ToHashSet();
        var order = new List<TrackFile>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var analysis = new QueueTrackAnalysis(_ => false, _ => Task.CompletedTask, () => { }, stop.Token,
            analyzed.Contains, file => { order.Add(file); analyzed.Add(file); return Task.CompletedTask; });

        Require(analysis.Update(queue[..100], true, 0, 100) is null,
            "Compact analysis escaped its configured horizon.");
        await ObserveAsync(analysis, analysis.Update(queue[510..], true, 0, 3)!, stop.Token);
        Require(order.SequenceEqual(new[] { queue[512] }) && !analyzed.Contains(queue[513]),
            "Compact analysis did not stop at the horizon.");
        await ObserveAsync(analysis, analysis.Update(queue[510..], true, 0, 5)!, stop.Token);
        Require(order.SequenceEqual(queue[^3..]), "Expanding the horizon did not resume analysis.");
        analyzed.Remove(queue[510]);
        await ObserveAsync(analysis, analysis.Update(queue[510..], true, 0, 3)!, stop.Token);
        Require(ReferenceEquals(order[^1], queue[510]), "A fresh pass skipped invalidated analysis.");
        Console.WriteLine("OK: bounded compact analysis, horizon changes and invalidation.");
    }

    private static async Task CheckQueueOwnershipAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = TrackFile.FromPath("owned-first.mp3");
        var second = TrackFile.FromPath("owned-second.mp3");
        var prepared = new System.Collections.Concurrent.ConcurrentDictionary<TrackFile, bool>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analysis = new QueueTrackAnalysis(prepared.ContainsKey, async file =>
        {
            if (file == first)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(timeout.Token);
            }
            prepared[file] = true;
        }, () => { }, timeout.Token);
        var old = analysis.Update([first], true, 1, 0)!;
        await entered.Task.WaitAsync(timeout.Token);
        Require(!analysis.TryAcknowledgeCompletion(old) && analysis.IsRunning,
            "An unfinished worker was released.");
        release.TrySetResult();
        await old.WaitAsync(timeout.Token);
        Require(analysis.IsRunning && analysis.Update([second], true, 1, 0) is null,
            "A new worker bypassed the observer handshake.");
        Require(analysis.TryAcknowledgeCompletion(old) && !analysis.IsRunning,
            "Completed ownership was not released.");
        var replacement = analysis.Update([second], true, 1, 0)!;
        Require(!analysis.TryAcknowledgeCompletion(old) && analysis.IsRunning,
            "A stale acknowledgment released the replacement.");
        await ObserveAsync(analysis, replacement, timeout.Token);
        Require(prepared.ContainsKey(second) && !analysis.IsRunning,
            "Queue changes during worker exit were lost.");
    }

    private static async Task CheckBatchLifecycleAsync()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var first = TrackFile.FromPath("batch-first.mp3");
        var second = TrackFile.FromPath("batch-second.mp3");
        TrackFile[] files = [first, second];
        using var batch = new AnalysisScanBatch(1, default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var visited = new List<TrackFile>();
        var run = batch.RunAsync(files, async (file, token) =>
        {
            visited.Add(file);
            if (file == first)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return true;
        }, (_, _, _) => { }, _ => { });
        try
        {
            await entered.Task.WaitAsync(timeout);
            files[1] = TrackFile.FromPath("unowned.mp3");
            var overlapping = batch.RunAsync([second], (_, _) => Task.FromResult(true), (_, _, _) => { }, _ => { });
            try
            {
                await overlapping.WaitAsync(timeout);
                throw new Exception("Overlapping scan was admitted.");
            }
            catch (InvalidOperationException) { }
        }
        finally { release.TrySetResult(); }
        Require(await run.WaitAsync(timeout) == (2, 0, 0) && visited.SequenceEqual([first, second]),
            "Input mutation or an overlapping pass changed the admitted scan.");
        // Sequential reuse remains valid until stop or disposal.
        Require(await batch.RunAsync([second], (_, _) => Task.FromResult(true), (_, _, _) => { }, _ => { }) == (1, 0, 0),
            "A completed batch could not be reused.");

        var draining = new AnalysisScanBatch(1, default);
        var canExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new List<AnalysisScanResult>();
        var active = draining.RunAsync([first, second], async (file, token) =>
        {
            Require(file == first, "A new scan started during disposal.");
            using var registration = token.Register(() => stopObserved.TrySetResult());
            await canExit.Task;
            token.ThrowIfCancellationRequested();
            return true;
        }, (_, _, _) => { }, _ => { }, finishedRow: results.Add);
        try
        {
            draining.Dispose();
            await stopObserved.Task.WaitAsync(timeout);
            Require(!active.IsCompleted, "Disposal abandoned a live scan.");
        }
        finally { canExit.TrySetResult(); }
        Require(await active.WaitAsync(timeout) == (0, 0, 0) &&
            results.Single().Outcome == AnalysisScanOutcome.Stopped,
            "Disposal did not drain stopped work or started another scan.");
        draining.Dispose();
        draining.Skip(first);
        draining.Stop();
        try
        {
            await draining.RunAsync([first], (_, _) => Task.FromResult(true), (_, _, _) => { }, _ => { });
            throw new Exception("Disposed batch admitted work.");
        }
        catch (ObjectDisposedException) { }
    }

    private static async Task CheckSkipRetirementRaceAsync()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var file = TrackFile.FromPath("skip-retirement.mp3");
        using var batch = new AnalysisScanBatch(1, default);
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseCallback = new ManualResetEventSlim();
        var canExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = batch.RunAsync([file], async (_, token) =>
        {
            // Deliberately leave this registration owned by the scan token source.
            // Its callback remains in flight while the scan result is retired.
            token.Register(() =>
            {
                callbackEntered.TrySetResult();
                if (!releaseCallback.Wait(timeout)) throw new TimeoutException("Cancellation callback did not exit.");
            });
            await canExit.Task;
            token.ThrowIfCancellationRequested();
            return true;
        }, (_, _, _) => { }, _ => { });
        var skip = Task.Run(() => batch.Skip(file));
        try
        {
            await callbackEntered.Task.WaitAsync(timeout);
            canExit.TrySetResult();
            Require(await run.WaitAsync(timeout) == (0, 1, 0),
                "A concurrent skip lost the row outcome or blocked retirement.");
        }
        finally
        {
            canExit.TrySetResult();
            releaseCallback.Set();
            await skip.WaitAsync(timeout);
        }
        batch.Skip(file);
        Require(await batch.RunAsync([file], (_, _) => Task.FromResult(true), (_, _, _) => { }, _ => { }) == (1, 0, 0),
            "A retired skip corrupted a subsequent pass.");
    }

    private static async Task ObserveAsync(QueueTrackAnalysis analysis, Task work, CancellationToken token)
    {
        await work.WaitAsync(token);
        Require(analysis.TryAcknowledgeCompletion(work), "A completed worker could not be acknowledged.");
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
