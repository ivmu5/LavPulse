using Laveyana.LavPulse.Controls;
#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Input;
#endif

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private readonly Stack<Func<bool>> _forwardNavigation = new();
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
        if (_view.Panel is null) return _view.TryNavigateQueueBack();
        if (_view.Panel is TrackLibraryPanel library && library.TryNavigateBack()) return true;
        if (_view.Panel is PlayerSettingsPanel settings && settings.TryClosePaletteEditor()) return true;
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
        if (_closed || !_windowVisible || _view.HasActionOverlay || !_forwardNavigation.TryPeek(out var open)) return false;
        _navigatingForward = true;
        try
        {
            if (!open()) return false;
            _forwardNavigation.Pop();
            return true;
        }
        finally { _navigatingForward = false; }
    }

    private void RecordOpeningScreen()
    {
        if (!_navigatingForward) _forwardNavigation.Clear();
    }

    private void RecordClosingPanel(View panel)
    {
        switch (panel)
        {
            case TrackLibraryPanel: _forwardNavigation.Push(OpenTrackLibrary); break;
            case PlayerSettingsPanel: _forwardNavigation.Push(OpenSettings); break;
            case EqualizerPanel: _forwardNavigation.Push(OpenEqualizer); break;
        }
    }

    private void OnQueueEditingChanged(bool editing)
    {
        if (_closed || !_windowVisible || _view.Panel is not null) return;
        if (editing) RecordOpeningScreen();
        else _forwardNavigation.Push(_view.TryOpenQueueEditor);
    }
}
