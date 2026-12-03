using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private readonly Grid _informationHost = new() { IsVisible = false, IsClippedToBounds = true };
    private (TaskCompletionSource<string?> Result, ContentView Host)? _pausedTrackEditor;
    private InformationPage? CurrentInformationPage => _informationHost.Children.LastOrDefault() as InformationPage;

    /// <summary>Requests a full track information page from the application.</summary>
    public Func<TrackFile, Task>? TrackInformationRequested { get; set; }

    /// <summary>Whether the current panel is an information page.</summary>
    public bool IsInformationPageOpen => CurrentInformationPage is not null;

    /// <summary>Returns to the preceding information page or the original player panel.</summary>
    public bool TryCloseInformationPage()
    {
        if (CurrentInformationPage is not { } page) return false;
        CloseTrackDetail();
        if (page.Chart is { } chart)
        {
            chart.AnimationChanged -= SyncUiFrames;
            chart.FinishMotion();
            chart.ReleaseGraphics();
            if (ReferenceEquals(_storageChart, chart)) _storageChart = null;
        }
        page.OnClosed?.Invoke();
        _informationHost.Remove(page);
        if (CurrentInformationPage is { } previous) previous.IsVisible = true;
        else
        {
            _informationHost.IsVisible = false;
            _panelHost.IsVisible = _panelHost.Content is not null;
            _body.IsVisible = !_panelHost.IsVisible;
            if (_pausedTrackEditor is { } editor)
            {
                _pausedTrackEditor = null;
                this.Remove(_actionOverlayHost);
                _actionOverlayHost = editor.Host;
                if (!editor.Result.Task.IsCompleted && editor.Host.Content is { } content)
                    PresentActionOverlay(editor.Result, content);
            }
        }
        SectionTitleChanged?.Invoke();
        SyncUiFrames();
        return true;
    }

    private void PushInformationPage(InformationPage page)
    {
        CloseTrackDetail();
        if (CurrentInformationPage is { } previous) previous.IsVisible = false;
        else
        {
            if (HasTrackEditor && _actionOverlayResult is { } editing)
            {
                // Preserve the attached editor, including the native scroll and text state.
                _pausedTrackEditor = (editing, _actionOverlayHost);
                _actionOverlayResult = null;
                _actionOverlayHost.IsVisible = false;
                _actionOverlayHost = new ContentView { IsVisible = false, ZIndex = 100 };
                this.Add(_actionOverlayHost);
                _actionInput?.Dispose();
                _actionInput = null;
                _actionCoversDetail = false;
            }
            else TryDismissActionOverlay();
            _body.IsVisible = _panelHost.IsVisible = false;
            _informationHost.IsVisible = true;
        }
        _informationHost.Add(page);
        if (page.Chart is { } chart)
        {
            _storageChart = chart;
            chart.AnimationChanged += SyncUiFrames;
        }
        SectionTitleChanged?.Invoke();
        SyncUiFrames();
    }

    /// <summary>Opens a recording's metadata, analysis and links to the catalogue and storage.</summary>
    public void ShowRecordingPage(TrackFile file, TrackMetadata metadata, TrackCatalogDraft? draft,
        TrackEditorDetails details, int positiveRatings, int negativeRatings, Action close,
        Func<Task>? edit, Action? showRelated)
    {
        var report = details.Storage;
        var title = MixerStyle.RoleLabel(metadata.Title, MixerTextRole.TrackTitle);
        title.LineBreakMode = LineBreakMode.WordWrap;
        var artwork = new Border
        {
            WidthRequest = 76, HeightRequest = 76, StrokeThickness = 0, VerticalOptions = LayoutOptions.Start,
            Background = TrackCover.CreateGradient(Theme.Artwork, file.Name),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 },
            Content = new Image { Source = TrackCover.FromArtwork(details.Artwork), Aspect = Aspect.AspectFill }
        };
        var facts = new VerticalStackLayout { Spacing = 3, Children = { title } };
        if (!string.IsNullOrWhiteSpace(metadata.Album))
            facts.Add(MixerStyle.RoleLabel(metadata.Album, MixerTextRole.Body, MixerColor.Muted));
        var headline = new List<string>(3);
        if (report.DurationSeconds is { } duration && double.IsFinite(duration) && duration > 0)
            headline.Add(TimeSpan.FromSeconds(Math.Min(duration, TimeSpan.MaxValue.TotalSeconds / 2)).ToString(@"hh\:mm\:ss"));
        if (report.Bpm is > 0) headline.Add($"{report.Bpm:0.##} BPM");
        if (report.MusicalKey is { IsValid: true } key) headline.Add($"{key.Name} / {key.Camelot}");
        if (headline.Count > 0) facts.Add(MixerStyle.RoleLabel(string.Join(" · ", headline), MixerTextRole.Body));
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        header.Add(artwork);
        header.Add(facts, 1);
        var body = new VerticalStackLayout { Spacing = 11, Children = { header } };

        var credits = draft?.Artists ?? TrackCatalogText.SplitCredits(metadata.Artist);
        AddCredits("Исполнители", credits.Where(credit => credit.Role == "Primary"));
        AddCredits("Приглашённые исполнители", credits.Where(credit => credit.Role == "Featured"));
        AddCredits("Авторы ремиксов", credits.Where(credit => credit.Role == "Remixer").Concat(
            draft?.Versions.SelectMany(version => version.Artists) ?? []));
        AddCredits("Другие участники", credits.Where(credit => credit.Role is not ("Primary" or "Featured" or "Remixer")));
        if (draft is { Versions.Length: > 0 })
            body.Add(MixerStyle.RoleLabel(string.Join(" · ", draft.Versions.Select(TrackCatalogText.VersionText)), MixerTextRole.Body));

        var storage = MixerStyle.Button(report.TotalBytes is { } size ? "Хранилище · " + Bytes(size) : "Хранилище");
        storage.Clicked += (_, _) => ShowStoragePage(report, close);
        body.Add(storage);
        if (showRelated is not null)
        {
            var related = MixerStyle.Button("Связанные записи и версии");
            related.Clicked += (_, _) => showRelated();
            body.Add(related);
        }
        if (edit is not null)
        {
            var editButton = MixerStyle.Button("Редактировать");
            editButton.Clicked += async (_, _) => await edit();
            body.Add(editButton);
        }
        if (positiveRatings + negativeRatings > 0)
            body.Add(MixerStyle.RoleLabel($"Оценки анализа · {positiveRatings} положительных, {negativeRatings} отрицательных",
                MixerTextRole.Body));
        var technical = new VerticalStackLayout { Spacing = 4, IsVisible = false };
        technical.Add(MixerStyle.RoleLabel(file.Name, MixerTextRole.Body));
        if (report.AudioInfo is { } audio)
            technical.Add(MixerStyle.RoleLabel($"{audio.Codec} · {audio.SampleRate:N0} Гц · {audio.BitrateKbps} кбит/с · {audio.ChannelMode}" +
                (audio.IsVariableBitrate ? " · VBR" : ""), MixerTextRole.Body));
        if (report.LastAnalysis is { } analysis)
            technical.Add(MixerStyle.RoleLabel($"Анализатор {analysis.AnalyzerVersion} · {analysis.CompletedUtc.ToLocalTime():g}", MixerTextRole.Body));
        if (report.RhythmConfidence is { } confidence)
            technical.Add(MixerStyle.RoleLabel($"Уверенность ритма {confidence:P0}", MixerTextRole.Body));
        var expand = MixerStyle.Button("Сведения об аудио и анализе ▾");
        expand.Clicked += (_, _) =>
        {
            technical.IsVisible = !technical.IsVisible;
            expand.Text = technical.IsVisible ? "Сведения об аудио и анализе ▴" : "Сведения об аудио и анализе ▾";
        };
        body.Add(expand);
        body.Add(technical);
        PushInformationPage(new("Информация о треке", new ScrollView { Content = body }, close));

        void AddCredits(string heading, IEnumerable<ArtistCreditDraft> list)
        {
            var unique = list.DistinctBy(c => c.ArtistId?.ToString() ?? c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (unique.Length == 0) return;
            body.Add(MixerStyle.RoleLabel(heading, MixerTextRole.Section));
            foreach (var credit in unique)
            {
                var link = MixerStyle.Button(credit.Name);
                link.LineBreakMode = LineBreakMode.WordWrap;
                link.HorizontalOptions = LayoutOptions.Start;
                link.Clicked += async (_, _) => { if (ArtistRequested is { } open) await open(credit); };
                body.Add(link);
            }
        }
    }

    private void ShowStoragePage(TrackStorageReport report, Action close)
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
        PushInformationPage(new("Хранилище трека", new ScrollView { Content = body }, close) { Chart = chart });
    }

    /// <summary>Opens related recordings in the existing virtualized catalogue browser.</summary>
    public void ShowRelatedRecordingsPage(CatalogTreeNode[] recordings, Func<TrackFile, Task> open,
        Action close, CancellationToken token)
    {
        var browser = new CatalogBrowserView(_ => Task.FromResult(recordings), open, _ => Task.CompletedTask,
            _ => Task.CompletedTask, token, profileMode: true, readOnly: true, menu: open);
        PushInformationPage(new("Связанные записи", browser, close));
        _ = browser.ReloadAsync();
    }

    private sealed class InformationPage : Grid
    {
        public string Title { get; }
        public StorageChartView? Chart { get; init; }
        public Action? OnClosed { get; init; }

        public InformationPage(string title, View content, Action close)
        {
            Title = title;
            Padding = new Thickness(12, 12, 12, 8);
#if WINDOWS
            Padding = new Thickness(16, 12 + WindowsWindowChrome.ContentInset, 16, 8);
#endif
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)];
            RowSpacing = 10;
            var back = MixerStyle.Button("Назад");
            back.HorizontalOptions = LayoutOptions.Start;
            back.Clicked += (_, _) => close();
            var heading = MixerStyle.RoleLabel(title, MixerTextRole.Section);
            heading.VerticalOptions = LayoutOptions.Center;
            SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
            var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
            header.Add(back);
            header.Add(heading, 1);
            this.Add(header);
            this.Add(content, row: 1);
        }
    }
}
