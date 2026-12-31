using System.Text.Json.Serialization;

namespace Laveyana.Audio.Playback;

public sealed record TrackEnergyPoint(long StartFrame, long EndFrame, float Energy, float BassShare, float AttacksPerSecond);
/// <summary>Coarse intensity labels, not verified musical phrases.
/// Legacy semantic kinds remain readable; Unknown is used when semantics are not supported.</summary>
public enum MusicSectionKind { Silence, Intro, Outro, BuildUp, Breakdown, HighEnergy, Steady, Unknown }
public sealed record TrackMusicSection(long StartFrame, long EndFrame, MusicSectionKind Kind, float Energy);
/// <summary>Number of observed pulses per repeating accent cycle; not a notated time signature.</summary>
public sealed record TrackMeterSection(long StartFrame, long EndFrame, int PulsesPerBar, float Confidence, long[] Downbeats);

/// <summary>Version each result independently. Missing audio-derived features remain unknown on older caches.
/// Derived results can be rebuilt from saved waveform/rhythm without opening the audio.</summary>
public sealed record TrackMusicProfile
{
    public const int CurrentMeterVersion = 2, CurrentEnergyVersion = 3, CurrentStructureVersion = 2,
        CurrentLocalKeyVersion = 2;
    public int MeterVersion { get; init; }
    public int EnergyVersion { get; init; }
    public int StructureVersion { get; init; }
    public int LocalKeyVersion { get; init; }
    public int LoudnessVersion { get; init; }
    public TrackMeterSection[] Meter { get; init; } = [];
    public TrackEnergyPoint[] Energy { get; init; } = [];
    public TrackMusicSection[] Structure { get; init; } = [];
    public TrackKeySection[] LocalKeys { get; init; } = [];
    public TrackLoudness? Loudness { get; init; }

    [JsonIgnore]
    public bool HasCurrentDerived => MeterVersion == CurrentMeterVersion &&
        EnergyVersion == CurrentEnergyVersion && StructureVersion == CurrentStructureVersion;

    public TrackMusicalKey? KeyAt(long frame) =>
        TryGetLocalKey(frame, out var key) ? key : null;

    public bool TryGetLocalKey(long frame, out TrackMusicalKey? key)
    {
        key = null;
        if (frame < 0 || LocalKeys is not { } keys) return false;
        int lo = 0, hi = keys.Length;
        while (lo < hi)
        {
            int mid = lo + (hi-lo)/2;
            if (keys[mid] is not { } candidate) return false;
            if (candidate.EndFrame <= frame) lo = mid + 1;
            else hi = mid;
        }
        if (lo < keys.Length && keys[lo] is { } section &&
            section.StartFrame >= 0 && section.StartFrame <= frame && frame < section.EndFrame)
        {
            key = section.Key is { IsValid: true } valid ? valid : null;
            return true;
        }
        key = null;
        return false;
    }

    public bool IsValid(long total) => total >= 0 &&
        ValidMeterTimeline(total) && ValidEnergyTimeline(total) &&
        ValidStructureTimeline(total) && ValidLocalKeys(total) && ValidLoudness(total);

    /// <summary>Retain independently readable features without interpreting
    /// unknown revisions. Invalid energy also invalidates dependent structure.
    /// This does not mutate or migrate the persisted data.</summary>
    public TrackMusicProfile? RecoverValidFeatures(long total)
    {
        if (total < 0) return null;
        bool meter = ValidMeterTimeline(total), energy = ValidEnergyTimeline(total);
        bool structure = energy && ValidStructureTimeline(total);
        bool keys = ValidLocalKeys(total), loudness = ValidLoudness(total);
        if (meter && energy && structure && keys && loudness) return this;
        if (!(meter && (MeterVersion > 0 || Meter.Length > 0)) &&
            !(energy && (EnergyVersion > 0 || Energy.Length > 0)) &&
            !(structure && (StructureVersion > 0 || Structure.Length > 0)) &&
            !(keys && (LocalKeyVersion > 0 || LocalKeys.Length > 0)) &&
            !(loudness && (LoudnessVersion > 0 || Loudness is not null)))
            return null;

        return this with
        {
            MeterVersion = meter ? MeterVersion : 0, Meter = meter ? Meter : [],
            EnergyVersion = energy ? EnergyVersion : 0, Energy = energy ? Energy : [],
            StructureVersion = structure ? StructureVersion : 0, Structure = structure ? Structure : [],
            LocalKeyVersion = keys ? LocalKeyVersion : 0, LocalKeys = keys ? LocalKeys : [],
            LoudnessVersion = loudness ? LoudnessVersion : 0, Loudness = loudness ? Loudness : null
        };
    }

