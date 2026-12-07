#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Windowing;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private bool _notificationsOwnedByWorkspace;

    /// <summary>Transfers the window scope and existing notifications while retaining the player shell.</summary>
    public UiWorkspaceWindow AttachOwnedWorkspace(Window window, UiScope scope, IUiDispatcher? owner = null)
    {
        var notifications = _notificationHost ?? throw new InvalidOperationException("Notifications are not initialized.");
        var workspace = _workspace.Attach(window, scope, notifications, owner);
        _notificationsOwnedByWorkspace = true;
        return workspace;
    }

    /// <summary>Stops profile changes; the workspace disposes the adopted notifications.</summary>
    public void StopOwnedWorkspaceUpdates()
    {
        try
        {
            try { StopSharedOverlayHost(); }
            finally { _workspace.StopUpdates(); }
        }
        finally
        {
            // Startup may have failed before the host was transferred.
            if (!_notificationsOwnedByWorkspace)
            {
                var notifications = _notificationHost;
                _notificationHost = null;
                notifications?.Dispose();
            }
        }
    }
}
#endif
