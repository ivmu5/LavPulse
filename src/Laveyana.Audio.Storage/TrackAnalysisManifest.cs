using System.Text.Json.Serialization;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>The persisted analysis-v13 result in canonical PCM frame coordinates.</summary>
public sealed record TrackAnalysisManifest(long TotalFrames, int FramesPerPoint, WaveformPoint[] Points,
    TrackAudioInfo? AudioInfo, string? PcmFile)
{
    public TrackBeatGrid? Rhythm { get; init; }
    public TrackMusicalKey? MusicalKey { get; init; }
    public TrackMusicProfile? MusicProfile { get; init; }
    public TrackAnalysisRun? LastAnalysis { get; init; }
}

internal sealed record StoredPcmReference(string? PcmFile);
internal sealed record StoredAnalysisRunReference(TrackAnalysisRun? LastAnalysis);

[JsonSerializable(typeof(TrackAnalysisManifest))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
[JsonSerializable(typeof(StoredPcmReference))]
[JsonSerializable(typeof(StoredAnalysisRunReference))]
internal sealed partial class TrackAnalysisJson : JsonSerializerContext;
