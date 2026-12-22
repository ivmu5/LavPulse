using Laveyana.Audio.Playback.Telemetry;
using System.Diagnostics;
using Laveyana.LavPulse.Controls;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

internal static partial class Program
{
    private static void CheckQueueViewport()
    {
        long last = Stopwatch.Frequency;
        Require(QueueViewport.CanFollow(null, last) &&
            !QueueViewport.CanFollow(last, last + 2 * Stopwatch.Frequency) &&
            QueueViewport.CanFollow(last, last + 3 * Stopwatch.Frequency),
            "Main queue follow must respect the three-second idle interval.");
        Require(QueueViewport.RemainingFollowDelay(last, last) == TimeSpan.FromSeconds(3) &&
            QueueViewport.RemainingFollowDelay(last, last + 2 * Stopwatch.Frequency) == TimeSpan.FromSeconds(1) &&
            QueueViewport.RemainingFollowDelay(last, last + 3 * Stopwatch.Frequency) == TimeSpan.Zero &&
            QueueViewport.RemainingFollowDelay(last, last + 30 * Stopwatch.Frequency) == TimeSpan.Zero &&
            QueueViewport.RemainingFollowDelay(null, last) == TimeSpan.Zero,
            "The idle return timer must expire independently of track transitions.");
        long renewed = last + 2 * Stopwatch.Frequency;
        Require(QueueViewport.RemainingFollowDelay(renewed, last + 3 * Stopwatch.Frequency) == TimeSpan.FromSeconds(2) &&
            !QueueViewport.CanFollow(last, last + 3 * Stopwatch.Frequency, QueueViewport.EditorReturnSeconds) &&
            QueueViewport.CanFollow(last, last + 10 * Stopwatch.Frequency, QueueViewport.EditorReturnSeconds) &&
            !QueueViewport.CanFollow(last, last + 60 * Stopwatch.Frequency, 0) &&
            QueueViewport.CanFollow(null, last, 0),
            "Renewed interaction, independent editor delay and disabled return must be respected.");

        Require(QueueViewport.CanFollow(null, last, 3, paused: true) &&
            !QueueViewport.CanFollow(last, last + 20 * Stopwatch.Frequency, 3, paused: true),
            "Hover interrupted ordinary following or allowed a suspended return.");
        long exit = last + 20 * Stopwatch.Frequency;
        long? restart = QueueViewport.ResumeAfterPresence(last, exit);
        Require(QueueViewport.ResumeAfterPresence(null, exit) is null && restart == exit &&
            !QueueViewport.CanFollow(restart, exit + 2 * Stopwatch.Frequency, 3) &&
            QueueViewport.CanFollow(restart, exit + 3 * Stopwatch.Frequency, 3),
            "Leaving the queue did not restart a full interval after manual scrolling.");
        long reexit = exit + 2 * Stopwatch.Frequency;
        Require(!QueueViewport.CanFollow(restart, reexit, 3, paused: true) &&
            !QueueViewport.CanFollow(QueueViewport.ResumeAfterPresence(restart, reexit), reexit + Stopwatch.Frequency, 3) &&
            !QueueViewport.CanFollow(restart, reexit + 60 * Stopwatch.Frequency, 0),
            "Re-entry or disabled return was ignored.");
        Require(QueueViewport.HasScrollEvidence(true, null, exit) &&
            QueueViewport.HasScrollEvidence(false, exit, exit + Stopwatch.Frequency / 4) &&
            !QueueViewport.HasScrollEvidence(false, exit, exit + Stopwatch.Frequency) &&
            !QueueViewport.HasScrollEvidence(false, null, exit),
            "Input evidence did not distinguish idle layout changes and recent inertia.");

        const int rowHeight = TrackListLayout.RowHeight;
        const int stride = TrackListLayout.Stride;
        const int viewport = 236;
        double tenRows = TrackListLayout.RowsHeight(10);
        double content = tenRows + QueueViewport.EndPadding(viewport, rowHeight);
        Require(QueueViewport.TrackOffset(9, stride, rowHeight, viewport, content, center: false) == 9 * stride,
            "The last track could not appear first while retaining the played history.");
        double currentTop = QueueViewport.TrackOffset(5, stride, rowHeight, viewport, content, center: false);
        Require(currentTop == 5 * stride &&
            QueueViewport.NeedsPosition(currentTop - 12, currentTop) &&
            QueueViewport.NeedsPosition(currentTop + 12, currentTop) &&
            !QueueViewport.NeedsPosition(currentTop, currentTop),
            "A visible current track must still be aligned to the top after idle.");
        Require(QueueViewport.TrackOffset(5, stride, rowHeight, viewport, tenRows, center: true) ==
            5 * stride - (viewport - rowHeight) / 2,
            "The queue editor did not center the current track.");
        Require(QueueViewport.TrackOffset(0, stride, rowHeight, viewport, rowHeight, center: true) == 0 &&
            QueueViewport.TrackOffset(9, stride, rowHeight, viewport, tenRows, center: true) == tenRows - viewport,
            "The queue editor scrolled beyond the available rows.");
        Require(TrackScanHistory.CanFollow(null, last, 0) &&
            !TrackScanHistory.CanFollow(last, last + 60 * Stopwatch.Frequency, 0) &&
            !TrackScanHistory.CanFollow(last, last + 4 * Stopwatch.Frequency, 5) &&
            TrackScanHistory.CanFollow(last, last + 5 * Stopwatch.Frequency, 5),
            "Scan history did not respect its independent return interval.");
        var history = new TrackScanHistory();
        var files = Enumerable.Range(0, 2000).Select(i => TrackFile.FromPath($"scan-{i}.mp3")).ToArray();
        history.AddActive(files[..3]);
        for (int i = 0; i < files.Length; i++)
        {
            history.Complete(new(files[i], TrackScanOutcome.Scanned, 1000, 1200, TimeSpan.FromSeconds(1)));
            if (i + 3 < files.Length) history.AddActive([files[i + 3]]);
        }
        Require(history.CompletedCount == 2000 && history.ActiveCount == 0 &&
            history.Items.Select(entry => entry.File).SequenceEqual(files) &&
            history.Items.All(entry => entry.Result is { BeforeBytes: 1000, AfterBytes: 1200 }),
            "Completed scan history was truncated or lost its statistics.");
        history.Clear();
        history.AddActive(files[..3]);
        history.Complete(new(files[1], TrackScanOutcome.Scanned, 1000, 1200, TimeSpan.Zero));
        Require(history.Items.Select(entry => entry.File).SequenceEqual(new[] { files[1], files[0], files[2] }) &&
            history.CompletedCount == 1 && history.ActiveCount == 2,
            "Out-of-order completion did not move to the history prefix.");
        double scanContent = TrackListLayout.RowsHeight(3) + QueueViewport.EndPadding(viewport, rowHeight);
        Require(QueueViewport.TrackOffset(history.CompletedCount, stride, rowHeight, viewport, scanContent, false)
            == stride, "The first active scan could not align with the viewport top.");
        Console.WriteLine("OK: queue follow, independent scan idle interval, complete history and active alignment.");
    }