    private bool ValidMeterTimeline(long total)
    {
        if (MeterVersion is < 0 or > CurrentMeterVersion || Meter is not { Length: <= 4096 }) return false;
        long previous = 0;
        foreach (var m in Meter)
            if (m is null || !AdvanceRange(ref previous,m.StartFrame,m.EndFrame,total) ||
                m.PulsesPerBar is not (3 or 4) || !Unit(m.Confidence) ||
                m.Downbeats is not { Length: <= 32768 } || !StrictFrames(m.Downbeats,m.StartFrame,m.EndFrame))
                return false;
        return true;
    }

    private bool ValidEnergyTimeline(long total)
    {
        if (EnergyVersion is < 0 or > CurrentEnergyVersion || Energy is not { Length: <= 8192 }) return false;
        long previous = 0;
        foreach (var e in Energy)
            if (e is null || !AdvanceRange(ref previous,e.StartFrame,e.EndFrame,total) || !ValidEnergy(e))
                return false;
        return true;
    }

    private bool ValidStructureTimeline(long total)
    {
        if (StructureVersion is < 0 or > CurrentStructureVersion || Structure is not { Length: <= 8192 }) return false;
        long previous = 0;
        foreach (var s in Structure)
            if (s is null || !AdvanceRange(ref previous,s.StartFrame,s.EndFrame,total) ||
                !Unit(s.Energy) || !Enum.IsDefined(s.Kind))
                return false;
        return true;
    }

    private bool ValidLocalKeys(long total)
    {
        if (LocalKeyVersion is < 0 or > CurrentLocalKeyVersion || LocalKeys is not { Length: <= 8192 }) return false;
        long previous = 0;
        foreach (var k in LocalKeys)
            if (k is null || !AdvanceRange(ref previous,k.StartFrame,k.EndFrame,total) ||
                k.Key is { IsValid: false })
                return false;
        return true;
    }

    private bool ValidLoudness(long total) => LoudnessVersion is >= 0 and <= TrackLoudness.Version &&
        (Loudness is null || Loudness.IsValid(total));

    private static bool AdvanceRange(ref long previous,long start,long end,long total)
    {
        if (start < previous || end <= start || end > total) return false;
        previous = end;
        return true;
    }

    private static bool Unit(float value) => float.IsFinite(value) && value is >= 0 and <= 1;
    private static bool ValidEnergy(TrackEnergyPoint point) =>
        Unit(point.Energy) && Unit(point.BassShare) &&
        float.IsFinite(point.AttacksPerSecond) && point.AttacksPerSecond >= 0;

    private static bool StrictFrames(long[] frames, long start, long end)
    {
        long previous = start - 1;
        foreach (long frame in frames)
        {
            if (frame <= previous || frame >= end) return false;
            previous = frame;
        }
        return true;
    }

    public TrackEnergyPoint? EnergyAt(long frame)
    {
        if (frame < 0 || Energy is not { } energy) return null;
        int lo = 0, hi = energy.Length;
        while (lo < hi)
        {
            int mid = lo + (hi-lo)/2;
            if (energy[mid] is not { } candidate) return null;
            if (candidate.EndFrame <= frame) lo = mid+1;
            else hi = mid;
        }
        return lo < energy.Length && energy[lo] is { } point &&
            point.StartFrame >= 0 && point.StartFrame <= frame && frame < point.EndFrame &&
            ValidEnergy(point) ? point : null;
    }
}
