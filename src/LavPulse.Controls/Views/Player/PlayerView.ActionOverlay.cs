using System.Threading;

namespace Laveyana.LavPulse.Controls;

/// <summary>A themed menu entry with a stable value, separate from the visible caption.</summary>
public sealed record ActionMenuOption(string Value, string Label, string? Icon = null,
    bool Selected = false, Color? Tint = null);

public sealed partial class PlayerView
{
    private const int EagerMenuOptionLimit = 12;

    private ContentView? _actionOverlayHost;
    private TaskCompletionSource<string?>? _actionOverlayResult;
    private Action? _customOverlayClosed;
    private bool _navigationOwnedCustomOverlay;
    private OverlayRevealMotion? _overlayReveal;
    private Grid? _actionMenuChrome;
    private Border? _actionMenuCard;
    private Action? _placeActionMenu;
    private bool _dismissMenuOutside;
#if LAVPULSE_NEXT_SHARED_UI
    private readonly Laveyana.Maui.UI.Overlays.UiOverlayBackdrop _overlayBackdrop = new() { ZIndex = 99 };
    private bool BackdropNeedsFrames => _overlayBackdrop.NeedsFrames;

    /// <summary>Maximum dimming applied once below the active overlay stack.</summary>
    public double MenuBackdropOpacity
    {
        get => _overlayBackdrop.MaximumOpacity;
        set
        {
            _overlayBackdrop.MaximumOpacity = value;
#if LAVPULSE_SHARED_UI_126124
            SyncSharedBackdropOpacity();
#endif
            SyncUiFrames();
        }
    }

    // The shared modal host owns its own scrim. Do not dim it twice.
    private void UpdateOverlayBackdropTarget() => _overlayBackdrop.SetOpen(HasLegacyActionOverlay);

    private void AdvanceOverlayBackdrop(double time) => _overlayBackdrop.Advance(time);
    private void FinishOverlayBackdrop() => _overlayBackdrop.Finish();
#else
    private readonly BoxView _overlayBackdrop = new() { Color = Colors.Black, Opacity = 0, InputTransparent = true, ZIndex = 99 };
    private double _backdropOpacity = .12, _backdropFrom, _backdropTarget;
    private double? _backdropStart;
    private bool _backdropAnimating;

    /// <summary>Maximum dimming applied once below the active overlay stack.</summary>
    public double MenuBackdropOpacity
    {
        get => _backdropOpacity;
        set
        {
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _backdropOpacity = Math.Clamp(value, 0, 1);
#if LAVPULSE_SHARED_UI_126124
            SyncSharedBackdropOpacity();
#endif
            SyncUiFrames();
        }
    }

    private void UpdateOverlayBackdropTarget()
    {
        double target = HasLegacyActionOverlay ? _backdropOpacity : 0;
        if (target == _backdropTarget) return;
        _backdropTarget = target;
        _backdropFrom = _overlayBackdrop.Opacity;
        _backdropStart = null;
        _backdropAnimating = _backdropFrom != target;
    }

    private void AdvanceOverlayBackdrop(double time)
    {
        if (!_backdropAnimating) return;
        _backdropStart ??= time;
        double phase = PlayerMotion.OverlayReveal(time - _backdropStart.Value);
        _overlayBackdrop.Opacity = _backdropFrom + (_backdropTarget - _backdropFrom) * phase;
        if (phase >= 1) _backdropAnimating = false;
    }
    private bool BackdropNeedsFrames => _backdropAnimating;

    private void FinishOverlayBackdrop()
    {
        _overlayBackdrop.Opacity = _backdropTarget;
        _backdropAnimating = false;
    }
#endif
#if ANDROID
    private readonly int[] _anchorSourceLocation = new int[2];
    private readonly int[] _anchorRootLocation = new int[2];
#endif

