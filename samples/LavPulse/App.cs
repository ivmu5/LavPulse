using Microsoft.Maui.ApplicationModel;
using Laveyana.LavPulse.Tracks;
#if LAVPULSE_V1_UI
using Laveyana.Maui.UI.Core;
#endif
#if WINDOWS
using Laveyana.LavPulse.Controls;
#endif

namespace Laveyana.LavPulse;

public sealed class App : Application
{
#if LAVPULSE_V1_UI
    private readonly UiScope _uiApplication;
    public App(UiScopeFactory scopes) => _uiApplication = scopes.CreateApplication();
#endif
    /// <summary>Creates a mixer window and binds its playback and import lifetime to the window.</summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = new MainPage();
        var window = new Window(page) { Title = "LavPulse" };
#if LAVPULSE_V1_UI
        page.UseUiV1(window, _uiApplication);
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
#if LAVPULSE_V1_UI
                if (page.PreviewInput is { } router)
                {
                    var input = Laveyana.Maui.UI.Windows.Input.UiWindowsInputAdapter.Attach(window, router);
                    window.Destroying += (_, _) => input.Dispose();
                }
                else
#endif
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
#if LAVPULSE_V1_UI
                if (page.PreviewInput is { } router)
                {
                    var input = new Laveyana.Maui.UI.Android.Input.UiAndroidInputAdapter(activity, router);
                    window.Destroying += (_, _) => input.Dispose();
                }
#endif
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
        window.Destroying += async (_, _) => await page.CloseAsync();
        return window;
    }
}
