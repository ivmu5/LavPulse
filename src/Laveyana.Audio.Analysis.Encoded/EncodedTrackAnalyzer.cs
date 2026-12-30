using Laveyana.Audio.Metadata;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Encoded;

/// <summary>Analyzes encoded audio without a playback session or a persisted PCM cache.
/// The staging directory is used only when a source must be copied to a seekable file.</summary>
public sealed partial class EncodedTrackAnalyzer(string stagingDirectory)
{
    private readonly Func<Stream, CancellationToken, IMp3SampleDecoder?>? _openPlatformDecoder;

    internal EncodedTrackAnalyzer(string stagingDirectory, Func<Stream, CancellationToken, IMp3SampleDecoder?> openPlatformDecoder)
        : this(stagingDirectory) => _openPlatformDecoder = openPlatformDecoder;

    /// <summary>Reads the display tags independently of PCM decoding and waveform analysis.</summary>
    public Task<TrackMetadata> ReadMetadataAsync(TrackFile file, CancellationToken token) =>
        ReadMetadataAsync(file, token, null);

    // Optional host admission applies only to synchronous tag parsing, not
    // opening a provider stream or copying it asynchronously to a local file.
    internal Task<TrackMetadata> ReadMetadataAsync(TrackFile file, CancellationToken token,
        Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        TrackMetadata metadata;
        if (file.OpenCopySource is { } open)
        {
            await using var source = await open().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            metadata = await ParseTagsAsync(file, source, token, acquireCompute).ConfigureAwait(false);
        }
        else
        {
            Directory.CreateDirectory(stagingDirectory);
            string path = Path.Combine(stagingDirectory, $"lavpulse-tags-{Guid.NewGuid():N}{TrackFile.StorageExtension(file.Name)}");
            await using var source = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await file.CopyToAsync(source, token).ConfigureAwait(false);
            source.Position = 0;
            metadata = await ParseTagsAsync(file, source, token, acquireCompute).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return metadata;
    }, token);

    private static async ValueTask<TrackMetadata> ParseTagsAsync(TrackFile file, Stream source,
        CancellationToken token, Func<CancellationToken, ValueTask<IDisposable>>? acquireCompute)
    {
        using var lease = acquireCompute is null ? null : await acquireCompute(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return ReadTags(file, source);
    }


    /// <summary>Analyzes portable MP3, WAV or Ogg/Vorbis files using the managed decoders.
    /// Source streams opened by the selection are disposed after use; no PCM file is created.
    /// The caller must own the additional compute budget when parallelKey is true.</summary>
    public async Task<(TrackWaveform Waveform, TrackAudioInfo? Info)> AnalyzeAsync(
        TrackFile file, CancellationToken token = default, bool parallelKey = false)
    {
        ValidateFile(file, token);
        var result = await WithSourceAsync(file, source =>
            Scan(source, Path.GetExtension(file.Name), token, null, parallelKey), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return result;
    }

    // Already-imported local media retains the previous direct path contract.
    internal Task<(TrackWaveform Waveform, TrackAudioInfo? Info)> AnalyzePathAsync(
        string path, CancellationToken token, TrackRhythmTrace? trace = null, bool parallelKey = false) =>
        Task.Run(() =>
        {
            using var source = File.OpenRead(path);
            return Scan(source, Path.GetExtension(path), token, trace, parallelKey);
        }, token);

    // Transfer the newly created PCM file only after all source cleanup and
    // cancellation checks succeed. The caller owns it after successful return.
    internal async Task<(TrackWaveform Waveform, TrackAudioInfo? Info, TrackMetadata Metadata)> PrepareAsync(
        TrackFile file, string pcmPath, TrackMetadata? metadata,
        (TrackWaveform Waveform, TrackAudioInfo? Info)? analysis,
        CancellationToken token, bool parallelKey = false)
    {
        ValidateFile(file, token);
        var output = new PcmOutput(pcmPath);
        try
        {
            var result = await WithSourceAsync(file, source =>
            {
                var decoded = DecodeWaveform(source, Path.GetExtension(file.Name), output,
                    analysis?.Waveform, token, parallelKey: parallelKey);
                var tags = metadata;
                if (tags is null)
                {
                    source.Position = 0;
                    tags = ReadTags(file, source);
                }

                var info = TrackFile.IsMp3(file.Name)
                    ? analysis?.Info ?? AudioMetadataReader.ReadMp3AudioInfo(source, token)
                    : decoded.Info ?? analysis?.Info;
                return (decoded.Waveform, info, tags);
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch
        {
            output.TryDiscard();
            throw;
        }
    }

    private (TrackWaveform Waveform, TrackAudioInfo? Info) Scan(Stream source, string extension,
        CancellationToken token, TrackRhythmTrace? trace, bool parallelKey)
    {
        token.ThrowIfCancellationRequested();
        var decoded = DecodeWaveform(source, extension, null, null, token, trace, parallelKey);
        var info = string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
            ? AudioMetadataReader.ReadMp3AudioInfo(source, token) : decoded.Info;
        token.ThrowIfCancellationRequested();
        return (decoded.Waveform, info);
    }

    private static void ValidateFile(TrackFile file, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!TrackFile.IsSupportedAudio(file.Name))
            throw new InvalidDataException("Формат файла не поддерживается на этой платформе.");
        token.ThrowIfCancellationRequested();
    }

    private Task<T> WithSourceAsync<T>(TrackFile file, Func<Stream, T> analyze, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            await using var direct = file.OpenCopySource is { } open ? await open().ConfigureAwait(false) : null;
            token.ThrowIfCancellationRequested();
            if (direct is not null && CanAnalyzeInPlace(direct) &&
                (direct is FileStream || TrackFile.IsMp3(file.Name) ||
                 Path.GetExtension(file.Name).ToLowerInvariant() is ".wav" or ".ogg" or ".oga"))
            {
                return analyze(direct);
            }

            Directory.CreateDirectory(stagingDirectory);
            string prefix = Path.Combine(stagingDirectory, $"lavpulse-{Guid.NewGuid():N}");
            await using var copy = new FileStream(prefix + TrackFile.StorageExtension(file.Name),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            if (direct is not null) await direct.CopyToAsync(copy, token).ConfigureAwait(false);
            else await file.CopyToAsync(copy, token).ConfigureAwait(false);
            copy.Position = 0;
            token.ThrowIfCancellationRequested();
            return analyze(copy);
        }, token);

    private static TrackMetadata ReadTags(TrackFile file, Stream source) =>
        AudioMetadataReader.ReadDisplayTags(source, file.Name);
}
