namespace Laveyana.LavPulse.Controls;

/// <summary>Edits one preference set with one expanded, lazily created section at a time.</summary>
public sealed partial class PlayerSettingsPanel : ContentView
{
    private readonly Action<PlayerSettings>? _previewAppearance;
    private enum SettingsSection { Playback, Decks, Colors, FrameRate, Spectrum, Analysis, Storage, Reports, Diagnostics, Notifications, System, Swipes }
    private static readonly (SettingsSection Id, string Name, string? Group)[] Sections =
    [
        (SettingsSection.Playback, "Воспроизведение", "Плеер"),
        (SettingsSection.Decks, "Деки и волны", null),
        (SettingsSection.Colors, "Темы и цвета", "Внешний вид"),
        (SettingsSection.Swipes, "Свайпы", null),
        (SettingsSection.Spectrum, "Мастер-спектр", null),
        (SettingsSection.Analysis, "Анализ и предзагрузка", "Медиатека"),
        (SettingsSection.Storage, "Хранилище", null),
        (SettingsSection.System, "Система", "Приложение"),
        (SettingsSection.FrameRate, "Производительность", null),
        (SettingsSection.Notifications, "Уведомления", null),
        (SettingsSection.Reports, "Отчёты", "Отчёты и диагностика"),
        (SettingsSection.Diagnostics, "Диагностика", null)
    ];
#if !LAVPULSE_ADAPTIVE_SETTINGS
    private readonly ContentView[] _sectionHosts = new ContentView[Sections.Length];
    private readonly Button[] _sectionButtons = new Button[Sections.Length];
    private readonly List<NumericSettingInput> _visibleNumbers = [];
    private readonly ContentView _wideSectionHost = new();
    private bool _wide;
    private readonly ScrollView _detailScroll = new() { IsVisible = false };
    private ContentView ActiveSectionHost => _wide ? _wideSectionHost : _sectionHosts[_activeSection];
    private int _activeSection = -1;
#endif
    private readonly IReadOnlyList<LibraryStorageOption> _storageOptions;
    private readonly Func<Task<string?>>? _pickStorageFolder;
    private readonly Func<bool, Task<string?>>? _exportReportZip;
    private bool _includeReportAudio;
    private readonly Func<Task<string>>? _reportSummary;
    private readonly Func<Task<string>>? _clearReports;
    private readonly Func<Task<string?>>? _openDefaultApps;
    private readonly Func<View>? _performanceReport;
    private readonly Func<View>? _diagnostics;
    private readonly Grid _settingsLayout;
    private readonly ContentView _paletteEditorHost = new() { IsVisible = false };
    private PlayerSettings _settings;
    private bool _loading;
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
    private Action<ContentView?, ContentView?>? _setWorkspaceRails;
    internal void SetWorkspaceRails(ContentView? navigation, ContentView? actions) =>
        _setWorkspaceRails?.Invoke(navigation, actions);
#endif

