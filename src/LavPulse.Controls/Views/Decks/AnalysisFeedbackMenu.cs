using Laveyana.Audio.Playback;
using GraphicsFont = Microsoft.Maui.Graphics.Font;

namespace Laveyana.LavPulse.Controls;

/// <summary>One continuous equal-sector wheel. No rectangular buttons or separate list.</summary>
internal sealed class AnalysisFeedbackMenu : Grid
{
    private readonly GraphicsView _surface;
    private readonly WheelDrawable _wheel;
    private readonly bool _positive;
    private string?[] _details = [];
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
        _positive = positive;
        _wheel = new WheelDrawable(positive, theme);
        _surface = new GraphicsView { Drawable = _wheel };
        Children.Add(_surface);
        SemanticProperties.SetDescription(_surface, positive ? "Причины положительной оценки анализа" : "Причины ошибки анализа");
        var pointer = new PointerGestureRecognizer();
        pointer.PointerMoved += (_, e) => { if (e.GetPosition(_surface) is { } p) Hover(p); };
        _surface.GestureRecognizers.Add(pointer);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) => { if (e.GetPosition(_surface) is { } p) Activate(p); };
        _surface.GestureRecognizers.Add(tap);
    }

    // Draw and hit-test use exactly the same geometry, including the animated fan radius.
    private (int Kind, int Index) Hit(Point point)
    {
        double radius = Math.Min(_surface.Width, _surface.Height) / 2 - 3;
        if (!(radius > 0)) return (-1, -1);
        double x = point.X - _surface.Width / 2, y = point.Y - _surface.Height / 2;
        double r = Math.Sqrt(x * x + y * y) / radius;
        double turn = AnalysisFeedbackWheel.Normalize(Math.Atan2(x, -y) / Math.Tau);
        if (r <= .31) return (0, 0);
        if (r <= .66)
            return (1, AnalysisFeedbackWheel.Hit(turn, AnalysisFeedbackReasons.All.Count));
        if (_selected >= 0 && r <= .66 + .34 * _wheel.Progress)
        {
            var fan = AnalysisFeedbackWheel.DetailFan(_selected, AnalysisFeedbackReasons.All.Count, _details.Length);
            int i = AnalysisFeedbackWheel.Hit(turn, _details.Length, fan.Start, fan.Span);
            if (i >= 0) return (2, i);
        }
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
    internal void Activate(Point point)
    {
        if (_completed) return;
        var hit = Hit(point);
        if (hit.Kind == 0) Complete("overall", null);
        else if (hit.Kind == 1 && hit.Index >= 0)
            Complete(AnalysisFeedbackReasons.All[hit.Index].Id, null);
        else if (hit.Kind == 2 && hit.Index >= 0 && _selected >= 0)
            Complete(AnalysisFeedbackReasons.All[_selected].Id, _details[hit.Index]);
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
        var reason = AnalysisFeedbackReasons.All[index];
        _details = [null, .. (_positive ? reason.Positive : reason.Negative)];
        _wheel.Selected = index;
        _wheel.Highlight = -1;
        _wheel.Labels = _details.Select(d => AnalysisFeedbackReasons.Label(reason.Id, d)).ToArray();
        _wheel.Progress = 0;
        _start = null;
        _moving = true;
        _surface.Invalidate();
        AnimationChanged?.Invoke();
    }

    internal void Advance(double time)
    {
        if (!_moving) return;
        _start ??= time;
        double t = Math.Clamp((time - _start.Value) / .16, 0, 1);
        _wheel.Progress = PlayerMotion.Ease(t);
        _surface.Invalidate();
        if (t >= 1) { _moving = false; AnimationChanged?.Invoke(); }
    }

    internal void FinishMotion()
    {
        _moving = false;
        _wheel.Progress = 1;
        _surface.Invalidate();
    }

    private sealed class WheelDrawable(bool positive, MixerTheme theme) : IDrawable
    {
        private readonly Color _base = theme[MixerColor.Overlay];
        private readonly Color _text = theme[MixerColor.Text];
        private readonly Color _border = theme[MixerColor.Border];
        private readonly Color _accent = theme[MixerColor.Accent];
        private readonly Dictionary<(string Label, float FontSize), (string[] Glyphs, float[] Widths, float Total)> _measurements = new();
        internal int Selected = -1;
        internal int Highlight = -1;
        internal string[] Labels = [];
        internal double Progress;

        public void Draw(ICanvas canvas, RectF rect)
        {
            float radius = Math.Min(rect.Width, rect.Height) / 2 - 3;
            if (radius <= 0) return;
            float x = rect.Width / 2, y = rect.Height / 2;
            float inner = radius * .31f, main = radius * .66f;
            canvas.FillColor = _base;
            canvas.FillCircle(x, y, inner);
            canvas.StrokeColor = _border; canvas.StrokeSize = 1;
            canvas.DrawCircle(x, y, inner);
            int count = AnalysisFeedbackReasons.All.Count;
            for (int i = 0; i < count; i++)
            {
                double a = (double)i / count, b = (double)(i + 1) / count;
                bool selected = i == Selected;
                Sector(canvas, x, y, inner, main, a, b,
                    selected ? MixerTheme.Blend(_base, _accent, .24f) : _base);
                ArcText(canvas, AnalysisFeedbackReasons.All[i].Label, x, y, (inner + main) / 2,
                    (a + b) / 2, b - a, Math.Clamp(radius * .085f, 9, 17), 1);
            }
            if (Selected >= 0 && Progress > 0 && Labels.Length > 0)
            {
                var fan = AnalysisFeedbackWheel.DetailFan(Selected, count, Labels.Length);
                float outer = main + (radius - main) * (float)Progress;
                for (int i = 0; i < Labels.Length; i++)
                {
                    double a = fan.Start + fan.Span * i / Labels.Length;
                    double b = fan.Start + fan.Span * (i + 1) / Labels.Length;
                    Sector(canvas, x, y, main, outer, a, b, i == Highlight
                        ? MixerTheme.Blend(_base, _accent, .35f) : MixerTheme.Blend(_base, _accent, .09f));
                    ArcText(canvas, Labels[i], x, y, (main + outer) / 2, (a + b) / 2, b - a,
                        Math.Clamp(radius * .067f, 8, 14), (float)Progress);
                }
            }
            canvas.Font = GraphicsFont.Default;
            canvas.FontColor = _text;
            canvas.FontSize = Math.Clamp(inner * .24f, 10, 17);
            canvas.DrawString(positive ? "Лайк" : "Дизлайк", x - inner, y - 14, inner * 2, 28,
                HorizontalAlignment.Center, VerticalAlignment.Center);
            if (Selected >= 0)
            {
                canvas.FontSize = Math.Clamp(inner * .16f, 8, 11);
                canvas.DrawString(AnalysisFeedbackReasons.All[Selected].Label, x - inner, y + 10, inner * 2, 18,
                    HorizontalAlignment.Center, VerticalAlignment.Center);
            }
        }

        private void Sector(ICanvas canvas, float x, float y, float inner, float outer, double start, double end, Color fill)
        {
            var path = new PathF();
            int steps = Math.Max(3, (int)Math.Ceiling((end - start) * 144));
            for (int i = 0; i <= steps; i++)
            {
                double a = (start + (end - start) * i / steps) * Math.Tau;
                float px = x + outer * (float)Math.Sin(a), py = y - outer * (float)Math.Cos(a);
                if (i == 0) path.MoveTo(px, py); else path.LineTo(px, py);
            }
            for (int i = steps; i >= 0; i--)
            {
                double a = (start + (end - start) * i / steps) * Math.Tau;
                path.LineTo(x + inner * (float)Math.Sin(a), y - inner * (float)Math.Cos(a));
            }
            path.Close();
            canvas.FillColor = fill; canvas.FillPath(path);
            canvas.StrokeColor = _border; canvas.StrokeSize = 1; canvas.DrawPath(path);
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
                var glyphs = new string[label.Length];
                var advances = new float[label.Length];
                float sum = 0;
                for (int i = 0; i < label.Length; i++)
                {
                    glyphs[i] = label[i].ToString();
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
            canvas.FontColor = _text.WithAlpha(opacity);
            double centerAngle = middle * Math.Tau;
            double direction = Math.Cos(centerAngle) < 0 ? -1 : 1;
            double cursor = -total / 2;
            for (int i = 0; i < label.Length; i++)
            {
                float width = widths[i] * scale;
                double a = centerAngle + direction * (cursor + width / 2) / radius;
                cursor += width;
                if (char.IsWhiteSpace(label[i])) continue;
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
