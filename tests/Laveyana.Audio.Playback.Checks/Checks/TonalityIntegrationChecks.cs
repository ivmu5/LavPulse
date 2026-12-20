using Laveyana.Audio.Playback;

internal static partial class TrackPreparationChecks
{
    private static void CheckTonalityIntegration()
    {
        var c = MusicalKeyChecks.Run();
        var previousProfile = new TrackMusicProfile { LocalKeyVersion = 1, LocalKeys = [new(0, 48000, c)] };
        Require(previousProfile.IsValid(48000) && previousProfile.KeyAt(0) == c,
            "The previous local-key cache version became unreadable.");
        Require(Type.GetType("Laveyana.Audio.Playback.TrackMusicalKey, Laveyana.Audio.Playback") == typeof(TrackMusicalKey) &&
            Type.GetType("Laveyana.Audio.Playback.MusicalMode, Laveyana.Audio.Playback") == typeof(MusicalMode) &&
            Type.GetType("Laveyana.Audio.Playback.TrackKeySection, Laveyana.Audio.Playback") == typeof(TrackKeySection),
            "Legacy tonal result types did not resolve through the Playback assembly.");
    }
}
