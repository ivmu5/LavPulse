using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class LocalTrackStore
{
    internal async Task ClearDerivedAsync(TrackFile file,bool removeOriginal,CancellationToken token)
    {
        if(file.LocalPath is not { } media || _media.GetOwnedMediaKey(file) is null)
            throw new ArgumentException("Файл не принадлежит хранилищу LavPulse.",nameof(file));
        await _analysisWrites.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var reference = await _analysisStore.ReadPcmReferenceAsync(file, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Delete only managed PCM. A malformed manifest never authorizes arbitrary paths.
            _pcmStore.DeleteReference(reference.PcmFile);
            _analysisStore.Delete(file);
            _analyzed.TryRemove(media,out _);
            _pcmStore.ClaimRestored(file);
            if(removeOriginal) await _catalogStore.DeleteTrackAsync(file, token).ConfigureAwait(false);
        }
        finally { _analysisWrites.Release(); }
        NotifyStorageChanged(media);
    }

    public bool HasAnalysis(TrackFile file) =>
        file.LocalPath is { } path && _analyzed.ContainsKey(path);

    // List badges only need the stored rhythm and baseline, not a derived
    // profile refresh or a PCM reservation. The manifest read is asynchronous.
    internal Task<TrackAnalysisManifest?> ReadMixRhythmManifestAsync(TrackFile file, CancellationToken token) =>
        _analysisStore.ReadAsync(file, token);

    public async Task<TrackAnalysisManifest?> ReadAnalysisAsync(TrackFile file, CancellationToken token)
    {
        var analysis = await _analysisStore.ReadAsync(file, token).ConfigureAwait(false);
        if (analysis is not null)
        {
            // Derive once on the asynchronous cache-read path, not every
            // time a caller requests the waveform. Preserve the original PCM.
            if (analysis.MusicProfile is not { HasCurrentDerived: true })
                analysis = analysis with { MusicProfile = TrackMusicProfileAnalyzer.Derive(
                    analysis.ToWaveform(), analysis.MusicProfile, token) };
            _analyzed[file.LocalPath!] = 0;
            return analysis;
        }

        if (file.LocalPath is { } path) _analyzed.TryRemove(path, out _);
        return null;
    }

    // Resolve the owned path before probing disk so restoration can reserve
    // that exact path against the asynchronous eviction queue.
    internal string? PcmCandidate(TrackAnalysisManifest analysis) =>
        _pcmStore.Candidate(analysis.PcmFile, analysis.TotalFrames);

    public string? FindPcm(TrackAnalysisManifest analysis) =>
        _pcmStore.Find(analysis.PcmFile, analysis.TotalFrames);

    /// <summary>Measures the saved MP3, analysis manifest and any associated PCM on disk.</summary>
    public async ValueTask<long?> ReadTrackStorageSizeAsync(TrackFile file, CancellationToken token) =>
        (await ReadTrackStorageSummaryAsync(file, token).ConfigureAwait(false)).Total;

    internal async ValueTask<(long? Audio, long? Total)> ReadTrackStorageSummaryAsync(TrackFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file.LocalPath is not { } media) return (file.SizeBytes, null);
        if (FileSize(media) is not { } audio) return (null, null);
        long total = audio;
        try
        {
            var reference = await _analysisStore.ReadPcmReferenceAsync(file, token).ConfigureAwait(false);
            total += reference.ManifestBytes;
            total += _pcmStore.GetReferenceSize(reference.PcmFile) ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (audio, null); }
        total += _catalogStore.GetDisplayMetadataSize(file) ?? 0;
        return (audio, total);
    }

    private static long? FileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void EvictPcm(TrackFile file, CachedTrack track) => EvictPcm(file, track.Path);

    internal void EvictPcm(TrackFile file, string pcm)
    {
        _pcmStore.Evict(pcm);
        NotifyStorageChanged(file.LocalPath!);
    }

    // Called after a prepared entry takes responsibility for the persisted PCM.
    internal void ClaimRestoredPcm(TrackFile file) => _pcmStore.ClaimRestored(file);

    // Called under the player's cache gate. The owner registers the returned
    // PCM paths for eviction; restoration pins or awaits the matching path.
    internal List<(TrackFile File, string Pcm)> TakeUnclaimedPcm(IReadOnlyCollection<TrackFile> retained) =>
        _pcmStore.TakeUnclaimed(retained);

    public async Task SaveAnalysisAsync(TrackFile file, TrackWaveform waveform, TrackAudioInfo? info,
        string? pcm, CancellationToken token, bool replaceAnalysis = false, TrackAnalysisRun? run = null, bool reuseAnalysis = false)
    {
        token.ThrowIfCancellationRequested();
        if (pcm is not null) pcm = _pcmStore.RequireOwnedPath(pcm);
        if (pcm is null && !replaceAnalysis && HasAnalysis(file)) return;
        var rhythm = waveform.Rhythm ?? TrackRhythmAnalyzer.Analyze(waveform, token);
        var profile = TrackMusicProfileAnalyzer.Derive(waveform with { Rhythm = rhythm }, waveform.MusicProfile, token);
        await _analysisWrites.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // A background scan cannot replace a prepared cache. An explicit scan may refresh
            // the waveform while retaining compatible PCM that is still used for playback.
            if (pcm is null && HasAnalysis(file))
            {
                if (!replaceAnalysis) return;
                if (await ReadAnalysisAsync(file, token).ConfigureAwait(false) is { } previous &&
                    previous.TotalFrames == waveform.TotalFrames)
                    pcm = FindPcm(previous);
            }
            // Decoding PCM again is not a request to replace the saved
            // analysis, especially if this binary cannot read newer features.
            // Rebind only the reference under the existing write gate.
            bool rebound = reuseAnalysis && pcm is not null &&
                await _analysisStore.TryRebindPcmReferenceAsync(file, waveform.TotalFrames, Path.GetFileName(pcm), token)
                    .ConfigureAwait(false);
            if (!rebound)
            {
                var analysis = new TrackAnalysisManifest(waveform.TotalFrames, waveform.FramesPerPoint, waveform.Points.ToArray(),
                    info, Path.GetFileName(pcm))
                {
                    Rhythm = rhythm,
                    MusicalKey = waveform.MusicalKey,
                    MusicProfile = profile,
                    LastAnalysis = reuseAnalysis
                        ? await _analysisStore.ReadLastRunAsync(file, token).ConfigureAwait(false)
                        : run ?? (waveform.Timing is null ? null : TrackAnalysisRunCapture.Capture(waveform, "Analysis", false, null))
                };
                await _analysisStore.WriteAsync(file, analysis, token).ConfigureAwait(false);
            }
            _analyzed[file.LocalPath!] = 0;
        }
        finally { _analysisWrites.Release(); }
        NotifyStorageChanged(file.LocalPath!);
    }

    // Notification is advisory and occurs after committing the file.
    // A subscriber failure must not make the importer delete committed PCM.
    private void NotifyStorageChanged(string path)
    {
        if (TrackStorageChanged is not { } handlers) return;
        foreach (Action<string> handler in handlers.GetInvocationList())
        {
            try { handler(path); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

}

