#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Windowing;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    /// <summary>Transfers the window scope to the embedded workspace while retaining the player shell.</summary>
    public UiWorkspaceWindow AttachOwnedWorkspace(Window window, UiScope scope) =>
        _workspace.Attach(window, scope);

    /// <summary>Stops player-driven profile changes before the owner shuts down the workspace.</summary>
    public void StopOwnedWorkspaceUpdates() => _workspace.StopUpdates();
}
#endif
