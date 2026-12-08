using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;

internal static partial class Program
{
    private static void CheckGeneratedFeedbackGeometry()
    {
        double[] invalid = [double.NaN, double.PositiveInfinity, double.NegativeInfinity];
        foreach (double value in invalid)
        {
            Require(!AnalysisFeedbackWheel.Fit(value, 600, 150, 150).IsVisible &&
                !AnalysisFeedbackWheel.FitWithHeader(600, 600, value, 150).IsVisible,
                "A nonfinite viewport or trigger produced a wheel.");
        }
        Require(!AnalysisFeedbackWheel.Fit(0, 0, 0, 0).IsVisible &&
            !AnalysisFeedbackWheel.Fit(2, 2, 0, 0).IsVisible, "A zero or empty surface produced a wheel.");

        var random = new Random(0x5E7001);
        for (int test = 0; test < 300; test++)
        {
            int width = random.Next(3, 900), height = random.Next(3, 900);
            double x = random.NextDouble() * width, y = random.NextDouble() * height;
            if (test % 3 == 0) x = 0;
            if (test % 5 == 0) y = height;
            var layout = AnalysisFeedbackWheel.FitWithHeader(width, height, x, y);
            Require(double.IsFinite(layout.X) && double.IsFinite(layout.Y) &&
                double.IsFinite(layout.Radius) && layout.Radius >= 0 && layout.Span >= 0 && layout.Span <= 1,
                "Responsive wheel bounds were invalid.");
            if (!layout.IsVisible) continue;

            var header = AnalysisFeedbackWheel.PlaceHeader(layout, width, height);
            Require(!header.IsVisible || header.X >= 0 && header.Y >= 0 &&
                header.X + header.Width <= width && header.Y + header.Height <= height,
                "The feedback heading escaped its layout.");
            int count = random.Next(1, 14), details = random.Next(1, 13);
            double progress = random.NextDouble();
            for (int reason = 0; reason < count; reason++)
            {
                var main = AnalysisFeedbackWheel.MainSector(layout, reason, count, progress);
                CheckSector(main);
                Require(main.Start >= layout.Start - 1e-12 && main.End <= layout.Start + layout.Span + 1e-12,
                    "A parent reason escaped the fitted angular range.");
                for (int index = 0; index < details; index++)
                {
                    var child = AnalysisFeedbackWheel.Child(layout, reason, count, index, details, progress);
                    CheckSector(child);
                    if (!child.IsVisible) continue;
                    Require(child.Inner > main.Outer && child.Outer <= layout.Radius + 1e-9 &&
                        (layout.Span == 1 || child.Start >= layout.Start - 1e-12 &&
                            child.End <= layout.Start + layout.Span + 1e-12),
                        "A child radius or angular range escaped its animation bounds.");
                }
            }
        }

        var full = AnalysisFeedbackWheel.Fit(320, 320, 160, 160);
        var partial = full with { Start = -.9833333333333333, Span = 121 / 720d };
        foreach (var layout in new[] { full, partial, full with { Span = Math.BitDecrement(1) } })
        {
            int reasons = AnalysisFeedbackReasons.All.Count;
            for (int reason = 0; reason < reasons; reason++)
            {
                var category = AnalysisFeedbackReasons.All[reason];
                foreach (var details in new[] { category.Positive, category.Negative })
                {
                    for (int detail = 0; detail <= details.Length; detail++)
                    {
                        foreach (double progress in new[] { 0, AnalysisFeedbackWheel.ChildRevealThreshold, .016, .5, 1, double.NaN, double.PositiveInfinity })
                        {
                            var child = AnalysisFeedbackWheel.Child(layout, reason, reasons, detail, details.Length + 1, progress, .75);
                            bool visible = progress > AnalysisFeedbackWheel.ChildRevealThreshold && double.IsFinite(progress);
                            Require(child.IsVisible == visible, "The draw and hit-test reveal thresholds diverged.");
                            CheckSector(child);
                        }
                    }
                }
            }
        }

        using var badArc = RingSectorPath.Build(float.NaN, 0, 1, 2, 0, .5, 144, 3);
        using var badRadius = RingSectorPath.Build(0, 0, -1, 2, 0, .5, 144, 3);
        using var emptyArc = RingSectorPath.Build(0, 0, 1, 2, 0, 0, 144, 3);
        using var bounded = RingSectorPath.Build(0, 0, 1, 2, 0, 1, int.MaxValue, int.MaxValue);
        Require(badArc.Count == 0 && badRadius.Count == 0 && emptyArc.Count == 0 &&
            bounded.Closed && bounded.Count == 1026, "Invalid path geometry escaped validation or led to unbounded sampling.");

        // Cover consecutive view lifetimes, geometry replacement and surface disposal.
        for (int cycle = 0; cycle < 40; cycle++)
        {
            using var cache = new RingSectorCache(1);
            for (int frame = 0; frame < 24; frame++)
            {
                var sector = AnalysisFeedbackWheel.MainSector(full, cycle % 6, 6, frame / 23d);
                var shape = new RingSectorGeometry((float)sector.X, (float)sector.Y,
                    (float)sector.Inner, (float)sector.Outer, sector.Start, sector.End);
                var path = cache.Get(0, shape);
                Require(ReferenceEquals(path, cache.Get(0, shape)) && path.Closed &&
                    Enumerable.Range(0, path.Count).All(i => float.IsFinite(path[i].X) && float.IsFinite(path[i].Y)),
                    "Recreated geometry was invalid or the cache replaced an identical path.");
            }
        }
        Console.WriteLine("OK: deterministic feedback layouts, every child taxonomy, hidden sectors, path reuse and disposal cycles.");
    }

    private static void CheckSector(AnalysisFeedbackWheel.Sector sector)
    {
        var inside = SectorPoint(sector, .5, .5);
        Require(sector.Contains(inside.X, inside.Y) == sector.IsVisible, "Sector visibility and hit testing differ.");
        if (!sector.IsVisible) return;
        var before = SectorPoint(sector, -1e-5, .5);
        var after = SectorPoint(sector, 1 + 1e-5, .5);
        var outside = SectorPoint(sector, .5, 1.01);
        Require(double.IsFinite(inside.X) && double.IsFinite(inside.Y) &&
            !sector.Contains(before.X, before.Y) && !sector.Contains(after.X, after.Y) &&
            !sector.Contains(outside.X, outside.Y) && !sector.Contains(double.NaN, inside.Y),
            "A sector accepted a gap or contained invalid coordinates.");
    }

    private static (double X, double Y) SectorPoint(AnalysisFeedbackWheel.Sector sector, double angle, double radius)
    {
        double turn = sector.Start + angle * (sector.End - sector.Start);
        double r = sector.Inner + radius * (sector.Outer - sector.Inner);
        return (sector.X + Math.Sin(turn * Math.Tau) * r, sector.Y - Math.Cos(turn * Math.Tau) * r);
    }
}
