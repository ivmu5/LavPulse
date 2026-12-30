using Laveyana.Audio.Analysis.Encoded;

namespace Laveyana.Audio.Playback;

/// <summary>Prepares seekable PCM and a display waveform from supported audio.</summary>
public sealed class TrackPreparation
{
    private readonly string _cacheDirectory;
    private readonly EncodedTrackAnalyzer _analyzer;

    public TrackPreparation(string cacheDirectory)
    {
        _cacheDirectory = cacheDirectory;
        _analyzer = new EncodedTrackAnalyzer(cacheDirectory);
    }

    internal TrackPreparation(string cacheDirectory, Func<Stream, CancellationToken, IMp3SampleDecoder?> openPlatformDecoder)
    {
        _cacheDirectory = cacheDirectory;
        _analyzer = new EncodedTrackAnalyzer(cacheDirectory, openPlatformDecoder);
    }

    /// <summary>Reads the display tags independently of PCM decoding and waveform analysis.</summary>
    public Task<TrackMetadata> ReadMetadataAsync(TrackFile file, CancellationToken token) =>
        _analyzer.ReadMetadataAsync(file, token);

    internal Task<TrackMetadata> ReadMetadataAsync(TrackFile file, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute) =>
        _analyzer.ReadMetadataAsync(file, token, acquireCompute);

    /// <summary>Imports one track and removes temporary files if decoding fails or is cancelled.</summary>
    public Task<CachedTrack> ImportAsync(TrackFile file, CancellationToken token) =>
        ImportAsync(file, null, token);

    /// <summary>Reuses tags already fetched for the queue and decodes directly from seekable MP3 streams.</summary>
    public Task<CachedTrack> ImportAsync(TrackFile file, TrackMetadata? metadata, CancellationToken token) =>
        ImportAsync(file, metadata, null, token);

    internal async Task<CachedTrack> ImportAsync(TrackFile file, TrackMetadata? metadata,
        (TrackWaveform Waveform, TrackAudioInfo? Info)? analysis, CancellationToken token, bool parallelKey = false)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!TrackFile.IsSupportedAudio(file.Name))
            throw new InvalidDataException("Формат файла не поддерживается на этой платформе.");
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_cacheDirectory);
        string pcmPath = Path.Combine(_cacheDirectory, $"lavpulse-{Guid.NewGuid():N}.pcm");

        // The encoded analyzer owns partial output until success. Only then
        // does Playback assume responsibility for the new cache file.
        var prepared = await _analyzer.PrepareAsync(file, pcmPath, metadata, analysis, token, parallelKey)
            .ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            return new CachedTrack(file.Name, pcmPath, prepared.Waveform, prepared.Metadata, prepared.Info);
        }
        catch
        {
            CachedTrack.DeleteCacheFile(pcmPath);
            throw;
        }
    }

    /// <summary>Scans a locally imported track without producing a PCM file.</summary>
    internal Task<(TrackWaveform Waveform, TrackAudioInfo? Info)> AnalyzeAsync(string path, CancellationToken token, bool parallelKey = false) =>
        _analyzer.AnalyzePathAsync(path, token, parallelKey: parallelKey);

    /// <summary>Reanalyzes an explicitly reported track with full diagnostic trace,
    /// without creating PCM files, changing cached analysis or altering playback.</summary>
    internal async Task<TrackDiagnosticSnapshot> AnalyzeDiagnosticAsync(string path, CancellationToken token)
    {
        var trace = new TrackRhythmTrace();
        var decoded = await _analyzer.AnalyzePathAsync(path, token, trace).ConfigureAwait(false);
        return new TrackDiagnosticSnapshot(decoded.Waveform, decoded.Info, trace);
    }
}
