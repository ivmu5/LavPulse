#if LAVPULSE_OWNED_WORKSPACE
using System.Threading;
using Laveyana.Maui.UI.Overlays;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private UiOverlayHost? _sharedOverlayHost;
#if LAVPULSE_SHARED_UI_126124
    private VisualElement? _sharedOverlayRoot;
    private static readonly WorkspaceVisualOwners<Element, PlayerView> SharedVisualOwners = new();
#endif
    private UiOverlaySession? _sharedActionSession;
    private bool _sharedActionOpening;

    private bool HasSharedActionOverlay => _sharedActionOpening ||
#if LAVPULSE_ADAPTIVE_OVERLAYS
        _sharedCustom is not null ||
#endif
        _sharedActionSession is { } session && !session.Completion.IsCompleted;

    internal bool CanUseSharedEditorOverlay => _sharedOverlayHost is not null && !HasLegacyActionOverlay;

    private Task? ActiveSharedOverlayCompletion =>
        _sharedActionSession is { } session && !session.Completion.IsCompleted ? session.Completion :
#if LAVPULSE_ADAPTIVE_OVERLAYS
        _sharedCustom is { } custom && !custom.Session.Completion.IsCompleted ? custom.Session.Completion :
#endif
        null;

    /// <summary>Uses the workspace's own modal and overlay input targets.</summary>
    public void AttachSharedOverlayHost(UiOverlayHost host
#if LAVPULSE_SHARED_UI_126124
        , View root
#endif
        )
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_sharedOverlayHost is not null)
            throw new InvalidOperationException("The player's shared overlay host is already attached.");
#if LAVPULSE_SHARED_UI_126124
        ArgumentNullException.ThrowIfNull(root);
        host.ModalBackdropOpacity = MenuBackdropOpacity;
        SharedVisualOwners.Register(root, this);
        _sharedOverlayRoot = root;
#endif
        _sharedOverlayHost = host;
#if LAVPULSE_SHARED_OVERLAY_EXIT
        SetSharedExitClock(!_uiFramesSuspended);
#endif
    }

    private void StopSharedOverlayHost()
    {
#if LAVPULSE_SHARED_OVERLAY_EXIT
        SetSharedExitClock(false);
#endif
        _sharedOverlayHost = null;
#if LAVPULSE_SHARED_UI_126124
        if (_sharedOverlayRoot is { } root) SharedVisualOwners.Unregister(root, this);
        _sharedOverlayRoot = null;
#endif
        try { TryDismissSharedActionOverlay(); }
        finally
        {
#if LAVPULSE_ADAPTIVE_OVERLAYS
            if (_sharedCustom is { } custom) CloseSharedCustomOverlay(custom);
#endif
        }
    }

    private bool TryDismissSharedActionOverlay()
    {
        // A completed child still awaiting its async cleanup is not an active
        // modal. Do not treat its failed Close as permission to close a parent.
        if (_sharedActionSession is { } action && !action.Completion.IsCompleted)
            return action.Close();
#if LAVPULSE_ADAPTIVE_OVERLAYS
        if (_sharedCustom is { } custom) return CloseSharedCustomOverlay(custom);
#endif
        return false;
    }

#if LAVPULSE_SHARED_UI_126124
    private void SyncSharedBackdropOpacity()
    {
        if (_sharedOverlayHost is { } host) host.ModalBackdropOpacity = MenuBackdropOpacity;
    }

    // List gestures report coordinates relative to PlayerView, whereas
    // UiOverlayOptions.AnchorPoint is relative to the embedded workspace root.
    private Point? ToSharedOverlayPoint(Point point)
    {
        if (_sharedOverlayRoot is not View root || root.Window != Window || !root.IsLoaded) return null;
        try
        {
            if (GetDropdownAnchor(root) is not { } bounds) return null;
            var mapped = SharedOverlayCoordinates.Map(point.X, point.Y, bounds.X, bounds.Y,
                bounds.Width, bounds.Height, root.Width, root.Height);
            return mapped is { } position ? new Point(position.X, position.Y) : null;
        }
        catch (Exception failure)
        {
            System.Diagnostics.Debug.WriteLine(failure);
            return null;
        }
    }