    private static void CheckTrackListLayout()
    {
        CheckAdaptivePanelLayout();
        Require(TrackListLayout.MenuBodyHeight(300, double.NaN, double.PositiveInfinity, 22, 44, 30) == 204 &&
            TrackListLayout.MenuBodyHeight(300, 60, 70, 22, 44, 30) == 140 &&
            TrackListLayout.MenuBodyHeight(80, 90, 50, 22, 44, 30) == 24 &&
            TrackListLayout.MenuBodyHeight(double.NaN, 22, 0, 22, 0, 20) == 24,
            "Menu body sizing did not handle unmeasured, wrapped or very small viewports.");
        for (int width = 80; width <= 1200; width += 7)
        for (int step = 0; step <= 100; step++)
        foreach (bool right in new[] { false, true })
        {
            double distance = width * step / 100d;
            var (surface, icon, row) = TrackListLayout.SwipeOffsets(width, distance, right);
            double start = Math.Max(0, surface), end = Math.Min(width, surface + width);
            Require(Math.Abs(end - start - distance) < .0001 &&
                Math.Abs(surface + width / 2d + icon - (start + end) / 2d) < .0001 &&
                Math.Abs(row - (right ? distance : -distance)) < .0001,
                "Swipe transform exposed the wrong strip or lost icon centering.");
        }
        Require(TrackListLayout.SwipeOffsets(100, -5, true) == (-100d, 50d, 0d) &&
            TrackListLayout.SwipeOffsets(100, 110, false) == (0d, 0d, -100d),
            "Swipe transform did not clamp the gesture distance.");
        const int stride = TrackListLayout.Stride;
        const int viewport = 4 * stride;
        int[] parents = TrackListLayout.ParentIndexes([0,1,2,3,4,3,2,1,2]);
        Span<int> pinned = stackalloc int[3];
        Require(parents.SequenceEqual(new[]{-1,0,1,2,3,2,1,0,7}),
            "Flattened tree lost its parent chain.");
        Require(TrackListLayout.PinnedParents(parents,0,pinned)==0 &&
            TrackListLayout.PinnedParents(parents,4*stride,pinned)==3 &&
            pinned.SequenceEqual(new[]{1,2,3}),
            "Deep hierarchy did not retain the nearest three parents.");
        Require(TrackListLayout.PinnedParents(parents,7*stride,pinned)==1 && pinned[0]==0 &&
            TrackListLayout.PinnedParents(parents,8*stride,pinned)==2 && pinned[..2].SequenceEqual(new[]{0,7}),
            "Pinned ancestors did not switch when scrolling into a sibling.");
        Require(TrackListLayout.PinnedCapacity(3 * stride + TrackListLayout.RowHeight)==3 &&
            TrackListLayout.PinnedCapacity(2 * stride + TrackListLayout.RowHeight)==2 &&
            TrackListLayout.PinnedCapacity(TrackListLayout.RowHeight)==0,
            "Sticky rows consumed the entire viewport.");
        Require(TrackListLayout.DropdownPosition(40,20,44,800,600,240,100)==(40d,68d) &&
            TrackListLayout.DropdownPosition(720,510,44,800,600,240,100)==(552d,406d) &&
            TrackListLayout.DropdownPosition(2,40,44,240,180,224,152)==(8d,20d),
            "Dropdown did not align to its trigger, flip above, or clamp.");
        Require(TrackListLayout.ContextMenuPosition(30,40,800,600,300,250)==(34d,44d) &&
            TrackListLayout.ContextMenuPosition(790,590,800,600,300,250)==(486d,336d) &&
            TrackListLayout.ContextMenuPosition(160,150,320,300,288,268)==(24d,24d),
            "Context menu did not anchor, flip or clamp within its viewport.");
        Require(TrackListLayout.PinnedAreaHeight(0)==0 &&
            TrackListLayout.PinnedAreaHeight(1)==stride &&
            TrackListLayout.PinnedAreaHeight(3)==3*stride &&
            TrackListLayout.PinnedAreaHeight(4)==3*stride,
            "Pinned mask did not cover row gaps or respect the three-parent cap.");
        for (int i=0;i<stride;i++)
        {
            Require(TrackListLayout.PinnedParents(parents,4*stride+i,pinned)==3 &&
                pinned.SequenceEqual(new[]{1,2,3}),
                "Scrolling within a row changed the pinned chain.");
        }
        Require(TrackListLayout.CollapseAnchor(10,4*stride)==7*stride &&
            TrackListLayout.CollapseAnchor(1,4*stride)==0,
            "Collapsed row can be hidden beneath pinned ancestors.");
        Require(TrackListLayout.PinnedParents([],0,pinned)==0 &&
            TrackListLayout.PinnedParents(parents,double.NaN,pinned)==0,
            "Empty or invalid scroll state produced pinned ancestors.");
        Require(TrackListLayout.PinnedParents(TrackListLayout.ParentIndexes([0,1,1,2]),3*stride,pinned)==2 &&
            pinned[..2].SequenceEqual(new[]{0,2}),"Collapsed tree retained a removed ancestor.");
        Require(TrackListLayout.RealizedRange(1000, 100 * stride, viewport) == (98, 106),
            "A track list attached rows outside the viewport and its overscan.");
        Require(TrackListLayout.RealizedRange(0, 0, viewport) == (0, 0) &&
            TrackListLayout.RealizedRange(3, 2 * stride, viewport).End == 3,
            "An empty or short track list realized missing rows.");

        const int offset = 8 * stride;
        double survivingRows = TrackListLayout.RowsHeight(10);
        double padding = TrackListLayout.PaddingToKeepOffset(10, offset, viewport);
        Require(survivingRows + padding - viewport == offset &&
            TrackListLayout.PaddingToKeepOffset(50, offset, viewport) == 0,
            "Collapsing a folder changed its scroll offset or retained unnecessary space.");
        Console.WriteLine("OK: shared track list virtualization and folder collapse offset.");
    }

