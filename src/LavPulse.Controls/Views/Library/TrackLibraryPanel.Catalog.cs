using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class TrackLibraryPanel
{
    public void ConfigureCatalog(Func<CancellationToken, Task<CatalogTreeNode[]>> load,
        Func<TrackFile, Task> edit, Func<TrackFile, Task> add, Func<TrackFile, Task> play)
    {
        _catalogBrowser = new CatalogBrowserView(load, edit, add, play, _token);
        _catalogHost.Content = _catalogBrowser;
        UpdateActions();
    }

    private async Task ToggleCatalogAsync()
    {
        if (_catalogBrowser is null || _catalogBrowser.IsBusy) return;
        if (_catalogMode)
        {
            _catalogMode = false;
            _catalogHost.IsVisible = false;
            _tree.IsVisible = true;
            await OpenLibraryAsync();
        }
        else
        {
            await _catalogBrowser.ReloadAsync();
            _token.ThrowIfCancellationRequested();
            _catalogMode = true;
            _tree.IsVisible = false;
            _catalogHost.IsVisible = true;
            _heading.Text = "Композиции";
            _message.Text = "";
        }
    }
}
