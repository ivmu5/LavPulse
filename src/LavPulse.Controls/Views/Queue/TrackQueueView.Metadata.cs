using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    internal void ConfigureTrackCardDetails(Func<CachedTrack, ArtistCreditDraft[]?> credits,
        Func<CachedTrack, Task<(long? Audio, long? Data)>> storage, Func<CachedTrack, Task> info, Func<CachedTrack, Task> menu)
    {
        foreach (var card in new[] { _current, _incoming })
        { card.ReadCredits = credits; card.ReadStorage = storage; card.OpenInfo = info; card.OpenMenu = menu; }
    }

    internal void RefreshTrackCardStorage()
    {
        _ = _current.RefreshStorageAsync();
        _ = _incoming.RefreshStorageAsync();
    }

    internal void RefreshMixRhythm()
    {
        _queueScroll.Refresh(force: true);
        _recommendations.Refresh(force: true);
    }

    internal void RefreshImportedMetadata()
    {
        _current.RefreshMetadata();
        _incoming.RefreshMetadata();
        _queueScroll.Refresh(force: true);
        RefreshTrackCardStorage();
    }
}


