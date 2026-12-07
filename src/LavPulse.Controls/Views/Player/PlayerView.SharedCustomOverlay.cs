#if LAVPULSE_ADAPTIVE_OVERLAYS
using Laveyana.Maui.UI.Navigation;
using Laveyana.Maui.UI.Overlays;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private SharedCustomOverlay? _sharedCustom;

    private sealed record SharedCustomOverlay(View View, UiOverlaySession Session, Action Closed,
        EventHandler Resize, double PreviousWidth, double PreviousHeight);

    private bool IsOnlySharedCustomOverlay(View view) =>
        _sharedCustom is { } custom && ReferenceEquals(custom.View, view) &&
        !custom.Session.Completion.IsCompleted && !_sharedActionOpening &&
        (_sharedActionSession is null || _sharedActionSession.Completion.IsCompleted) && !HasLegacyActionOverlay;

    private bool CanOpenSharedCustomChild(View? trigger)
    {
        if (_sharedCustom is not { } custom || !IsOnlySharedCustomOverlay(custom.View)) return false;
        for (Element? element = trigger; element is not null; element = element.Parent)
            if (ReferenceEquals(element, custom.View)) return true;
        return false;
    }

    internal bool TryShowSharedCustomOverlay(View view, UiNavigationScope scope, Action closed)
    {
        if (HasActionOverlay || _sharedOverlayHost is not { } host || view.Parent is not null) return false;
        double previousWidth = view.WidthRequest, previousHeight = view.HeightRequest;
        void Resize(object? sender, EventArgs args)
        {
            // The palette owns its inner responsive card; the host supplies
            // the containing viewport, not a second card or a second scrim.
            if (double.IsFinite(Width) && Width > 16 && view.WidthRequest != Width - 16)
                view.WidthRequest = Width - 16;
            if (double.IsFinite(Height) && Height > 16 && view.HeightRequest != Height - 16)
                view.HeightRequest = Height - 16;
        }
        _sharedActionOpening = true;
        UiOverlaySession? session = null;
        try
        {
            SizeChanged += Resize;
            Resize(null, EventArgs.Empty);
            session = host.Show(view, new UiOverlayOptions
            {
                IsModal = true, DismissOnBack = true, BackNavigationScope = scope
            });
            if (session.Completion.IsCompleted)
                return false;
            var custom = new SharedCustomOverlay(view, session, closed, Resize, previousWidth, previousHeight);
            _sharedCustom = custom;
            _ = ObserveSharedCustomOverlayAsync(custom);
            return true;
        }
        finally
        {
            _sharedActionOpening = false;
            if (_sharedCustom is null)
            {
                try { if (session is not null && !session.Completion.IsCompleted) session.Close(); }
                finally
                {
                    SizeChanged -= Resize;
                    view.WidthRequest = previousWidth;
                    view.HeightRequest = previousHeight;
                }
            }
        }
    }

    private async Task ObserveSharedCustomOverlayAsync(SharedCustomOverlay custom)
    {
        try
        {
            await custom.Session.Completion;
            // Programmatic presenter close cleans up synchronously. An old
            // observer must never clear a reopened editor after rollback.
            if (Dispatcher.IsDispatchRequired)
            {
                if (!Dispatcher.Dispatch(() => FinishSharedCustomOverlaySafely(custom)))
                    System.Diagnostics.Debug.WriteLine("Shared overlay owner rejected completion dispatch.");
            }
            else FinishSharedCustomOverlay(custom);
        }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
    }

    private void FinishSharedCustomOverlaySafely(SharedCustomOverlay custom)
    {
        try { FinishSharedCustomOverlay(custom); }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
    }

    private bool CloseSharedCustomOverlay(SharedCustomOverlay custom)
    {
        if (!ReferenceEquals(_sharedCustom, custom)) return false;
        try
        {
            if (!custom.Session.Completion.IsCompleted && !custom.Session.Close()) return false;
        }
        finally
        {
            if (custom.Session.Completion.IsCompleted) FinishSharedCustomOverlay(custom);
        }
        if (custom.Session.CloseError is { } error) throw new InvalidOperationException(error.Message);
        return true;
    }

    private void FinishSharedCustomOverlay(SharedCustomOverlay custom)
    {
        if (!ReferenceEquals(_sharedCustom, custom)) return;
        _sharedCustom = null;
        SizeChanged -= custom.Resize;
        try
        {
            custom.View.WidthRequest = custom.PreviousWidth;
            custom.View.HeightRequest = custom.PreviousHeight;
        }
        finally { custom.Closed(); }
    }
}
#endif
