#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private readonly record struct ImportRoute(TrackFolderSource? Folder);
    private static readonly UiKey<UiNavigationScope> ImportScopeKey = new("player.library.import");
    private static readonly UiPageKey<ImportRoute> ImportPageKey = new("player.library.import.root");
    private static readonly UiPageAddress SavedLibraryPage = ImportPageKey.At(new(null));
    private UiNavigationScope? _importNavigation;
    private TrackLibraryPanel? _importScopePanel;
    private bool _importRequestPending;

    private void AttachImportNavigation(IUiDispatcher owner, UiNavigationService navigation)
    {
        _importNavigation = navigation.CreateScope(ImportScopeKey, new ImportPresenter(this, owner),
            () => !_closed && _importScopePanel is { } panel && ReferenceEquals(_view.Panel, panel) &&
                navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) == PrimaryPage.Library,
            new UiNavigationOptions { Mode = UiNavigationMode.History, HistoryLimit = 2,
                StartPage = SavedLibraryPage });
    }

    private async Task RequestImportAsync(TrackLibraryPanel panel, TrackFolderSource folder)
    {
        if (_closed || !ReferenceEquals(_view.Panel, panel) || _importRequestPending ||
            _importNavigation is not { } scope || _primaryNavigation is not { } navigation ||
            navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) != PrimaryPage.Library ||
            !panel.CanNavigateImport || navigation.OutstandingCount != 0) return;

        _importRequestPending = true;
        var previousPanel = _importScopePanel;
        _importScopePanel = panel;
        try
        {
            if (!ReferenceEquals(previousPanel, panel) || scope.Snapshot.Current is null)
            {
                var reset = await scope.ResetAsync(SavedLibraryPage, _lifetime.Token);
                if (reset.Status is not (UiNavigationStatus.Applied or UiNavigationStatus.Unchanged))
                {
                    _importScopePanel = previousPanel;
                    ReportImportNavigation(reset);
                    return;
                }
            }

            var destination = ImportPageKey.At(new(folder));
            // Selecting a different external root replaces the current import,
            // preserving the saved-library Back entry and not stacking pickers.
            var result = panel.IsImportFolderOpen
                ? await scope.ReplaceAsync(destination, _lifetime.Token)
                : await scope.NavigateAsync(destination, cancellationToken: _lifetime.Token);
            ReportImportNavigation(result);
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-import", failure);
        }
        finally { _importRequestPending = false; }
    }

    private void ReportImportNavigation(UiNavigationOutcome outcome)
    {
        if (!_closed && outcome.Error is { } error)
            _view.Status.Text = $"Не удалось открыть папку. {error.Message}";
    }

    private sealed class ImportPresenter(MainPage page, IUiDispatcher owner) : IUiNavigationPresenter
    {
        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            bool allowed = false;
            await owner.InvokeAsync(() => allowed = !page._closed && page._windowVisible &&
                !page._view.HasActionOverlay && page._importScopePanel is { } panel &&
                ReferenceEquals(page._view.Panel, panel) && panel.CanNavigateImport &&
                (transition.Next is not null || !panel.IsImportFolderOpen), token).ConfigureAwait(false);
            return allowed;
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            TrackLibraryPanel? panel = null;
            Task<IUiNavigationActivation>? pending = null;
            bool opening = false;
            await owner.InvokeAsync(() =>
            {
                panel = page._importScopePanel;
                if (page._closed || panel is null || !ReferenceEquals(page._view.Panel, panel) ||
                    transition.Next is null)
                    throw new InvalidOperationException("The library screen is no longer available.");
                var folder = transition.Next.Page.Get(ImportPageKey).Folder;
                opening = folder is not null;
                pending = panel.PrepareImportTransitionAsync(folder, token);
            }, token).ConfigureAwait(false);
            var activation = await pending!.ConfigureAwait(false);
            return new ImportDispatchActivation(page, panel!, owner, activation, opening);
        }
    }

    private sealed class ImportDispatchActivation(MainPage page, TrackLibraryPanel panel,
        IUiDispatcher owner, IUiNavigationActivation activation, bool opening) : IUiNavigationActivation
    {
        private bool _applied, _disposed;

        private async ValueTask OnOwnerAsync(Func<ValueTask> work, CancellationToken token = default)
        {
            ValueTask operation = default;
            await owner.InvokeAsync(() => operation = work(), token).ConfigureAwait(false);
            await operation.ConfigureAwait(false);
        }

        public async ValueTask ApplyAsync(CancellationToken token)
        {
            await OnOwnerAsync(() =>
            {
                if (page._closed || !ReferenceEquals(page._view.Panel, panel))
                    throw new InvalidOperationException("The library changed before import apply.");
                return activation.ApplyAsync(token);
            }, token).ConfigureAwait(false);
            _applied = true;
        }

        public ValueTask RollbackAsync()
        {
            _applied = false;
            return OnOwnerAsync(activation.RollbackAsync);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try { await OnOwnerAsync(activation.DisposeAsync).ConfigureAwait(false); }
            finally
            {
                if (_applied && opening)
                    await owner.InvokeAsync(() => page.RetireInformationReplayFor(panel)).ConfigureAwait(false);
            }
        }
    }
}
#endif
