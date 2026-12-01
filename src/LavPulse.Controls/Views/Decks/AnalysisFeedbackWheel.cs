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

    internal const double PreferredRadius = 117;
    internal const double InnerRadius = 25;
    internal const double MainRadius = 67;
    internal const double Lift = 5;
    internal const double RingGap = 8;
    internal const double Gap = 4d / 360;

    internal readonly record struct Layout(double X, double Y, double Radius, double Start, double Span)
    {
        public double Scale => Radius / PreferredRadius;
        public double Inner => Math.Min(InnerRadius, Radius * .43);
        public double Main => MainRadius * Scale;
    }

    // Retain the trigger center. First try a smaller full circle, then use
    // the longest available inward arc at the preferred compact radius.
    internal static Layout Fit(double width, double height, double x, double y)
    {
        if (!(width > 0 && height > 0)) return default;
        x = Math.Clamp(x, 0, width); y = Math.Clamp(y, 0, height);
        double room = Math.Min(Math.Min(x, width - x), Math.Min(y, height - y)) - 2;
        if (room >= 96) return new(x, y, Math.Min(PreferredRadius, room), -1d / 12, 1);
        double radius = Math.Min(PreferredRadius, Math.Max(Math.Max(x, width - x), Math.Max(y, height - y)) - 3);
        if (radius <= 0) return default;
        const int steps = 720;
        int best = 0, bestEnd = 0, run = 0;
        for (int i = 0; i < steps * 2; i++)
        {
            double a = i * Math.Tau / steps;
            double px = x + radius * Math.Sin(a), py = y - radius * Math.Cos(a);
            if (px >= 2 && px <= width - 2 && py >= 2 && py <= height - 2)
            {
                run = Math.Min(steps, run + 1);
                if (run > best) { best = run; bestEnd = i; }
            }
            else run = 0;
        }
        // A very small viewport may not accommodate the preferred radius.
        // Retry with a radius bounded by the distance to the viewport center.
        if (best < 90)
        {
            radius = Math.Min(radius, Math.Max(1, Math.Min(width, height) * .45));
            best = bestEnd = run = 0;
            for (int i = 0; i < steps * 2; i++)
            {
                double a = i * Math.Tau / steps;
                double px = x + radius * Math.Sin(a), py = y - radius * Math.Cos(a);
                if (px >= 1 && px <= width - 1 && py >= 1 && py <= height - 1)
                {
                    run = Math.Min(steps, run + 1);
                    if (run > best) { best = run; bestEnd = i; }
                }
                else run = 0;
            }
        }
        return new(x, y, radius, (bestEnd - best + 1d) / steps, Math.Max(0, best - 1d) / steps);
    }

    internal readonly record struct Sector(double X, double Y, double Inner, double Outer, double Start, double End)
    {
        public bool Contains(double x, double y)
        {
            double dx = x - X, dy = y - Y;
            double r = Math.Sqrt(dx * dx + dy * dy);
            return Outer > Inner && End > Start && r >= Inner && r <= Outer &&
                Normalize(Math.Atan2(dx, -dy) / Math.Tau - Start) <= End - Start;
        }
    }

    internal static Sector MainSector(Layout layout, int index, int count, double progress)
    {
        double step = layout.Span / count, mid = layout.Start + (index + .5) * step;
        double lift = Lift * layout.Scale * progress;
        double gap = Math.Min(Gap, step * .14) / 2;
        return new(layout.X + Math.Sin(mid * Math.Tau) * lift, layout.Y - Math.Cos(mid * Math.Tau) * lift,
            layout.Inner, layout.Main + lift, mid - step / 2 + gap, mid + step / 2 - gap);
    }

    internal static Sector Child(Layout layout, int reason, int count, int index, int details, double progress, double highlight = 0)
    {
        double mid = layout.Start + (reason + .5) * layout.Span / count;
        double span = Math.Min(layout.Span, Math.Min(.625, details * .43 / Math.Tau));
        double start = mid - span / 2;
        if (layout.Span < .999)
            start = Math.Clamp(start, layout.Start, layout.Start + layout.Span - span);
        double step = span / details, gap = Math.Min(Gap * .7, step * .14) / 2;
        double inner = layout.Main + RingGap * layout.Scale + Lift * layout.Scale * progress;
        double outer = inner + (layout.Radius - 3 * layout.Scale - inner) * progress + 3 * layout.Scale * highlight * progress;
        return new(layout.X, layout.Y, inner, outer, start + index * step + gap, start + (index + 1) * step - gap);
    }
}
