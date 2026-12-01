using System.Text;
using System.Text.Json;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    internal async Task<TrackStorageReport> ReadStorageReportAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Only owned imports authorize looking at associated files.
        if (DisplayMetadataPath(file) is not { } metadata)
            return new(file.LocalPath is { } external ? FileSize(external) : file.SizeBytes, 0, 0, 0, [], 0);
        long? audio = FileSize(file.LocalPath!);
        long analysis = 0, pcm = 0;
        bool partial = audio is null;
        var parts = new List<TrackStoragePart>();
        TrackAnalysisRun? last = null;
        try
        {
            await using var stream = new FileStream(AnalysisPath(file), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 16384, FileOptions.Asynchronous);
            analysis = stream.Length;
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            long accounted = 0;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                long bytes = Encoding.UTF8.GetByteCount(property.Value.GetRawText());
                accounted += bytes;
                string name = property.Name switch
                {
                    "Points" => "Волновая форма",
                    "Rhythm" => "Ритм / BPM / BeatGrid",
                    "MusicalKey" => "Тональность",
                    "MusicProfile" => "Музыкальный профиль",
                    "AudioInfo" => "Параметры аудио",
                    "LastAnalysis" => "Измерения анализа",
                    _ => property.Name
                };
                parts.Add(new(name, bytes));
                if (property.Name == "LastAnalysis" && property.Value.ValueKind == JsonValueKind.Object)
                    last = property.Value.Deserialize(TrackStoreJson.Default.TrackAnalysisRun);
                if (property.Name == "PcmFile" && property.Value.ValueKind == JsonValueKind.String &&
                    PcmPath(property.Value.GetString()) is { } path) pcm = FileSize(path) ?? 0;
            }
            if (accounted <= analysis) parts.Add(new("Служебная структура JSON", analysis - accounted));
            else { parts.Clear(); partial = true; }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { partial = true; parts.Clear(); }
        token.ThrowIfCancellationRequested();
        return new(audio, analysis, pcm, FileSize(metadata) ?? 0, parts.ToArray(), FileSize(CatalogPath) ?? 0, Partial: partial) { LastAnalysis = last };
    }
}
