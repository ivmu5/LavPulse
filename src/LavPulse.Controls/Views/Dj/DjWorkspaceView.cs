#if WINDOWS
using Laveyana.Audio.Playback;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;

namespace Laveyana.LavPulse.Controls;

/// <summary>Four physical decks with a single central source list.</summary>
public sealed class DjWorkspaceView : Grid
{
    private readonly DeckPanel[] _decks;
    private readonly CollectionView _queue;
    private readonly Button[] _assignButtons = new Button[4];
    private readonly Button _queueTab = MixerStyle.Button("Очередь");
    private readonly Button _recommendationsTab = MixerStyle.Button("Рекомендации");
    private readonly Label _empty = MixerStyle.Label("Очередь пуста", 13, MixerColor.Muted);
    private readonly Label _status = MixerStyle.Label("", 12, MixerColor.Muted);
    private IReadOnlyList<TrackFile>? _source;
    private QueueEntry[] _entries = [];
    private bool _recommendations;
    private TrackFile? _rememberedQueueSelection;
    private DjDeck _selectedDeck = DjDeck.B;
    private MixerTheme _theme = MixerTheme.Default;

    private sealed record QueueEntry(TrackFile File, string Title);

    public event Action? ExitRequested;
    public event Action<DjDeck>? DeckSelected;
    public event Action<DjDeck>? PlayRequested;
    public event Action<DjDeck>? SyncRequested;
    public event Action<DjDeck, float>? VolumeChanged;
    public event Action<DjDeck, long>? SeekRequested;
    public event Action<DjDeck, double>? RateChanged;
    public event Action<DjDeck, TrackFile>? LoadRequested;

    public DjDeck SelectedDeck => _selectedDeck;
    public TrackFile? SelectedTrack => !_recommendations && _queue.SelectedItem is QueueEntry entry ? entry.File : null;

