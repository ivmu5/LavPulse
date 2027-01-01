namespace Laveyana.Audio.Playback;

/// <summary>Whether a track has a rhythm region the beat-aware planner may use.
/// This is not a prediction of compatibility with any other track or a transition boundary.</summary>
public static class MixRhythmEvidence
{
    /// <summary>Evaluates canonical machine or explicitly accepted rhythm using the planner's evidence gates.</summary>
    public static bool HasSupportedRegion(TrackBeatGrid? grid, long totalFrames, bool accepted = false)
    {
        return grid is not null && CachedTrack.CanUseRhythm(grid, totalFrames) &&
            HasSupportedRegionOnValidatedGrid(grid, accepted);
    }

    internal static bool HasSupportedRegionOnValidatedGrid(TrackBeatGrid grid, bool accepted)
    {
        if (grid.BeatFrames.Length < 4) return false;
        if (grid.Sections.Length == 0) return TrySupportedTempo(grid, accepted, 0, 3, out _);
        foreach (var section in grid.Sections)
        {
            int first = LowerBound(grid.BeatFrames, section.StartFrame);
            int last = LowerBound(grid.BeatFrames, section.EndFrame);
            if (last - first >= 4 && TrySupportedTempo(grid, accepted, first, first + 3, out _))
                return true;
        }
        return false;
    }

    internal static bool TrySupportedTempo(TrackBeatGrid grid, bool accepted, int first, int last,
        out double bpm)
    {
        bpm = 0;
        if (last - first < 3) return false;
        long start = grid.BeatFrames[first], end = grid.BeatFrames[last];
        if (grid.Sections.Length == 0)
        {
            if (grid.Confidence < .50f) return false;
        }
        else
        {
            // Require one supported region, not clipped inherited fragments
            // or estimates spanning an unmetered gap.
            var section = SectionAt(grid.Sections, start);
            if (section is null || end >= section.EndFrame || section.MatchedBeats < 3 ||
                section.Confidence < (accepted ? .35f : .45f) ||
                LowerBound(grid.BeatFrames, section.EndFrame) -
                    LowerBound(grid.BeatFrames, section.StartFrame) < 4)
                return false;
        }
        bpm = grid.BpmAt(start + (end - start) / 2);
        return double.IsFinite(bpm) && bpm is >= 40 and <= 240;
    }

    private static TrackTempoSection? SectionAt(TrackTempoSection[] sections, long frame)
    {
        int lo = 0, hi = sections.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (sections[mid].EndFrame <= frame) lo = mid + 1;
            else hi = mid;
        }
        return lo < sections.Length && sections[lo].StartFrame <= frame ? sections[lo] : null;
    }

    private static int LowerBound(long[] frames, long value)
    {
        int lo = 0, hi = frames.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (frames[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
