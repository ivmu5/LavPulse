using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    internal async Task<TrackStorageReport> ReadStorageReportAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_media.GetOwnedMediaKey(file) is null)
            return new(file.LocalPath is { } external ? FileSize(external) : file.SizeBytes, 0, 0, 0, [], 0);
        long? audio = FileSize(file.LocalPath!);
        var details = await _analysisStore.ReadStorageDetailsAsync(file, token).ConfigureAwait(false);
        long pcm = PcmPath(details.PcmFile) is { } path ? FileSize(path) ?? 0 : 0;
        var parts = details.Parts.Select(part => new TrackStoragePart(AnalysisPartLabel(part.Name), part.Bytes)).ToList();
        if (!details.Partial && details.ManifestBytes > 0) parts.Add(new("Служебная структура JSON", details.StructureBytes));
        return new(audio, details.ManifestBytes, pcm, _catalogStore.GetDisplayMetadataSize(file) ?? 0, parts.ToArray(),
            _catalogStore.GetCatalogSize() ?? 0, Partial: audio is null || details.Partial)
        {
            LastAnalysis = details.LastAnalysis,
            DurationSeconds = details.TotalFrames is { } frames ? frames / (double)PlaybackFormat.SampleRate : null,
            Bpm = details.Bpm,
            RhythmConfidence = details.RhythmConfidence,
            BeatCount = details.BeatCount,
            TempoSections = details.TempoSections,
            WaveformPoints = details.WaveformPoints,
            MusicalKey = details.MusicalKey,
            AudioInfo = details.AudioInfo
        };
    }

    private static string AnalysisPartLabel(string name) => name switch
    {
        "Points" => "Волновая форма",
        "Rhythm" => "Ритм / BPM / BeatGrid",
        "MusicalKey" => "Тональность",
        "MusicProfile" => "Музыкальный профиль",
        "AudioInfo" => "Параметры аудио",
        "LastAnalysis" => "Измерения анализа",
        _ => name
    };
}
