namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    internal void RefreshImportedMetadata()
    {
        _current.RefreshMetadata();
        _incoming.RefreshMetadata();
        _queueScroll.Refresh(force: true);
    }
}
