using System.Diagnostics;
using Laveyana.LavPulse.Controls;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private readonly SystemOperationNotices _systemOperationNotices = new();

    private void PublishActiveOperations(bool visible)
    {
        if (visible)
        {
            foreach (var id in _systemOperationNotices.PublishedIds) DismissSystemOperation(id);
            _systemOperationNotices.Clear();
            return;
        }

        foreach (var operation in _view.ActiveOperationNotices) OnOperationNoticeChanged(operation);
    }

    private void OnOperationNoticeChanged(OperationNotice operation)
    {
        if (_closed || _windowVisible) return;
        if (operation.Outcome == OperationOutcome.WaitingForInput)
        {
            if (_systemOperationNotices.Remove(operation.Id)) DismissSystemOperation(operation.Id);
            return;
        }
        bool wasPublished = _systemOperationNotices.TryGetLastPublication(operation.Id, out long previous);
        if (operation.Outcome == OperationOutcome.Running && wasPublished &&
            Stopwatch.GetElapsedTime(previous) < TimeSpan.FromSeconds(4)) return;

        bool finished = operation.FinishedUtc.HasValue;
        if (TryPublishSystemOperation(operation, wasPublished))
        {
            var evicted = _systemOperationNotices.MarkPublished(operation.Id, Stopwatch.GetTimestamp(), finished);
            if (evicted is { } id) DismissSystemOperation(id);
        }
        else if (finished && _systemOperationNotices.Remove(operation.Id))
            DismissSystemOperation(operation.Id);
    }

    private void CloseOperationNotifications()
    {
        _view.OperationNoticeChanged -= OnOperationNoticeChanged;
        PublishActiveOperations(visible: true);
    }

    private void RequestOperationNotificationAccess()
    {
        if (!_windowVisible) return;
#if ANDROID
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || Window?.Handler?.PlatformView is not MainActivity activity ||
            activity.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) == Android.Content.PM.Permission.Granted ||
            Preferences.Default.Get("operation_notifications_requested", false)) return;
        Preferences.Default.Set("operation_notifications_requested", true);
        activity.RequestPermissions([Android.Manifest.Permission.PostNotifications], 1074);
#elif IOS || MACCATALYST
        RequestAppleOperationNotificationAccess();
#endif
    }

    private bool TryPublishSystemOperation(OperationNotice operation, bool replacing)
    {
        try
        {
#if ANDROID
            return PublishAndroidOperation(operation);
#elif WINDOWS
            return PublishWindowsOperation(operation, replacing);
#elif IOS || MACCATALYST
            return PublishAppleOperation(operation);
#else
            return false;
#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return false;
        }
    }

    private static void DismissSystemOperation(Guid id)
    {
        try
        {
#if ANDROID
            var manager = Android.App.Application.Context.GetSystemService(Android.Content.Context.NotificationService) as Android.App.NotificationManager;
            manager?.Cancel(id.ToString("N"), 1060);
#elif WINDOWS
            _ = RemoveWindowsOperationAsync(id);
#elif IOS || MACCATALYST
            string[] ids = [id.ToString("N")];
            UserNotifications.UNUserNotificationCenter.Current.RemovePendingNotificationRequests(ids);
            UserNotifications.UNUserNotificationCenter.Current.RemoveDeliveredNotifications(ids);
#endif
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

#if ANDROID
    private static bool PublishAndroidOperation(OperationNotice operation)
    {
        const string channelId = "lavpulse_operations";
        var context = Android.App.Application.Context;
        if (context.GetSystemService(Android.Content.Context.NotificationService) is not Android.App.NotificationManager manager ||
            OperatingSystem.IsAndroidVersionAtLeast(24) && !manager.AreNotificationsEnabled() ||
            OperatingSystem.IsAndroidVersionAtLeast(33) && context.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Android.Content.PM.Permission.Granted)
            return false;
        bool running = operation.Outcome == OperationOutcome.Running;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            using var channel = new Android.App.NotificationChannel(channelId, "Операции LavPulse", Android.App.NotificationImportance.Low);
            channel.SetShowBadge(false);
            manager.CreateNotificationChannel(channel);
        }
        using var launch = new Android.Content.Intent(context, typeof(MainActivity));
        launch.SetFlags(Android.Content.ActivityFlags.ClearTop | Android.Content.ActivityFlags.SingleTop);
        using var open = Android.App.PendingIntent.GetActivity(context, 0, launch,
            Android.App.PendingIntentFlags.Immutable | Android.App.PendingIntentFlags.UpdateCurrent);
        using var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Android.App.Notification.Builder(context, channelId)
            : new Android.App.Notification.Builder(context);
        builder.SetSmallIcon(Android.Resource.Drawable.IcMediaPlay);
        builder.SetContentTitle(operation.Title);
        builder.SetContentText(FirstLine(operation.Message));
        builder.SetContentIntent(open);
        builder.SetOnlyAlertOnce(true);
        builder.SetAutoCancel(!running);
        builder.SetVisibility(Android.App.NotificationVisibility.Private);
        if (running)
        {
            int progress = operation.Progress is double fraction ? (int)Math.Round(fraction * 100) : 0;
            builder.SetProgress(100, progress, operation.Progress is null);
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) builder.SetTimeoutAfter(120_000);
        }
        using var notification = builder.Build();
        manager.Notify(operation.Id.ToString("N"), 1060, notification);
        return true;
    }
