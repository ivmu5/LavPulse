#if !LAVPULSE_OWNED_WORKSPACE
using System.Diagnostics;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;

namespace Laveyana.LavPulse.Controls;

internal sealed class PlayerWorkspaceView : Layout
{
    private readonly IView _content;
    private readonly Func<bool> _useRails;
    private bool _railMode;
    private readonly double _sideInset = MixerStyle.IsPhone ? 12 : 16;
    private readonly double _topInset = 14;
    private long _layoutWindow;
    private int _measures, _arranges;
    private double _longestLayoutMs;
    internal bool CollectMetrics
    {
        get => _layoutWindow != 0;
        set
        {
            if (value == CollectMetrics) return;
            _measures = _arranges = 0;
            _longestLayoutMs = 0;
            _layoutWindow = value ? Stopwatch.GetTimestamp() : 0;
        }
    }
#if WINDOWS
    private const double CaptionInset = WindowsWindowChrome.ContentInset;
#else
    private const double CaptionInset = 0;
#endif

    public PlayerWorkspaceView(Grid content, Func<bool> useRails)
    {
#if IOS
        if (MixerStyle.IsPhone)
        {
            _sideInset = 10;
            _topInset = 8;
        }
#endif
        _content = content;
        _useRails = useRails;
        Children.Add(content);
    }

    protected override ILayoutManager CreateLayoutManager() => new WorkspaceLayout(this);

    internal void RefreshGeometry()
    {
        bool next = _useRails();
        if (_railMode == next) return;
        _railMode = next;
        InvalidateMeasure();
    }

    internal AdaptivePanelLayout MeasurePanelLayout(double width, double height, double windowWidth, double windowHeight) =>
        AdaptivePanelLayout.MeasureWorkspace(width, height, windowWidth, windowHeight, _sideInset);

 #if LAVPULSE_FIVE_ZONE_UI
    internal double CompactRightInset(double width, double height) =>
        PlayerWorkspaceBounds.CompactRightInset(width, height, _sideInset);
 #endif

    private PlayerWorkspaceBounds MeasureBounds(double width, double height) =>
        PlayerWorkspaceBounds.Measure(width, height, _sideInset, _topInset, CaptionInset, _railMode);

    private void RecordLayout(long start, bool arrange)
    {
        if (start == 0 || !CollectMetrics) return;
        long now = Stopwatch.GetTimestamp();
        _longestLayoutMs = Math.Max(_longestLayoutMs, Stopwatch.GetElapsedTime(start, now).TotalMilliseconds);
        if (arrange) _arranges++;
        else _measures++;
        if (Stopwatch.GetElapsedTime(_layoutWindow, now).TotalSeconds < 1) return;
        PlaybackUiDiagnostics.Measure("workspace.layout", $"measure={_measures} arrange={_arranges}", _longestLayoutMs);
        _layoutWindow = now;
        _measures = _arranges = 0;
        _longestLayoutMs = 0;
    }

    private sealed class WorkspaceLayout(PlayerWorkspaceView workspace) : LayoutManager(workspace)
    {
        public override Size Measure(double widthConstraint, double heightConstraint)
        {
            long start = workspace.CollectMetrics ? Stopwatch.GetTimestamp() : 0;
            double width = double.IsFinite(widthConstraint) ? widthConstraint : PlayerWorkspaceBounds.NormalWidth;
            bool boundedHeight = double.IsFinite(heightConstraint);
            var frame = workspace.MeasureBounds(width, boundedHeight ? heightConstraint : double.MaxValue);
            var desired = workspace._content.Measure(frame.Width, boundedHeight ? frame.Height : heightConstraint);
            workspace.RecordLayout(start, arrange: false);
            return new(width, boundedHeight ? heightConstraint : frame.Y + desired.Height + PlayerWorkspaceBounds.BottomInset);
        }

        public override Size ArrangeChildren(Rect bounds)
        {
            long start = workspace.CollectMetrics ? Stopwatch.GetTimestamp() : 0;
            var frame = workspace.MeasureBounds(bounds.Width, bounds.Height);
            workspace._content.Arrange(new(bounds.X + frame.X, bounds.Y + frame.Y, frame.Width, frame.Height));
            workspace.RecordLayout(start, arrange: true);
            return bounds.Size;
        }
    }
}
#endif