    private (Grid Chrome, Border Card) GetLegacyActionMenu()
    {
        if (_actionMenuChrome is { } chrome && _actionMenuCard is { } card) return (chrome, card);

        chrome = new Grid { SafeAreaEdges = SafeAreaEdges.All };
        card = new Border();
        // A nonzero alpha keeps the entire scrim hit-testable on native hosts.
        var scrim = new BoxView { Color = Color.FromRgba(0, 0, 0, 1) };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (_dismissMenuOutside && _actionOverlayResult is { } result) CompleteOverlay(result, null);
        };
        scrim.GestureRecognizers.Add(tap);
        MixerStyle.StyleCard(card, new Grid());
        MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Overlay);
        chrome.Add(scrim);
        chrome.Add(card);
        chrome.SizeChanged += (_, _) => _placeActionMenu?.Invoke();
        card.SizeChanged += (_, _) => _placeActionMenu?.Invoke();
        _actionMenuChrome = chrome;
        _actionMenuCard = card;
        return (chrome, card);
    }

    /// <summary>Displays themed actions within the player window, without an OS dialog.</summary>
    public Task<string?> ChooseActionAsync(string title, IReadOnlyList<string> choices, Point? anchor = null) =>
        ChooseActionAsync(title, choices.Select(choice => new ActionMenuOption(choice, choice)).ToArray(), anchor);

    public Task<string?> ChooseActionAsync(string title, IReadOnlyList<ActionMenuOption> choices, Point? anchor = null)
    {
#if LAVPULSE_OWNED_WORKSPACE
        // A nested legacy surface retains its existing ownership until it migrates.
        if (!HasLegacyActionOverlay && choices.Count != 0)
        {
            if (anchor is null) return ShowSharedChoiceAsync(title, choices);
#if LAVPULSE_SHARED_UI_126124
            if (ToSharedOverlayPoint(anchor.Value) is { } point)
                return ShowSharedChoiceAsync(title, choices, point: point);
            // No valid root coordinates (for example during rotation): remain
            // on the managed host and use a centered menu instead of creating
            // a second input/visual owner.
            return ShowSharedChoiceAsync(title, choices);
#endif
        }
#endif
        return ShowActionOverlayAsync(title, null, choices, null, null, anchor);
    }

    // Use the same overlay host as context menus; dropdowns never expand the
    // underlying panel or create a separate native window.
    public static Task<string?> ChooseDropdownAsync(View trigger, string title, IReadOnlyList<ActionMenuOption> choices)
    {
        if (choices.Count == 0 || FindPlayerFor(trigger) is not { } player || !player.IsMenuTriggerAvailable(trigger))
            return Task.FromResult<string?>(null);
#if LAVPULSE_OWNED_WORKSPACE
        if (!player.HasLegacyActionOverlay)
            return player.ShowSharedChoiceAsync(title, choices, trigger);
#endif
        Rect? anchor = null;
        try { anchor = player.GetDropdownAnchor(trigger); }
        catch (Exception ex)
        {
            // The native visual tree may be rearranged during rotation.
            // Keep the menu usable with the centered fallback.
            System.Diagnostics.Debug.WriteLine(ex);
        }
        return player._actionOverlayResult is null
            ? player.ShowActionOverlayAsync(title, null, choices, null, null, dropdownAnchor: anchor, dropdownTrigger: trigger)
            : player.ChooseOverEditorAsync(title, choices, anchor);
    }

    private bool IsMenuTriggerAvailable(View? trigger)
    {
        if (trigger is null) return true;
        if (!trigger.IsLoaded || trigger.Window != Window || Window is null) return false;
        for (Element? element = trigger; element is not null; element = element.Parent)
            if (element is VisualElement { IsVisible: false }) return false;
        return true;
    }

    private async Task<string?> ChooseOverEditorAsync(string title, IReadOnlyList<ActionMenuOption> choices, Rect? anchor)
    {
        if (_closeTrackDetail is not null) return null;
        string? selected = null;
        void Select(ActionMenuOption choice)
        {
            if (selected is not null || _detailMotion?.IsClosing == true) return;
            selected = choice.Value;
            RequestCloseTrackDetail();
        }
        View panel;
        if (choices.Count <= EagerMenuOptionLimit)
        {
            var stack = new VerticalStackLayout { Spacing = 2 };
            foreach (var choice in choices)
            {
                var button = CreateMenuOption(choice);
                button.Clicked += (_, _) => Select(choice);
                stack.Add(button);
            }
            panel = new ScrollView { Content = stack };
        }
        else panel = CreateVirtualMenuOptions(choices.ToArray(), Select);

        double height = Math.Min(420, 62 + 46d * choices.Count);
        try { await ShowTrackDetailAsync(panel, title, CancellationToken.None, 320, height, anchor, dismissOutside: true); }
        finally { if (panel is CollectionView list) list.ItemsSource = null; }
        return selected;
    }

    private static CollectionView CreateVirtualMenuOptions(ActionMenuOption[] items, Action<ActionMenuOption> select)
    {
        var empty = new ActionMenuOption("", "");
        return new CollectionView
        {
            SelectionMode = SelectionMode.None,
            VerticalScrollBarVisibility = ScrollBarVisibility.Default,
            ItemTemplate = new DataTemplate(() =>
            {
                var button = CreateMenuOption(empty);
                button.IsEnabled = false;
                button.Margin = new Thickness(0, 0, 0, 2);
                MixerStyle.ConfigureButtonIconLayout(button);
                string? previousIcon = null;
                button.BindingContextChanged += (_, _) =>
                {
                    var item = button.BindingContext as ActionMenuOption;
                    if (previousIcon != item?.Icon)
                    {
                        MixerStyle.ClearButtonIcon(button);
                        previousIcon = item?.Icon;
                        if (previousIcon is not null) MixerStyle.UseIcon(button, Button.ImageSourceProperty, previousIcon);
                    }
                    ApplyMenuOption(button, item ?? empty);
                    button.IsEnabled = item is not null;
                };
                button.Clicked += (_, _) =>
                {
                    if (button.BindingContext is ActionMenuOption item) select(item);
                };
                return button;
            }),
            ItemsSource = items
        };
    }

    private static Button CreateMenuOption(ActionMenuOption choice)
    {
        var button = MixerStyle.Button("", icon: choice.Icon);
        button.HorizontalOptions = LayoutOptions.Fill;
        MixerStyle.StyleMenuOption(button);
        button.MinimumHeightRequest = MixerStyle.IsPhone ? 44 : 34;
        button.Padding = new Thickness(7, 3);
        button.CornerRadius = 5;
        ApplyMenuOption(button, choice);
        MixerStyle.UseReadableButtonText(button);
        return button;
    }

    private static void ApplyMenuOption(Button button, ActionMenuOption choice)
    {
        button.Text = choice.Selected ? "✓  " + choice.Label : choice.Label;
        if (choice.Selected)
            MixerStyle.UseColor(button, BackgroundColorProperty, MixerColor.Selected);
        else if (choice.Tint is { } tint && tint.Alpha > 0)
        {
            button.RemoveDynamicResource(BackgroundColorProperty);
            button.BackgroundColor = tint;
        }
        else MixerStyle.UseColor(button, BackgroundColorProperty, MixerColor.Button);
        SemanticProperties.SetDescription(button, choice.Selected ? choice.Label + " (выбрано)" : choice.Label);
    }

    private Rect? GetDropdownAnchor(View trigger)
    {
        // Native coordinates account for scrolling, translated layers and
        // platform density; a missing handler falls back to a centered menu.
        if (trigger.Width <= 0 || trigger.Height <= 0) return null;
#if WINDOWS
        if (trigger.Handler?.PlatformView is global::Microsoft.UI.Xaml.UIElement source &&
            Handler?.PlatformView is global::Microsoft.UI.Xaml.UIElement root)
        {
            var bounds = source.TransformToVisual(root).TransformBounds(
                new global::Windows.Foundation.Rect(0, 0, trigger.Width, trigger.Height));
            return new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }
#elif ANDROID
        if (trigger.Handler?.PlatformView is global::Android.Views.View source &&
            Handler?.PlatformView is global::Android.Views.View root)
        {
            source.GetLocationOnScreen(_anchorSourceLocation);
            root.GetLocationOnScreen(_anchorRootLocation);
            double density = root.Resources?.DisplayMetrics?.Density ?? 1;
            if (density > 0)
                return new Rect((_anchorSourceLocation[0] - _anchorRootLocation[0]) / density,
                    (_anchorSourceLocation[1] - _anchorRootLocation[1]) / density, source.Width / density, source.Height / density);
        }
#elif IOS || MACCATALYST
        if (trigger.Handler?.PlatformView is global::UIKit.UIView source &&
            Handler?.PlatformView is global::UIKit.UIView root)
        {
            var bounds = source.ConvertRectToView(source.Bounds, root);
            return new Rect((double)bounds.X, (double)bounds.Y, (double)bounds.Width, (double)bounds.Height);
        }
#endif
        return null;
    }

    public async Task<bool> ConfirmActionAsync(string title, string message, string accept, string cancel = "Отмена")
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (!HasLegacyActionOverlay) return await ShowSharedMessageAsync(title, message, accept, cancel, default);
#endif
        return await ShowActionOverlayAsync(title, message, [], accept, cancel) == accept;
    }

    /// <summary>Waits for an owned confirmation without leaving its overlay behind on cancellation.</summary>
    public Task<bool> ConfirmActionAsync(string title, string message, string accept, string cancel,
        CancellationToken token) =>
        ConfirmActionCoreAsync(title, message, accept, cancel, token, departureConfirmation: false);

    // Only the dirty-page departure guard requests the narrow out-of-queue
    // dismissal. Other confirmations keep ordinary input routing.
    private Task<bool> ConfirmDepartureActionAsync(string title, string message, string accept, string cancel,
        CancellationToken token) =>
        ConfirmActionCoreAsync(title, message, accept, cancel, token, departureConfirmation: true);

    private async Task<bool> ConfirmActionCoreAsync(string title, string message, string accept, string cancel,
        CancellationToken token, bool departureConfirmation)
    {
        token.ThrowIfCancellationRequested();
#if LAVPULSE_OWNED_WORKSPACE
        if (!HasLegacyActionOverlay)
            return await ShowSharedMessageAsync(title, message, accept, cancel, token, departureConfirmation);
#if LAVPULSE_SHARED_GUARD_DISMISSAL
        // Never start a blocking legacy confirmation behind a different
        // input owner while a managed departure is waiting.
        if (departureConfirmation) return false;
#endif
#endif
        var pending = ShowActionOverlayAsync(title, message, [], accept, cancel);
        var owned = _actionOverlayResult is { } result && ReferenceEquals(result.Task, pending) ? result : null;
        try { return await pending.WaitAsync(token) == accept; }
        finally
        {
            // Cancellation must not dismiss a different dialog opened in the meantime.
            if (owned is not null && ReferenceEquals(_actionOverlayResult, owned))
                CompleteOverlay(owned, null);
        }
    }

    public async Task NotifyActionAsync(string title, string message, string accept = "OK")
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (!HasLegacyActionOverlay)
        {
            await ShowSharedMessageAsync(title, message, accept, null, default);
            return;
        }
