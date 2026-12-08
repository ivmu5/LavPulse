#if LAVPULSE_NEXT_SHARED_UI
using System.Threading;
using Laveyana.Maui.UI.Lists;
using Microsoft.Maui.Storage;

namespace Laveyana.LavPulse.Controls;

internal sealed class TrackListQueryBar<T> : ContentView
{
    private readonly UiListQueryBuilder<T> _builder;
    private readonly (string Key, string Caption)[] _fields, _sorts;
    private readonly string _key;
    private readonly Button _sort = MixerStyle.Button("↕");
    private readonly Button _search = MixerStyle.Button("⌕");
    private readonly Entry _query = new() { Placeholder = "Поиск", ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
    private IReadOnlyList<T> _source = [];
    private UiListQuery<T>? _index;
    private UiListQueryOptions _options;
    private CancellationTokenSource? _pending, _press;
    private bool _clearedByHold;
    private bool _restoringQuery;
    private bool _retired;

    public event Action<IReadOnlyList<T>>? Results;
    public bool IsProjected => IsFiltered || _options.SortBy is not null;
    public bool IsFiltered => !string.IsNullOrWhiteSpace(_options.Text);
    internal string? QueryText => _query.Text;

    internal TrackListQueryBar(string key, UiListQueryBuilder<T> builder,
        (string Key, string Caption)[] fields, (string Key, string Caption)[] sorts, View? edit = null)
    {
        _key = "lists." + key + ".";
        _builder = builder;
        _fields = fields; _sorts = sorts;
        var preferences = Preferences.Default;
        string savedFields = preferences.Get(_key + "fields", "*");
        string savedSort = preferences.Get(_key + "sort", "");
        _options = new()
        {
            Search = new()
            {
                Fields = savedFields == "*" ? null : savedFields.Split('|', StringSplitOptions.RemoveEmptyEntries),
                Match = (UiSearchMatch)Math.Clamp(preferences.Get(_key + "match", 0), 0, (int)UiSearchMatch.AnyWord),
                MatchCase = preferences.Get(_key + "case", false),
                IgnoreDiacritics = preferences.Get(_key + "accents", false)
            },
            SortBy = _sorts.Any(sort => sort.Key == savedSort) ? savedSort : null,
            Descending = preferences.Get(_key + "desc", false)
        };
        MixerStyle.StyleEntry(_query);
        _query.ReturnType = ReturnType.Search;
        _query.TextChanged += (_, args) =>
        {
            _options = _options with { Text = args.NewTextValue };
            if (!_restoringQuery) Refresh(debounce: true);
        };
        _query.Completed += (_, _) => Refresh();
        foreach (var button in new[] { _sort, _search })
        {
            button.WidthRequest = 42;
            button.MinimumHeightRequest = 42;
            button.Padding = 0;
        }
        SemanticProperties.SetDescription(_search, "Настройки поиска");
        SemanticProperties.SetHint(_search, "Удерживайте, чтобы очистить запрос");
        _sort.Clicked += async (_, _) => await ChooseSortAsync();
        _search.Pressed += (_, _) => BeginClearHold();
        _search.Released += (_, _) => EndClearHold();
        _search.Clicked += async (_, _) =>
        {
            if (_clearedByHold) { _clearedByHold = false; return; }
            await ChooseSearchAsync();
        };
        Unloaded += (_, _) => { EndClearHold(); _pending?.Cancel(); };
        Loaded += (_, _) => { if (IsProjected) Refresh(); };
        Content = new UiListActionBar(_sort, _search, _query, edit);
        UpdateAppearance();
    }

    internal void SetSource(IReadOnlyList<T> source)
    {
        if (_retired) return;
        if (!ReferenceEquals(_source, source))
        {
            _source = source;
            _index = null;
        }
        Refresh();
    }

    // A temporarily unloaded bar can be shown again. Only its final owner
    // calls Retire, which prevents late results and releases the indexed data.
    internal void Retire()
    {
        if (_retired) return;
        _retired = true;
        Results = null;
        _source = [];
        _index = null;
        var pending = _pending;
        _pending = null;
        try { pending?.Cancel(); }
        finally { EndClearHold(); }
    }

    internal bool TryUnfocus()
    {
        if (_retired || !_query.IsFocused) return false;
        _query.Unfocus();
        return true;
    }

    internal void Reapply() => Refresh();

    // The owner sets the new source immediately after switching folders.
    internal void RestoreQueryText(string? value)
    {
        if (_retired) return;
        _restoringQuery = true;
        try { _query.Text = value; }
        finally { _restoringQuery = false; }
    }

    private async void Refresh(bool debounce = false)
    {
        if (_retired) return;
        _pending?.Cancel();
        if (!IsProjected)
        {
            Results?.Invoke(_source);
            return;
        }
        using var lifetime = new CancellationTokenSource();
        _pending = lifetime;
        try
        {
            var index = _index ??= _builder.Build(_source);
            var results = await index.ApplyAsync(_options, debounce ? TimeSpan.FromMilliseconds(140) : default, lifetime.Token);
            if (!_retired && !lifetime.IsCancellationRequested && ReferenceEquals(lifetime, _pending))
                Results?.Invoke(results);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally { if (ReferenceEquals(lifetime, _pending)) _pending = null; }
    }

    private async void BeginClearHold()
    {
        if (_retired) return;
        EndClearHold();
        _clearedByHold = false;
        var lifetime = _press = new();
        try
        {
            await Task.Delay(550, lifetime.Token);
            if (ReferenceEquals(lifetime, _press))
            {
                _clearedByHold = true;
                _query.Text = "";
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(lifetime, _press)) _press = null;
            lifetime.Dispose();
        }
    }

    private void EndClearHold()
    {
        var pending = _press;
        _press = null;
        pending?.Cancel();
    }

    private async Task ChooseSortAsync()
    {
        if (_retired || PlayerView.FindPlayerFor(_sort) is not { } player) return;
        _query.Unfocus();
        var body = new VerticalStackLayout { Spacing = 6 };
        var repaint = new List<Action>();
        void Apply(UiListQueryOptions options)
        {
            if (_retired) return;
            _options = options;
            Save();
            foreach (var update in repaint) update();
        }

        body.Add(SettingsHeading("Сортировать по"));
        body.Add(SettingsOption("Исходный порядок", () => _options.SortBy is null,
            () => Apply(_options with { SortBy = null }), repaint));
        foreach (var sort in _sorts)
            body.Add(SettingsOption(sort.Caption, () => _options.SortBy == sort.Key,
                () => Apply(_options with { SortBy = sort.Key }), repaint));

        body.Add(SettingsHeading("Направление"));
        var direction = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
        var ascending = SettingsOption("↑ Возрастание", () => !_options.Descending,
            () => Apply(_options with { Descending = false }), repaint);
        var descending = SettingsOption("↓ Убывание", () => _options.Descending,
            () => Apply(_options with { Descending = true }), repaint);
        direction.Add(ascending); direction.Add(descending, 1);
        body.Add(direction);
        repaint.Add(() => direction.IsEnabled = _options.SortBy is not null);
        body.Add(MixerStyle.RoleLabel("Меняется отображение списка, а не порядок воспроизведения очереди.", MixerTextRole.Hint));
        var reset = MixerStyle.Button("Сбросить сортировку");
        reset.Clicked += (_, _) => Apply(_options with { SortBy = null, Descending = false });
        body.Add(reset);
        foreach (var update in repaint) update();
        await player.ShowListSettingsAsync(_sort, new ScrollView { Content = body }, "Сортировка", Math.Min(650, 200 + 44 * (_sorts.Length + 1)));
    }

    private async Task ChooseSearchAsync()
    {
        if (_retired || PlayerView.FindPlayerFor(_search) is not { } player) return;
        _query.Unfocus();
        var body = new VerticalStackLayout { Spacing = 6 };
        var repaint = new List<Action>();
        void Apply(UiSearchOptions search)
        {
            if (_retired) return;
            _options = _options with { Search = search };
            Save();
            foreach (var update in repaint) update();
        }

        bool Includes(string key) => _options.Search.Fields is null || _options.Search.Fields.Contains(key);
        void ToggleField(string key)
        {
            var selected = _fields.Select(field => field.Key).Where(Includes).ToHashSet(StringComparer.Ordinal);
            if (!selected.Add(key)) selected.Remove(key);
            // Keep at least one field enabled so a non-empty query can match.
            if (selected.Count == 0) return;
            Apply(_options.Search with { Fields = selected.Count == _fields.Length ? null : selected.ToArray() });
        }

        body.Add(SettingsHeading("Искать в полях"));
        body.Add(SettingsOption("Все поля", () => _fields.All(field => Includes(field.Key)),
            () => Apply(_options.Search with { Fields = null }), repaint, multiple: true));
        foreach (var field in _fields)
        {
            var button = SettingsOption(field.Caption, () => Includes(field.Key), () => ToggleField(field.Key), repaint, multiple: true);
            repaint.Add(() => button.IsEnabled = !Includes(field.Key) || _fields.Count(item => Includes(item.Key)) > 1);
            body.Add(button);
        }

        body.Add(SettingsHeading("Тип совпадения"));
        string[] labels = ["Вхождение текста", "Начало слова", "Полное совпадение", "Все слова", "Любое слово"];
        string[] hints = ["Часть текста в любом месте поля", "Совпадение с началом слова", "Значение поля целиком", "Все слова запроса должны присутствовать", "Достаточно одного слова запроса"];
        for (int i = 0; i < labels.Length; i++)
        {
            var mode = (UiSearchMatch)i;
            body.Add(SettingsOption(labels[i], () => _options.Search.Match == mode,
                () => Apply(_options.Search with { Match = mode }), repaint));
            body.Add(MixerStyle.RoleLabel(hints[i], MixerTextRole.Hint));
        }

        body.Add(SettingsHeading("Дополнительные параметры"));
        body.Add(SettingsOption("Учитывать регистр", () => _options.Search.MatchCase,
            () => Apply(_options.Search with { MatchCase = !_options.Search.MatchCase }), repaint, multiple: true));
        body.Add(SettingsOption("Игнорировать диакритику", () => _options.Search.IgnoreDiacritics,
            () => Apply(_options.Search with { IgnoreDiacritics = !_options.Search.IgnoreDiacritics }), repaint, multiple: true));
        body.Add(MixerStyle.RoleLabel("Например, café и cafe будут совпадать.", MixerTextRole.Hint));
        var reset = MixerStyle.Button("Восстановить настройки");
        reset.Clicked += (_, _) => Apply(new UiSearchOptions());
        body.Add(reset);
        foreach (var update in repaint) update();
        await player.ShowListSettingsAsync(_search, new ScrollView { Content = body }, "Настройки поиска", 740);
    }

    private static Label SettingsHeading(string title) => MixerStyle.RoleLabel(title, MixerTextRole.MenuHeading);

    private static Button SettingsOption(string label, Func<bool> selected, Action apply, List<Action> repaint, bool multiple = false)
    {
        var button = MixerStyle.Button("");
        MixerStyle.StyleMenuOption(button);
        MixerStyle.UseReadableButtonText(button);
        button.HorizontalOptions = LayoutOptions.Fill;
        button.MinimumHeightRequest = 44;
        void Update()
        {
            bool active = selected();
            button.Text = (multiple ? active ? "☑  " : "☐  " : active ? "●  " : "○  ") + label;
            MixerStyle.UseColor(button, BackgroundColorProperty, active ? MixerColor.Selected : MixerColor.Button);
            SemanticProperties.SetDescription(button, label + (active ? " (выбрано)" : " (не выбрано)"));
        }
        repaint.Add(Update);
        button.Clicked += (_, _) => apply();
        return button;
    }

    private void Save()
    {
        var preferences = Preferences.Default;
        var search = _options.Search;
        preferences.Set(_key + "fields", search.Fields is null ? "*" : string.Join('|', search.Fields));
        preferences.Set(_key + "match", (int)search.Match);
        preferences.Set(_key + "case", search.MatchCase);
        preferences.Set(_key + "accents", search.IgnoreDiacritics);
        preferences.Set(_key + "sort", _options.SortBy ?? "");
        preferences.Set(_key + "desc", _options.Descending);
        UpdateAppearance();
        Refresh();
    }

    private void UpdateAppearance()
    {
        _sort.Text = _options.SortBy is null ? "↕" : _options.Descending ? "↓" : "↑";
        SemanticProperties.SetDescription(_sort, _options.SortBy is { } selected
            ? "Сортировка: " + _sorts.First(sort => sort.Key == selected).Caption : "Сортировка: исходный порядок");
    }
}
#endif
