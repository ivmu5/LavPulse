namespace Laveyana.LavPulse.Controls;

/// <summary>Content rectangle shared by every route in the player window.</summary>
internal readonly record struct PlayerWorkspaceBounds(double X, double Y, double Width, double Height)
{
    public const double NormalWidth = 760;
    public const double LandscapeWidth = 1164;
    public const double BottomInset = 12;

    public static PlayerWorkspaceBounds Measure(double width, double height, double sideInset,
        double topInset, double captionInset = 0)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;

        bool shortWindow = AdaptivePanelLayout.IsShortLandscape(width, height);
        double frameWidth = Math.Min(width, AdaptivePanelLayout.UseSplitPlayer(width, height) ? LandscapeWidth : NormalWidth);
        double side = Math.Min(sideInset, frameWidth / 2);
        double top = Math.Min(height, captionInset + (shortWindow ? Math.Max(4, topInset - 8) : topInset));
        double bottom = shortWindow ? 6 : BottomInset;
        return new((width - frameWidth) / 2 + side, top, frameWidth - 2 * side, Math.Max(0, height - top - bottom));
    }
}
