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
        Microsoft.UI.Xaml.UIElement? manualKeyRoot = null;
        Microsoft.UI.Xaml.Input.KeyEventHandler manualKeyHandler = async (_, args) =>
        {
            if (args.Handled || !page.CanHandleManualDeckKeys) return;
            var key = args.Key;
            if (key is not (global::Windows.System.VirtualKey.Up or global::Windows.System.VirtualKey.Down or
                global::Windows.System.VirtualKey.Left or global::Windows.System.VirtualKey.Right or
                global::Windows.System.VirtualKey.W or global::Windows.System.VirtualKey.A or
                global::Windows.System.VirtualKey.S or global::Windows.System.VirtualKey.D or
                global::Windows.System.VirtualKey.Q or global::Windows.System.VirtualKey.E or
                global::Windows.System.VirtualKey.Z or global::Windows.System.VirtualKey.X or
                global::Windows.System.VirtualKey.C or global::Windows.System.VirtualKey.V or
                global::Windows.System.VirtualKey.Space or global::Windows.System.VirtualKey.Enter)) return;
            for (var element = args.OriginalSource as Microsoft.UI.Xaml.DependencyObject; element is not null;
                element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
            {
                if (element is Microsoft.UI.Xaml.Controls.TextBox or Microsoft.UI.Xaml.Controls.PasswordBox or
                    Microsoft.UI.Xaml.Controls.RichEditBox or Microsoft.UI.Xaml.Controls.ComboBox or
                    Microsoft.UI.Xaml.Controls.AutoSuggestBox) return;
            }
            args.Handled = true;
            if (args.KeyStatus.WasKeyDown && key is (global::Windows.System.VirtualKey.Space or global::Windows.System.VirtualKey.Enter))
                return;
            try { await page.HandleManualDeckKeyAsync(key); }
            catch (Exception failure) { page.ReportManualDeckKeyFailure(failure); }
        };
        void EnsureManualKeys(object? sender, EventArgs args)
        {
            var root = (window.Handler?.PlatformView as Microsoft.UI.Xaml.Window)?.Content as Microsoft.UI.Xaml.UIElement;
            if (ReferenceEquals(root, manualKeyRoot)) return;
            if (manualKeyRoot is { } previous) previous.PreviewKeyDown -= manualKeyHandler;
            manualKeyRoot = root;
            if (root is not null) root.PreviewKeyDown += manualKeyHandler;
        }
        window.Created += EnsureManualKeys;
        window.Activated += EnsureManualKeys;
        window.Destroying += (_, _) =>
        {
            window.Created -= EnsureManualKeys;
            window.Activated -= EnsureManualKeys;
            if (manualKeyRoot is { } root) root.PreviewKeyDown -= manualKeyHandler;
            manualKeyRoot = null;
        };
#if LAVPULSE_OWNED_WORKSPACE
        WindowsWindowChrome.Configure(window, page.RefreshAppearance, page.PlayerSurface, page.NavigationRouter);
        UiWindowsInputAdapter? nativeInput = null;
        Microsoft.UI.Xaml.Window? inputWindow = null;
        Microsoft.UI.Xaml.UIElement? inputRoot = null;
        bool inputDestroyed = false;

        void ReleaseNativeInput()
        {
            var adapter = nativeInput;
            nativeInput = null;
            inputRoot = null;
            try { adapter?.Dispose(); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
            if (inputWindow is { } previous) previous.VisibilityChanged -= OnVisibilityChanged;
            inputWindow = null;
        }

        void EnsureNativeInput(object? sender, EventArgs args)
        {
            if (inputDestroyed) return;
            if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native ||
                page.NavigationRouter is not { } router)
            {
                ReleaseNativeInput();
                return;
            }
            if (!ReferenceEquals(inputWindow, native))
            {
                ReleaseNativeInput();
                inputWindow = native;
                native.VisibilityChanged += OnVisibilityChanged;
            }
            var root = native.Content as Microsoft.UI.Xaml.UIElement;
            if (nativeInput is not null && root is not null && ReferenceEquals(inputRoot, root)) return;
            if (nativeInput is { } old)
            {
                nativeInput = null;
                inputRoot = null;
                try { old.Dispose(); }
                catch (Exception failure)
                {
                    System.Diagnostics.Debug.WriteLine(failure);
                    return;
                }
            }
            if (root is null) return;
            try
            {
#if LAVPULSE_SHARED_UI_126124
                nativeInput = UiWindowsInputAdapter.Attach(window, router, useNativeMouseMessages: true);
                if (!nativeInput.UsesNativeMouseMessages)
                    System.Diagnostics.Debug.WriteLine("Native mouse compatibility unavailable; using WinUI pointer input.");
#else
                nativeInput = UiWindowsInputAdapter.Attach(window, router);
#endif
                inputRoot = root;
            }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }

        // A Created notification can precede native content readiness. Retry
        // on activation, without installing a second adapter for the same root.
        window.Created += EnsureNativeInput;
        window.Activated += EnsureNativeInput;
        window.Destroying += (_, _) =>
        {
            inputDestroyed = true;
            window.Created -= EnsureNativeInput;
            window.Activated -= EnsureNativeInput;
            ReleaseNativeInput();
        };
#else
        WindowsWindowChrome.Configure(window, page.RefreshAppearance, page.PlayerSurface);
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            {
                WindowsMouseNavigation.Attach(native, page.TryNavigateBack, page.TryNavigateForward);
                native.VisibilityChanged += OnVisibilityChanged;
                window.Destroying += (_, _) => native.VisibilityChanged -= OnVisibilityChanged;
            }
        };
