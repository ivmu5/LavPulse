using System.Threading;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class TrackLibraryPanel
{
    public void ConfigureCatalog(Func<CancellationToken, Task<CatalogTreeNode[]>> load,
        Func<TrackFile, Task> edit, Func<TrackFile, Task> add, Func<TrackFile, Task> play,
        Func<TrackFile, Task>? menu = null, Func<ArtistCreditDraft, Task>? openArtist = null)
    {
        _catalogBrowser = new CatalogBrowserView(load, edit, add, play, _token, menu: menu, openArtist: openArtist);
        _catalogBrowser.ConfigureMixRhythm(_readMixRhythm);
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
            _folderPageState?.Restore(_tree, () => !_catalogMode && !_closed);
            _folderPageState = null;
            _heading.Text = "Медиатека";
        }
        else
        {
            await _catalogBrowser.ReloadAsync();
            _token.ThrowIfCancellationRequested();
            _folderPageState = WorkspacePageState.Capture(_tree);
            _catalogMode = true;
            _tree.IsVisible = false;
            _catalogHost.IsVisible = true;
            _heading.Text = "Композиции";
            _message.Text = "";
        }
        RefreshMixRhythm();
    }

    private WorkspacePageState? _folderPageState;
}

