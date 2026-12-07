using Microsoft.Maui.ApplicationModel;
using Laveyana.LavPulse.Tracks;
#if LAVEYANA_SHARED_UI
using Laveyana.Maui.UI.Core;
#endif
#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Input;
#endif
#if WINDOWS
using Laveyana.LavPulse.Controls;
#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Windows.Input;
#endif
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
        MainPage? initializingPage = null;
        IAsyncDisposable? workspace = null;
        Window window;
        try
        {
            page = new MainPage(lease.Scope.Stopping);
            initializingPage = page;
            window = new Window(page) { Title = "LavPulse" };
#if LAVPULSE_OWNED_WORKSPACE
            workspace = page.AttachOwnedWorkspace(window, lease.Scope);
#endif
        }
        catch
        {
            // MAUI window creation is synchronous. Join any constructed player's
            // shutdown before releasing its owner, and observe cleanup failures.
            _ = ClosePlayerWindowAsync(initializingPage, workspace, lease);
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
#if LAVPULSE_OWNED_WORKSPACE
        WindowsWindowChrome.Configure(window, page.RefreshAppearance, page.PlayerSurface, page.NavigationRouter);
        UiWindowsInputAdapter? nativeInput = null;
#else
        WindowsWindowChrome.Configure(window, page.RefreshAppearance, page.PlayerSurface);
#endif
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            {
#if LAVPULSE_OWNED_WORKSPACE
                if (nativeInput is null && page.NavigationRouter is { } router && native.Content is Microsoft.UI.Xaml.UIElement)
                {
                    nativeInput = UiWindowsInputAdapter.Attach(window, router);
                    window.Destroying += (_, _) =>
                    {
                        nativeInput?.Dispose();
                        nativeInput = null;
                    };
                }
#else
                WindowsMouseNavigation.Attach(native, page.TryNavigateBack, page.TryNavigateForward);
#endif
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
#if LAVPULSE_OWNED_WORKSPACE
                if (page.NavigationRouter is { } router)
                    activity.AttachNavigationInput(router);
#else
                activity.OverlayDismissRequested = page.TryDismissOverlay;
#endif
                activity.SetPlayerOnLockScreen(page.ShowOnLockScreen);
                page.SetWindowVisible(activity.IsPlayerVisible);
                window.Destroying += (_, _) =>
                {
                    activity.PlayerVisibilityChanged -= page.SetWindowVisible;
                    activity.DisplayClockRefreshRequested -= page.RefreshDisplayClock;
#if LAVPULSE_OWNED_WORKSPACE
                    activity.DetachNavigationInput();
#endif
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
#if LAVEYANA_SHARED_UI
            await ClosePlayerWindowAsync(page, workspace, lease);
#else
            try { await page.CloseAsync(); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
#endif
        };
        return window;
    }

#if LAVEYANA_SHARED_UI
    private static async Task ClosePlayerWindowAsync(MainPage? page, IAsyncDisposable? workspace,
        PlayerUiScopes.WindowLease lease)
    {
        // Keep the visual tree and DI services available while playback and saves finish.
        try
        {
            if (page is not null) await page.CloseAsync();
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        finally
        {
            try
            {
#if LAVPULSE_OWNED_WORKSPACE
                try { page?.StopOwnedWorkspaceUpdates(); }
                finally
                {
                    if (workspace is not null) await workspace.DisposeAsync();
                }
#else
                if (workspace is not null) await workspace.DisposeAsync();
#endif
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
            finally
            {
                // The workspace already released the transferred scope on success.
                // Disposing the lease joins the same scope shutdown and releases the root.
                try { await lease.DisposeAsync(); }
                catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
            }
        }
    }
#endif
}
