using Laveyana.Audio.Analysis.Rhythm;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckRhythmFacade()
    {
        Type[] legacy = [typeof(TrackBeatGrid), typeof(TrackTempoSection), typeof(TrackTempoWindow),
            typeof(TrackOnsetDiagnostic), typeof(TrackBeatEstimate), typeof(TrackRhythmHypothesis),
            typeof(TrackWaveform), typeof(TrackRhythmAnalyzer), typeof(TrackMusicProfileAnalyzer), typeof(MixCompatibilityAnalyzer)];
        foreach (var type in legacy)
            Require(Type.GetType(type.FullName + ", Laveyana.Audio.Playback") == type,
                "The legacy analysis type did not resolve through Playback: " + type.Name);
        var energy = Enumerable.Repeat(new RhythmEnergy(.15f, .15f, .15f), 32).ToArray();
        const int hop = PlaybackFormat.SampleRate / 100;
        long total = (long)energy.Length * hop;
        var direct = RhythmAnalyzer.AnalyzeEnergy(energy, hop, total);
        var facade = TrackRhythmAnalyzer.AnalyzeEnergy(energy, hop, total);
        Require(direct.Bpm == facade.Bpm && direct.AnalysisStatus == facade.AnalysisStatus &&
            direct.BeatFrames.SequenceEqual(facade.BeatFrames) &&
            TrackRhythmAnalyzer.IsValid(direct, total) == RhythmAnalyzer.IsValid(direct, total),
            "The legacy analyzer facade changed the module result.");
    }
}
