namespace Laveyana.LavPulse.Controls;

/// <summary>Maps a captured pointer from the initiating control to the wheel, including native scale and offset.</summary>
internal static class FeedbackOverlayGeometry
{
    internal static (double X, double Y)? Map(double x, double y, double triggerWidth, double triggerHeight,
        double sourceX, double sourceY, double sourceWidth, double sourceHeight,
        double destinationX, double destinationY, double destinationWidth, double destinationHeight,
        double surfaceWidth, double surfaceHeight)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(sourceX) || !double.IsFinite(sourceY) ||
            !double.IsFinite(destinationX) || !double.IsFinite(destinationY) ||
            !Positive(triggerWidth) || !Positive(triggerHeight) || !Positive(sourceWidth) || !Positive(sourceHeight) ||
            !Positive(destinationWidth) || !Positive(destinationHeight) || !Positive(surfaceWidth) || !Positive(surfaceHeight))
            return null;
        double mappedX = (sourceX + x * sourceWidth / triggerWidth - destinationX) * surfaceWidth / destinationWidth;
        double mappedY = (sourceY + y * sourceHeight / triggerHeight - destinationY) * surfaceHeight / destinationHeight;
        return double.IsFinite(mappedX) && double.IsFinite(mappedY) ? (mappedX, mappedY) : null;
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
}
