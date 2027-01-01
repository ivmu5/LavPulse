namespace Laveyana.Audio.Playback;

/// <summary>Immutable, advisory geometry of an already prepared intelligent automix.
/// Candidates are eligible alternatives, not separately scheduled transitions.</summary>
public sealed class IntelligentAutoMixPreview
{
    internal IntelligentAutoMixPreview(CachedTrack outgoing, CachedTrack incoming, long selectedStartFrame,
        long endFrame, long[] candidateStartFrames)
    {
        Outgoing = outgoing;
        Incoming = incoming;
        SelectedStartFrame = selectedStartFrame;
        EndFrame = endFrame;
        CandidateStartFrames = Array.AsReadOnly(candidateStartFrames);
    }

    public CachedTrack Outgoing { get; }
    public CachedTrack Incoming { get; }
    public long SelectedStartFrame { get; }
    public long EndFrame { get; }
    /// <summary>Sorted outgoing PCM positions, including the selected start.</summary>
    public IReadOnlyList<long> CandidateStartFrames { get; }
}
