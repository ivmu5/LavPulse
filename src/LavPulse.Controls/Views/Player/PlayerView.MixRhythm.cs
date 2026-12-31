using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private Func<TrackFile, bool>? _readMixRhythm;
    private readonly List<WeakReference<CatalogBrowserView>> _mixRhythmBrowsers = [];

    public void ConfigureMixRhythm(Func<TrackFile, bool> read) => _readMixRhythm = read;

    private void ConfigureCatalogMixRhythm(CatalogBrowserView browser)
    {
        browser.ConfigureMixRhythm(_readMixRhythm);
        _mixRhythmBrowsers.RemoveAll(item => !item.TryGetTarget(out var view) || !view.IsMixRhythmActive);
        _mixRhythmBrowsers.Add(new(browser));
    }

    public void RefreshMixRhythm()
    {
        if (Panel is null) _queue.RefreshMixRhythm();
        if (Panel is TrackLibraryPanel library) library.RefreshMixRhythm();
        for (int i = _mixRhythmBrowsers.Count - 1; i >= 0; i--)
        {
            if (_mixRhythmBrowsers[i].TryGetTarget(out var browser) && browser.IsMixRhythmActive)
                browser.RefreshMixRhythm();
            else _mixRhythmBrowsers.RemoveAt(i);
        }
    }
}
