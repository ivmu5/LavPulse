namespace Laveyana.LavPulse.Controls;

/// <summary>Editable gaps and movable suggestion chips in one horizontal field.
/// Typed text stays text; only explicitly inserted suggestions are chips.</summary>
internal sealed class InlineTokenEditor : VerticalStackLayout
{
    private readonly List<string> _tokens = [];
    private readonly List<string> _gaps = [""];
    private readonly HorizontalStackLayout _line = new() { Spacing = 0 };
    private readonly List<Entry> _entries = [];
    private readonly Label _preview;
    private readonly Button _left, _right, _delete, _expand;
    private int _active, _caret, _selection, _selected = -1;
    private int _drag = -1, _drop = -1;
    private bool _building;
    public string Value => string.Concat(_tokens.Select((t, i) => _gaps[i] + t)) + _gaps[^1];
    public event Action<string>? Changed;

    public InlineTokenEditor(string label, string value, IEnumerable<string> suggestions)
    {
        Spacing = 5;
        Children.Add(MixerStyle.Label(label, 12, MixerColor.Muted));
        _preview = MixerStyle.Label("", 18, bold: true);
        _preview.LineBreakMode = LineBreakMode.WordWrap;
        Children.Add(_preview);
        if (!string.IsNullOrEmpty(value)) { _tokens.Add(value); _gaps.Add(""); _active = 1; }
        var field = new Border();
        MixerStyle.StyleCard(field, new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _line });
        field.Padding = new Thickness(5, 3);
        Children.Add(field);

