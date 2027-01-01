using System.Diagnostics;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private MasterTempoStatus? _loggedMasterTempo;
    private CachedTrack? _loggedTempoTrack;
    private long _lastMasterTempoLog;
    private long _lastRecommendationRefresh;
    private void UpdateMasterTempo()
    {
        var tempo = _playback.MasterTempo;
        if (IsPlayerVisible) _view.SetMasterTempo(tempo);
        long now = Stopwatch.GetTimestamp();
        var track = _playback.Snapshot.Current?.Track;
        bool trackChanged = !ReferenceEquals(_loggedTempoTrack, track);
        bool changed = trackChanged || _loggedMasterTempo is not { } last || last.Enabled != tempo.Enabled ||
            last.IsConverging != tempo.IsConverging || last.PitchPreserved != tempo.PitchPreserved ||
            last.IncomingRate.HasValue != tempo.IncomingRate.HasValue || Math.Abs(last.GoalRate - tempo.GoalRate) >= .001 ||
            Math.Round(last.TargetBpm ?? 0) != Math.Round(tempo.TargetBpm ?? 0) ||
            Math.Round(last.EffectiveBpm ?? 0) != Math.Round(tempo.EffectiveBpm ?? 0) ||
            Math.Abs(last.CurrentRate - tempo.CurrentRate) >= .01;
        if (changed && (trackChanged || _lastMasterTempoLog == 0 || Stopwatch.GetElapsedTime(_lastMasterTempoLog, now).TotalMilliseconds >= 750 ||
            _loggedMasterTempo?.Enabled != tempo.Enabled || _loggedMasterTempo?.IsConverging != tempo.IsConverging))
        {
            _lastMasterTempoLog = now;
            _loggedMasterTempo = tempo;
            _loggedTempoTrack = track;
            if (_diagnostics.IsEnabled(DiagnosticCategory.Audio))
            {
                var metrics = new Dictionary<string, double>
                {
                    ["enabled"] = tempo.Enabled ? 1 : 0, ["currentRate"] = tempo.CurrentRate,
                    ["goalRate"] = tempo.GoalRate, ["converging"] = tempo.IsConverging ? 1 : 0,
                    ["pitchPreserved"] = tempo.PitchPreserved ? 1 : 0
                };
                if (tempo.TargetBpm is { } target) metrics["targetBpm"] = target;
                if (tempo.EffectiveBpm is { } actual) metrics["effectiveBpm"] = actual;
                if (tempo.IncomingRate is { } incoming) metrics["incomingRate"] = incoming;
                _diagnostics.Record(DiagnosticCategory.Audio, "master-tempo.state",
                    track: DiagnosticTrackKey(track is not null ? _library.Find(track) : null),
                    value: tempo.EffectiveBpm, secondary: tempo.TargetBpm, metrics: metrics);
            }
        }

        // A materially changed settled tempo calls for new recommendations,
        // but never interrupt an explicit user choice or an in-flight overlap.
        if (_recommendations && !_selectedByUser && !tempo.IsConverging &&
            _recommendationRequest is null && ReferenceEquals(_shownCurrent, _recommendationTrack) &&
            tempo.TargetBpm is { } next && (_recommendationTarget is null || Math.Abs(next - _recommendationTarget.Value) >= 4) &&
            (_lastRecommendationRefresh == 0 || Stopwatch.GetElapsedTime(_lastRecommendationRefresh, now).TotalSeconds >= 10) &&
            !_playback.Snapshot.IsMixing)
        {
            _lastRecommendationRefresh = now;
            _ = EnsureRecommendationsAsync(force: true);
        }
    }
}
