#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Windowing;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    internal UiWorkspaceWindow AttachOwnedWorkspace(Window window, UiScope scope)
    {
        if (!ReferenceEquals(Content, _view))
            throw new InvalidOperationException("The player is not the current page content.");

        // Do not add a second centered layout. This stage transfers only the
        // full-viewport host; the existing player still owns its internal geometry.
        var definition = new UiWorkspaceBuilder()
            .View(UiWorkspaceSlots.Content, _ => _view, ownsView: false)
            .Fallback("player", profile => profile.Place(new(UiWorkspaceSlots.Content)))
            .Build();
        var dispatcher = new MauiUiDispatcher(Dispatcher);
        Content = null;
        // On startup failure App joins player cleanup and releases the lease.
        return new UiWorkspaceFactory(definition).AttachOwned(window, scope, dispatcher);
    }
}
#endif