    public PlayerSettingsPanel(PlayerSettings settings, Action<PlayerSettings> apply, Action dismiss,
        Action<PlayerSettings>? previewAppearance = null,
        IReadOnlyList<LibraryStorageOption>? storageOptions = null,
        Func<Task<string?>>? pickStorageFolder = null,
        Func<bool, Task<string?>>? exportReportZip = null,
        Func<Task<string>>? reportSummary = null,
        Func<Task<string>>? clearReports = null,
        string? appVersion = null,
        Func<Task<string?>>? openDefaultApps = null, Func<View>? performanceReport = null, Func<View>? diagnostics = null)
    {
        _settings = settings;
        _exportReportZip = exportReportZip;
        _reportSummary = reportSummary;
        _clearReports = clearReports;
        _openDefaultApps = openDefaultApps;
        _performanceReport = performanceReport;
        _diagnostics = diagnostics;
        _storageOptions = storageOptions ?? [];
        _pickStorageFolder = pickStorageFolder;
        _previewAppearance = previewAppearance;
        var heading = MixerStyle.Label("Настройки", MixerStyle.PhoneFont(23, 20), bold: true);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
#if WINDOWS
        heading.IsVisible=false;
#endif
        var reset = MixerStyle.Button("Сбросить", icon: "player_reset.png");
        reset.Clicked += (_, _) =>
        {
            _settings = new PlayerSettings();
            _previewAppearance?.Invoke(_settings);
            ReloadSettingsSections();
        };
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        header.Add(heading);
        header.Add(reset, 1);

        var save = MixerStyle.Button("Сохранить", primary: true, icon: "player_confirm.png");
        var cancel = MixerStyle.IconButton("player_cancel.png", 44);
        SemanticProperties.SetDescription(cancel, "Отмена");
        ToolTipProperties.SetText(cancel, "Отмена");
        save.Clicked += (_, _) =>
        {
            CommitVisibleNumbers();
            if (_settings != settings) apply(_settings);
            dismiss();
        };
        cancel.Clicked += (_, _) => dismiss();
        var actions = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 8 };
        actions.Add(cancel);
        actions.Add(save, 1);

#if LAVPULSE_ADAPTIVE_SETTINGS
        _settingsLayout = CreateAdaptiveSettingsLayout(header, heading, reset, actions, appVersion);
        Content = new Grid { Children = { _settingsLayout, _paletteEditorHost } };
#else
        var sections = new VerticalStackLayout { Spacing = 8 };
        var navigation = new ScrollView { Content = sections };
        _detailScroll.Content = _wideSectionHost;
        var detail = _detailScroll;
        foreach (var (id, name, group) in Sections)
        {
            int section = (int)id;
            // Diagnostics is now hosted by Reports. Keep its enum slot for
            // existing section indexing; do not create a duplicate screen.
            if (id == SettingsSection.Diagnostics) continue;
            if (group is not null) sections.Children.Add(GroupHeading(group, id));
            var button = MixerStyle.Button(name);
            button.HorizontalOptions = LayoutOptions.Fill;
            button.Clicked += (_, _) => ShowSection(section, commit: true);
            _sectionButtons[section] = button;
            var content = new ContentView { IsVisible = false };
            _sectionHosts[section] = content;
            sections.Children.Add(button);
            sections.Children.Add(content);
        }

        if (!string.IsNullOrWhiteSpace(appVersion))
        {
            var version = MixerStyle.Label("LavPulse v" + appVersion, 11, MixerColor.Muted);
            version.HorizontalTextAlignment = TextAlignment.Center;
            sections.Children.Add(version);
        }

        _settingsLayout = new Grid
        {
            RowSpacing = 12,
            ColumnDefinitions = [new(0), new(GridLength.Star), new(0)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)]
        };
        _settingsLayout.Add(header, 1, 0);
        _settingsLayout.Add(navigation, 1, 1);
        _settingsLayout.Add(detail, 1, 1);
        _settingsLayout.Add(actions, 1, 2);
        var host = new Grid { Children = { _settingsLayout, _paletteEditorHost } };
        double navFontSize = _sectionButtons[0].FontSize;
        double resetFontSize = reset.FontSize;
        var navPadding = _sectionButtons[0].Padding;
        bool resetOnRail = false;
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
        ContentView? externalNavigation = null, externalActions = null;
        bool movingRails = false;
