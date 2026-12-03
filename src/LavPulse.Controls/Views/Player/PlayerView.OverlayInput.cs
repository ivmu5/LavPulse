namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private IDisposable? _actionInput;
    private bool _actionCoversDetail;

    private void PresentActionOverlay(TaskCompletionSource<string?> result, View content)
    {
        _actionOverlayResult = result;
        _actionCoversDetail = _closeTrackDetail is not null;
        _actionOverlayHost.ZIndex = _actionCoversDetail ? 120 : 100;
        _actionInput = _actionCoversDetail ? BlockOverlayInput(_trackDetailHost) : BlockOverlayInput(_body, _panelHost, _informationHost);
        _actionOverlayHost.Content = content;
        _actionOverlayHost.IsVisible = true;
        SyncUiFrames();
    }

    private static IDisposable BlockOverlayInput(params VisualElement[] elements)
    {
        var states = new Action[elements.Length];
        for (int i = 0; i < elements.Length; i++)
            states[i] = BlockOverlayElement(elements[i]);
        return new OverlayInputLease(states);
    }

    private static Action BlockOverlayElement(VisualElement element)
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
            return () =>
            {
                element.InputTransparent = transparent;
                if (!ReferenceEquals(group, element.Handler?.PlatformView)) return;
                group.DescendantFocusability = descendants;
                group.ImportantForAccessibility = accessibility;
                if (focus is { IsAttachedToWindow: true, IsShown: true }) focus.RequestFocus();
            };
        }
#endif
        bool enabled = element.IsEnabled;
        element.IsEnabled = false;
        return () =>
        {
            element.IsEnabled = enabled;
            element.InputTransparent = transparent;
        };
    }

    private sealed class OverlayInputLease(Action[] states) : IDisposable
    {
        private Action[]? _states = states;

        public void Dispose()
        {
            if (_states is not { } current) return;
            _states = null;
            for (int i = current.Length - 1; i >= 0; i--) current[i]();
        }
    }
}
