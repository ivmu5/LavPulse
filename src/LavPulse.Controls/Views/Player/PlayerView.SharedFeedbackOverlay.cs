#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Overlays;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private UiOverlaySession? _sharedFeedbackSession;
    private View? _sharedFeedbackTrigger;

    // Persistent invocations use a true modal. Held gestures keep the native
    // source enabled and use the exclusive captured-pointer surface.
    private async Task<bool> ShowSharedFeedbackMenuAsync(View trigger, AnalysisFeedbackMenu menu, bool held)
    {
        if (!CanStartFeedback || _sharedOverlayHost is not { } host || menu.Parent is not null) return false;
        UiOverlaySession? session = null;
#if LAVPULSE_SHARED_UI_126124
        // Capture the subscribed root: StopSharedOverlayHost clears its field
        // before closing the session.
        var overlayRoot = _sharedOverlayRoot;
#endif
        void SyncAnchor(object? sender, EventArgs args) =>
            TryGetFeedbackGeometry(trigger, menu, out _, out _);

        void Resize(object? sender, EventArgs args)
        {
#if LAVPULSE_SHARED_UI_126124
            var viewport = overlayRoot ?? this;
#else
            var viewport = this;
#endif
            // The captured-pointer host already arranges its visual to the
            // entire root; only the ordinary modal needs explicit requests.
            if (!held && double.IsFinite(viewport.Width) && viewport.Width > 0)
            {
                double width = viewport.Width > 16 ? viewport.Width - 16 : viewport.Width;
                if (menu.WidthRequest != width) menu.WidthRequest = width;
            }
            if (!held && double.IsFinite(viewport.Height) && viewport.Height > 0)
            {
                double height = viewport.Height > 16 ? viewport.Height - 16 : viewport.Height;
                if (menu.HeightRequest != height) menu.HeightRequest = height;
            }
            SyncAnchor(sender, args);
        }

        void TriggerUnloaded(object? sender, EventArgs args)
        {
            if (session is not { } exact || !ReferenceEquals(_sharedFeedbackSession, exact)) return;
            try { exact.Close(); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }

        _sharedActionOpening = true;
        _feedbackMenu = menu;
        _sharedFeedbackTrigger = trigger;
        try
        {
            SizeChanged += Resize;
#if LAVPULSE_SHARED_UI_126124
            if (overlayRoot is { } root) root.SizeChanged += Resize;
#endif
            trigger.SizeChanged += SyncAnchor;
            trigger.Unloaded += TriggerUnloaded;
            menu.Surface.Loaded += SyncAnchor;
            menu.Surface.SizeChanged += SyncAnchor;
            menu.AnimationChanged += SyncUiFrames;
            Resize(null, EventArgs.Empty);
            session = host.Show(menu,
#if LAVPULSE_CAPTURED_POINTER_OVERLAYS
                held
                    ? new UiOverlayOptions { PointerCaptureOwner = trigger, DismissOnOutsideTap = true }
                    :
#endif
                new UiOverlayOptions { IsModal = true, DismissOnBack = true, DismissOnOutsideTap = true });
            _sharedFeedbackSession = _sharedActionSession = session;
            _sharedActionOpening = false;
            SyncUiFrames();
            var reason = await session.Completion;
            menu.StopInput();
            return reason == UiOverlayCloseReason.Programmatic && session.CloseError is null;
        }
        finally
        {
            _sharedActionOpening = false;
            SizeChanged -= Resize;
#if LAVPULSE_SHARED_UI_126124
            if (overlayRoot is { } root) root.SizeChanged -= Resize;
#endif
            trigger.SizeChanged -= SyncAnchor;
            trigger.Unloaded -= TriggerUnloaded;
            menu.Surface.Loaded -= SyncAnchor;
            menu.Surface.SizeChanged -= SyncAnchor;
            menu.AnimationChanged -= SyncUiFrames;
            try
            {
                if (session is not null && !session.Completion.IsCompleted) session.Close();
            }
            finally
            {
                if (ReferenceEquals(_sharedFeedbackSession, session))
                {
                    _sharedFeedbackSession = null;
                    _sharedFeedbackTrigger = null;
                }
                if (ReferenceEquals(_sharedActionSession, session)) _sharedActionSession = null;
                if (ReferenceEquals(_feedbackMenu, menu)) _feedbackMenu = null;
                try { menu.ReleaseGraphics(); }
                finally { SyncUiFrames(); }
            }
        }
    }
}
#endif