#endif

        void OnVisibilityChanged(object sender, Microsoft.UI.Xaml.WindowVisibilityChangedEventArgs args) =>
            page.SetWindowVisible(args.Visible);
#elif ANDROID
#if LAVPULSE_OWNED_WORKSPACE
        MainActivity? inputActivity = null;
        Action? releaseInput = null;
        bool inputDestroyed = false;

        void ReleaseActivityInput()
        {
            if (inputActivity is { } previous)
            {
                previous.PlayerVisibilityChanged -= page.SetWindowVisible;
                previous.DisplayClockRefreshRequested -= page.RefreshDisplayClock;
                previous.QueueTouchObserved -= page.PlayerSurface.ObserveAndroidQueueTouch;
            }
            inputActivity = null;
            var release = releaseInput;
            releaseInput = null;
            try { release?.Invoke(); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }

        void EnsureActivityInput(object? sender, EventArgs args)
        {
            if (inputDestroyed) return;
            if (window.Handler?.PlatformView is not MainActivity activity ||
                page.NavigationRouter is not { } router)
            {
                ReleaseActivityInput();
                return;
            }
            if (!ReferenceEquals(inputActivity, activity))
            {
                ReleaseActivityInput();
                inputActivity = activity;
                activity.PlayerVisibilityChanged += page.SetWindowVisible;
                activity.DisplayClockRefreshRequested += page.RefreshDisplayClock;
                activity.QueueTouchObserved += page.PlayerSurface.ObserveAndroidQueueTouch;
                activity.SetPlayerOnLockScreen(page.ShowOnLockScreen);
            }
            if (releaseInput is null)
            {
                try { releaseInput = activity.AttachNavigationInput(router); }
                catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
            }
            page.SetWindowVisible(activity.IsPlayerVisible);
        }

        window.Created += EnsureActivityInput;
        window.Activated += EnsureActivityInput;
        window.Destroying += (_, _) =>
        {
            inputDestroyed = true;
            window.Created -= EnsureActivityInput;
            window.Activated -= EnsureActivityInput;
            ReleaseActivityInput();
        };
#else
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is MainActivity activity)
            {
                activity.PlayerVisibilityChanged += page.SetWindowVisible;
                activity.DisplayClockRefreshRequested += page.RefreshDisplayClock;
                activity.QueueTouchObserved += page.PlayerSurface.ObserveAndroidQueueTouch;
                activity.OverlayDismissRequested = page.TryDismissOverlay;
                activity.SetPlayerOnLockScreen(page.ShowOnLockScreen);
                page.SetWindowVisible(activity.IsPlayerVisible);
                window.Destroying += (_, _) =>
                {
                    activity.PlayerVisibilityChanged -= page.SetWindowVisible;
                    activity.DisplayClockRefreshRequested -= page.RefreshDisplayClock;
                    activity.QueueTouchObserved -= page.PlayerSurface.ObserveAndroidQueueTouch;
                    activity.OverlayDismissRequested = null;
                };
            }
        };
#endif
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