        var suggestionsRow = new HorizontalStackLayout { Spacing = 5 };
        foreach (var text in suggestions.Distinct(StringComparer.OrdinalIgnoreCase).Take(100))
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var button = MixerStyle.Button(text);
            button.MinimumHeightRequest = 34;
            button.FontSize = 12;
            button.Clicked += (_, _) => Insert(text);
            suggestionsRow.Add(button);
        }
        Children.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = suggestionsRow });
        var tools = new HorizontalStackLayout { Spacing = 4 };
        _left = Tool("←", () => Move(_selected, _selected - 1));
        _right = Tool("→", () => Move(_selected, _selected + 1));
        _expand = Tool("В текст", ExpandSelected);
        _delete = Tool("Удалить", RemoveSelected);
        Tool("Очистить", () => { _tokens.Clear(); _gaps.Clear(); _gaps.Add(""); _active = _caret = _selection = 0; _selected = -1; Rebuild(true); });
        Children.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = tools });
        Rebuild(false);

        Button Tool(string text, Action action)
        {
            var b = MixerStyle.Button(text);
            b.MinimumHeightRequest = 32; b.FontSize = 12;
            b.Clicked += (_, _) => action();
            tools.Add(b);
            return b;
        }
    }

    private void Rebuild(bool focus)
    {
        _building = true;
        try
        {
            _line.Children.Clear(); _entries.Clear();
            _active = Math.Clamp(_active, 0, _gaps.Count - 1);
            for (int i = 0; i < _gaps.Count; i++)
            {
                int index = i;
                var entry = new Entry { Text = _gaps[i], Placeholder = " ", FontSize = 15,
                    MinimumWidthRequest = 26, WidthRequest = GapWidth(_gaps[i]), VerticalOptions = LayoutOptions.Center };
                MixerStyle.StyleEntry(entry);
                entry.Focused += (_, _) => { if (!_building) { _selected = -1; Remember(entry, index); UpdateButtons(); } };
                entry.PropertyChanged += (_, e) =>
                {
                    if (!_building && entry.IsFocused && (e.PropertyName is nameof(Entry.CursorPosition) or nameof(Entry.SelectionLength)))
                        Remember(entry, index);
                };
                entry.TextChanged += (_, e) =>
                {
                    if (_building || index >= _gaps.Count) return;
                    _gaps[index] = e.NewTextValue ?? "";
                    entry.WidthRequest = GapWidth(_gaps[index]);
                    Remember(entry, index);
                    Publish();
                };
                _entries.Add(entry); _line.Add(entry);
                if (i == _tokens.Count) continue;
                var chip = new Border { Padding = new Thickness(7, 5), VerticalOptions = LayoutOptions.Center };
                var text = MixerStyle.Label(_tokens[i], 14);
                MixerStyle.StyleCard(chip, text);
                chip.Padding = new Thickness(7, 5);
                MixerStyle.UseColor(chip, BackgroundColorProperty, _selected == i ? MixerColor.Selected : MixerColor.Button);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) =>
                {
                    _selected = index; _active = index + 1; _caret = _selection = 0;
                    Rebuild(false);
                };
                chip.GestureRecognizers.Add(tap);
                var drag = new DragGestureRecognizer { CanDrag = true };
                drag.DragStarting += (_, _) => { _drag = index; _drop = -1; };
                drag.DropCompleted += (_, _) =>
                {
                    int from = _drag, to = _drop;
                    _drag = _drop = -1;
                    if (to >= 0) Dispatcher.Dispatch(() => Move(from, to));
                };
                chip.GestureRecognizers.Add(drag);
                var drop = new DropGestureRecognizer { AllowDrop = true };
                drop.Drop += (_, _) => { if (_drag >= 0) _drop = index; };
                chip.GestureRecognizers.Add(drop);
                _line.Add(chip);
            }
        }
        finally { _building = false; }
        Publish();
        if (focus)
        {
            var entry = _entries[_active];
            int caret = Math.Clamp(_caret, 0, _gaps[_active].Length);
            Dispatcher.Dispatch(() => { entry.Focus(); entry.CursorPosition = caret; entry.SelectionLength = 0; });
        }
    }

    private static double GapWidth(string value) => Math.Clamp(25 + value.Length * 9, 26, 420);
    private void Remember(Entry entry, int index)
    {
        _active = index;
        _caret = Math.Clamp(entry.CursorPosition, 0, _gaps[index].Length);
        _selection = Math.Clamp(entry.SelectionLength, 0, _gaps[index].Length - _caret);
    }

    private void Insert(string value)
    {
        if (_entries.Count > _active && _entries[_active].IsFocused) Remember(_entries[_active], _active);
        int i = _active;
        string gap = _gaps[i];
        int pos = Math.Clamp(_caret, 0, gap.Length);
        string before = gap[..pos], after = gap[Math.Min(gap.Length, pos + _selection)..];
        char? left = before.Length > 0 ? before[^1] : i > 0 ? _tokens[i - 1][^1] : null;
        char? right = after.Length > 0 ? after[0] : i < _tokens.Count ? _tokens[i][0] : null;
        if (left is { } l && NeedsSpace(l, value[0])) before += " ";
        if (right is { } r && NeedsSpace(value[^1], r)) after = " " + after;
        _tokens.Insert(i, value); _gaps[i] = before; _gaps.Insert(i + 1, after);
        _active = i + 1; _caret = after.StartsWith(" ", StringComparison.Ordinal) ? 1 : 0;
        _selection = 0; _selected = -1; Rebuild(true);
    }

    private static bool NeedsSpace(char left, char right) => !char.IsWhiteSpace(left) && !char.IsWhiteSpace(right)
        && "([{".IndexOf(left) < 0 && ",.;:!?)]}".IndexOf(right) < 0;

    private void Move(int from, int to)
    {
        if (from < 0 || from >= _tokens.Count || to < 0 || to >= _tokens.Count || from == to) return;
        string token = _tokens[from]; _tokens.RemoveAt(from); _tokens.Insert(to, token);
        _selected = to; _active = to + 1; _caret = _selection = 0; Rebuild(false);
    }

    private void RemoveSelected()
    {
        if (_selected < 0) return;
        int i = _selected;
        _tokens.RemoveAt(i); _gaps[i] += _gaps[i + 1]; _gaps.RemoveAt(i + 1);
        _active = i; _caret = _gaps[i].Length; _selection = 0; _selected = -1; Rebuild(true);
    }

    private void ExpandSelected()
    {
        if (_selected < 0) return;
        int i = _selected; string token = _tokens[i];
        _tokens.RemoveAt(i); _caret = _gaps[i].Length + token.Length;
        _gaps[i] += token + _gaps[i + 1]; _gaps.RemoveAt(i + 1);
        _active = i; _selection = 0; _selected = -1; Rebuild(true);
    }

    private void UpdateButtons()
    {
        _left.IsEnabled = _selected > 0;
        _right.IsEnabled = _selected >= 0 && _selected < _tokens.Count - 1;
        _delete.IsEnabled = _expand.IsEnabled = _selected >= 0;
    }

    private void Publish()
    {
        _preview.Text = string.IsNullOrWhiteSpace(Value) ? "Не указано" : Value;
        UpdateButtons();
        Changed?.Invoke(Value);
    }
}
