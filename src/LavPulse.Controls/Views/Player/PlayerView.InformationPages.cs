using System.Threading;
using System.Diagnostics;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

#if LAVPULSE_OWNED_WORKSPACE
/// <summary>Data-only information replay; never contains a view, callback, or result session.</summary>
public abstract record InformationReplay
{
    private InformationReplay() { }
    public sealed record Text(string Title, string Body) : InformationReplay;
    public sealed record Storage(TrackStorageReport Report) : InformationReplay;
    public sealed record Analysis(TrackStorageReport Report, int Positive, int Negative) : InformationReplay;
    public sealed record Recording(string LocalPath) : InformationReplay;
    public sealed record Artist(Guid Id, string Name) : InformationReplay;
    public sealed record Related(string LocalPath) : InformationReplay;
}
#endif

public sealed partial class PlayerView
{
    private readonly Grid _informationHost = new() { IsVisible = false, IsClippedToBounds = true };
    private TaskCompletionSource<string?>? _trackEditorResult;
    private InformationPage? CurrentInformationPage => _informationHost.Children.LastOrDefault() as InformationPage;
    private WorkspacePageState? _coveredPanelState;

    /// <summary>Requests a full track information page from the application.</summary>
    public Func<TrackFile, Task>? TrackInformationRequested { get; set; }

    /// <summary>Whether the current panel is an information page.</summary>
    public bool IsInformationPageOpen => CurrentInformationPage is not null;

    /// <summary>Checks an exact information page without removing it or completing its result.</summary>
    public async Task<bool> CanCloseInformationPageAsync(View expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (CurrentInformationPage is not { } page || !ReferenceEquals(page, expected)) return false;
        bool allowed = page.Departure is null || await page.Departure.CanLeaveAsync(token);
        token.ThrowIfCancellationRequested();
        return allowed && ReferenceEquals(CurrentInformationPage, page);
    }

#if LAVPULSE_OWNED_WORKSPACE
    /// <summary>Submits an information candidate to the window coordinator.</summary>
    public Func<View, View?, CancellationToken, Task<bool>?>? ManagedInformationOpenRequested { get; set; }

    /// <summary>Submits an exact-page close; a supplied approval applies only to this command.</summary>
    public Func<View, Func<bool>?, Action?, CancellationToken, Task<bool>>? ManagedInformationCloseRequested { get; set; }

    public InformationReplay? GetInformationReplay(View candidate) =>
        (candidate as InformationPage)?.Replay;

    public View CreateInformationReplayPage(InformationReplay replay, Action close) => replay switch
    {
        InformationReplay.Text text => CreateTextInformationPage(text.Title, text.Body, close),
        InformationReplay.Storage storage => CreateStoragePage(storage.Report, close),
        InformationReplay.Analysis analysis => CreateAnalysisInformationPage(analysis.Report,
            analysis.Positive, analysis.Negative, close),
        _ => throw new ArgumentOutOfRangeException(nameof(replay))
    };

    public void AbandonInformationCandidate(View candidate)
    {
        if (candidate is InformationPage page && !_informationHost.Children.Contains(page))
            page.Abandon();
    }

    public Laveyana.Maui.UI.Navigation.IUiNavigationActivation PrepareInformationPageOpen(
        View candidate, View? expectedOrigin, Laveyana.Maui.UI.Core.IUiDispatcher owner,
        Action<View> requestClose, Action<View> opened, Action<View> closed)
    {
        if (HasActionOverlay || candidate is not InformationPage page || !ReferenceEquals(Panel, expectedOrigin) ||
            _informationHost.Children.Contains(page))
            throw new InvalidOperationException("The information page origin is no longer current.");
        page.ManagedBack = () => requestClose(page);
        page.ManagedClosed = () => closed(page);
        return new InformationNavigationActivation(owner, PrepareInformationPagePush(page, requireOverlayFree: true),
            () => opened(page));
    }

