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

#if LAVPULSE_FIVE_ZONE_UI
    // A compact notification card is 52 DIP; the 64-DIP rail leaves room
    // for the scroll viewport and the symmetric leading exit zone.
    public const double AuxiliaryWidth = 64;

    public static Laveyana.Maui.UI.Layout.UiWorkspaceLayout MeasureZones(double width, double height, double sideInset) =>
        Laveyana.Maui.UI.Layout.UiWorkspaceLayout.Measure(Math.Max(0, width - 2 * sideInset),
            (AdaptivePanelLayout.UseSplitPlayer(width, height) ? LandscapeWidth : NormalWidth) - 2 * sideInset,
            AdaptivePanelLayout.MinimumSide, AdaptivePanelLayout.MaximumSide, AuxiliaryWidth, AdaptivePanelLayout.Gap,
            allowRails: width > height && height > 0);

    public static double CompactRightInset(double width, double height, double sideInset)
    {
        return CompactRightInset(width, sideInset, MeasureZones(width, height, sideInset));
    }

    internal static double CompactRightInset(double width, double sideInset,
        Laveyana.Maui.UI.Layout.UiWorkspaceLayout zones) =>
        zones.HasAuxiliary
            ? Math.Max(0, width - sideInset - zones.TrailingX - zones.AuxiliaryWidth)
            : 12;
#endif

    public static PlayerWorkspaceBounds Measure(double width, double height, double sideInset,
        double topInset, double captionInset = 0, bool includeRails = false)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;

#if LAVPULSE_FIVE_ZONE_UI
        return Measure(width, height, sideInset, topInset, captionInset, includeRails,
            MeasureZones(width, height, sideInset));
#else
        double maximumWidth = AdaptivePanelLayout.UseSplitPlayer(width, height) ? LandscapeWidth :
            includeRails && UseExternalRails(width, height) ? MaximumRailWindowWidth : NormalWidth;
        return MeasureFrame(width, height, sideInset, topInset, captionInset, maximumWidth);
#endif
    }

#if LAVPULSE_FIVE_ZONE_UI
    internal static PlayerWorkspaceBounds Measure(double width, double height, double sideInset,
        double topInset, double captionInset, bool includeRails, Laveyana.Maui.UI.Layout.UiWorkspaceLayout zones)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;
        double maximumWidth = (includeRails ? zones.ContentAndRailsWidth : zones.ContentWidth) + 2 * sideInset;
        return MeasureFrame(width, height, sideInset, topInset, captionInset, maximumWidth);
    }
#endif

    private static PlayerWorkspaceBounds MeasureFrame(double width, double height, double sideInset,
        double topInset, double captionInset, double maximumWidth)
    {
        bool shortWindow = AdaptivePanelLayout.IsShortLandscape(width, height);
        double frameWidth = Math.Min(width, maximumWidth);
        double side = Math.Min(sideInset, frameWidth / 2);
        double top = Math.Min(height, captionInset + (shortWindow ? Math.Max(4, topInset - 8) : topInset));
        double bottom = shortWindow ? 6 : BottomInset;
        return new((width - frameWidth) / 2 + side, top, frameWidth - 2 * side, Math.Max(0, height - top - bottom));
    }
}

/// <summary>Absolute grid tracks representing the same frame as the legacy layout.</summary>
internal readonly record struct PlayerWorkspaceTracks(double Left, double Center, double Right,
    double Top, double Main, double Bottom)
{
    internal static PlayerWorkspaceTracks Measure(double width, double height, double sideInset,
        double topInset, double captionInset, bool includeRails)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;
        return FromBounds(width, height,
            PlayerWorkspaceBounds.Measure(width, height, sideInset, topInset, captionInset, includeRails));
    }

    internal static PlayerWorkspaceTracks FromBounds(double width, double height, PlayerWorkspaceBounds frame) =>
        new(frame.X, frame.Width, Math.Max(0, width - frame.X - frame.Width),
            frame.Y, frame.Height, Math.Max(0, height - frame.Y - frame.Height));
}

#if LAVPULSE_FIVE_ZONE_UI
/// <summary>Splits the legacy combined content frame into symmetric workspace slots.</summary>
internal readonly record struct PlayerWorkspaceRailTracks(double Rail, double Gap, double Center)
{
    internal bool HasRails => Rail > 0;
    internal static PlayerWorkspaceRailTracks Measure(double width, double height, double sideInset,
        PlayerWorkspaceTracks frame, bool requested)
    {
        if (!requested || frame.Center <= 0 || frame.Main <= 0)
            return new(0, 0, frame.Center);
        return Resolve(frame, requested, PlayerWorkspaceBounds.MeasureZones(width, height, sideInset));
    }

    internal static PlayerWorkspaceRailTracks Resolve(PlayerWorkspaceTracks frame, bool requested,
        Laveyana.Maui.UI.Layout.UiWorkspaceLayout zones)
    {
        if (!requested || frame.Center <= 0 || frame.Main <= 0)
            return new(0, 0, frame.Center);
        // Keep the entire old combined frame, including its platform insets.
        if (!zones.HasRails || Math.Abs(frame.Center - zones.ContentAndRailsWidth) > 0.000001)
            return new(0, 0, frame.Center);
        return new(zones.RailWidth, zones.Gap, zones.ContentWidth);
    }
}

/// <summary>One geometry snapshot for content, contextual rails and notification placement.</summary>
internal readonly record struct PlayerWorkspaceProfileGeometry(PlayerWorkspaceTracks Frame,
    PlayerWorkspaceRailTracks Rails, double CompactInset)
{
    internal static PlayerWorkspaceProfileGeometry Measure(double width, double height, double sideInset,
        double topInset, double captionInset, bool includeRails, bool externalRails)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return new(default, default, 12);
        var zones = PlayerWorkspaceBounds.MeasureZones(width, height, sideInset);
        var frame = PlayerWorkspaceTracks.FromBounds(width, height,
            PlayerWorkspaceBounds.Measure(width, height, sideInset, topInset, captionInset, includeRails, zones));
        return new(frame, PlayerWorkspaceRailTracks.Resolve(frame, includeRails && externalRails, zones),
            PlayerWorkspaceBounds.CompactRightInset(width, sideInset, zones));
    }
}
#endif
