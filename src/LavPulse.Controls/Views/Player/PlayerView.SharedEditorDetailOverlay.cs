#if LAVPULSE_OWNED_WORKSPACE
using System.Threading;
using Laveyana.Maui.UI.Overlays;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    // A detail overlay may edit live list settings, but does not own the
    // underlying information page, editor draft or its navigation result.
    private async Task ShowSharedEditorDetailAsync(View trigger, View content, string heading,
        double width, double height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (HasActionOverlay || _sharedOverlayHost is not { } host ||
            !trigger.IsLoaded || trigger.Window != Window || !trigger.IsVisible ||
            content.Parent is not null) return;

        var close = MixerStyle.Button("Готово");
        close.MinimumWidthRequest = 64;
        SemanticProperties.SetDescription(close, "Закрыть настройки");
        var title = MixerStyle.RoleLabel(heading, MixerTextRole.Title);
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        header.Add(title);
        header.Add(close, 1);
        var layout = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
        layout.Add(header);
        layout.Add(content, row: 1);
        var card = new Border();
        MixerStyle.StyleCard(card, layout);
        MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Overlay);
        card.Padding = 10;

        UiOverlaySession? session = null;
        void Resize(object? sender, EventArgs args)
        {
            if (double.IsFinite(Width) && Width > 32)
            {
                double nextWidth = Math.Min(width, Width - 32);
#if LAVPULSE_ADAPTIVE_OVERLAYS && (ANDROID || IOS)
                if (Height > Width && Width < 836) nextWidth = Width;
#endif
                if (card.WidthRequest != nextWidth) card.WidthRequest = nextWidth;
            }
            if (double.IsFinite(Height) && Height > 32)
            {
                double nextHeight = Math.Min(height, Height - 32);
#if LAVPULSE_ADAPTIVE_OVERLAYS && (ANDROID || IOS)
                if (Height > Width && Width < 836) nextHeight = Math.Min(height, Math.Max(1, Height - 36));
#endif
                if (card.HeightRequest != nextHeight) card.HeightRequest = nextHeight;
            }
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
            close.Clicked += Dismiss;
            Resize(null, EventArgs.Empty);
            session = host.Show(card, new UiOverlayOptions
            {
                Anchor = trigger, IsModal = true, DismissOnBack = true,
#if LAVPULSE_ADAPTIVE_OVERLAYS && (ANDROID || IOS)
                Placement = UiOverlayPlacementMode.AdaptiveBottomSheet,
#endif
                DismissOnOutsideTap = true,
#if LAVPULSE_SHARED_OVERLAY_EXIT
                ExitFadeSeconds = SharedExitFadeSeconds,
#endif
                InitialFocus = close
            });
            _sharedActionSession = session;
            _sharedActionOpening = false;
            BeginSharedOverlayReveal(session, card);
            await session.Completion.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        finally
        {
            _sharedActionOpening = false;
            SizeChanged -= Resize;
            close.Clicked -= Dismiss;
            try
            {
                if (session is not null && !session.Completion.IsCompleted) session.Close();
            }
            finally
            {
                if (session is not null) FinishSharedOverlayReveal(session);
                if (ReferenceEquals(_sharedActionSession, session)) _sharedActionSession = null;
                // The caller's view is borrowed, not owned by the card.
                layout.Children.Remove(content);
            }
        }
    }
}
#endif
