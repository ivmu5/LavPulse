namespace Laveyana.Audio.Playback;

/// <summary>Logical file lengths, not allocated filesystem blocks or memory usage.
/// Analysis sections are a partition of the manifest, not additional files.</summary>
public sealed record TrackStoragePart(string Name, long Bytes);
public sealed record TrackStorageReport(long? AudioBytes, long AnalysisBytes, long PcmBytes, long MetadataBytes,
    TrackStoragePart[] AnalysisParts, long SharedCatalogBytes, long SharedReportsBytes = 0, bool Partial = false)
{
    public TrackAnalysisRun? LastAnalysis { get; init; }
    public long DataBytes => AnalysisBytes + PcmBytes + MetadataBytes;
    public long? TotalBytes => AudioBytes is { } audio ? audio + DataBytes : null;
}
public sealed record TrackEditorDetails(ReadOnlyMemory<byte> Artwork, TrackStorageReport Storage, TrackAnalysisRun? LastAnalysis = null);
