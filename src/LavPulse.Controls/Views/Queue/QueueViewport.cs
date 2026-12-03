using System.Diagnostics;

namespace Laveyana.LavPulse.Controls;

internal static class QueueViewport
{
    private static readonly TimeSpan FollowDelay = TimeSpan.FromSeconds(10);

    internal static TimeSpan RemainingFollowDelay(long? lastInteraction, long now)
    {
        if (lastInteraction is null) return TimeSpan.Zero;
        var remaining = FollowDelay - Stopwatch.GetElapsedTime(lastInteraction.Value, now);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal static bool CanFollow(long? lastInteraction, long now) =>
        RemainingFollowDelay(lastInteraction, now) == TimeSpan.Zero;

#if LAVEYANA_SHARED_UI
    internal static double EndPadding(double viewport, double rowHeight) =>
        Laveyana.Maui.UI.Layout.UiVirtualListMath.EndPadding(viewport, rowHeight);

    internal static double TrackOffset(int index, double stride, double rowHeight, double viewport,
        double contentHeight, bool center) =>
        Laveyana.Maui.UI.Layout.UiVirtualListMath.ItemOffset(index, stride, rowHeight, viewport, contentHeight, center);
#else
    internal static double EndPadding(double viewport, double rowHeight) => Math.Max(0, viewport - rowHeight);

    internal static double TrackOffset(int index, double stride, double rowHeight, double viewport,
        double contentHeight, bool center)
    {
        double top = index * stride;
        double inset = center ? Math.Max(0, (viewport - rowHeight) / 2) : 0;
        return Math.Clamp(top - inset, 0, Math.Max(0, contentHeight - viewport));
    }
#endif
}
