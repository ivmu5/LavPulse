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


public enum IntelligentMixAvailability { Evaluated, Disabled, Suspended, NoSuccessor, Preparing, AudioUnavailable, ManualOnly }

/// <summary>Lightweight control/presentation status; does not initiate analysis.</summary>
public readonly record struct IntelligentMixStatus(IntelligentAutoMixStartReason Reason,
    IntelligentMixAvailability Availability = IntelligentMixAvailability.Evaluated,
    double IncomingRate = 1, int OutgoingStride = 1, int IncomingStride = 1)
{
    internal static IntelligentMixStatus ManualOnly => new(default, IntelligentMixAvailability.ManualOnly);
    internal static IntelligentMixStatus Disabled => new(default, IntelligentMixAvailability.Disabled);
    internal static IntelligentMixStatus Suspended => new(default, IntelligentMixAvailability.Suspended);
    internal static IntelligentMixStatus NoSuccessor => new(default, IntelligentMixAvailability.NoSuccessor);
    internal static IntelligentMixStatus Preparing => new(default, IntelligentMixAvailability.Preparing);
    internal static IntelligentMixStatus AudioUnavailable => new(default, IntelligentMixAvailability.AudioUnavailable);
    internal static IntelligentMixStatus SpeedChanged => new(IntelligentAutoMixStartReason.SpeedChanged);
}
