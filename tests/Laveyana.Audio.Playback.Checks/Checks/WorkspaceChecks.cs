using System.Diagnostics;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse;
using Laveyana.LavPulse.Controls;

internal static partial class Program
{
    private static void CheckSharedOverlayCoordinates()
    {
        Require(SharedOverlayCoordinates.Map(40, 65, 20, 35, 100, 100, 100, 100) == (20d, 30d),
            "Workspace point did not subtract the actual root offset.");
        Require(SharedOverlayCoordinates.Map(90, 100, 40, 50, 100, 200, 200, 400) == (100d, 100d),
            "Workspace point did not account for native bounds scaling.");
        Require(SharedOverlayCoordinates.Map(0, 0, 20, 35, 100, 100, 100, 100) == (-20d, -35d),
            "Out-of-bounds point was prematurely clamped instead of letting the host fit it.");
        Require(SharedOverlayCoordinates.Map(1, 2, 0, 0, 0, 10, 10, 10) is null &&
            SharedOverlayCoordinates.Map(double.NaN, 2, 0, 0, 10, 10, 10, 10) is null &&
            SharedOverlayCoordinates.Map(1, 2, 0, 0, 10, 10, double.PositiveInfinity, 10) is null,
            "An unmeasured or invalid root admitted a point menu.");
    }

    private static void CheckFeedbackOverlaySession()
    {
        var mapped = FeedbackOverlayGeometry.Map(5, 10, 10, 20, 40, 60, 20, 40,
            20, 30, 200, 200, 100, 100);
        Require(mapped == (15d, 25d), "Wheel pointer did not account for both native scales and offsets.");
        Require(FeedbackOverlayGeometry.Map(-5, 30, 10, 20, 40, 60, 20, 40,
            20, 30, 200, 200, 100, 100) == (5d, 45d), "Pointer outside source was incorrectly clamped.");
        Require(FeedbackOverlayGeometry.Map(5, 10, 0, 20, 40, 60, 20, 40,
            20, 30, 200, 200, 100, 100) is null &&
            FeedbackOverlayGeometry.Map(double.NaN, 10, 10, 20, 40, 60, 20, 40,
            20, 30, 200, 200, 100, 100) is null, "Unmeasured or invalid wheel accepted a pointer.");

        int closes = 0;
        var selection = new FeedbackOverlaySelection();
        selection.TryChoose("tempo", "half", () => { closes++; return true; });
        selection.TryChoose("phase", "late", () => { closes++; return true; });
        Require(closes == 1 && selection.Take(true) == ("tempo", "half") && selection.Take(true) is null,
            "Wheel did not commit the first successful selection exactly once.");
        var rejected = new FeedbackOverlaySelection();
        rejected.TryChoose("tempo", null, () => false);
        Require(rejected.Take(true) is null, "Rejected wheel closure published feedback.");
        var cancelled = new FeedbackOverlaySelection();
        cancelled.TryChoose("tempo", null, () => true);
        Require(cancelled.Take(false) is null && cancelled.Take(true) is null,
            "Cancelled wheel session published feedback.");

        var dismissed = new FeedbackOverlaySelection();
        Require(dismissed.Take(false) is null, "Back dismissal produced feedback.");
        dismissed.TryChoose("tempo", "half", () => { closes++; return true; });
        Require(closes == 1 && dismissed.Take(true) is null,
            "Delayed native release after dismissal closed another session or published feedback.");

        var failed = new FeedbackOverlaySelection();
        try { failed.TryChoose("phase", "late", () => throw new InvalidOperationException("injected close failure")); }
        catch (InvalidOperationException) { }
        failed.TryChoose("tempo", "half", () => { closes++; return true; });
        Require(closes == 1 && failed.Take(true) is null, "A failed wheel close allowed a second selection.");
    }

    private static void CheckWorkspaceVisualOwners()
    {
        var registry = new WorkspaceVisualOwners<object, object>();
        var rootA = new object(); var rootB = new object();
        var ownerA = new object(); var ownerB = new object();
        var palette = new object(); var dropdown = new object(); var detached = new object();
        var parents = new Dictionary<object, object> { [palette] = rootA, [dropdown] = palette };
        var direct = new Dictionary<object, object>();
        bool active = true;
        object? Find(object element) => registry.Find(element, item => parents.GetValueOrDefault(item),
            item => direct.GetValueOrDefault(item), (_, _) => active);
        registry.Register(rootA, ownerA);
        registry.Register(rootB, ownerB);
        Require(ReferenceEquals(Find(dropdown), ownerA) && Find(detached) is null,
            "Sibling overlay did not resolve its own workspace or a detached visual found an owner.");
        bool rejected = false;
        try { registry.Register(rootA, ownerB); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && ReferenceEquals(Find(dropdown), ownerA), "A second owner replaced a live root.");
        registry.Unregister(rootA, ownerB);
        Require(ReferenceEquals(Find(dropdown), ownerA), "Unrelated cleanup removed the root owner.");
        parents[palette] = rootB;
        Require(ReferenceEquals(Find(dropdown), ownerB), "Reparented visual retained the previous workspace.");
        active = false;
        Require(Find(dropdown) is null, "Stopped workspace still resolved an owner.");
        active = true;
        direct[palette] = ownerA;
        Require(ReferenceEquals(Find(dropdown), ownerA), "Direct player ancestry was not preferred.");
        direct.Clear();
        registry.Unregister(rootB, ownerB);
        Require(Find(dropdown) is null, "Unregistered root still resolved its owner.");
        registry.Register(rootB, ownerA);
        registry.Unregister(rootB, ownerB);
        Require(ReferenceEquals(Find(dropdown), ownerA), "Late cleanup removed replacement ownership.");
    }

    private static void CheckEditorOverlayTarget()
    {
        var tokens = new List<string> { "Artist", "Remix" };
        Require(EditorOverlayTarget.IsCurrent(true, 1, tokens, "Remix"),
            "A valid editor chip was rejected.");
        Require(!EditorOverlayTarget.IsCurrent(false, 1, tokens, "Remix") &&
            !EditorOverlayTarget.IsCurrent(true, -1, tokens, "Remix"),
            "A detached or invalid chip accepted a stale action.");
        tokens.RemoveAt(0);
        Require(!EditorOverlayTarget.IsCurrent(true, 1, tokens, "Remix"),
            "A shifted chip accepted its previous index.");
        tokens[0] = "Other";
        Require(!EditorOverlayTarget.IsCurrent(true, 0, tokens, "Remix"),
            "A changed chip accepted a stale action.");
    }

    private static void CheckSharedMessageDecision()
    {
        var decision = new SharedMessageDecision();
        int closes = 0;
        Require(!decision.IsAccepted(true), "Programmatic dismissal without a choice was accepted.");
        Require(!decision.TryAccept(() => { closes++; return false; }) &&
            !decision.IsAccepted(true), "A stale session accepted a confirmation.");
        Require(decision.TryAccept(() => { closes++; return true; }), "The first valid choice was not accepted.");
        Require(!decision.TryAccept(() => { closes++; return true; }), "A duplicate choice replaced the first.");
        Require(closes == 2 && decision.IsAccepted(true) && !decision.IsAccepted(false),
            "Confirmation repeated its close or ignored failed cleanup.");
        var failure = new SharedMessageDecision();
        try { failure.TryAccept(() => throw new InvalidOperationException("injected close failure")); }
        catch (InvalidOperationException) { }
        Require(!failure.IsAccepted(true), "A throwing close accepted the confirmation.");
    }

