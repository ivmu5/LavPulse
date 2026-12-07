#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private static readonly UiKey<UiNavigationScope> QueueScopeKey = new("player.queue");
    private static readonly UiPageKey<bool> QueuePageKey = new("player.queue.editing");
    private UiNavigationScope? _queueNavigation;
    private bool _queueScopeEnabled, _queueRequestPending;

    private void AttachQueueNavigation(IUiDispatcher owner, UiNavigationService navigation)
    {
        _queueNavigation = navigation.CreateScope(QueueScopeKey, new QueuePresenter(this, owner),
            () => _queueScopeEnabled && !_closed && _view.Panel is null &&
                navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) == PrimaryPage.Home,
            new UiNavigationOptions { Mode = UiNavigationMode.History, HistoryLimit = 2,
                StartPage = QueuePageKey.At(false) });
        _view.QueueEditingRequest = editing => _ = RequestQueueEditingAsync(editing);
    }

    private async Task RequestQueueEditingAsync(bool editing)
    {
        if (_closed || _view.Panel is not null || _queueRequestPending ||
            _queueNavigation is not { } scope || _primaryNavigation is not { } navigation ||
            navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) != PrimaryPage.Home ||
            editing == _view.IsQueueEditorOpen) return;

        // Activating a child changes the captured path. Do not change that path
        // while an unrelated command is executing.
        if (!_queueScopeEnabled && navigation.OutstandingCount != 0) return;
        if (editing && IsInformationReplayBase) RetireInformationBranch();
        _queueRequestPending = true;
        bool previouslyEnabled = _queueScopeEnabled;
        _queueScopeEnabled = true;
        try
        {
            if (editing)
            {
                // An earlier parent departure may have retired an editor entry
                // without closing the child's reusable scope. Reset it before use.
                if (!previouslyEnabled || scope.Snapshot.Current is null)
                {
                    var reset = await scope.ResetAsync(QueuePageKey.At(false), _lifetime.Token);
                    if (reset.Status is not (UiNavigationStatus.Applied or UiNavigationStatus.Unchanged))
                    {
                        if (!previouslyEnabled) _queueScopeEnabled = false;
                        ReportQueueNavigation(reset);
                        return;
                    }
                }
                var opened = await navigation.NavigateAsync(QueuePageKey.At(true),
                    UiNavigationTarget.Scope(QueueScopeKey), cancellationToken: _lifetime.Token);
                ReportQueueNavigation(opened);
            }
            else
            {
                // Done closes the editor, unlike physical Back which first exits
                // deletion mode or dismisses the currently focused search.
                var closed = await navigation.ExecuteAsync(new(UiInputAction.Back,
                    UiNavigationTarget.Scope(QueueScopeKey), Source: UiInputSource.Control), _lifetime.Token);
                ReportQueueNavigation(closed);
            }
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-queue", failure);
        }
        finally { _queueRequestPending = false; }
    }

    private void ReportQueueNavigation(UiNavigationOutcome result)
    {
        if (!_closed && result.Error is { } error)
            _view.Status.Text = $"Не удалось выполнить переход. {error.Message}";
    }

    private sealed class QueuePresenter(MainPage page, IUiDispatcher owner) : IUiNavigationPresenter
    {
        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            bool allowed = false;
            await owner.InvokeAsync(() => allowed = !page._closed && page._windowVisible &&
                page._view.Panel is null && !page._view.HasActionOverlay &&
                page._view.CanChangeQueueEditor, token).ConfigureAwait(false);
            return allowed;
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            IUiNavigationActivation? prepared = null;
            await owner.InvokeAsync(() =>
            {
                if (page._closed || page._view.Panel is not null || transition.Next is null ||
                    !page._view.CanChangeQueueEditor)
                    throw new InvalidOperationException("The queue editor is not available.");
                bool next = transition.Next.Page.Get(QueuePageKey);
                bool prior = page._view.IsQueueEditorOpen;
                if (next == prior) { prepared = new NoChangeActivation(); return; }
                prepared = new QueueActivation(page, owner, prior, next, page._view.CaptureQueueEditorRestore());
            }, token).ConfigureAwait(false);
            return prepared!;
        }
    }

    private sealed class QueueActivation(MainPage page, IUiDispatcher owner, bool prior, bool next,
        Action restore) : IUiNavigationActivation
    {
        private bool _attempted, _applied, _disposed;

        public ValueTask ApplyAsync(CancellationToken token) => owner.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            if (page._closed || page._view.Panel is not null || page._view.IsQueueEditorOpen != prior ||
                !page._view.CanChangeQueueEditor)
                throw new InvalidOperationException("The queue changed before editor apply.");
            _attempted = true;
            bool changed = next ? page._view.TryOpenQueueEditor() : page._view.TryCloseQueueEditor();
            if (!changed || page._view.IsQueueEditorOpen != next)
                throw new InvalidOperationException("The queue editor rejected the transition.");
            _applied = true;
        }, token);

        public ValueTask RollbackAsync() => owner.InvokeAsync(() =>
        {
            _applied = false;
            if (_attempted) restore();
        });

        public ValueTask DisposeAsync() => owner.InvokeAsync(() =>
        {
            if (_disposed) return;
            _disposed = true;
            if (!_applied || page._closed) return;
            if (next)
            {
                page._primaryForwardSuppressed = true;
                page._forwardNavigation.Clear();
            }
        });
    }
}
#endif
