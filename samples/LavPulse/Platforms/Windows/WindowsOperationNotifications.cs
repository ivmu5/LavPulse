using System.Diagnostics;
using Laveyana.LavPulse.Tracks;
using Microsoft.Windows.AppNotifications;

namespace Laveyana.LavPulse.WinUI;

/// <summary>Process-wide registration for the unpackaged Windows player.</summary>
internal static class WindowsOperationNotifications
{
    private static readonly object Gate = new();
    private static AppNotificationManager? _registered;
    private static bool _stopping;

    internal static bool EnsureRegistered()
    {
        lock (Gate)
        {
            if (_stopping) return false;
            if (_registered is not null) return true;
            AppNotificationManager? manager = null;
            try
            {
                if (!AppNotificationManager.IsSupported()) return false;
                string icon = Path.Combine(AppContext.BaseDirectory, "lavpulse-notification.png");
                if (!File.Exists(icon))
                {
                    Debug.WriteLine("LavPulse notification icon is missing: " + icon);
                    return false;
                }

                manager = AppNotificationManager.Default;
                // Subscribe first so a click is routed to the existing process.
                manager.NotificationInvoked += OnInvoked;
                manager.Register("LavPulse", new Uri(icon, UriKind.Absolute));
                _registered = manager;
                return true;
            }
            catch (Exception failure)
            {
                if (manager is not null)
                {
                    try { manager.NotificationInvoked -= OnInvoked; }
                    catch (Exception cleanup) { Debug.WriteLine(cleanup); }
                }
                Debug.WriteLine(failure);
                return false;
            }
        }
    }

    private static void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        // Reuse the existing dispatcher-based window activation route. An empty
        // request restores the player without adding files or reserving a deck.
        SystemTrackRequests.Open([]);
    }

    internal static void Shutdown()
    {
        lock (Gate)
        {
            _stopping = true;
            if (_registered is not { } manager) return;
            _registered = null;
            try { manager.NotificationInvoked -= OnInvoked; }
            catch (Exception failure) { Debug.WriteLine(failure); }
            try { manager.Unregister(); }
            catch (Exception failure) { Debug.WriteLine(failure); }
        }
    }
}
