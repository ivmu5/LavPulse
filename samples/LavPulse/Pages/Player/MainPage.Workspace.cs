#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Navigation;
using Laveyana.Maui.UI.Windowing;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    internal UiWorkspaceWindow AttachOwnedWorkspace(Window window, UiScope scope)
    {
        if (!ReferenceEquals(Content, _view))
            throw new InvalidOperationException("The player is not the current page content.");
        if (_navigationInput is not null)
            throw new InvalidOperationException("The window navigation input is already attached.");

        var owner = new MauiUiDispatcher(window.Dispatcher);
        var input = new PlayerNavigationInput(owner, _lifetime.Token,
            () => !_closed, _view.TryDismissActionOverlay,
#if LAVPULSE_NEXT_SHARED_UI
            _view.TryUnfocusListSearch,
#else
            static () => false,
#endif
            _view.TryNavigateInformationBack, TryNavigatePanelBack, NavigateForwardCoreAsync);
        UiWorkspaceWindow? workspace = null;
        try
        {
            workspace = _view.AttachOwnedWorkspace(window, scope, owner);
            input.AttachCoordinator(root => workspace.UseNavigation(root, input.Router,
                new UiNavigationServiceOptions { Capacity = 64 }));
            _navigationInput = input;
            return workspace;
        }
        catch
        {
            try { input.Dispose(); }
            finally { workspace?.RequestStop(); }
            throw;
        }
    }

    internal void StopOwnedWorkspaceUpdates()
    {
        try { _navigationInput?.Dispose(); }
        finally
        {
            _navigationInput = null;
            _view.StopOwnedWorkspaceUpdates();
        }
    }
}
#endif
