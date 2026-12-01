using System;

namespace Laveyana.LavPulse.Controls;

/// <summary>Equal angular partitions in clockwise screen-space turns, zero at twelve o'clock.</summary>
internal static class AnalysisFeedbackWheel
{
    public static double Normalize(double turn) => turn - Math.Floor(turn);

    public static int Hit(double turn, int count, double start = 0, double span = 1)
    {
        if (count <= 0 || !double.IsFinite(turn) || !double.IsFinite(start) || !(span > 0 && span <= 1))
            return -1;
        double relative = Normalize(turn - start);
        if (relative >= span) return -1;
        return Math.Min(count - 1, (int)Math.Floor(relative / span * count));
    }

    public static (double Start, double Span) DetailFan(int reason, int reasonCount, int detailCount)
    {
        if (reason < 0 || reason >= reasonCount || detailCount <= 0) return (0, 0);
        double span = Math.Min(1, detailCount * .15);
        // The middle of the second level points towards the selected reason.
        return ((reason + .5) / reasonCount - span / 2, span);
    }
}
