#if WINDOWS && LAVEYANA_SHARED_UI
using Laveyana.Maui.UI.Notifications;

namespace Laveyana.LavPulse.Controls;

public sealed record NotificationAction(string Text, Action Invoke);

/// <summary>Adapts the application notification API to the shared overlay.</summary>
public sealed class PlayerNotification
{
    private readonly UiNotification _notice;

    internal PlayerNotification(UiNotification notice) => _notice = notice;

    public bool IsRunning => _notice.IsRunning;
    public void Update(string message, double? progress = null, IReadOnlyList<NotificationAction>? actions = null) =>
        _notice.Update(message, progress, Map(actions));

    public void Complete(string title, string message, IReadOnlyList<NotificationAction>? actions = null, bool retain = false) =>
        _notice.Complete(title, message, Map(actions), retain);

    private static UiNotificationAction[]? Map(IReadOnlyList<NotificationAction>? actions) =>
        actions?.Select(action => new UiNotificationAction(action.Text, action.Invoke)).ToArray();
}

public sealed partial class PlayerView
{
    private UiNotificationHost? _notificationHost;

    private void InitializeNotifications()
    {
        var style = new UiNotificationStyle
        {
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
            StyleNativeCompactButton = Laveyana.Maui.UI.Windows.Controls.UiWindowsNotificationStyle.StyleCompactButton,
            Dismiss = "Закрыть",
            Minimize = "Свернуть в значок",
            Expand = "Развернуть",
            ExpandDetails = "Развернуть уведомление",
            CollapseDetails = "Свернуть уведомление"
        };
        _notificationHost = new UiNotificationHost(this, style, () => WindowsWindowChrome.ContentInset);
    }

    public PlayerNotification ShowNotification(string title, string message, bool running = false) =>
        new(_notificationHost!.ShowNotification(title, message, running));

    public void SetNotificationPosition(NotificationCorner position) =>
        _notificationHost!.SetNotificationPosition((UiNotificationCorner)position);

    public void SetNotificationTimeouts(int pinned, int transient) =>
        _notificationHost!.SetNotificationTimeouts(pinned, transient);

    public void ClearNotifications() => _notificationHost?.ClearNotifications();
}
#endif
