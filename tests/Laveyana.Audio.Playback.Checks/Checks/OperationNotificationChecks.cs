using Laveyana.LavPulse.Controls;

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
        Console.WriteLine("OK: operation notifications preserve identity, pause, complete and ignore late progress.");
    }
}
