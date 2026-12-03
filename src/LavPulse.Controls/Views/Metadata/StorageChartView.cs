using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

/// <summary>One graphics surface; main ring is proportional to known bytes.
/// Outer ring zooms into the selected partition rather than inflating tiny main slices.
/// No frame source is owned by this control.</summary>
internal sealed class StorageChartView : VerticalStackLayout
{
    private readonly GraphicsView _graphic;
    private readonly Label _name = MixerStyle.RoleLabel("", MixerTextRole.Section);
    private readonly Label _size = MixerStyle.RoleLabel("", MixerTextRole.Title);
    private readonly Label _categorySize = MixerStyle.RoleLabel("", MixerTextRole.Body, MixerColor.Muted);
    private readonly Label _percent = MixerStyle.Label("", 11, MixerColor.Muted);
    private readonly VerticalStackLayout _center;
    private readonly VerticalStackLayout _children = new() { Spacing = 3 };
    private readonly TrackStorageReport _report;
    private readonly TrackStorageSlice[] _slices;
    private readonly RingDrawable _ring;
    private readonly Button[] _buttons;
    private readonly Color[] _colors;
    private TrackStorageSlice? _selected, _detail;
    private double _progress, _from;
    private double? _start;
    private bool _moving;
    internal bool NeedsFrames => _moving;
    internal event Action? AnimationChanged;

    internal StorageChartView(TrackStorageReport report, MixerTheme theme)
    {
        _report = report; _slices = TrackStorageChart.Build(report);
        _colors = [theme.Visualization.Accent, theme.Visualization.Alternate, theme.Visualization.WaveLow, theme.Visualization.WaveMid];
        _ring = new RingDrawable(_slices, _colors, theme[MixerColor.Border]);
        _graphic = new GraphicsView { Drawable = _ring, HeightRequest = 300 };
        SemanticProperties.SetDescription(_graphic, "Размер аудио и данных. Выберите долю или соответствующую строку ниже.");
        var chart = new Grid();
        chart.Children.Add(_graphic);
        foreach (var label in new[] { _name, _size, _percent })
        {
            label.HorizontalTextAlignment = TextAlignment.Center;
            label.LineBreakMode = LineBreakMode.WordWrap;
        }
        _center = new VerticalStackLayout { InputTransparent = true, Spacing = 2,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            Children = { _name, _size, _percent } };
        chart.Children.Add(_center);
        chart.SizeChanged += (_, _) => _center.WidthRequest = Math.Max(55, Math.Min(chart.Width, chart.Height) * .36);
        var pointer = new PointerGestureRecognizer();
        pointer.PointerMoved += (_, e) => { if (e.GetPosition(_graphic) is { } p) Hit(p); };
        _graphic.GestureRecognizers.Add(pointer);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) => { if (e.GetPosition(_graphic) is { } p) Hit(p); };
        _graphic.GestureRecognizers.Add(tap);

