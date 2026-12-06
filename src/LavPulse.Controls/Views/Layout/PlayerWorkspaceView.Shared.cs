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

        var definition = new UiWorkspaceBuilder()
            .View(UiWorkspaceSlots.Content, _ => _content, ownsView: false)
            .Fallback("player", profile => profile.Place(new(UiWorkspaceSlots.Content))).Build();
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
    }

    internal void RefreshGeometry()
    {
        var workspace = _workspace;
        bool next = _useRails();
        if (workspace is null || _railMode == next) return;
        var result = workspace.SetPage(CreateOptions(next));
        if (result.Error is { } error)
        {
            System.Diagnostics.Debug.WriteLine($"LavPulse workspace profile: {error.Message}");
            return;
        }
        _railMode = next;
    }

    private UiWorkspacePageOptions CreateOptions(bool rails) =>
        new UiWorkspacePageOptions().ConfigureLayout(layout =>
        {
            if (CollectMetrics) _profileStarted = Stopwatch.GetTimestamp();
            var viewport = layout.Viewport;
            var t = PlayerWorkspaceTracks.Measure(viewport.Width, viewport.Height,
                _sideInset, _topInset, CaptionInset, rails);
            layout.Grid([new(t.Top), new(t.Main), new(t.Bottom)],
                [new(t.Left), new(t.Center), new(t.Right)])
                .Place(new(UiWorkspaceSlots.Content, Row: 1, Column: 1));
#if LAVPULSE_FIVE_ZONE_UI
            layout.CompactRailInset(CompactRightInset(viewport.Width, viewport.Height));
#endif
        });

    private void OnLayoutChanged(object? sender, UiWorkspaceLayoutPlan plan)
    {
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
