#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private enum PrimaryPage { Home, Library, Settings, Equalizer, ReportMarker }
    private static readonly UiPageKey<PrimaryPage> PrimaryKey = new("player.primary");
    private UiNavigationService? _primaryNavigation;
    private bool _primaryForwardSuppressed;
    private ReportMarkerRequest? _pendingReportMarker;
    // Explicit dismiss buttons must not close a different panel if commands queue.
    private readonly AsyncLocal<View?> _primaryCloseExpected = new();
    private sealed record ReportMarkerRequest(CachedTrack Track, long Position, TrackMarkMode Mode);

    private UiNavigationScope CreatePrimaryScope(IUiDispatcher owner) =>
        new(new PrimaryPresenter(this, owner), new UiNavigationOptions
        {
            Mode = UiNavigationMode.History,
            HistoryLimit = 2,
            StartPage = PrimaryKey.At(PrimaryPage.Home),
            HomePage = PrimaryKey.At(PrimaryPage.Home)
        });

    private bool RequestPrimaryPanel(PrimaryPage destination)
    {
        if (_closed || _view.Panel is not null || _pendingReportMarker is not null ||
            _primaryNavigation is not { } navigation) return false;
        _ = ObservePrimaryNavigationAsync(navigation.NavigateAsync(PrimaryKey.At(destination),
            UiNavigationTarget.Root, cancellationToken: _lifetime.Token));
        return true;
    }

    private async Task ObservePrimaryNavigationAsync(Task<UiNavigationOutcome> operation)
    {
        try
        {
            var result = await operation;
            if (!_closed && result.Error is { } error)
                _view.Status.Text = $"Не удалось выполнить переход. {error.Message}";
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-primary", failure);
        }
    }

    private async Task RequestPrimaryCloseAsync(View expected)
    {
        if (_closed || !ReferenceEquals(_view.Panel, expected) || _primaryNavigation is not { } navigation) return;
        try
        {
            Task<UiNavigationOutcome> operation;
            var prior = _primaryCloseExpected.Value;
            try
            {
                _primaryCloseExpected.Value = expected;
                operation = navigation.Root.BackAsync(_lifetime.Token);
            }
            finally { _primaryCloseExpected.Value = prior; }
            await ObservePrimaryNavigationAsync(operation);
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-primary", failure);
        }
    }

    private async Task RequestReportMarkerAsync(CachedTrack track, long position, TrackMarkMode mode)
    {
        if (_closed || _view.Panel is not null || _pendingReportMarker is not null ||
            _primaryNavigation is not { } navigation || navigation.OutstandingCount != 0 ||
            navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) != PrimaryPage.Home) return;
        var request = new ReportMarkerRequest(track, position, mode);
        _pendingReportMarker = request;
        try
        {
            await ObservePrimaryNavigationAsync(navigation.NavigateAsync(PrimaryKey.At(PrimaryPage.ReportMarker),
                UiNavigationTarget.Root, cancellationToken: _lifetime.Token));
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-primary", failure);
        }
        finally
        {
            if (ReferenceEquals(_pendingReportMarker, request)) _pendingReportMarker = null;
        }
    }

    private PrimaryPage? VisiblePrimaryPage => _view.Panel switch
    {
        null => PrimaryPage.Home,
        TrackLibraryPanel => PrimaryPage.Library,
        PlayerSettingsPanel => PrimaryPage.Settings,
        EqualizerPanel => PrimaryPage.Equalizer,
        TrackReportMarkPanel => PrimaryPage.ReportMarker,
        _ => null
    };

    private sealed class PrimaryPresenter(MainPage page, IUiDispatcher owner) : IUiNavigationPresenter
    {
        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            bool allowed = false;
            var expected = page._primaryCloseExpected.Value;
            await owner.InvokeAsync(() =>
            {
                var previous = transition.Previous?.Page.Get(PrimaryKey);
                var next = transition.Next?.Page.Get(PrimaryKey);
                allowed = !page._closed && page._windowVisible && !page._view.HasActionOverlay &&
                    (expected is null || ReferenceEquals(page._view.Panel, expected)) &&
                    previous == page.VisiblePrimaryPage && next is not null &&
                    (previous == next || previous == PrimaryPage.Home || next == PrimaryPage.Home) &&
                    (next != PrimaryPage.Library || !page._pickerOpen) &&
                    (next != PrimaryPage.ReportMarker || transition.Action == UiNavigationAction.Navigate &&
                        page._pendingReportMarker is not null) &&
                    (page._view.Panel is not TrackLibraryPanel library ||
                        library.CanLeaveLibrary && !library.IsImportFolderOpen) &&
                    (transition.Action != UiNavigationAction.Forward ||
                        !page._primaryForwardSuppressed && !page._view.IsQueueEditorOpen);
            }, token).ConfigureAwait(false);
            return allowed;
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            IUiNavigationActivation? prepared = null;
            var expected = page._primaryCloseExpected.Value;
            await owner.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (page._closed || transition.Next is null)
                    throw new InvalidOperationException("The primary screen is no longer available.");
                var next = transition.Next.Page.Get(PrimaryKey);
                var previous = transition.Previous?.Page.Get(PrimaryKey);
                if ((expected is not null && !ReferenceEquals(page._view.Panel, expected)) ||
                    page.VisiblePrimaryPage != (previous ?? PrimaryPage.Home))
                    throw new InvalidOperationException("The displayed screen changed before navigation preparation.");
                if (next == page.VisiblePrimaryPage)
                {
                    prepared = new NoChangeActivation();
                    return;
                }
                page.SaveOpenEqualizer();
                var start = page.StartPageMeasurement();
                View? candidate = next switch
                {
                    PrimaryPage.Home => null,
                    PrimaryPage.Library => page.CreateTrackLibraryPanel(),
                    PrimaryPage.Settings => page.CreateSettingsPanel(),
                    PrimaryPage.Equalizer => page.CreateEqualizerPanel(),
                    PrimaryPage.ReportMarker when transition.Action == UiNavigationAction.Navigate &&
                        page._pendingReportMarker is { } request =>
                        page.CreateReportMarkerPanel(request.Track, request.Position, request.Mode),
                    _ => throw new ArgumentOutOfRangeException(nameof(next))
                };
                try
                {
                    var prior = page._view.Panel;
                    prepared = new PrimaryActivation(owner, page, page.PreparePrimaryPanel(candidate),
                        prior, candidate, start);
                }
                catch
                {
                    if (candidate is not null) page.ReleasePrimaryPanel(candidate);
                    throw;
                }
            }, token).ConfigureAwait(false);
            return prepared!;
        }
    }

    private sealed class NoChangeActivation : IUiNavigationActivation
    {
        public ValueTask ApplyAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        public ValueTask RollbackAsync() => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class PrimaryActivation(IUiDispatcher owner, MainPage page,
        PlayerPanelActivation<View> activation, View? previous, View? candidate, long start) : IUiNavigationActivation
    {
        private bool _applied, _disposed;

        public ValueTask ApplyAsync(CancellationToken token) => owner.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            if (page._closed || page._view.HasActionOverlay || !ReferenceEquals(page._view.Panel, previous))
                throw new InvalidOperationException("The previous primary panel changed or an overlay opened before apply.");
            ++page._informationRequest;
            activation.Apply();
            _applied = true;
        }, token);

        public ValueTask RollbackAsync() => owner.InvokeAsync(() =>
        {
            _applied = false;
            activation.Rollback();
        });

        public ValueTask DisposeAsync() => owner.InvokeAsync(() =>
        {
            if (_disposed) return;
            _disposed = true;
            activation.Dispose();
            if (!_applied || page._closed) return;
            // The navigation engine publishes its snapshot before disposing the activation.
            // Report markers are one-shot editors; history cannot reopen a finished draft.
            page._primaryForwardSuppressed = previous is TrackReportMarkPanel;
            // Never reopen an information report against a replacement parent.
            page.RetireInformationBranch();
            if (previous is PlayerSettingsPanel || candidate is PlayerSettingsPanel)
                page._paletteScopePanel = null;
            if (previous is TrackLibraryPanel || candidate is TrackLibraryPanel)
                page._importScopePanel = null;
            if (candidate is not null)
            {
                // Leaving Home retires its editor branch; no stale child Forward can
                // reopen the editor after returning from a different primary panel.
                page._queueScopeEnabled = false;
                page.RunPanelPostCommit(page._view.CommitPrimaryPanel);
                if (candidate is TrackLibraryPanel library)
                    page.RunPanelPostCommit(() => { _ = library.InitializeAsync(); });
                page.RunPanelPostCommit(() =>
                {
                    page._diagnostics.Record(Diagnostics.DiagnosticCategory.Interface, "page.opened",
                        detail: candidate.GetType().Name);
                    page.RecordPageMeasurement(start, candidate.GetType().Name);
                });
            }
            if (previous is not null)
                page.RunPanelPostCommit(() => page._diagnostics.Record(Diagnostics.DiagnosticCategory.Interface,
                    "page.closed", detail: previous.GetType().Name));
        });
    }
}
#endif
