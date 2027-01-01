namespace Laveyana.Audio.Playback;

/// <summary>Control-path timing for a silent, explicitly prepared queue successor.</summary>
internal static class ManualDeckTiming
{
    internal static long InitialCue(CachedTrack track)
    {
        var grid = track.EffectiveRhythm;
        return grid is { HasBeatGrid: true } && grid.BeatFrames[0] < track.Waveform.TotalFrames
            ? Math.Max(0, grid.BeatFrames[0]) : 0;
    }

    internal static double MatchRate(CachedTrack outgoing, long position, double outgoingRate,
        CachedTrack incoming, long cue)
    {
        double source = TempoForMatching(outgoing, position), target = TempoForMatching(incoming, cue);
        if (source <= 0 || target <= 0) return 1;
        double ratio = source * outgoingRate / target;
        if (ratio > 1.5) ratio /= 2;
        else if (ratio < .67) ratio *= 2;
        // Never silently claim a match outside the supported stretch range.
        return ratio is >= .8 and <= 1.2 ? ratio : 1;
    }

    internal static long NextStart(CachedTrack track, long position, double rate)
    {
        var grid = track.EffectiveRhythm;
        if (grid is not { HasBeatGrid: true } || LocalBpm(track, position) <= 0) return position;
        int index = Array.BinarySearch(grid.BeatFrames, position);
        if (index < 0) index = ~index;
        if (index >= grid.BeatFrames.Length) return position;
        long beat = grid.BeatFrames[index];
        return beat >= position && beat < track.Waveform.TotalFrames &&
            beat - position <= rate * PlaybackFormat.SampleRate * 1.5 ? beat : position;
    }

    private static double TempoForMatching(CachedTrack track, long position)
    {
        double local = LocalBpm(track, position);
        if (local > 0) return local;
        return track.EffectiveRhythm is { HasBeatGrid: true } grid && double.IsFinite(grid.Bpm) &&
            grid.Bpm is >= 40 and <= 240 ? grid.Bpm : 0;
    }

    private static double LocalBpm(CachedTrack track, long position)
    {
        if (track.EffectiveRhythm is not { HasBeatGrid: true } grid) return 0;
        double bpm = grid.BpmAt(position);
        return double.IsFinite(bpm) && bpm is >= 40 and <= 240 ? bpm : 0;
    }
}
