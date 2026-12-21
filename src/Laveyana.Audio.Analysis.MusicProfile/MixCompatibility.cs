namespace Laveyana.Audio.Playback;

/// <summary>Advisory mix score. Unknown features reduce evidence, not the score.</summary>
public sealed record MixCompatibility(float? Score, float Evidence, float? Tempo, float? Harmony, float? Energy);