#endif
        await ShowActionOverlayAsync(title, message, [], accept, null);
    }

    private bool HasLegacyActionOverlay => _actionOverlayResult is not null || _closeTrackDetail is not null;

    public bool HasActionOverlay => HasLegacyActionOverlay
#if LAVPULSE_OWNED_WORKSPACE
        || HasSharedActionOverlay
#endif
        ;

    internal bool TryShowCustomActionOverlay(View view, Action closed, bool navigationOwned = false)
    {
        if (HasActionOverlay) return false;
        _customOverlayClosed = closed;
        _navigationOwnedCustomOverlay = navigationOwned;
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        PresentActionOverlay(result, view);
        return true;
    }

    internal bool HasOnlyCustomActionOverlay(View view) =>
#if LAVPULSE_ADAPTIVE_OVERLAYS
        IsOnlySharedCustomOverlay(view) ||
#endif
        ReferenceEquals(_actionOverlayHost?.Content, view) && _actionOverlayResult is not null && _closeTrackDetail is null;

    /// <summary>Dismiss ordinary overlays; leave a navigation-owned editor to its scope.</summary>
    public bool TryDismissNavigationOverlay()
    {
#if LAVPULSE_OWNED_WORKSPACE
        // The shared host owns its modal input target. Do not dismiss it twice.
        if (HasSharedActionOverlay) return false;
#endif
        if (!_actionCoversDetail && RequestCloseTrackDetail()) return true;
        return !_navigationOwnedCustomOverlay && TryDismissActionOverlay();
    }

    internal bool TryCloseCustomActionOverlay(View view)
    {
#if LAVPULSE_ADAPTIVE_OVERLAYS
        if (_sharedCustom is { } custom && ReferenceEquals(custom.View, view))
            return CloseSharedCustomOverlay(custom);
#endif
        if (!ReferenceEquals(_actionOverlayHost?.Content, view) || _actionOverlayResult is not { } result) return false;
        CompleteOverlay(result, null);
        return true;
    }

    public bool TryDismissActionOverlay()
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (HasSharedActionOverlay) return TryDismissSharedActionOverlay();
#endif
        if (!_actionCoversDetail && RequestCloseTrackDetail()) return true;
        if (_actionOverlayResult is not { } result) return false;
        CompleteOverlay(result, null);
        return true;
    }

    private Task<string?> ShowActionOverlayAsync(string title, string? message,
        IReadOnlyList<ActionMenuOption> choices, string? accept, string? cancel,
        Point? anchor = null, Rect? dropdownAnchor = null, View? dropdownTrigger = null)
    {
        // Keep one owner; concurrent actions must not replace an awaiting confirmation.
        if (_actionOverlayResult is not null
#if LAVPULSE_OWNED_WORKSPACE
            || HasSharedActionOverlay
#endif
            ) return Task.FromResult<string?>(null);
        if (!IsMenuTriggerAvailable(dropdownTrigger)) return Task.FromResult<string?>(null);
#if ANDROID && LAVPULSE_PERF_TRACE
        using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Ui.ActionMenu");
#endif
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool compact = choices.Count > 0;
        bool dropdown = dropdownAnchor is { } r && double.IsFinite(r.X) && double.IsFinite(r.Y) &&
            double.IsFinite(r.Width) && double.IsFinite(r.Height) && r.Width > 0 && r.Height > 0;
        bool anchored = dropdown || anchor is { } p && double.IsFinite(p.X) && double.IsFinite(p.Y);
        var heading = MixerStyle.RoleLabel(title, compact ? MixerTextRole.MenuHeading : MixerTextRole.Title);
        SemanticProperties.SetDescription(heading, title);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
        void Select(ActionMenuOption choice) =>
            CompleteOverlay(result, IsMenuTriggerAvailable(dropdownTrigger) ? choice.Value : null);
        View scroll;
        CollectionView? virtualOptions = null;
        if (choices.Count > EagerMenuOptionLimit && string.IsNullOrWhiteSpace(message))
        {
            virtualOptions = CreateVirtualMenuOptions(choices.ToArray(), Select);
            scroll = virtualOptions;
        }
        else
        {
            var body = new VerticalStackLayout { Spacing = compact ? 2 : 6 };
            if (!string.IsNullOrWhiteSpace(message))
                body.Add(MixerStyle.RoleLabel(message, MixerTextRole.Body, MixerColor.Muted));
            foreach (var choice in choices)
            {
                var button = CreateMenuOption(choice);
                button.Clicked += (_, _) => Select(choice);
                body.Add(button);
            }
            scroll = new ScrollView { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Default };
        }
        bool showFooter = !compact || !anchored;
        var layout = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            RowSpacing = compact ? 5 : 10
        };
        layout.Add(heading);
        layout.Add(scroll, row: 1);
        // An anchored menu is dismissed by tapping outside or navigating back.
        // Centered fallback menus retain an explicit Back button.
        Grid? footer = null;
        if (showFooter)
        {
            layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            footer = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
            var primary = MixerStyle.Button(accept ?? "Назад", primary: true);
            primary.HorizontalOptions = LayoutOptions.Fill;
            primary.Clicked += (_, _) => CompleteOverlay(result, accept);
            footer.Add(primary);
            if (accept is not null && cancel is not null)
            {
                var dismiss = MixerStyle.IconButton("player_cancel.png", 44);
                SemanticProperties.SetDescription(dismiss, cancel);
                ToolTipProperties.SetText(dismiss, cancel);
                dismiss.Clicked += (_, _) => CompleteOverlay(result, null);
                footer.Add(dismiss, 1);
            }
            layout.Add(footer, row: 2);
        }

        var (overlay, card) = GetLegacyActionMenu();
        card.HorizontalOptions = anchored ? LayoutOptions.Start : LayoutOptions.Center;
        card.VerticalOptions = anchored ? LayoutOptions.Start : LayoutOptions.Center;
        card.Opacity = anchored ? 0 : 1;
        card.InputTransparent = anchored;
        card.TranslationX = card.TranslationY = 0;
        card.Padding = compact ? new Thickness(7, 6) : new Thickness(15, 13);
        card.Content = layout;
        // Keep the outside hit target full-window, including the edge of a centered menu.
        overlay.Padding = new Thickness(0);
        _dismissMenuOutside = compact;
        bool revealed = false;
        void Place()
        {
            if (!ReferenceEquals(_actionOverlayResult, result) || !double.IsFinite(overlay.Width) ||
                !double.IsFinite(overlay.Height) || overlay.Width <= 32 || overlay.Height <= 32) return;
            if (dropdownTrigger is not null)
            {
                if (!IsMenuTriggerAvailable(dropdownTrigger))
                {
                    CompleteOverlay(result, null);
                    return;
                }
                // Rotate/resize can move a trigger without replacing its view.
                try { dropdownAnchor = GetDropdownAnchor(dropdownTrigger) ?? dropdownAnchor; }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            double preferredWidth = dropdown ? Math.Clamp(dropdownAnchor!.Value.Width, 230, 320) :
                anchored ? 300 : compact ? 320 : 520;
            double width = Math.Min(preferredWidth, overlay.Width - 32);
            if (card.WidthRequest != width) card.WidthRequest = width;
            double maximumHeight = overlay.Height - 32;
            if (card.MaximumHeightRequest != maximumHeight) card.MaximumHeightRequest = maximumHeight;
            // Reserve actual header/footer sizes, including wrapped titles
            // and large text, instead of allowing the footer to be clipped.
            double bodyHeight = TrackListLayout.MenuBodyHeight(maximumHeight, heading.Height, footer?.Height ?? 0,
                compact ? 22 : 28, footer is null ? 0 : 44,
                card.Padding.VerticalThickness + layout.RowSpacing * (showFooter ? 2 : 1) + 4);
            if (scroll.MaximumHeightRequest != bodyHeight) scroll.MaximumHeightRequest = bodyHeight;
            if (virtualOptions is not null && virtualOptions.HeightRequest != bodyHeight)
                virtualOptions.HeightRequest = bodyHeight;
            if (!anchored || layout.Width <= 0 || layout.Height <= 0 || card.Width <= 0 || card.Height <= 0) return;
            var point = dropdown ? new Point(dropdownAnchor!.Value.X, dropdownAnchor.Value.Bottom) : anchor!.Value;
            var (x, y) = dropdown
                ? TrackListLayout.DropdownPosition(dropdownAnchor!.Value.X, dropdownAnchor.Value.Y,
                    dropdownAnchor.Value.Height, overlay.Width, overlay.Height, card.Width, card.Height)
                : TrackListLayout.ContextMenuPosition(point.X, point.Y,
                    overlay.Width, overlay.Height, card.Width, card.Height);
            if (card.TranslationX != x) card.TranslationX = x;
            if (card.TranslationY != y) card.TranslationY = y;
            if (revealed) return;
            revealed = true;
            PlaybackUiDiagnostics.Measure("overlay.ready", "anchored", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            bool upward = dropdown ? y + card.Height <= dropdownAnchor!.Value.Top :
                y + card.Height <= point.Y;
            _overlayReveal = new OverlayRevealMotion(card, upward);
            if (_uiFramesSuspended) FinishOverlayReveal();
            else SyncUiFrames();
        }
        void OnLayoutChanged(object? sender, EventArgs args) => Place();
        void OnTriggerUnloaded(object? sender, EventArgs args) => CompleteOverlay(result, null);
        layout.SizeChanged += OnLayoutChanged;
        if (dropdownTrigger is not null) dropdownTrigger.Unloaded += OnTriggerUnloaded;
        _placeActionMenu = Place;
        try
        {
            PresentActionOverlay(result, overlay);
            Place();
            if (!anchored)
                PlaybackUiDiagnostics.Measure("overlay.ready", "centered", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            // Keep the Android synchronous trace scoped to construction,
            // not the interval during which the user considers the menu.
            return AwaitChoiceAsync();
        }
        catch
        {
            Cleanup();
            throw;
        }

        async Task<string?> AwaitChoiceAsync()
        {
            try { return await result.Task; }
            finally { Cleanup(); }
        }

        void Cleanup()
        {
            layout.SizeChanged -= OnLayoutChanged;
            if (dropdownTrigger is not null) dropdownTrigger.Unloaded -= OnTriggerUnloaded;
            try
            {
                if (ReferenceEquals(_actionOverlayResult, result)) CompleteOverlay(result, null);
            }
            finally
            {
                if (virtualOptions is not null) virtualOptions.ItemsSource = null;
            }
        }
    }

    private void AdvanceOverlayReveal(double time)
    {
        if (_overlayReveal is not { } motion || !motion.Advance(time)) return;
        _overlayReveal = null;
        SyncUiFrames();
    }

    private void FinishOverlayReveal()
    {
        if (_overlayReveal is not { } motion) return;
        _overlayReveal = null;
        motion.Finish();
    }

    // Keep the measured layout and animate only composition properties.
    private sealed class OverlayRevealMotion
    {
        private readonly Border _card;
        private double? _start;

        public OverlayRevealMotion(Border card, bool upward)
        {
            _card = card;
            card.AnchorY = upward ? 1 : 0;
            // Placement is complete: accept the first press even while revealing.
            card.InputTransparent = false;
            Apply(0);
        }

        public bool Advance(double time)
        {
            _start ??= time;
            double progress = PlayerMotion.OverlayReveal(time - _start.Value);
            if (progress >= 1)
            {
                Finish();
                return true;
            }
            Apply(progress);
            return false;
        }

        private void Apply(double progress)
        {
            _card.Scale = .98 + .02 * progress;
            _card.Opacity = progress;
        }

        public void Finish()
        {
            _card.Scale = 1;
            _card.Opacity = 1;
            _card.InputTransparent = false;
        }
    }

    private void CompleteOverlay(TaskCompletionSource<string?> result, string? choice)
    {
        if (!ReferenceEquals(_actionOverlayResult, result)) return;
        if (!_actionCoversDetail) CloseTrackDetail();
        _actionOverlayResult = null;
        _actionCoversDetail = false;
        _placeActionMenu = null;
        var closed = _customOverlayClosed;
        var input = _actionInput;
        _customOverlayClosed = null;
        _navigationOwnedCustomOverlay = false;
        _actionInput = null;
        try
        {
            FinishOverlayReveal();
            if (_actionOverlayHost is { } host)
            {
                host.IsVisible = false;
                host.Content = null;
                Children.Remove(host);
            }
            if (_actionMenuCard is { } card) card.Content = null;
        }
        catch (Exception failure)
        {
            choice = null;
            System.Diagnostics.Debug.WriteLine(failure);
        }
        finally
        {
            try
            {
                input?.Dispose();
                SyncUiFrames();
            }
            catch (Exception failure)
            {
                choice = null;
                System.Diagnostics.Debug.WriteLine(failure);
            }
            result.TrySetResult(choice);
            closed?.Invoke();
        }
    }
}
