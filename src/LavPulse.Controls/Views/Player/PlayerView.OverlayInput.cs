namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private IDisposable? _actionInput;
    private bool _actionCoversDetail;

    private void PresentActionOverlay(TaskCompletionSource<string?> result, View content)
    {
        _actionOverlayResult = result;
        _actionCoversDetail = _closeTrackDetail is not null;
        try
        {
            var host = _actionOverlayHost ??= new ContentView { IsVisible = false };
            host.ZIndex = _actionCoversDetail ? 120 : 100;
            _actionInput = BlockOverlayInput(_actionCoversDetail ? _trackDetailHost : _workspace);
            host.Content = content;
            Children.Add(host);
            host.IsVisible = true;
            SyncUiFrames();
        }
        catch
        {
            CompleteOverlay(result, null);
            throw;
        }
    }

    private static IDisposable BlockOverlayInput(VisualElement element)
    {
        bool transparent = element.InputTransparent;
        element.InputTransparent = true;
#if ANDROID
        if (element.Handler?.PlatformView is global::Android.Views.ViewGroup group)
        {
            var descendants = group.DescendantFocusability;
            var accessibility = group.ImportantForAccessibility;
            var focus = group.FindFocus();
            group.DescendantFocusability = global::Android.Views.DescendantFocusability.BlockDescendants;
            group.ImportantForAccessibility = global::Android.Views.ImportantForAccessibility.NoHideDescendants;
            focus?.ClearFocus();
            return new OverlayInputLease(() =>
            {
                element.InputTransparent = transparent;
                if (!ReferenceEquals(group, element.Handler?.PlatformView)) return;
                group.DescendantFocusability = descendants;
                group.ImportantForAccessibility = accessibility;
                if (focus is { IsAttachedToWindow: true, IsShown: true }) focus.RequestFocus();
            });
        }
#endif
#if WINDOWS
        var host = element.Handler?.PlatformView as global::Microsoft.UI.Xaml.UIElement;
        var focus = host?.XamlRoot is { } root
            ? global::Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) as global::Microsoft.UI.Xaml.UIElement : null;
        if (host is null || !ContainsFocus(host, focus)) focus = null;
#endif
        bool enabled = element.IsEnabled;
        element.IsEnabled = false;
        return new OverlayInputLease(() =>
        {
            element.IsEnabled = enabled;
            element.InputTransparent = transparent;
#if WINDOWS
            if (focus?.XamlRoot is not null && ReferenceEquals(host, element.Handler?.PlatformView))
                focus.Focus(global::Microsoft.UI.Xaml.FocusState.Programmatic);
#endif
        });
    }

#if WINDOWS
    private static bool ContainsFocus(global::Microsoft.UI.Xaml.UIElement host, global::Microsoft.UI.Xaml.UIElement? focus)
    {
        for (global::Microsoft.UI.Xaml.DependencyObject? node = focus; node is not null;
             node = global::Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(host, node)) return true;
        return false;
    }
#endif

    private sealed class OverlayInputLease(Action restore) : IDisposable
    {
        private Action? _restore = restore;

        public void Dispose()
        {
            var restore = _restore;
            _restore = null;
            restore?.Invoke();
        }
    }
}
