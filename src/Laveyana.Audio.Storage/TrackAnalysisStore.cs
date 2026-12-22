using System.Globalization;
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
        if (analysis is not { TotalFrames: > 0, FramesPerPoint: > 0, Points.Length: > 0 and <= 8192 } ||
            analysis.TotalFrames > long.MaxValue / CanonicalPcmFormat.Pcm16FrameBytes ||
            (analysis.TotalFrames - 1) / analysis.FramesPerPoint + 1 != analysis.Points.LongLength ||
            !analysis.Points.All(point => ValidAmplitude(point.Peak) && ValidAmplitude(point.Low) &&
                ValidAmplitude(point.Mid) && ValidAmplitude(point.High)) ||
            analysis.Rhythm is not { } rhythm || !RhythmAnalyzer.IsValid(rhythm, analysis.TotalFrames) ||
            analysis.MusicalKey is { IsValid: false })
            return null;

        // A bad optional profile leaves the saved rhythm and PCM reference usable.
        return analysis.MusicProfile is { } profile && !profile.IsValid(analysis.TotalFrames)
            ? analysis with { MusicProfile = null } : analysis;

        static bool ValidAmplitude(float value) => float.IsFinite(value) && value >= 0;
    }

    /// <summary>Atomically replaces a manifest. Keep its arrays unchanged until completion.
    /// The caller coordinates dependent read-modify-write operations.</summary>
    public Task WriteAsync(TrackFile file, TrackAnalysisManifest analysis, CancellationToken token) =>
        AtomicJsonFile.WriteAsync(RequirePath(file), analysis, TrackAnalysisJson.Default.TrackAnalysisManifest, token);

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