        Spacing = 6;
        var legend = new VerticalStackLayout { Spacing = 5 };
        var layout = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(0)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            RowSpacing = 8
        };
        layout.Add(chart);
        layout.Add(legend, row: 1);
        Children.Add(layout);
        bool hasLegendColumn = false;
        layout.SizeChanged += (_, _) =>
        {
            double width = layout.Width;
            if (width <= 0) return;
            bool next = width >= 620;
            if (next != hasLegendColumn)
            {
                hasLegendColumn = next;
                layout.ColumnDefinitions[0].Width = next ? new GridLength(.48, GridUnitType.Star) : GridLength.Star;
                layout.ColumnDefinitions[1].Width = next ? new GridLength(.52, GridUnitType.Star) : new GridLength(0);
                layout.ColumnSpacing = next ? 14 : 0;
                Grid.SetColumn(legend, next ? 1 : 0);
                Grid.SetRow(legend, next ? 0 : 1);
            }
            double height = Math.Clamp(width * (next ? .48 : .88), 195, 300);
            if (Math.Abs(_graphic.HeightRequest - height) > 1) _graphic.HeightRequest = height;
        };
        var summary = MixerStyle.RoleLabel("Основное кольцо — доли общего объёма. Внешнее кольцо — состав выбранной доли.",
            MixerTextRole.Hint);
        legend.Add(summary);
        var clear = MixerStyle.Button("Весь трек");
        clear.Clicked += (_, _) => Select(null);
        legend.Add(clear);
        _buttons = new Button[_slices.Length];
        for (int i = 0; i < _slices.Length; i++)
        {
            int index = i; var slice = _slices[index];
            var button = MixerStyle.Button(slice.Name + " · " + PlayerView.Bytes(index == 0 ? report.AudioBytes : slice.Bytes));
            button.FontSize = 12; button.MinimumHeightRequest = MixerStyle.IsPhone ? 44 : 36;
            button.Clicked += (_, _) => Select(slice);
            var row = new Grid { ColumnDefinitions = [new(10), new(GridLength.Star)], ColumnSpacing = 6 };
            row.Add(new BoxView { Color = _colors[index], WidthRequest = 10, HeightRequest = 10, VerticalOptions = LayoutOptions.Center });
            row.Add(button, 1); legend.Add(row); _buttons[index] = button;
        }
        legend.Add(_categorySize);
        legend.Add(_children);
        UpdateCenter();
    }

    private void Hit(Point p)
    {
        var g = _ring.Geometry;
        double x = p.X - g.X, y = p.Y - g.Y, r = Math.Sqrt(x * x + y * y);
        double turn = Math.Atan2(x, -y) / Math.Tau;
        if (r <= g.Inner) return;
        if (r <= g.MainOuter)
        {
            int hit = TrackStorageChart.Hit(_ring.Main, turn);
            if (hit >= 0) Select(_ring.Main[hit].Slice);
        }
        else if (_selected is not null && r >= g.DetailInner && r <= g.DetailInner + (g.DetailOuter - g.DetailInner) * _progress)
        {
            int hit = TrackStorageChart.Hit(_ring.Details, turn);
            if (hit >= 0) SelectDetail(_ring.Details[hit].Slice);
        }
    }

    private void Select(TrackStorageSlice? slice)
    {
        if (ReferenceEquals(_selected, slice))
        {
            if (_detail is not null) { _detail = null; UpdateCenter(); }
            return;
        }
        _selected = slice; _detail = null;
        _ring.SetSelected(slice);
        _children.Children.Clear();
        for (int i = 0; i < _buttons.Length; i++)
            MixerStyle.UseColor(_buttons[i], BackgroundColorProperty, ReferenceEquals(_slices[i], slice) ? MixerColor.Selected : MixerColor.Button);
        if (slice is not null)
        {
            _children.Add(MixerStyle.Label("Состав: " + slice.Name, 14, bold: true));
            if (slice.Children.Length == 0) _children.Add(MixerStyle.Label("Отдельные файлы или подразделы отсутствуют.", 12, MixerColor.Muted));
            foreach (var part in slice.Children)
            {
                var button = MixerStyle.Button(part.Name + " · " + PlayerView.Bytes(part.Bytes));
                button.FontSize = 12; button.MinimumHeightRequest = MixerStyle.IsPhone ? 44 : 34;
                button.Clicked += (_, _) => SelectDetail(part);
                _children.Add(button);
            }
        }
        _from = 0; _progress = 0; _start = null;
        _moving = _ring.Details.Length > 0;
        _ring.Progress = 0;
        UpdateCenter();
        _graphic.Invalidate();
        AnimationChanged?.Invoke();
    }

    private void SelectDetail(TrackStorageSlice part)
    {
        if (ReferenceEquals(_detail, part)) return;
        _detail = part; UpdateCenter();
    }

    private void UpdateCenter()
    {
        var current = _detail ?? _selected;
        _name.Text = current?.Name ?? (_report.TotalBytes.HasValue ? "Весь трек" : "Известный объём");
        long known = _slices.Sum(s => s.Bytes);
        long? value = current is null ? known : ReferenceEquals(current, _slices[0]) ? _report.AudioBytes : current.Bytes;
        _size.Text = PlayerView.Bytes(value);
        _categorySize.Text = current is null ? "" : $"{current.Name} · {_size.Text}";
        _categorySize.IsVisible = current is not null;
        long denominator = _detail is not null && _selected is not null ? _selected.Bytes : known;
        _percent.Text = current is null ? (_report.Partial || !_report.TotalBytes.HasValue ? "Неполные данные" : "100%") :
            value.HasValue && denominator > 0 ? $"{(double)value.Value / denominator:P1}" + (_detail is not null ? " раздела" : "") : "";
    }

    internal void Advance(double time)
    {
        if (!_moving) return;
        _start ??= time;
        double t = Math.Clamp((time - _start.Value) / .20, 0, 1);
        _progress = _from + (1 - _from) * PlayerMotion.Ease(t);
        _ring.Progress = _progress;
        _graphic.Invalidate();
        if (t >= 1) { _moving = false; AnimationChanged?.Invoke(); }
    }

    internal void FinishMotion()
    {
        _moving = false; _progress = 1; _ring.Progress = 1; _graphic.Invalidate();
    }

    internal void ReleaseGraphics()
    {
        _graphic.Drawable = null;
        _ring.Dispose();
    }

    private sealed class RingDrawable : IDrawable, IDisposable
    {
        private readonly TrackStorageSlice[] _slices;
        private readonly Color[] _colors;
        private readonly Color _border;
        private TrackStorageSlice? _selected;
        private PathF[] _mainPaths = [];
        private PathF[] _detailPaths = [];
        private bool _disposed;
        private float _width, _height;
        public TrackStorageArc[] Main { get; }
        public TrackStorageArc[] Details { get; private set; } = [];
        public double Progress { get; set; }
        internal (float X, float Y, float Inner, float MainOuter, float DetailInner, float DetailOuter) Geometry { get; private set; }
        internal RingDrawable(TrackStorageSlice[] slices, Color[] colors, Color border)
        { _slices = slices; _colors = colors; _border = border; Main = TrackStorageChart.Arcs(slices); }
        internal void SetSelected(TrackStorageSlice? slice)
        {
            _selected = slice;
            Details = TrackStorageChart.Arcs(slice?.Children ?? []);
            ClearPaths(ref _detailPaths);
        }
        public void Draw(ICanvas canvas, RectF rect)
        {
            if (_disposed) return;
            float radius = Math.Min(rect.Width, rect.Height) / 2 - 5;
            if (radius <= 0) return;
            float x = rect.Width / 2, y = rect.Height / 2;
            Geometry = (x, y, radius * .42f, radius * .72f, radius * .76f, radius);
            var g = Geometry;
            if (_width != rect.Width || _height != rect.Height || _mainPaths.Length != Main.Length)
            {
                _width = rect.Width;
                _height = rect.Height;
                ClearPaths(ref _detailPaths);
                ClearPaths(ref _mainPaths);
                _mainPaths = Main.Select(arc => MakePath(x, y, g.Inner, g.MainOuter, arc)).ToArray();
            }
            canvas.StrokeSize = 1; canvas.StrokeColor = _border;
            canvas.DrawCircle(x, y, g.MainOuter); canvas.DrawCircle(x, y, g.Inner);
            for (int i = 0; i < Main.Length; i++)
            {
                var arc = Main[i];
                Color color = _colors[Array.IndexOf(_slices, arc.Slice)];
                if (_selected is not null && !ReferenceEquals(_selected, arc.Slice)) color = color.WithAlpha(.42f);
                canvas.FillColor = color; canvas.FillPath(_mainPaths[i]);
            }
            if (_selected is null || Progress <= 0) return;
            Color parent = _colors[Array.IndexOf(_slices, _selected)];
            float outer = g.DetailInner + (g.DetailOuter - g.DetailInner) * (float)Progress;
            if (Progress >= 1 && _detailPaths.Length != Details.Length)
                _detailPaths = Details.Select(arc => MakePath(x, y, g.DetailInner, g.DetailOuter, arc)).ToArray();
            for (int i = 0; i < Details.Length; i++)
            {
                Color color = MixerTheme.Blend(parent, _colors[(i + 1) % _colors.Length], .30f + .12f * (i % 3));
                canvas.FillColor = color.WithAlpha((float)Progress);
                if (Progress >= 1) canvas.FillPath(_detailPaths[i]);
                else
                {
                    using var path = MakePath(x, y, g.DetailInner, outer, Details[i]);
                    canvas.FillPath(path);
                }
            }
        }

        private static PathF MakePath(float x, float y, float inner, float outer, TrackStorageArc arc) =>
            RingSectorPath.Build(x, y, inner, outer, arc.Start, arc.End, samplesPerTurn: 96, minimum: 2);

        private static void ClearPaths(ref PathF[] paths)
        {
            foreach (var path in paths) path.Dispose();
            paths = [];
        }

        public void Dispose()
        {
            _disposed = true;
            ClearPaths(ref _mainPaths);
            ClearPaths(ref _detailPaths);
        }
    }
}