    public DjWorkspaceView()
    {
        RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
        RowSpacing = 8;
        MixerStyle.UseColor(this, BackgroundColorProperty, MixerColor.Background);

        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Star)] };
        var back = MixerStyle.Button("← Плеер");
        back.HorizontalOptions = LayoutOptions.Start;
        back.Clicked += (_, _) => ExitRequested?.Invoke();
        header.Add(back);
        var title = MixerStyle.Label("DJ", 20, MixerColor.Text, bold: true);
        title.VerticalOptions = LayoutOptions.Center;
        header.Add(title, 1);
        Add(header);

        _queue = new CollectionView
        {
            SelectionMode = SelectionMode.Single,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 4 },
            ItemTemplate = new DataTemplate(() =>
            {
                var label = MixerStyle.Label("", 13);
                label.SetBinding(Label.TextProperty, nameof(QueueEntry.Title));
                label.LineBreakMode = LineBreakMode.TailTruncation;
                label.Padding = new Thickness(10, 8);
                return label;
            })
        };
        _queue.SelectionChanged += (_, _) =>
        {
            if (!_recommendations && SelectedTrack is { } selected) _rememberedQueueSelection = selected;
            UpdateAssignments();
        };
        _queueTab.Clicked += (_, _) => SetRecommendations(false);
        _recommendationsTab.Clicked += (_, _) => SetRecommendations(true);
        var tabs = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 4 };
        tabs.Add(_queueTab);
        tabs.Add(_recommendationsTab, 1);
        var center = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            RowSpacing = 6
        };
        center.Add(tabs);
        center.Add(_queue, row: 1);
        _empty.HorizontalTextAlignment = TextAlignment.Center;
        _empty.VerticalOptions = LayoutOptions.Center;
        center.Add(_empty, row: 1);
        var loadButtons = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Star), new(GridLength.Star)],
            ColumnSpacing = 4
        };
        for (int i = 0; i < 4; i++)
        {
            var deck = (DjDeck)i;
            var button = _assignButtons[i] = MixerStyle.Button(deck.ToString());
            button.Clicked += (_, _) => Assign(deck, SelectedTrack);
            loadButtons.Add(button, i);
        }
        center.Add(loadButtons, row: 2);

        _decks = Enum.GetValues<DjDeck>().Select(deck => new DeckPanel(this, deck)).ToArray();
        // Keep the five-zone shell outside this view. The two inner rails are
        // part of this combined content frame, not extra notification zones.
        var content = new Grid
        {
            MinimumWidthRequest = 800,
            ColumnDefinitions =
            [
                new(new GridLength(1, GridUnitType.Star)), new(new GridLength(1, GridUnitType.Star)),
                new(new GridLength(2.2, GridUnitType.Star)),
                new(new GridLength(1, GridUnitType.Star)), new(new GridLength(1, GridUnitType.Star))
            ],
            ColumnSpacing = 7
        };
        content.Add(_decks[0].Root);
        content.Add(_decks[1].Root, 1);
        content.Add(center, 2);
        content.Add(_decks[2].Root, 3);
        content.Add(_decks[3].Root, 4);
        var horizontal = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = content };
        Add(horizontal, row: 1);
        SizeChanged += (_, _) => content.WidthRequest = Math.Max(800, Width);
        var footer = new VerticalStackLayout { Spacing = 3 };
        footer.Children.Add(MixerStyle.Label("↑↓ — список · ←/→ — B/C · удержание ←/→ — A/D · Shift — дека · Enter — ▶/Ⅱ · A/D — бит · Q/E — фаза · Z/X — BPM · C/V — громкость · R — Sync · Пробел — ритм", 12, MixerColor.Muted));
        footer.Children.Add(_status);
        Add(footer, row: 2);
        SetTheme(_theme);
        SetRecommendations(false);
        SelectDeck(_selectedDeck);
    }

    internal void SetTheme(MixerTheme theme)
    {
        _theme = theme;
        foreach (var panel in _decks) panel.SetTheme(theme, panel.Deck == _selectedDeck);
        UpdateTabs();
    }

    public void SetQueue(IReadOnlyList<TrackFile> tracks, Func<TrackFile, string> title)
    {
        if (ReferenceEquals(_source, tracks)) return;
        var selected = SelectedTrack;
        _source = tracks;
        _entries = tracks.Select(file => new QueueEntry(file, title(file))).ToArray();
        if (!_recommendations) ShowQueue(selected);
    }

    private void ShowQueue(TrackFile? previous)
    {
        _queue.ItemsSource = _entries;
        _queue.SelectedItem = _entries.FirstOrDefault(e => ReferenceEquals(e.File, previous)) ?? _entries.FirstOrDefault();
        _empty.IsVisible = _entries.Length == 0;
        _empty.Text = "Очередь пуста";
        _queue.IsVisible = _entries.Length != 0;
        UpdateAssignments();
    }

    private void UpdateTabs()
    {
        _queueTab.BackgroundColor = _theme[_recommendations ? MixerColor.Button : MixerColor.Selected];
        _recommendationsTab.BackgroundColor = _theme[_recommendations ? MixerColor.Selected : MixerColor.Button];
    }

    private void SetRecommendations(bool enabled)
    {
        if (SelectedTrack is { } selected) _rememberedQueueSelection = selected;
        _recommendations = enabled;
        UpdateTabs();
        if (enabled)
        {
            _queue.ItemsSource = Array.Empty<QueueEntry>();
            _queue.IsVisible = false;
            _empty.Text = "Рекомендации пока не подключены";
            _empty.IsVisible = true;
        }
        else ShowQueue(_rememberedQueueSelection);
        UpdateAssignments();
    }

    public void StepQueue(int direction)
    {
        if (_recommendations || _entries.Length == 0) return;
        int previous = _queue.SelectedItem is QueueEntry selected ? Array.IndexOf(_entries, selected) : -1;
        int next = Math.Clamp(previous + direction, 0, _entries.Length - 1);
        _queue.SelectedItem = _entries[next];
        _queue.ScrollTo(next, position: ScrollToPosition.MakeVisible, animate: false);
    }

    public void Assign(DjDeck deck, TrackFile? file)
    {
        if (!_recommendations && file is not null) LoadRequested?.Invoke(deck, file);
    }

    private void UpdateAssignments()
    {
        bool available = SelectedTrack is not null;
        foreach (var button in _assignButtons)
            if (button is not null) button.IsEnabled = available;
    }

    public void CycleDeck() => SelectDeck((DjDeck)(((int)_selectedDeck + 1) % 4));

    public void SelectDeck(DjDeck deck)
    {
        _selectedDeck = deck;
        foreach (var panel in _decks) panel.SetTheme(_theme, panel.Deck == deck);
        DeckSelected?.Invoke(deck);
    }

    public void SetLoading(DjDeck deck, string? title) => _decks[(int)deck].Loading = title;
    public void SetStatus(string? text)
    {
        _status.Text = text ?? "";
        _status.IsVisible = !string.IsNullOrEmpty(text);
    }

    public void UpdateDeck(DjDeck deck, DjDeckState state) => _decks[(int)deck].Update(state);

    private sealed class DeckPanel
    {
        private readonly DjWorkspaceView _owner;
        internal DjDeck Deck { get; }
        internal Border Root { get; }
        private readonly Label _letter, _title, _tempo, _time, _volumeText;
        private readonly Button _play, _sync, _slower, _faster;
        private readonly Slider _volume;
        private readonly GraphicsView _wave;
        private readonly DjVerticalWaveform _drawable;
        private DjDeckState _state;
        private bool _updatingVolume;
        private string? _loading;
        private int _shownBpm = int.MinValue, _shownNative = int.MinValue;
        private long _shownTime = -1;
        internal string? Loading
        {
            get => _loading;
            set { _loading = value; UpdateTitle(); }
        }

        internal DeckPanel(DjWorkspaceView owner, DjDeck deck)
        {
            _owner = owner;
            Deck = deck;
            Root = new Border { StrokeThickness = 2, StrokeShape = new RoundRectangle { CornerRadius = 9 }, Padding = 7 };
            MixerStyle.UseColor(Root, VisualElement.BackgroundColorProperty, MixerColor.Surface);
            var body = new Grid
            {
                RowDefinitions =
                [
                    new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star),
                    new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
                ],
                RowSpacing = 5
            };
            _letter = MixerStyle.Label(deck.ToString(), 19, MixerColor.Accent, bold: true);
            _title = MixerStyle.Label("Пусто", 13, bold: true);
            _title.LineBreakMode = LineBreakMode.TailTruncation;
            _tempo = MixerStyle.Label("— BPM", 13, MixerColor.Muted);
            _time = MixerStyle.Label("0:00", 12, MixerColor.Muted);
            _drawable = new DjVerticalWaveform(deck is DjDeck.A or DjDeck.B);
            _wave = new GraphicsView { Drawable = _drawable, MinimumHeightRequest = 90 };
            _wave.StartInteraction += (_, args) =>
            {
                _owner.SelectDeck(Deck);
                if (_state.Track is not { } track || args.Touches.Length == 0 || _wave.Height <= 0) return;
                double ratio = Math.Clamp(args.Touches[0].Y / _wave.Height, 0, 1);
                long frame = _drawable.FrameAt(ratio);
                _owner.SeekRequested?.Invoke(Deck, Math.Clamp(frame, 0, Math.Max(0, track.Waveform.TotalFrames - 1)));
            };
            _play = MixerStyle.Button("▶", primary: true);
            _play.Clicked += (_, _) => { _owner.SelectDeck(Deck); _owner.PlayRequested?.Invoke(Deck); };
            _sync = MixerStyle.Button("Sync");
            _sync.Clicked += (_, _) => { _owner.SelectDeck(Deck); _owner.SyncRequested?.Invoke(Deck); };
            _slower = MixerStyle.Button("−");
            _faster = MixerStyle.Button("+");
            _slower.Clicked += (_, _) => AdjustTempo(-1);
            _faster.Clicked += (_, _) => AdjustTempo(1);
            var tempoRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 3 };
            tempoRow.Add(_slower);
            tempoRow.Add(_sync, 1);
            tempoRow.Add(_faster, 2);
            _volumeText = MixerStyle.Label("75%", 12, MixerColor.Muted);
            _volume = new Slider { Minimum = 0, Maximum = 1, Value = .75 };
            MixerStyle.StyleSlider(_volume);
            _volume.ValueChanged += (_, args) =>
            {
                if (_updatingVolume) return;
                _owner.SelectDeck(Deck);
                _owner.VolumeChanged?.Invoke(Deck, (float)args.NewValue);
            };
            body.Add(_letter);
            body.Add(_title, row: 1);
            body.Add(_tempo, row: 2);
            body.Add(_wave, row: 3);
            body.Add(_time, row: 4);
            body.Add(tempoRow, row: 5);
            body.Add(_play, row: 6);
            body.Add(new VerticalStackLayout { Spacing = 0, Children = { _volumeText, _volume } }, row: 7);
            Root.Content = body;
            var select = new TapGestureRecognizer();
            select.Tapped += (_, _) => _owner.SelectDeck(Deck);
            _letter.GestureRecognizers.Add(select);
            Update(default);
        }

        internal void SetTheme(MixerTheme theme, bool selected)
        {
            Root.Stroke = new SolidColorBrush(theme[selected ? MixerColor.Accent : MixerColor.Border]);
            _letter.Text = selected ? $"{Deck} ·" : Deck.ToString();
            _drawable.SetTheme(theme);
            _wave.Invalidate();
        }

        private void UpdateTitle() => _title.Text = _loading is not null ? $"Загрузка: {_loading}" : _state.Track?.Title ?? "Пусто";

        private void AdjustTempo(int direction)
        {
            _owner.SelectDeck(Deck);
            if (_state.Track is not { } track) return;
            double bpm = track.EffectiveRhythm?.BpmAt(_state.Position) ?? 0;
            double delta = double.IsFinite(bpm) && bpm is >= 40 and <= 240 ? .5 / bpm : .005;
            _owner.RateChanged?.Invoke(Deck, Math.Clamp(_state.Rate + direction * delta, .8, 1.2));
        }

        internal void Update(DjDeckState state)
        {
            bool trackChanged = !ReferenceEquals(_state.Track, state.Track);
            var previous = _state;
            _state = state;
            if (trackChanged) UpdateTitle();
            bool loaded = state.Track is not null && _loading is null;
            _play.IsEnabled = _sync.IsEnabled = _slower.IsEnabled = _faster.IsEnabled = loaded;
            string playText = state.IsPlaying ? "Ⅱ" : "▶";
            if (_play.Text != playText) _play.Text = playText;
            double bpm = state.Track?.EffectiveRhythm?.BpmAt(state.Position) ?? 0;
            int native = double.IsFinite(bpm) && bpm > 0 ? (int)Math.Round(bpm) : 0;
            int target = native > 0 ? (int)Math.Round(bpm * state.Rate) : 0;
            if (trackChanged || target != _shownBpm || native != _shownNative)
            {
                _shownBpm = target;
                _shownNative = native;
                _tempo.Text = target == 0 ? "— BPM" : target == native ? $"{target} BPM" : $"{native} → {target} BPM";
            }
            long second = state.Position / PlaybackFormat.SampleRate;
            if (trackChanged || second != _shownTime)
            {
                _shownTime = second;
                _time.Text = $"{second / 60}:{second % 60:00}";
            }
            if (Math.Abs(_volume.Value - state.Volume) > .001)
            {
                _updatingVolume = true;
                try { _volume.Value = state.Volume; }
                finally { _updatingVolume = false; }
                _volumeText.Text = $"{state.Volume:P0}";
            }
            if (trackChanged || previous.Position != state.Position || previous.Rate != state.Rate || previous.ActualRate != state.ActualRate)
            {
                _drawable.State = state;
                _wave.Invalidate();
            }
        }
    }

    private sealed class DjVerticalWaveform(bool left) : IDrawable
    {
        internal DjDeckState State;
        private Color _low = Colors.DodgerBlue, _mid = Colors.Cyan, _high = Colors.White, _beat = Colors.Gray, _accent = Colors.Cyan;
        internal void SetTheme(MixerTheme theme)
        {
            _low = theme.Visualization.WaveLow;
            _mid = theme.Visualization.WaveMid;
            _high = theme[MixerColor.Text];
            _beat = theme[MixerColor.Border];
            _accent = theme[MixerColor.Accent];
        }

        // Every deck shares the same 12 seconds of output time. A stretched
        // deck therefore has the same beat spacing as a matched native deck.
        internal long FrameAt(double fraction) => State.Position + (long)Math.Round((fraction - .5) *
            12 * PlaybackFormat.SampleRate * Math.Max(.8, State.IsPlaying ? State.ActualRate : State.Rate));

        public void Draw(ICanvas canvas, RectF bounds)
        {
            if (State.Track is not { } track || bounds.Height <= 0 || bounds.Width <= 0) return;
            var wave = track.Waveform;
            if (wave.FramesPerPoint <= 0) return;
            float axis = left ? bounds.Right - 2 : bounds.Left + 2;
            float available = Math.Max(0, bounds.Width - 4);
            float sign = left ? -1 : 1;
            const int step = 3;
            for (float y = 0; y < bounds.Height; y += step)
            {
                long frame = FrameAt((y + step / 2f) / bounds.Height);
                if (frame < 0 || frame >= wave.TotalFrames) continue;
                long index = frame / wave.FramesPerPoint;
                if ((ulong)index >= (ulong)wave.Points.Count) continue;
                var point = wave.Points[(int)index];
                float peak = float.IsFinite(point.Peak) ? Math.Clamp(point.Peak, 0, 1) : 0;
                float sum = point.Low + point.Mid + point.High;
                if (sum <= 0 || !float.IsFinite(sum)) continue;
                float length = MathF.Sqrt(peak) * available;
                float x = axis;
                DrawBand(_low, length * point.Low / sum);
                DrawBand(_mid, length * point.Mid / sum);
                DrawBand(_high, length * point.High / sum);
                void DrawBand(Color color, float size)
                {
                    if (size <= 0) return;
                    canvas.FillColor = color;
                    canvas.FillRectangle(sign < 0 ? x - size : x, bounds.Y + y, size, step - 1);
                    x += sign * size;
                }
            }
            if (track.EffectiveRhythm is { HasBeatGrid: true } grid)
            {
                long first = FrameAt(0), last = FrameAt(1);
                int i = Array.BinarySearch(grid.BeatFrames, first);
                if (i < 0) i = ~i;
                canvas.StrokeColor = _beat;
                canvas.StrokeSize = 1;
                for (; i < grid.BeatFrames.Length && grid.BeatFrames[i] <= last; i++)
                {
                    float y = bounds.Y + (float)((grid.BeatFrames[i] - first) / (double)Math.Max(1, last - first)) * bounds.Height;
                    canvas.DrawLine(bounds.Left, y, bounds.Right, y);
                }
            }
            canvas.StrokeColor = _accent;
            canvas.StrokeSize = 2;
            canvas.DrawLine(bounds.Left, bounds.Y + bounds.Height / 2, bounds.Right, bounds.Y + bounds.Height / 2);
        }
    }
}
#endif
