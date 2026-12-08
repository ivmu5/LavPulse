using System.Diagnostics;

namespace Laveyana.LavPulse.Controls;

internal static class QueueViewport
{
    internal const int EditorReturnSeconds = 10;

    internal static TimeSpan RemainingFollowDelay(long? lastInteraction, long now, int seconds = 3, bool paused = false)
    {
        if (lastInteraction is null) return TimeSpan.Zero;
        if (paused || seconds <= 0) return System.Threading.Timeout.InfiniteTimeSpan;
        var remaining = TimeSpan.FromSeconds(seconds) - Stopwatch.GetElapsedTime(lastInteraction.Value, now);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal static bool CanFollow(long? lastInteraction, long now, int seconds = 3, bool paused = false) =>
        RemainingFollowDelay(lastInteraction, now, seconds, paused) == TimeSpan.Zero;

    // Presence changes do not create an interaction. Leaving after a manual
    // scroll starts a full new delay, not the remainder of an old timer.
    internal static long? ResumeAfterPresence(long? lastInteraction, long now) =>
        lastInteraction is null ? null : now;

    internal static bool HasScrollEvidence(bool held, long? lastInput, long now) =>
        held || (lastInput is long stamp && now >= stamp &&
            Stopwatch.GetElapsedTime(stamp, now) <= TimeSpan.FromMilliseconds(500));

    // Visibility alone is insufficient: the first visible row must be the current track.
    internal static bool NeedsPosition(double actual, double target) => Math.Abs(actual - target) > .5;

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
