using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

/// <summary>Six radial reason buttons. Hover or tap reveals the second level on the selected side.
/// Narrow screens keep the reason ring and put the second level below it.</summary>
internal sealed class AnalysisFeedbackMenu : Grid
{
    private readonly AbsoluteLayout _ring = new();
    private readonly Microsoft.Maui.Controls.Shapes.Ellipse _circle = new() { StrokeThickness = 1, InputTransparent = true };
    private readonly VerticalStackLayout _details = new() { Spacing = 4 };
    private readonly ScrollView _detailScroll;
    private readonly Label _label = MixerStyle.Label("", 13, bold: true);
    private readonly Button[] _reasons;
    private readonly Button _overall;
    private readonly bool _positive;
    private int _selected = -1;
    private double? _start;
    private bool _moving;
    internal bool NeedsFrames => _moving;
    internal event Action? AnimationChanged;
    public event Action<string, string?>? Chosen;

    internal AnalysisFeedbackMenu(bool positive)
    {
        _positive = positive;
        Children.Add(_ring);
        _circle.Stroke = new SolidColorBrush(MixerTheme.Default[MixerColor.Border]);
        _ring.Children.Add(_circle);
        _overall = MixerStyle.Button(positive ? "Лайк" : "Дизлайк");
        _overall.Clicked += (_, _) => Chosen?.Invoke("overall", null);
        _overall.MinimumHeightRequest = 32; _overall.CornerRadius = 18; _overall.FontSize = 12;
        _ring.Children.Add(_overall);
        _reasons = AnalysisFeedbackReasons.All.Select((reason, i) =>
        {
            var button = MixerStyle.Button(reason.Label);
            button.FontSize = 12; button.Padding = new Thickness(3); button.MinimumHeightRequest = 32;
            button.CornerRadius = 18;
            var pointer = new PointerGestureRecognizer();
            pointer.PointerEntered += (_, _) => Select(i);
            button.GestureRecognizers.Add(pointer);
            button.Clicked += (_, _) => Select(i);
            SemanticProperties.SetDescription(button, reason.Label + ": причины оценки");
            _ring.Children.Add(button);
            return button;
        }).ToArray();
        _detailScroll = new ScrollView { Content = _details, IsVisible = false };
        _ring.Children.Add(_detailScroll);
        SizeChanged += (_, _) => ArrangeMenu();
    }

    private void Select(int index)
    {
        if (_selected == index) return;
        _selected = index;
        var reason = AnalysisFeedbackReasons.All[index];
        _details.Children.Clear();
        _label.Text = reason.Label;
        _details.Children.Add(_label);
        foreach (var detail in (_positive ? reason.Positive : reason.Negative).Cast<string?>().Prepend(null))
        {
            var value = detail;
            var button = MixerStyle.Button(AnalysisFeedbackReasons.Label(reason.Id, value));
            button.FontSize = 12;
            button.Padding = new Thickness(4);
            button.MinimumHeightRequest = 34;
            button.HeightRequest = 34;
            button.Clicked += (_, _) => Chosen?.Invoke(reason.Id, value);
            _details.Children.Add(button);
        }
        for (int i = 0; i < _reasons.Length; i++)
            MixerStyle.UseColor(_reasons[i], BackgroundColorProperty, i == index ? MixerColor.Selected : MixerColor.Button);
        _detailScroll.IsVisible = true;
        _detailScroll.Opacity = 0;
        _detailScroll.Scale = .96;
        _start = null; _moving = true;
        ArrangeMenu();
        AnimationChanged?.Invoke();
    }

    internal void Advance(double time)
    {
        if (!_moving) return;
        _start ??= time;
        double t = Math.Clamp((time - _start.Value) / .14, 0, 1);
        double progress = PlayerMotion.Ease(t);
        _detailScroll.Opacity = progress;
        _detailScroll.Scale = .96 + .04 * progress;
        if (t >= 1) { FinishMotion(); AnimationChanged?.Invoke(); }
    }

    internal void FinishMotion()
    {
        _moving = false; _detailScroll.Opacity = _detailScroll.Scale = 1;
    }

    private void ArrangeMenu()
    {
        double w = Width, h = Height;
        if (w <= 0 || h <= 0) return;
        bool wide = w >= 540 && h >= 250;
        // In extremely short windows use a compact two-level menu without clipping reasons.
        _circle.IsVisible = h >= 220 && w >= 220;
        if (!_circle.IsVisible)
        {
            double cell = w / 3, row = Math.Min(38, h / 4);
            for (int i = 0; i < _reasons.Length; i++)
                AbsoluteLayout.SetLayoutBounds(_reasons[i], new Rect((i % 3) * cell, row * (1 + i / 3), cell, row));
            AbsoluteLayout.SetLayoutBounds(_overall, new Rect(cell, 0, cell, row));
            AbsoluteLayout.SetLayoutBounds(_detailScroll, new Rect(0, 3 * row, w, Math.Max(0, h - 3 * row)));
            return;
        }
        double bw = Math.Min(96, Math.Max(56, w / 4.2)), bh = 38;
        double r = wide ? 104 : Math.Clamp(Math.Min((w - bw) / 2, (h - 200) / 2), 55, 96);
        double cx = w / 2, cy = wide ? h / 2 : r * .87 + bh / 2 + 3;
        if (!wide) bw = Math.Min(bw, Math.Max(48, r - 4));
        // Keep the entire radial group inside the viewport.
        cx = Math.Clamp(cx, bw / 2 + r, Math.Max(bw / 2 + r, w - bw / 2 - r));
        void Place(View view, double x, double y, double width, double height) =>
            AbsoluteLayout.SetLayoutBounds(view, new Rect(x, y, width, height));
        Place(_circle, cx - r, cy - r, 2 * r, 2 * r);
        Place(_overall, cx - bw / 2, cy - bh / 2, bw, bh);
        for (int i = 0; i < _reasons.Length; i++)
        {
            double angle = i * Math.PI * 2 / _reasons.Length;
            Place(_reasons[i], cx + Math.Cos(angle) * r - bw / 2,
                cy + Math.Sin(angle) * r - bh / 2, bw, bh);
        }
        if (_selected < 0) return;
        // The submenu remains open while the pointer travels from the reason into it.
        double selectedAngle = _selected * Math.PI * 2 / _reasons.Length;
        double side = Math.Cos(selectedAngle);
        double detailWidth = wide ? Math.Min(164, (w - 2 * r - bw) / 2 - 5) : Math.Max(0, w - 8);
        double detailHeight = Math.Min(h, 24 + (_details.Children.Count - 1) * 38);
        double left = wide ? (side < -.1 ? cx - r - bw / 2 - detailWidth - 4 : cx + r + bw / 2 + 4) : 4;
        double top = wide ? Math.Clamp(cy + Math.Sin(selectedAngle) * r - detailHeight / 2, 0, Math.Max(0, h - detailHeight)) : cy + r + bh / 2 + 8;
        Place(_detailScroll, Math.Clamp(left, 0, Math.Max(0, w - detailWidth)), top, detailWidth, Math.Max(0, Math.Min(detailHeight, h - top)));
    }
}