#endif
        void UpdateLayout()
        {
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
            if (movingRails) return;
            bool external = externalNavigation is not null;
#else
            const bool external = false;
#endif
            var size = external ? new AdaptivePanelLayout(host.Width, 0) :
                PlayerView.FindPlayerFor(host)?.MeasurePanelLayout(host.Width, host.Height)
                ?? AdaptivePanelLayout.Measure(host.Width, host.Height);
            if (size.Width <= 0 && !external) return;
            bool nextWide = external || size.IsWide;
            bool shortWindow = AdaptivePanelLayout.IsShortLandscape(host.Width, host.Height);
            _settingsLayout.RowSpacing = shortWindow ? 5 : 12;
            _settingsLayout.ColumnDefinitions[0].Width = new GridLength(size.LeftColumnWidth(navigation: true));
            _settingsLayout.ColumnDefinitions[2].Width = new GridLength(size.RightColumnWidth(navigation: true));
            _settingsLayout.ColumnSpacing = size.ColumnSpacing;
            navigation.Margin = new Thickness(0, 0, size.RailGutter, 0);
            foreach (var button in _sectionButtons)
            {
                if (button is null) continue;
                button.FontSize = size.HasCompactRails ? 11 : navFontSize;
                button.LineBreakMode = LineBreakMode.WordWrap;
                button.Padding = size.HasCompactRails ? new Thickness(4, 5) : navPadding;
            }
            reset.FontSize = size.HasCompactRails ? 11 : resetFontSize;
            reset.LineBreakMode = LineBreakMode.WordWrap;
            if (_wide != nextWide)
            {
                // Reparent only the current section. Two/three-column changes
                // do not rebuild controls or discard pending edits.
                View? current = null;
                if (_activeSection >= 0)
                {
                    CommitVisibleNumbers();
                    current = ActiveSectionHost.Content;
                    ActiveSectionHost.Content = null;
                    _sectionHosts[_activeSection].IsVisible = false;
                }
                _wide = nextWide;
                Grid.SetColumn(navigation, _wide ? 0 : 1);
                detail.IsVisible = _wide;
                if (_activeSection >= 0)
                {
                    _sectionHosts[_activeSection].IsVisible = !_wide;
                    ActiveSectionHost.Content = current;
                }
            }
            // In two columns, the additional area is navigation. Reset
            // stays above the main content, not in a third column.
            if (!external && resetOnRail != size.IsThreeColumn)
            {
                resetOnRail = size.IsThreeColumn;
                if (resetOnRail)
                {
                    header.Children.Remove(reset);
                    reset.VerticalOptions = LayoutOptions.Start;
                    _settingsLayout.Add(reset, 2, 1);
                }
                else
                {
                    _settingsLayout.Children.Remove(reset);
                    reset.VerticalOptions = LayoutOptions.Center;
                    header.Add(reset, 1);
                }
            }
            header.IsVisible = (!external && !resetOnRail) || heading.IsVisible;
        }
        host.SizeChanged += (_, _) => UpdateLayout();
#if LAVPULSE_OWNED_WORKSPACE && LAVPULSE_FIVE_ZONE_UI
        _setWorkspaceRails = (navigationHost, actionsHost) =>
        {
            if ((navigationHost is null) != (actionsHost is null))
                throw new ArgumentException("Both workspace rails must be supplied together.");
            if (ReferenceEquals(externalNavigation, navigationHost) &&
                ReferenceEquals(externalActions, actionsHost)) return;
            if (navigationHost is not null &&
                (navigationHost.Content is not null || actionsHost!.Content is not null))
                throw new InvalidOperationException("The workspace rails are already occupied.");

            movingRails = true;
            try
            {
                // Commit pending numeric input before a native parent change can
                // remove focus. Keep the existing section/editor instances.
                CommitVisibleNumbers();
                if (externalNavigation is not null)
                {
                    externalNavigation.Content = null;
                    externalActions!.Content = null;
                    _settingsLayout.Add(navigation, _wide ? 0 : 1, 1);
                    reset.VerticalOptions = LayoutOptions.Center;
                    header.Add(reset, 1);
                    resetOnRail = false;
                }
                externalNavigation = navigationHost;
                externalActions = actionsHost;
                if (navigationHost is not null)
                {
                    _settingsLayout.Children.Remove(navigation);
                    if (resetOnRail) _settingsLayout.Children.Remove(reset);
                    else header.Children.Remove(reset);
                    resetOnRail = false;
                    reset.VerticalOptions = LayoutOptions.Start;
                    navigationHost.Content = navigation;
                    actionsHost!.Content = reset;
                }
            }
            finally { movingRails = false; }
            UpdateLayout();
        };
#endif
        Content = host;

        // Initial UI creates only the playback controls. Other sections are opened on demand.
        ShowSection(0, commit: false);
#endif
    }

    private static Label GroupHeading(string group, SettingsSection id)
    {
        var heading = MixerStyle.Label(group, 12, MixerColor.Muted, bold: true);
        heading.Margin = new Thickness(0, id == SettingsSection.Playback ? 0 : 8, 0, 0);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level2);
        return heading;
    }

    private View CreateSection(SettingsSection section) => section switch
    {
        SettingsSection.Playback => CreatePlaybackSection(),
        SettingsSection.Decks => CreateDeckSection(),
        SettingsSection.Colors => CreateColorSection(),
        SettingsSection.FrameRate => CreateFrameRateSection(),
        SettingsSection.System => CreateSystemSection(),
        SettingsSection.Swipes => CreateSwipeSettings(),
        SettingsSection.Spectrum => CreateSpectrumSection(),
        SettingsSection.Analysis => CreateAnalysisSection(),
        SettingsSection.Storage => CreateStorageSection(),
        SettingsSection.Diagnostics => _diagnostics!.Invoke(),
        SettingsSection.Notifications => CreateNotificationSection(),
        _ => CreateReportSection()
    };

    private void ReloadSettingsSections()
    {
#if LAVPULSE_ADAPTIVE_SETTINGS
        _loading = true;
        try { _sectionNavigation.ReloadSections(); }
        finally { _loading = false; }
#else
        ShowSection(_activeSection, commit: false);
#endif
    }

