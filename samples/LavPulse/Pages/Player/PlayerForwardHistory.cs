#if !LAVPULSE_OWNED_WORKSPACE
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse;

internal enum PlayerRouteKind { Library, Settings, Equalizer, QueueEditor, PaletteEditor, ImportFolder }

/// <summary>Identifies a reopenable screen without capturing a page, view or callback.</summary>
internal readonly record struct PlayerRoute
{
    internal PlayerRouteKind Kind { get; }
    internal TrackFolderSource? Folder { get; }

    internal PlayerRoute(PlayerRouteKind kind)
    {
        if (!Enum.IsDefined(kind) || kind == PlayerRouteKind.ImportFolder)
            throw new ArgumentOutOfRangeException(nameof(kind));
        Kind = kind;
    }

    private PlayerRoute(TrackFolderSource folder)
    {
        Kind = PlayerRouteKind.ImportFolder;
        Folder = folder ?? throw new ArgumentNullException(nameof(folder));
    }

    internal static PlayerRoute Import(TrackFolderSource folder) => new(folder);
}

/// <summary>Owner-thread forward history used until the visual presenter is migrated to UiNavigationScope.</summary>
internal sealed class PlayerForwardHistory
{
    private readonly List<PlayerRoute> _routes = [];
    private Attempt? _pending;
    private const int Capacity = 50;

    internal int Count => _routes.Count;
    internal bool IsReopening => _pending is not null;
    internal PlayerRoute? Peek() => _routes.Count == 0 ? null : _routes[^1];

    internal void Clear()
    {
        _pending = null;
        _routes.Clear();
    }

    internal void Push(PlayerRoute route)
    {
        // A newly closed screen invalidates any earlier asynchronous reopen.
        _pending = null;
        if (_routes.Count != 0 && _routes[^1] == route) return;
        if (_routes.Count == Capacity) _routes.RemoveAt(0);
        _routes.Add(route);
    }

    internal Attempt? Begin()
    {
        if (_pending is not null || _routes.Count == 0) return null;
        return _pending = new Attempt(_routes[^1]);
    }

    internal void Complete(Attempt attempt, bool opened)
    {
        if (!ReferenceEquals(_pending, attempt)) return;
        _pending = null;
        if (opened) _routes.RemoveAt(_routes.Count - 1);
    }

    internal sealed class Attempt(PlayerRoute route)
    {
        internal PlayerRoute Route { get; } = route;
    }
}
#endif
