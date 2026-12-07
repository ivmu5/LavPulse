#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private const int InformationDepthLimit = 50;
    private static readonly UiKey<UiNavigationScope> InformationScopeKey = new("player.information");
    private static readonly UiPageKey<long> InformationPageKey = new("player.information.entry");
    private UiNavigationScope? _informationNavigation;
    // Only attached pages are indexed; history holds scalar identities, not views or data.
    private readonly Dictionary<long, View> _managedInformationPages = new();
    private readonly Dictionary<long, InformationReplay> _informationReplay = new();
    private View? _informationParent;
    private long _nextInformationEntry;
    private PendingInformation? _pendingInformation;
    // The coordinator captures the submitting ExecutionContext. A later native Back
    // must never inherit an explicit Save or cancellation approval.
    private readonly AsyncLocal<InformationCloseIntent?> _informationCloseIntent = new();
    private sealed record InformationCloseIntent(View Expected, Func<bool>? Approval, Action? BeforeClosed);
    private sealed record PendingInformation(long Entry, View Candidate, View? Origin);

    private bool IsManagedInformationCurrent => _informationNavigation?.Snapshot.Current?.Page.Get(InformationPageKey) is { } id &&
        _managedInformationPages.TryGetValue(id, out var current) && ReferenceEquals(_view.Panel, current);

    private bool HasInformationReplayNext
    {
        get
        {
            var snapshot = _informationNavigation?.Snapshot;
            return snapshot is not null && snapshot.Position + 1 < snapshot.History.Count &&
                _informationReplay.ContainsKey(snapshot.History[snapshot.Position + 1].Page.Get(InformationPageKey));
        }
    }

    // Keep an empty branch only while its exact parent is still available.
    private bool IsInformationReplayBase => _managedInformationPages.Count == 0 &&
        _pendingInformation is null && !_queueRequestPending && !_paletteRequestPending && !_importRequestPending &&
        ReferenceEquals(_view.Panel, _informationParent) &&
        (_informationParent switch
        {
            PlayerSettingsPanel settings => !settings.IsPaletteEditorOpen,
            TrackLibraryPanel library => !library.IsImportFolderOpen,
            null => !_view.IsQueueEditorOpen,
            _ => false
        }) && _informationNavigation?.Snapshot.Current?.Page.Get(InformationPageKey) == 0L &&
        HasInformationReplayNext;

    private bool IsInformationSelected => !_closed && (IsManagedInformationCurrent ||
        IsInformationReplayBase || (_managedInformationPages.Count == 0 && _pendingInformation is { } pending &&
            ReferenceEquals(_view.Panel, pending.Origin)));

    private void AttachInformationNavigation(IUiDispatcher owner, UiNavigationService navigation)
    {
        _informationNavigation = navigation.CreateScope(InformationScopeKey,
            new InformationPresenter(this, owner), () => IsInformationSelected,
            new UiNavigationOptions { Mode = UiNavigationMode.History, HistoryLimit = InformationDepthLimit + 1,
                StartPage = InformationPageKey.At(0L) });
        _view.ManagedInformationOpenRequested = RequestInformationOpen;
        _view.ManagedInformationCloseRequested = RequestInformationCloseAsync;
    }

    private Task<bool>? RequestInformationOpen(View candidate, View? origin, CancellationToken token)
    {
        if (_closed || !_windowVisible || token.IsCancellationRequested || _pendingInformation is not null ||
            !ReferenceEquals(_view.Panel, origin)) return Task.FromResult(false);
        if (_view.IsInformationPageOpen && !IsManagedInformationCurrent) return Task.FromResult(false);
        if (_view.HasActionOverlay ||
            _informationNavigation is not { } scope || _primaryNavigation is not { } navigation ||
            navigation.OutstandingCount != 0 || _managedInformationPages.Count >= InformationDepthLimit)
            return Task.FromResult(false);
        return OpenInformationAsync(scope, new(++_nextInformationEntry, candidate, origin), token);
    }

    private async Task<bool> OpenInformationAsync(UiNavigationScope scope, PendingInformation pending, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        bool first = _managedInformationPages.Count == 0;
        _pendingInformation = pending;
        if (first) _informationParent = pending.Origin;
        try
        {
            if (first)
            {
                var reset = await scope.ResetAsync(InformationPageKey.At(0L), linked.Token);
                ReportInformationNavigation(reset);
                if (reset.Status is not (UiNavigationStatus.Applied or UiNavigationStatus.Unchanged)) return false;
                _informationReplay.Clear();
            }
            if (_closed || !ReferenceEquals(_pendingInformation, pending) ||
                !ReferenceEquals(_view.Panel, pending.Origin)) return false;
            var opened = await scope.NavigateAsync(InformationPageKey.At(pending.Entry), cancellationToken: linked.Token);
            ReportInformationNavigation(opened);
            return opened.Status == UiNavigationStatus.Applied &&
                _managedInformationPages.TryGetValue(pending.Entry, out var current) && ReferenceEquals(current, pending.Candidate);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { return false; }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-information", failure);
            return false;
        }
        finally
        {
            if (ReferenceEquals(_pendingInformation, pending)) _pendingInformation = null;
            if (_managedInformationPages.Count == 0 && !IsInformationReplayBase)
                RetireInformationBranch();
        }
    }

    private Task RequestInformationBackAsync(View expected) =>
        RequestInformationCloseAsync(expected, null, null, default);

    private async Task<bool> RequestInformationCloseAsync(View expected, Func<bool>? approval, Action? beforeClosed,
        CancellationToken token)
    {
        if (_closed || token.IsCancellationRequested || !ReferenceEquals(_view.Panel, expected) ||
            !IsManagedInformationCurrent || _primaryNavigation is not { } navigation) return false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            Task<UiNavigationOutcome> close;
            var prior = _informationCloseIntent.Value;
            try
            {
                _informationCloseIntent.Value = new(expected, approval, beforeClosed);
                close = navigation.ExecuteAsync(new(UiInputAction.Back,
                    UiNavigationTarget.Scope(InformationScopeKey), Source: UiInputSource.Control), linked.Token);
            }
            finally { _informationCloseIntent.Value = prior; }
            var result = await close;
            ReportInformationNavigation(result);
            // Overlay/focus may consume explicit Back without changing the route.
            return result.Status == UiNavigationStatus.Applied &&
                !_managedInformationPages.Values.Any(page => ReferenceEquals(page, expected));
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-information", failure);
            return false;
        }
    }

    private void ReportInformationNavigation(UiNavigationOutcome outcome)
    {
        if (!_closed && outcome.Error is { } error)
            _view.Status.Text = $"Не удалось выполнить переход. {error.Message}";
    }

    private void RetireInformationBranch()
    {
        _managedInformationPages.Clear();
        _informationReplay.Clear();
        _informationParent = null;
        _pendingInformation = null;
    }

    // A sibling may hide an empty replay branch while preparing, but only
    // successful presentation may retire it. A covered live branch is never cleared.
    private void RetireInformationReplayFor(View? parent)
    {
        if (_managedInformationPages.Count == 0 && _pendingInformation is null &&
            ReferenceEquals(_informationParent, parent))
            RetireInformationBranch();
    }

    private void OnInformationOpened(long id, View candidate)
    {
        if (_closed || _informationNavigation is null || !ReferenceEquals(_view.Panel, candidate)) return;
        _managedInformationPages.Add(id, candidate);
        if (_informationParent is null)
        {
            _primaryForwardSuppressed = true;
            if (!_view.IsQueueEditorOpen) _queueScopeEnabled = false;
        }
        else if (_informationParent is PlayerSettingsPanel settings && !settings.IsPaletteEditorOpen)
            _paletteScopePanel = null;
        else if (_informationParent is TrackLibraryPanel library && !library.IsImportFolderOpen)
            _importScopePanel = null;
        if (_view.GetInformationReplay(candidate) is { } replay) _informationReplay[id] = replay;
        PruneInformationReplay();
        InformationPageOpened();
    }

    private void OnInformationClosed(long id, View candidate)
    {
        if (!_managedInformationPages.TryGetValue(id, out var current) || !ReferenceEquals(current, candidate)) return;
        _managedInformationPages.Remove(id);
        var snapshot = _informationNavigation?.Snapshot;
        if (snapshot is null || snapshot.Current?.Page.Get(InformationPageKey) == id)
        {
            // Forced removal is not a history commit. Never replay that branch.
            _informationReplay.Clear();
        }
        else if (!_informationReplay.ContainsKey(id))
        {
            // An editor or another non-replayable page is a history barrier:
            // its descendants cannot be reopened without their original owner.
            foreach (var entry in snapshot.History.Skip(snapshot.Position + 1))
                _informationReplay.Remove(entry.Page.Get(InformationPageKey));
        }
        PruneInformationReplay();
        if (_managedInformationPages.Count == 0 && !IsInformationReplayBase) RetireInformationBranch();
        ++_informationRequest;
        RefreshAfterInformationPageClosed();
    }

    private void PruneInformationReplay()
    {
        if (_informationNavigation is not { } scope) { _informationReplay.Clear(); return; }
        var retained = scope.Snapshot.History.Select(entry => entry.Page.Get(InformationPageKey)).ToHashSet();
        foreach (long id in _informationReplay.Keys.Where(id => !retained.Contains(id)).ToArray())
            _informationReplay.Remove(id);
    }

    private async Task<(View Page, Func<Task>? Initialize)> PrepareCatalogueReplayAsync(
        InformationReplay replay, CancellationToken token)
    {
        View? candidate = null;
        Func<Task>? initialize = null;
        void Capture(View view, Func<Task>? work) { candidate = view; initialize = work; }
        try
        {
            var lifetime = _lifetime.Token;
            bool readOnly = _view.HasTrackEditor;
            switch (replay)
            {
                case InformationReplay.Artist artist:
                    var profile = await Task.Run(() => _trackStore.ReadArtistProfileAsync(
                        new ArtistCreditDraft(artist.Name, ArtistId: artist.Id), token), token);
                    token.ThrowIfCancellationRequested();
                    if (profile.Id != artist.Id)
                        throw new InvalidOperationException("Исполнитель больше не доступен в медиатеке.");
                    await _view.ShowArtistProfilePageAsync(profile, readOnly ? null : EditCatalogTrackAsync,
                        readOnly ? null : AddCatalogTrackAsync, readOnly ? null : PlayCatalogTrackAsync,
                        lifetime, CloseInformationPage, readOnly ? null : ShowCatalogTrackActionsAsync,
                        prepare: Capture);
                    break;
                case InformationReplay.Recording recording:
                    await ShowTrackInfoAsync(await ResolveReplayTrackAsync(recording.LocalPath, token), token, Capture);
                    break;
                case InformationReplay.Related related:
                    var file = await ResolveReplayTrackAsync(related.LocalPath, token);
                    var (_, family) = await Task.Run(() => _trackStore.ReadRecordingDetailsAsync(file, token), token);
                    token.ThrowIfCancellationRequested();
                    await _view.ShowRelatedRecordingsPageAsync(family,
                        item => RunListActionAsync(() => ShowTrackInfoAsync(item)), CloseInformationPage,
                        lifetime, related.LocalPath, Capture);
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(replay));
            }
            token.ThrowIfCancellationRequested();
            return (candidate ?? throw new InvalidOperationException("Каталог изменился во время перехода."), initialize);
        }
        catch
        {
            if (candidate is not null) _view.AbandonInformationCandidate(candidate);
            throw;
        }
    }

    private Task<TrackFile> ResolveReplayTrackAsync(string path, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var file = _trackStore.CatalogFiles().FirstOrDefault(item =>
            string.Equals(item.LocalPath, path, comparison) && File.Exists(item.LocalPath));
        return file ?? throw new InvalidOperationException("Трек больше не доступен в медиатеке.");
    }, token);

    private async Task ObserveCatalogueReplayAsync(Func<Task> initialize)
    {
        try { await initialize(); }
        catch (OperationCanceledException) { }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-information", failure);
        }
    }

    private sealed class InformationPresenter(MainPage page, IUiDispatcher owner) : IUiNavigationPresenter
    {
        private bool CanTransition(UiNavigationPresentation transition, InformationCloseIntent? intent)
        {
            if (!page.IsInformationSelected || page._view.HasActionOverlay ||
                transition.Next is null) return false;
            if (!page._windowVisible && !(transition.Action == UiNavigationAction.Back &&
                intent is { Approval: not null } hiddenClose &&
                ReferenceEquals(page._view.Panel, hiddenClose.Expected))) return false;
            long next = transition.Next.Page.Get(InformationPageKey);
            long previous = transition.Previous?.Page.Get(InformationPageKey) ?? 0L;
            return transition.Action switch
            {
                UiNavigationAction.Reset => next == 0 && page._managedInformationPages.Count == 0 &&
                    page._pendingInformation is not null,
                UiNavigationAction.Navigate => page._pendingInformation is { } pending && pending.Entry == next &&
                    ReferenceEquals(page._view.Panel, pending.Origin) &&
                    (previous == 0 ? page._managedInformationPages.Count == 0 : page.IsManagedInformationCurrent),
                UiNavigationAction.Back => previous != 0 && page.IsManagedInformationCurrent &&
                    (next == 0 || page._managedInformationPages.ContainsKey(next)),
                UiNavigationAction.Forward => page._pendingInformation is null &&
                    !page._managedInformationPages.ContainsKey(next) && page._informationReplay.ContainsKey(next) &&
                    (previous == 0 ? page.IsInformationReplayBase : page.IsManagedInformationCurrent),
                _ => false
            };
        }

        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            Task<bool>? pending = null;
            var intent = page._informationCloseIntent.Value;
            await owner.InvokeAsync(() =>
            {
                // A retained report at the settings base must not trap Back,
                // Home, or an explicitly addressed parent transition.
                if (transition.Next is null)
                {
                    if (page.IsInformationReplayBase) pending = Task.FromResult(true);
                    return;
                }
                if (!CanTransition(transition, intent)) return;
                if (transition.Action != UiNavigationAction.Back)
                {
                    pending = Task.FromResult(true);
                    return;
                }
                if (page._view.Panel is not { } current ||
                    intent is not null && !ReferenceEquals(current, intent.Expected)) return;
                pending = intent?.Approval is { } approval
                    ? Task.FromResult(approval())
                    : page._view.CanCloseInformationPageAsync(current, token);
            }, token).ConfigureAwait(false);
            return pending is not null && await pending.ConfigureAwait(false);
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            IUiNavigationActivation? activation = null;
            Task<(View Page, Func<Task>? Initialize)>? loading = null;
            View? replayOrigin = null;
            long replayId = 0;
            // Capture before dispatch: native dispatchers need not flow ExecutionContext.
            var intent = page._informationCloseIntent.Value;
            await owner.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!CanTransition(transition, intent))
                    throw new InvalidOperationException("Unsupported or stale information route.");
                long next = transition.Next!.Page.Get(InformationPageKey);
                long previous = transition.Previous?.Page.Get(InformationPageKey) ?? 0L;
                if (transition.Action == UiNavigationAction.Reset)
                    activation = new NoChangeActivation();
                else if (transition.Action == UiNavigationAction.Navigate && page._pendingInformation is { } pending)
                    activation = page._view.PrepareInformationPageOpen(pending.Candidate, pending.Origin, owner,
                        candidate => _ = page.RequestInformationBackAsync(candidate),
                        candidate => page.OnInformationOpened(next, candidate),
                        candidate => page.OnInformationClosed(next, candidate));
                else if (transition.Action == UiNavigationAction.Forward &&
                    page._informationReplay.TryGetValue(next, out var replay))
                {
                    var origin = page._view.Panel;
                    if (replay is InformationReplay.Artist or InformationReplay.Recording or InformationReplay.Related)
                    {
                        replayOrigin = origin;
                        replayId = next;
                        loading = page.PrepareCatalogueReplayAsync(replay, token);
                        return;
                    }
                    var candidate = page._view.CreateInformationReplayPage(replay, page.CloseInformationPage);
                    try
                    {
                        activation = page._view.PrepareInformationPageOpen(candidate, origin, owner,
                            view => _ = page.RequestInformationBackAsync(view),
                            view => page.OnInformationOpened(next, view),
                            view => page.OnInformationClosed(next, view));
                    }
                    catch
                    {
                        page._view.AbandonInformationCandidate(candidate);
                        throw;
                    }
                }
                else if (transition.Action == UiNavigationAction.Back &&
                    page._managedInformationPages.TryGetValue(previous, out var current))
                {
                    if (intent is not null && (!ReferenceEquals(current, intent.Expected) ||
                        intent.Approval is { } approval && !approval()))
                        throw new InvalidOperationException("The explicit information close is no longer valid.");
                    activation = page._view.PrepareInformationPageClose(current,
                        next == 0 ? page._informationParent : page._managedInformationPages[next], owner,
                        intent?.BeforeClosed);
                }
                else throw new InvalidOperationException("Unsupported information presentation.");
            }, token).ConfigureAwait(false);
            if (loading is not null)
            {
                var prepared = await loading.ConfigureAwait(false);
                try
                {
                    await owner.InvokeAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!CanTransition(transition, intent) || !ReferenceEquals(page._view.Panel, replayOrigin))
                            throw new InvalidOperationException("The catalogue replay origin changed.");
                        activation = page._view.PrepareInformationPageOpen(prepared.Page, replayOrigin, owner,
                            view => _ = page.RequestInformationBackAsync(view),
                            view =>
                            {
                                page.OnInformationOpened(replayId, view);
                                if (prepared.Initialize is { } initialize)
                                    _ = page.ObserveCatalogueReplayAsync(initialize);
                            },
                            view => page.OnInformationClosed(replayId, view));
                    }, token).ConfigureAwait(false);
                }
                catch
                {
                    await owner.InvokeAsync(() => page._view.AbandonInformationCandidate(prepared.Page)).ConfigureAwait(false);
                    throw;
                }
            }
            return activation!;
        }
    }
}
#endif