    private static void CheckWorkspaceNavigationAndDrafts()
    {
#if !LAVPULSE_OWNED_WORKSPACE
        CheckTypedForwardHistory();
#endif
        CheckReversiblePrimaryPanels();
        CheckInformationPageTransitions();
        CheckSharedMessageDecision();
        CheckSharedOverlayCoordinates();
        CheckWorkspaceVisualOwners();
        CheckEditorOverlayTarget();
        CheckFeedbackOverlaySession();
        CheckInformationDepartureAsync().GetAwaiter().GetResult();
        CheckPreparedLibraryTreeAsync().GetAwaiter().GetResult();
#if LAVPULSE_OWNED_WORKSPACE
        CheckSharedNavigationInput();
        CheckNativeGesturePolicy();
#endif
        var editor = new object();
        var pages = new Stack<object>([editor, new object(), new object()]);
        var overlays = new Stack<int>([1, 2]);
        bool panelOpen = true;
        bool ClosePanel()
        {
            bool wasOpen = panelOpen;
            panelOpen = false;
            return wasOpen;
        }

        bool Back() => WorkspaceBackNavigation.TryBack(() => overlays.TryPop(out _),
            () => pages.TryPop(out _), ClosePanel);
        Require(Back() && overlays.Count == 1 && pages.Count == 3 && panelOpen &&
            Back() && overlays.Count == 0 && pages.Count == 3 && panelOpen,
            "Back dismissed a page underneath a nested overlay.");
        Require(Back() && pages.Count == 2 && panelOpen && Back() && ReferenceEquals(pages.Peek(), editor) && panelOpen &&
            Back() && pages.Count == 0 && panelOpen && Back() && !panelOpen && !Back(),
            "The same editor and parent panel must remain available until their own Back actions.");

        string title = string.Concat(Enumerable.Repeat("Очень длинное название 🎵 ", 40));
        var first = new TrackCatalogDraft(title, [new("Исполнитель", ArtistId: Guid.NewGuid())],
            [new("Remix", "Версия", [new("Другой исполнитель", Role: "Remixer")])]);
        var second = TrackCatalogText.Parse(new("Другой трек", "Тот же исполнитель"));
        var proposal = new TrackImportMetadataProposal("Demo.mp3", null, null, new(title, "Исполнитель"));
        TrackEditorRequest[] requests = [new(proposal, first), new(proposal, second)];
        var cloned = first with { Artists = [.. first.Artists], Versions = [first.Versions[0] with { Artists = [.. first.Versions[0].Artists] }] };
        Require(!TrackEditorDrafts.HasChanges(requests, [cloned, second]) && cloned.Title == title &&
            TrackEditorDrafts.HasChanges(requests, [cloned, second with { Title = "Новое название" }]) &&
            TrackEditorDrafts.HasChanges(requests, [cloned with { ParentId = Guid.NewGuid(), AutoGroup = false }, second]) &&
            TrackEditorDrafts.HasChanges(requests, [cloned with { Artists = [cloned.Artists[0] with { Role = "Producer" }] }, second]) &&
            TrackEditorDrafts.HasChanges(requests, [cloned with { Versions = [new("Remix", "Версия", [new("Третий исполнитель")])] }, second]) &&
            !TrackEditorDrafts.HasChanges(requests, [first, second]),
            "An unchanged or reverted draft prompted for discard, or an edited recording was treated as clean.");

        Require(TrackListLayout.RestoreScrollOffset(400, 1800, 360) == 400 &&
            TrackListLayout.RestoreScrollOffset(400, 800, 640) == 160 &&
            TrackListLayout.RestoreScrollOffset(400, 400, 640) == 0 &&
            TrackListLayout.RestoreScrollOffset(400, 0, 0) == 400 &&
            TrackListLayout.RestoreScrollOffset(double.NaN, 800, 360) == 0,
            "Returning to a page lost its saved scroll position or restored past the viewport.");

        foreach (var (width, height) in new (double, double)[]
                 { (8, 10), (320, 640), (480, 479), (639, 480), (640, 480), (836, 600),
                   (1120, 790), (1920, 1080), (3840, 2160) })
        foreach (double side in new[] { 10d, 12d, 16d })
        foreach (double caption in new[] { 0d, 44d })
        foreach (bool rails in new[] { false, true })
        {
            var frame = PlayerWorkspaceBounds.Measure(width, height, side, 14, caption, rails);
            var tracks = PlayerWorkspaceTracks.Measure(width, height, side, 14, caption, rails);
            Require(tracks.Left == frame.X && tracks.Center == frame.Width &&
                tracks.Top == frame.Y && tracks.Main == frame.Height &&
                Math.Abs(tracks.Left - tracks.Right) < 0.000001 &&
                Math.Abs(tracks.Left + tracks.Center + tracks.Right - width) < 0.000001 &&
                Math.Abs(tracks.Top + tracks.Main + tracks.Bottom - height) < 0.000001 &&
                tracks.Right >= 0 && tracks.Bottom >= 0, "Workspace grid tracks changed the legacy content frame.");
        }
        Require(PlayerWorkspaceTracks.Measure(double.NaN, 500, 12, 14, 0, false) == default &&
            PlayerWorkspaceTracks.Measure(500, 0, 12, 14, 0, false) == default,
            "Invalid workspace viewport must not yield invalid grid tracks.");

#if LAVPULSE_FIVE_ZONE_UI
        // Compare the single-pass profile with the original independent calculations.
        // Include tiny viewports and all platform inset/orientation combinations.
        foreach (var (w, h) in new (double, double)[] { (8, 10), (320, 640), (480, 479),
                     (639, 480), (640, 480), (836, 600), (1120, 790), (1920, 1080), (3840, 2160) })
        foreach (double side in new[] { 10d, 12d, 16d })
        foreach (double top in new[] { 8d, 14d })
        foreach (double caption in new[] { 0d, 44d })
        foreach (bool include in new[] { false, true })
        foreach (bool external in new[] { false, true })
        {
            var profile = PlayerWorkspaceProfileGeometry.Measure(w, h, side, top, caption, include, external);
            var frame = PlayerWorkspaceTracks.Measure(w, h, side, top, caption, include);
            Require(profile.Frame == frame &&
                profile.Rails == PlayerWorkspaceRailTracks.Measure(w, h, side, frame, include && external) &&
                profile.CompactInset == PlayerWorkspaceBounds.CompactRightInset(w, h, side),
                "Unified workspace profile changed content, rails or notification position.");
        }
        foreach (var (w, h) in new (double, double)[] { (double.NaN, 400), (400, double.PositiveInfinity),
                     (0, 400), (400, -1) })
        {
            var invalid = PlayerWorkspaceProfileGeometry.Measure(w, h, 16, 14, 44, true, true);
            Require(invalid.Frame == default && invalid.Rails == default && invalid.CompactInset == 12,
                "Invalid viewport produced a nonempty profile.");
        }

        for (int width = 320; width <= 3840; width++)
        foreach (double height in new[] { 480d, 790d, 2160d })
        {
            var frame = PlayerWorkspaceTracks.Measure(width, height, 16, 14, 44, true);
            var zones = PlayerWorkspaceBounds.MeasureZones(width, height, 16);
            var split = PlayerWorkspaceRailTracks.Measure(width, height, 16, frame, true);
            var inline = PlayerWorkspaceRailTracks.Measure(width, height, 16, frame, false);
            Require(split.HasRails == zones.HasRails && !inline.HasRails &&
                Math.Abs(split.Center + 2 * (split.Rail + split.Gap) - frame.Center) < 0.000001 &&
                inline.Center == frame.Center,
                "External library rails changed the original combined frame or compact fallback.");
            if (split.HasRails)
                Require(split.Center == zones.ContentWidth && split.Rail == zones.RailWidth,
                    "Library rails narrowed the central view.");
        }
#endif
        var compactQueue = new AdaptivePanelLayout(340, 0);
        var twoColumnQueue = new AdaptivePanelLayout(600, 140, IsTwoColumn: true);
        var wideQueue = new AdaptivePanelLayout(1120, 184);
        foreach (var layout in new[] { compactQueue, twoColumnQueue, wideQueue })
        foreach (bool editing in new[] { false, true })
        foreach (bool shortWindow in new[] { false, true })
        foreach (bool external in new[] { false, true })
        {
            var railPolicy = QueueEditorRailLayout.Resolve(layout, editing, shortWindow, external);
            bool wide = editing && (external || layout.IsWide);
            Require(railPolicy.Wide == wide && railPolicy.DoneOnRail == (wide && shortWindow),
                "Queue editor actions or Done changed visibility on a layout transition.");
            if (!editing || external || !layout.IsWide)
                Require(railPolicy.Left == 0 && railPolicy.Right == 0 && railPolicy.Gap == 0 && railPolicy.Gutter == 0,
                    "Queue editor reserved duplicate internal rail space.");
            else
                Require(railPolicy.Left == layout.LeftColumnWidth(navigation: false) &&
                    railPolicy.Right == layout.RightColumnWidth(navigation: false) &&
                    railPolicy.Gap == layout.ColumnSpacing && railPolicy.Gutter == layout.RailGutter,
                    "Queue editor lost its compact/inline fallback.");
        }

#if LAVPULSE_FIVE_ZONE_UI
        const int profileMeasurements = 100_000;
        double warmProfile = 0;
        for (int i = 0; i < 20_000; i++)
            warmProfile += PlayerWorkspaceProfileGeometry.Measure(320 + i % 2000, 320 + i % 800, 16, 14, 44,
                (i & 1) == 0, true).Frame.Center;
        Require(warmProfile > 0, "Invalid profile warmup.");
        long profileStart = Stopwatch.GetTimestamp();
        long profileBytes = GC.GetAllocatedBytesForCurrentThread();
        double profileSum = 0;
        for (int i = 0; i < profileMeasurements; i++)
        {
            var profile = PlayerWorkspaceProfileGeometry.Measure(320 + i % 2000, 320 + i % 800, 16, 14, 44,
                (i & 1) == 0, true);
            profileSum += profile.Frame.Center + profile.Rails.Center + profile.CompactInset;
        }
        long profileAllocated = GC.GetAllocatedBytesForCurrentThread() - profileBytes;
        Require(profileAllocated == 0 && profileSum > 0, $"Workspace profile geometry allocated {profileAllocated} bytes on resize.");
        Console.WriteLine($"OK: {profileMeasurements:N0} unified profile calculations in " +
            $"{Stopwatch.GetElapsedTime(profileStart).TotalMilliseconds:F2} ms, {profileAllocated} managed bytes.");
#endif

        const int measurements = 100_000;
        double warmBounds = 0;
        for (int i = 0; i < 20_000; i++)
            warmBounds += PlayerWorkspaceBounds.Measure(320 + i % 1600, 320 + i % 800, 12, 14).Width;
        Require(warmBounds > 0, "Invalid bounds warmup.");
        long start = Stopwatch.GetTimestamp();
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        double sum = 0;
        for (int i = 0; i < measurements; i++)
            sum += PlayerWorkspaceBounds.Measure(320 + i % 1600, 320 + i % 800, 12, 14).Width;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        Require(allocated == 0 && sum > 0, $"Workspace geometry allocated {allocated} bytes on resize.");
        Console.WriteLine($"OK: workspace Back, drafts and scroll restoration. {measurements:N0} geometry measurements in " +
            $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {allocated} managed bytes.");
    }

#if LAVPULSE_OWNED_WORKSPACE
    private sealed class InlinePlayerInputDispatcher : Laveyana.Maui.UI.Core.IUiDispatcher
    {
        public bool IsDispatchRequired => false;
        public bool TryDispatch(Action callback) { callback(); return true; }
    }

    private static void CheckNativeGesturePolicy()
    {
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () => false, () => false, () => false, () => false, forward: null);
        var submitted = new List<Laveyana.Maui.UI.Input.UiInputRequest>();
        using var presses = new Laveyana.Maui.UI.Input.UiInputPressTracker(input.Router,
            submit: request => { submitted.Add(request); return ValueTask.CompletedTask; });
        var back = Laveyana.Maui.UI.Input.UiInputGesture.MouseBack;
        var source = Laveyana.Maui.UI.Input.UiInputSource.Mouse;
        Require(presses.Press(back, source) && presses.Press(back, source, repeat: true) &&
            presses.Release(back) && !presses.Release(back) && submitted.Count == 1 &&
            submitted[0].Action == Laveyana.Maui.UI.Input.UiInputAction.Back,
            "Repeated side-button events emitted multiple Back commands.");
        presses.Press(back, source);
        presses.CancelAll();
        Require(!presses.Release(back) && submitted.Count == 1, "Focus loss emitted a delayed mouse command.");
        var alt = Laveyana.Maui.UI.Input.UiInputGesture.AltRight;
        var keyboard = Laveyana.Maui.UI.Input.UiInputSource.Keyboard;
        Require(presses.Press(alt, keyboard) && presses.Release(alt) && submitted.Count == 2 &&
            submitted[1].Action == Laveyana.Maui.UI.Input.UiInputAction.Forward,
            "Alt+Right did not use the same Forward gesture policy.");
        var escape = Laveyana.Maui.UI.Input.UiInputGesture.Escape;
        Require(presses.Press(escape, keyboard) && presses.Release(escape) && submitted.Count == 3 &&
            submitted[2].Action == Laveyana.Maui.UI.Input.UiInputAction.Back && submitted[2].Gesture == escape,
            "Escape lost its original gesture or Back mapping.");
    }

