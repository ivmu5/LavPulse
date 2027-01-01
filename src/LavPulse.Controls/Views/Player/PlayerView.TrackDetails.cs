using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private readonly ContentView _trackDetailHost = new() { IsVisible = false, ZIndex = 110 };
    private Action? _closeTrackDetail;
    private Action? _animateCloseTrackDetail;
    private DetailMotion? _detailMotion;
    private StorageChartView? _storageChart;
    private AnalysisFeedbackMenu? _feedbackMenu;
    public Func<TrackFile, CancellationToken, Task<TrackEditorDetails>>? TrackDetailsRequested { get; set; }
    public Func<ArtistCreditDraft, Task>? ArtistRequested { get; set; }
    public bool HasTrackEditor => _trackEditorResult is not null;
    public void ConfigureTrackCardDetails(Func<CachedTrack, ArtistCreditDraft[]?> credits,
        Func<CachedTrack, Task<(long? Audio, long? Data)>> storage, Func<CachedTrack, Task> info, Func<CachedTrack, Task> menu) =>
        _queue.ConfigureTrackCardDetails(credits, storage, info, menu);
    public void RefreshTrackCardStorage() => _queue.RefreshTrackCardStorage();

    internal static PlayerView? FindPlayerFor(View view)
    {
#if LAVPULSE_SHARED_UI_126124
        return SharedVisualOwners.Find(view, static element => element.Parent,
            static element => element as PlayerView,
            (root, player) => ReferenceEquals(player._sharedOverlayRoot, root) &&
                player._sharedOverlayHost is not null && view.Window is not null &&
                ReferenceEquals(view.Window, player.Window));
#else
        for (Element? element = view; element is not null; element = element.Parent)
            if (element is PlayerView player) return player;
        return null;
#endif
    }

    internal bool CanStartFeedback => !_uiFramesSuspended && !HasActionOverlay && _feedbackMenu is null;

    internal void DismissTrackDetail() => CloseTrackDetail();
    internal bool DismissFeedbackMenu(AnalysisFeedbackMenu menu)
    {
        if (!ReferenceEquals(_feedbackMenu, menu)) return false;
#if LAVPULSE_OWNED_WORKSPACE
        if (_sharedFeedbackSession is { } session)
            return session.Close() && session.CloseError is null;
#endif
        return RequestCloseTrackDetail();
    }

    internal async Task<bool> ShowFeedbackMenuAsync(View trigger, AnalysisFeedbackMenu menu, string heading, bool held)
    {
        if (!CanStartFeedback || !trigger.IsLoaded || trigger.Window != Window || !trigger.IsVisible)
            return false;
#if LAVPULSE_CAPTURED_POINTER_OVERLAYS
        return await ShowSharedFeedbackMenuAsync(trigger, menu, held);
#else
#if LAVPULSE_OWNED_WORKSPACE
        if (_sharedOverlayHost is not null && !held)
            return await ShowSharedFeedbackMenuAsync(trigger, menu, held);
#endif
        await ShowTrackDetailAsync(menu, heading, CancellationToken.None, feedbackTrigger: trigger);
        return true;
#endif
    }

    internal void UpdateHeldFeedback(View trigger, AnalysisFeedbackMenu menu, PointF local, bool commit)
    {
        if (!ReferenceEquals(_feedbackMenu, menu) || _detailMotion?.IsClosing == true || _uiFramesSuspended) return;
#if LAVPULSE_OWNED_WORKSPACE
        // A native release may arrive before the async completion cleanup of
        // an overlay dismissed by Back or by a disappearing source.
        if (_sharedFeedbackSession is { } session &&
            (session.Completion.IsCompleted || !ReferenceEquals(_sharedFeedbackTrigger, trigger))) return;
#endif
        // Native capture remains on the original button throughout a held gesture.
        if (!TryGetFeedbackGeometry(trigger, menu, out var source, out var destination))
        {
            if (commit) menu.Cancel();
            return;
        }
        var point = FeedbackOverlayGeometry.Map(local.X, local.Y, trigger.Width, trigger.Height,
            source.X, source.Y, source.Width, source.Height, destination.X, destination.Y,
            destination.Width, destination.Height, menu.Surface.Width, menu.Surface.Height);
        if (point is not { } mapped)
        {
            if (commit) menu.Cancel();
            return;
        }
        if (commit) menu.Activate(new Point(mapped.X, mapped.Y), held: true);
        else menu.Hover(new Point(mapped.X, mapped.Y));
    }

    private bool TryGetFeedbackGeometry(View trigger, AnalysisFeedbackMenu menu, out Rect source, out Rect destination)
    {
        source = destination = default;
        try
        {
            if (!trigger.IsLoaded || trigger.Window != Window || !trigger.IsVisible ||
                GetDropdownAnchor(trigger) is not { } from || GetDropdownAnchor(menu.Surface) is not { } to)
            {
                menu.SetAnchor(null);
                return false;
            }
            var center = FeedbackOverlayGeometry.Map(trigger.Width / 2, trigger.Height / 2,
                trigger.Width, trigger.Height, from.X, from.Y, from.Width, from.Height,
                to.X, to.Y, to.Width, to.Height, menu.Surface.Width, menu.Surface.Height);
            if (center is not { } point)
            {
                menu.SetAnchor(null);
                return false;
            }
            source = from; destination = to;
            menu.SetAnchor(new Point(point.X, point.Y));
            return true;
        }
        catch (Exception failure)
        {
            System.Diagnostics.Debug.WriteLine(failure);
            menu.SetAnchor(null);
            return false;
        }
    }

