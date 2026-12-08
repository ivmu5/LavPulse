#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.LavPulse.Controls;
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
            () => !_closed, _view.TryDismissNavigationOverlay,
#if LAVPULSE_NEXT_SHARED_UI
            _view.TryUnfocusListSearch,
#else
            static () => false,
#endif
            static () => false, TryNavigateManagedPanelTransientBack, forward: null,
            dismissQueueTransient: () => _view.Panel is null && _view.TryDismissQueueTransient());
        UiWorkspaceWindow? workspace = null;
        try
        {
            var attached = _view.AttachOwnedWorkspace(window, scope, owner);
            workspace = attached;
#if LAVPULSE_ADAPTIVE_SETTINGS
            var motion = new Laveyana.Maui.UI.Animation.UiMotionSettings
            {
                FrameRate = (Laveyana.Maui.UI.Animation.UiFrameRate)(int)_settings.SpectrumFrameRate
            };
#if WINDOWS
            _settingsMotion = attached.UseAnimations(Laveyana.Maui.UI.Windows.Display.UiWindowsFrameLoop.Start, motion);
#elif ANDROID
            _settingsMotion = attached.UseAnimations(
                draw => Laveyana.Maui.UI.Android.Display.UiAndroidFrameLoop.Start(draw)
                    ?? throw new InvalidOperationException("The Android display frame source is unavailable."), motion);
#else
            _settingsMotion = attached.UseAnimations(settings: motion with { Enabled = false });
#endif
#endif
            var primary = CreatePrimaryScope(owner);
            _primaryNavigation = input.AttachCoordinator(root => attached.UseNavigation(root, input.Router,
                new UiNavigationServiceOptions { Capacity = 64 }), primary);
            _navigationInput = input;
            _view.AttachSharedOverlayHost(attached.UseOverlays()
#if LAVPULSE_SHARED_UI_126124
                , attached.Root
#endif
                );
            AttachQueueNavigation(owner, _primaryNavigation);
            AttachPaletteNavigation(owner, _primaryNavigation);
            AttachImportNavigation(owner, _primaryNavigation);
            AttachInformationNavigation(owner, _primaryNavigation);
            // Admission occurs before native adapters are installed. Any later
            // command is queued behind this initial Home transition.
            _ = ObservePrimaryNavigationAsync(primary.StartAsync(_lifetime.Token));
            return attached;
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
            _view.QueueEditingRequest = null;
            _queueNavigation = null;
            _queueScopeEnabled = false;
            _paletteNavigation = null;
            _paletteScopePanel = null;
            _importNavigation = null;
            _importScopePanel = null;
            _view.ManagedInformationOpenRequested = null;
            _view.ManagedInformationCloseRequested = null;
            _informationNavigation = null;
            RetireInformationBranch();
            if (_view.Panel is TrackLibraryPanel library)
            {
                library.ManagedImportRequested = null;
                library.ManagedImportBackRequested = null;
            }
            if (_view.Panel is PlayerSettingsPanel settings) settings.PaletteNavigationRequested = null;
            _navigationInput = null;
#if LAVPULSE_ADAPTIVE_SETTINGS
            _settingsMotion = null;
#endif
            _pendingReportMarker = null;
            _primaryNavigation = null;
            _view.StopOwnedWorkspaceUpdates();
        }
    }
}
#endif
