using Microsoft.Maui.Graphics;

namespace Laveyana.LavPulse.Controls;

internal static class RingSectorPath
{
    // Screen-space points preserve winding on canvases with different native arc conventions.
    internal static PathF Build(float x, float y, float inner, float outer, double start, double end,
        int samplesPerTurn, int minimum)
    {
        var path = new PathF();
        double span = end - start;
        if (!(inner >= 0 && outer > inner) || !float.IsFinite(outer) ||
            !(Math.Abs((double)x) + outer <= float.MaxValue && Math.Abs((double)y) + outer <= float.MaxValue) ||
            !(span > 0 && span <= 1 + 1e-12)) return path;
        int steps = (int)Math.Clamp(Math.Ceiling(span * Math.Max(1, samplesPerTurn)),
            Math.Clamp(minimum, 1, 512), 512);
        double origin = start - Math.Floor(start);
        for (int i = 0; i <= steps; i++)
        {
            double angle = (origin + span * i / steps) * Math.Tau;
            float px = x + outer * (float)Math.Sin(angle), py = y - outer * (float)Math.Cos(angle);
            if (i == 0) path.MoveTo(px, py);
            else path.LineTo(px, py);
        }
        for (int i = steps; i >= 0; i--)
        {
            double angle = (origin + span * i / steps) * Math.Tau;
            path.LineTo(x + inner * (float)Math.Sin(angle), y - inner * (float)Math.Cos(angle));
        }
        path.Close();
        return path;
    }
}

internal readonly record struct RingSectorGeometry(float X, float Y, float Inner, float Outer, double Start, double End);

/// <summary>Retains the last exact outline of each slot in one graphics surface.</summary>
internal sealed class RingSectorCache(int slots) : IDisposable
{
    private readonly (RingSectorGeometry Geometry, PathF? Path)[] _slots =
        new (RingSectorGeometry, PathF?)[slots];

    internal PathF Get(int slot, RingSectorGeometry geometry)
    {
        ref var entry = ref _slots[slot];
        if (entry.Path is { } path && entry.Geometry == geometry) return path;
        var next = RingSectorPath.Build(geometry.X, geometry.Y, geometry.Inner, geometry.Outer,
            geometry.Start, geometry.End, samplesPerTurn: 144, minimum: 3);
        entry.Path?.Dispose();
        entry = (geometry, next);
        return next;
    }

    public void Dispose()
    {
        foreach (ref var entry in _slots.AsSpan())
        {
            entry.Path?.Dispose();
            entry = default;
        }
    }
}
