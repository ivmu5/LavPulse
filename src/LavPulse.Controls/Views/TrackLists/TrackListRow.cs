using Microsoft.Maui.Controls.Shapes;

namespace Laveyana.LavPulse.Controls;

/// <summary>Provides the card geometry, cover, and action slots shared by track list rows.</summary>
internal partial class TrackListRow : Border
{
    private const int CoverSize = 38;
    private const int DeleteWidth = 42;
    private const int DeleteSlot = DeleteWidth + 5;
    private static readonly BindableProperty ArtworkColorsProperty = BindableProperty.Create("ArtworkColors",
        typeof(PlayerColors), typeof(TrackListRow), MixerTheme.Default.Artwork,
        propertyChanged: (bindable, _, _) => ((TrackListRow)bindable).UpdateCoverBackground());

    private readonly Image _art = new() { Aspect = Aspect.AspectFill, IsVisible = false };
    private readonly Border _cover;
    private readonly Grid _leading;
    private readonly Grid _content;
    private ImageButton? _delete;
    private bool _inlineDelete;
    private double _deleteReveal;
    private string? _artworkFile;
    private ReadOnlyMemory<byte> _artwork;
    private CheckBox? _selectionMark;
    private bool _updatingMark;
    internal event Action? SelectionToggled;
    internal bool HasRevealedSwipe => _revealedItem is not null;
    private Button? _swipeActionButton;
    private ListSwipeAction? _swipeIconAction;
    private SwipeForeground? _swipeForeground;
    private BoxView? _swipeTint;
    private Grid? _swipeSurface;
    private object? _swipeItem;
    private object? _revealedItem;
    private double _swipeDistance;
    private bool _horizontalSwipe;
    private long _lastGesture;

    internal bool ConsumedGesture => _lastGesture != 0 &&
        System.Diagnostics.Stopwatch.GetElapsedTime(_lastGesture).TotalMilliseconds < 350;

    internal void SetSelectionMark(bool visible, bool selected)
    {
        if (_selectionMark is null && visible)
        {
            _selectionMark = new CheckBox { VerticalOptions = LayoutOptions.Center };
            _selectionMark.CheckedChanged += (_,_) => { if(!_updatingMark) SelectionToggled?.Invoke(); };
            MixerStyle.UseColor(_selectionMark, CheckBox.ColorProperty, MixerColor.Accent);
            _content.Add(_selectionMark, 2);
        }
        if (_selectionMark is null) return;
        _selectionMark.IsVisible = visible;
        _updatingMark=true;
        try { _selectionMark.IsChecked = selected; }
        finally { _updatingMark=false; }
        _content.ColumnDefinitions[2].Width = new GridLength(visible ? 36 : 0);
    }

#if ANDROID
    private Action? _primaryTap;
#endif

    internal void AttachPrimaryTap(Action tap)
    {
#if ANDROID
        // The native row listener also handles taps. Registering a MAUI
        // recognizer on this same view would compete for Android touches.
        _primaryTap = tap;
#else
        var recognizer = new TapGestureRecognizer();
        recognizer.Tapped += (_, _) => tap();
        Body.GestureRecognizers.Add(recognizer);
#endif
    }

