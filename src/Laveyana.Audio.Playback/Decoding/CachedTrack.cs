using Laveyana.Audio.Analysis.Rhythm;

namespace Laveyana.Audio.Playback;

/// <summary>Owns a seekable PCM file and the waveform generated from it.</summary>
public sealed class CachedTrack
{
    /// <summary>Creates the cache entry after the complete PCM data has been written.</summary>
    internal CachedTrack(string name, string path, TrackWaveform waveform, TrackMetadata? tags = null, TrackAudioInfo? audioInfo = null)
    {
        Name = name;
        Path = path;
        Waveform = waveform;
        _machineHasMixRhythm = MixRhythmEvidence.HasSupportedRegion(waveform.Rhythm, waveform.TotalFrames);
        _display = new(tags?.Title ?? System.IO.Path.GetFileNameWithoutExtension(name), tags?.Artist);
        Album = tags?.Album;
        Artwork = tags?.Artwork ?? ReadOnlyMemory<byte>.Empty;
        AudioInfo = audioInfo;
    }

    public string Name { get; }
    private TrackDisplayMetadata _display;
    public string Title => Volatile.Read(ref _display).Title;
    public string? Artist => Volatile.Read(ref _display).Artist;
    internal void SetDisplayMetadata(TrackDisplayMetadata value) => Volatile.Write(ref _display, value);
    public string? Album { get; }
    public ReadOnlyMemory<byte> Artwork { get; }
    public TrackAudioInfo? AudioInfo { get; }
    internal string Path { get; }
    public TrackWaveform Waveform { get; }
    private readonly bool _machineHasMixRhythm;
    private sealed record AcceptedRhythmState(TrackBeatGrid Grid, bool HasMixRhythm);
    private AcceptedRhythmState? _acceptedRhythm;

    /// <summary>True when the effective rhythm contains a sufficiently supported region for beat-aware mixing.</summary>
    public bool HasMixRhythm => Volatile.Read(ref _acceptedRhythm)?.HasMixRhythm ?? _machineHasMixRhythm;

    /// <summary>
    /// Explicitly accepted rhythm snapshot, independent of the machine analysis.
    /// Treat the returned grid and its arrays as read-only, like Waveform.
    /// </summary>
    public TrackBeatGrid? AcceptedRhythm => Volatile.Read(ref _acceptedRhythm)?.Grid;

    /// <summary>The accepted grid when present; otherwise the unmodified analysis grid.</summary>
    public TrackBeatGrid? EffectiveRhythm => AcceptedRhythm ?? Waveform.Rhythm;

    /// <summary>
    /// Checks an accepted-grid candidate against the canonical rhythm contract
    /// and this track's PCM timeline. Does not change the active grid.
    /// </summary>
    public bool CanUseAcceptedRhythm(TrackBeatGrid grid) => CanUseRhythm(grid, Waveform.TotalFrames);

    internal static bool CanUseRhythm(TrackBeatGrid grid, long totalFrames)
    {
        if (grid is null || grid.Sections is not { Length: <= 4096 } sections) return false;
        if (RhythmAnalyzer.IsValid(grid, totalFrames)) return grid.HasBeatGrid;

        // A manual overlay can clip a previously validated rhythmic region to
        // fewer than four beats. Preserve those confirmed beats as fragments,
        // not as independently validated regions or transition anchors. Reuse
        // the canonical validator for everything except section coverage.
        if (sections.Length == 0 ||
            !RhythmAnalyzer.IsValid(grid with { Sections = [] }, totalFrames) ||
            !grid.HasBeatGrid)
            return false;

        int cursor = 0;
        long previousEnd = 0;
        foreach (var section in sections)
        {
            if (section is null || section.StartFrame < previousEnd ||
                section.StartFrame >= section.EndFrame || section.EndFrame > totalFrames ||
                !double.IsFinite(section.Bpm) || section.Bpm is < 40 or > 240 ||
                !float.IsFinite(section.Confidence) || section.Confidence is < 0 or > 1 ||
                section.OnsetCount < 0 || section.MatchedBeats < 0 ||
                section.SubdivisionFactor is < 1 or > 4)
                return false;

            previousEnd = section.EndFrame;
            if (cursor < grid.BeatFrames.Length && grid.BeatFrames[cursor] < section.StartFrame)
                return false;
            int first = cursor;
            while (cursor < grid.BeatFrames.Length && grid.BeatFrames[cursor] < section.EndFrame)
                cursor++;
            int count = cursor - first;
            if (count == 0 || section.MatchedBeats > count) return false;
        }
        return cursor == grid.BeatFrames.Length;
    }

    /// <summary>
    /// Publishes an explicitly accepted grid on the control path. A null value
    /// restores the machine grid; a malformed value leaves the old grid intact.
    /// The caller must not edit a candidate concurrently with publication.
    /// </summary>
    public bool TrySetAcceptedRhythm(TrackBeatGrid? grid)
    {
        if (grid is null)
        {
            Volatile.Write(ref _acceptedRhythm, null);
            return true;
        }

        if (!CanUseAcceptedRhythm(grid)) return false;
        // The report/editor owns the candidate arrays, so isolate them before
        // sharing the immutable-by-contract snapshot with playback/UI readers.
        var snapshot = grid with
        {
            BeatFrames = [.. grid.BeatFrames],
            TransientFrames = [.. grid.TransientFrames],
            PredictedBeatFrames = [.. grid.PredictedBeatFrames],
            BeatEstimates = [.. grid.BeatEstimates],
            Sections = [.. grid.Sections],
            Windows = [.. grid.Windows],
            OnsetDiagnostics = [.. grid.OnsetDiagnostics],
            RhythmHypotheses = grid.RhythmHypotheses.Select(x =>
                x with { CandidateFrames = [.. x.CandidateFrames] }).ToArray()
        };
        if (!CanUseAcceptedRhythm(snapshot)) return false;
        Volatile.Write(ref _acceptedRhythm, new AcceptedRhythmState(snapshot,
            MixRhythmEvidence.HasSupportedRegionOnValidatedGrid(snapshot, accepted: true)));
        return true;
    }

    public long PcmSizeBytes => Waveform.TotalFrames * PlaybackFormat.Pcm16FrameBytes;

    /// <summary>Removes this cache entry after active playback has stopped.</summary>
    public void Delete() => DeleteCacheFile(Path);

    /// <summary>Attempts to remove a temporary file that the OS may already have cleared.</summary>
    internal static void DeleteCacheFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The OS can manage app cache files independently.
        }
        catch (UnauthorizedAccessException)
        {
            // The OS can manage app cache files independently.
        }
    }

}


