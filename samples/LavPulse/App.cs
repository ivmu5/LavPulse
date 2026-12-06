using Microsoft.Maui.ApplicationModel;
using Laveyana.LavPulse.Tracks;
#if LAVEYANA_SHARED_UI
using Laveyana.Maui.UI.Core;
#endif
#if WINDOWS
using Laveyana.LavPulse.Controls;
#endif

namespace Laveyana.LavPulse;

public sealed class App : Application
{
#if LAVEYANA_SHARED_UI
    private readonly PlayerUiScopes _uiScopes;

    public App(UiScopeFactory factory) => _uiScopes = new(factory);
#endif
    /// <summary>Creates a mixer window and binds its playback and import lifetime to the window.</summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
#if LAVEYANA_SHARED_UI
        var lease = _uiScopes.OpenWindow();
        MainPage page;
        Window window;
        try
        {
            page = new MainPage(lease.Scope.Stopping);
            window = new Window(page) { Title = "LavPulse" };
        }
        catch
        {
            // MAUI window creation is synchronous; observe asynchronous scope cleanup.
            _ = ReleaseWindowScopeAsync(lease);
            throw;
        }
#else
        var page = new MainPage();
        var window = new Window(page) { Title = "LavPulse" };
#endif
        void OnThemeChanged(object? sender, AppThemeChangedEventArgs args) => page.RefreshAppearance();
        RequestedThemeChanged += OnThemeChanged;
        window.Destroying += (_, _) => RequestedThemeChanged -= OnThemeChanged;
        window.Created += (_, _) => page.RefreshAppearance();
#if WINDOWS
        WindowsWindowChrome.Configure(window, page.RefreshAppearance);
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            {
                WindowsMouseNavigation.Attach(native, page.TryNavigateBack, page.TryNavigateForward);
                native.VisibilityChanged += OnVisibilityChanged;
                window.Destroying += (_, _) => native.VisibilityChanged -= OnVisibilityChanged;
            }
        };

        void OnVisibilityChanged(object sender, Microsoft.UI.Xaml.WindowVisibilityChangedEventArgs args) =>
            page.SetWindowVisible(args.Visible);
#elif ANDROID
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is MainActivity activity)
            {
                activity.PlayerVisibilityChanged += page.SetWindowVisible;
                activity.DisplayClockRefreshRequested += page.RefreshDisplayClock;
                activity.OverlayDismissRequested = page.TryDismissOverlay;
                activity.SetPlayerOnLockScreen(page.ShowOnLockScreen);
                page.SetWindowVisible(activity.IsPlayerVisible);
                window.Destroying += (_, _) =>
                {
                    activity.PlayerVisibilityChanged -= page.SetWindowVisible;
                    activity.DisplayClockRefreshRequested -= page.RefreshDisplayClock;
                    activity.OverlayDismissRequested = null;
                };
            }
        };
#elif IOS || MACCATALYST
        window.Activated += (_, _) => page.SetWindowVisible(true);
        window.Deactivated += (_, _) => page.SetWindowVisible(false);
        window.Stopped += (_, _) => page.SetWindowVisible(false);
#endif
        void OnFilesRequested() => window.Dispatcher.Dispatch(() =>
        {
#if WINDOWS
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            {
                if (native.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                    presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                    presenter.Restore();
                native.Activate();
            }
#endif
            page.ProcessSystemTrackRequests();
        });

        SystemTrackRequests.Received += OnFilesRequested;
        window.Activated += (_, _) => page.ActivateSystemTrackRequests();
        window.Destroying += (_, _) => SystemTrackRequests.Received -= OnFilesRequested;
        window.Destroying += async (_, _) =>
        {
            try
            {
                await page.CloseAsync();
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
#if LAVEYANA_SHARED_UI
            finally
            {
                // Join player work before releasing the owning window's DI services.
                await ReleaseWindowScopeAsync(lease);
            }
#endif
        };
        return window;
    }

#if LAVEYANA_SHARED_UI
    private static async Task ReleaseWindowScopeAsync(PlayerUiScopes.WindowLease lease)
    {
        try { await lease.DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }
#endif
}