#endif

    private async Task<bool> ShowSharedMessageAsync(string title, string message, string accept,
        string? cancel, CancellationToken token, bool departureConfirmation = false)
    {
        token.ThrowIfCancellationRequested();
        if (HasActionOverlay || _sharedOverlayHost is not { } host) return false;

        var decision = new SharedMessageDecision();
        var heading = MixerStyle.RoleLabel(title, MixerTextRole.Title);
        SemanticProperties.SetDescription(heading, title);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
        var body = new ScrollView
        {
            Content = MixerStyle.RoleLabel(message, MixerTextRole.Body, MixerColor.Muted),
            VerticalScrollBarVisibility = ScrollBarVisibility.Default
        };
        var buttons = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        var confirm = MixerStyle.Button(accept, primary: true);
        confirm.HorizontalOptions = LayoutOptions.Fill;
        buttons.Add(confirm);
        ImageButton? dismiss = null;
        if (cancel is not null)
        {
            dismiss = MixerStyle.IconButton("player_cancel.png", 44);
            SemanticProperties.SetDescription(dismiss, cancel);
            ToolTipProperties.SetText(dismiss, cancel);
            buttons.Add(dismiss, 1);
        }

        var layout = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            RowSpacing = 10
        };
        layout.Add(heading);
        layout.Add(body, row: 1);
        layout.Add(buttons, row: 2);
        var card = new Border();
        MixerStyle.StyleCard(card, layout);
        MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Overlay);
        card.Padding = new Thickness(15, 13);
        void Resize(object? sender, EventArgs args)
        {
            // Reserve room for headings and actions, keeping long messages scrollable.
            if (double.IsFinite(Width) && Width > 32)
            {
                double width = Math.Min(520, Width - 32);
                if (card.WidthRequest != width) card.WidthRequest = width;
            }
            if (double.IsFinite(Height) && Height > 32)
            {
                double maximum = Height - 32;
                double headingHeight = double.IsFinite(heading.Height) ? Math.Max(28, heading.Height) : 28;
                double buttonHeight = double.IsFinite(buttons.Height) ? Math.Max(44, buttons.Height) : 44;
                double bodyHeight = Math.Max(24, maximum -
                    card.Padding.VerticalThickness - 20 - headingHeight - buttonHeight);
                if (card.MaximumHeightRequest != maximum) card.MaximumHeightRequest = maximum;
                if (body.MaximumHeightRequest != bodyHeight) body.MaximumHeightRequest = bodyHeight;
            }
        }

        UiOverlaySession? session = null;
        void Accept(object? sender, EventArgs args)
        {
            if (token.IsCancellationRequested || session is not { } exact ||
                exact.Completion.IsCompleted || !ReferenceEquals(_sharedActionSession, exact)) return;
            try { decision.TryAccept(exact.Close); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
        void Dismiss(object? sender, EventArgs args)
        {
            if (session is not { } exact || !ReferenceEquals(_sharedActionSession, exact)) return;
            try { exact.Close(); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
        _sharedActionOpening = true;
        try
        {
            SizeChanged += Resize;
            heading.SizeChanged += Resize;
            buttons.SizeChanged += Resize;
            confirm.Clicked += Accept;
            if (dismiss is not null) dismiss.Clicked += Dismiss;
            Resize(null, EventArgs.Empty);
            session = host.Show(card, new UiOverlayOptions
            {
                IsModal = true, DismissOnBack = true, DismissOnOutsideTap = false,
#if LAVPULSE_SHARED_GUARD_DISMISSAL
                DismissWhileNavigationPending = departureConfirmation && cancel is not null,
#endif
#if LAVPULSE_SHARED_OVERLAY_EXIT
                ExitFadeSeconds = SharedExitFadeSeconds,
#endif
                InitialFocus = (VisualElement?)dismiss ?? confirm
            });
            _sharedActionSession = session;
            _sharedActionOpening = false;
            BeginSharedOverlayReveal(session, card);
            var reason = await session.Completion.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return decision.IsAccepted(reason == UiOverlayCloseReason.Programmatic && session.CloseError is null);
        }
        finally
        {
            _sharedActionOpening = false;
            SizeChanged -= Resize;
            heading.SizeChanged -= Resize;
            buttons.SizeChanged -= Resize;
            confirm.Clicked -= Accept;
            if (dismiss is not null) dismiss.Clicked -= Dismiss;
            try
            {
                if (session is not null && !session.Completion.IsCompleted) session.Close();
            }
            finally
            {
                if (session is not null) FinishSharedOverlayReveal(session);
                if (ReferenceEquals(_sharedActionSession, session)) _sharedActionSession = null;
            }
        }
    }
}
#endif
