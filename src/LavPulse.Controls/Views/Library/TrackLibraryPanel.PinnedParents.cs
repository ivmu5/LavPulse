namespace Laveyana.LavPulse.Controls;

public sealed partial class TrackLibraryPanel
{
    private void PublishTree()
    {
#if LAVPULSE_NEXT_SHARED_UI
        PublishQueriedTree();
#else
        _tree.SetItems(_rows, hierarchyParents: TrackListLayout.ParentIndexes(_rows.Select(row => row.Depth).ToArray()));
        RestoreFolderScroll();
#endif
    }
}
