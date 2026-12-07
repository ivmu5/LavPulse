#if LAVPULSE_OWNED_WORKSPACE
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

    private bool IsInformationSelected => !_closed && (IsManagedInformationCurrent ||
        (_managedInformationPages.Count == 0 && _pendingInformation is { } pending &&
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
            if (_managedInformationPages.Count == 0) _informationParent = null;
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
        _informationParent = null;
        _pendingInformation = null;
    }

    private void OnInformationOpened(long id, View candidate)
    {
        if (_closed || _informationNavigation is null || !ReferenceEquals(_view.Panel, candidate)) return;
        _managedInformationPages.Add(id, candidate);
        InformationPageOpened();
    }

    private void OnInformationClosed(long id, View candidate)
    {
        if (!_managedInformationPages.TryGetValue(id, out var current) || !ReferenceEquals(current, candidate)) return;
        _managedInformationPages.Remove(id);
        if (_managedInformationPages.Count == 0) RetireInformationBranch();
        ++_informationRequest;
        RefreshAfterInformationPageClosed();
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
                // Closed pages are not replayed until a descriptor/factory can recreate them.
                _ => false
            };
        }

        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            Task<bool>? pending = null;
            var intent = page._informationCloseIntent.Value;
            await owner.InvokeAsync(() =>
            {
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
            return activation!;
        }
    }
}
#endif
