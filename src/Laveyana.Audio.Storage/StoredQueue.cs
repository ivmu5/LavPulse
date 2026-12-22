using System.Text.Json.Serialization;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

// These records retain the original queue.json shape, including legacy queue-only manifests.
public sealed record StoredTrack(string Id, string Name);
public sealed record StoredFolder(string Id, string Name);
public sealed record StoredLibraryTrack(StoredTrack Track, StoredFolder[] Folders);
public sealed record StoredQueue(StoredTrack[] Tracks, string? Current, StoredLibraryTrack[]? Library = null);

/// <summary>Restored queue and membership media. An incomplete queue never authorizes cache pruning.</summary>
public sealed record QueueRestoreResult(TrackFile[] Tracks, TrackFile? Current,
    TrackFile[] LibraryFiles, bool CanPruneQueueCache);

[JsonSerializable(typeof(StoredQueue))]
internal sealed partial class QueueStoreJson : JsonSerializerContext;
