using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

/// <summary>Six radial reason buttons. Hover or tap reveals the second level on the selected side.
/// Narrow screens keep the reason ring and put the second level below it.</summary>
internal sealed class AnalysisFeedbackMenu : Grid
{
    private readonly AbsoluteLayout _ring = new();
    private readonly VerticalStackLayout _details = new() { Spacing = 4 };
    private readonly ScrollView _detailScroll;
    private readonly Label _label = MixerStyle.Label("", 13, bold: true);
    private readonly Button[] _reasons;
    private readonly Button _overall;
    private readonly bool _positive;
    private int _selected = -1;
    public event Action<string, string?>? Chosen;

    internal AnalysisFeedbackMenu(bool positive)
    {
        _positive = positive;
        Children.Add(_ring);
        _overall = MixerStyle.Button(positive ? "Лайк" : "Дизлайк");
        _overall.Clicked += (_, _) => Chosen?.Invoke("overall", null);
        _ring.Children.Add(_overall);
        _reasons = AnalysisFeedbackReasons.All.Select((reason, i) =>
        {
            var button = MixerStyle.Button(reason.Label);
            button.FontSize = 12; button.Padding = new Thickness(3);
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
        ArrangeMenu();
    }

    private void ArrangeMenu()
    {
        double w = Width, h = Height;
        if (w <= 0 || h <= 0) return;
        bool wide = w >= 540 && h >= 250;
        double bw = Math.Min(96, Math.Max(56, w / 4.2)), bh = 38;
        double r = wide ? 104 : Math.Clamp(Math.Min((w - bw) / 2, (h - 285) / 2), 55, 96);
        double cx = w / 2, cy = wide ? h / 2 : Math.Min(117, h / 3);
        if (!wide && h < 380) { cy = Math.Max(50, Math.Min(h / 4, 90)); r = Math.Min(r, Math.Max(37, cy - 20)); }
        // Keep the entire radial group inside the viewport.
        cx = Math.Clamp(cx, bw / 2 + r, Math.Max(bw / 2 + r, w - bw / 2 - r));
        void Place(View view, double x, double y, double width, double height) =>
            AbsoluteLayout.SetLayoutBounds(view, new Rect(x, y, width, height));
        Place(_overall, cx - bw / 2, cy - bh / 2, bw, bh);
        for (int i = 0; i < _reasons.Length; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI * 2 / _reasons.Length;
            Place(_reasons[i], cx + Math.Cos(angle) * r - bw / 2,
                cy + Math.Sin(angle) * r - bh / 2, bw, bh);
        }
        if (_selected < 0) return;
        // The submenu remains open while the pointer travels from the reason into it.
        double side = Math.Cos(-Math.PI / 2 + _selected * Math.PI * 2 / _reasons.Length);
        double detailWidth = wide ? Math.Min(164, (w - 2 * r - bw) / 2 - 5) : Math.Max(0, w - 8);
        double detailHeight = Math.Min(h, 24 + (_details.Children.Count - 1) * 38);
        double left = wide ? (side < -.1 ? cx - r - bw / 2 - detailWidth - 4 : cx + r + bw / 2 + 4) : 4;
        double top = wide ? Math.Clamp(cy - detailHeight / 2, 0, Math.Max(0, h - detailHeight)) : cy + r + bh / 2 + 8;
        Place(_detailScroll, Math.Clamp(left, 0, Math.Max(0, w - detailWidth)), top, detailWidth, Math.Max(0, Math.Min(detailHeight, h - top)));
    }
}