#elif WINDOWS
    private const string WindowsOperationGroup = "lavpulse-ops";
    private static bool _operationNotificationsRegistered;

    private static bool PublishWindowsOperation(OperationNotice operation, bool replacing)
    {
        var manager = Microsoft.Windows.AppNotifications.AppNotificationManager.Default;
        if (!_operationNotificationsRegistered)
        {
            manager.Register();
            _operationNotificationsRegistered = true;
        }
        if (manager.Setting != Microsoft.Windows.AppNotifications.AppNotificationSetting.Enabled) return false;
        bool running = operation.Outcome == OperationOutcome.Running;
        string message = FirstLine(operation.Message);
        if (running && operation.Progress is double fraction) message += $" · {fraction:P0}";
        var notification = new Microsoft.Windows.AppNotifications.Builder.AppNotificationBuilder()
            .AddText(operation.Title).AddText(message).BuildNotification();
        notification.Tag = operation.Id.ToString("N")[..16];
        notification.Group = WindowsOperationGroup;
        notification.SuppressDisplay = replacing && running;
        manager.Show(notification);
        return true;
    }

    private static async Task RemoveWindowsOperationAsync(Guid id)
    {
        try
        {
            await Microsoft.Windows.AppNotifications.AppNotificationManager.Default
                .RemoveByTagAndGroupAsync(id.ToString("N")[..16], WindowsOperationGroup);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }
#elif IOS || MACCATALYST
    private bool _appleNotificationAccessRequested;
    private volatile bool _appleNotificationsAllowed;

    private void RequestAppleOperationNotificationAccess()
    {
        if (_appleNotificationAccessRequested) return;
        _appleNotificationAccessRequested = true;
        UserNotifications.UNUserNotificationCenter.Current.RequestAuthorization(
            UserNotifications.UNAuthorizationOptions.Alert, (granted, _) => _appleNotificationsAllowed = granted);
    }

    private bool PublishAppleOperation(OperationNotice operation)
    {
        if (!_appleNotificationsAllowed) return false;
        var center = UserNotifications.UNUserNotificationCenter.Current;
        string id = operation.Id.ToString("N");
        center.RemoveDeliveredNotifications([id]);
        using var content = new UserNotifications.UNMutableNotificationContent
        {
            Title = operation.Title,
            Body = operation.Progress is double fraction && operation.Outcome == OperationOutcome.Running
                ? $"{FirstLine(operation.Message)} · {fraction:P0}" : FirstLine(operation.Message)
        };
        using var request = UserNotifications.UNNotificationRequest.FromIdentifier(id, content, null);
        center.AddNotificationRequest(request, error => { if (error is not null) Debug.WriteLine(error); });
        return true;
    }
#endif

    private static string FirstLine(string value)
    {
        int end = value.IndexOf('\n');
        return end < 0 ? value : value[..end];
    }
}
