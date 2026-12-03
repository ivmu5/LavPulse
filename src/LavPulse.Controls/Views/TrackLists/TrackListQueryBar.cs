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

    public event Action<IReadOnlyList<T>>? Results;
    public bool IsProjected => IsFiltered || _options.SortBy is not null;
    public bool IsFiltered => !string.IsNullOrWhiteSpace(_options.Text);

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
            Refresh(debounce: true);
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
        if (!ReferenceEquals(_source, source))
        {
            _source = source;
            _index = null;
        }
        Refresh();
    }

    internal bool TryClearFocused()
    {
        if (!_query.IsFocused || !IsFiltered) return false;
        _query.Text = "";
        return true;
    }

    private async void Refresh(bool debounce = false)
    {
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
            if (!lifetime.IsCancellationRequested && ReferenceEquals(lifetime, _pending))
                Results?.Invoke(results);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally { if (ReferenceEquals(lifetime, _pending)) _pending = null; }
    }

    private async void BeginClearHold()
    {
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
        _query.Unfocus();
        var choices = new List<ActionMenuOption> { new("original", "Исходный порядок", Selected: _options.SortBy is null) };
        choices.AddRange(_sorts.Select(sort => new ActionMenuOption(sort.Key, sort.Caption, Selected: sort.Key == _options.SortBy)));
        choices.Add(new("reverse", _options.Descending ? "По убыванию · изменить" : "По возрастанию · изменить"));
        if (await PlayerView.ChooseDropdownAsync(_sort, "Сортировка списка", choices) is not { } choice) return;
        _options = choice == "reverse" ? _options with { Descending = !_options.Descending } :
            _options with { SortBy = choice == "original" ? null : choice };
        Save();
    }

    private async Task ChooseSearchAsync()
    {
        _query.Unfocus();
        var search = _options.Search;
        string[] labels = ["Вхождение", "Начало слова", "Полное совпадение", "Все слова", "Хотя бы одно слово"];
        var choices = new List<ActionMenuOption>
        {
            new("all", "Все поля", Selected: search.Fields is null),
            new("case", "Учитывать регистр", Selected: search.MatchCase),
            new("accents", "Игнорировать диакритику", Selected: search.IgnoreDiacritics)
        };
        choices.AddRange(labels.Select((label, index) => new ActionMenuOption("match:" + index, label, Selected: (int)search.Match == index)));
        choices.AddRange(_fields.Select(field => new ActionMenuOption(field.Key, field.Caption,
            Selected: search.Fields is null || search.Fields.Contains(field.Key))));
        if (await PlayerView.ChooseDropdownAsync(_search, "Настройки поиска", choices) is not { } choice) return;

        if (choice.StartsWith("match:", StringComparison.Ordinal) && int.TryParse(choice.AsSpan(6), out int match))
            search = search with { Match = (UiSearchMatch)match };
        else
        {
            var selected = search.Fields?.ToHashSet(StringComparer.Ordinal) ?? _fields.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
            search = choice switch
            {
                "all" => search with { Fields = null },
                "case" => search with { MatchCase = !search.MatchCase },
                "accents" => search with { IgnoreDiacritics = !search.IgnoreDiacritics },
                _ => search with { Fields = selected.Contains(choice) ? selected.Where(field => field != choice).ToArray() : [.. selected, choice] }
            };
        }
        _options = _options with { Search = search };
        Save();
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
