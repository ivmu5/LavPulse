using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laveyana.Audio.Analysis.Rhythm;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Storage;

/// <summary>Persists analysis results for canonical media in a local library.</summary>
public sealed partial class TrackAnalysisStore(QueueLibraryStore library)
{
    private const int Version = 13;
    private readonly string _root = library.Root;
    private readonly ContentAddressedMediaStore _media = library.Media;

    public string DirectoryPath { get; } = VersionDirectory(library.Root, Version);

    private static string VersionDirectory(string root, int version) =>
        Path.Combine(root, "analysis-v" + version.ToString(CultureInfo.InvariantCulture));

    private string? PathFor(TrackFile file) => _media.GetOwnedMediaKey(file) is { } key
        ? Path.Combine(DirectoryPath, key[..64] + ".json") : null;

    private string RequirePath(TrackFile file) =>
        PathFor(file) ?? throw new ArgumentException("Track is not owned by this library.", nameof(file));

    public bool Exists(TrackFile file) => File.Exists(PathFor(file));

    public async Task<TrackAnalysisManifest?> ReadAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PathFor(file) is not { } path) return null;
        var analysis = await AtomicJsonFile.ReadAsync(path, TrackAnalysisJson.Default.TrackAnalysisManifest, token)
            .ConfigureAwait(false);
        // A syntactically valid but differently typed optional profile must
        // not make an otherwise readable core result unusable. Only enter the
        // DOM fallback on failure of the normal typed read.
        if (analysis is null)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) return null;
            var raw = await AtomicJsonFile.ReadAsync(path, TrackAnalysisJson.Default.JsonObject, token)
                .ConfigureAwait(false);
            if (raw is null) return null;
            try
            {
                if (!raw.Remove("MusicProfile")) return null;
                analysis = raw.Deserialize(TrackAnalysisJson.Default.TrackAnalysisManifest);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            { return null; }
        }
        token.ThrowIfCancellationRequested();
        if (analysis is not { TotalFrames: > 0, FramesPerPoint: > 0, Points.Length: > 0 and <= 8192 } ||
            analysis.TotalFrames > long.MaxValue / CanonicalPcmFormat.Pcm16FrameBytes ||
            (analysis.TotalFrames - 1) / analysis.FramesPerPoint + 1 != analysis.Points.LongLength ||
            !analysis.Points.All(point => ValidAmplitude(point.Peak) && ValidAmplitude(point.Low) &&
                ValidAmplitude(point.Mid) && ValidAmplitude(point.High)) ||
            analysis.Rhythm is not { } rhythm || !RhythmAnalyzer.IsValid(rhythm, analysis.TotalFrames) ||
            analysis.MusicalKey is { IsValid: false })
            return null;

        // Recover compatible features independently; never mutate the saved
        // manifest merely because an optional result is newer or damaged.
        if (analysis.MusicProfile is not { } profile) return analysis;
        var recovered = profile.RecoverValidFeatures(analysis.TotalFrames);
        return ReferenceEquals(profile, recovered) ? analysis : analysis with { MusicProfile = recovered };

        static bool ValidAmplitude(float value) => float.IsFinite(value) && value >= 0;
    }

    /// <summary>Atomically replaces a manifest. Keep its arrays unchanged until completion.
    /// The caller coordinates dependent read-modify-write operations.</summary>
    public Task WriteAsync(TrackFile file, TrackAnalysisManifest analysis, CancellationToken token) =>
        AtomicJsonFile.WriteAsync(RequirePath(file), analysis, TrackAnalysisJson.Default.TrackAnalysisManifest, token);

    /// <summary>Update only the PCM association after reusing an existing
    /// analysis. Unknown JSON and newer feature revisions remain on disk.
    /// The caller serializes competing writes and owns the PCM file.</summary>
    public async Task<bool> TryRebindPcmReferenceAsync(TrackFile file, long expectedFrames, string pcmFile,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = RequirePath(file);
        if (expectedFrames <= 0 || expectedFrames > long.MaxValue / CanonicalPcmFormat.Pcm16FrameBytes)
            throw new ArgumentOutOfRangeException(nameof(expectedFrames));
        if (!PcmFileStore.IsOwnedName(pcmFile)) throw new ArgumentException("PCM name is not owned.", nameof(pcmFile));

        var raw = await AtomicJsonFile.ReadAsync(path, TrackAnalysisJson.Default.JsonObject, token).ConfigureAwait(false);
        if (raw is null) return false;
        try
        {
            if (raw["TotalFrames"] is not JsonValue value || !value.TryGetValue<long>(out long frames) ||
                frames != expectedFrames || raw["Points"] is not JsonArray || raw["Rhythm"] is not JsonObject)
                return false;
            raw["PcmFile"] = pcmFile;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        await AtomicJsonFile.WriteAsync(path, raw, TrackAnalysisJson.Default.JsonObject, token).ConfigureAwait(false);
        return true;
    }

    public void Delete(TrackFile file)
    {
        try { File.Delete(RequirePath(file)); }
        catch (DirectoryNotFoundException) { }
    }

    /// <summary>Removes the versions superseded by analysis-v13 during library startup.</summary>
    public void DeleteObsoleteVersions(CancellationToken token)
    {
        for (int version = 1; version < Version; version++)
        {
            token.ThrowIfCancellationRequested();
            try { Directory.Delete(VersionDirectory(_root, version), recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
