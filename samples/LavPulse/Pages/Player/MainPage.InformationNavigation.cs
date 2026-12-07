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
    }

    private Task<bool>? RequestInformationOpen(View candidate, View? origin, CancellationToken token)
    {
        // Do not insert managed entries into a legacy editor/result session.
        // Its existing local stack owns all pages above that editor until it closes.
        if (_closed || !_windowVisible || token.IsCancellationRequested || _pendingInformation is not null ||
            !ReferenceEquals(_view.Panel, origin)) return Task.FromResult(false);
        if (_view.IsInformationPageOpen && !IsManagedInformationCurrent) return null;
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

    private async Task RequestInformationBackAsync(View expected)
    {
        if (_closed || !ReferenceEquals(_view.Panel, expected) || !IsManagedInformationCurrent ||
            _primaryNavigation is not { } navigation || navigation.OutstandingCount != 0) return;
        try
        {
            ReportInformationNavigation(await navigation.ExecuteAsync(new(UiInputAction.Back,
                UiNavigationTarget.Scope(InformationScopeKey), Source: UiInputSource.Control), _lifetime.Token));
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-information", failure);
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
        private bool CanTransition(UiNavigationPresentation transition)
        {
            if (!page.IsInformationSelected || !page._windowVisible || page._view.HasActionOverlay ||
                transition.Next is null) return false;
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
            bool allowed = false;
            await owner.InvokeAsync(() => allowed = CanTransition(transition), token).ConfigureAwait(false);
            return allowed;
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            IUiNavigationActivation? activation = null;
            await owner.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!CanTransition(transition))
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
                    activation = page._view.PrepareInformationPageClose(current,
                        next == 0 ? page._informationParent : page._managedInformationPages[next], owner);
                else throw new InvalidOperationException("Unsupported information presentation.");
            }, token).ConfigureAwait(false);
            return activation!;
        }
    }
}
#endif
