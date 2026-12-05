namespace Laveyana.LavPulse.Controls;

/// <summary>Content rectangle shared by every route in the player window.</summary>
internal readonly record struct PlayerWorkspaceBounds(double X, double Y, double Width, double Height)
{
    public const double NormalWidth = 760;
    public const double LandscapeWidth = 1164;
    public const double BottomInset = 12;

    // Reserve room for both side rails without reducing the original player area.
    public const double MinimumRailWindowWidth = NormalWidth + 2 * (AdaptivePanelLayout.MinimumSide + AdaptivePanelLayout.Gap);
    public const double MaximumRailWindowWidth = NormalWidth + 2 * (AdaptivePanelLayout.MaximumSide + AdaptivePanelLayout.Gap);

    public static bool UseExternalRails(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) && height > 0 && width > height &&
        width >= MinimumRailWindowWidth && !AdaptivePanelLayout.UseSplitPlayer(width, height);

    public static PlayerWorkspaceBounds Measure(double width, double height, double sideInset,
        double topInset, double captionInset = 0, bool includeRails = false)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;

        bool shortWindow = AdaptivePanelLayout.IsShortLandscape(width, height);
        double maximumWidth = AdaptivePanelLayout.UseSplitPlayer(width, height) ? LandscapeWidth :
            includeRails && UseExternalRails(width, height) ? MaximumRailWindowWidth : NormalWidth;
        double frameWidth = Math.Min(width, maximumWidth);
        double side = Math.Min(sideInset, frameWidth / 2);
        double top = Math.Min(height, captionInset + (shortWindow ? Math.Max(4, topInset - 8) : topInset));
        double bottom = shortWindow ? 6 : BottomInset;
        return new((width - frameWidth) / 2 + side, top, frameWidth - 2 * side, Math.Max(0, height - top - bottom));
    }
}
