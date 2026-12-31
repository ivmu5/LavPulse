using System.Text.Json.Serialization;

namespace Laveyana.Audio.Playback;

/// <summary>Advisory mix score. Unknown features reduce evidence, not the score.</summary>
public sealed record MixCompatibility(float? Score, float Evidence, float? Tempo, float? Harmony, float? Energy)
{
    /// <summary>Incoming minus outgoing measured short-term LUFS; null when
    /// either window is absent or at the measurement floor. Not included in
    /// Score or Evidence, and not an automatic gain recommendation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? LocalLoudnessDeltaDb { get; init; }
}
