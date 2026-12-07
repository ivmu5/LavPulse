#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Overlays;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private SharedOverlayReveal? _sharedOverlayReveal;

    // Opacity only: preserve the measured anchor geometry, the first hit
    // target and the scope's focus. Use the existing display clock rather
    // than another MAUI animation timer. A held feedback wheel is excluded.
    private void BeginSharedOverlayReveal(UiOverlaySession session, View card)
    {
        if (_uiFramesSuspended || session.Completion.IsCompleted) return;
        FinishSharedOverlayReveal();
        _sharedOverlayReveal = new(session, card);
        card.Opacity = .65;
        SyncUiFrames();
    }

    private void AdvanceSharedOverlayReveal(double time)
    {
        if (_sharedOverlayReveal is not { } reveal) return;
        if (reveal.Session.Completion.IsCompleted)
        {
            FinishSharedOverlayReveal(reveal.Session);
            return;
        }
        reveal.Start ??= time;
        double progress = PlayerMotion.OverlayReveal(time - reveal.Start.Value);
        if (progress >= 1)
        {
            FinishSharedOverlayReveal(reveal.Session);
            return;
        }
        reveal.Card.Opacity = .65 + .35 * progress;
    }

    private void FinishSharedOverlayReveal(UiOverlaySession? session = null)
    {
        if (_sharedOverlayReveal is not { } reveal ||
            session is not null && !ReferenceEquals(reveal.Session, session)) return;
        _sharedOverlayReveal = null;
        reveal.Card.Opacity = 1;
        SyncUiFrames();
    }

    private sealed class SharedOverlayReveal(UiOverlaySession session, View card)
    {
        internal UiOverlaySession Session { get; } = session;
        internal View Card { get; } = card;
        internal double? Start;
    }
}
#endif
