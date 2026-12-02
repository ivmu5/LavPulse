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
    private bool _moving, _completed;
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
        if (_surface.Width <= 0 || _surface.Height <= 0) return;
        _wheel.Layout = _anchor is { } center
            ? AnalysisFeedbackWheel.Fit(_surface.Width, _surface.Height, center.X, center.Y)
            : default;
        _surface.Invalidate();
    }

    // Only visible sectors commit; the angular and radial gaps remain empty.
    private (int Kind, int Index) Hit(Point point)
    {
        var layout = _wheel.Layout;
        if (layout.Radius <= 0) return (-1, -1);
        double dx = point.X - layout.X, dy = point.Y - layout.Y;
        if (dx * dx + dy * dy < layout.Inner * layout.Inner) return (0, 0);
        int count = AnalysisFeedbackReasons.All.Count;
        if (_selected >= 0)
        {
            double progress = _wheel.Progress[_selected];
            for (int i = 0; i < _details[_selected].Length; i++)
            {
                var sector = AnalysisFeedbackWheel.Child(layout, _selected, count, i, _details[_selected].Length,
                    progress, i == _highlight ? 1 : 0);
                if (sector.Contains(point.X, point.Y)) return (2, i);
            }
        }
        for (int i = 0; i < count; i++)
            if (AnalysisFeedbackWheel.MainSector(layout, i, count, _wheel.Progress[i]).Contains(point.X, point.Y))
                return (1, i);
        return (-1, -1);
    }

    internal void Hover(Point point)
    {
        if (_completed) return;
        var hit = Hit(point);
        if (hit.Kind == 1 && hit.Index >= 0) Select(hit.Index);
        int highlight = hit.Kind == 2 ? hit.Index : -1;
        if (_highlight == highlight) return;
        _highlight = highlight;
        _wheel.Highlight = highlight;
        _surface.Invalidate();
    }

    // Hold commits on release. In persistent right-click mode an explicit tap commits.
    internal void Activate(Point point, bool held = false)
    {
        if (_completed) return;
        var hit = Hit(point);
        if (hit.Kind == 0) { if (held) Cancel(); else Complete("overall", null); }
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
        if (!_moving) return;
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
        _moving = false;
        for (int i = 0; i < _from.Length; i++) _wheel.Progress[i] = i == _selected ? 1 : 0;
        _surface.Invalidate();
    }

    internal void ReleaseGraphics()
    {
        _surface.Drawable = null;
        _wheel.Dispose();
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
        internal AnalysisFeedbackWheel.Layout Layout;
        internal readonly double[] Progress = new double[AnalysisFeedbackReasons.All.Count];
        private readonly string[][] _labels = details.Select((items, i) => items.Select(d => CompactLabel(AnalysisFeedbackReasons.All[i].Id, d)).ToArray()).ToArray();
        private readonly RingSectorCache _paths = new(AnalysisFeedbackReasons.All.Count + details.Sum(row => row.Length));
        private bool _disposed;

        public void Draw(ICanvas canvas, RectF rect)
        {
            if (_disposed || Layout.Radius <= 0 || Layout.Span <= 0) return;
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
                    Layout.Span < .8 ? ShortReason(AnalysisFeedbackReasons.All[i]) : AnalysisFeedbackReasons.All[i].Label, 11, 1, (float)p);
            }
            // The hole is deliberately not painted: the real thumb button remains visible.

            void DrawChildren(int reason)
            {
                double p = Progress[reason];
                if (p <= .015) return;
                var labels = _labels[reason];
                int slot = count;
                for (int i = 0; i < reason; i++) slot += _labels[i].Length;
                for (int i = 0; i < labels.Length; i++)
                {
                    bool highlighted = reason == Selected && i == Highlight;
                    var sector = AnalysisFeedbackWheel.Child(Layout, reason, count, i, labels.Length, p, highlighted ? 1 : 0);
                    Paint(slot + i, sector, MixerTheme.Blend(_base, _accent, highlighted ? .42f : .14f),
                        labels[i], 9.5f, (float)p, highlighted ? 1 : 0);
                }
            }

            void Paint(int slot, AnalysisFeedbackWheel.Sector sector, Color fill, string label, float font, float opacity, float active)
            {
                if (sector.Outer <= sector.Inner || sector.End <= sector.Start) return;
                Sector(canvas, slot, (float)sector.X, (float)sector.Y, (float)sector.Inner, (float)sector.Outer,
                    sector.Start, sector.End, WithOpacity(fill, opacity),
                    WithOpacity(active == 0 ? _border : active == 1 ? _accent : MixerTheme.Blend(_border, _accent, active), opacity));
                ArcText(canvas, label, (float)sector.X, (float)sector.Y, (float)((sector.Inner + sector.Outer) / 2),
                    (sector.Start + sector.End) / 2, sector.End - sector.Start,
                    Math.Min(font, (float)(font * Math.Max(.75, Layout.Scale))), opacity);
            }
        }

        // Short visual captions only. Diagnostic reason IDs and their full descriptions remain unchanged.
        private static string ShortReason(AnalysisFeedbackReason reason) => reason.Id switch
        {
            "key" => "Тон.", "structure" => "Структ.", "other" => "Прочее", _ => reason.Label
        };

        private static string CompactLabel(string reason, string? detail) => detail switch
        {
            null => "Общая",
            "half" => "½ BPM",
            "double" => "2× BPM",
            "wrong-tempo" => "Неверный",
            "tempo-change" => "Смена BPM",
            "aligned" => "В такт",
            "stable" => "Стабильная",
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
            _paths.Dispose();
        }

        // Every glyph follows the tangent. In the lower semicircle reverse the
        // travel direction so the word reads left-to-right rather than upside-down.
        private void ArcText(ICanvas canvas, string label, float x, float y, float radius,
            double middle, double span, float fontSize, float opacity)
        {
            if (radius <= 0 || opacity <= 0) return;
            canvas.Font = GraphicsFont.Default;
            float available = (float)(Math.Tau * radius * span * .88);
            var key = (label, fontSize);
            if (!_measurements.TryGetValue(key, out var measure))
            {
                if (_measurements.Count >= 128) _measurements.Clear();
                int[] elements = System.Globalization.StringInfo.ParseCombiningCharacters(label);
                var glyphs = new string[elements.Length];
                var advances = new float[elements.Length];
                float sum = 0;
                for (int i = 0; i < elements.Length; i++)
                {
                    int end = i + 1 == elements.Length ? label.Length : elements[i + 1];
                    glyphs[i] = label[elements[i]..end];
                    advances[i] = Math.Max(fontSize * .20f, canvas.GetStringSize(glyphs[i], GraphicsFont.Default, fontSize).Width);
                    sum += advances[i];
                }
                measure = (glyphs, advances, sum);
                _measurements[key] = measure;
            }
            var widths = measure.Widths;
            float total = measure.Total;
            if (total <= 0) return;
            float scale = Math.Min(1, available / total);
            fontSize *= scale; total *= scale;
            canvas.FontSize = fontSize;
            canvas.FontColor = WithOpacity(_text, opacity);
            double centerAngle = middle * Math.Tau;
            double direction = Math.Cos(centerAngle) < 0 ? -1 : 1;
            double cursor = -total / 2;
            for (int i = 0; i < widths.Length; i++)
            {
                float width = widths[i] * scale;
                double a = centerAngle + direction * (cursor + width / 2) / radius;
                cursor += width;
                if (string.IsNullOrWhiteSpace(measure.Glyphs[i])) continue;
                float px = x + radius * (float)Math.Sin(a), py = y - radius * (float)Math.Cos(a);
                canvas.SaveState();
                canvas.Translate(px, py);
                canvas.Rotate((float)(a * 180 / Math.PI + (direction < 0 ? 180 : 0)));
                canvas.DrawString(measure.Glyphs[i], -width, -fontSize, width * 2, fontSize * 2,
                    HorizontalAlignment.Center, VerticalAlignment.Center);
                canvas.RestoreState();
            }
        }
    }
}
