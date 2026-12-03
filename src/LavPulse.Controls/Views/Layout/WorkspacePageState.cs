namespace Laveyana.LavPulse.Controls;

/// <summary>Remembers native viewport positions while an attached page is covered.</summary>
internal sealed class WorkspacePageState
{
    private readonly List<(ScrollView View, double X, double Y)> _scrolls = [];
#if WINDOWS
    private VisualElement? _focus;
#endif

    public static WorkspacePageState Capture(View page)
    {
        var state = new WorkspacePageState();
        state.Visit(page);
        return state;
    }

    private void Visit(IVisualTreeElement element)
    {
        if (element is VisualElement { IsVisible: false }) return;
        if (element is ScrollView scroll && (scroll.ScrollX != 0 || scroll.ScrollY != 0))
            _scrolls.Add((scroll, scroll.ScrollX, scroll.ScrollY));
        if (element is VisualElement { IsFocused: true } focused)
        {
            if (focused is Entry or Editor or SearchBar) focused.Unfocus();
#if WINDOWS
            else _focus = focused;
#endif
        }
        foreach (var child in element.GetVisualChildren()) Visit(child);
    }

    public void Restore(View page, Func<bool> isCurrent)
    {
        page.Dispatcher.Dispatch(async () =>
        {
            try
            {
                foreach (var (view, x, y) in _scrolls)
                {
                    if (!isCurrent() || !page.IsVisible) return;
                    if (view.Handler is null || !view.IsVisible || view.ScrollX == x && view.ScrollY == y) continue;
                    double targetX = TrackListLayout.RestoreScrollOffset(x, view.ContentSize.Width, view.Width);
                    double targetY = TrackListLayout.RestoreScrollOffset(y, view.ContentSize.Height, view.Height);
                    if (view.ScrollX != targetX || view.ScrollY != targetY)
                        await view.ScrollToAsync(targetX, targetY, animated: false);
                }
#if WINDOWS
                if (isCurrent() && page.IsVisible && _focus is { IsVisible: true, Handler: not null }) _focus.Focus();
#endif
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        });
    }
}