    private static void CheckAdaptivePanelLayout()
    {
        Require(AdaptivePanelLayout.PlaybackSideWidth(640) == 160 &&
            AdaptivePanelLayout.PlaybackSideWidth(1164) == 220 &&
            PlayerMotion.TrackHandoffMilliseconds == 280 &&
            PlayerMotion.Ease(0) == 0 && PlayerMotion.Ease(1) == 1,
            "Playback artwork rail or local handoff endpoints changed.");
        double previousDeckWidth = 0;
        for (int width = 608; width <= 1164; width++)
        {
            double side = AdaptivePanelLayout.PlaybackSideWidth(width);
            double center = width - 2 * side - 20;
            Require(side >= 160 && center >= 268 && center >= previousDeckWidth &&
                Math.Abs(side + 10 + center / 2 - width / 2d) < .001,
                "Landscape deck was off center, shrank during expansion, or squeezed the side rails.");
            previousDeckWidth = center;
        }
        Require(AdaptivePanelLayout.UseSplitPlayer(740, 360) &&
            !AdaptivePanelLayout.UseSplitPlayer(390, 780) &&
            !AdaptivePanelLayout.UseSplitPlayer(600, 360) &&
            !AdaptivePanelLayout.UseSplitPlayer(1000, 700) &&
            AdaptivePanelLayout.UseSingleRowTransport(600) &&
            !AdaptivePanelLayout.UseSingleRowTransport(599),
            "Responsive player modes did not follow the available viewport.");
        Require(AdaptivePanelLayout.EqualizerColumns(320, 11) == 4 &&
            AdaptivePanelLayout.EqualizerColumns(480, 11) == 6 &&
            AdaptivePanelLayout.EqualizerColumns(704, 11) == 11,
            "Equalizer column balancing did not fit the fader widths.");
        for (int width = 64; width < 1200; width++)
        {
            int columns = AdaptivePanelLayout.EqualizerColumns(width, 11);
            Require(columns is >= 1 and <= 11 && columns * 64 - 4 <= width,
                "Equalizer faders overflowed the available width.");
        }
        Require(IconContrast.DarkIcon(1, "player_next.png") &&
            !IconContrast.DarkIcon(0, "player_next.png") &&
            IconContrast.DarkIcon(1, "player_delete.png") &&
            !IconContrast.DarkIcon(0, "player_delete.png") &&
            IconContrast.UseLightSuffix("player_next.png", true) &&
            !IconContrast.UseLightSuffix("player_play.png", true) &&
            IconContrast.UseLightSuffix("player_play.png", false),
            "Transport icon contrast did not respect the actual asset variants.");
        double dark = IconContrast.BlendLuminance(.05,.05,.05,1,1,0,0);
        double bright = IconContrast.BlendLuminance(.05,.05,.05,1,1,0,1);
        Require(!IconContrast.DarkIcon(dark, "player_queue_add.png") &&
            IconContrast.DarkIcon(bright, "player_queue_add.png") &&
            !IconContrast.DarkText(dark) && IconContrast.DarkText(bright),
            "Swipe foreground did not change contrast as its tint became bright.");
        Require(IconContrast.DarkIconWeight(dark, "player_queue_add.png") == 0 &&
            IconContrast.DarkIconWeight(bright, "player_queue_add.png") == 1 &&
            IconContrast.DarkTextWeight(dark) == 0 && IconContrast.DarkTextWeight(bright) == 1,
            "Swipe crossfade endpoints were not fully light/dark.");
        double previousWeight = 0;
        bool intermediate = false;
        for (int i = 0; i <= 1000; i++)
        {
            double weight = IconContrast.DarkIconWeight(i / 1000d, "player_queue_add.png");
            Require(weight >= previousWeight && weight is >= 0 and <= 1,
                "Swipe foreground interpolation was not continuous and monotonic.");
            intermediate |= weight is > 0 and < 1;
            previousWeight = weight;
        }
        Require(intermediate && PlayerMotion.SwipeTint(0, 200) == 0 &&
            PlayerMotion.SwipeTint(50, 200) > 0 && PlayerMotion.SwipeTint(200, 200) == 1 &&
            PlayerMotion.OverlayReveal(0) == 0 && PlayerMotion.OverlayReveal(.06) is > 0 and < 1 &&
            PlayerMotion.OverlayReveal(.12) == 1,
            "Gesture tint or menu reveal did not preserve its animation endpoints.");
        for (int channel=0; channel<=255; channel++)
        {
            double value=channel/255d;
            double l=IconContrast.Luminance(value,value,value);
            Require(IconContrast.Contrast(l, IconContrast.DarkText(l) ? 0 : 1) >= 4.5,
                "Swipe caption contrast fell below 4.5:1 on a solid surface.");
        }
        Require(TrackListLayout.ClassifyTouch(5, 6, 12) == ListTouchIntent.Pending &&
            TrackListLayout.ClassifyTouch(15, 2, 12) == ListTouchIntent.Horizontal &&
            TrackListLayout.ClassifyTouch(-20, 3, 12) == ListTouchIntent.Horizontal &&
            TrackListLayout.ClassifyTouch(4, 18, 12) == ListTouchIntent.Vertical &&
            TrackListLayout.ClassifyTouch(14, 14, 12) == ListTouchIntent.Vertical,
            "Touch intent did not preserve taps, both swipe directions or vertical scrolling.");
        Require(!AdaptivePanelLayout.Measure(390, 780).IsWide &&
            !AdaptivePanelLayout.Measure(AdaptivePanelLayout.MinimumTwoColumnWidth - 1, 300).IsWide,
            "Portrait or an extremely narrow window should remain compact.");
        var phone = AdaptivePanelLayout.Measure(640, 360);
        Require(phone.IsWide && phone.IsTwoColumn && phone.ContentWidth >= 400 &&
            phone.LeftColumnWidth(navigation: false) == 0 &&
            phone.RightColumnWidth(navigation: true) == 0,
            "Landscape phone kept an unused rail.");
        for (int width = (int)AdaptivePanelLayout.MinimumTwoColumnWidth; width < AdaptivePanelLayout.MinimumWideWidth; width++)
        {
            var size = AdaptivePanelLayout.Measure(width, 360);
            Require(size.IsTwoColumn && size.Width == width &&
                size.ContentWidth >= AdaptivePanelLayout.MinimumCompactContent &&
                size.SideWidth >= AdaptivePanelLayout.MinimumCompactSide &&
                size.ColumnSpacing == 0 && size.RailGutter == AdaptivePanelLayout.Gap,
                "Two-column layout compressed the main list or allocated a phantom gutter.");
            foreach (bool navigation in new[] { false, true })
                Require(Math.Abs(size.LeftColumnWidth(navigation) + size.RightColumnWidth(navigation) +
                    size.ContentWidth - size.Width) < .001,
                    "Two-column width accounting lost available space.");
        }
        var portrait = AdaptivePanelLayout.Measure(900, 1200);
        Require(!portrait.IsWide && portrait.Width == 900 && portrait.ContentWidth == 900,
            "Portrait unexpectedly allocated side rails.");
        Require(AdaptivePanelLayout.Measure(780, 400).IsTwoColumn &&
            !AdaptivePanelLayout.Measure(900, 900).IsWide &&
            AdaptivePanelLayout.Measure(double.NaN, 500).Width == 0 &&
            AdaptivePanelLayout.Measure(900, 0).Width == 0,
            "Invalid, square or narrow windows activated the wide layout.");
        var boundary = AdaptivePanelLayout.Measure(AdaptivePanelLayout.MinimumWideWidth, 400);
        Require(boundary.IsThreeColumn && boundary.SideWidth == AdaptivePanelLayout.MinimumSide &&
            boundary.ContentWidth == AdaptivePanelLayout.MinimumContent,
            "Wide layout boundary compressed the main panel.");
        for (int width = 320; width <= 2400; width++)
        {
            var workspace = PlayerWorkspaceBounds.Measure(width, 400, 16, 14, 44);
            var size = AdaptivePanelLayout.Measure(workspace.Width, workspace.Height);
            Require(workspace.X >= 0 && workspace.X * 2 + workspace.Width == width &&
                workspace.Y >= 44 && workspace.Y + workspace.Height <= 400 &&
                size.Width == workspace.Width &&
                (!size.IsThreeColumn || (size.SideWidth is >= 180 and <= 240 && size.ContentWidth >= 420)) &&
                (!size.IsTwoColumn || size.ContentWidth >= 320),
                "Adaptive layout exceeded its window or rail constraints.");
        }
        Require(PlayerWorkspaceBounds.Measure(1920, 1080, 16, 14, 44) == new PlayerWorkspaceBounds(596, 58, 728, 1010) &&
            PlayerWorkspaceBounds.Measure(1500, 480, 16, 14, 44) == new PlayerWorkspaceBounds(184, 50, 1132, 424) &&
            PlayerWorkspaceBounds.Measure(844, 390, 12, 14) == new PlayerWorkspaceBounds(12, 6, 820, 378) &&
            PlayerWorkspaceBounds.Measure(390, 780, 12, 14) == new PlayerWorkspaceBounds(12, 14, 366, 754) &&
            PlayerWorkspaceBounds.Measure(320, 640, 10, 8) == new PlayerWorkspaceBounds(10, 8, 300, 620) &&
            PlayerWorkspaceBounds.Measure(8, 10, 16, 14, 44) == new PlayerWorkspaceBounds(4, 10, 0, 0) &&
            PlayerWorkspaceBounds.Measure(390, double.NaN, 12, 14) == default,
            "The player reference frame moved, exceeded the viewport, or counted insets twice.");
        // Ordinary desktop windows need external rails even though the
        // original centered 760-DIP player frame is narrower than its height.
        foreach (var (windowWidth, windowHeight) in new[] { (1144, 800), (1280, 900), (1920, 1080), (2560, 1440), (3840, 2160) })
        {
            var player = PlayerWorkspaceBounds.Measure(windowWidth, windowHeight, 16, 14, 44);
            var withRails = PlayerWorkspaceBounds.Measure(windowWidth, windowHeight, 16, 14, 44, includeRails: true);
            var rails = AdaptivePanelLayout.MeasureWorkspace(withRails.Width, withRails.Height, windowWidth, windowHeight, 16);
            Require(rails.IsThreeColumn && rails.ContentWidth == player.Width &&
                Math.Abs(withRails.X + rails.SideWidth + rails.ColumnSpacing - player.X) < .001 &&
                withRails.Y == player.Y && withRails.Height == player.Height &&
                withRails.X * 2 + withRails.Width == windowWidth,
                "Desktop rails displaced the original centered player or disappeared in a tall workspace.");
        }
        foreach (var (windowWidth, windowHeight) in new[] { (390, 780), (900, 1200), (1000, 700), (844, 390), (1500, 480) })
        {
            var player = PlayerWorkspaceBounds.Measure(windowWidth, windowHeight, 16, 14, 44);
            var withRails = PlayerWorkspaceBounds.Measure(windowWidth, windowHeight, 16, 14, 44, includeRails: true);
            Require(player == withRails, "Compact or short landscape workspace lost its existing geometry.");
        }
        var tallDesktop = AdaptivePanelLayout.MeasureWorkspace(1232, 2090, 3840, 2160, 16);
        Require(tallDesktop.IsThreeColumn && tallDesktop.ContentWidth == 728,
            "The capped workspace aspect ratio must not hide desktop rails.");
#if LAVPULSE_FIVE_ZONE_UI
        // Every route has the exact same primary frame. Notifications use
        // the reserved auxiliary zone without widening the route.
        for (int windowWidth = 320; windowWidth <= 3840; windowWidth++)
        {
            const double height = 900, inset = 16;
            var center = PlayerWorkspaceBounds.Measure(windowWidth, height, inset, 14, 44);
            var zones = PlayerWorkspaceBounds.MeasureZones(windowWidth, height, inset);
            var context = PlayerWorkspaceBounds.Measure(windowWidth, height, inset, 14, 44, includeRails: true);
            Require(zones.ContentWidth == center.Width &&
                Math.Abs(zones.ContentX + inset - center.X) < .001 &&
                center.Y == context.Y && center.Height == context.Height &&
                Math.Abs(context.X * 2 + context.Width - windowWidth) < .001,
                "A route changed the reference workspace geometry.");
            if (!zones.HasRails) Require(center == context, "Compact route introduced an asymmetric rail.");
            else
            {
                var layout = AdaptivePanelLayout.MeasureWorkspace(context.Width, context.Height, windowWidth, height, inset);
                Require(layout.IsThreeColumn && layout.ContentWidth == center.Width &&
                    Math.Abs(context.X + layout.SideWidth + layout.ColumnSpacing - center.X) < .001,
                    "Context rails displaced the reference center.");
            }
            if (zones.HasAuxiliary)
            {
                double right = PlayerWorkspaceBounds.CompactRightInset(windowWidth, height, inset);
                Require(right >= 0 && Math.Abs(right - (zones.LeadingX + inset)) < .001,
                    "The compact rail and left exit zone were not symmetric.");
            }
        }
        Require(!PlayerWorkspaceBounds.MeasureZones(1295, 800, 16).HasAuxiliary &&
            PlayerWorkspaceBounds.MeasureZones(1296, 800, 16).HasAuxiliary,
            "The five-zone breakpoint must leave room for both 64-DIP auxiliary rails.");
#endif
        var large = AdaptivePanelLayout.Measure(1132, 424);
        Require(large.IsThreeColumn && large.ContentWidth == 628 && large.SideWidth == 240,
            "A wide workspace changed its centered content or used the wrong rails.");
    }