    /// <summary>Prepares removal of the exact approved page and verifies its covered predecessor.</summary>
    public Laveyana.Maui.UI.Navigation.IUiNavigationActivation PrepareInformationPageClose(
        View expected, View? expectedPrevious, Laveyana.Maui.UI.Core.IUiDispatcher owner,
        Action? beforeClosed = null)
    {
        var previous = _informationHost.Children.Count > 1
            ? _informationHost.Children[^2] as View : _panelHost.Content;
        if (HasActionOverlay || CurrentInformationPage is not { } page || !ReferenceEquals(page, expected) ||
            !ReferenceEquals(previous, expectedPrevious))
            throw new InvalidOperationException("The information page or its predecessor is no longer current.");
        return new InformationNavigationActivation(owner, PrepareInformationPagePop(page, beforeClosed, requireOverlayFree: true));
    }
#endif

    /// <summary>Runs the same Back action as the current page header.</summary>
    public bool TryNavigateInformationBack()
    {
        if (CurrentInformationPage is not { } page) return false;
        page.RequestBack();
        return true;
    }

    /// <summary>Shows a report or history in the workspace with its own scrolling.</summary>
    public Task<bool> ShowInformationTextPageAsync(string title, string text, Action close,
        CancellationToken token, Action? opened = null) =>
        PushBrowsableInformationPageAsync(CreateTextInformationPage(title, text, close), token, opened);

    private InformationPage CreateTextInformationPage(string title, string text, Action close) =>
        new(title, new ScrollView { Content = MixerStyle.RoleLabel(text, MixerTextRole.Body) }, close)
        {
#if LAVPULSE_OWNED_WORKSPACE
            // Retain a bounded snapshot, not an arbitrarily large diagnostic archive.
            Replay = (long)title.Length + text.Length <= 32768 ? new InformationReplay.Text(title, text) : null
#endif
        };

    /// <summary>Returns to the preceding information page or the original player panel.</summary>
    public bool TryCloseInformationPage()
    {
        if (CurrentInformationPage is not { } page) return false;
        CloseTrackDetail();
        TryDismissActionOverlay();
        PrepareInformationPagePop(page).Execute();
        return true;
    }

    private InformationPageTransition PrepareInformationPagePop(InformationPage page, Action? beforeClosed = null,
        bool requireOverlayFree = false)
    {
        var previous = _informationHost.Children.Count > 1
            ? _informationHost.Children[^2] as InformationPage : null;
        var covered = _coveredPanelState;
        WorkspacePageState? outgoingState = null;
        var panelAtPreparation = _panelHost.Content;
        var previousState = previous?.SavedState;
        bool hostVisible = _informationHost.IsVisible;
        bool panelVisible = _panelHost.IsVisible;
        bool bodyVisible = _body.IsVisible;

        return new InformationPageTransition(
            apply: () =>
            {
                outgoingState = WorkspacePageState.Capture(page);
                _informationHost.Remove(page);
                if (previous is not null) previous.IsVisible = true;
                else
                {
                    _informationHost.IsVisible = false;
                    _panelHost.IsVisible = _panelHost.Content is not null;
                    _body.IsVisible = !_panelHost.IsVisible;
                    _coveredPanelState = null;
                }
                RefreshInformationPresentation();
            },
            rollback: () =>
            {
                if (!_informationHost.Children.Contains(page)) _informationHost.Add(page);
                if (previous is not null)
                {
                    previous.IsVisible = false;
                    previous.SavedState = previousState;
                }
                page.IsVisible = true;
                _coveredPanelState = covered;
                _informationHost.IsVisible = hostVisible;
                _panelHost.IsVisible = panelVisible;
                _body.IsVisible = bodyVisible;
                // Restore native state even if an observer fails during rollback.
                try { RefreshInformationPresentation(); }
                finally { outgoingState?.Restore(page, () => ReferenceEquals(CurrentInformationPage, page)); }
            },
            commit: () =>
            {
                if (previous is not null)
                    InformationPageTransition.AfterCommit(() => previous.Resume(() => ReferenceEquals(CurrentInformationPage, previous)));
                else if (_panelHost.Content is { } panel && covered is not null)
                    InformationPageTransition.AfterCommit(() => covered.Restore(panel, () => ReferenceEquals(Panel, panel)));
                InformationPageTransition.AfterCommit(() => page.Chart?.ReleaseGraphics());
                if (beforeClosed is not null) InformationPageTransition.AfterCommit(beforeClosed);
                InformationPageTransition.AfterCommit(() => page.ManagedClosed?.Invoke());
                InformationPageTransition.AfterCommit(() => page.OnClosed?.Invoke());
            },
            validate: () =>
            {
                if (!ReferenceEquals(CurrentInformationPage, page) || !ReferenceEquals(_panelHost.Content, panelAtPreparation))
                    throw new InvalidOperationException("The information page changed before removal.");
            },
            hasBlockingOverlay: requireOverlayFree ? () => HasActionOverlay : null);
    }

