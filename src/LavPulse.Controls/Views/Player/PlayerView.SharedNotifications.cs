using Laveyana.Maui.UI.Notifications;

namespace Laveyana.LavPulse.Controls;

/// <summary>Adapts the application notification API to the shared overlay.</summary>
public sealed class PlayerNotification
{
    private readonly UiNotification _notice;
    private readonly OperationNotifications? _operations;
    private readonly Guid _operation;

    internal PlayerNotification(UiNotification notice, OperationNotifications? operations = null, Guid operation = default)
    {
        _notice = notice;
        _operations = operations;
        _operation = operation;
    }

    public bool IsRunning => _notice.IsRunning;
    public void Update(string message, double? progress = null, IReadOnlyList<NotificationAction>? actions = null, bool waiting = false)
    {
#if LAVPULSE_FIVE_ZONE_UI
        _notice.Update(message, progress, Map(actions), waiting);
#else
        _notice.Update(message, progress, Map(actions));
#endif
        _operations?.Update(_operation, message, progress, actions, waiting);
    }

    public void Complete(string title, string message, IReadOnlyList<NotificationAction>? actions = null, bool retain = false,
        OperationOutcome outcome = OperationOutcome.Succeeded)
    {
#if LAVPULSE_FIVE_ZONE_UI
        _notice.Complete(title, message, Map(actions), retain, outcome switch
        {
            OperationOutcome.Failed => UiNotificationOutcome.Failed,
            OperationOutcome.Cancelled => UiNotificationOutcome.Cancelled,
            _ => UiNotificationOutcome.Succeeded
        });
#else
        _notice.Complete(title, message, Map(actions), retain);
#endif
        _operations?.Complete(_operation, title, message, outcome, actions);
    }

    private static UiNotificationAction[]? Map(IReadOnlyList<NotificationAction>? actions) =>
        actions?.Select(action => new UiNotificationAction(action.Text, action.Invoke)).ToArray();
}

public sealed partial class PlayerView
{
    private UiNotificationHost? _notificationHost;
    private readonly OperationNotifications _operations = new();

    public event Action<OperationNotice> OperationNoticeChanged
    {
        add => _operations.Changed += value;
        remove => _operations.Changed -= value;
    }

    public IEnumerable<OperationNotice> ActiveOperationNotices => _operations.Active;

    private void InitializeNotifications()
    {
        var style = new UiNotificationStyle
        {
#if LAVPULSE_FIVE_ZONE_UI
            SplitNotificationFlow = true,
            ClearCompleted = "Очистить завершённые операции",
#endif
            Label = role => role switch
            {
                UiNotificationText.Title => MixerStyle.Label("", 15, bold: true),
                UiNotificationText.Progress => MixerStyle.Label("", 11, MixerColor.Accent, bold: true),
                _ => MixerStyle.Label("", 12)
            },
            Button = text => MixerStyle.Button(text),
            Card = MixerStyle.StyleCard,
            CompactButton = button =>
            {
                button.FontFamily = "Inter";
                MixerStyle.UseColor(button, Button.TextColorProperty, MixerColor.Text);
            },
#if WINDOWS
            StyleNativeCompactButton = Laveyana.Maui.UI.Windows.Controls.UiWindowsNotificationStyle.StyleCompactButton,
#endif
            Dismiss = "Закрыть",
            Minimize = "Свернуть в значок",
            Expand = "Развернуть",
            ExpandDetails = "Развернуть уведомление",
            CollapseDetails = "Свернуть уведомление"
        };
#if LAVPULSE_NEXT_SHARED_UI && WINDOWS
        _notificationHost = new UiNotificationHost(this, style, () => WindowsWindowChrome.ContentInset, SyncUiFrames);
#elif LAVPULSE_NEXT_SHARED_UI
        _notificationHost = new UiNotificationHost(this, style, null, SyncUiFrames);
#elif WINDOWS
        _notificationHost = new UiNotificationHost(this, style, () => WindowsWindowChrome.ContentInset);
#else
        _notificationHost = new UiNotificationHost(this, style);
#endif
#if LAVPULSE_FIVE_ZONE_UI && !LAVPULSE_OWNED_WORKSPACE
        SizeChanged += (_, _) => RefreshCompactNotificationRail();
        RefreshCompactNotificationRail();
#endif
    }

#if LAVPULSE_FIVE_ZONE_UI && !LAVPULSE_OWNED_WORKSPACE
    private void RefreshCompactNotificationRail() =>
        _notificationHost?.SetCompactRailInset(_workspace.CompactRightInset(Width, Height));
#endif

    public PlayerNotification ShowNotification(string title, string message, bool running = false, string? category = null)
    {
        var card = _notificationHost!.ShowNotification(title, message, running);
        return running
            ? new(card, _operations, _operations.Begin(category ?? title, title, message))
            : new(card);
    }

    /// <summary>Shows queue additions using recent track names and the full count.</summary>
    public void ShowQueueAdditions(string[] recentNames, int count)
    {
        ArgumentNullException.ThrowIfNull(recentNames);
        if (_notificationHost is not { } host || recentNames.Length == 0) return;
        ArgumentOutOfRangeException.ThrowIfLessThan(count, recentNames.Length);
        const string title = "Добавлено в очередь";
#if LAVPULSE_NEXT_SHARED_UI || LAVPULSE_SHARED_NOTIFICATION_BATCHES
        const string key = "lavpulse.queue.add";
        const UiNotificationPriority priority = UiNotificationPriority.Low;
#endif
#if LAVPULSE_SHARED_NOTIFICATION_BATCHES
        host.TryAppendNotificationBatch(key, title, recentNames, count, out _, priority);
#else
#if LAVPULSE_NEXT_SHARED_UI
        if (count == recentNames.Length)
        {
            foreach (string name in recentNames)
                host.TryAppendNotification(key, title, name, out _, priority);
            return;
        }
#endif

        string preview = string.Join(Environment.NewLine, recentNames.Select(name => $"• {name.ReplaceLineEndings(" ")}"));
        int omitted = count - recentNames.Length;
        string message = omitted == 0 ? preview : $"… (+{omitted:N0}){Environment.NewLine}{preview}";
#if LAVPULSE_NEXT_SHARED_UI
        host.TryShowNotification($"{title} ({count:N0})", message, out _, priority: priority);
#else
        host.ShowNotification($"{title} ({count:N0})", message);
#endif
#endif
    }

    public void SetNotificationPosition(NotificationCorner position) =>
        _notificationHost!.SetNotificationPosition((UiNotificationCorner)position);

    public void SetNotificationTimeouts(int pinned, int transient) =>
        _notificationHost!.SetNotificationTimeouts(pinned, transient);

    public void ClearNotifications()
    {
        _operations.Clear();
        _notificationHost?.ClearNotifications();
    }

    /// <summary>Releases the notification host when the player owns its lifetime.</summary>
    public void ReleaseNotifications()
    {
        var host = _notificationHost;
        _notificationHost = null;
#if LAVPULSE_OWNED_WORKSPACE
        if (_notificationsOwnedByWorkspace) return;
#endif
        host?.Dispose();
    }
}
