namespace Laveyana.LavPulse.Controls;

public sealed record NotificationAction(string Text, Action Invoke);

/// <summary>States for a user-initiated operation.</summary>
public enum OperationOutcome { Running, Succeeded, Failed, Cancelled, WaitingForInput }

/// <summary>Current state shared by the in-app and system notification presenters.</summary>
public sealed record OperationNotice(Guid Id, string Category, string Title, string Message, double? Progress,
    DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc, OperationOutcome Outcome,
    IReadOnlyList<NotificationAction>? Actions = null);

internal sealed class OperationNotifications
{
    private readonly Dictionary<Guid, OperationNotice> _active = [];
    public event Action<OperationNotice>? Changed;
    public IEnumerable<OperationNotice> Active => _active.Values;

    public OperationNotice? FindActive(Guid id) => _active.GetValueOrDefault(id);

    public Guid Begin(string category, string title, string message)
    {
        Guid id = Guid.NewGuid();
        var operation = new OperationNotice(id, category, title, message, null, DateTimeOffset.UtcNow, null, OperationOutcome.Running);
        _active.Add(id, operation);
        Changed?.Invoke(operation);
        return id;
    }

    public void Update(Guid id, string message, double? progress, IReadOnlyList<NotificationAction>? actions, bool waiting)
    {
        if (!_active.TryGetValue(id, out var current)) return;
        var operation = current with
        {
            Message = message, Progress = progress is double fraction && double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : null,
            Actions = actions ?? current.Actions, Outcome = waiting ? OperationOutcome.WaitingForInput : OperationOutcome.Running
        };
        _active[id] = operation;
        Changed?.Invoke(operation);
    }

    public void Complete(Guid id, string title, string message, OperationOutcome outcome, IReadOnlyList<NotificationAction>? actions)
    {
        if (!_active.Remove(id, out var operation)) return;
        Changed?.Invoke(operation with
        {
            Title = title, Message = message, Outcome = outcome, FinishedUtc = DateTimeOffset.UtcNow, Actions = actions,
            Progress = outcome == OperationOutcome.Succeeded ? 1 : operation.Progress
        });
    }

    public void Clear() => _active.Clear();
}
