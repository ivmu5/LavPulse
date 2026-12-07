#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private static readonly UiKey<UiNavigationScope> TextInformationScopeKey = new("player.information.text");
    private static readonly UiPageKey<bool> TextInformationPageKey = new("player.information.text.open");
    private UiNavigationScope? _textInformationNavigation;
    private PlayerSettingsPanel? _textInformationParent;
    private View? _textInformationPage;
    private (string Title, string Text)? _pendingTextInformation;
    private bool _textInformationOpening;

    private bool IsManagedTextInformationCurrent => _textInformationPage is { } page &&
        ReferenceEquals(_view.Panel, page);

    // A legacy editor can temporarily cover this page. In that case the existing
    // editor stack owns Back until the exact managed text page is visible again.
    private bool IsTextInformationSelected => !_closed && _textInformationParent is { } parent &&
        (_textInformationPage is not null ? IsManagedTextInformationCurrent :
            _textInformationOpening && ReferenceEquals(_view.Panel, parent));

    private void AttachTextInformationNavigation(IUiDispatcher owner, UiNavigationService navigation)
    {
        _textInformationNavigation = navigation.CreateScope(TextInformationScopeKey,
            new TextInformationPresenter(this, owner), () => IsTextInformationSelected &&
                navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) == PrimaryPage.Settings,
            new UiNavigationOptions { Mode = UiNavigationMode.History, HistoryLimit = 2,
                StartPage = TextInformationPageKey.At(false) });
    }

    private async Task OpenTextInformationAsync(PlayerSettingsPanel parent, string title, string text)
    {
        if (_closed || !_windowVisible || _textInformationOpening || _textInformationPage is not null ||
            !ReferenceEquals(_view.Panel, parent) || _view.HasActionOverlay ||
            _textInformationNavigation is not { } scope || _primaryNavigation is not { } navigation ||
            navigation.OutstandingCount != 0 ||
            navigation.Root.Snapshot.Current?.Page.Get(PrimaryKey) != PrimaryPage.Settings) return;

        _textInformationOpening = true;
        _textInformationParent = parent;
        _pendingTextInformation = (title, text);
        try
        {
            // Previous text routes are deliberately non-replayable. Reset a
            // retired branch before admitting a new report, retaining no text.
            var reset = await scope.ResetAsync(TextInformationPageKey.At(false), _lifetime.Token);
            ReportTextInformation(reset);
            if (reset.Status is not (UiNavigationStatus.Applied or UiNavigationStatus.Unchanged) ||
                _closed || !_textInformationOpening || !ReferenceEquals(_textInformationParent, parent) ||
                !ReferenceEquals(_view.Panel, parent)) return;
            var opened = await scope.NavigateAsync(TextInformationPageKey.At(true),
                cancellationToken: _lifetime.Token);
            ReportTextInformation(opened);
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-information", failure);
        }
        finally
        {
            _pendingTextInformation = null;
            _textInformationOpening = false;
            if (_textInformationPage is null) _textInformationParent = null;
        }
    }

    private async Task RequestTextInformationBackAsync(View expected)
    {
        if (_closed || !ReferenceEquals(_textInformationPage, expected) ||
            !IsManagedTextInformationCurrent || _primaryNavigation is not { } navigation) return;
        try
        {
            ReportTextInformation(await navigation.ExecuteAsync(new(UiInputAction.Back,
                UiNavigationTarget.Scope(TextInformationScopeKey), Source: UiInputSource.Control), _lifetime.Token));
        }
        catch (Exception failure)
        {
            if (!_closed) RecordDiagnosticFailure("ui.navigation-information", failure);
        }
    }

    private void ReportTextInformation(UiNavigationOutcome outcome)
    {
        if (!_closed && outcome.Error is { } error)
            _view.Status.Text = $"Не удалось выполнить переход. {error.Message}";
    }

    private void RetireTextInformation()
    {
        _textInformationPage = null;
        _textInformationParent = null;
        _pendingTextInformation = null;
        _textInformationOpening = false;
    }

    private void OnTextInformationOpened(View page)
    {
        if (_closed || _textInformationNavigation is null || !ReferenceEquals(_view.Panel, page)) return;
        _textInformationPage = page;
        _pendingTextInformation = null;
        InformationPageOpened();
    }

    private void OnTextInformationClosed(View page)
    {
        if (!ReferenceEquals(_textInformationPage, page)) return;
        // The same retirement runs for a forced lifecycle close. Never leave a
        // detached report selected or retain its potentially large text.
        RetireTextInformation();
        ++_informationRequest;
        RefreshAfterInformationPageClosed();
    }

    private sealed class TextInformationPresenter(MainPage page, IUiDispatcher owner) : IUiNavigationPresenter
    {
        public async ValueTask<bool> CanLeaveAsync(UiNavigationPresentation transition, CancellationToken token)
        {
            bool allowed = false;
            await owner.InvokeAsync(() =>
            {
                // Refuse departure to the primary scope while this child is
                // selected. Back must commit the report's own removal first.
                if (!page.IsTextInformationSelected || !page._windowVisible ||
                    page._view.HasActionOverlay || transition.Next is null) return;
                bool next = transition.Next.Page.Get(TextInformationPageKey);
                allowed = transition.Action switch
                {
                    UiNavigationAction.Reset => !next && page._textInformationOpening &&
                        page._textInformationPage is null,
                    UiNavigationAction.Navigate => next && page._textInformationOpening &&
                        page._pendingTextInformation is not null && page._textInformationPage is null,
                    UiNavigationAction.Back => !next && page.IsManagedTextInformationCurrent,
                    _ => false
                };
            }, token).ConfigureAwait(false);
            return allowed;
        }

        public async ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition,
            CancellationToken token)
        {
            IUiNavigationActivation? activation = null;
            await owner.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!page.IsTextInformationSelected || transition.Next is null ||
                    page._textInformationParent is not { } parent || page._view.HasActionOverlay)
                    throw new InvalidOperationException("The report parent is no longer available.");
                bool next = transition.Next.Page.Get(TextInformationPageKey);
                if (next && transition.Action == UiNavigationAction.Navigate &&
                    page._pendingTextInformation is { } payload && page._textInformationPage is null)
                    activation = page._view.PrepareInformationTextPage(parent, payload.Title, payload.Text, owner,
                        candidate => _ = page.RequestTextInformationBackAsync(candidate),
                        page.OnTextInformationOpened, page.OnTextInformationClosed);
                else if (!next && transition.Action == UiNavigationAction.Back &&
                    page._textInformationPage is { } current && page.IsManagedTextInformationCurrent)
                    activation = page._view.PrepareInformationPageClose(current, owner);
                else if (!next && page._textInformationPage is null && page._textInformationOpening &&
                    transition.Action == UiNavigationAction.Reset)
                    activation = new NoChangeActivation();
                else
                    throw new InvalidOperationException("Unsupported or stale text information route.");
            }, token).ConfigureAwait(false);
            return activation!;
        }
    }
}
#endif
