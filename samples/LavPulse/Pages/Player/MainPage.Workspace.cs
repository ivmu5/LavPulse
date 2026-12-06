#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Windowing;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    internal UiWorkspaceWindow AttachOwnedWorkspace(Window window, UiScope scope)
    {
        if (!ReferenceEquals(Content, _view))
            throw new InvalidOperationException("The player is not the current page content.");
        return _view.AttachOwnedWorkspace(window, scope);
    }

    internal void StopOwnedWorkspaceUpdates() => _view.StopOwnedWorkspaceUpdates();
}
#endif
