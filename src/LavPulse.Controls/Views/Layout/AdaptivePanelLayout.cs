namespace Laveyana.LavPulse.Controls;

/// <summary>Rail sizes inside the already padded player workspace.</summary>
internal readonly record struct AdaptivePanelLayout(double Width, double SideWidth, bool IsTwoColumn = false)
{
    public const double Gap = 12;
    public const double PreferredContentWidth = 628;
    public const double MinimumSide = 180;
    public const double MaximumSide = 240;
    public const double MinimumContent = 420;
    public const double MinimumWideWidth = 2 * Gap + 2 * MinimumSide + MinimumContent;
    public const double MinimumCompactSide = 116;
    public const double MinimumCompactContent = 320;
    public const double MinimumTwoColumnWidth = Gap + MinimumCompactSide + MinimumCompactContent;

    public bool IsWide => SideWidth > 0;
    public bool IsThreeColumn => IsWide && !IsTwoColumn;
    public bool HasCompactRails => IsWide && SideWidth < MinimumSide;
    public double ContentWidth => Math.Max(0, Width -
        (IsWide ? (IsTwoColumn ? 1 : 2) * (SideWidth + Gap) : 0));

    // A zero-width Grid column can still consume ColumnSpacing. In the
    // two-column layout put the sole gutter inside the occupied rail instead.
    public double ColumnSpacing => IsThreeColumn ? Gap : 0;
    public double RailGutter => IsTwoColumn ? Gap : 0;
    public double LeftColumnWidth(bool navigation) =>
        IsThreeColumn ? SideWidth : IsTwoColumn && navigation ? SideWidth + Gap : 0;
    public double RightColumnWidth(bool navigation) =>
        IsThreeColumn ? SideWidth : IsTwoColumn && !navigation ? SideWidth + Gap : 0;

    // Keep the player's viewport breakpoint at 480 DIP, before applying gutters.
    public static bool IsShortLandscape(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) && height > 0 &&
        width >= 480 && width > height && height < 520;

    public static bool UseSplitPlayer(double width, double height) =>
        IsShortLandscape(width, height) && width >= 640;

    public static bool UseSingleRowTransport(double width) => width >= 600;

    // Equal outer rails center the decks exactly. Cap the rails so that
    // the majority of additional width goes to the waveforms.
    public static double PlaybackSideWidth(double width) =>
        double.IsFinite(width) && width > 0 ? Math.Clamp(width * .22, 160, 220) : 160;

    // Spread faders over a balanced number of rows, rather than leaving
    // only the output control in a third row on a five-column grid.
    public static int EqualizerColumns(double width, int count)
    {
        if (!double.IsFinite(width) || width <= 0 || count <= 0) return 1;
        int capacity = (int)Math.Clamp(Math.Floor((width + 4) / 64), 1, count);
        int rows = (count + capacity - 1) / capacity;
        return (count + rows - 1) / rows;
    }

    // The workspace is capped horizontally. Its aspect ratio is not the
    // window's orientation (e.g. a 4K desktop). Use the actual viewport.
    public static AdaptivePanelLayout MeasureWorkspace(double width, double height,
        double windowWidth, double windowHeight, double sideInset)
    {
        if (windowWidth <= 0 || windowHeight <= 0 ||
            !double.IsFinite(windowWidth) || !double.IsFinite(windowHeight))
            return Measure(width, height);
#if LAVPULSE_FIVE_ZONE_UI
        var zones = PlayerWorkspaceBounds.MeasureZones(windowWidth, windowHeight, sideInset);
        if (zones.HasRails && Math.Abs(width - zones.ContentAndRailsWidth) <= 1)
            return new(width, zones.RailWidth);
        // No asymmetric outer rail on a narrow window: use existing inline controls.
        // On short landscape phones two internal columns are still useful and
        // fit entirely within the same central workspace.
        return IsShortLandscape(windowWidth, windowHeight) ? Measure(width, height) : new(width, 0);
#else
        if (windowWidth <= windowHeight)
            return Measure(width, Math.Max(width, height));
        double preferred = PlayerWorkspaceBounds.UseExternalRails(windowWidth, windowHeight)
            ? PlayerWorkspaceBounds.NormalWidth - 2 * sideInset : PreferredContentWidth;
        // The layout policy's height comparison is only an orientation gate.
        return Measure(width, Math.Min(height, Math.Max(0, width - 1)), preferred);
#endif
    }

    public static AdaptivePanelLayout Measure(double width, double height, double preferredContentWidth = PreferredContentWidth)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return default;
        // Supply the viewport width to every panel. The shared policy determines
        // the size of the rails; it must not narrow the frame of a route.
#if LAVEYANA_SHARED_UI
        var layout = Laveyana.Maui.UI.Layout.UiRailLayout.Measure(width, height, 0, Gap,
            preferredContentWidth, MinimumSide, MaximumSide, MinimumContent, MinimumCompactSide, MinimumCompactContent);
        return new(width, layout.SideWidth, layout.HasSingleRail);
#else
        if (width <= height || width < MinimumTwoColumnWidth)
            return new(width, 0);

        if (width < MinimumWideWidth)
        {
            double side = Math.Clamp((width - Gap) * .30,
                MinimumCompactSide, Math.Min(MaximumSide, width - Gap - MinimumCompactContent));
            return new(width, side, IsTwoColumn: true);
        }

        double rail = Math.Clamp((width - preferredContentWidth - 2 * Gap) / 2, MinimumSide, MaximumSide);
        return new(width, rail);
#endif
    }
}

/// <summary>Editor actions may occupy a workspace rail or the existing inline grid, never both.</summary>
internal readonly record struct QueueEditorRailLayout(bool Wide, double Left, double Right,
    double Gap, double Gutter, bool DoneOnRail)
{
    internal static QueueEditorRailLayout Resolve(AdaptivePanelLayout layout, bool editing, bool shortWindow, bool external)
    {
        if (!editing) return default;
        if (external) return new(true, 0, 0, 0, 0, shortWindow);
        if (!layout.IsWide) return default;
        return new(true, layout.LeftColumnWidth(navigation: false),
            layout.RightColumnWidth(navigation: false), layout.ColumnSpacing, layout.RailGutter, shortWindow);
    }
}