    private async Task<bool> CloseExactInformationPageAsync(InformationPage page, Func<bool>? approval = null,
        Action? beforeClosed = null, CancellationToken token = default)
    {
        if (!ReferenceEquals(CurrentInformationPage, page)) return false;
#if LAVPULSE_OWNED_WORKSPACE
        if (page.ManagedBack is null || ManagedInformationCloseRequested is not { } close) return false;
        return await close(page, approval, beforeClosed, token);
#else
        token.ThrowIfCancellationRequested();
        if (approval is null ? !await CanCloseInformationPageAsync(page, token) : !approval()) return false;
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(CurrentInformationPage, page)) return false;
        CloseTrackDetail();
        TryDismissActionOverlay();
        if (!ReferenceEquals(CurrentInformationPage, page)) return false;
        PrepareInformationPagePop(page, beforeClosed).Execute();
        return true;
#endif
    }

    // Cancellation must unwind only the branch containing this result owner.
    // Shutdown owns forced removal after the coordinator stops, not while it applies.
    private async Task CancelInformationBranchAsync(InformationPage ownerPage)
    {
        while (_informationHost.Children.Contains(ownerPage) && CurrentInformationPage is { } current)
        {
            CloseTrackDetail();
            TryDismissActionOverlay();
            if (!ReferenceEquals(CurrentInformationPage, current)) continue;
            if (!await CloseExactInformationPageAsync(current,
                () => _informationHost.Children.Contains(ownerPage) && ReferenceEquals(CurrentInformationPage, current)))
                break;
        }
    }

    // All information pages use the same presentation path; results belong to the caller.
    private async Task<bool> PushBrowsableInformationPageAsync(InformationPage page, CancellationToken token,
        Action? opened = null)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var origin = Panel;
#if LAVPULSE_OWNED_WORKSPACE
            // An asynchronous catalogue/report request must never dismiss a
            // newly opened modal, especially a navigation-owned palette.
            if (HasActionOverlay) return false;
            return ManagedInformationOpenRequested?.Invoke(page, origin, token) is { } managed &&
                await managed;
#else
            CloseTrackDetail();
            TryDismissActionOverlay();
            if (!ReferenceEquals(Panel, origin)) return false;
            PrepareInformationPagePush(page).Execute();
            opened?.Invoke();
            return true;
