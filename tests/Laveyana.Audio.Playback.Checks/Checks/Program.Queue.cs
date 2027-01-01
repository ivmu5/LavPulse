using Laveyana.LavPulse.Tracks;
using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckQueueChangesDuringPreparation()
    {
        var files = Enumerable.Range(0, 4).Select(i => TrackFile.FromPath($"queue-{i}.mp3")).ToArray();
        var queue = new PlaybackQueue();
        queue.AddRange(files);

        Require(queue.Move(files[2], files[0], after: false, _ => true), "Could not reorder before a track was ready.");
        Require(queue.TryRemove(files[3], _ => true), "Could not remove a track before playback started.");
        Require(queue.Tracks.SequenceEqual(new[] { files[2], files[0], files[1] }), "Queue edits changed the wrong rows.");

        queue.SetCurrent(files[2]);
        Require(!queue.TryRemove(files[1], _ => false, refreshSuccessor: true) && queue.Tracks.Contains(files[1]),
            "A selected row was removed even though its replacement could not be set.");
        TrackFile? replacement = null;
        Require(queue.TryRemove(files[1], next =>
        {
            replacement = next;
            return true;
        }, refreshSuccessor: true) && replacement == files[0], "Removing a selected row did not restore the default successor.");
        Console.WriteLine("OK: queue edits during preparation and replacing a removed selection.");
    }

    private static void CheckQueuePublication()
    {
        var files = Enumerable.Range(0, 4).Select(i => TrackFile.FromPath($"snapshot-{i}.mp3")).ToArray();
        var queue = new PlaybackQueue();
        queue.AddRange(files);
        var original = queue.CaptureTracks();
        queue.AddRange([files[1], files[3]]);
        queue.SetCurrent(files[0]);
        Require(ReferenceEquals(original, queue.CaptureTracks()), "Playback and duplicate additions changed the row source.");

        var expectedFailure = new InvalidOperationException("Successor change failed.");
        bool FailSuccessor(TrackFile? _)
        {
            Require(ReferenceEquals(original, queue.CaptureTracks()), "A provisional row order escaped to the view.");
            throw expectedFailure;
        }

        try
        {
            queue.TryRemove(files[0], FailSuccessor, refreshSuccessor: true);
            throw new Exception("The failed remove did not propagate the original error.");
        }
        catch (InvalidOperationException failure) when (ReferenceEquals(failure, expectedFailure)) { }

        try
        {
            queue.Move(files[2], files[1], after: false, FailSuccessor);
            throw new Exception("The failed move did not propagate the original error.");
        }
        catch (InvalidOperationException failure) when (ReferenceEquals(failure, expectedFailure)) { }

        Require(queue.Tracks.SequenceEqual(files) && files.All(queue.Contains) && queue.Next == files[1] &&
            ReferenceEquals(original, queue.CaptureTracks()), "A rejected successor update changed queue order, identity or boundary.");
        Require(queue.Move(files[2], files[1], after: false, _ => true), "The move could not be retried.");
        var moved = queue.CaptureTracks();
        Require(!ReferenceEquals(moved, original) && original.SequenceEqual(files) &&
            moved.SequenceEqual([files[0], files[2], files[1], files[3]]), "The committed order was not published independently.");
        queue.Clear();
        Require(queue.CaptureTracks().Count == 0 && moved.Count == 4, "Clearing modified a previously published snapshot.");

        queue.AddRange(files);
        var snapshot = queue.CaptureTracks();
        const int iterations = 100_000;
        // Warm the same loop that records the sample, including tiered compilation.
        MeasureQueueSnapshotReads(queue, snapshot, iterations);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long bytes = MeasureQueueSnapshotReads(queue, snapshot, iterations);
        Console.WriteLine($"Queue snapshot sample: {iterations:N0} reads in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} managed bytes.");
        Require(bytes == 0, "Reading an unchanged queue snapshot allocated managed memory.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static long MeasureQueueSnapshotReads(PlaybackQueue queue, IReadOnlyList<TrackFile> snapshot, int iterations)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
            if (!ReferenceEquals(snapshot, queue.CaptureTracks())) throw new Exception("A stable snapshot changed.");
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void CheckQueueClear()
    {
        var files = Enumerable.Range(0, 3).Select(i => TrackFile.FromPath($"clear-{i}.mp3")).ToArray();
        var queue = new PlaybackQueue();
        queue.AddRange(files);
        queue.SetCurrent(files[0]);
        queue.Clear();
        Require(queue.Tracks.Count == 0 && files.All(file => !queue.Contains(file)) &&
            queue.Current == files[0] && queue.Next is null && queue.Previous is null && queue.GetUpcoming(10).Length == 0,
            "Clearing the queue left rows or lost the active track.");

        queue.AddRange([files[2]]);
        queue.SetCurrent(files[1]); // A mix that was already playing finishes after clear.
        Require(queue.Current == files[1] && !queue.Contains(files[1]) &&
            queue.Next == files[2] && queue.GetUpcoming(10).SequenceEqual(files[2..]),
            "Completing a mix after clear skipped the first newly queued track.");
        queue.AddRange([files[1]]);
        Require(queue.Tracks.SequenceEqual([files[1], files[2]]) && queue.Next == files[2],
            "A detached track could not be added back before its successor.");

        var unloaded = new PlaybackQueue();
        unloaded.AddRange(files);
        unloaded.Clear();
        unloaded.AddRange(files);
        Require(unloaded.Current is null && unloaded.Next == files[0] && unloaded.Tracks.SequenceEqual(files),
            "Clearing before playback left an invalid boundary or stale membership.");
        Console.WriteLine("OK: queue clear, detached playback boundary, and adding tracks again.");
    }



    private static async Task CheckQueueAnalysisLookahead()
    {
        var files = Enumerable.Range(0, 15).Select(i => TrackFile.FromPath($"queue-{i}.mp3")).ToArray();
        var queue = new PlaybackQueue();
        queue.AddRange(files);
        queue.SetCurrent(files[0]);
        Require(queue.GetUpcoming(10).SequenceEqual(files[1..11]), "Lookahead must start after the current track.");

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prepared = new System.Collections.Concurrent.ConcurrentDictionary<TrackFile, bool>();
        var order = new List<TrackFile>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var analysis = new QueueTrackAnalysis(prepared.ContainsKey, async file =>
        {
            order.Add(file);
            if (file == files[1])
            {
                started.SetResult();
                await release.Task.WaitAsync(stop.Token);
            }
            if (file == files[3]) throw new InvalidDataException("Damaged MP3.");
            prepared[file] = true;
        }, () => { }, stop.Token);

        var first = analysis.Update(queue.GetUpcoming(10), allowed: true, pcmLookahead: 10, analysisLookahead: 0)!;
        await started.Task.WaitAsync(stop.Token);
        Require(queue.TryRemove(files[2], _ => true), "Could not remove a pending track.");
        Require(analysis.Update(queue.GetUpcoming(10), allowed: false, pcmLookahead: 10, analysisLookahead: 0) is null, "A second worker started.");
        release.SetResult();
        await ObserveAsync(analysis, first, stop.Token);
        Require(order.SequenceEqual(files[1..2]), "A new decode started after the background execution window expired.");

        var resumed = analysis.Update(queue.GetUpcoming(10), allowed: true, pcmLookahead: 10, analysisLookahead: 0)!;
        await ObserveAsync(analysis, resumed, stop.Token);
        Require(order.SequenceEqual(new[] { files[1] }.Concat(files[3..12])),
            "Lookahead ignored a removal, skipped viable tracks after an error, or exceeded ten positions.");
        Require(analysis.Update(queue.GetUpcoming(10), allowed: true, pcmLookahead: 10, analysisLookahead: 0) is null, "Prepared or failed tracks were scheduled again.");

        queue.SetCurrent(files[3]);
        Require(queue.TryRemove(files[3], _ => true), "Could not remove the playing row.");
        Require(queue.GetUpcoming(10).SequenceEqual(files[4..14]), "Lookahead lost the detached playback boundary.");
        await ObserveAsync(analysis, analysis.Update(queue.GetUpcoming(10), allowed: true, pcmLookahead: 10, analysisLookahead: 0)!, stop.Token);
        Require(order.TakeLast(2).SequenceEqual(files[12..14]) && !prepared.ContainsKey(files[14]),
            "Advancing the queue did not refill only the new lookahead positions.");
        Console.WriteLine("OK: rolling queue analysis, background pause and resume, and failed-track isolation.");
    }

    /// <summary>Switching directly to any track changes the history boundary, not the playlist order.</summary>
    private static void CheckQueuePreservesOrderOnDirectSelection()
    {
        var files = Enumerable.Range(0, 6).Select(i =>
            TrackFile.FromPath(Path.Combine("unused", $"queue-{i}.mp3"))).ToArray();
        var queue = new PlaybackQueue();
        queue.AddRange(files);
        queue.SetCurrent(files[0]);
        Require(queue.Next == files[1], "The initial successor is incorrect.");

        // Simulate clicking a later row and completing the transition.
        queue.SetCurrent(files[4]);
        Require(queue.Tracks.SequenceEqual(files), "Selecting a later track reordered the queue.");
        Require(queue.PlayedCount == 4 && queue.Next == files[5], "History boundary moved incorrectly.");

        // Clicking a gray row plays it again, leaving every later row upcoming.
        queue.SetCurrent(files[1]);
        Require(queue.Tracks.SequenceEqual(files), "Replaying history reordered the queue.");
        Require(queue.PlayedCount == 1 && queue.Previous == files[0] && queue.Next == files[2],
            "Replaying history did not restore the proper gray/upcoming boundary.");

        var outside = TrackFile.FromPath(Path.Combine("unused", "recommendation.mp3"));
        queue.SetRecommendedCurrent(outside);
        Require(queue.Current == outside && queue.Tracks.SequenceEqual(files) && queue.Next == files[2],
            "Playing a library recommendation changed the regular queue or lost its resume boundary.");
        queue.SetRecommendedCurrent(TrackFile.FromPath(Path.Combine("unused", "recommendation2.mp3")));
        Require(queue.Next == files[2], "A second external recommendation moved the ordinary queue boundary.");
    }


    private static async Task ObserveAsync(QueueTrackAnalysis analysis, Task work, CancellationToken token)
    {
        await work.WaitAsync(token);
        Require(analysis.TryAcknowledgeCompletion(work), "A completed worker could not be acknowledged.");
    }
}