    private static void CheckSharedNavigationInput()
    {
        using var lifetime = new CancellationTokenSource();
        var visits = new List<string>();
        int overlays = 1, focus = 1, children = 1, panels = 1, forward = 1;
        bool Try(string name, ref int remaining)
        {
            visits.Add(name);
            if (remaining == 0) return false;
            remaining--;
            return true;
        }
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), lifetime.Token,
            () => true, () => Try("overlay", ref overlays), () => Try("focus", ref focus),
            () => Try("child", ref children), () => Try("panel", ref panels), () => ValueTask.FromResult(Try("forward", ref forward)));
        input.AttachCoordinator(root => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, root,
            ownerStopping: lifetime.Token));
        bool Back() => input.TryRoute(Laveyana.Maui.UI.Input.UiInputAction.Back,
            Laveyana.Maui.UI.Input.UiInputSource.SystemBack);
        Require(Back() && visits.SequenceEqual(new[] { "overlay" }), "Back bypassed the overlay.");
        visits.Clear();
        Require(Back() && visits.SequenceEqual(new[] { "overlay", "focus" }), "Back bypassed focused input.");
        visits.Clear();
        Require(Back() && visits.SequenceEqual(new[] { "overlay", "focus", "child" }), "Back bypassed the child screen.");
        visits.Clear();
        Require(Back() && visits.SequenceEqual(new[] { "overlay", "focus", "child", "panel" }) &&
            !Back(), "Back bypassed the panel or consumed an exhausted route.");
        visits.Clear();
        Require(input.TryRoute(Laveyana.Maui.UI.Input.UiInputAction.Forward,
            Laveyana.Maui.UI.Input.UiInputSource.Mouse) && visits.SequenceEqual(new[] { "forward" }),
            "Forward ran Back handlers.");
        // A native adapter submits directly to the same router, without a second history.
        panels = 1;
        visits.Clear();
        var native = input.Router.RouteAsync(new(Laveyana.Maui.UI.Input.UiInputAction.Back,
            Laveyana.Maui.UI.Input.UiInputSource.PredictiveBack)
            { Gesture = Laveyana.Maui.UI.Input.UiInputGesture.SystemBack });
        Require(native.IsCompletedSuccessfully &&
            native.Result.Status == Laveyana.Maui.UI.Input.UiInputStatus.Handled &&
            visits.SequenceEqual(new[] { "overlay", "focus", "child", "panel" }),
            "The native adapter route bypassed the common input layers.");
        lifetime.Cancel();
        Require(!Back(), "A cancelled window accepted native Back.");
        var late = input.Router.RouteAsync(new(Laveyana.Maui.UI.Input.UiInputAction.Back,
            Laveyana.Maui.UI.Input.UiInputSource.PredictiveBack));
        Require(late.IsCompletedSuccessfully &&
            late.Result.Status == Laveyana.Maui.UI.Input.UiInputStatus.Cancelled,
            "Direct native adapter ignored window cancellation.");
        input.Dispose();
        Require(!Back(), "A disposed router accepted native Back.");
        input.StopAsync().GetAwaiter().GetResult();
        using var failing = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () => throw new InvalidOperationException("injected input failure"),
            () => throw new Exception("must not reach focus"),
            () => false, () => false, () => ValueTask.FromResult(false));
        Require(failing.TryRoute(Laveyana.Maui.UI.Input.UiInputAction.Back,
            Laveyana.Maui.UI.Input.UiInputSource.SystemBack), "A failed handler fell through to native Back.");
        CheckCoordinatedInputAsync().GetAwaiter().GetResult();
        CheckManagedPrimaryHistoryAsync().GetAwaiter().GetResult();
        CheckManagedOnlyForwardAsync().GetAwaiter().GetResult();
        CheckManagedQueueScopeAsync().GetAwaiter().GetResult();
        CheckManagedPaletteScopeAsync().GetAwaiter().GetResult();
        CheckManagedImportScopeAsync().GetAwaiter().GetResult();
        CheckManagedTextInformationAsync().GetAwaiter().GetResult();
        CheckManagedNestedInformationAsync().GetAwaiter().GetResult();
        CheckManagedInformationResultAsync().GetAwaiter().GetResult();
        CheckInformationReplayAsync().GetAwaiter().GetResult();
        CheckCatalogueReplayPreparationAsync().GetAwaiter().GetResult();
        CheckSiblingReplayCommitAsync().GetAwaiter().GetResult();
    }

    private static async Task CheckCoordinatedInputAsync()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int back = 0;
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () => false, () => false, () => false, () => { back++; return true; },
            () => { entered.TrySetResult(); return new ValueTask<bool>(release.Task); });
        input.AttachCoordinator(root => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, root));
        try
        {
            var forward = input.Router.RouteAsync(new(Laveyana.Maui.UI.Input.UiInputAction.Forward)).AsTask();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var later = input.Router.RouteAsync(new(Laveyana.Maui.UI.Input.UiInputAction.Back,
                Laveyana.Maui.UI.Input.UiInputSource.PredictiveBack)).AsTask();
            Require(back == 0 && !later.IsCompleted, "Native Back overtook the unfinished Forward command.");
            release.TrySetResult(true);
            var results = await Task.WhenAll(forward, later).WaitAsync(TimeSpan.FromSeconds(5));
            Require(back == 1 && results.All(result => result.Status == Laveyana.Maui.UI.Input.UiInputStatus.Handled),
                "The coordinator lost or duplicated a queued command.");
        }
        finally
        {
            release.TrySetResult(false);
            await input.StopAsync();
        }
    }

    private static async Task CheckManagedPrimaryHistoryAsync()
    {
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("primary-test");
        var home = key.At("home");
        var library = key.At("library");
        var settings = key.At("settings");
        var presenter = new TestPrimaryPresenter(key);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(presenter, new()
        {
            StartPage = home, HomePage = home, HistoryLimit = 2
        });
        int nested = 0;
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () => false, () => false, () => nested > 0 && --nested == 0,
            () => false, () => ValueTask.FromResult(false));
        input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        try
        {
            Require((await root.StartAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                presenter.Visible == "home", "The primary scope did not establish Home.");
            Require((await root.NavigateAsync(library)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                presenter.Visible == "library", "The primary route failed to commit.");
            nested = 1;
            var back = new Laveyana.Maui.UI.Input.UiInputRequest(Laveyana.Maui.UI.Input.UiInputAction.Back);
            Require((await input.Router.RouteAsync(back)).Status == Laveyana.Maui.UI.Input.UiInputStatus.Handled &&
                presenter.Visible == "library", "Primary Back bypassed a child.");
            Require((await input.Router.RouteAsync(back)).Status == Laveyana.Maui.UI.Input.UiInputStatus.Handled &&
                presenter.Visible == "home" && root.CanGoForward, "Back failed to preserve the primary forward entry.");
            Require((await input.Router.RouteAsync(back)).Status == Laveyana.Maui.UI.Input.UiInputStatus.NotHandled,
                "Exhausted Home Back was consumed.");
            presenter.Fail = true;
            var prior = root.Snapshot;
            Require((await root.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                ReferenceEquals(prior, root.Snapshot) && presenter.Visible == "home" && root.CanGoForward,
                "Failed Forward changed the committed history or failed to restore Home.");
            presenter.Fail = false;
            Require((await root.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                presenter.Visible == "library", "Failed Forward was not retryable.");
            await root.BackAsync();
            Require((await root.NavigateAsync(settings)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                root.Snapshot.History.Count == 2 && !root.CanGoForward && presenter.Visible == "settings",
                "New primary navigation did not replace the previous branch.");
        }
        finally { await input.StopAsync(); }
    }

    private static async Task CheckManagedOnlyForwardAsync()
    {
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("managed-only-primary");
        var home = key.At("home");
        var report = key.At("report");
        var settings = key.At("settings");
        var presenter = new OneShotPrimaryTestPresenter(owner, key);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(presenter,
            new() { StartPage = home, HomePage = home, HistoryLimit = 2 });
        using var input = new PlayerNavigationInput(owner, default, () => true,
            () => false, () => false, () => false, () => false, forward: null);
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        try
        {
            await root.StartAsync();
            var forward = new Laveyana.Maui.UI.Input.UiInputRequest(Laveyana.Maui.UI.Input.UiInputAction.Forward);
            Require((await input.Router.RouteAsync(forward)).Status == Laveyana.Maui.UI.Input.UiInputStatus.NotHandled,
                "Empty managed history fell back to an application Forward.");
            presenter.PendingReport = true;
            Require((await root.NavigateAsync(report)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied,
                "One-shot report could not open.");
            presenter.PendingReport = false;
            await service.BackAsync();
            var homeSnapshot = root.Snapshot;
            Require(presenter.Visible == "home" &&
                (await service.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Rejected &&
                ReferenceEquals(homeSnapshot, root.Snapshot), "Forward restored a completed report marker.");
            await root.NavigateAsync(settings);
            await service.BackAsync();
            Require((await input.Router.RouteAsync(forward)).Status == Laveyana.Maui.UI.Input.UiInputStatus.Handled &&
                presenter.Visible == "settings", "Managed-only Forward did not restore an ordinary primary panel.");
        }
        finally { await input.StopAsync(); }
    }

    private sealed class OneShotPrimaryTestPresenter(InlinePlayerInputDispatcher owner,
        Laveyana.Maui.UI.Navigation.UiPageKey<string> key)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal string? Visible;
        internal bool PendingReport;
        public ValueTask<bool> CanLeaveAsync(Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition,
            CancellationToken token) => ValueTask.FromResult(transition.Next?.Page.Get(key) != "report" ||
                transition.Action == Laveyana.Maui.UI.Navigation.UiNavigationAction.Navigate && PendingReport);

        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            var prior = Visible;
            var next = transition.Next?.Page.Get(key);
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(
                new InformationNavigationActivation(owner, new InformationPageTransition(
                    () => Visible = next, () => Visible = prior, () => { })));
        }
    }

    private static async Task CheckManagedQueueScopeAsync()
    {
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("queue-scope-test");
        var home = key.At("home");
        var panel = key.At("panel");
        var playback = key.At("playback");
        var editor = key.At("editor");
        var rootPresenter = new TestPrimaryPresenter(key);
        var queuePresenter = new TestPrimaryPresenter(key);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(rootPresenter, new()
        { StartPage = home, HomePage = home, HistoryLimit = 2 });
        bool enabled = true, deleting = false;
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () => false, () => false, () => false, () => false,
            () => ValueTask.FromResult(false), () =>
            {
                if (!deleting) return false;
                deleting = false;
                return true;
            });
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        var childKey = new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("queue-test");
        var child = service.CreateScope(childKey, queuePresenter,
            () => enabled && root.Snapshot.Current?.Page.Equals(home) == true,
            new() { StartPage = playback, HistoryLimit = 2 });
        try
        {
            await root.StartAsync();
            await child.StartAsync();
            Require((await child.NavigateAsync(editor)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied,
                "Queue child failed to open.");
            deleting = true;
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                !deleting && queuePresenter.Visible == "editor", "Back skipped queue deletion mode.");
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                queuePresenter.Visible == "playback" && child.CanGoForward && rootPresenter.Visible == "home",
                "Queue Back mutated the parent history.");
            Require((await service.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                queuePresenter.Visible == "editor", "Queue Forward did not reopen its child.");
            queuePresenter.Fail = true;
            Require((await child.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                queuePresenter.Visible == "editor" && child.Snapshot.Current?.Page.Equals(editor) == true,
                "Failed child close changed the committed route.");
            queuePresenter.Fail = false;
            await child.BackAsync();
            await root.NavigateAsync(panel);
            enabled = false; // Parent commit retires the child's forward branch.
            await root.BackAsync();
            Require((await service.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                rootPresenter.Visible == "panel" && queuePresenter.Visible == "playback",
                "Retired queue branch intercepted primary Forward.");
        }
        finally { await input.StopAsync(); }
    }

    private static async Task CheckManagedPaletteScopeAsync()
    {
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("palette-scope-test");
        var home = key.At("home");
        var settings = key.At("settings");
        var normal = key.At("normal");
        var editing = key.At("editing");
        var rootPresenter = new TestPrimaryPresenter(key);
        var palettePresenter = new TestPrimaryPresenter(key);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(rootPresenter, new()
        { StartPage = home, HomePage = home, HistoryLimit = 2 });
        bool enabled = true, dropdown = false;
        var accepted = new AsyncLocal<string?>();
        var payloads = new List<string?>();
        palettePresenter.Preparing = () => payloads.Add(accepted.Value);
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () =>
            {
                if (!dropdown) return false; // Palette is a navigation-owned overlay, not a generic dismissal.
                dropdown = false;
                return true;
            }, () => false, () => false, () => false, () => ValueTask.FromResult(false));
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        var child = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("palette-test"),
            palettePresenter, () => enabled && root.Snapshot.Current?.Page.Equals(settings) == true,
            new() { StartPage = normal, HistoryLimit = 2 });
        try
        {
            await root.StartAsync();
            await root.NavigateAsync(settings);
            await child.StartAsync();
            await child.NavigateAsync(editing);
            dropdown = true;
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                !dropdown && palettePresenter.Visible == "editing", "Back skipped a palette dropdown.");
            palettePresenter.Fail = true;
            accepted.Value = "accepted-colors";
            var explicitSave = child.BackAsync();
            accepted.Value = null;
            Require((await explicitSave).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                palettePresenter.Visible == "editing" && child.Snapshot.Current?.Page.Equals(editing) == true &&
                payloads[^1] == "accepted-colors", "Failed palette save lost its state or command-local payload.");
            palettePresenter.Fail = false;
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                palettePresenter.Visible == "normal" && rootPresenter.Visible == "settings" && child.CanGoForward &&
                payloads[^1] is null, "Palette cancellation left its parent or inherited a failed Save payload.");
            await service.ForwardAsync();
            Require(palettePresenter.Visible == "editing", "Palette Forward did not reopen its scope.");
            await child.BackAsync();
            await root.BackAsync();
            enabled = false; // A detached settings panel retires the palette history.
            await root.ForwardAsync();
            Require(rootPresenter.Visible == "settings" && palettePresenter.Visible == "normal",
                "A retired palette branch reopened on a replacement settings panel.");
        }
        finally { await input.StopAsync(); }
    }

    private static async Task CheckManagedImportScopeAsync()
    {
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("import-test");
        var home = key.At("home");
        var library = key.At("library");
        var saved = key.At("saved");
        var first = key.At("first");
        var second = key.At("second");
        var rootPresenter = new TestPrimaryPresenter(key);
        var importPresenter = new TestPrimaryPresenter(key);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(rootPresenter, new()
        { StartPage = home, HistoryLimit = 2 });
        bool enabled = true;
        using var input = new PlayerNavigationInput(new InlinePlayerInputDispatcher(), default,
            () => true, () => false, () => false, () => false, () => false, () => ValueTask.FromResult(false));
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        var child = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("import-test"),
            importPresenter, () => enabled && root.Snapshot.Current?.Page.Equals(library) == true,
            new() { StartPage = saved, HistoryLimit = 2 });
        try
        {
            await root.StartAsync();
            await root.NavigateAsync(library);
            await child.StartAsync();
            await child.NavigateAsync(first);
            importPresenter.Fail = true;
            Require((await child.ReplaceAsync(second)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                importPresenter.Visible == "first" && child.Snapshot.Current?.Page.Equals(first) == true,
                "Failed import replacement lost the active root.");
            importPresenter.Fail = false;
            Require((await child.ReplaceAsync(second)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                child.Snapshot.History.Count == 2, "Replacing import lost the saved library entry.");
            await service.BackAsync();
            Require(importPresenter.Visible == "saved" && child.CanGoForward && rootPresenter.Visible == "library",
                "Import Back left the library or lost Forward.");
            await service.ForwardAsync();
            Require(importPresenter.Visible == "second", "Import Forward replayed the replaced root.");
            await service.BackAsync();
            await service.BackAsync();
            Require(rootPresenter.Visible == "home", "Exhausted import Back did not return to the parent.");
            enabled = false;
            await service.ForwardAsync();
            Require(rootPresenter.Visible == "library" && importPresenter.Visible == "saved",
                "A retired import branch intercepted root Forward.");
        }
        finally { await input.StopAsync(); }
    }

    private static async Task CheckManagedTextInformationAsync()
    {
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("information-root-test");
        var home = key.At("home");
        var settings = key.At("settings");
        var parent = new TestPrimaryPresenter(key);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(parent, new()
        { StartPage = home, HomePage = home, HistoryLimit = 2 });
        bool enabled = false, overlay = false, covered = false;
        int legacyBack = 0;
        var presenter = new TestTextInformationPresenter(owner, () => enabled = false);
        using var input = new PlayerNavigationInput(owner, default, () => true,
            () => { if (!overlay) return false; overlay = false; return true; }, () => false,
            () => { if (!covered) return false; covered = false; legacyBack++; return true; },
            () => false, () => ValueTask.FromResult(false));
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        var child = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("information-test"),
            presenter, () => enabled && !covered && parent.Visible == "settings",
            new() { StartPage = TestTextInformationPresenter.Key.At(false), HistoryLimit = 2 });
        try
        {
            await root.StartAsync();
            await root.NavigateAsync(settings);
            enabled = true;
            await child.ResetAsync(TestTextInformationPresenter.Key.At(false));
            Require((await child.NavigateAsync(TestTextInformationPresenter.Key.At(true))).Status ==
                Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied && presenter.Visible is not null,
                "The managed information page failed to open.");
            var exact = presenter.Visible;
            overlay = true;
            await service.BackAsync();
            Require(!overlay && ReferenceEquals(presenter.Visible, exact), "Back skipped a report overlay.");
            covered = true;
            await service.BackAsync();
            Require(legacyBack == 1 && ReferenceEquals(presenter.Visible, exact),
                "A covered information scope stole legacy editor Back.");
            presenter.Fail = true;
            var prior = child.Snapshot;
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                ReferenceEquals(child.Snapshot, prior) && ReferenceEquals(presenter.Visible, exact) && presenter.Retired == 0,
                "Failed information close retired the page or changed history.");
            presenter.Fail = false;
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                !enabled && presenter.Visible is null && presenter.Retired == 1 && parent.Visible == "settings",
                "Committed report close failed to retire only its own page.");
            await service.BackAsync();
            Require(parent.Visible == "home", "The retired information branch blocked parent Back.");
            await service.ForwardAsync();
            Require(parent.Visible == "settings" && presenter.Visible is null,
                "A retired report reopened on parent Forward.");
        }
        finally { await input.StopAsync(); }
    }

    private static async Task CheckManagedNestedInformationAsync()
    {
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<long>("nested-information-test");
        var rootKey = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("nested-information-parent");
        var home = rootKey.At("home");
        var rootPresenter = new TestPrimaryPresenter(rootKey);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(rootPresenter, new() { StartPage = home });
        var presenter = new TestNestedInformationPresenter(owner, key);
        using var input = new PlayerNavigationInput(owner, default, () => true,
            () => false, () => false, () => false, () => false, () => ValueTask.FromResult(false));
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        var child = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("nested-information"),
            presenter, () => true, new() { StartPage = key.At(0L), HistoryLimit = 51 });
        try
        {
            await root.StartAsync();
            await child.ResetAsync(key.At(0L));
            await child.NavigateAsync(key.At(1L));
            var recording = presenter.Live[1];
            await child.NavigateAsync(key.At(2L));
            var artist = presenter.Live[2];
            await child.NavigateAsync(key.At(3L));
            var storage = presenter.Live[3];
            presenter.Fail = true;
            var before = child.Snapshot;
            Require((await service.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                ReferenceEquals(child.Snapshot, before) && ReferenceEquals(presenter.Visible, storage) && presenter.Live.Count == 3,
                "Failed nested pop lost a live page or its route.");
            presenter.Fail = false;
            await service.BackAsync();
            Require(ReferenceEquals(presenter.Visible, artist) && !presenter.Live.ContainsKey(3),
                "Back did not restore the same artist or release storage.");
            await service.BackAsync();
            Require(ReferenceEquals(presenter.Visible, recording) && presenter.Live.Count == 1,
                "Back recreated the covered recording or retained a retired artist.");
            await service.BackAsync();
            Require(presenter.Visible is null && presenter.Live.Count == 0 && rootPresenter.Visible == "home",
                "Closing all information pages affected the parent or retained views.");
        }
        finally { await input.StopAsync(); }
    }

    private static async Task CheckManagedInformationResultAsync()
    {
        // The editor result is application-owned: moving to a covered page
        // must not complete it, and failed/cancelled removal must not save it.
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<long>("information-result-test");
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = new TestInformationResultPresenter(owner, key, result);
        await using var scope = new Laveyana.Maui.UI.Navigation.UiNavigationScope(presenter,
            new() { StartPage = key.At(0L), HistoryLimit = 51 });
        await scope.StartAsync();
        await scope.NavigateAsync(key.At(1L));
        var editor = presenter.Visible;
        await scope.NavigateAsync(key.At(2L));
        Require(!result.Task.IsCompleted, "Covering the editor prematurely completed its result.");
        await scope.BackAsync();
        Require(ReferenceEquals(presenter.Visible, editor) && !result.Task.IsCompleted,
            "Nested Back lost the editor or completed its result.");
        presenter.Allow = false;
        Require((await scope.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Rejected &&
            !result.Task.IsCompleted && ReferenceEquals(presenter.Visible, editor), "Discard rejection removed the editor.");
        presenter.Allow = true;
        presenter.Fail = true;
        presenter.Acceptance.Value = "save";
        Require((await scope.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
            !result.Task.IsCompleted && ReferenceEquals(presenter.Visible, editor), "Failed save acknowledged the result.");
        presenter.Acceptance.Value = null;
        presenter.Fail = false;
        Require((await scope.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
            result.Task.IsCompletedSuccessfully && result.Task.Result is null, "Later Back inherited failed Save.");

        var saved = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TestInformationResultPresenter(owner, key, saved);
        await using var retryScope = new Laveyana.Maui.UI.Navigation.UiNavigationScope(retry,
            new() { StartPage = key.At(0L), HistoryLimit = 51 });
        await retryScope.StartAsync();
        await retryScope.NavigateAsync(key.At(1L));
        var exact = retry.Visible;
        using var cts = new CancellationTokenSource();
        retry.CancelOnApply = cts;
        retry.Acceptance.Value = "save";
        Require((await retryScope.BackAsync(cts.Token)).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Cancelled &&
            !saved.Task.IsCompleted && ReferenceEquals(retry.Visible, exact), "Cancellation after apply acknowledged Save.");
        retry.CancelOnApply = null;
        Require((await retryScope.BackAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
            saved.Task.IsCompletedSuccessfully && saved.Task.Result == "save", "Committed Save did not acknowledge its payload.");
    }

    private sealed class TestInformationResultPresenter(InlinePlayerInputDispatcher owner,
        Laveyana.Maui.UI.Navigation.UiPageKey<long> key, TaskCompletionSource<string?> result)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        private readonly object _editor = new(), _details = new();
        internal object? Visible;
        internal bool Allow = true, Fail;
        internal CancellationTokenSource? CancelOnApply;
        internal readonly AsyncLocal<string?> Acceptance = new();

        public ValueTask<bool> CanLeaveAsync(Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition,
            CancellationToken token) => ValueTask.FromResult(Allow);

        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            long next = transition.Next!.Page.Get(key);
            var prior = Visible;
            object? candidate = next == 1 ? _editor : next == 2 ? _details : null;
            var choice = Acceptance.Value;
            var change = new InformationPageTransition(
                () =>
                {
                    Visible = candidate;
                    if (Fail) throw new InvalidOperationException("injected result close failure");
                    CancelOnApply?.Cancel();
                },
                () => Visible = prior,
                () => { if (ReferenceEquals(prior, _editor) && next == 0) result.TrySetResult(choice); });
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(
                new InformationNavigationActivation(owner, change));
        }
    }

    private static async Task CheckInformationReplayAsync()
    {
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<long>("information-replay-test");
        var rootKey = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("information-replay-parent");
        var rootPresenter = new TestPrimaryPresenter(rootKey);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(rootPresenter,
            new() { StartPage = rootKey.At("home"), HistoryLimit = 2 });
        var presenter = new ReplayTestPresenter(owner, key);
        using var input = new PlayerNavigationInput(owner, default, () => true,
            () => false, () => false, () => false, () => false, () => ValueTask.FromResult(false));
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        bool selected = false;
        var child = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("replay-test"),
            presenter, () => selected && rootPresenter.Visible == "settings",
            new() { StartPage = key.At(0L), HistoryLimit = 51 });
        try
        {
            await root.StartAsync();
            await root.NavigateAsync(rootKey.At("settings"));
            selected = true;
            await child.ResetAsync(key.At(0L));
            await child.NavigateAsync(key.At(1L));
            var original = presenter.Visible;
            await service.BackAsync();
            Require(presenter.Visible is null && child.CanGoForward, "Back failed to retire the report.");
            presenter.Fail = true;
            var prior = child.Snapshot;
            Require((await service.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
                ReferenceEquals(child.Snapshot, prior) && presenter.Visible is null && child.CanGoForward,
                "Failed Forward published a candidate or lost the retry.");
            presenter.Fail = false;
            Require((await service.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
                presenter.Visible is not null && !ReferenceEquals(original, presenter.Visible),
                "Forward reused the retired view or failed to reconstruct it.");
            await service.BackAsync();
            await service.BackAsync();
            Require(rootPresenter.Visible == "home", "Retained report history trapped parent Back.");
            selected = false;
            await service.ForwardAsync();
            Require(rootPresenter.Visible == "settings" && presenter.Visible is null,
                "Retired report reopened on a different parent.");
        }
        finally { await input.StopAsync(); }
    }

    private sealed class ReplayTestPresenter(InlinePlayerInputDispatcher owner,
        Laveyana.Maui.UI.Navigation.UiPageKey<long> key)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal object? Visible;
        internal bool Fail;
        public ValueTask<bool> CanLeaveAsync(Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition,
            CancellationToken token) => ValueTask.FromResult(transition.Next is not null ||
                transition.Previous?.Page.Get(key) == 0L);

        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            var prior = Visible;
            object? candidate = transition.Next!.Page.Get(key) == 0L ? null : new object();
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(
                new InformationNavigationActivation(owner, new InformationPageTransition(
                    () => { Visible = candidate; if (Fail) throw new InvalidOperationException("injected replay failure"); },
                    () => Visible = prior, () => { })));
        }
    }

    private static async Task CheckCatalogueReplayPreparationAsync()
    {
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<long>("catalogue-replay-test");
        var presenter = new CatalogueReplayTestPresenter(owner, key);
        await using var scope = new Laveyana.Maui.UI.Navigation.UiNavigationScope(presenter,
            new() { StartPage = key.At(0L), HistoryLimit = 51 });
        await scope.StartAsync();
        await scope.NavigateAsync(key.At(1L));
        var old = presenter.Visible;
        await scope.BackAsync();
        var before = scope.Snapshot;
        presenter.Available = false;
        Require((await scope.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed &&
            ReferenceEquals(scope.Snapshot, before) && presenter.Visible is null,
            "Missing catalogue identity published an invalid replay.");
        presenter.Available = true;
        presenter.Revision = 2;
        using var cts = new CancellationTokenSource();
        presenter.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = scope.ForwardAsync(cts.Token);
        cts.Cancel();
        presenter.ReadGate.TrySetResult();
        Require((await pending).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Cancelled &&
            ReferenceEquals(scope.Snapshot, before) && presenter.Visible is null && presenter.Initialized == 1,
            "Cancelled catalogue read attached a page or started its initialization.");
        presenter.ReadGate = null;
        Require((await scope.ForwardAsync()).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied &&
            presenter.Visible is { Revision: 2 } && !ReferenceEquals(old, presenter.Visible) &&
            presenter.Initialized == 2, "Catalogue replay did not use fresh data and initialize after commit.");
    }

    private sealed class CatalogueReplayTestPresenter(InlinePlayerInputDispatcher owner,
        Laveyana.Maui.UI.Navigation.UiPageKey<long> key)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal sealed record Page(int Revision);
        internal Page? Visible;
        internal bool Available = true;
        internal int Revision = 1, Initialized;
        internal TaskCompletionSource? ReadGate;

        public async ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            var prior = Visible;
            Page? candidate = null;
            if (transition.Next!.Page.Get(key) != 0L)
            {
                if (ReadGate is { } gate) await gate.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (!Available) throw new InvalidOperationException("missing catalogue identity");
                candidate = new(Revision);
            }
            return new InformationNavigationActivation(owner, new InformationPageTransition(
                () => Visible = candidate, () => Visible = prior,
                () => { if (candidate is not null) Initialized++; }));
        }
    }

    private static async Task CheckSiblingReplayCommitAsync()
    {
        var owner = new InlinePlayerInputDispatcher();
        var key = new Laveyana.Maui.UI.Navigation.UiPageKey<long>("sibling-replay");
        var rootKey = new Laveyana.Maui.UI.Navigation.UiPageKey<string>("sibling-parent");
        var rootPresenter = new TestPrimaryPresenter(rootKey);
        var root = new Laveyana.Maui.UI.Navigation.UiNavigationScope(rootPresenter,
            new() { StartPage = rootKey.At("home") });
        var information = new ReplayTestPresenter(owner, key);
        bool retained = false, pending = false;
        var sibling = new SiblingCommitTestPresenter(owner, key, () => retained = false);
        using var input = new PlayerNavigationInput(owner, default, () => true,
            () => false, () => false, () => false, () => false, forward: null);
        var service = input.AttachCoordinator(scope => new Laveyana.Maui.UI.Navigation.UiNavigationService(input.Router, scope), root);
        var siblingScope = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("sibling"),
            sibling, () => pending || sibling.Visible, new() { StartPage = key.At(0L), HistoryLimit = 2 });
        var infoScope = service.CreateScope(new Laveyana.Maui.UI.Core.UiKey<Laveyana.Maui.UI.Navigation.UiNavigationScope>("information"),
            information, () => retained && !pending, new() { StartPage = key.At(0L), HistoryLimit = 2 });
        try
        {
            await root.StartAsync();
            retained = true;
            await infoScope.ResetAsync(key.At(0L));
            await infoScope.NavigateAsync(key.At(1L));
            await service.BackAsync();
            Require(infoScope.CanGoForward && information.Visible is null, "Information replay was not retained.");
            pending = true;
            await siblingScope.ResetAsync(key.At(0L));
            sibling.Fail = true;
            Require((await siblingScope.NavigateAsync(key.At(1L))).Status == Laveyana.Maui.UI.Navigation.UiNavigationStatus.Failed,
                "Injected sibling failure was not observed.");
            pending = false;
            Require(retained && !sibling.Visible && (await service.ForwardAsync()).Status ==
                Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied && information.Visible is not null,
                "Failed sibling transition consumed the previous Forward branch.");
            await service.BackAsync();
            pending = true;
            sibling.Fail = false;
            Require((await siblingScope.NavigateAsync(key.At(1L))).Status ==
                Laveyana.Maui.UI.Navigation.UiNavigationStatus.Applied, "Sibling opening did not commit.");
            pending = false;
            Require(!retained && sibling.Visible && information.Visible is null,
                "Committed sibling did not retire the previous information branch.");
        }
        finally { await input.StopAsync(); }
    }

    private sealed class SiblingCommitTestPresenter(InlinePlayerInputDispatcher owner,
        Laveyana.Maui.UI.Navigation.UiPageKey<long> key, Action retire)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal bool Visible, Fail;
        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            bool prior = Visible;
            bool next = transition.Next!.Page.Get(key) != 0L;
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(
                new InformationNavigationActivation(owner, new InformationPageTransition(
                    () => { Visible = next; if (Fail) throw new InvalidOperationException("injected sibling failure"); },
                    () => Visible = prior, () => { if (next) retire(); })));
        }
    }

    private sealed class TestNestedInformationPresenter(InlinePlayerInputDispatcher owner,
        Laveyana.Maui.UI.Navigation.UiPageKey<long> key)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal readonly Dictionary<long, object> Live = new();
        internal object? Visible;
        internal bool Fail;

        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            long next = transition.Next!.Page.Get(key);
            long previous = transition.Previous?.Page.Get(key) ?? 0L;
            var prior = Visible;
            bool pushing = transition.Action == Laveyana.Maui.UI.Navigation.UiNavigationAction.Navigate;
            object? candidate = next == 0 ? null : pushing ? new object() : Live[next];
            var change = new InformationPageTransition(
                () => { Visible = candidate; if (Fail) throw new InvalidOperationException("injected nested failure"); },
                () => Visible = prior,
                () =>
                {
                    if (pushing) Live.Add(next, candidate!);
                    else if (previous != 0) Live.Remove(previous);
                });
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(
                new InformationNavigationActivation(owner, change));
        }
    }

    private sealed class TestTextInformationPresenter(InlinePlayerInputDispatcher owner, Action retire)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal static readonly Laveyana.Maui.UI.Navigation.UiPageKey<bool> Key = new("information-text-test");
        internal object? Visible;
        internal bool Fail;
        internal int Retired;

        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            bool open = transition.Next!.Page.Get(Key);
            var prior = Visible;
            object? candidate = open ? new object() : null;
            var change = new InformationPageTransition(
                () => { Visible = candidate; if (Fail) throw new InvalidOperationException("injected text presentation failure"); },
                () => Visible = prior,
                () => { if (prior is not null && !open) { Retired++; retire(); } });
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(
                new InformationNavigationActivation(owner, change));
        }
    }

    private sealed class TestPrimaryPresenter(Laveyana.Maui.UI.Navigation.UiPageKey<string> key)
        : Laveyana.Maui.UI.Navigation.IUiNavigationPresenter
    {
        internal string? Visible;
        internal bool Fail;
        internal Action? Preparing;

        public ValueTask<Laveyana.Maui.UI.Navigation.IUiNavigationActivation> PrepareAsync(
            Laveyana.Maui.UI.Navigation.UiNavigationPresentation transition, CancellationToken token)
        {
            Preparing?.Invoke();
            var next = transition.Next?.Page.Get(key);
            var change = new PlayerPanelActivation<string>(Visible, next,
                value => { Visible = value; if (Fail) throw new InvalidOperationException("injected presentation failure"); },
                value => Visible = value, _ => { });
            return ValueTask.FromResult<Laveyana.Maui.UI.Navigation.IUiNavigationActivation>(new TestPrimaryActivation(change));
        }
    }

    private sealed class TestPrimaryActivation(PlayerPanelActivation<string> change)
        : Laveyana.Maui.UI.Navigation.IUiNavigationActivation
    {
        public ValueTask ApplyAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); change.Apply(); return ValueTask.CompletedTask; }
        public ValueTask RollbackAsync() { change.Rollback(); return ValueTask.CompletedTask; }
        public ValueTask DisposeAsync() { change.Dispose(); return ValueTask.CompletedTask; }
    }
