using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse;
#if LAVEYANA_SHARED_UI
using Laveyana.Maui.UI.Notifications;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
#endif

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
#if LAVEYANA_SHARED_UI
        CheckOperationNotificationCapacity();
#endif
    }

#if LAVEYANA_SHARED_UI
    private static void CheckOperationNotificationCapacity()
    {
        var oldDispatcher = DispatcherProvider.Current;
        DispatcherProvider.SetCurrent(new NotificationDispatcher());
        try
        {
            var root = new Grid();
            using var host = new UiNotificationHost(root, new() { Policy = new() { MaximumRunning = 1 } }, null, () => { });
            var registry = new OperationNotifications();
            var changes = new List<OperationNotice>();
            registry.Changed += changes.Add;

            var first = host.ShowNotification("First", "", running: true);
            var hidden = new PlayerNotification(host, registry, "Import", "Preparing", true, "import");
            Require(hidden.IsRunning && host.GetUsage().Running == 1 && host.GetUsage().Rejected == 1,
                "A full overlay prevented a new operation from running.");
            int stopped = 0;
            NotificationAction[] stop = [new("Stop import", () => stopped++)];
            hidden.Update("Copying", .5, stop);
            Require(changes[^1].Progress == .5 && changes[^1].Actions == stop && host.GetUsage().Rejected == 1,
                "Progress on an unseen operation lost its actions or retried admission.");

            var failed = new PlayerNotification(host, registry, "Export", "Preparing", true, "export");
            failed.Complete("Export failed", "Disk full", outcome: OperationOutcome.Failed);
            failed.Complete("Duplicate", "", outcome: OperationOutcome.Failed);
            Require(host.GetUsage().Running == 1 && host.GetUsage().Transient == 1 &&
                changes.Count(change => change.Outcome == OperationOutcome.Failed) == 1 &&
                !failed.IsRunning && first.IsRunning && hidden.IsRunning,
                "An unseen failure did not leave a terminal summary or changed another running operation.");

            first.Complete("First done", "");
            hidden.Update("Choose metadata", .75, waiting: true);
            Require(host.GetUsage().Running == 1 && changes[^1].Outcome == OperationOutcome.WaitingForInput,
                "A waiting operation did not pick up a newly available card.");
            var button = FindButton(root, "Stop import");
            Require(button is not null, "The recovered card did not render the previous action.");
            ((IButton)button!).Clicked();
            Require(stopped == 1, "The recovered card lost the previous action.");

            registry.Clear();
            host.ClearNotifications();
            int previous = changes.Count;
            hidden.Update("Late", .9);
            hidden.Complete("Late", "");
            Require(!hidden.IsRunning && host.GetUsage().Running == 0 && changes.Count == previous,
                "A closed window was repopulated by a late update.");
        }
        finally { DispatcherProvider.SetCurrent(oldDispatcher); }
        Console.WriteLine("OK: full operation overlays preserve execution, outcomes, and waiting actions.");
    }

    private static Button? FindButton(IVisualTreeElement root, string title)
    {
        if (root is Button button && button.Text == title) return button;
        foreach (var child in root.GetVisualChildren())
            if (FindButton(child, title) is { } match) return match;
        return null;
    }

    private sealed class NotificationDispatcher : IDispatcherProvider, IDispatcher
    {
        public IDispatcher GetForCurrentThread() => this;
        public bool IsDispatchRequired => false;
        public bool Dispatch(Action action) { action(); return true; }
        public bool DispatchDelayed(TimeSpan delay, Action action) => true;
        public IDispatcherTimer CreateTimer() => new NotificationTimer();
    }

    private sealed class NotificationTimer : IDispatcherTimer
    {
        public TimeSpan Interval { get; set; }
        public bool IsRepeating { get; set; }
        public bool IsRunning { get; private set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
    }
#endif
}