    internal void AttachActions(Func<object?> item, Func<bool> enabled,
        Func<bool, ListSwipeAction> resolve, Func<ListSwipeAction, Task> execute,
        Func<Point?, Task> context, Func<PlayerColors> colors, Action? closeOtherSwipes = null)
    {
        var tint = _swipeTint = new BoxView { InputTransparent = true, Opacity = 0 };
        var foreground = _swipeForeground = new SwipeForeground { IsVisible = true, Opacity = 0 };
        // Attach once. Moving a fixed-size clipped surface avoids measuring the
        // row and its ancestor scroll layout for every pointer update.
        var surface = _swipeSurface = new Grid
        {
            IsClippedToBounds = true, InputTransparent = true, Opacity = 0,
            Children = { tint, foreground }
        };
        var button = _swipeActionButton = MixerStyle.Button("");
        button.IsVisible = false;
        button.RemoveDynamicResource(BackgroundColorProperty);
        button.BackgroundColor = Colors.Transparent;
        button.RemoveDynamicResource(Button.TextColorProperty);
        button.Text = "";
        button.FontSize = 10;
        button.Padding = new Thickness(2);
        button.MinimumHeightRequest = 0;
        button.ContentLayout = new(Button.ButtonContentLayout.ImagePosition.Left, 3);
        button.LineBreakMode = LineBreakMode.TailTruncation;
        Layers.Children.Insert(0, surface);
        Layers.Children.Insert(1, button);
        ListSwipeAction action = ListSwipeAction.None;
        bool right = false;
        double first = 0, second = 0;

        async Task InvokeAsync(ListSwipeAction requested, object? expected, Point? anchor = null)
        {
            if (!enabled() || expected is null || !ReferenceEquals(expected, item())) return;
            _lastGesture = System.Diagnostics.Stopwatch.GetTimestamp();
            ResetSwipe();
            try
            {
                if (requested == ListSwipeAction.Menu) await context(anchor);
                else if (requested != ListSwipeAction.None) await execute(requested);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        button.Clicked += async (_, _) => await InvokeAsync(action, _revealedItem);
        async void ProcessPan(GestureStatus status,double x,double y)
        {
            switch (status)
            {
                case GestureStatus.Started:
                    ResetSwipe();
                    _swipeItem = enabled() ? item() : null;
                    _horizontalSwipe = false;
                    break;
                case GestureStatus.Running:
                    if (_swipeItem is null || !ReferenceEquals(_swipeItem,item()) || !enabled()) { ResetSwipe(); return; }
                    if (!_horizontalSwipe && Math.Abs(x) < Math.Max(12, Math.Abs(y)*1.3)) return;
                    if (!_horizontalSwipe) closeOtherSwipes?.Invoke();
                    _horizontalSwipe = true;
                    _lastGesture = System.Diagnostics.Stopwatch.GetTimestamp();
                    right = x >= 0;
                    action = resolve(right);
                    if (action == ListSwipeAction.None) { ResetSwipe(); return; }
                    double width = SwipeWidth;
                    first = Math.Min(76, width*.28);
                    second = Math.Max(first+1,width*.68);
                    _swipeDistance = Math.Min(width,Math.Abs(x));
                    DrawSwipe(_swipeDistance, right, action, first, second, colors());
                    break;
                case GestureStatus.Completed:
                    if (!_horizontalSwipe) { ResetSwipe(); return; }
                    _lastGesture = System.Diagnostics.Stopwatch.GetTimestamp();
                    var expected = _swipeItem;
                    if (_swipeDistance >= second && second > 0)
                    {
                        _swipeItem=null;
                        _horizontalSwipe=false;
                        await InvokeAsync(action, expected);
                        return;
                    }
                    else if (_swipeDistance >= first && first > 0 && ReferenceEquals(expected,item()) && enabled())
                    {
                        _revealedItem = expected;
                        DrawSwipe(first,right,action,first,second,colors());
                    }
                    else ResetSwipe();
                    _swipeItem = null;
                    _horizontalSwipe = false;
                    break;
                case GestureStatus.Canceled:
                    if (_horizontalSwipe) _lastGesture = System.Diagnostics.Stopwatch.GetTimestamp();
                    ResetSwipe();
                    break;
            }
        }
#if ANDROID
        // Android's vertical ScrollView and MAUI PanGestureRecognizer compete
        // for the same touch stream. Use a single native directional owner.
        AttachAndroidGestures(Body, item, enabled, ProcessPan, () => _primaryTap?.Invoke(), point =>
        {
            if (enabled() && !_horizontalSwipe) _ = InvokeAsync(ListSwipeAction.Menu,item(),point);
        });
#elif WINDOWS
        AttachDesktopPan(Body,enabled,ProcessPan);
#else
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += (_,args) => ProcessPan(args.StatusType,args.TotalX,args.TotalY);
        GestureRecognizers.Add(pan);
#endif
#if !ANDROID
        var secondary = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
        secondary.Tapped += async (_, args) =>
            await InvokeAsync(ListSwipeAction.Menu, item(), FindPlayer(Body) is { } player ? args.GetPosition(player) : null);
        Body.GestureRecognizers.Add(secondary);
        AttachHold(Body, point =>
        {
            if (enabled() && !_horizontalSwipe) _ = InvokeAsync(ListSwipeAction.Menu,item(),point);
        });
#endif
    }

    private static PlayerView? FindPlayer(View view)
    {
        for (Element? element = view; element is not null; element = element.Parent)
            if (element is PlayerView player) return player;
        return null;
    }

    static partial void AttachHold(View view, Action<Point?> invoke);
    static partial void AttachAndroidGestures(View view, Func<object?> item, Func<bool> enabled,
        Action<GestureStatus,double,double> pan, Action tap, Action<Point?> hold);
    static partial void AttachDesktopPan(View view,Func<bool> enabled,Action<GestureStatus,double,double> pan);

    private double SwipeWidth => Math.Max(1, Layers.Width > 0 ? Layers.Width : Width - Padding.HorizontalThickness);

    private void DrawSwipe(double distance, bool right, ListSwipeAction action, double first, double second, PlayerColors colors)
    {
        if (_swipeTint is not { } tint || _swipeActionButton is not { } button ||
            _swipeSurface is not { } overlay || _swipeForeground is not { } foreground) return;
        var (surfaceX, iconX, rowX) = TrackListLayout.SwipeOffsets(SwipeWidth, distance, right);
        overlay.TranslationX = surfaceX;
        foreground.TranslationX = iconX;
        if (overlay.Opacity != 1) overlay.Opacity = 1;
        Color actionColor = ListActionText.Tint(action, colors);
        if (tint.Color != actionColor) tint.Color = actionColor;
        // The surface begins coloring as soon as the row moves, not only
        // after the first action threshold.
        double opacity = PlayerMotion.SwipeTint(distance, second);
        tint.Opacity = opacity;
        // The tint starts transparent, so the effective background is the
        // row's surface blended with the action color, not the theme mode.
        Color surface = BackgroundColor ?? MixerTheme.Default[MixerColor.Button];
        Color backdrop = surface.Alpha < .999f
            ? FindPlayer(Body)?.Theme[MixerColor.Background] ?? MixerTheme.Default[MixerColor.Background]
            : surface;
        double luminance = IconContrast.SwipeLuminance(surface.Red, surface.Green, surface.Blue, surface.Alpha,
            backdrop.Red, backdrop.Green, backdrop.Blue, actionColor.Red, actionColor.Green, actionColor.Blue,
            opacity * actionColor.Alpha);
        bool showForeground = distance >= first;
        double foregroundOpacity = showForeground ? 1 : 0;
        if (foreground.Opacity != foregroundOpacity) foreground.Opacity = foregroundOpacity;
        if (showForeground) foreground.Update(action, luminance, distance >= 130);
        if (_swipeIconAction != action)
        {
            _swipeIconAction = action;
            SemanticProperties.SetDescription(button, ListActionText.Label(action));
            ToolTipProperties.SetText(button, ListActionText.Label(action));
        }
        // The transparent hit target only needs a layout once a short swipe
        // settles. A long swipe executes directly and never lays out a button.
        bool revealed = _revealedItem is not null && distance >= first;
        if (revealed)
        {
            button.HorizontalOptions = right ? LayoutOptions.Start : LayoutOptions.End;
            button.WidthRequest = distance;
        }
        if (button.InputTransparent == revealed) button.InputTransparent = !revealed;
        if (button.IsVisible != revealed) button.IsVisible = revealed;
        Foreground.TranslationX = rowX;
    }

    internal void ResetSwipe()
    {
        _swipeItem = _revealedItem = null;
        _swipeDistance = 0;
        _horizontalSwipe = false;
        if (_swipeSurface is not null) _swipeSurface.Opacity = 0;
        if (_swipeTint is not null) _swipeTint.Opacity = 0;
        if (_swipeForeground is not null) _swipeForeground.Opacity = 0;
        if (_swipeActionButton is not null)
        {
            _swipeActionButton.InputTransparent = true;
            _swipeActionButton.IsVisible = false;
        }
        Foreground.TranslationX = 0;
    }

    internal TrackListRow()
    {
        HeightRequest = TrackListLayout.RowHeight;
        Padding = new Thickness(7, 5);
        StrokeThickness = 1;
        Stroke = Colors.Transparent;
        StrokeShape = new RoundRectangle { CornerRadius = 8 };
        _cover = new Border
        {
            WidthRequest = CoverSize,
            HeightRequest = CoverSize,
            VerticalOptions = LayoutOptions.Center,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 5 },
            Content = _art
        };
        _leading = new Grid { Children = { _cover } };
        Body = new Grid
        {
            BackgroundColor = Colors.Transparent,
            ColumnSpacing = 6,
            ColumnDefinitions = [new(CoverSize), new(GridLength.Star)]
        };
        Body.Add(_leading);
        _content = new Grid { ColumnDefinitions = [new(GridLength.Star), new(0), new(0)] };
        _content.Add(Body);
        Foreground = new Grid { Children = { _content } };
        Layers = new Grid { IsClippedToBounds = true, Children = { Foreground } };
        Content = Layers;
        SetDynamicResource(ArtworkColorsProperty, MixerStyle.ArtworkColorsResource);
    }

    protected Grid Body { get; }
    internal View TouchBody => Body;
    internal event Action? DeleteRequested;
    internal event Action? DeleteUnfocused;
    protected Grid Foreground { get; }
    private Grid Layers { get; }
    protected double CoverOpacity { set => _cover.Opacity = value; }

    internal void DrawLoadingPulse(double seconds) => Opacity = .76 + .24 * Math.Cos(seconds * 4.2);

    private Grid? _detailsWithBadge;
    private Image? _mixRhythmBadge;
    protected void SetDetails(View details)
    {
        _detailsWithBadge = new Grid { ColumnDefinitions = [new(GridLength.Star), new(0)] };
        _detailsWithBadge.Add(details);
        Body.Add(_detailsWithBadge, 1);
    }

    protected void SetMixRhythm(bool available)
    {
        if (_detailsWithBadge is not { } details || (_mixRhythmBadge?.IsVisible ?? false) == available) return;
        const string description = "Есть ритмика для интеллектуального сведения";
        if (_mixRhythmBadge is null)
        {
            var badge = new Image
            {
                WidthRequest = 17, HeightRequest = 17, Margin = new Thickness(4, 0, 0, 0),
                Aspect = Aspect.AspectFit, VerticalOptions = LayoutOptions.Center,
                HorizontalOptions = LayoutOptions.Center, InputTransparent = true, IsVisible = false
            };
            MixerStyle.UseIcon(badge, Image.SourceProperty, "player_automix.png");
            ToolTipProperties.SetText(badge, description);
            SemanticProperties.SetDescription(badge, description);
            _mixRhythmBadge = badge;
            details.Add(badge, 1);
        }
        ToolTipProperties.SetText(details, available ? description : null);
        details.ColumnDefinitions[1].Width = new GridLength(available ? 23 : 0);
        _mixRhythmBadge.IsVisible = available;
    }
    protected void SetActions(View actions) => _content.Add(actions, 1);
    protected void SetActionWidth(GridLength width)
    {
        _content.ColumnDefinitions[1].Width = width;
    }

    protected void EnableDelete()
    {
        var button = MixerStyle.IconButton("player_delete.png", DeleteWidth);
        button.HorizontalOptions = LayoutOptions.End;
        MixerStyle.UseColor(button, BackgroundColorProperty, MixerColor.Selected);
        button.Clicked += (_, _) => DeleteRequested?.Invoke();
        button.Unfocused += (_, _) => DeleteUnfocused?.Invoke();
        _delete = button;
        Layers.Add(button);
        UpdateDelete();
    }

    protected void DescribeDelete(string description)
    {
        if (_delete is not { } button) return;
        SemanticProperties.SetDescription(button, description);
        ToolTipProperties.SetText(button, description);
    }

    protected void SetDeleteEnabled(bool enabled)
    {
        if (_delete is { } button) button.IsEnabled = enabled;
    }

    internal void SetInlineDelete(bool visible)
    {
        if (_inlineDelete == visible) return;
        _inlineDelete = visible;
        _content.ColumnDefinitions[2].Width = new GridLength(visible ? DeleteSlot : 0);
        UpdateDelete();
    }

    internal void SetDeleteReveal(double progress)
    {
        if (_deleteReveal == progress) return;
        _deleteReveal = progress;
        UpdateDelete();
    }

    private void UpdateDelete()
    {
        if (_delete is not { } button) return;
        double offset = _deleteReveal * DeleteSlot;
        Foreground.TranslationX = _inlineDelete ? 0 : -offset;
        button.TranslationX = _inlineDelete ? 0 : DeleteSlot - offset;
        button.IsVisible = _inlineDelete || _deleteReveal > 0;
        button.InputTransparent = !_inlineDelete && _deleteReveal < 1;
    }

    protected void AddLeading(View view)
    {
        _cover.IsVisible = false;
        _leading.Add(view);
    }

    protected void ShowCover(bool visible) => _cover.IsVisible = visible;

    protected void SetArtwork(string? file, ReadOnlyMemory<byte> artwork = default)
    {
        if (_artworkFile == file && _artwork.Equals(artwork)) return;
        _artworkFile = file;
        if (!_artwork.Equals(artwork))
        {
            _artwork = artwork;
            // A native image request can finish after a recycled row has cleared its source.
            if (artwork.IsEmpty) _art.IsVisible = false;
            _art.Source = TrackCover.FromArtwork(artwork);
            if (!artwork.IsEmpty) _art.IsVisible = true;
        }
        UpdateCoverBackground();
    }

    private void UpdateCoverBackground() =>
        _cover.Background = _artworkFile is { } file && _artwork.IsEmpty
            ? TrackCover.CreateGradient((PlayerColors)GetValue(ArtworkColorsProperty), file)
            : null;
}

