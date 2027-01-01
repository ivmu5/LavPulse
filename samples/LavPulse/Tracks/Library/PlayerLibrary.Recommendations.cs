using Laveyana.Audio.Playback;
using Laveyana.Audio.Storage;

namespace Laveyana.LavPulse.Tracks;

internal sealed partial class PlayerLibrary
{
    internal string RecommendationPreparationState(TrackFile file)
    {
        lock (_cacheGate)
        {
            if (_prepared.TryGetValue(file, out var pending))
            {
                if (pending.Work.IsCompletedSuccessfully) return "ready";
                if (pending.Work.IsFaulted) return "failed";
                if (pending.Work.IsCanceled || pending.Token.IsCancellationRequested) return "cancelled";
                return "preparing";
            }
            return "queued";
        }
    }

    // Called inside catalog compute admission; never decode an entire library
    // just to rank candidates. Actual PCM preparation uses the normal lane.
    internal async Task<MixRecommendationAssessment> AssessRecommendationAsync(CachedTrack outgoing, TrackFile file,
        int crossfadeMs, MasterTempoStatus tempo, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double rate = tempo.Enabled ? tempo.GoalRate : 1;
        if (GetPrepared(file) is { } prepared)
            return MixRecommendationRanker.Assess(outgoing, prepared, crossfadeMs, tempo.TargetBpm, rate, tempo.Enabled);
        if (!store.HasAnalysis(file))
            return new(IntelligentAutoMixStartReason.MissingOrInvalidGrid);
        var manifest = await store.ReadMixRhythmManifestAsync(file, token).ConfigureAwait(false);
        if (manifest is null) return new(IntelligentAutoMixStartReason.MissingOrInvalidGrid);
        var waveform = manifest.ToWaveform();
        TrackBeatGrid? accepted = null;
        if (reports is not null && file.LocalPath is { } path)
        {
            try
            {
                accepted = await reports.ReadRecommendationGridAsync(Path.GetFileNameWithoutExtension(path), waveform, token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        token.ThrowIfCancellationRequested();
        return MixRecommendationRanker.Assess(outgoing, waveform, accepted, crossfadeMs, tempo.TargetBpm, rate, tempo.Enabled);
    }
}
