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
    private readonly Button _reset, _clear;
    private readonly string _initial;
    private int _active, _caret, _selection, _selected = -1;
    private int _drag = -1, _drop = -1;
    private bool _building;
    public string Value => string.Concat(_tokens.Select((t, i) => _gaps[i] + t)) + _gaps[^1];
    public event Action<string>? Changed;

    public InlineTokenEditor(string label, string value, IEnumerable<string> suggestions, string? initial = null,
        bool showPreview = true)
    {
        _initial = initial ?? value;
        Spacing = 5;
        Children.Add(MixerStyle.Label(label, 12, MixerColor.Muted));
        _preview = MixerStyle.Label("", 18, bold: true);
        _preview.LineBreakMode = LineBreakMode.WordWrap;
        if (showPreview) Children.Add(_preview);
        if (!string.IsNullOrEmpty(value)) { _tokens.Add(value); _gaps.Add(""); _active = 1; }
        var field = new Border();
        MixerStyle.StyleCard(field, new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _line });
        field.Padding = new Thickness(5, 3);
        var fieldRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 3 };
        fieldRow.Add(field);
        _clear = MixerStyle.Button("×"); _clear.WidthRequest = 34; _clear.Padding = 0;
        _reset = MixerStyle.Button("↶"); _reset.WidthRequest = 34; _reset.Padding = 0;
        SemanticProperties.SetDescription(_clear, "Очистить поле");
        SemanticProperties.SetDescription(_reset, "Восстановить исходное значение");
        _clear.Clicked += (_, _) => ResetTo("");
        _reset.Clicked += (_, _) => ResetTo(_initial);
        fieldRow.Add(_reset, 1); fieldRow.Add(_clear, 2);
        Children.Add(fieldRow);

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
        Rebuild(false);
    }

    private void ResetTo(string text)
    {
        _tokens.Clear(); _gaps.Clear(); _gaps.Add("");
        if (text.Length > 0) { _tokens.Add(text); _gaps.Add(""); }
        _active = _tokens.Count; _caret = _selection = 0; _selected = -1;
        Rebuild(true);
    }

    private async Task ShowChipMenuAsync(View chip, int index)
    {
        if (index < 0 || index >= _tokens.Count || PlayerView.FindPlayerFor(chip) is not { } player ||
            !ReferenceEquals(chip.Parent, _line)) return;
        var panel = player.Panel;
        string original = _tokens[index];

        bool IsCurrent() => ReferenceEquals(player.Panel, panel) && IsVisible &&
            ReferenceEquals(PlayerView.FindPlayerFor(chip), player) &&
            EditorOverlayTarget.IsCurrent(ReferenceEquals(chip.Parent, _line), index, _tokens, original);

        async Task ApplyChoiceAsync(string? choice)
        {
            if (choice is null || !IsCurrent()) return;
            // Host focus restoration may reset _selected. Always restore the
            // exact original chip, never apply an action to the newly focused field.
            _selected = index;
            switch (choice)
            {
                case "left": Move(index, index - 1); break;
                case "right": Move(index, index + 1); break;
                case "expand": ExpandSelected(); break;
                case "split": SplitSelected(); break;
                case "remove": RemoveSelected(); break;
                case "copy":
                    try { await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default.SetTextAsync(original); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    break;
            }
        }

#if LAVPULSE_OWNED_WORKSPACE
#if LAVPULSE_SHARED_UI_126124
        // A missing or busy shared host is a refusal, not a second modal.
        if (!player.CanUseSharedEditorOverlay) return;
#else
        if (player.CanUseSharedEditorOverlay)
#endif
        {
            var options = new List<ActionMenuOption>();
            if (index > 0) options.Add(new("left", "← Переместить влево"));
            if (index + 1 < _tokens.Count) options.Add(new("right", "→ Переместить вправо"));
            options.Add(new("expand", "Преобразовать в текст"));
            options.Add(new("split", "Разделить на слова"));
            options.Add(new("copy", "Копировать"));
            options.Add(new("remove", "Удалить блок"));
            await ApplyChoiceAsync(await PlayerView.ChooseDropdownAsync(chip, original, options));
            return;
        }
#endif
#if !LAVPULSE_SHARED_UI_126124
        _selected = index;
        string? selected = null;
        void Select(string choice)
        {
            if (selected is not null || !IsCurrent()) return;
            selected = choice;
            player.DismissTrackDetail();
        }
        var body = new VerticalStackLayout { Spacing = 4 };
        var arrows = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 4 };
        var left = MixerStyle.Button("←"); var right = MixerStyle.Button("→");
        left.IsEnabled = index > 0; right.IsEnabled = index + 1 < _tokens.Count;
        left.Clicked += (_, _) => Select("left");
        right.Clicked += (_, _) => Select("right");
        arrows.Add(left); arrows.Add(right, 1); body.Add(arrows);
        Add("Преобразовать в текст", "expand");
        Add("Разделить на слова", "split");
        Add("Копировать", "copy");
        Add("Удалить блок", "remove");
        await player.ShowTokenMenuAsync(chip, body, original);
        await ApplyChoiceAsync(selected);
        void Add(string title, string choice)
        {
            var button = MixerStyle.Button(title);
            button.Clicked += (_, _) => Select(choice);
            body.Add(button);
        }
#endif
    }

    private void SplitSelected()
    {
        if (_selected < 0 || _selected >= _tokens.Count) return;
        int i = _selected;
        string original = _tokens[i];
        var matches = System.Text.RegularExpressions.Regex.Matches(original, @"\S+");
        if (matches.Count <= 1) return;
        _tokens.RemoveAt(i);
        _gaps[i] += original[..matches[0].Index];
        for (int j = 0; j < matches.Count; j++)
        {
            var match = matches[j];
            _tokens.Insert(i + j, match.Value);
            int end = match.Index + match.Length;
            if (j + 1 < matches.Count) _gaps.Insert(i + j + 1, original[end..matches[j + 1].Index]);
            else _gaps[i + j + 1] = original[end..] + _gaps[i + j + 1];
        }
        _active = i + matches.Count; _selected = -1; _caret = _selection = 0;
        Rebuild(false);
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
                    _entries[_active].Focus();
                };
                chip.GestureRecognizers.Add(tap);
                TokenContextGesture.Attach(chip, () => ShowChipMenuAsync(chip, index));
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
        _clear.IsEnabled = Value.Length > 0;
        _reset.IsVisible = !string.Equals(Value, _initial, StringComparison.Ordinal);
    }

    private void Publish()
    {
        _preview.Text = string.IsNullOrWhiteSpace(Value) ? "Не указано" : Value;
        UpdateButtons();
        Changed?.Invoke(Value);
    }
}
