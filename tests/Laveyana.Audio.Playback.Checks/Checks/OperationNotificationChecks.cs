using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse;

internal static partial class Program
{
    private static void CheckOperationNotifications()
    {
        var registry = new OperationNotifications();
        var captured = new List<OperationNotice>();
        registry.Changed += captured.Add;
        Guid first = registry.Begin("analysis", "Scan", "Preparing");
        Guid second = registry.Begin("export", "Export", "Preparing");
        var actions = new NotificationAction[] { new("Stop", () => { }) };
        registry.Update(first, "Scanning", .5, actions, waiting: false);
        registry.Update(first, "Awaiting choice", .6, null, waiting: true);
        Require(captured[^1].Outcome == OperationOutcome.WaitingForInput && captured[^1].Actions == actions &&
            registry.Active.Count() == 2, "Waiting operation must preserve its identity and actions.");
        registry.Complete(first, "Done", "Scanned", OperationOutcome.Succeeded, null);
        registry.Update(first, "Late callback", .7, null, waiting: false);
        Require(captured[^1] is { FinishedUtc: not null, Progress: 1 } && registry.Active.Single().Id == second,
            "A late progress callback resurrected a completed operation or modified a concurrent operation.");
        registry.Complete(second, "Failed", "Unavailable", OperationOutcome.Failed, null);
        Require(registry.Active.Count() == 0 && captured[^1].Outcome == OperationOutcome.Failed,
            "Failed operations must clear their active state.");
        var native = new SystemOperationNotices();
        var running = Guid.NewGuid();
        native.MarkPublished(running, 12, completed: false);
        var finished = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid()).ToArray();
        for (int i = 0; i < finished.Length; i++)
        {
            var evicted = native.MarkPublished(finished[i], i, completed: true);
            int oldest = i - SystemOperationNotices.MaximumCompleted;
            Require(evicted == (oldest >= 0 ? finished[oldest] : null),
                "The oldest completed system notification was not retired in order.");
        }
        Require(native.PublishedIds.Count() == SystemOperationNotices.MaximumCompleted + 1 &&
            native.TryGetLastPublication(running, out long timestamp) && timestamp == 12,
            "The completion budget evicted an active notification or retained old results.");
        native.Clear();
        Require(!native.PublishedIds.Any() && native.MarkPublished(Guid.NewGuid(), 50, completed: true) is null,
            "Foreground cleanup left stale native completion history.");
        Console.WriteLine("OK: operation notifications preserve identity, pause, complete and ignore late progress.");
    }
}