    private static void CheckQueueMarqueeMotion()
    {
        const float overflow = 180;
        const float centerY = 32;
        const float fontSize = 13;
        float baseline = QueueMarqueeMotion.Baseline(centerY, fontSize);
        foreach (bool status in new[] { false, true })
        foreach (bool artist in new[] { false, true })
        {
            int count = 1 + (status ? 1 : 0) + (artist ? 1 : 0);
            var (top, height) = QueueMarqueeMotion.LineLayout(4, 44, status, artist);
            Require(Math.Abs(top + count * height / 2 - 26) < .001 &&
                top >= 4 && top + count * height <= 48.001,
                "Queue text group is not vertically centered.");
        }
        Require(QueueMarqueeMotion.Offset(0, 10) == 0 &&
            QueueMarqueeMotion.Offset(-1, 10) == 0 &&
            QueueMarqueeMotion.Offset(overflow, 0) == 0,
            "A non-overflowing queue label tried to scroll.");

        double travel = overflow / 18d;
        double cycle = 2 * travel + 2.4;
        Require(QueueMarqueeMotion.Offset(overflow, 1.2) == 0 &&
            Math.Abs(QueueMarqueeMotion.Offset(overflow, 1.2 + travel) - overflow) < .001 &&
            Math.Abs(QueueMarqueeMotion.Offset(overflow, cycle) - 0) < .001,
            "The queue marquee did not pause at both ends.");

        for (double time = 0; time <= cycle * 3; time += 1d / 120)
        {
            float x = QueueMarqueeMotion.Offset(overflow, time);
            Require(float.IsFinite(x) && x >= 0 && x <= overflow &&
                QueueMarqueeMotion.Baseline(centerY, fontSize) == baseline,
                "Queue marquee motion changed the vertical baseline or exceeded the horizontal clip.");
        }
        string title = "Robbe, NIKSTER & ExtraGirl - Melody (Extended Mix)";
        var chunks = QueueTextFragments.Split(title);
        Require(chunks.Length > 2 && string.Concat(chunks) == title &&
            chunks.All(chunk => chunk.Length > 0 && !chunk.Contains('\n') && !chunk.Contains('\r')),
            "Long names must be rendered as short unbreakable fragments on the same baseline.");
        string withEmoji = "Test 👩‍🎤🎧 on Windows and Android";
        Require(string.Concat(QueueTextFragments.Split(withEmoji)) == withEmoji,
            "Marquee segmentation corrupted a multi-codepoint Unicode grapheme.");
        Console.WriteLine("OK: queue marquee does not wrap long titles or Unicode text.");
    }

