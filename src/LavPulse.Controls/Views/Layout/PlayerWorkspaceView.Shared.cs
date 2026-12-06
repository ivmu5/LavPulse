#if LAVPULSE_OWNED_WORKSPACE
using System.Diagnostics;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Windowing;

namespace Laveyana.LavPulse.Controls;

/// <summary>Hosts the shared workspace without changing the persistent player shell.</summary>
internal sealed class PlayerWorkspaceView : ContentView
{
    private readonly Grid _content;
    private readonly Func<bool> _useRails;
    private readonly double _sideInset = MixerStyle.IsPhone ? 12 : 16;
    private readonly double _topInset = 14;
    private UiWorkspaceWindow? _workspace;
    private bool _railMode;
#if LAVPULSE_FIVE_ZONE_UI
    private readonly ContentView _navigation = new();
    private readonly ContentView _actions = new();
    private TrackLibraryPanel? _library, _requestedLibrary, _presentedLibrary;
#endif
    private long _profileStarted, _metricWindow;
    private int _commits;
    private double _maxProfileMs;
#if WINDOWS
    private const double CaptionInset = WindowsWindowChrome.ContentInset;
#else
    private const double CaptionInset = 0;
#endif

    internal bool CollectMetrics
    {
        get => _metricWindow != 0;
        set
        {
            if (value == CollectMetrics) return;
            _commits = 0;
            _maxProfileMs = 0;
            _profileStarted = 0;
            _metricWindow = value ? Stopwatch.GetTimestamp() : 0;
        }
    }

    public PlayerWorkspaceView(Grid content, Func<bool> useRails)
    {
#if IOS
        if (MixerStyle.IsPhone)
        {
            _sideInset = 10;
            _topInset = 8;
        }
#endif
        _content = content;
        _useRails = useRails;
        Content = content;
    }

    internal UiWorkspaceWindow Attach(Window window, UiScope scope)
    {
        if (_workspace is not null || !ReferenceEquals(Content, _content))
            throw new InvalidOperationException("The player workspace host is already attached.");

        var builder = new UiWorkspaceBuilder()
            .View(UiWorkspaceSlots.Content, _ => _content, ownsView: false);
#if LAVPULSE_FIVE_ZONE_UI
        builder.View(UiWorkspaceSlots.Navigation, _ => _navigation, ownsView: false)
            .View(UiWorkspaceSlots.Actions, _ => _actions, ownsView: false);
#endif
        var definition = builder.Fallback("player", profile => profile.Place(new(UiWorkspaceSlots.Content))).Build();
        Content = null;
        var workspace = new UiWorkspaceFactory(definition)
            .AttachOwnedIn(window, scope, this, new MauiUiDispatcher(Dispatcher));
        _workspace = workspace;
        workspace.LayoutChanged += OnLayoutChanged;
        try
        {
            var rails = _useRails();
            var result = workspace.SetPage(CreateOptions(rails));
            if (result.Error is { } error) throw new InvalidOperationException(error.Message);
            _railMode = rails;
            return workspace;
        }
        catch
        {
            StopUpdates();
            workspace.RequestStop();
            throw;
        }
    }

    internal void StopUpdates()
    {
        if (_workspace is { } workspace) workspace.LayoutChanged -= OnLayoutChanged;
        _workspace = null;
#if LAVPULSE_FIVE_ZONE_UI
        _presentedLibrary?.SetWorkspaceRails(null, null);
        _presentedLibrary = _library = _requestedLibrary = null;
#endif
    }

    internal void RefreshGeometry(TrackLibraryPanel? library = null)
    {
        var workspace = _workspace;
        bool next = _useRails();
        if (workspace is null) return;
#if LAVPULSE_FIVE_ZONE_UI
        _requestedLibrary = library;
        bool changedPanel = !ReferenceEquals(_library, library);
        if (!changedPanel && _railMode == next) return;
        var previous = _library;
        _library = library;
#else
        if (_railMode == next) return;
#endif
        var result = workspace.SetPage(CreateOptions(next));
        if (result.Error is { } error)
        {
#if LAVPULSE_FIVE_ZONE_UI
            _library = previous;
            // Do not leave an old page's controls accessible if route layout fails.
            if (changedPanel)
            {
                _presentedLibrary?.SetWorkspaceRails(null, null);
                _presentedLibrary = null;
            }
#endif
            System.Diagnostics.Debug.WriteLine($"LavPulse workspace profile: {error.Message}");
            return;
        }
        _railMode = next;
    }

