using System.Text;
using System.Text.Json;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Byte accounting and selected fields for a report of the stored result.</summary>
public sealed record TrackAnalysisStorageDetails(long ManifestBytes, string? PcmFile,
    (string Name, long Bytes)[] Parts, long StructureBytes, bool Partial,
    long? TotalFrames = null, int? WaveformPoints = null, double? Bpm = null, double? RhythmConfidence = null,
    int? BeatCount = null, int? TempoSections = null, TrackMusicalKey? MusicalKey = null,
    TrackAudioInfo? AudioInfo = null, TrackAnalysisRun? LastAnalysis = null);

public sealed partial class TrackAnalysisStore
{
    /// <summary>Reads the PCM basename and the byte length from the same file version, skipping waveform data.</summary>
    public async Task<(long ManifestBytes, string? PcmFile)> ReadPcmReferenceAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PathFor(file) is not { } path) return default;
        long bytes = 0;
        try
        {
            await using var stream = AtomicJsonFile.OpenRead(path);
            bytes = stream.Length;
            var reference = await JsonSerializer.DeserializeAsync(stream, TrackAnalysisJson.Default.StoredPcmReference, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return (bytes, reference?.PcmFile);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            token.ThrowIfCancellationRequested();
            return (bytes, null);
        }
    }

    public async Task<TrackAnalysisRun?> ReadLastRunAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return PathFor(file) is { } path
            ? (await AtomicJsonFile.ReadAsync(path, TrackAnalysisJson.Default.StoredAnalysisRunReference, token)
                .ConfigureAwait(false))?.LastAnalysis
            : null;
    }

    public async Task<TrackAnalysisStorageDetails> ReadStorageDetailsAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PathFor(file) is not { } path) return new(0, null, [], 0, false);
        long bytes = 0, accounted = 0;
        var parts = new List<(string, long)>();
        string? pcm = null;
        long? totalFrames = null;
        int? points = null, beats = null, sections = null;
        double? bpm = null, confidence = null;
        TrackMusicalKey? key = null;
        TrackAudioInfo? audioInfo = null;
        TrackAnalysisRun? last = null;
        bool partial = false;
        try
        {
            await using var stream = AtomicJsonFile.OpenRead(path);
            bytes = stream.Length;
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                long valueBytes = Encoding.UTF8.GetByteCount(property.Value.GetRawText());
                accounted += valueBytes;
                parts.Add((property.Name, valueBytes));
                switch (property.Name)
                {
                    case "TotalFrames" when property.Value.ValueKind == JsonValueKind.Number &&
                        property.Value.TryGetInt64(out long frames) && frames > 0:
                        totalFrames = frames;
                        break;
                    case "Points" when property.Value.ValueKind == JsonValueKind.Array:
                        points = property.Value.GetArrayLength();
                        break;
                    case "Rhythm" when property.Value.ValueKind == JsonValueKind.Object:
                        bpm = Number(property.Value, "Bpm");
                        confidence = Number(property.Value, "Confidence");
                        beats = Count(property.Value, "BeatFrames");
                        sections = Count(property.Value, "Sections");
                        break;
                    case "MusicalKey" when property.Value.ValueKind == JsonValueKind.Object:
                        key = property.Value.Deserialize(TrackAnalysisJson.Default.TrackMusicalKey);
                        break;
                    case "AudioInfo" when property.Value.ValueKind == JsonValueKind.Object:
                        audioInfo = property.Value.Deserialize(TrackAnalysisJson.Default.TrackAudioInfo);
                        break;
                    case "LastAnalysis" when property.Value.ValueKind == JsonValueKind.Object:
                        last = property.Value.Deserialize(TrackAnalysisJson.Default.TrackAnalysisRun);
                        break;
                    case "PcmFile" when property.Value.ValueKind == JsonValueKind.String:
                        pcm = property.Value.GetString();
                        break;
                }
            }
            partial = accounted > bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { partial = true; }
        token.ThrowIfCancellationRequested();
        return new(bytes, pcm, partial ? [] : parts.ToArray(), partial ? 0 : bytes - accounted, partial,
            totalFrames, points, bpm, confidence, beats, sections, key, audioInfo, last);

        static double? Number(JsonElement element, string name) => element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double result) && double.IsFinite(result) ? result : null;
        static int? Count(JsonElement element, string name) => element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : null;
    }
}
