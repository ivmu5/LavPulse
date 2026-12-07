namespace Laveyana.LavPulse.Controls;

/// <summary>Maps a point between the player surface and the embedded workspace root.</summary>
internal static class SharedOverlayCoordinates
{
    internal static (double X, double Y)? Map(double x, double y, double left, double top,
        double width, double height, double rootWidth, double rootHeight)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height) || !double.IsFinite(rootWidth) ||
            !double.IsFinite(rootHeight) || width <= 0 || height <= 0 || rootWidth <= 0 || rootHeight <= 0)
            return null;
        double mappedX = (x - left) / width * rootWidth, mappedY = (y - top) / height * rootHeight;
        return double.IsFinite(mappedX) && double.IsFinite(mappedY) ? (mappedX, mappedY) : null;
    }
}