    private UiWorkspacePageOptions CreateOptions(bool rails)
    {
#if LAVPULSE_FIVE_ZONE_UI
        bool external = rails && _library is not null;
#endif
        return new UiWorkspacePageOptions().ConfigureLayout(layout =>
        {
            if (CollectMetrics) _profileStarted = Stopwatch.GetTimestamp();
            var viewport = layout.Viewport;
            var t = PlayerWorkspaceTracks.Measure(viewport.Width, viewport.Height,
                _sideInset, _topInset, CaptionInset, rails);
#if LAVPULSE_FIVE_ZONE_UI
            var split = PlayerWorkspaceRailTracks.Measure(viewport.Width, viewport.Height, _sideInset, t,
                external);
            if (split.HasRails)
            {
                layout.Grid([new(t.Top), new(t.Main), new(t.Bottom)],
                    [new(t.Left), new(split.Rail), new(split.Gap), new(split.Center),
                        new(split.Gap), new(split.Rail), new(t.Right)])
                    .Place(new(UiWorkspaceSlots.Navigation, Row: 1, Column: 1))
                    .Place(new(UiWorkspaceSlots.Content, Row: 1, Column: 3))
                    .Place(new(UiWorkspaceSlots.Actions, Row: 1, Column: 5));
            }
            else
#endif
            {
                layout.Grid([new(t.Top), new(t.Main), new(t.Bottom)],
                    [new(t.Left), new(t.Center), new(t.Right)])
                    .Place(new(UiWorkspaceSlots.Content, Row: 1, Column: 1));
            }
#if LAVPULSE_FIVE_ZONE_UI
            layout.CompactRailInset(CompactRightInset(viewport.Width, viewport.Height));
#endif
        });
    }

    private void OnLayoutChanged(object? sender, UiWorkspaceLayoutPlan plan)
    {
#if LAVPULSE_FIVE_ZONE_UI
        var next = ReferenceEquals(_library, _requestedLibrary) &&
            plan.Placements.Any(p => ReferenceEquals(p.Slot, UiWorkspaceSlots.Navigation))
            ? _library : null;
        if (!ReferenceEquals(next, _presentedLibrary))
        {
            _presentedLibrary?.SetWorkspaceRails(null, null);
            _presentedLibrary = null;
            if (next is not null)
            {
                next.SetWorkspaceRails(_navigation, _actions);
                _presentedLibrary = next;
            }
        }
#endif
        if (!CollectMetrics || _profileStarted == 0) return;
        long now = Stopwatch.GetTimestamp();
        _maxProfileMs = Math.Max(_maxProfileMs, Stopwatch.GetElapsedTime(_profileStarted, now).TotalMilliseconds);
        _profileStarted = 0;
        _commits++;
        if (Stopwatch.GetElapsedTime(_metricWindow, now).TotalSeconds < 1) return;
        PlaybackUiDiagnostics.Measure("workspace.profile", $"commits={_commits}", _maxProfileMs);
        _metricWindow = now;
        _commits = 0;
        _maxProfileMs = 0;
    }

    internal AdaptivePanelLayout MeasurePanelLayout(double width, double height, double windowWidth, double windowHeight) =>
        AdaptivePanelLayout.MeasureWorkspace(width, height, windowWidth, windowHeight, _sideInset);

#if LAVPULSE_FIVE_ZONE_UI
    internal double CompactRightInset(double width, double height) =>
        PlayerWorkspaceBounds.CompactRightInset(width, height, _sideInset);
#endif
}
#endif