    private static async Task CheckDynamicScanBudgetAsync()
    {
        var slots = new TrackAnalysisSlots(1);
        var original = slots.ParallelismSnapshot();
        slots.SetParallelism(1);
        Require(!original.Changed!.IsCompleted, "An unchanged limit invalidated its snapshot.");

        TrackFile[] files = Enumerable.Range(0, 4)
            .Select(i => TrackFile.FromPath($"dynamic-{i}.mp3")).ToArray();
        TaskCompletionSource[] started = files.Select(_ => new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        TaskCompletionSource[] release = files.Select(_ => new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var drainedTwo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drainedOne = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(5);
        using var lifetime = new CancellationTokenSource();
        using var batch = new TrackScanBatch(slots.ParallelismSnapshot, lifetime.Token);
        var pass = batch.RunAsync(files, async (file, token) =>
        {
            await slots.AcquireAsync(true, token);
            try
            {
                int i = Array.IndexOf(files, file);
                started[i].TrySetResult();
                await release[i].Task.WaitAsync(token);
                return true;
            }
            finally { slots.Release(true); }
        }, (active, done, _) =>
        {
            if (done == 1 && active.Count == 2) drainedTwo.TrySetResult();
            if (done == 2 && active.Count == 1) drainedOne.TrySetResult();
        }, _ => { });
        try
        {
            await started[0].Task.WaitAsync(timeout);
            Require(!started[1].Task.IsCompleted, "Initial budget was exceeded.");
            slots.SetParallelism(3);
            Require(original.Changed.IsCompleted, "Increasing the budget did not wake the batch.");
            await Task.WhenAll(started[1].Task, started[2].Task).WaitAsync(timeout);
            // All three workers are still blocked: no completion caused this expansion.
            slots.SetParallelism(1);
            release[0].TrySetResult();
            await drainedTwo.Task.WaitAsync(timeout);
            Require(!started[3].Task.IsCompleted, "A decreased limit started another scan.");
            release[1].TrySetResult();
            await drainedOne.Task.WaitAsync(timeout);
            Require(!started[3].Task.IsCompleted, "A decreased limit admitted work before draining.");
            release[2].TrySetResult();
            await started[3].Task.WaitAsync(timeout);
            release[3].TrySetResult();
            Require(await pass.WaitAsync(timeout) == (4, 0, 0),
                "Resizing the batch lost results or cancelled an active worker.");
        }
        finally
        {
            lifetime.Cancel();
            foreach (var gate in release) gate.TrySetResult();
            await pass.WaitAsync(timeout);
        }
        Console.WriteLine("OK: running scan expands immediately and drains safely after a budget reduction.");
    }

    private static void CheckAdaptiveComputePressure()
    {
        var policy = new Laveyana.LavPulse.Tracks.AdaptiveComputeBudget(4);
        policy.Observe(90, false, true);
        Require(policy.Limit == 4, "One CPU spike reduced the budget.");
        policy.Observe(90, false, true);
        Require(policy.Limit == 3, "Sustained CPU pressure did not reduce admission.");
        for (int i = 0; i < 2; i++) policy.Observe(95, false, true);
        Require(policy.Limit == 3, "Cooldown did not suppress oscillation.");
        for (int i = 0; i < 4; i++) policy.Observe(30, false, true);
        Require(policy.Limit == 3, "Recovery occurred before sustained low pressure.");
        policy.Observe(30, false, true);
        Require(policy.Limit == 4, "Sustained low pressure did not restore one lane.");
        policy.Configure(3, true, true);
        policy.Observe(null, true, true);
        Require(policy.Limit == 2, "Audio pressure did not work without diagnostic CPU data.");
        for (int i = 0; i < 2; i++) policy.Observe(null, true, true);
        for (int i = 0; i < 10; i++) policy.Observe(null, false, true);
        Require(policy.Limit == 2, "Unknown CPU was treated as low load.");
        policy.Observe(null, true, true);
        Require(policy.Limit == 1, "Repeated audio pressure did not reduce admission.");
        for (int i = 0; i < 12; i++) policy.Observe(100, true, true);
        Require(policy.Limit == 1, "Adaptive admission starved ordinary work.");
        policy.Configure(4, true, false);
        Require(policy.Limit == 2, "Playback stop discarded pressure-induced reduction.");
        policy.Observe(null, false, false);
        Require(policy.Limit == 4, "Idle policy retained an unnecessary reduction.");
        policy.Configure(6, false, true);
        for (int i = 0; i < 12; i++) policy.Observe(100, true, true);
        Require(policy.Limit == 6, "Adaptive policy overrode manual settings.");
        policy.Configure(4, true, false);
        policy.Observe(90, false, true);
        policy.ResetEvidence();
        policy.Observe(90, false, true);
        Require(policy.Limit == 4, "Discontinuous sample preserved stale pressure evidence.");

        var counter = new PlaybackPressureCounter();
        long budget = System.Diagnostics.Stopwatch.Frequency * 480L / 48000;
        counter.Record(budget, 480);
        counter.Record(budget + 1, 480);
        counter.Record(budget + 1, 0);
        Require(counter.LateBlocks == 1, "Render pressure counter misclassified the audio deadline.");
    }

    private static async Task CheckManualScanControlsAsync()
    {
        CheckAdaptiveComputePressure();
        await CheckDynamicScanBudgetAsync();
        try { using var invalid = new TrackScanBatch(0, default); throw new Exception("Zero scan parallelism accepted."); }
        catch (ArgumentOutOfRangeException) { }
        try { using var invalid = new TrackScanBatch(-1, default); throw new Exception("Negative scan parallelism accepted."); }
        catch (ArgumentOutOfRangeException) { }
        Require(ComputeBudgetPolicy.Resolve(8, processors: 2) == 2 &&
            ComputeBudgetPolicy.Resolve(32, processors: 64) == 32 &&
            ComputeBudgetPolicy.Resolve(int.MaxValue, processors: 64) == 64 &&
            ComputeBudgetPolicy.Resolve(1, processors: 0) == 1,
            "A manual budget exceeded processor capacity or retained the eight-slot cap.");
        Require(ComputeBudgetPolicy.Resolve(0, processors: 1) == 1 &&
            ComputeBudgetPolicy.Resolve(0, processors: 2) == 2 &&
            ComputeBudgetPolicy.Resolve(0, processors: 4) == 3 &&
            ComputeBudgetPolicy.Resolve(0, processors: 8) == 5 &&
            ComputeBudgetPolicy.Resolve(0, processors: 64) == 9 &&
            ComputeBudgetPolicy.OrdinaryLimit(1, processors: 8) == 1,
            "Automatic budget changed the historical load envelope or removed the minimum ordinary lane.");
        Require(ComputeBudgetPolicy.MigrateLegacy(0) == 0 &&
            ComputeBudgetPolicy.MigrateLegacy(-1) == 0 &&
            ComputeBudgetPolicy.MigrateLegacy(4) == 5 &&
            ComputeBudgetPolicy.MigrateLegacy(int.MaxValue) == 9 &&
            ComputeBudgetPolicy.OrdinaryLimit(ComputeBudgetPolicy.MigrateLegacy(4), processors: 8) == 4,
            "Legacy preference migration lost auto mode or changed the ordinary scan envelope.");

        Require(ComputeBudgetPolicy.OrdinaryLimit(0, 8, playing: false) == 4 &&
            ComputeBudgetPolicy.OrdinaryLimit(0, 8, playing: true) == 3 &&
            ComputeBudgetPolicy.OrdinaryLimit(0, 2, playing: true) == 1 &&
            ComputeBudgetPolicy.OrdinaryLimit(0, 1, playing: true) == 1 &&
            ComputeBudgetPolicy.OrdinaryLimit(8, 16, playing: true) ==
                ComputeBudgetPolicy.OrdinaryLimit(8, 16, playing: false),
            "Playback headroom removed the minimum lane or overrode a manual budget.");

        TrackFile[] files = [TrackFile.FromPath("first.mp3"), TrackFile.FromPath("second.mp3"),
            TrackFile.FromPath("third.mp3"), TrackFile.FromPath("fourth.mp3")];
        using var skip = new TrackScanBatch(2, default);
        var timeout = TimeSpan.FromSeconds(5);
        var activeTracks = new TaskCompletionSource<IReadOnlyList<TrackFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new List<TrackFile>();
        var results = new List<TrackScanResult>();
        var pass = skip.RunAsync(files, async (file, token) =>
        {
            if (file == files[0]) await finishFirst.Task.WaitAsync(token);
            else if (file == files[1]) await Task.Delay(Timeout.Infinite, token);
            else if (file == files[2])
            {
                thirdStarted.SetResult();
                throw new InvalidDataException("Simulated scan error.");
            }
            return file != files[3]; // Its analysis became available between listing and execution.
        }, (active, _, _) => activeTracks.TrySetResult(active), completed.Add,
            (file, _) => ValueTask.FromResult<long?>(file == files[0] && finishFirst.Task.IsCompleted ? 1600 : 1000),
            results.Add);
        Require((await activeTracks.Task.WaitAsync(timeout)).SequenceEqual(files[..2]) && !thirdStarted.Task.IsCompleted,
            "The scan did not show both active tracks or started a third track too early.");
        skip.Skip(files[1]);
        await thirdStarted.Task.WaitAsync(timeout);
        finishFirst.SetResult();
        Require(await pass.WaitAsync(timeout) == (1, 2, 1) && completed.SequenceEqual([files[0]]),
            "Skipping the second row interrupted another active scan or reported already analyzed work as new.");
        var success = results.Single(result => ReferenceEquals(result.File, files[0]));
        Require(results.Count == 4 && success.Outcome == TrackScanOutcome.Scanned &&
            success.BeforeBytes == 1000 && success.AfterBytes == 1600 &&
            success.Elapsed >= TimeSpan.Zero &&
            results.Count(result => result.Outcome == TrackScanOutcome.Skipped) == 2 &&
            results.Count(result => result.Outcome == TrackScanOutcome.Failed) == 1,
            "Scan results lost per-track sizes, elapsed time or completion status.");

        using var stop = new TrackScanBatch(3, default);
        int work = 0;
        var stoppedResults = new List<TrackScanResult>();
        var stopped = stop.RunAsync(files, async (_, token) =>
        {
            work++;
            await Task.Delay(Timeout.Infinite, token);
            return true;
        }, (_, _, _) => { }, _ => throw new InvalidOperationException("Cancelled scan was counted."),
            finishedRow: stoppedResults.Add);
        stop.Stop();
        Require(await stopped.WaitAsync(timeout) == (0, 0, 0) && work == 3,
            "Stopping a parallel scan started a queued track or counted a skip.");
        Require(stoppedResults.Count == 3 && stoppedResults.All(result =>
            result.Outcome == TrackScanOutcome.Stopped && result.Elapsed >= TimeSpan.Zero),
            "Cancelled scan rows were not finalized.");

        using var interruptedScan = new TrackScanBatch(1, default);
        var workerCanExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var presentationFailure = new InvalidOperationException("Simulated progress presentation failure.");
        var cancellationFailure = new IOException("Simulated cancellation callback failure.");
        var interrupted = interruptedScan.RunAsync([files[0]], async (_, token) =>
        {
            using var registration = token.Register(() => throw cancellationFailure);
            await workerCanExit.Task;
            token.ThrowIfCancellationRequested();
            return true;
        }, (_, _, _) => throw presentationFailure, _ => { });
        bool returnedBeforeWorker = interrupted.IsCompleted;
        workerCanExit.SetResult();
        try
        {
            await interrupted.WaitAsync(timeout);
            throw new InvalidOperationException("An aborted scan did not report its errors.");
        }
        catch (AggregateException ex)
        {
            var causes = ex.Flatten().InnerExceptions;
            Require(!returnedBeforeWorker && causes.Contains(presentationFailure) && causes.Contains(cancellationFailure),
                "Aborting a scan left work running or lost either the presentation or cancellation error.");
        }
        Console.WriteLine("OK: a failed scan presentation drains workers even when cancellation callbacks fail.");

        using var unavailableSize = new TrackScanBatch(1, default);
        var measured = new List<TrackScanResult>();
        var sizeFailure = await unavailableSize.RunAsync([files[0]], (_, _) => Task.FromResult(true),
            (_, _, _) => { }, _ => { },
            (_, _) => throw new IOException("Simulated unavailable storage"), measured.Add);
        Require(sizeFailure == (1, 0, 0) && measured.Single() is
            { BeforeBytes: null, AfterBytes: null, Outcome: TrackScanOutcome.Scanned },
            "Failed storage measurement changed a successful analysis outcome.");

        var slots = new TrackAnalysisSlots(2);
        Require(!slots.TryAcquireHelper(1) && slots.TryAcquireHelper(4) && !slots.TryAcquireHelper(4),
            "The optional analysis lane exceeded its resource limit.");
        slots.ReleaseHelper();
        Require(slots.TryAcquireHelper(4), "The analysis lane was not released.");
        slots.ReleaseHelper();
        await slots.AcquireAsync(scan: true, default);
        await slots.AcquireAsync(scan: true, default);
        var waitingScan = slots.AcquireAsync(scan: true, default).AsTask();
        Require(!waitingScan.IsCompleted && slots.AcquireAsync(scan: false, default).IsCompletedSuccessfully,
            "Scans exceeded their limit or blocked the reserved PCM slot.");
        slots.SetParallelism(3);
        await waitingScan.WaitAsync(timeout);
        slots.SetParallelism(1);
        var waitingAfterDecrease = slots.AcquireAsync(scan: true, default).AsTask();
        slots.Release(scan: true);
        slots.Release(scan: true);
        Require(!waitingAfterDecrease.IsCompleted, "The decreased limit allowed an extra scan.");
        slots.Release(scan: true);
        await waitingAfterDecrease.WaitAsync(timeout);
        slots.Release(scan: true);
        slots.Release(scan: false);
        Console.WriteLine("OK: configurable parallel scanning, active tracks, targeted skips, and cancellation.");
    }
}
