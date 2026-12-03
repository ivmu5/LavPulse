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
    public bool HasTrackEditor => _pausedTrackEditor is not null ||
        _actionOverlayResult is not null && !ReferenceEquals(_actionOverlayHost.Content, _actionMenuChrome);
    public void ConfigureTrackCardDetails(Func<CachedTrack, ArtistCreditDraft[]?> credits,
        Func<CachedTrack, Task<(long? Audio, long? Data)>> storage, Func<CachedTrack, Task> info, Func<CachedTrack, Task> menu) =>
        _queue.ConfigureTrackCardDetails(credits, storage, info, menu);
    public void RefreshTrackCardStorage() => _queue.RefreshTrackCardStorage();

    internal static PlayerView? FindPlayerFor(View view)
    {
        for (Element? element = view; element is not null; element = element.Parent)
            if (element is PlayerView player) return player;
        return null;
    }

    internal void DismissTrackDetail() => CloseTrackDetail();
    internal void DismissFeedbackMenu() => RequestCloseTrackDetail();
    internal Task ShowFeedbackMenuAsync(View trigger, AnalysisFeedbackMenu menu, string heading) =>
        ShowTrackDetailAsync(menu, heading, CancellationToken.None, feedbackTrigger: trigger);

    internal void UpdateHeldFeedback(View trigger, AnalysisFeedbackMenu menu, PointF local, bool commit)
    {
        if (!ReferenceEquals(_feedbackMenu, menu) || _detailMotion?.IsClosing == true) return;
        // The native capture belongs to the original button. Convert its local
        // position into the wheel surface's coordinates, even outside the button.
        if (GetDropdownAnchor(trigger) is not { } source ||
            GetDropdownAnchor(menu.Surface) is not { } destination ||
            source.Width <= 0 || source.Height <= 0 || destination.Width <= 0 || destination.Height <= 0 ||
            trigger.Width <= 0 || trigger.Height <= 0)
        {
            if (commit) menu.Cancel();
            return;
        }
        double x = source.X + local.X * source.Width / trigger.Width;
        double y = source.Y + local.Y * source.Height / trigger.Height;
        menu.SetAnchor(new Point((source.X + source.Width / 2 - destination.X) * menu.Surface.Width / destination.Width,
            (source.Y + source.Height / 2 - destination.Y) * menu.Surface.Height / destination.Height));
        var point = new Point((x - destination.X) * menu.Surface.Width / destination.Width,
            (y - destination.Y) * menu.Surface.Height / destination.Height);
        if (commit) menu.Activate(point, held: true); else menu.Hover(point);
    }

    internal Task ShowTokenMenuAsync(View trigger, View content, string heading) =>
        ShowTrackDetailAsync(content, heading, CancellationToken.None, 260, 310, GetDropdownAnchor(trigger));

    internal Task ShowListSettingsAsync(View trigger, View content, string heading, double height) =>
        ShowTrackDetailAsync(content, heading, CancellationToken.None, 350, height,
            dismissOutside: true, settingsTrigger: trigger);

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
        if (_closeTrackDetail is not null || token.IsCancellationRequested) return;
        bool radial = content is AnalysisFeedbackMenu;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool settings = settingsTrigger is not null;
        var close = MixerStyle.Button(settings ? "Готово" : "×");
        close.WidthRequest = settings ? 88 : 36;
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
            if (content is not AnalysisFeedbackMenu wheel || feedbackTrigger is null ||
                GetDropdownAnchor(feedbackTrigger) is not { } triggerBounds ||
                GetDropdownAnchor(wheel.Surface) is not { } surfaceBounds ||
                surfaceBounds.Width <= 0 || surfaceBounds.Height <= 0)
                return;
            wheel.SetAnchor(new Point(
                (triggerBounds.X + triggerBounds.Width / 2 - surfaceBounds.X) * wheel.Surface.Width / surfaceBounds.Width,
                (triggerBounds.Y + triggerBounds.Height / 2 - surfaceBounds.Y) * wheel.Surface.Height / surfaceBounds.Height));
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
                input = _actionOverlayResult is null ? BlockOverlayInput(_body, _panelHost, _informationHost) : BlockOverlayInput(_actionOverlayHost);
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
        if (_closeTrackDetail is not null) return;
        var body = new VerticalStackLayout { Spacing = 7 };
        var chart = new StorageChartView(report, Theme);
        body.Add(chart);
        body.Add(MixerStyle.Label("Общие файлы медиатеки (не входят в итог трека)", 14, bold: true));
        Add("Каталог исполнителей и композиций", Bytes(report.SharedCatalogBytes));
        Add("Общий диагностический отчёт", Bytes(report.SharedReportsBytes));
        body.Add(MixerStyle.Label("Размеры — длина файлов на диске, не размер в оперативной памяти. Общие файлы не распределяются между треками.", 12, MixerColor.Muted));
        if (report.Partial) body.Add(MixerStyle.Label("Некоторые данные недоступны; отчёт неполный.", 12, MixerColor.Muted));
        body.Add(MixerStyle.Label("Результаты анализа", 16, bold: true));
        if (report.DurationSeconds is { } duration)
            Add("Длительность аудио", TimeSpan.FromSeconds(Math.Clamp(duration, 0, TimeSpan.MaxValue.TotalSeconds / 2)).ToString(@"hh\:mm\:ss"));
        if (report.Bpm is { } bpm && bpm > 0) Add("Оценка BPM", $"{bpm:0.##}");
        if (report.RhythmConfidence is { } confidence) Add("Уверенность ритма (оценка)", $"{confidence:P0}");
        if (report.BeatCount is { } beats) Add("Долей в сетке", beats.ToString());
        if (report.TempoSections is { } sections) Add("Темповых участков", sections.ToString());
        if (report.WaveformPoints is { } points) Add("Точек волновой формы", points.ToString());
        body.Add(MixerStyle.Label("Последний успешный анализ", 16, bold: true));
        if (report.LastAnalysis is { } run)
        {
            Add("Завершён", run.CompletedUtc.ToLocalTime().ToString("g"));
            Add("Версия анализатора / сборки", run.AnalyzerVersion);
            if (!string.IsNullOrEmpty(run.DecoderBackend)) Add("Декодер", run.DecoderBackend);
            Add("Режим", run.Mode);
            Add("Платформа", run.Platform + " · " + run.Architecture);
            Add("Параллельная тональность", run.ParallelKey ? "Да" : "Нет");
            Add("Подготовка (без ожидания очереди и сохранения)", Ms(run.PreparationMs));
            if (run.Timing is { } timing)
            {
                Add("Декодирование и признаки", Ms(timing.DecodeAndFeaturesMs));
                Add("Ритм", Ms(timing.RhythmMs));
                Add("Завершение", Ms(timing.FinalizeMs));
                Add("Общее время анализа", Ms(timing.TotalMs));
                if (report.DurationSeconds is { } seconds && timing.TotalMs > 0)
                    Add("Скорость относительно воспроизведения", $"{seconds * 1000 / timing.TotalMs:0.##}×");
                body.Add(MixerStyle.Label("Этапы могут частично перекрываться; не суммируйте их как CPU-время.", 12, MixerColor.Muted));
            }
        }
        else body.Add(MixerStyle.Label("Измерения отсутствуют. Они появятся при следующем анализе.", 13, MixerColor.Muted));
        _storageChart = chart;
        chart.AnimationChanged += SyncUiFrames;
        try { await ShowTrackDetailAsync(new ScrollView { Content = body }, "Информация о треке", token); }
        finally
        {
            chart.AnimationChanged -= SyncUiFrames;
            chart.FinishMotion();
            chart.ReleaseGraphics();
            if (ReferenceEquals(_storageChart, chart)) _storageChart = null;
            SyncUiFrames();
        }

        void Add(string name, string value)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
            row.Add(MixerStyle.Label(name, 13, MixerColor.Muted)); row.Add(MixerStyle.Label(value, 13, bold: true), 1);
            body.Add(row);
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

    public async Task ShowArtistProfilePageAsync(ArtistProfile profile, Func<TrackFile, Task>? edit,
        Func<TrackFile, Task>? add, Func<TrackFile, Task>? play, CancellationToken token, Action close,
        Func<TrackFile, Task>? menu = null)
    {
        var avatar = new Border { WidthRequest = 72, HeightRequest = 72,
            StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 36 },
            Background = TrackCover.CreateGradient(Theme.Artwork, profile.Name) };
        var initials = string.Concat(profile.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2)
            .Select(word => System.Globalization.StringInfo.GetNextTextElement(word))).ToUpperInvariant();
        var monogram = MixerStyle.Label(initials, 25, bold: true);
        monogram.RemoveDynamicResource(Label.TextColorProperty);
        monogram.TextColor = Colors.White;
        monogram.HorizontalTextAlignment = monogram.VerticalTextAlignment = TextAlignment.Center;
        avatar.Content = monogram;
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        header.Add(avatar);
        header.Add(new VerticalStackLayout { Spacing = 4, Children = {
            MixerStyle.RoleLabel(profile.Name, MixerTextRole.TrackTitle),
            MixerStyle.RoleLabel($"{profile.Compositions.Length} композиций · {profile.Recordings.Length} записей",
                MixerTextRole.Body, MixerColor.Muted),
            MixerStyle.RoleLabel(profile.Id.HasValue ? "Локальный исполнитель" : "Нет подтверждённой записи в справочнике",
                MixerTextRole.Hint)
        } }, 1);
        var roles = MixerStyle.Button("Все композиции ▾");
        var names = new[] { "Все композиции", "Основной исполнитель", "Совместные", "Ремиксы и версии", "Продюсер", "Авторы" };
        int roleIndex = 0;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var browser = new CatalogBrowserView(FilterAsync, edit ?? NoAction, add ?? NoAction, play ?? NoAction, lifetime.Token,
            profileMode: true, readOnly: edit is null && add is null && play is null, menu: menu);
        var layout = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
        layout.Add(header);
        layout.Add(roles, row: 1);
        layout.Add(browser, row: 2);
        roles.IsVisible = profile.Recordings.Length > 0;
        roles.Clicked += async (_, _) =>
        {
            var selected = await ChooseDropdownAsync(roles, "Роль исполнителя",
                names.Select((name, i) => new ActionMenuOption(i.ToString(), name, Selected: i == roleIndex)).ToArray());
            if (!int.TryParse(selected, out int index) || index == roleIndex || lifetime.IsCancellationRequested) return;
            roleIndex = index;
            roles.Text = names[index] + " ▾";
            try { await browser.ReloadAsync(); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        };
        PushInformationPage(new("Исполнитель", layout, close)
        {
            OnClosed = () => { lifetime.Cancel(); lifetime.Dispose(); }
        });
        try { await browser.ReloadAsync(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }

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
            bool Match(string role) => selected switch
            {
                1 => role == "Primary",
                2 => role == "Featured",
                3 => role == "Remixer" || role.StartsWith("Version: ", StringComparison.Ordinal),
                4 => role == "Producer",
                5 => role is "Composer" or "Lyricist",
                _ => true
            };
            var matches = new List<CatalogTreeNode>();
            foreach (var recording in profile.Recordings)
            {
                cancellation.ThrowIfCancellationRequested();
                if (recording.Roles.Any(Match))
                    matches.Add(new(recording.Id, recording.Title, recording.Artist, recording.File, []));
            }
            return matches.ToArray();
        }
    }
}