#endif

#if !LAVPULSE_OWNED_WORKSPACE
    private static void CheckTypedForwardHistory()
    {
        var history = new PlayerForwardHistory();
        var library = new PlayerRoute(PlayerRouteKind.Library);
        var settings = new PlayerRoute(PlayerRouteKind.Settings);
        var folder = new TrackFolderSource("test", "Import", _ => Task.FromResult(TrackFolder.FromFiles("Import", [])));
        var import = PlayerRoute.Import(folder);
        Require(history.Peek() is null && history.Begin() is null, "Empty history began a forward request.");
        history.Push(import);
        history.Push(library);
        Require(history.Peek() == library && !history.IsReopening, "Inspecting child history reserved a command.");
        var first = history.Begin() ?? throw new Exception("Missing library history.");
        Require(first.Route == library && history.IsReopening && history.Begin() is null,
            "Forward history must reserve its newest route once.");
        history.Complete(first, true);
        Require(history.Count == 1, "Successful reopen did not consume exactly one route.");
        var failed = history.Begin() ?? throw new Exception("Missing import history.");
        Require(failed.Route == import && ReferenceEquals(failed.Route.Folder, folder),
            "Import route lost its folder provider.");
        history.Complete(failed, false);
        Require(history.Count == 1, "Failed folder read consumed its history.");
        var retry = history.Begin() ?? throw new Exception("Failed route cannot be retried.");
        history.Push(settings);
        history.Complete(retry, true);
        Require(history.Count == 2 && !history.IsReopening, "A stale completion consumed a newer route.");
        var invalidated = history.Begin() ?? throw new Exception("Missing settings route.");
        history.Clear();
        history.Push(library);
        history.Complete(invalidated, true);
        Require(history.Count == 1, "A stale completion after clear consumed a new branch.");
        history.Push(library);
        Require(history.Count == 1, "Duplicate consecutive closures polluted history.");
        for (int i = 0; i < 100; i++) history.Push(i % 2 == 0 ? settings : library);
        Require(history.Count == 50, "Forward history is not bounded.");
        history.Clear();
        Require(history.Count == 0 && !history.IsReopening, "Window close retained forward routes.");
    }

