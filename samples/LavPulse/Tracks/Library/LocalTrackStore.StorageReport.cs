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
        if (_media.GetOwnedMediaKey(file) is null)
            return new(file.LocalPath is { } external ? FileSize(external) : file.SizeBytes, 0, 0, 0, [], 0);
        long? audio = FileSize(file.LocalPath!);
        long analysis = 0, pcm = 0;
        bool partial = audio is null;
        var parts = new List<TrackStoragePart>();
        TrackAnalysisRun? last = null;
        TrackMusicalKey? key = null;
        TrackAudioInfo? audioInfo = null;
        double? duration = null, bpm = null, confidence = null;
        int? beats = null, sections = null, points = null;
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
                if (property.Name == "TotalFrames" && property.Value.ValueKind == JsonValueKind.Number &&
                    property.Value.TryGetInt64(out long frames) && frames > 0) duration = frames / (double)PlaybackFormat.SampleRate;
                if (property.Name == "Points" && property.Value.ValueKind == JsonValueKind.Array) points = property.Value.GetArrayLength();
                if (property.Name == "Rhythm" && property.Value.ValueKind == JsonValueKind.Object)
                {
                    bpm = Number(property.Value, "Bpm");
                    confidence = Number(property.Value, "Confidence");
                    beats = Count(property.Value, "BeatFrames");
                    sections = Count(property.Value, "Sections");
                }
                if (property.Name == "MusicalKey" && property.Value.ValueKind == JsonValueKind.Object)
                    key = property.Value.Deserialize(TrackStoreJson.Default.TrackMusicalKey);
                if (property.Name == "AudioInfo" && property.Value.ValueKind == JsonValueKind.Object)
                    audioInfo = property.Value.Deserialize(TrackStoreJson.Default.TrackAudioInfo);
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
        return new(audio, analysis, pcm, _catalogStore.GetDisplayMetadataSize(file) ?? 0, parts.ToArray(),
            _catalogStore.GetCatalogSize() ?? 0, Partial: partial) { LastAnalysis = last, DurationSeconds = duration, Bpm = bpm, RhythmConfidence = confidence,
            BeatCount = beats, TempoSections = sections, WaveformPoints = points, MusicalKey = key, AudioInfo = audioInfo };

        static double? Number(JsonElement element, string name) => element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double result) && double.IsFinite(result) ? result : null;
        static int? Count(JsonElement element, string name) => element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : null;
    }
}