#endif
        }
        finally
        {
            // Rejected admission and pre-apply cancellation also own detached candidates.
            if (!_informationHost.Children.Contains(page) && !page.WasAttached)
                page.Abandon();
        }
    }

    private InformationPageTransition PrepareInformationPagePush(InformationPage page, bool requireOverlayFree = false)
    {
        long start = CollectWorkspaceMetrics ? Stopwatch.GetTimestamp() : 0;
        var previous = CurrentInformationPage;
        var panelAtPreparation = _panelHost.Content;
        var covered = _coveredPanelState;
        var previousState = previous?.SavedState;
        bool hostVisible = _informationHost.IsVisible;
        bool panelVisible = _panelHost.IsVisible;
        bool bodyVisible = _body.IsVisible;
        WorkspacePageState? panelState = null;
        WorkspacePageState? outgoingState = null;

        return new InformationPageTransition(
            apply: () =>
            {
                if (previous is not null)
                {
                    outgoingState = WorkspacePageState.Capture(previous);
                    previous.SavedState = outgoingState;
                    previous.IsVisible = false;
                }
                else
                {
                    if (_panelHost.Content is { } panel) panelState = WorkspacePageState.Capture(panel);
                    _coveredPanelState = panelState;
                    _body.IsVisible = _panelHost.IsVisible = false;
                    _informationHost.IsVisible = true;
                }
                _informationHost.Add(page);
                RefreshInformationPresentation();
            },
            rollback: () =>
            {
                if (_informationHost.Children.Contains(page)) _informationHost.Remove(page);
                if (previous is not null)
                {
                    previous.IsVisible = true;
                    previous.SavedState = previousState;
                }
                _coveredPanelState = covered;
                _informationHost.IsVisible = hostVisible;
                _panelHost.IsVisible = panelVisible;
                _body.IsVisible = bodyVisible;
                try { RefreshInformationPresentation(); }
                finally
                {
                    // A candidate that did not become the active page has no
                    // remaining graphics owner; never signal a committed close.
                    if (!_informationHost.Children.Contains(page)) page.Abandon();
                    if (previous is not null && outgoingState is not null)
                        outgoingState.Restore(previous, () => ReferenceEquals(CurrentInformationPage, previous));
                    else if (_panelHost.Content is { } panel && panelState is not null)
                        panelState.Restore(panel, () => ReferenceEquals(Panel, panel));
                }
            },
            commit: () =>
            {
                page.WasAttached = true;
                if (start != 0)
                    InformationPageTransition.AfterCommit(() => PlaybackUiDiagnostics.Measure("workspace.page.attach",
                        page.Title, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            },
            abandon: () =>
            {
                if (!_informationHost.Children.Contains(page)) page.Abandon();
            },
            validate: () =>
            {
                if (!ReferenceEquals(CurrentInformationPage, previous) || !ReferenceEquals(_panelHost.Content, panelAtPreparation) ||
                    _informationHost.Children.Contains(page))
                    throw new InvalidOperationException("The information page changed before attachment.");
            },
            hasBlockingOverlay: requireOverlayFree ? () => HasActionOverlay : null);
    }

    private void RefreshInformationPresentation()
    {
        SetActiveStorageChart(CurrentInformationPage?.Chart);
        RefreshMixRhythm();
        SectionTitleChanged?.Invoke();
        SyncUiFrames();
    }

    private void SetActiveStorageChart(StorageChartView? chart)
    {
        if (ReferenceEquals(_storageChart, chart)) return;
        if (_storageChart is { } previous)
        {
            previous.AnimationChanged -= SyncUiFrames;
            if (previous.NeedsFrames) previous.FinishMotion();
        }
        _storageChart = chart;
        if (chart is not null) chart.AnimationChanged += SyncUiFrames;
    }

    /// <summary>Opens a recording's metadata, analysis and links to the catalogue and storage.</summary>
    public async Task<Action<TrackCatalogDraft?, Func<Task>?>?> ShowRecordingPageAsync(TrackFile file, TrackMetadata metadata,
        TrackCatalogDraft? draft, TrackEditorDetails details, int positiveRatings, int negativeRatings, Action close,
        Func<Task>? edit, Func<Task>? showRelated, CancellationToken token, Action? opened = null,
        Func<Task>? play = null, Func<Task>? addToQueue = null,
        Action<View, Func<Task>?>? prepare = null)
    {
        var report = details.Storage;
        var title = MixerStyle.RoleLabel(draft?.Title ?? metadata.Title, MixerTextRole.TrackTitle);
        title.LineBreakMode = LineBreakMode.WordWrap;
        title.MaxLines = -1;
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level2);
        var artwork = new Border
        {
            WidthRequest = 68, HeightRequest = 68, StrokeThickness = 0, VerticalOptions = LayoutOptions.Start,
            Background = TrackCover.CreateGradient(Theme.Artwork, file.Name),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 },
            Content = new Image { Source = TrackCover.FromArtwork(details.Artwork), Aspect = Aspect.AspectFill }
        };
        var facts = new VerticalStackLayout { Spacing = 3, Children = { title } };
        var artist = MixerStyle.RoleLabel("", MixerTextRole.Body, MixerColor.Muted);
        facts.Add(artist);
        if (!string.IsNullOrWhiteSpace(metadata.Album))
            facts.Add(MixerStyle.RoleLabel(metadata.Album, MixerTextRole.Body, MixerColor.Muted));
        var version = MixerStyle.RoleLabel("", MixerTextRole.Body);
        facts.Add(version);
        var headline = new List<string>(3);
        if (report.DurationSeconds is { } duration && double.IsFinite(duration) && duration > 0)
        {
            var time = TimeSpan.FromSeconds(Math.Min(duration, TimeSpan.MaxValue.TotalSeconds / 2));
            headline.Add(time.TotalHours >= 1 ? $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : time.ToString(@"m\:ss"));
        }
        if (report.Bpm is > 0 and < double.PositiveInfinity) headline.Add($"{report.Bpm:0.##} BPM");
        if (report.MusicalKey is { IsValid: true } key) headline.Add($"{key.Name} / {key.Camelot}");
        if (headline.Count > 0) facts.Add(MixerStyle.RoleLabel(string.Join(" · ", headline), MixerTextRole.Body));
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        header.Add(artwork);
        header.Add(facts, 1);
        var body = new VerticalStackLayout { Spacing = 11, Children = { header } };

        InformationPage? recordingPage = null;
        var actions = new List<View>(4);
        AddAction("Играть", "player_play.png", play, primary: true);
        AddAction("В очередь", "player_queue_add.png", addToQueue);
        AddAction("Править", "player_edit.png", edit);
        var more = MixerStyle.Button("Ещё ▾");
        more.Clicked += async (_, _) =>
        {
            if (recordingPage is null || !ReferenceEquals(CurrentInformationPage, recordingPage) ||
                token.IsCancellationRequested) return;
            var options = new List<ActionMenuOption>(3);
            if (showRelated is not null) options.Add(new("related", "Связанные записи и версии"));
            options.Add(new("storage", report.TotalBytes is { } size ? "Хранилище · " + Bytes(size) : "Хранилище"));
            options.Add(new("analysis", "Анализ и диагностика"));
            var choice = await ChooseDropdownAsync(more, "Сведения о треке", options);
            if (!ReferenceEquals(CurrentInformationPage, recordingPage) || token.IsCancellationRequested) return;
            try
            {
                switch (choice)
                {
                    case "related": if (showRelated is { } related) await related(); break;
                    case "storage": await PushBrowsableInformationPageAsync(CreateStoragePage(report, close), token); break;
                    case "analysis":
                        await PushBrowsableInformationPageAsync(CreateAnalysisInformationPage(report,
                            positiveRatings, negativeRatings, close), token);
                        break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        };
        actions.Add(more);
        body.Add(MixerStyle.ActionRow([.. actions]));

        var participants = new ContentView();
        body.Add(participants);
        body.Add(new MixerDisclosure("Файл и звук", () =>
        {
            var technical = new VerticalStackLayout { Spacing = 4 };
            technical.Add(MixerStyle.RoleLabel(file.Name, MixerTextRole.Body));
            if (report.AudioInfo is { } audio)
                technical.Add(MixerStyle.RoleLabel($"{audio.Codec} · {audio.SampleRate:N0} Гц · {audio.BitrateKbps} кбит/с · {audio.ChannelMode}" +
                    (audio.IsVariableBitrate ? " · VBR" : ""), MixerTextRole.Body));
            return technical;
        }));
        var page = new InformationPage("Информация о треке", new ScrollView { Content = body }, close)
        {
#if LAVPULSE_OWNED_WORKSPACE
            Replay = file.LocalPath is { Length: > 0 } path ? new InformationReplay.Recording(path) : null
#endif
        };
        recordingPage = page;
        UpdateMetadata(draft, showRelated);
        if (prepare is not null) prepare(page, null);
        else if (!await PushBrowsableInformationPageAsync(page, token, opened)) return null;
        return (updated, related) =>
        {
            if (_informationHost.Children.Contains(page)) UpdateMetadata(updated, related);
        };

        void UpdateMetadata(TrackCatalogDraft? recording, Func<Task>? openRelated)
        {
            showRelated = openRelated;
            title.Text = recording?.Title ?? metadata.Title;
            var credits = recording?.Artists ?? TrackCatalogText.SplitCredits(metadata.Artist);
            var performers = credits.Where(credit => credit.Role is "Primary" or "Featured").ToArray();
            ArtistCreditLinks.Set(artist, performers.Length > 0 ? performers : credits, Theme[MixerColor.Accent], ArtistRequested);
            var versions = recording?.Versions ?? [];
            version.IsVisible = versions.Length > 0;
            version.Text = string.Join(" · ", versions.Select(TrackCatalogText.VersionText));
            var remixers = credits.Where(credit => credit.Role == "Remixer").Concat(versions.SelectMany(item => item.Artists)).ToArray();
            bool expanded = participants.Content is MixerDisclosure { IsExpanded: true };
            participants.IsVisible = credits.Length != 0 || remixers.Length != 0;
            participants.Content = participants.IsVisible
                ? new MixerDisclosure("Участники", () => CreateCredits(credits, remixers), expanded) : null;
        }

        void AddAction(string caption, string icon, Func<Task>? execute, bool primary = false)
        {
            if (execute is null) return;
            var button = MixerStyle.Button(caption, primary, icon);
            button.Clicked += async (_, _) =>
            {
                if (recordingPage is null || !ReferenceEquals(CurrentInformationPage, recordingPage) ||
                    token.IsCancellationRequested) return;
                button.IsEnabled = false;
                try { await execute(); }
                finally { button.IsEnabled = true; }
            };
            actions.Add(button);
        }

        View CreateCredits(ArtistCreditDraft[] credits, ArtistCreditDraft[] remixers)
        {
            var groups = new VerticalStackLayout { Spacing = 6 };
            Add("Исполнители", credits.Where(credit => credit.Role == "Primary"));
            Add("Приглашённые исполнители", credits.Where(credit => credit.Role == "Featured"));
            Add("Авторы ремиксов и версий", remixers);
            Add("Другие участники", credits.Where(credit => credit.Role is not ("Primary" or "Featured" or "Remixer")));
            return groups;

            void Add(string group, IEnumerable<ArtistCreditDraft> list)
            {
                var unique = list.Where(c => !string.IsNullOrWhiteSpace(c.Name))
                    .DistinctBy(c => c.ArtistId?.ToString() ?? c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                if (unique.Length == 0) return;
                groups.Add(MixerStyle.RoleLabel(group, MixerTextRole.Hint));
                foreach (var credit in unique)
                {
                    if (ArtistRequested is not { } open)
                    {
                        groups.Add(MixerStyle.RoleLabel(credit.Name, MixerTextRole.Body));
                        continue;
                    }
                    var link = MixerStyle.Button(credit.Name);
                    MixerStyle.StyleMenuOption(link);
                    link.HorizontalOptions = LayoutOptions.Start;
                    link.Clicked += async (_, _) => await open(credit);
                    groups.Add(link);
                }
            }
        }
    }

    private static View CreateAnalysisDetails(TrackStorageReport report, int positiveRatings = 0, int negativeRatings = 0)
    {
        var body = new VerticalStackLayout { Spacing = 6 };
        if (report.RhythmConfidence is { } confidence) Add(body, $"Уверенность ритма · {confidence:P0}");
        if (report.BeatCount is { } beats) Add(body, $"Долей в сетке · {beats:N0}");
        if (report.TempoSections is { } sections) Add(body, $"Темповых участков · {sections:N0}");
        if (report.WaveformPoints is { } points) Add(body, $"Точек волновой формы · {points:N0}");
        if (positiveRatings + negativeRatings > 0)
            Add(body, $"Пользовательские оценки · {positiveRatings} положительных, {negativeRatings} отрицательных");
        if (report.LastAnalysis is { } run)
        {
            Add(body, $"Последний успешный анализ · {run.CompletedUtc.ToLocalTime():g}");
            Add(body, $"Анализатор · {run.AnalyzerVersion}");
            body.Add(new MixerDisclosure("Диагностика анализа", () =>
            {
                var metrics = new VerticalStackLayout { Spacing = 4 };
                Add(metrics, $"Режим · {run.Mode}");
                Add(metrics, $"Платформа · {run.Platform} · {run.Architecture}");
                Add(metrics, $"Параллельная тональность · {(run.ParallelKey ? "да" : "нет")}");
                if (!string.IsNullOrEmpty(run.DecoderBackend)) Add(metrics, $"Декодер · {run.DecoderBackend}");
                if (run.PreparationMs is { } preparation) Add(metrics, $"Подготовка · {Ms(preparation)}");
                if (run.Timing is { } timing)
                {
                    Add(metrics, $"Декодирование и признаки · {Ms(timing.DecodeAndFeaturesMs)}");
                    Add(metrics, $"Ритм · {Ms(timing.RhythmMs)}");
                    Add(metrics, $"Завершение · {Ms(timing.FinalizeMs)}");
                    Add(metrics, $"Общее время анализа · {Ms(timing.TotalMs)}");
                    if (report.DurationSeconds is > 0 and < double.PositiveInfinity && timing.TotalMs > 0)
                        Add(metrics, $"Скорость относительно воспроизведения · {report.DurationSeconds * 1000 / timing.TotalMs:0.##}×");
                    metrics.Add(MixerStyle.RoleLabel("Этапы могут частично перекрываться.", MixerTextRole.Hint));
                }
                return metrics;
            }));
        }
        else Add(body, "Сведения о последнем анализе появятся после обработки трека.");
        return body;

        static void Add(VerticalStackLayout target, string text) => target.Add(MixerStyle.RoleLabel(text, MixerTextRole.Body));
    }

    private InformationPage CreateAnalysisInformationPage(TrackStorageReport report, int positive, int negative, Action close) =>
        new("Анализ трека", new ScrollView { Content = CreateAnalysisDetails(report, positive, negative) }, close)
        {
#if LAVPULSE_OWNED_WORKSPACE
            Replay = new InformationReplay.Analysis(report, positive, negative)
#endif
        };

    private InformationPage CreateStoragePage(TrackStorageReport report, Action close, Action? onClosed = null)
    {
        var body = new VerticalStackLayout { Spacing = 9 };
        var chart = new StorageChartView(report, Theme);
        body.Add(chart);
        if (report.SharedCatalogBytes > 0 || report.SharedReportsBytes > 0)
        {
            body.Add(MixerStyle.RoleLabel("Общие файлы медиатеки", MixerTextRole.Section));
            if (report.SharedCatalogBytes > 0)
                body.Add(MixerStyle.RoleLabel("Каталог · " + Bytes(report.SharedCatalogBytes), MixerTextRole.Body));
            if (report.SharedReportsBytes > 0)
                body.Add(MixerStyle.RoleLabel("Отчёты · " + Bytes(report.SharedReportsBytes), MixerTextRole.Body));
        }
        body.Add(MixerStyle.RoleLabel(report.Partial
            ? "Размеры указаны по длине доступных файлов. Часть данных отсутствует."
            : "Размеры указаны по длине файлов. Общие файлы хранятся для всей медиатеки.", MixerTextRole.Hint));
        if (onClosed is not null)
            body.Add(new MixerDisclosure("Результаты анализа", () => CreateAnalysisDetails(report)));
        return new("Хранилище трека", new ScrollView { Content = body }, close)
        {
            Chart = chart, OnClosed = onClosed,
#if LAVPULSE_OWNED_WORKSPACE
            // Awaited storage pages are result-bearing and must never replay.
            Replay = onClosed is null ? new InformationReplay.Storage(report) : null
#endif
        };
    }

    /// <summary>Opens related recordings in the existing virtualized catalogue browser.</summary>
    public async Task ShowRelatedRecordingsPageAsync(CatalogTreeNode[] recordings, Func<TrackFile, Task> open,
        Action close, CancellationToken token, string? sourcePath = null, Action<View, Func<Task>?>? prepare = null)
    {
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pageToken = lifetime.Token;
        void Release() { try { lifetime.Cancel(); } finally { lifetime.Dispose(); } }
        var browser = new CatalogBrowserView(_ => Task.FromResult(recordings), open, _ => Task.CompletedTask,
            _ => Task.CompletedTask, pageToken, profileMode: true, readOnly: true, menu: open);
        ConfigureCatalogMixRhythm(browser);
        var page = new InformationPage("Связанные записи", browser, close)
        {
#if LAVPULSE_NEXT_SHARED_UI
            UnfocusSearch = browser.TryUnfocusSearch,
#endif
#if LAVPULSE_OWNED_WORKSPACE
            Replay = sourcePath is { Length: > 0 } path ? new InformationReplay.Related(path) : null,
#endif
            OnClosed = Release, OnAbandoned = Release
        };
        if (prepare is not null) { prepare(page, InitializeAsync); return; }
        if (await PushBrowsableInformationPageAsync(page, token)) await InitializeAsync();

        async Task InitializeAsync()
        {
            if (pageToken.IsCancellationRequested) return;
            try { await browser.ReloadAsync(); }
            catch (OperationCanceledException) when (pageToken.IsCancellationRequested) { }
        }
    }

    private sealed class InformationPage : Grid
    {
        public string Title { get; }
        public StorageChartView? Chart { get; init; }
        public Action? OnClosed { get; init; }
        public Func<bool>? UnfocusSearch { get; init; }
        private readonly Action _back;
        public Action? ManagedBack { get; set; }
        public Action? ManagedClosed { get; set; }
        public Action? OnAbandoned { get; init; }
#if LAVPULSE_OWNED_WORKSPACE
        public InformationReplay? Replay { get; init; }
#endif
        public bool WasAttached { get; set; }
        private bool _abandoned;
        public void RequestBack() => (ManagedBack ?? _back)();
        public void Abandon()
        {
            if (_abandoned || WasAttached) return;
            _abandoned = true;
            InformationPageTransition.AfterCommit(() => Chart?.ReleaseGraphics());
            InformationPageTransition.AfterCommit(() => OnAbandoned?.Invoke());
        }
        public InformationDepartureGuard? Departure { get; init; }
        public WorkspacePageState? SavedState { get; set; }

        public InformationPage(string title, View content, Action close, View? footer = null)
        {
            Title = title;
            _back = close;
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)];
            RowSpacing = 10;
            var back = MixerStyle.Button("Назад");
            back.HorizontalOptions = LayoutOptions.Start;
            back.Clicked += (_, _) => RequestBack();
            var heading = MixerStyle.RoleLabel(title, MixerTextRole.Section);
            heading.VerticalOptions = LayoutOptions.Center;
            SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
            var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
            header.Add(back);
            header.Add(heading, 1);
            this.Add(header);
            this.Add(content, row: 1);
            if (footer is not null)
            {
                RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                this.Add(footer, row: 2);
            }
        }

        public void Resume(Func<bool> isCurrent)
        {
            var state = SavedState;
            SavedState = null;
            state?.Restore(this, isCurrent);
        }
    }
}