#endif

    private static void CheckReversiblePrimaryPanels()
    {
        object first = new(), second = new();
        object? displayed = first;
        var released = new List<object>();
        using (var activation = new PlayerPanelActivation<object>(first, second,
            next => displayed = next, previous => displayed = previous, released.Add))
        {
            activation.ApplyOrRestore();
            Require(ReferenceEquals(displayed, second) && released.Count == 0,
                "A provisional panel application released the previous panel.");
        }
        Require(released.SequenceEqual(new[] { first }), "Committed transition did not release its retired panel.");

        released.Clear();
        var failed = new PlayerPanelActivation<object>(second, first,
            next => { displayed = next; throw new InvalidOperationException("injected presentation failure"); },
            previous => displayed = previous, released.Add);
        try
        {
            failed.ApplyOrRestore();
            throw new Exception("Presentation failure was swallowed.");
        }
        catch (InvalidOperationException) { }
        finally { failed.Dispose(); }
        failed.Dispose();
        Require(ReferenceEquals(displayed, second) && released.SequenceEqual(new[] { first }),
            "Rollback did not restore the exact previous instance or released it instead of the candidate.");

        released.Clear();
        using (var cancelled = new PlayerPanelActivation<object>(second, first,
            next => displayed = next, previous => displayed = previous, released.Add))
        {
            cancelled.Apply();
            cancelled.Rollback();
        }
        Require(ReferenceEquals(displayed, second) && released.SequenceEqual(new[] { first }),
            "Cancellation after apply must restore the previous instance.");

        released.Clear();
        using (var abandoned = new PlayerPanelActivation<object>(second, first,
            _ => throw new Exception("must not apply"), _ => throw new Exception("must not restore"), released.Add)) { }
        Require(released.SequenceEqual(new[] { first }) && ReferenceEquals(displayed, second),
            "Abandoned preparation released the live panel.");

        released.Clear();
        using (var uncertain = new PlayerPanelActivation<object>(second, first,
            _ => throw new InvalidOperationException("apply"), _ => throw new InvalidOperationException("restore"), released.Add))
        {
            bool both = false;
            try { uncertain.ApplyOrRestore(); }
            catch (AggregateException failure) { both = failure.InnerExceptions.Count == 2; }
            Require(both, "A rollback failure lost the original exception.");
        }
        Require(released.Count == 0, "An uncertain visual owner was released after failed rollback.");

        using (var close = new PlayerPanelActivation<object>(second, null,
            next => displayed = next, previous => displayed = previous, released.Add))
            close.ApplyOrRestore();
        Require(displayed is null && released.SequenceEqual(new[] { second }), "Closing must retire only the previous panel.");
    }

    private static async Task CheckPreparedLibraryTreeAsync()
    {
        var reads = new List<string>();
        var liveExpanded = new HashSet<string>(StringComparer.Ordinal) { "root", "expanded" };
        var oldListing = TrackFolder.FromFiles("old", []);
        var live = new Dictionary<string, TrackFolder> { ["root"] = oldListing };
        TrackFolderSource? root = null;
        var collapsed = new TrackFolderSource("collapsed", "Collapsed",
            _ => throw new InvalidOperationException("Collapsed folders must remain lazy."));
        var leaf = new TrackFolderSource("expanded", "Expanded", _ =>
        {
            reads.Add("expanded");
            return Task.FromResult(TrackFolder.FromFiles("Expanded", []) with { Children = [root!] });
        });
        root = new("root", "Root", _ =>
        {
            reads.Add("root");
            return Task.FromResult(TrackFolder.FromFiles("Root", []) with { Children = [leaf, collapsed, leaf] });
        });
        var prepared = await PreparedLibraryTree.ReadAsync(root, liveExpanded, default);
        Require(reads.SequenceEqual(new[] { "root", "expanded" }) &&
            prepared.Listings.Count == 2 && !prepared.Listings.ContainsKey("collapsed") &&
            prepared.Expanded.SetEquals(liveExpanded) &&
            !ReferenceEquals(prepared.Expanded, liveExpanded),
            "Detached folder preparation read a collapsed or repeated folder.");
        Require(live.Count == 1 && ReferenceEquals(live["root"], oldListing),
            "Preparing a candidate mutated the published listings.");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource<TrackFolder>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new TrackFolderSource("expanded", "Slow", _ =>
        {
            entered.TrySetResult();
            return complete.Task;
        });
        var failingRoot = new TrackFolderSource("root", "Root", _ =>
            Task.FromResult(TrackFolder.FromFiles("Root", []) with { Children = [slow] }));
        var pending = PreparedLibraryTree.ReadAsync(failingRoot, liveExpanded, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(!pending.IsCompleted && live.Count == 1 && ReferenceEquals(live["root"], oldListing),
            "Pending descendant read changed the current tree.");
        complete.SetException(new IOException("injected folder read failure"));
        bool failed = false;
        try { await pending; }
        catch (IOException) { failed = true; }
        Require(failed && liveExpanded.SetEquals(new[] { "root", "expanded" }) &&
            ReferenceEquals(live["root"], oldListing), "Failed descendant read damaged the previous tree.");

        using var cts = new CancellationTokenSource();
        var late = new TaskCompletionSource<TrackFolder>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledRoot = new TrackFolderSource("root", "Root", _ => late.Task);
        var cancelled = PreparedLibraryTree.ReadAsync(cancelledRoot, liveExpanded, cts.Token);
        cts.Cancel();
        late.SetResult(TrackFolder.FromFiles("Root", []));
        bool observed = false;
        try { await cancelled; }
        catch (OperationCanceledException) { observed = true; }
        Require(observed, "A provider that ignored cancellation published a candidate.");

        int calls = 0;
        var never = new TrackFolderSource("root", "Never", _ =>
        {
            calls++;
            return Task.FromResult(oldListing);
        });
        observed = false;
        try { await PreparedLibraryTree.ReadAsync(never, liveExpanded, cts.Token); }
        catch (OperationCanceledException) { observed = true; }
        Require(observed && calls == 0, "A cancelled transition started a folder read.");

        var retry = await PreparedLibraryTree.ReadAsync(root, liveExpanded, default);
        Require(retry.Listings.Count == 2 && ReferenceEquals(live["root"], oldListing),
            "A failed or cancelled preparation prevented retry.");
    }

    private static void CheckInformationPageTransitions()
    {
        var editor = new object();
        var details = new object();
        var pages = new List<object> { editor };
        int retired = 0, acknowledged = 0;
        InformationPageTransition.Execute(
            () => pages.Add(details),
            () => pages.Remove(details),
            () => { });
        Require(ReferenceEquals(pages[0], editor) && ReferenceEquals(pages[^1], details),
            "Opening details replaced the editor instance.");

        bool failed = false;
        try
        {
            InformationPageTransition.Execute(
                () => { pages.RemoveAt(pages.Count - 1); throw new IOException("injected presentation failure"); },
                () => pages.Add(details),
                () => { retired++; acknowledged++; });
        }
        catch (IOException) { failed = true; }
        Require(failed && pages.Count == 2 && ReferenceEquals(pages[^1], details) &&
            retired == 0 && acknowledged == 0, "A failed information pop retired or acknowledged a live page.");

        InformationPageTransition.Execute(
            () => pages.RemoveAt(pages.Count - 1),
            () => pages.Add(details),
            () => retired++);
        Require(pages.Count == 1 && ReferenceEquals(pages[0], editor) && retired == 1,
            "Information Back did not restore the same editor.");

        try
        {
            InformationPageTransition.Execute(
                () => { pages.Clear(); throw new IOException("editor pop"); },
                () => pages.Add(editor),
                () => acknowledged++);
        }
        catch (IOException) { }
        Require(acknowledged == 0 && ReferenceEquals(pages[0], editor),
            "An unsuccessful editor close acknowledged Save.");

        InformationPageTransition.Execute(
            pages.Clear, () => pages.Add(editor),
            () =>
            {
                InformationPageTransition.AfterCommit(() => throw new IOException("graphics retirement"));
                InformationPageTransition.AfterCommit(() => acknowledged++);
            });
        Require(pages.Count == 0 && acknowledged == 1,
            "A cleanup failure prevented committed result acknowledgement.");

        bool both = false;
        try
        {
            InformationPageTransition.Execute(
                () => throw new IOException("apply"),
                () => throw new InvalidOperationException("restore"),
                () => acknowledged++);
        }
        catch (AggregateException failure) { both = failure.InnerExceptions.Count == 2; }
        Require(both && acknowledged == 1, "Rollback lost the original failure or committed a failed transition.");

        pages.Add(editor);
        var pending = new InformationPageTransition(pages.Clear, () => pages.Add(editor),
            () => { retired++; acknowledged++; });
        pending.Apply();
        Require(pages.Count == 0 && retired == 1 && acknowledged == 1,
            "Visual application retired the editor before history commit.");
        pending.Rollback();
        pending.Rollback();
        Require(pages.Count == 1 && ReferenceEquals(pages[0], editor) && acknowledged == 1,
            "Cancellation after apply lost the same editor or acknowledged its result.");
        bool rejected = false;
        try { pending.Commit(); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "A rolled-back activation allowed a late commit.");

        int abandoned = 0, applied = 0, restored = 0;
        var unstarted = new InformationPageTransition(() => applied++, () => restored++, () => acknowledged++,
            abandon: () => abandoned++);
        unstarted.Rollback();
        unstarted.Rollback();
        Require(abandoned == 1 && applied == 0 && restored == 0, "Cancellation before apply touched the live view.");

        var stale = new InformationPageTransition(() => applied++, () => restored++, () => acknowledged++,
            abandon: () => abandoned++, validate: () => throw new InvalidOperationException("stale page"));
        rejected = false;
        try { stale.Execute(); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && abandoned == 2 && applied == 0 && restored == 0,
            "Stale preparation altered or restored a newer view.");

        // A modal may appear while the prepared page awaits the owner dispatcher.
        // Validation must reject before any visual mutation or result acknowledgement.
        bool overlayOpen = false;
        var blocked = new InformationPageTransition(() => applied++, () => restored++, () => acknowledged++,
            abandon: () => abandoned++, hasBlockingOverlay: () => overlayOpen);
        overlayOpen = true;
        rejected = false;
        try { blocked.Execute(); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && abandoned == 3 && applied == 0 && restored == 0 && acknowledged == 1,
            "An overlay opened between preparation and apply but the page was mutated.");
        Require(pages.Count == 1 && ReferenceEquals(pages[0], editor) && overlayOpen,
            "An obstructed transition removed the editor or its overlay.");

        overlayOpen = false;
        var accepted = new InformationPageTransition(pages.Clear, () => pages.Add(editor), () => acknowledged++,
            hasBlockingOverlay: () => overlayOpen);
        accepted.Apply();
        accepted.Commit();
        accepted.Commit();
        accepted.Rollback();
        Require(pages.Count == 0 && acknowledged == 2, "Committed retirement was repeated or reversed.");
    }

    private static async Task CheckInformationDepartureAsync()
    {
        bool current = true, dirty = false;
        int prompts = 0;
        var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var guard = new InformationDepartureGuard(() => current, () => dirty, token =>
        {
            prompts++;
            return response.Task.WaitAsync(token);
        });
        Require(await guard.CanLeaveAsync(default) && prompts == 0, "A clean page prompted for discard.");
        dirty = true;
        var pending = guard.CanLeaveAsync(default);
        Require(guard.IsPending && !await guard.CanLeaveAsync(default) && prompts == 1,
            "Repeated Back started concurrent confirmations.");
        // A Back dismissal is a completed session, not a positive
        // programmatic decision. Combine the actual decision and guard logic.
        var dismissed = new SharedMessageDecision();
        response.SetResult(dismissed.IsAccepted(cleanProgrammaticClose: false));
        Require(!await pending && !guard.IsPending && current && dirty,
            "Back dismissal approved a close or lost the dirty editor.");
        int lateCloses = 0;
        Require(!dismissed.TryAccept(() => { lateCloses++; return false; }) &&
            lateCloses == 1 && !dismissed.IsAccepted(false),
            "A late confirmation click accepted a dismissed session.");
        response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending = guard.CanLeaveAsync(default);
        current = false;
        response.SetResult(true);
        Require(!await pending && !guard.IsPending, "A stale approval was accepted for a replaced page.");
        current = true;
        response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        pending = guard.CanLeaveAsync(cts.Token);
        cts.Cancel();
        bool cancelled = false;
        try { await pending; }
        catch (OperationCanceledException) { cancelled = true; }
        Require(cancelled && !guard.IsPending, "Cancellation retained the confirmation gate.");
        response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending = guard.CanLeaveAsync(default);
        response.SetResult(true);
        Require(await pending && !guard.IsPending, "Confirmation could not be retried after cancellation.");
    }

}
