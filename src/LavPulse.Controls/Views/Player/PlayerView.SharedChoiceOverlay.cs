#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Overlays;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private async Task<string?> ShowSharedChoiceAsync(string title, IReadOnlyList<ActionMenuOption> choices,
        View? trigger = null
#if LAVPULSE_SHARED_UI_126124
        , Point? point = null
#endif
        )
    {
        if (_sharedOverlayHost is not { } host || choices.Count == 0) return null;
#if LAVPULSE_ADAPTIVE_OVERLAYS
        if (HasActionOverlay && !CanOpenSharedCustomChild(trigger)) return null;
        var parent = _sharedCustom;
#else
        if (HasActionOverlay) return null;
#endif
        if (!IsMenuTriggerAvailable(trigger)) return null;

        var decision = new SharedMessageDecision();
        string? selected = null;
        UiOverlaySession? session = null;
        var heading = MixerStyle.RoleLabel(title, MixerTextRole.MenuHeading);
        SemanticProperties.SetDescription(heading, title);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);

        // A compact snapshot avoids observing a mutable source after the menu opens.
        var items = choices.ToArray();
        if (items.Length == 0) return null;
        void Select(ActionMenuOption item)
        {
            if (session is not { } exact || !ReferenceEquals(_sharedActionSession, exact) ||
                exact.Completion.IsCompleted) return;
            try
            {
                if (!IsMenuTriggerAvailable(trigger))
                {
                    exact.Close();
                    return;
                }
                if (decision.TryAccept(exact.Close)) selected = item.Value;
            }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }

        View body;
        View initialFocus;
        List<(Button Button, EventHandler Handler)>? subscriptions = null;
        if (items.Length > EagerMenuOptionLimit)
        {
            body = initialFocus = CreateVirtualMenuOptions(items, Select);
        }
        else
        {
            var buttons = new VerticalStackLayout { Spacing = 2 };
            subscriptions = new(items.Length);
            foreach (var item in items)
            {
                var button = CreateMenuOption(item);
                EventHandler clicked = (_, _) => Select(item);
                button.Clicked += clicked;
                subscriptions.Add((button, clicked));
                buttons.Add(button);
            }
            initialFocus = subscriptions[0].Button;
            body = new ScrollView { Content = buttons, VerticalScrollBarVisibility = ScrollBarVisibility.Default };
        }
        var layout = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            RowSpacing = 5
        };
        layout.Add(heading);
        layout.Add(body, row: 1);

        // A centered menu retains an explicit Back button; anchored dropdowns
        // use the host's outside dismissal and follow the element on resize.
        Button? dismiss = null;
        if (trigger is null
#if LAVPULSE_SHARED_UI_126124
            && point is null
#endif
            )
        {
            dismiss = MixerStyle.Button("Назад", primary: true);
            dismiss.HorizontalOptions = LayoutOptions.Fill;
            layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            layout.Add(dismiss, row: 2);
        }

        var card = new Border();
        MixerStyle.StyleCard(card, layout);
        MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Overlay);
        card.Padding = new Thickness(7, 6);
        void Resize(object? sender, EventArgs args)
        {
            double preferred = trigger is { Width: > 0 } && double.IsFinite(trigger.Width)
                ? Math.Clamp(trigger.Width, 230, 320)
#if LAVPULSE_SHARED_UI_126124
                : point is not null ? 300
#endif
                : 320;
            if (double.IsFinite(Width) && Width > 32)
            {
                double width = Math.Min(preferred, Width - 32);
                if (card.WidthRequest != width) card.WidthRequest = width;
            }
            if (double.IsFinite(Height) && Height > 32)
            {
                double maximum = Height - 32;
                double bodyHeight = TrackListLayout.MenuBodyHeight(maximum, heading.Height, dismiss?.Height ?? 0,
                    22, dismiss is null ? 0 : 44,
                    card.Padding.VerticalThickness + (dismiss is null ? 5 : 10) + 4);
                if (card.MaximumHeightRequest != maximum) card.MaximumHeightRequest = maximum;
                if (body.MaximumHeightRequest != bodyHeight) body.MaximumHeightRequest = bodyHeight;
                // A finite viewport lets the native list measure only realized rows.
                if (body is CollectionView && body.HeightRequest != bodyHeight) body.HeightRequest = bodyHeight;
            }
        }

        void Dismiss(object? sender, EventArgs args)
        {
            if (session is not { } exact || !ReferenceEquals(_sharedActionSession, exact)) return;
            try { exact.Close(); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }

        void TriggerUnloaded(object? sender, EventArgs args) => Dismiss(sender, args);

        _sharedActionOpening = true;
        try
        {
            SizeChanged += Resize;
            heading.SizeChanged += Resize;
            if (trigger is not null)
            {
                trigger.SizeChanged += Resize;
                trigger.Unloaded += TriggerUnloaded;
            }
            if (dismiss is not null)
            {
                dismiss.SizeChanged += Resize;
                dismiss.Clicked += Dismiss;
            }
            Resize(null, EventArgs.Empty);
            session = host.Show(card, new UiOverlayOptions
            {
                Anchor = trigger,
#if LAVPULSE_SHARED_UI_126124
                AnchorPoint = point,
#endif
                // Modal keeps keyboard and accessibility focus out of the
                // underlying screen, as the player's previous menu did.
                IsModal = true,
                DismissOnBack = true,
                DismissOnOutsideTap = true,
#if LAVPULSE_SHARED_OVERLAY_EXIT
                ExitFadeSeconds = SharedExitFadeSeconds,
#endif
                InitialFocus = initialFocus
            });
            _sharedActionSession = session;
            _sharedActionOpening = false;
            BeginSharedOverlayReveal(session, card);
            var reason = await session.Completion;
#if LAVPULSE_ADAPTIVE_OVERLAYS
            if (parent is not null && (!ReferenceEquals(_sharedCustom, parent) ||
                parent.Session.Completion.IsCompleted)) return null;
#endif
            return decision.IsAccepted(reason == UiOverlayCloseReason.Programmatic && session.CloseError is null)
                ? selected : null;
        }
        catch (Exception failure)
        {
            // A detached anchor or a faulted host must not execute a menu action.
            System.Diagnostics.Debug.WriteLine(failure);
            return null;
        }
        finally
        {
            _sharedActionOpening = false;
            SizeChanged -= Resize;
            heading.SizeChanged -= Resize;
            if (trigger is not null)
            {
                trigger.SizeChanged -= Resize;
                trigger.Unloaded -= TriggerUnloaded;
            }
            if (dismiss is not null)
            {
                dismiss.SizeChanged -= Resize;
                dismiss.Clicked -= Dismiss;
            }
            try
            {
                if (session is not null && !session.Completion.IsCompleted) session.Close();
            }
            finally
            {
                if (ReferenceEquals(_sharedActionSession, session)) _sharedActionSession = null;
                if (session is not null) FinishSharedOverlayReveal(session);
                if (body is CollectionView list) list.ItemsSource = null;
                if (subscriptions is not null)
                    foreach (var (button, clicked) in subscriptions) button.Clicked -= clicked;
            }
        }
    }
}
#endif
