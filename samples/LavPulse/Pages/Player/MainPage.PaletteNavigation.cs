#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private static readonly UiKey<UiNavigationScope> PaletteScopeKey = new("player.settings.palette");
    private static readonly UiPageKey<bool> PalettePageKey = new("player.settings.palette.editing");
    private UiNavigationScope? _paletteNavigation;
    private PlayerSettingsPanel? _paletteScopePanel;
    private bool _paletteRequestPending, _palettePresenting;
    // The coordinator captures the submitting ExecutionContext. A later queued
    // native Back must not inherit a Save payload from a rejected request.
    private readonly AsyncLocal<PaletteAcceptance?> _paletteAcceptance = new();
    private sealed record PaletteAcceptance(PlayerSettingsPanel Panel, PlayerColors Colors);

    private void AttachPaletteNavigation(IUiDispatcher owner, UiNavigationService navigation)
    {
        _paletteNavigation = navigation.CreateScope(PaletteScopeKey, new PalettePresenter(this, owner),
            () => !_closed && _paletteScopePanel is { } settings && ReferenceEquals(_view.Panel, settings) &&
                navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) == PrimaryPage.Settings,
            new UiNavigationOptions { Mode = UiNavigationMode.History, HistoryLimit = 2,
                StartPage = PalettePageKey.At(false) });
    }

    private void ObservePaletteVisibility(PlayerSettingsPanel settings, bool editing)
    {
        // Forced lifecycle dismissal (unload, shutdown, an external overlay teardown)
        // must never leave a stale active child route or manufacture a forward entry.
        if (!_palettePresenting && !editing && ReferenceEquals(_paletteScopePanel, settings))
            _paletteScopePanel = null;
    }

    private async Task RequestPaletteEditingAsync(PlayerSettingsPanel settings, bool editing, PlayerColors? colors)
    {
        if (_closed || !ReferenceEquals(_view.Panel, settings) || _paletteRequestPending ||
            _paletteNavigation is not { } scope || _primaryNavigation is not { } navigation ||
            navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) != PrimaryPage.Settings ||
            editing == settings.IsPaletteEditorOpen || !settings.CanNavigatePalette ||
            navigation.OutstandingCount != 0) return;

        // Hide a retained information branch while selecting this sibling.
        // Retire it only after the actual editor opening commits.
        _paletteRequestPending = true;
        var previousPanel = _paletteScopePanel;
        _paletteScopePanel = settings;
        try
        {
            if (editing)
            {
                if (!ReferenceEquals(previousPanel, settings) || scope.Snapshot.Current is null)
                {
                    var reset = await scope.ResetAsync(PalettePageKey.At(false), _lifetime.Token);
                    if (reset.Status is not (UiNavigationStatus.Applied or UiNavigationStatus.Unchanged))
                    {
                        _paletteScopePanel = previousPanel;
                        ReportPaletteNavigation(reset);
                        return;
                    }
                }
                ReportPaletteNavigation(await navigation.NavigateAsync(PalettePageKey.At(true),
                    UiNavigationTarget.Scope(PaletteScopeKey), cancellationToken: _lifetime.Token));
            }
            else
            {
                // Capture the Save payload only for this admitted, explicit close.
                // Physical Back has no payload and therefore discards the editor draft.
                var prior = _paletteAcceptance.Value;
                Task<UiNavigationOutcome> close;
                try
                {
                    _paletteAcceptance.Value = colors is { } accepted ? new(settings, accepted) : null;
                    close = navigation.ExecuteAsync(new(UiInputAction.Back,
                        UiNavigationTarget.Scope(PaletteScopeKey), Source: UiInputSource.Control), _lifetime.Token);
                }
                finally { _paletteAcceptance.Value = prior; }
                ReportPaletteNavigation(await close);
            }
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-palette", failure);
        }
        finally { _paletteRequestPending = false; }
    }

    private void ReportPaletteNavigation(UiNavigationOutcome outcome)
    {
        if (!_closed && outcome.Error is { } error)
            _view.Status.Text = $"Не удалось выполнить переход. {error.Message}";
    }

    private sealed class PalettePresenter(MainPage page, IUiDispatcher owner) : IUiNavigationPresenter
    {
        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            bool allowed = false;
            await owner.InvokeAsync(() => allowed = !page._closed && page._windowVisible &&
                page._paletteScopePanel is { } settings && ReferenceEquals(page._view.Panel, settings) &&
                settings.CanNavigatePalette && (transition.Next is not null || !settings.IsPaletteEditorOpen),
                token).ConfigureAwait(false);
            return allowed;
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            IUiNavigationActivation? activation = null;
            var acceptance = page._paletteAcceptance.Value;
            await owner.InvokeAsync(() =>
            {
                if (page._closed || page._paletteScopePanel is not { } settings ||
                    !ReferenceEquals(page._view.Panel, settings) || transition.Next is null)
                    throw new InvalidOperationException("The settings palette is no longer available.");
                bool next = transition.Next.Page.Get(PalettePageKey);
                PlayerColors? colors = !next && acceptance is not null &&
                    ReferenceEquals(acceptance.Panel, settings) ? acceptance.Colors : null;
                activation = new PaletteDispatchActivation(page, settings, owner,
                    settings.PreparePaletteTransition(next, colors), next);
            }, token).ConfigureAwait(false);
            return activation!;
        }
    }

    private sealed class PaletteDispatchActivation(MainPage page, PlayerSettingsPanel settings,
        IUiDispatcher owner, IUiNavigationActivation activation, bool opening) : IUiNavigationActivation
    {
        private bool _applied, _disposed;

        private async ValueTask OnOwnerAsync(Func<ValueTask> work, CancellationToken token = default)
        {
            ValueTask operation = default;
            await owner.InvokeAsync(() =>
            {
                page._palettePresenting = true;
                try { operation = work(); }
                finally { page._palettePresenting = false; }
            }, token).ConfigureAwait(false);
            await operation.ConfigureAwait(false);
        }

        public async ValueTask ApplyAsync(CancellationToken token)
        {
            await OnOwnerAsync(() =>
            {
                if (page._closed || !ReferenceEquals(page._view.Panel, settings))
                    throw new InvalidOperationException("The settings screen changed before palette apply.");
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
                    await owner.InvokeAsync(() => page.RetireInformationReplayFor(settings)).ConfigureAwait(false);
            }
        }
    }
}
#endif
