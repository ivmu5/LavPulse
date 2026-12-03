using System.Diagnostics;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse;
using Laveyana.LavPulse.Controls;

internal static partial class Program
{
    private static void CheckWorkspaceNavigationAndDrafts()
    {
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

        const int measurements = 100_000;
        _ = PlayerWorkspaceBounds.Measure(400, 800, 12, 14);
        long start = Stopwatch.GetTimestamp();
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        double sum = 0;
        for (int i = 0; i < measurements; i++)
            sum += PlayerWorkspaceBounds.Measure(320 + i % 1600, 320 + i % 800, 12, 14).Width;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        Require(allocated == 0 && sum > 0, "Workspace geometry allocated on resize.");
        Console.WriteLine($"OK: workspace Back, drafts and scroll restoration. {measurements:N0} geometry measurements in " +
            $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {allocated} managed bytes.");
    }
}
