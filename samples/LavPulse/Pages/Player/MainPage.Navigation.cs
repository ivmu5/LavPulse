using Laveyana.LavPulse.Controls;
#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Input;
#endif

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private readonly PlayerForwardHistory _forwardNavigation = new();
    private bool _navigatingForward;

    protected override bool OnBackButtonPressed()
    {
#if ANDROID && LAVPULSE_OWNED_WORKSPACE
        // AndroidX already routed this command before passing an exhausted Back
        // to MAUI. Do not execute the player route twice.
        if (Window?.Handler?.PlatformView is MainActivity { HasNavigationInput: true })
            return base.OnBackButtonPressed();
#endif
#if LAVPULSE_OWNED_WORKSPACE
        return TryNavigateBack(UiInputSource.SystemBack, UiInputGesture.SystemBack) || base.OnBackButtonPressed();
#else
        return TryNavigateBack() || base.OnBackButtonPressed();
#endif
    }

    internal bool TryDismissOverlay() => _view.TryDismissActionOverlay()
#if LAVPULSE_NEXT_SHARED_UI
        || _view.TryUnfocusListSearch()
#endif
        ;

    protected override void OnDisappearing()
    {
        _view.TryDismissActionOverlay();
        base.OnDisappearing();
    }

#if LAVPULSE_OWNED_WORKSPACE
    private PlayerNavigationInput? _navigationInput;
    internal UiInputRouter? NavigationRouter => _navigationInput?.Router;

    internal bool TryNavigateBack() => TryNavigateBack(UiInputSource.Programmatic);

    internal bool TryNavigateBack(UiInputSource source, UiInputGesture? gesture = null) =>
        !_closed && (_navigationInput is { } input
            ? input.TryRoute(UiInputAction.Back, source, gesture)
            : TryNavigateBackCore());
#else
    internal bool TryNavigateBack() => TryNavigateBackCore();
#endif

    private bool TryNavigateBackCore() => !_closed &&
        WorkspaceBackNavigation.TryBack(TryDismissOverlay, _view.TryNavigateInformationBack, TryNavigatePanelBack);

    private bool TryNavigatePanelBack()
    {
        ++_informationRequest;
        if (_view.Panel is null)
        {
#if LAVPULSE_OWNED_WORKSPACE
            if (_queueNavigation is not null) return false; // Managed queue scope owns editor Back.
#endif
            return _view.TryNavigateQueueBack();
        }
        if (_view.Panel is TrackLibraryPanel library)
        {
#if LAVPULSE_OWNED_WORKSPACE
            if (library.ManagedImportRequested is not null)
            {
                if (library.TryNavigateImportTransientBack()) return true;
            }
            else
#endif
            if (library.TryNavigateBack()) return true;
        }
        if (_view.Panel is PlayerSettingsPanel settings
#if LAVPULSE_OWNED_WORKSPACE
            && settings.PaletteNavigationRequested is null
#endif
            && settings.TryClosePaletteEditor()) return true;
#if LAVPULSE_OWNED_WORKSPACE
        if (_primaryNavigation is not null) return false; // The root scope handles primary Back.
#endif
        ClosePanel();
        return true;
    }

    internal bool TryNavigateForward() =>
#if LAVPULSE_OWNED_WORKSPACE
        _navigationInput is { } input
            ? !_closed && input.TryRoute(UiInputAction.Forward, UiInputSource.Programmatic)
            :
#endif
        TryNavigateForwardCore();

#if LAVPULSE_OWNED_WORKSPACE
    internal bool TryNavigateForward(UiInputSource source, UiInputGesture? gesture = null) =>
        !_closed && (_navigationInput is { } input
            ? input.TryRoute(UiInputAction.Forward, source, gesture)
            : TryNavigateForwardCore());
#endif

    private bool TryNavigateForwardCore()
    {
        var route = NavigateForwardCoreAsync();
        if (route.IsCompletedSuccessfully) return route.Result;
        // The legacy synchronous entry point still consumes an admitted async request.
        _ = ObserveForwardAsync(route);
        return true;
    }

    private async Task ObserveForwardAsync(ValueTask<bool> route)
    {
        try { await route; }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-forward", failure);
        }
    }

    private ValueTask<bool> NavigateForwardCoreAsync()
    {
        if (_closed || !_windowVisible || _view.HasActionOverlay) return ValueTask.FromResult(false);
        if (_forwardNavigation.IsReopening) return ValueTask.FromResult(true);
#if LAVPULSE_OWNED_WORKSPACE
        // Primary routes belong to the library. A retained child entry can only
        // replay inside its currently displayed parent.
        if (_primaryNavigation is not null && _forwardNavigation.Peek() is { } pending &&
            !CanReplayChild(pending)) return ValueTask.FromResult(false);
#endif
        if (_forwardNavigation.Begin() is not { } attempt) return ValueTask.FromResult(false);

        if (attempt.Route is { Kind: PlayerRouteKind.ImportFolder, Folder: { } folder })
        {
            if (_view.Panel is not TrackLibraryPanel library)
            {
                _forwardNavigation.Complete(attempt, false);
                return ValueTask.FromResult(false);
            }
            return new ValueTask<bool>(ReopenImportFolderAsync(library, folder, attempt));
        }

        bool opened = false;
        _navigatingForward = true;
        try
        {
            opened = attempt.Route.Kind switch
            {
                PlayerRouteKind.Library => OpenTrackLibrary(),
                PlayerRouteKind.Settings => OpenSettings(),
                PlayerRouteKind.Equalizer => OpenEqualizer(),
                PlayerRouteKind.QueueEditor => _view.TryOpenQueueEditor(),
                PlayerRouteKind.PaletteEditor => _view.Panel is PlayerSettingsPanel panel && panel.TryOpenPaletteEditor(),
                _ => false
            };
            return ValueTask.FromResult(opened);
        }
        finally
        {
            _navigatingForward = false;
            _forwardNavigation.Complete(attempt, opened);
        }
    }

    private async Task<bool> ReopenImportFolderAsync(TrackLibraryPanel library, Laveyana.Audio.Playback.TrackFolderSource folder,
        PlayerForwardHistory.Attempt attempt)
    {
        bool opened = false;
        try
        {
            opened = await library.ReopenImportFolderAsync(folder) && !_closed &&
                ReferenceEquals(_view.Panel, library);
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-forward", failure);
        }
        finally { _forwardNavigation.Complete(attempt, opened); }
        // Even a failed read consumed this command; the history entry is still available.
        return true;
    }

    private void RecordOpeningScreen()
    {
        if (!_navigatingForward)
        {
            _forwardNavigation.Clear();
#if LAVPULSE_OWNED_WORKSPACE
            if (_primaryNavigation is not null && _view.Panel is null)
                _primaryForwardSuppressed = true;
#endif
        }
    }

    private void RecordClosingPanel(View panel)
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (_primaryNavigation is not null) return;
#endif
        switch (panel)
        {
            case TrackLibraryPanel: _forwardNavigation.Push(new(PlayerRouteKind.Library)); break;
            case PlayerSettingsPanel: _forwardNavigation.Push(new(PlayerRouteKind.Settings)); break;
            case EqualizerPanel: _forwardNavigation.Push(new(PlayerRouteKind.Equalizer)); break;
        }
    }

    private void OnQueueEditingChanged(bool editing)
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (_queueNavigation is not null) return; // Presenter commits the history, not view events.
#endif
        if (_closed || !_windowVisible || _view.Panel is not null) return;
        if (editing) RecordOpeningScreen();
        else _forwardNavigation.Push(new(PlayerRouteKind.QueueEditor));
    }
}
