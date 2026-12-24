using Laveyana.Audio.Analysis.Scheduling;
using Laveyana.Audio.Playback;

internal static class SchedulingChecks
{
    internal static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await CheckTrackGatesAsync(timeout.Token);
        await CheckScanResourceOrderAsync(timeout.Token);
        await CheckPriorityAdmissionAsync(timeout.Token);
        await CheckSlotLifecycleAsync(timeout.Token);
        await CheckSharedComputeBudgetAsync(timeout.Token);
        await CheckPrioritizedComputeAsync(timeout.Token);
        await CheckAdaptiveComputePressureAsync(timeout.Token);
        Console.WriteLine("OK: independent compute leases, reservation, fairness, resizing, cancellation, track identity and pressure.");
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
        var provider = TrackFile.FromStream("source.mp3", () => Task.FromResult<Stream>(new MemoryStream()));
        var equal = provider with { };
        using (var original = await gates.AcquireAsync(provider, token))
        using (var independent = await gates.AcquireAsync(equal, token))
        {
            var waiting = gates.AcquireAsync(provider, token).AsTask();
            Require(!waiting.IsCompleted && gates.ActiveKeys == 2,
                "Provider-only tracks were keyed by value rather than source identity.");
            original.Dispose();
            using var next = await waiting.WaitAsync(token);
        }
        Require(gates.ActiveKeys == 0, "Provider track-gate entries leaked.");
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
        using var reserved = await slots.AcquirePreparationAsync(token);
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
        finally { reserved.Dispose(); }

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
        using var first = await slots.AcquirePreparationAsync(token);
        using var second = await slots.AcquirePreparationAsync(token);
        var scan = slots.AcquireScanAsync(token).AsTask();
        var preparations = Enumerable.Range(0, 4)
            .Select(_ => slots.AcquirePreparationAsync(token).AsTask()).ToArray();
        Require(slots.TryAcquireHelper(8) is null, "An optional CPU lane overtook pending playback preparation.");
        IDisposable current = first;
        for (int i = 0; i < 3; i++)
        {
            current.Dispose();
            current = await preparations[i].WaitAsync(token);
            Require(!scan.IsCompleted && !preparations[i + 1].IsCompleted,
                "Preparation grants lost FIFO priority or exceeded capacity.");
        }
        current.Dispose();
        using (var ordinary = await scan.WaitAsync(token))
            Require(!preparations[3].IsCompleted, "An eligible scan starved behind preparations.");
        using var last = await preparations[3].WaitAsync(token);
        second.Dispose();
        last.Dispose();
        Require(slots.UsageSnapshot().OrdinaryActive == 0 && slots.UsageSnapshot().Preparations == 0,
            "Preparation fairness test leaked an admission.");
    }

    private static async Task CheckSlotLifecycleAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        Throws<ArgumentOutOfRangeException>(() => slots.SetParallelism(0));
        Throws<ArgumentOutOfRangeException>(() => slots.SetParallelism(int.MaxValue));
        var old = slots.ParallelismSnapshot();
        slots.SetParallelism(1);
        Require(!old.Changed!.IsCompleted, "An unchanged limit invalidated its snapshot.");
        slots.SetParallelism(2);
        Require(old.Changed.IsCompleted, "A changed limit did not invalidate its snapshot.");
        slots.SetParallelism(1);

        using var scan = await slots.AcquireScanAsync(token);
        using var preparation = await slots.AcquirePreparationAsync(token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var blocked = slots.AcquireScanAsync(cancelled.Token).AsTask();
        Require(!blocked.IsCompleted, "Decoder limit was exceeded.");
        cancelled.Cancel();
        await ExpectCancellationAsync(blocked);
        await ExpectCancellationAsync(slots.AcquireAuxiliaryAsync(cancelled.Token).AsTask());

        preparation.Dispose();
        preparation.Dispose();
        Require(slots.UsageSnapshot().Scans == 1 && slots.UsageSnapshot().Preparations == 0,
            "A repeated preparation disposal freed a different owner's scan.");
        scan.Dispose();
        using var next = await slots.AcquireScanAsync(token);
        scan.Dispose();
        Require(slots.UsageSnapshot().Scans == 1 && slots.UsageSnapshot().WaitingOrdinary == 0,
            "An old lease released a new scan or cancellation leaked a waiter.");
    }

    private static async Task CheckSharedComputeBudgetAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        using var auxiliary = await slots.AcquireAuxiliaryAsync(token);
        Require(slots.UsageSnapshot().OrdinaryActive == 1 && slots.TryAcquireHelper(8) is null,
            "An auxiliary job failed to consume the shared budget.");
        var scan = slots.AcquireScanAsync(token).AsTask();
        Require(!scan.IsCompleted, "Scan exceeded the shared budget.");
        using var first = await slots.AcquirePreparationAsync(token);
        var secondPreparation = slots.AcquirePreparationAsync(token).AsTask();
        Require(!secondPreparation.IsCompleted, "Only one preparation may use the reserve.");

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pendingAux = slots.AcquireAuxiliaryAsync(cancelled.Token).AsTask();
        cancelled.Cancel();
        await ExpectCancellationAsync(pendingAux);
        auxiliary.Dispose();
        auxiliary.Dispose();
        using var second = await secondPreparation.WaitAsync(token);
        Require(!scan.IsCompleted, "Scan bypassed the ordinary budget occupied by preparation.");
        first.Dispose();
        using (var granted = await scan.WaitAsync(token)) { }
        second.Dispose();

        slots.SetParallelism(3);
        using var scan1 = await slots.AcquireScanAsync(token);
        using var scan2 = await slots.AcquireScanAsync(token);
        using var helper = slots.TryAcquireHelper(8);
        Require(helper is not null, "A free ordinary lane did not admit the optional helper.");
        var thumbnail = slots.AcquireAuxiliaryAsync(token).AsTask();
        Require(!thumbnail.IsCompleted, "Optional helper escaped compute accounting.");
        slots.SetParallelism(1);
        using var reserved = await slots.AcquirePreparationAsync(token);
        helper!.Dispose();
        scan1.Dispose();
        Require(!thumbnail.IsCompleted, "Budget decrease admitted an auxiliary task too early.");
        scan2.Dispose();
        using (var granted = await thumbnail.WaitAsync(token))
            Require(slots.UsageSnapshot().OrdinaryActive == 1, "Released slots were not accounted for.");
        reserved.Dispose();
        var usage = slots.UsageSnapshot();
        Require(usage.OrdinaryActive == 0 && usage.Preparations == 0 && usage.WaitingOrdinary == 0 &&
            usage.WaitingPreparations == 0, "Compute slots remained occupied after all work completed.");
        using var retryHelper = slots.TryAcquireHelper(8);
        Require(retryHelper is not null, "Helper could not be reacquired.");
        helper.Dispose();
        Require(slots.UsageSnapshot().Helpers == 1, "A stale helper lease released another helper.");
    }

    private static async Task CheckPrioritizedComputeAsync(CancellationToken token)
    {
        var slots = new TrackAnalysisSlots(1);
        using var initial = await slots.AcquireScanAsync(token);
        var bulk = slots.AcquireScanAsync(token).AsTask();
        var priority = Enumerable.Range(0, 4)
            .Select(_ => slots.AcquireAuxiliaryAsync(token, prioritized: true).AsTask()).ToArray();
        Require(slots.UsageSnapshot().WaitingPriority == 4 && slots.TryAcquireHelper(8) is null,
            "Priority requests were not accounted for or were bypassed by a helper.");
        using var reserved = await slots.AcquirePreparationAsync(token);
        initial.Dispose();
        for (int i = 0; i < 3; i++)
        {
            using var lease = await priority[i].WaitAsync(token);
            Require(!bulk.IsCompleted && !priority[i + 1].IsCompleted,
                "Priority FIFO or shared capacity was violated.");
        }
        using (var ordinary = await bulk.WaitAsync(token))
            Require(!priority[3].IsCompleted, "Bulk work starved behind prioritized requests.");
        using (var last = await priority[3].WaitAsync(token)) { }
        reserved.Dispose();
        Require(slots.UsageSnapshot().OrdinaryActive == 0, "Prioritized admission leaked a slot.");

        using var blocker = await slots.AcquireScanAsync(token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var request = slots.AcquireAuxiliaryAsync(cancelled.Token, prioritized: true).AsTask();
        cancelled.Cancel();
        await ExpectCancellationAsync(request);
        Require(slots.UsageSnapshot().WaitingPriority == 0, "Cancellation leaked a priority waiter.");
    }

    private static async Task CheckAdaptiveComputePressureAsync(CancellationToken token)
    {
        var controller = new ComputeBudgetController(4);
        using var work = await controller.Slots.AcquireAuxiliaryAsync(token);
        int Limit() => controller.PressureSnapshot().Limit;
        void Observe(double? cpu, bool pressure, bool valid = true) =>
            controller.ObservePressure(controller.PressureSnapshot().Revision, cpu, pressure, valid);
        Observe(90, false);
        Require(Limit() == 4, "One CPU spike reduced the budget.");
        Observe(90, false);
        Require(Limit() == 3, "Sustained CPU pressure did not reduce admission.");
        for (int i = 0; i < 2; i++) Observe(95, false);
        Require(Limit() == 3, "Cooldown did not suppress oscillation.");
        for (int i = 0; i < 4; i++) Observe(30, false);
        Require(Limit() == 3, "Recovery occurred before sustained low pressure.");
        Observe(30, false);
        Require(Limit() == 4, "Sustained low pressure did not restore one lane.");
        long stale = controller.PressureSnapshot().Revision;
        controller.Configure(3, true, true);
        controller.ObservePressure(stale, null, true, true);
        Require(Limit() == 3, "Obsolete pressure altered a new configuration.");
        Observe(null, true);
        Require(Limit() == 2, "Audio pressure did not work without diagnostic CPU data.");
        for (int i = 0; i < 2; i++) Observe(null, true);
        for (int i = 0; i < 10; i++) Observe(null, false);
        Require(Limit() == 2, "Unknown CPU was treated as low load.");
        Observe(null, true);
        Require(Limit() == 1, "Repeated audio pressure did not reduce admission.");
        for (int i = 0; i < 12; i++) Observe(100, true);
        Require(Limit() == 1, "Adaptive admission starved ordinary work.");
        controller.Configure(4, true, false);
        Require(Limit() == 2, "Playback stop discarded pressure-induced reduction.");
        work.Dispose();
        Observe(null, false);
        Require(Limit() == 4, "Idle policy retained an unnecessary reduction.");
        using var busy = await controller.Slots.AcquireAuxiliaryAsync(token);
        controller.Configure(6, false, true);
        for (int i = 0; i < 12; i++) Observe(100, true);
        Require(Limit() == 6, "Adaptive policy overrode manual settings.");
        controller.Configure(4, true, false);
        Observe(90, false);
        Observe(null, false, valid: false);
        Observe(90, false);
        Require(Limit() == 4, "Discontinuous sample preserved stale pressure evidence.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        controller.ObservePressure(controller.PressureSnapshot().Revision, 90, false, true, cancelled.Token);
        Require(Limit() == 4 && controller.Slots.UsageSnapshot().Budget == 4,
            "Cancelled pressure or policy/scheduler synchronization changed the budget.");
        Throws<ArgumentOutOfRangeException>(() => controller.Configure(int.MaxValue, true, false));
        Require(Limit() == 4, "Invalid configuration partially changed the controller.");
    }

    private static async Task ExpectCancellationAsync(Task<IDisposable> work)
    {
        try { using var unexpected = await work; }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Cancelled admission succeeded.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
