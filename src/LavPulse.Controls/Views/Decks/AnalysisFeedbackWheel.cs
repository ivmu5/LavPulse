using System;
using System.Collections.Generic;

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
        if (!(relative < span)) return -1;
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
    internal const double ChildRevealThreshold = .015;

    internal readonly record struct Layout(double X, double Y, double Radius, double Start, double Span)
    {
        public bool IsVisible => double.IsFinite(X) && double.IsFinite(Y) &&
            double.IsFinite(Radius) && Radius > 0 && double.IsFinite(Start) && Span > 0 && Span <= 1;
        public double Scale => Radius / PreferredRadius;
        public double Inner => Math.Min(InnerRadius, Radius * .43);
        public double Main => MainRadius * Scale;
    }

    // Retain the trigger center. First try a smaller full circle, then use
    // the longest available inward arc at the preferred compact radius.
    internal static Layout Fit(double width, double height, double x, double y)
    {
        if (!(width > 0 && width <= float.MaxValue && height > 0 && height <= float.MaxValue) ||
            !double.IsFinite(x) || !double.IsFinite(y)) return default;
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

    internal static bool IsCenter(Layout layout, double x, double y)
    {
        if (!layout.IsVisible) return false;
        double dx = x - layout.X, dy = y - layout.Y;
        return dx * dx + dy * dy < layout.Inner * layout.Inner;
    }

    internal readonly record struct Sector(double X, double Y, double Inner, double Outer, double Start, double End)
    {
        public bool IsVisible => Outer > Inner && Inner >= 0 && End > Start;

        public bool Contains(double x, double y)
        {
            if (!IsVisible) return false;
            double dx = x - X, dy = y - Y;
            double radiusSquared = dx * dx + dy * dy;
            return radiusSquared >= Inner * Inner && radiusSquared <= Outer * Outer &&
                Normalize(Math.Atan2(dx, -dy) / Math.Tau - Start) <= End - Start;
        }
    }

    internal static Sector MainSector(Layout layout, int index, int count, double progress)
    {
        if (!layout.IsVisible || (uint)index >= (uint)count || count <= 0) return default;
        double step = layout.Span / count, mid = layout.Start + (index + .5) * step;
        double lift = Lift * layout.Scale * VisualProgress(progress);
        double gap = Math.Min(Gap, step * .14) / 2;
        return new(layout.X + Math.Sin(mid * Math.Tau) * lift, layout.Y - Math.Cos(mid * Math.Tau) * lift,
            layout.Inner, layout.Main + lift, mid - step / 2 + gap, mid + step / 2 - gap);
    }

    internal static Sector Child(Layout layout, int reason, int count, int index, int details, double progress, double highlight = 0)
    {
        if (!layout.IsVisible || count <= 0 || (uint)reason >= (uint)count ||
            details <= 0 || (uint)index >= (uint)details || !(progress > ChildRevealThreshold) ||
            !double.IsFinite(progress)) return default;
        progress = Math.Min(1, progress);
        double span = Math.Min(layout.Span, Math.Min(.625, details * .65 / Math.Tau));
        // Clamp the offset from the start of the arc. Span is bounded by the
        // arc's span, so the available travel is nonnegative, even at equality.
        double offset = (reason + .5) * (layout.Span / count) - span / 2;
        if (layout.Span < 1) offset = Math.Clamp(offset, 0, layout.Span - span);
        double start = layout.Start + offset;
        double step = span / details, gap = Math.Min(Gap * .7, step * .14) / 2;
        double inner = layout.Main + RingGap * layout.Scale + Lift * layout.Scale * progress;
        double outer = inner + (layout.Radius - 3 * layout.Scale - inner) * progress +
            3 * layout.Scale * VisualProgress(highlight) * progress;
        return new(layout.X, layout.Y, inner, outer, start + index * step + gap, start + (index + 1) * step - gap);
    }

    private static double VisualProgress(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    internal static Layout FitWithHeader(double width, double height, double x, double y)
    {
        var original = Fit(width, height, x, y);
        if (PlaceHeader(original, width, height).IsVisible) return original;
        // On a cramped viewport reserve a band for the heading before fitting
        // the ring again. The trigger must remain inside the remaining area.
        const double vertical = 81, horizontal = 128;
        Layout candidate;
        if (y >= vertical + InnerRadius)
        {
            candidate = Fit(width, height - vertical, x, y - vertical);
            candidate = candidate with { Y = candidate.Y + vertical };
            if (Usable(candidate)) return candidate;
        }
        if (width - x >= horizontal + InnerRadius)
        {
            candidate = Fit(width - horizontal, height, x, y);
            if (Usable(candidate)) return candidate;
        }
        if (x >= horizontal + InnerRadius)
        {
            candidate = Fit(width - horizontal, height, x - horizontal, y);
            candidate = candidate with { X = candidate.X + horizontal };
            if (Usable(candidate)) return candidate;
        }
        if (height - y >= vertical + InnerRadius)
        {
            candidate = Fit(width, height - vertical, x, y);
            if (Usable(candidate)) return candidate;
        }
        return original;

        bool Usable(Layout value) => value.Radius >= 80 && value.Span >= .25 &&
            Math.Abs(value.X - x) < .001 && Math.Abs(value.Y - y) < .001 &&
            PlaceHeader(value, width, height).IsVisible;
    }

    internal const float LabelFontSize = 11;
    internal const double LabelLineHeight = 12.5;

    // Word boundaries only; no per-label font scaling or splitting a word.
    // The caller can supply a shorter whole-word alias if the result is null.
    internal static string[]? WrapWords(string text, int maxLines, double available, Func<string, double> measure)
    {
        if (maxLines <= 0 || available <= 0) return null;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var lines = new List<string>(maxLines);
        string current = "";
        foreach (string word in words)
        {
            if (measure(word) > available) return null;
            string next = current.Length == 0 ? word : current + " " + word;
            if (measure(next) <= available) current = next;
            else
            {
                lines.Add(current);
                if (lines.Count >= maxLines) return null;
                current = word;
            }
        }
        lines.Add(current);
        return lines.ToArray();
    }

    internal readonly record struct HeaderBounds(double X, double Y, double Width, double Height)
    {
        public bool IsVisible => Width > 0 && Height > 0;
    }

    // Reserve room against the maximum extent of the entire fan, not the
    // currently animated sector. Hovering never repositions the heading.
    internal static HeaderBounds PlaceHeader(Layout layout, double width, double height)
    {
        if (!layout.IsVisible || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;
        double left = layout.X, right = layout.X, top = layout.Y, bottom = layout.Y;
        Include(layout.Start);
        Include(layout.Start + layout.Span);
        for (int i = 0; i < 4; i++)
            if (Normalize(i / 4d - layout.Start) <= layout.Span) Include(i / 4d);
        const double gap = 9, margin = 4, desiredWidth = 218, minWidth = 112, desiredHeight = 66;
        double w = Math.Min(desiredWidth, width - margin * 2);
        double h = desiredHeight;
        if (w < minWidth || height < h + margin * 2) return default;
        double alignedX = margin + Math.Clamp(layout.X - w / 2 - margin, 0, width - 2 * margin - w);
        double alignedY = margin + Math.Clamp(layout.Y - h / 2 - margin, 0, height - 2 * margin - h);
        if (top - gap - h >= margin) return new(alignedX, top - gap - h, w, h);
        double rightWidth = Math.Min(w, width - margin - right - gap);
        if (rightWidth >= minWidth) return new(right + gap, alignedY, rightWidth, h);
        double leftWidth = Math.Min(w, left - gap - margin);
        if (leftWidth >= minWidth) return new(left - gap - leftWidth, alignedY, leftWidth, h);
        if (bottom + gap + h <= height - margin) return new(alignedX, bottom + gap, w, h);
        // No non-overlapping band: keep the actual menu usable rather than
        // put a non-interactive heading over a selectable sector.
        return default;

        void Include(double turn)
        {
            double a = turn * Math.Tau;
            double x = layout.X + layout.Radius * Math.Sin(a);
            double y = layout.Y - layout.Radius * Math.Cos(a);
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
    }
}