#if !LAVPULSE_ADAPTIVE_SETTINGS
    /// <summary>Changes the expanded section while keeping edits made in earlier sections.</summary>
    private void ShowSection(int index, bool commit)
    {
        if (index < 0 || index >= _sectionHosts.Length) return;
        if (index == _activeSection && commit) return;
        if (commit) CommitVisibleNumbers();
        _loading = true;
        if (_activeSection >= 0)
        {
            ActiveSectionHost.Content = null;
            _sectionHosts[_activeSection].IsVisible = false;
        }
        _visibleNumbers.Clear();
        _activeSection = index;
        _sectionHosts[index].IsVisible = !_wide;
        ActiveSectionHost.Content = CreateSection((SettingsSection)index);
        for (int section = 0; section < _sectionButtons.Length; section++)
        {
            bool selected = section == index;
            if (_sectionButtons[section] is not { } button) continue;
            MixerStyle.UseColor(button, BackgroundColorProperty, selected ? MixerColor.Selected : MixerColor.Button);
            button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        }
        _loading = false;
        if (_wide) _ = ScrollSectionToStartAsync();
    }

    private async Task ScrollSectionToStartAsync()
    {
        try { await _detailScroll.ScrollToAsync(0, 0, false); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
#endif

    private void CommitVisibleNumbers()
    {
#if LAVPULSE_ADAPTIVE_SETTINGS
        _sectionNavigation.CommitSections();
#else
        foreach (var number in _visibleNumbers) number.CommitText();
#endif
    }

    private (View Row, NumericSettingInput Input) Number(
        string name, string unit, NumericRange range, int selected, Action<int> update)
    {
        var input = new NumericSettingInput(name, unit, range, selected);
        input.ValueChanged += value => { if (!_loading) update((int)value); };
#if LAVPULSE_ADAPTIVE_SETTINGS
        _buildingNumbers!.Add(input);
#else
        _visibleNumbers.Add(input);
#endif
        return (new VerticalStackLayout { Spacing = 3, Children = { MixerStyle.Label(name, 13), input } }, input);
    }

    private View Toggle(string name, bool selected, Action<bool> update)
    {
        var toggle = new Switch { IsToggled = selected };
        MixerStyle.StyleSwitch(toggle);
        SemanticProperties.SetDescription(toggle, name);
        toggle.Toggled += (_, args) => { if (!_loading) update(args.Value); };
        return ControlRow(name, toggle);
    }

    private static Grid ControlRow(string name, View control)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        var label = MixerStyle.Label(name, 13);
        label.VerticalOptions = LayoutOptions.Center;
        row.Add(label);
        row.Add(control, 1);
        return row;
    }

    /// <summary>Places related controls side by side on large screens.</summary>
    private static Grid Pair(View first, View second)
    {
        var pair = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 12,
            RowSpacing = 8
        };
        pair.Add(first);
        pair.Add(second, row: 1);
        Grid.SetColumnSpan(first, 2);
        Grid.SetColumnSpan(second, 2);
        bool wide = false;
        pair.SizeChanged += (_, _) =>
        {
            bool next = pair.Width >= 480;
            if (wide == next) return;
            wide = next;
            Grid.SetColumnSpan(first, wide ? 1 : 2);
            Grid.SetColumnSpan(second, wide ? 1 : 2);
            Grid.SetRow(second, wide ? 0 : 1);
            Grid.SetColumn(second, wide ? 1 : 0);
        };
        return pair;
    }

    private static Border Section(string title, params View[] rows)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        var heading = MixerStyle.Label(title, 15, MixerColor.Accent, bold: true);
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level2);
        stack.Children.Add(heading);
        foreach (var row in rows) stack.Children.Add(row);
        var section = new Border();
        MixerStyle.StyleCard(section, stack);
        return section;
    }
}
