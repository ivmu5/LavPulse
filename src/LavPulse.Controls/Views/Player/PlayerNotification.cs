using Laveyana.Maui.UI.Notifications;

namespace Laveyana.LavPulse.Controls;

/// <summary>Tracks a player operation and presents it when the shared overlay has room.</summary>
public sealed class PlayerNotification
{
    private readonly UiNotificationHost? _host;
    private readonly OperationNotifications? _operations;
    private readonly Guid _operation;
    private UiNotification? _card;

    internal PlayerNotification(UiNotificationHost? host, OperationNotifications operations, string title, string message,
        bool running, string? category)
    {
        if (host is null) return;
        host.TryShowNotification(title, message, out var card, running);
        if (!running) return;

        _host = host;
        _card = card;
        _operations = operations;
        _operation = operations.Begin(category ?? title, title, message);
    }

    public bool IsRunning => _operations?.FindActive(_operation) is not null;

    public void Update(string message, double? progress = null, IReadOnlyList<NotificationAction>? actions = null, bool waiting = false)
    {
        if (_operations?.FindActive(_operation) is not { } current) return;
        try
        {
            // Retry admission when a previously hidden operation starts waiting for input.
            var cardActions = actions;
            if (waiting && current.Outcome != OperationOutcome.WaitingForInput && _card is null &&
                _host!.TryShowNotification(current.Title, message, out _card, running: true))
                cardActions ??= current.Actions;
#if LAVPULSE_FIVE_ZONE_UI
            _card?.Update(message, progress, Map(cardActions), waiting);
#else
            _card?.Update(message, progress, Map(cardActions));
#endif
        }
        finally
        {
            _operations.Update(_operation, message, progress, actions, waiting);
        }
    }

    public void Complete(string title, string message, IReadOnlyList<NotificationAction>? actions = null, bool retain = false,
        OperationOutcome outcome = OperationOutcome.Succeeded)
    {
        if (!IsRunning) return;
        try
        {
            if (_card is null && !_host!.TryShowNotification(title, message, out _card, running: true))
            {
                var priority = outcome == OperationOutcome.Failed ? UiNotificationPriority.High : UiNotificationPriority.Normal;
                _host.TryShowNotification(title, message, out _, priority: priority);
                return;
            }
#if LAVPULSE_FIVE_ZONE_UI
            _card.Complete(title, message, Map(actions), retain, outcome switch
            {
                OperationOutcome.Failed => UiNotificationOutcome.Failed,
                OperationOutcome.Cancelled => UiNotificationOutcome.Cancelled,
                _ => UiNotificationOutcome.Succeeded
            });
#else
            _card.Complete(title, message, Map(actions), retain);
#endif
        }
        finally
        {
            _operations!.Complete(_operation, title, message, outcome, actions);
        }
    }

    private static UiNotificationAction[]? Map(IReadOnlyList<NotificationAction>? actions) =>
        actions?.Select(action => new UiNotificationAction(action.Text, action.Invoke)).ToArray();
}