#if !LAVPULSE_SHARED_UI_126124
    internal Task ShowTokenMenuAsync(View trigger, View content, string heading) =>
        ShowTrackDetailAsync(content, heading, CancellationToken.None, 260, 310, GetDropdownAnchor(trigger));
#endif

    internal Task ShowListSettingsAsync(View trigger, View content, string heading, double height)
    {
#if LAVPULSE_ADAPTIVE_OVERLAYS
        return ShowSharedEditorDetailAsync(trigger, content, heading, 350, height, CancellationToken.None);
#else
#if LAVPULSE_OWNED_WORKSPACE && (WINDOWS || MACCATALYST)
        if (CanUseSharedEditorOverlay)
            return ShowSharedEditorDetailAsync(trigger, content, heading, 350, height, CancellationToken.None);
#endif
        // Older package builds keep the existing mobile bottom sheet.
        return ShowTrackDetailAsync(content, heading, CancellationToken.None, 350, height,
            dismissOutside: true, settingsTrigger: trigger);
#endif
    }

    private bool RequestCloseTrackDetail()
    {
        if (_closeTrackDetail is null) return false;
        if (_animateCloseTrackDetail is { } animate) animate();
        else CloseTrackDetail();
        return true;
    }

    private bool CloseTrackDetail()
    {
        if (_closeTrackDetail is not { } close) return false;
        close(); return true;
    }

    // An independent overlay preserves the editor's draft and native text controls.
    // Back closes the detail first; never wait on the editor's own completion.
    internal async Task ShowTrackDetailAsync(View content, string heading, CancellationToken token,
        double width = 720, double height = 780, Rect? anchor = null, bool preferAbove = false, View? feedbackTrigger = null,
        bool dismissOutside = false, View? settingsTrigger = null)
    {
        if (_closeTrackDetail is not null || token.IsCancellationRequested
#if LAVPULSE_OWNED_WORKSPACE
            || HasSharedActionOverlay
#endif
            ) return;
        bool radial = content is AnalysisFeedbackMenu;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool settings = settingsTrigger is not null;
        var close = MixerStyle.Button(settings ? "Готово" : "×");
        close.MinimumWidthRequest = settings ? 64 : 36;
        SemanticProperties.SetDescription(close, settings ? "Закрыть настройки" : "Закрыть");
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        header.Add(MixerStyle.RoleLabel(heading, MixerTextRole.Title)); header.Add(close, 1);
        var layout = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
        if (!radial) { layout.Add(header); layout.Add(content, row: 1); }
        var card = new Border { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        if (radial)
        {
            // No rectangular panel or title bar: only the wheel itself is visible.
            card.Padding = 0; card.StrokeThickness = 0; card.BackgroundColor = Colors.Transparent;
            card.HorizontalOptions = card.VerticalOptions = LayoutOptions.Fill;
            card.Content = content;
        }
        else
        {
            MixerStyle.StyleCard(card, layout);
            MixerStyle.UseColor(card, BackgroundColorProperty, MixerColor.Overlay);
        }
        // For dropdowns, let the scrim reach the window edges even if anchoring failed.
        var overlay = new Grid { Padding = radial || dismissOutside ? new Thickness(0) : new Thickness(10) };
        if (dismissOutside && !radial) card.Margin = new Thickness(10);
        if (settings) overlay.SafeAreaEdges = SafeAreaEdges.All;
        if (radial || anchor.HasValue || dismissOutside)
        {
            var outside = new BoxView { Color = Color.FromRgba(0, 0, 0, 1) };
            var dismiss = new TapGestureRecognizer();
            dismiss.Tapped += (_, _) => RequestCloseTrackDetail();
            outside.GestureRecognizers.Add(dismiss);
            overlay.Add(outside);
        }
        overlay.Add(card);
        bool positioned = false, bottomSheet = false;
        void SyncFeedbackAnchor(object? sender, EventArgs args)
        {
            if (content is AnalysisFeedbackMenu wheel && feedbackTrigger is not null)
                TryGetFeedbackGeometry(feedbackTrigger, wheel, out _, out _);
        }
        if (content is AnalysisFeedbackMenu anchoredWheel)
        {
            anchoredWheel.Surface.Loaded += SyncFeedbackAnchor;
            anchoredWheel.Surface.SizeChanged += SyncFeedbackAnchor;
            if (feedbackTrigger is not null) feedbackTrigger.SizeChanged += SyncFeedbackAnchor;
        }
        overlay.SizeChanged += (_, _) =>
        {
            bool above = false;
            if (settings && (overlay.Width <= 32 || overlay.Height <= 32 || _detailMotion?.IsClosing == true)) return;
            if (settings)
            {
                // Finish any reveal before moving an already visible panel after rotation.
                if (positioned && _detailMotion is { IsClosing: false } reveal)
                {
                    _detailMotion = null;
                    reveal.Finish();
                }
#if ANDROID || IOS
                bottomSheet = overlay.Height > overlay.Width && overlay.Width < 836;
#else
                bottomSheet = false;
#endif
                card.Margin = bottomSheet ? new Thickness(0) : new Thickness(10);
                card.WidthRequest = bottomSheet ? overlay.Width : Math.Min(width, overlay.Width - 20);
                card.HeightRequest = Math.Min(height, Math.Max(1, overlay.Height - (bottomSheet ? 36 : 20)));
                card.TranslationX = card.TranslationY = 0;
                card.HorizontalOptions = bottomSheet ? LayoutOptions.Fill : LayoutOptions.Center;
                card.VerticalOptions = bottomSheet ? LayoutOptions.End : LayoutOptions.Center;
                if (!bottomSheet)
                {
                    Rect? bounds = null;
                    try { bounds = GetDropdownAnchor(settingsTrigger!); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    if (bounds is { } target)
                    {
                        card.HorizontalOptions = card.VerticalOptions = LayoutOptions.Start;
                        var (x, y) = TrackListLayout.DropdownPosition(target.X, target.Y, target.Height,
                            overlay.Width, overlay.Height, card.WidthRequest, card.HeightRequest);
                        card.TranslationX = Math.Clamp(x - 10, 0, Math.Max(0, overlay.Width - card.WidthRequest - 20));
                        card.TranslationY = Math.Clamp(y - 10, 0, Math.Max(0, overlay.Height - card.HeightRequest - 20));
                        above = y + card.HeightRequest <= target.Top;
                    }
                }
            }
            else if (content is AnalysisFeedbackMenu wheel)
            {
                card.HorizontalOptions = LayoutOptions.Fill;
                card.VerticalOptions = LayoutOptions.Fill;
                card.WidthRequest = card.HeightRequest = -1;
                card.TranslationX = card.TranslationY = 0;
                SyncFeedbackAnchor(overlay, EventArgs.Empty);
            }
            else
            {
                double availableWidth = Math.Max(1, overlay.Width - 20), availableHeight = Math.Max(1, overlay.Height - 20);
                double anchoredHeight = Math.Min(340, availableHeight);
                above = preferAbove && anchor is { } target && availableWidth >= 340 && anchoredHeight >= 300 &&
                    target.Top >= anchoredHeight + 18;
                card.WidthRequest = Math.Min(width, availableWidth);
                card.HeightRequest = above ? anchoredHeight : Math.Min(height, availableHeight);
                bool anchored = anchor.HasValue && (!preferAbove || above);
                card.HorizontalOptions = anchored ? LayoutOptions.Start : LayoutOptions.Center;
                card.VerticalOptions = anchored ? LayoutOptions.Start : LayoutOptions.Center;
                if (anchored && anchor is { } point)
                {
                    double x = Math.Clamp(point.X + (preferAbove ? point.Width / 2 - card.WidthRequest / 2 : 0) - 10,
                        0, Math.Max(0, availableWidth - card.WidthRequest));
                    double y = Math.Clamp((above ? point.Top - card.HeightRequest - 8 : point.Bottom) - 10,
                        0, Math.Max(0, availableHeight - card.HeightRequest));
                    card.TranslationX = x; card.TranslationY = y;
                }
                else card.TranslationX = card.TranslationY = 0;
            }
            if (!positioned)
            {
                positioned = true;
                if (!_uiFramesSuspended) { _detailMotion = new DetailMotion(card, above, scale: !radial && !bottomSheet, slide: bottomSheet); SyncUiFrames(); }
                else card.Opacity = 1;
            }
        };
        card.Opacity = 0;
        if (content is AnalysisFeedbackMenu feedback)
        {
            _feedbackMenu = feedback;
            feedback.AnimationChanged += SyncUiFrames;
        }
        IDisposable? input = null;
        Action? closeAction = null;
        void Finish()
        {
            if (!ReferenceEquals(_closeTrackDetail, closeAction)) return;
            _closeTrackDetail = null;
            if (_actionCoversDetail && _actionOverlayResult is { } action) CompleteOverlay(action, null);
            _animateCloseTrackDetail = null;
            _detailMotion = null;
            if (_feedbackMenu is { } menu)
            {
                menu.Surface.Loaded -= SyncFeedbackAnchor;
                menu.Surface.SizeChanged -= SyncFeedbackAnchor;
                if (feedbackTrigger is not null) feedbackTrigger.SizeChanged -= SyncFeedbackAnchor;
                menu.AnimationChanged -= SyncUiFrames;
                menu.FinishMotion();
                menu.ReleaseGraphics();
                _feedbackMenu = null;
            }
            _trackDetailHost.IsVisible = false; _trackDetailHost.Content = null;
            input?.Dispose();
            SyncUiFrames();
            done.TrySetResult(true);
        }
        closeAction = Finish;
        _closeTrackDetail = closeAction;
        _animateCloseTrackDetail = () =>
        {
            if (_detailMotion?.IsClosing == true) return;
            if (_uiFramesSuspended || !positioned) { Finish(); return; }
            if (radial && _feedbackMenu is { } wheel) wheel.StopInput();
            card.InputTransparent = true;
            _detailMotion = new DetailMotion(card, card.AnchorY == 1, Finish, scale: !radial && !bottomSheet, slide: bottomSheet);
            SyncUiFrames();
        };
        close.Clicked += (_, _) => RequestCloseTrackDetail();
        // Disabling the original button would cancel native pointer capture mid-hold.
        // The full-size overlay consumes new pointer gestures instead.
        {
#if ANDROID && LAVPULSE_PERF_TRACE
            using var trace = new global::Laveyana.LavPulse.Diagnostics.AndroidTraceScope("LavPulse.Ui.DetailAttach");
#endif
            if (!radial)
                input = BlockOverlayInput(_actionOverlayResult is not null && _actionOverlayHost is { } actionHost
                    ? actionHost : _workspace);
            _trackDetailHost.Content = overlay;
            _trackDetailHost.IsVisible = true;
            SyncUiFrames();
            if (radial) SyncFeedbackAnchor(overlay, EventArgs.Empty);
        }
        try { await done.Task.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { Finish(); }
    }

    public async Task ShowStorageReportAsync(TrackStorageReport report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        InformationPage? page = null;
        page = CreateStoragePage(report, () => _ = CloseStorageAsync(), () => closed.TrySetResult());
        try
        {
            if (await PushBrowsableInformationPageAsync(page, token))
                await closed.Task.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_informationHost.Children.Contains(page))
                await CancelInformationBranchAsync(page);
        }

        async Task CloseStorageAsync()
        {
            try { if (page is not null) await CloseExactInformationPageAsync(page, token: token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
    }

    private void AdvanceDetailFrames(double time)
    {
        if (_detailMotion is { } motion && motion.Advance(time) && ReferenceEquals(_detailMotion, motion)) _detailMotion = null;
        _storageChart?.Advance(time);
        _feedbackMenu?.Advance(time);
    }

    private void FinishDetailFrames()
    {
        var motion = _detailMotion; _detailMotion = null; motion?.Finish();
        _storageChart?.FinishMotion(); _feedbackMenu?.FinishMotion();
    }

    private sealed class DetailMotion
    {
        private readonly Border _card;
        private readonly Action? _closed;
        private readonly double _fromScale, _fromOpacity;
        private readonly bool _scale, _slide;
        private readonly double _fromY, _toY;
        private double? _start;
        private bool _finished;
        public bool IsClosing => _closed is not null;
        public DetailMotion(Border card, bool above, Action? closed = null, bool scale = true, bool slide = false)
        {
            _card = card; _closed = closed; _scale = scale; _slide = slide;
            double distance = Math.Max(1, card.HeightRequest);
            if (slide && closed is null) card.TranslationY = distance;
            _fromY = card.TranslationY;
            _toY = closed is null ? 0 : distance;
            card.AnchorY = above ? 1 : .5;
            if (closed is null) { card.Scale = scale ? .92 : 1; card.Opacity = 0; }
            _fromScale = card.Scale; _fromOpacity = card.Opacity;
        }
        public bool Advance(double time)
        {
            _start ??= time;
            double t = Math.Clamp((time - _start.Value) / (IsClosing ? .13 : .16), 0, 1);
            double eased = PlayerMotion.Ease(t);
            _card.Scale = _fromScale + ((IsClosing && _scale ? .92 : 1) - _fromScale) * eased;
            _card.Opacity = _fromOpacity + ((IsClosing ? 0 : 1) - _fromOpacity) * eased;
            if (_slide) _card.TranslationY = _fromY + (_toY - _fromY) * eased;
            if (t < 1) return false;
            Finish(); return true;
        }
        public void Finish()
        {
            if (_finished) return;
            _finished = true;
            if (_closed is not null) { _closed(); return; }
            _card.Scale = 1; _card.Opacity = 1;
            if (_slide) _card.TranslationY = 0;
        }
    }

    internal static string Bytes(long? count)
    {
        if (count is not { } value) return "Неизвестно";
        return value >= 1048576 ? $"{value / 1048576d:0.##}\u00a0МиБ" :
            value >= 1024 ? $"{value / 1024d:0.##}\u00a0КиБ" : $"{value}\u00a0Б";
    }
    private static string Ms(double? value) => value is { } ms && double.IsFinite(ms) && ms >= 0
        ? $"{ms:0.##} мс" : "Неизвестно";

    public async Task<bool> ShowArtistProfilePageAsync(ArtistProfile profile, Func<TrackFile, Task>? edit,
        Func<TrackFile, Task>? add, Func<TrackFile, Task>? play, CancellationToken token, Action close,
        Func<TrackFile, Task>? menu = null, Action? opened = null,
        Action<View, Func<Task>?>? prepare = null)
    {
        var avatar = new Border { WidthRequest = 54, HeightRequest = 54, VerticalOptions = LayoutOptions.Start,
            StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 27 },
            Background = TrackCover.CreateGradient(Theme.Artwork, profile.Name) };
        var initials = string.Concat(profile.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2)
            .Select(word => System.Globalization.StringInfo.GetNextTextElement(word))).ToUpperInvariant();
        var monogram = MixerStyle.Label(initials, 20, bold: true);
        monogram.FontAutoScalingEnabled = false;
        monogram.RemoveDynamicResource(Label.TextColorProperty);
        monogram.TextColor = Colors.White;
        monogram.HorizontalTextAlignment = monogram.VerticalTextAlignment = TextAlignment.Center;
        avatar.Content = monogram;
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        header.Add(avatar);
        var name = MixerStyle.RoleLabel(profile.Name, MixerTextRole.TrackTitle);
        name.LineBreakMode = LineBreakMode.WordWrap;
        name.MaxLines = -1;
        SemanticProperties.SetHeadingLevel(name, SemanticHeadingLevel.Level2);
        string counts = $"Композиции · {profile.Compositions.Length:N0}    Записи · {profile.Recordings.Length:N0}";
        var count = MixerStyle.RoleLabel(counts, MixerTextRole.Hint);
        header.Add(new VerticalStackLayout { Spacing = 3, Children = { name, count } }, 1);
        var roles = MixerStyle.Button("Роли ▾");
        var names = new[] { "Все композиции", "Основной исполнитель", "Совместные работы", "Приглашённый исполнитель",
            "Ремиксы и версии", "Продюсер", "Композитор и автор текста" };
        SemanticProperties.SetDescription(roles, "Фильтр по роли исполнителя");
        int roleIndex = 0;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pageToken = lifetime.Token;
        void Release() { try { lifetime.Cancel(); } finally { lifetime.Dispose(); } }
        var browser = new CatalogBrowserView(FilterAsync, edit ?? NoAction, add ?? NoAction, play ?? NoAction, pageToken,
            profileMode: true, readOnly: edit is null && add is null && play is null, menu: menu, queryAction: roles);
        ConfigureCatalogMixRhythm(browser);
        var layout = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
        layout.Add(header);
        layout.Add(browser, row: 1);
        roles.IsVisible = profile.Recordings.Length > 0;
        roles.Clicked += async (_, _) =>
        {
            var selected = await ChooseDropdownAsync(roles, "Роль исполнителя",
                names.Select((name, i) => new ActionMenuOption(i.ToString(), name, Selected: i == roleIndex)).ToArray());
            if (!int.TryParse(selected, out int index) || (uint)index >= (uint)names.Length ||
                index == roleIndex || pageToken.IsCancellationRequested) return;
            roleIndex = index;
            count.Text = index == 0 ? counts : counts + " · " + names[index];
            SemanticProperties.SetDescription(roles, "Роль исполнителя · " + names[index]);
            MixerStyle.UseColor(roles, BackgroundColorProperty, index == 0 ? MixerColor.Button : MixerColor.Selected);
            try { await browser.ReloadAsync(); }
            catch (OperationCanceledException) when (pageToken.IsCancellationRequested) { }
        };
        var page = new InformationPage("Исполнитель", layout, close)
        {
#if LAVPULSE_NEXT_SHARED_UI
            UnfocusSearch = browser.TryUnfocusSearch,
#endif
#if LAVPULSE_OWNED_WORKSPACE
            Replay = profile.Id is { } id ? new InformationReplay.Artist(id, profile.Name) : null,
#endif
            OnClosed = Release, OnAbandoned = Release
        };
        if (prepare is not null) { prepare(page, InitializeAsync); return true; }
        if (!await PushBrowsableInformationPageAsync(page, token, opened)) return false;
        await InitializeAsync();
        return true;

        async Task InitializeAsync()
        {
            if (pageToken.IsCancellationRequested) return;
            try { await browser.ReloadAsync(); }
            catch (OperationCanceledException) when (pageToken.IsCancellationRequested) { }
        }

        static Task NoAction(TrackFile _) => Task.CompletedTask;

        Task<CatalogTreeNode[]> FilterAsync(CancellationToken cancellation)
        {
            int selected = roleIndex;
            return selected == 0
                ? Task.FromResult(profile.Compositions)
                : Task.Run(() => Filtered(selected, cancellation), cancellation);
        }

        CatalogTreeNode[] Filtered(int selected, CancellationToken cancellation)
        {
            var matches = new List<CatalogTreeNode>();
            foreach (var recording in profile.Recordings)
            {
                cancellation.ThrowIfCancellationRequested();
                bool matchesRole = selected switch
                {
                    1 => recording.Roles.Contains("Primary"),
                    2 => recording.IsCollaboration,
                    3 => recording.Roles.Contains("Featured"),
                    4 => recording.Roles.Any(role => role == "Remixer" || role.StartsWith("Version: ", StringComparison.Ordinal)),
                    5 => recording.Roles.Contains("Producer"),
                    6 => recording.Roles.Any(role => role is "Composer" or "Lyricist"),
                    _ => true
                };
                if (matchesRole)
                    matches.Add(new(recording.Id, recording.Title, recording.Artist, recording.File, []));
            }
            return matches.ToArray();
        }
    }
}

