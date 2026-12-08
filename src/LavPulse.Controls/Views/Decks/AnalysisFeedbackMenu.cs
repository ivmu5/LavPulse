using Laveyana.Audio.Playback;
using GraphicsFont = Microsoft.Maui.Graphics.Font;

namespace Laveyana.LavPulse.Controls;

/// <summary>One continuous equal-sector wheel. No rectangular buttons or separate list.</summary>
internal sealed class AnalysisFeedbackMenu : Grid
{
    private readonly GraphicsView _surface;
    private readonly WheelDrawable _wheel;
    private readonly string?[][] _details;
    private readonly double[] _from = new double[AnalysisFeedbackReasons.All.Count];
    private int _selected = -1, _highlight = -1;
    private double? _start;
    private bool _moving, _completed, _released;
    internal bool NeedsFrames => _moving;
    internal event Action? AnimationChanged;
    internal event Action? Canceled;
    public event Action<string, string?>? Chosen;
    internal GraphicsView Surface => _surface;

    internal AnalysisFeedbackMenu(bool positive, MixerTheme theme)
    {
        _details = AnalysisFeedbackReasons.All.Select(r => (positive ? r.Positive : r.Negative).Cast<string?>().Prepend(null).ToArray()).ToArray();
        _wheel = new WheelDrawable(positive, theme, _details);
        _surface = new GraphicsView { Drawable = _wheel };
        Children.Add(_surface);
        _surface.SizeChanged += (_, _) => UpdateLayout();
        SemanticProperties.SetDescription(_surface, positive ? "Причины положительной оценки анализа" : "Причины ошибки анализа");
        var pointer = new PointerGestureRecognizer();
        pointer.PointerMoved += (_, e) => { if (e.GetPosition(_surface) is { } p) Hover(p); };
        _surface.GestureRecognizers.Add(pointer);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) => { if (e.GetPosition(_surface) is { } p) Activate(p); };
        _surface.GestureRecognizers.Add(tap);
    }

    private Point? _anchor;
    internal void SetAnchor(Point? anchor)
    {
        if (_anchor == anchor && _wheel.Layout.Radius > 0) return;
        _anchor = anchor;
        UpdateLayout();
    }

    private void UpdateLayout()
    {
        if (_released) return;
        var layout = _anchor is { } center
            ? AnalysisFeedbackWheel.FitWithHeader(_surface.Width, _surface.Height, center.X, center.Y)
            : default;
        _wheel.SetLayout(layout, _surface.Width, _surface.Height);
        _surface.Invalidate();
    }

    // Only visible sectors commit; the angular and radial gaps remain empty.
    private (int Kind, int Index) Hit(Point point)
    {
        var layout = _wheel.Layout;
        if (_anchor is null || _released || !_wheel.HasDrawnLayout || !layout.IsVisible ||
            !(point.X >= 0 && point.X <= _surface.Width && point.Y >= 0 && point.Y <= _surface.Height)) return (-1, -1);
        if (AnalysisFeedbackWheel.IsCenter(layout, point.X, point.Y)) return (0, 0);
        int count = AnalysisFeedbackReasons.All.Count;
        if (_selected >= 0 && _selected == _wheel.DrawnReason)
        {
            double progress = _wheel.DrawnProgress[_selected];
            for (int i = 0; i < _details[_selected].Length; i++)
            {
                var sector = AnalysisFeedbackWheel.Child(layout, _selected, count, i, _details[_selected].Length,
                    progress, i == _wheel.DrawnHighlight ? 1 : 0);
                if (sector.Contains(point.X, point.Y)) return (2, i);
            }
        }
        for (int i = 0; i < count; i++)
            if (AnalysisFeedbackWheel.MainSector(layout, i, count, _wheel.DrawnProgress[i]).Contains(point.X, point.Y))
                return (1, i);
        return (-1, -1);
    }

    internal void Hover(Point point)
    {
        if (_completed) return;
        var hit = Hit(point);
        bool center = hit.Kind == 0;
        bool centerChanged = _wheel.CenterHovered != center;
        _wheel.CenterHovered = center;
        if (center) Select(-1);
        else if (hit.Kind == 1 && hit.Index >= 0) Select(hit.Index);
        int highlight = hit.Kind == 2 ? hit.Index : -1;
        if (_highlight == highlight && !centerChanged) return;
        _highlight = highlight;
        _wheel.Highlight = highlight;
        _surface.Invalidate();
    }

    // Hold commits on release. In persistent right-click mode an explicit tap commits.
    internal void Activate(Point point, bool held = false)
    {
        if (_completed) return;
        var hit = Hit(point);
        if (hit.Kind == 0) Cancel();
        else if (hit.Kind == 1 && hit.Index >= 0)
            Complete(AnalysisFeedbackReasons.All[hit.Index].Id, null);
        else if (hit.Kind == 2 && hit.Index >= 0 && _selected >= 0)
            Complete(AnalysisFeedbackReasons.All[_selected].Id, _details[_selected][hit.Index]);
        else Cancel();
    }

    internal void StopInput() => _completed = true;

    internal void Cancel()
    {
        if (_completed) return;
        _completed = true;
        Canceled?.Invoke();
    }

    private void Complete(string reason, string? detail)
    {
        if (_completed) return;
        _completed = true;
        Chosen?.Invoke(reason, detail);
    }

    private void Select(int index)
    {
        if (_selected == index) return;
        _selected = index;
        _highlight = -1;
        _wheel.Selected = index;
        _wheel.Highlight = -1;
        Array.Copy(_wheel.Progress, _from, _from.Length);
        _start = null;
        _moving = true;
        _surface.Invalidate();
        AnimationChanged?.Invoke();
    }

    internal void Advance(double time)
    {
        if (!_moving || !double.IsFinite(time)) return;
        _start ??= time;
        double t = Math.Clamp((time - _start.Value) / .18, 0, 1);
        double eased = PlayerMotion.Ease(t);
        for (int i = 0; i < _from.Length; i++)
            _wheel.Progress[i] = _from[i] + ((i == _selected ? 1 : 0) - _from[i]) * eased;
        _surface.Invalidate();
        if (t >= 1) { _moving = false; AnimationChanged?.Invoke(); }
    }

    internal void FinishMotion()
    {
        if (_released) return;
        _moving = false;
        for (int i = 0; i < _from.Length; i++) _wheel.Progress[i] = i == _selected ? 1 : 0;
        _surface.Invalidate();
    }

    internal void ReleaseGraphics()
    {
        if (_released) return;
        _released = true;
        _completed = true;
        _moving = false;
        try
        {
            _surface.GestureRecognizers.Clear();
            _surface.Drawable = null;
        }
        finally { _wheel.Dispose(); }
    }

    private sealed class WheelDrawable(bool positive, MixerTheme theme, string?[][] details) : IDrawable, IDisposable
    {
        private readonly Color _base = theme[MixerColor.Overlay];
        private readonly Color _text = theme[MixerColor.Text];
        private readonly Color _border = theme[MixerColor.Border];
        private readonly Color _accent = MixerTheme.Blend(theme[MixerColor.Accent],
            positive ? Color.FromArgb("#54B98C") : Color.FromArgb("#D76E80"), .65f);
        private readonly Dictionary<(string Label, float FontSize), (string[] Glyphs, float[] Widths, float Total)> _measurements = new();
        internal int Selected = -1;
        internal int Highlight = -1;
        internal bool CenterHovered = true;
        internal bool HasDrawnLayout { get; private set; }
        internal int DrawnReason { get; private set; } = -1;
        internal int DrawnHighlight { get; private set; } = -1;
        internal readonly double[] DrawnProgress = new double[AnalysisFeedbackReasons.All.Count];
        internal AnalysisFeedbackWheel.Layout Layout { get; private set; }
        private AnalysisFeedbackWheel.HeaderBounds _header;
        private readonly Dictionary<int, string[]> _lines = new();
        private (int Reason, int Detail, bool Center) _headerKey = (-2, -2, false);
        private string[] _headingLines = [], _descriptionLines = [];

        internal void SetLayout(AnalysisFeedbackWheel.Layout layout, double width, double height)
        {
            var header = AnalysisFeedbackWheel.PlaceHeader(layout, width, height);
            if (layout != Layout)
            {
                HasDrawnLayout = false;
                _lines.Clear();
            }
            if (header != _header) _headerKey = (-2, -2, false);
            Layout = layout;
            _header = header;
        }
        internal readonly double[] Progress = new double[AnalysisFeedbackReasons.All.Count];
        private readonly string[][] _labels = details.Select((items, i) => items.Select(d => CompactLabel(AnalysisFeedbackReasons.All[i].Id, d)).ToArray()).ToArray();
        private readonly RingSectorCache _paths = new(AnalysisFeedbackReasons.All.Count + details.Sum(row => row.Length));
        private bool _disposed;

        public void Draw(ICanvas canvas, RectF rect)
        {
            if (_disposed || !Layout.IsVisible) return;
            int count = AnalysisFeedbackReasons.All.Count;
            // Old fans retract while the new fan expands. The new fan is on top.
            for (int i = 0; i < count; i++)
                if (i != Selected) DrawChildren(i);
            if (Selected >= 0) DrawChildren(Selected);
            for (int i = 0; i < count; i++)
            {
                double p = Progress[i];
                var sector = AnalysisFeedbackWheel.MainSector(Layout, i, count, p);
                Paint(i, sector, p == 0 ? _base : MixerTheme.Blend(_base, _accent, (float)(.27 * p)),
                    AnalysisFeedbackReasons.All[i].Label, ShortReason(AnalysisFeedbackReasons.All[i]),
                    AnalysisFeedbackWheel.MainSector(Layout, i, count, 0), 1, (float)p, i + 1);
            }
            // The thin shared-accent connector occupies only the visual gap,
            // not a selectable region. The original thumb remains visible.
            if (Selected >= 0 && !CenterHovered) DrawConnection(canvas, count);
            if (CenterHovered)
            {
                canvas.StrokeColor = _accent;
                canvas.StrokeSize = 1.8f;
                canvas.DrawCircle((float)Layout.X, (float)Layout.Y, (float)Math.Max(0, Layout.Inner - 1));
            }
            DrawHeader(canvas);
            // A pointer event can arrive between requesting an animation frame
            // and its draw. Only expose the last painted geometry to hit testing.
            Array.Copy(Progress, DrawnProgress, Progress.Length);
            DrawnReason = Selected;
            DrawnHighlight = Highlight;
            HasDrawnLayout = true;

            void DrawChildren(int reason)
            {
                double p = Progress[reason];
                if (p <= AnalysisFeedbackWheel.ChildRevealThreshold) return;
                var labels = _labels[reason];
                int slot = count;
                for (int i = 0; i < reason; i++) slot += _labels[i].Length;
                for (int i = 0; i < labels.Length; i++)
                {
                    bool highlighted = reason == Selected && i == Highlight;
                    var sector = AnalysisFeedbackWheel.Child(Layout, reason, count, i, labels.Length, p, highlighted ? 1 : 0);
                    bool linked = reason == Selected;
                    Paint(slot + i, sector, MixerTheme.Blend(_base, _accent, highlighted ? .56f : linked ? .27f : .14f),
                        AnalysisFeedbackReasons.Label(AnalysisFeedbackReasons.All[reason].Id, details[reason][i]), labels[i],
                        AnalysisFeedbackWheel.Child(Layout, reason, count, i, labels.Length, 1),
                        (float)p, highlighted ? 1 : linked ? .62f : 0, i + 1);
                }
            }

            void Paint(int slot, AnalysisFeedbackWheel.Sector sector, Color fill, string label, string compact,
                AnalysisFeedbackWheel.Sector textBounds, float opacity, float active, int number)
            {
                if (!sector.IsVisible) return;
                Sector(canvas, slot, (float)sector.X, (float)sector.Y, (float)sector.Inner, (float)sector.Outer,
                    sector.Start, sector.End, WithOpacity(fill, opacity),
                    WithOpacity(active == 0 ? _border : active == 1 ? _accent : MixerTheme.Blend(_border, _accent, active), opacity));
                if (!_lines.TryGetValue(slot, out var lines))
                {
                    lines = PrepareLines(canvas, textBounds, label, compact, number);
                    _lines[slot] = lines;
                }
                DrawLines(canvas, sector, lines, opacity);
            }
        }

        // Short visual captions only. Diagnostic reason IDs and their full descriptions remain unchanged.
        private static string ShortReason(AnalysisFeedbackReason reason) => reason.Id switch
        {
            "key" => "Тон.", "structure" => "Стр.", "attacks" => "Уд.", "other" => "Проч.", _ => reason.Label
        };

        private static string CompactLabel(string reason, string? detail) => detail switch
        {
            null => "Общая",
            "half" => "½ BPM",
            "double" => "2× BPM",
            "wrong-tempo" => "Неверный",
            "tempo-change" => "Смена BPM",
            "aligned" => "В такт",
            "stable" => "Стаб.",
            "recovered" => "Восст. фазы",
            "early" => "Раньше",
            "late" => "Позже",
            "drift" => "Дрейф",
            "phase-slip" => "Сдвиг фазы",
            "missing" => reason == "key" ? "Не найдена" : "Пропуски",
            "extra" => "Лишние доли",
            "kick" => "Басовые",
            "missed" => "Пропуски",
            "false-positive" => "Ложные",
            "wrong-accent" => "Акценты",
            "key-change" => "Смена тон.",
            "wrong-key" => "Неверная",
            "wrong-mode" => "Неверный лад",
            "meter" => "Размер",
            "boundaries" => "Границы",
            "missing-section" => "Пропуск",
            "waveform" => "Волна",
            _ => AnalysisFeedbackReasons.Label(reason, detail)
        };

        private static Color WithOpacity(Color color, float opacity) => color.Alpha == opacity ? color : color.WithAlpha(opacity);

        private void Sector(ICanvas canvas, int slot, float x, float y, float inner, float outer, double start, double end, Color fill, Color border)
        {
            var path = _paths.Get(slot, new(x, y, inner, outer, start, end));
            canvas.FillColor = fill; canvas.FillPath(path);
            canvas.StrokeColor = border; canvas.StrokeSize = .8f; canvas.DrawPath(path);
        }

        public void Dispose()
        {
            _disposed = true;
            _measurements.Clear();
            _lines.Clear();
            _paths.Dispose();
        }


        private const float FontSize = AnalysisFeedbackWheel.LabelFontSize;
        private const double LineHeight = AnalysisFeedbackWheel.LabelLineHeight;

        private string[] PrepareLines(ICanvas canvas, AnalysisFeedbackWheel.Sector sector, string label, string compact, int number)
        {
            double thickness = sector.Outer - sector.Inner;
            int maxLines = Math.Clamp((int)Math.Floor((thickness - 3) / LineHeight), 1, 3);
            double center = (sector.Inner + sector.Outer) / 2;
            double span = (sector.End - sector.Start) * Math.Tau * .88;
            foreach (string candidate in new[] { label, compact })
            {
                for (int n = 1; n <= maxLines; n++)
                {
                    double available = (center - (n - 1) * LineHeight / 2) * span;
                    var lines = AnalysisFeedbackWheel.WrapWords(candidate, n, available, value => Measure(canvas, value).Total);
                    if (lines is not null) return lines;
                }
            }
            // Distinct markers are preferable to illegibly small words at
            // very narrow screen corners. The heading carries the full caption.
            string marker = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Measure(canvas, marker).Total <= center * span ? [marker] : [];
        }

        private void DrawLines(ICanvas canvas, AnalysisFeedbackWheel.Sector sector, string[] lines, float opacity)
        {
            if (lines.Length == 0) return;
            double thickness = sector.Outer - sector.Inner;
            if (thickness < lines.Length * LineHeight + 2) return;
            double middle = (sector.Start + sector.End) / 2;
            double span = sector.End - sector.Start;
            double center = (sector.Inner + sector.Outer) / 2;
            // Put the first line visually above the second, including on the
            // lower semicircle where the text direction is reversed.
            double direction = Math.Cos(middle * Math.Tau) < 0 ? -1 : 1;
            for (int i = 0; i < lines.Length; i++)
            {
                float radius = (float)(center + direction * ((lines.Length - 1) / 2d - i) * LineHeight);
                ArcText(canvas, lines[i], (float)sector.X, (float)sector.Y, radius, middle, span, opacity);
            }
        }

        private void DrawConnection(ICanvas canvas, int count)
        {
            double progress = Progress[Selected];
            if (progress < .25) return;
            var parent = AnalysisFeedbackWheel.MainSector(Layout, Selected, count, progress);
            var child = AnalysisFeedbackWheel.Child(Layout, Selected, count, 0, details[Selected].Length, progress);
            double angle = (parent.Start + parent.End) / 2 * Math.Tau;
            double dx = Math.Sin(angle), dy = -Math.Cos(angle);
            double fromX = parent.X + parent.Outer * dx, fromY = parent.Y + parent.Outer * dy;
            double toX = Layout.X + child.Inner * dx, toY = Layout.Y + child.Inner * dy;
            // Do not connect to a fan that was shifted away by a screen edge.
            var last = AnalysisFeedbackWheel.Child(Layout, Selected, count, details[Selected].Length - 1,
                details[Selected].Length, progress);
            if (AnalysisFeedbackWheel.Normalize(angle / Math.Tau - child.Start) > last.End - child.Start) return;
            if ((toX - fromX) * dx + (toY - fromY) * dy <= 0) return;
            canvas.StrokeColor = WithOpacity(_accent, (float)(progress * .85));
            canvas.StrokeSize = 1.5f;
            canvas.DrawLine((float)fromX, (float)fromY, (float)toX, (float)toY);
        }

        private void DrawHeader(ICanvas canvas)
        {
            if (!_header.IsVisible) return;
            var key = (Selected, Highlight, CenterHovered);
            if (_headerKey != key)
            {
                _headerKey = key;
                string title = CenterHovered ? "Отмена" : Selected >= 0 ? AnalysisFeedbackReasons.All[Selected].Label : positive ? "Лайк" : "Дизлайк";
                string description = CenterHovered ? "Нажмите или отпустите в центре" : Selected < 0 ? "Выберите причину" : Highlight < 0
                    ? "Выберите подпричину" : AnalysisFeedbackReasons.Label(AnalysisFeedbackReasons.All[Selected].Id, details[Selected][Highlight]);
                double available = _header.Width - 16;
                _headingLines = AnalysisFeedbackWheel.WrapWords(title, 2, available, text => Measure(canvas, text).Total) ?? [title];
                _descriptionLines = AnalysisFeedbackWheel.WrapWords(description, Math.Max(1, 4 - _headingLines.Length),
                    available, text => Measure(canvas, text).Total) ?? [description];
            }
            float x = (float)_header.X, y = (float)_header.Y, width = (float)_header.Width, height = (float)_header.Height;
            canvas.FillColor = _base;
            canvas.FillRoundedRectangle(x, y, width, height, 9);
            canvas.StrokeColor = _border;
            canvas.StrokeSize = .8f;
            canvas.DrawRoundedRectangle(x, y, width, height, 9);
            canvas.Font = GraphicsFont.Default;
            canvas.FontSize = FontSize;
            float top = y + (height - (float)((_headingLines.Length + _descriptionLines.Length) * LineHeight)) / 2;
            canvas.FontColor = _accent;
            foreach (string line in _headingLines) DrawLine(line);
            canvas.FontColor = _text;
            foreach (string line in _descriptionLines) DrawLine(line);

            void DrawLine(string line)
            {
                canvas.DrawString(line, x + 8, top, width - 16, (float)LineHeight,
                    HorizontalAlignment.Center, VerticalAlignment.Center);
                top += (float)LineHeight;
            }
        }

        private (string[] Glyphs, float[] Widths, float Total) Measure(ICanvas canvas, string label)
        {
            var key = (label, FontSize);
            if (_measurements.TryGetValue(key, out var measure)) return measure;
            if (_measurements.Count >= 512) _measurements.Clear();
            int[] elements = System.Globalization.StringInfo.ParseCombiningCharacters(label);
            var glyphs = new string[elements.Length];
            var advances = new float[elements.Length];
            float sum = 0;
            for (int i = 0; i < elements.Length; i++)
            {
                int end = i + 1 == elements.Length ? label.Length : elements[i + 1];
                glyphs[i] = label[elements[i]..end];
                advances[i] = Math.Max(FontSize * .20f, canvas.GetStringSize(glyphs[i], GraphicsFont.Default, FontSize).Width);
                sum += advances[i];
            }
            measure = (glyphs, advances, sum);
            _measurements[key] = measure;
            return measure;
        }

        // Every glyph follows the tangent, at the same font size in both rings.
        private void ArcText(ICanvas canvas, string label, float x, float y, float radius,
            double middle, double span, float opacity)
        {
            if (radius <= 0 || opacity <= 0) return;
            var measure = Measure(canvas, label);
            if (measure.Total <= 0 || measure.Total > Math.Tau * radius * span * .88) return;
            canvas.Font = GraphicsFont.Default;
            canvas.FontSize = FontSize;
            canvas.FontColor = WithOpacity(_text, opacity);
            double centerAngle = middle * Math.Tau;
            double direction = Math.Cos(centerAngle) < 0 ? -1 : 1;
            double cursor = -measure.Total / 2;
            for (int i = 0; i < measure.Widths.Length; i++)
            {
                float width = measure.Widths[i];
                double a = centerAngle + direction * (cursor + width / 2) / radius;
                cursor += width;
                if (string.IsNullOrWhiteSpace(measure.Glyphs[i])) continue;
                float px = x + radius * (float)Math.Sin(a), py = y - radius * (float)Math.Cos(a);
                canvas.SaveState();
                canvas.Translate(px, py);
                canvas.Rotate((float)(a * 180 / Math.PI + (direction < 0 ? 180 : 0)));
                canvas.DrawString(measure.Glyphs[i], -width, -FontSize, width * 2, FontSize * 2,
                    HorizontalAlignment.Center, VerticalAlignment.Center);
                canvas.RestoreState();
            }
        }
    }
}
