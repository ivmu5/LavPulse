using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private bool _manualDeckMode = false;

    private void ConfigureManualDeckMode()
    {
#if WINDOWS
        bool enabled = !_settings.AutoMix;
        if (_manualDeckMode == enabled || !_playback.SetManualDeckMode(enabled)) return;
        _manualDeckMode = enabled;
        _view.SetManualDeckHelp(enabled);
        if (enabled)
        {
            SelectRecommendations(false);
            _view.ShowQueueFeed();
        }
        _diagnostics.Record(DiagnosticCategory.Audio, "manual-deck.mode", value: enabled ? 1 : 0);
#endif
    }

#if WINDOWS
    internal bool CanHandleManualDeckKeys => _manualDeckMode && !_closed && IsPlayerVisible &&
        !_view.IsQueueEditorOpen && !_view.HasActionOverlay && !_pickerOpen;

    internal async Task HandleManualDeckKeyAsync(global::Windows.System.VirtualKey key)
    {
        if (!CanHandleManualDeckKeys || IsStopping) return;
        var snapshot = _playback.Snapshot;
        if (IsTransitioning(snapshot)) return;
        switch (key)
        {
            case global::Windows.System.VirtualKey.Up:
            case global::Windows.System.VirtualKey.W:
                await StepPreparedQueueAsync(-1);
                break;
            case global::Windows.System.VirtualKey.Down:
            case global::Windows.System.VirtualKey.S:
                await StepPreparedQueueAsync(1);
                break;
            case global::Windows.System.VirtualKey.Left:
            case global::Windows.System.VirtualKey.A:
                ShiftPreparedCue(-1, false);
                break;
            case global::Windows.System.VirtualKey.Right:
            case global::Windows.System.VirtualKey.D:
                ShiftPreparedCue(1, false);
                break;
            case global::Windows.System.VirtualKey.Q:
                ShiftPreparedCue(-1, true);
                break;
            case global::Windows.System.VirtualKey.E:
                ShiftPreparedCue(1, true);
                break;
            case global::Windows.System.VirtualKey.Z:
                AdjustDeckRate(-1, false);
                break;
            case global::Windows.System.VirtualKey.X:
                AdjustDeckRate(1, false);
                break;
            case global::Windows.System.VirtualKey.C:
                AdjustDeckRate(-1, true);
                break;
            case global::Windows.System.VirtualKey.V:
                AdjustDeckRate(1, true);
                break;
            case global::Windows.System.VirtualKey.Space:
                _view.CurrentDeck.TapBassBeat();
                break;
            case global::Windows.System.VirtualKey.Enter:
                await StartMixAsync(waitForPlayback: false);
                break;
        }
    }

    internal void ReportManualDeckKeyFailure(Exception error) => RecordDiagnosticFailure("manual-deck.keyboard", error);

    private async Task StepPreparedQueueAsync(int direction)
    {
        if (_playback.Snapshot.Current is not { } current) return;
        var tracks = _queue.Tracks;
        var selection = _selected ?? _queue.Current;
        int index = -1;
        for (int i = 0; i < tracks.Count; i++)
            if (ReferenceEquals(tracks[i], selection)) { index = i; break; }
        if (index < 0 && direction < 0) index = tracks.Count;
        for (index += direction; index >= 0 && index < tracks.Count; index += direction)
        {
            var file = tracks[index];
            if (ReferenceEquals(file, _queue.Current) || ReferenceEquals(_library.GetPrepared(file), current.Track)) continue;
            if (!TrySetSelection(file, byUser: true)) return;
            _diagnostics.Record(DiagnosticCategory.Audio, "manual-deck.selected", track: DiagnosticTrackKey(file));
            UpdateQueue();
            await ArmAsync(file);
            return;
        }
    }

    private void ShiftPreparedCue(int direction, bool fine)
    {
        if (_playback.PreparedDeck is not { } prepared) return;
        double bpm = prepared.Track.EffectiveRhythm?.BpmAt(prepared.Position) ?? 0;
        long frames = fine ? PlaybackFormat.SampleRate / 100 :
            double.IsFinite(bpm) && bpm is >= 40 and <= 240
                ? (long)Math.Round(PlaybackFormat.SampleRate * 60 / bpm)
                : PlaybackFormat.SampleRate / 2;
        long requested = prepared.Position + direction * frames;
        if (!fine && prepared.Track.EffectiveRhythm is { HasBeatGrid: true } grid)
        {
            int index = Array.BinarySearch(grid.BeatFrames, prepared.Position);
            index = index >= 0 ? index + direction : direction > 0 ? ~index : ~index - 1;
            if ((uint)index < (uint)grid.BeatFrames.Length) requested = grid.BeatFrames[index];
        }
        // The same exact seek API powers the detailed waveform drag.
        Seek(prepared.Track, requested);
        if (_playback.PreparedDeck is { } actual)
            _diagnostics.Record(DiagnosticCategory.Audio, "manual-deck.cue", track: DiagnosticTrackKey(_library.Find(actual.Track)),
                value: actual.Position, secondary: actual.Speed, deck: "prepared");
    }

    private void AdjustDeckRate(int direction, bool current)
    {
        PlayingTrack? playing = current ? _playback.Snapshot.Current : _playback.PreparedDeck;
        if (playing is not { } deck) return;
        double bpm = deck.Track.EffectiveRhythm?.BpmAt(deck.Position) ?? 0;
        double old = current ? _playback.MasterTempo.GoalRate : deck.Speed;
        double delta = double.IsFinite(bpm) && bpm is >= 40 and <= 240 ? .5 / bpm : .005;
        double rate = Math.Clamp(old + direction * delta, .8, 1.2);
        if (!(current ? _playback.TrySetManualCurrentRate(deck.Track, rate) : _playback.TrySetPreparedRate(deck.Track, rate)))
            return;
        _diagnostics.Record(DiagnosticCategory.Audio, "manual-deck.rate", track: DiagnosticTrackKey(_library.Find(deck.Track)),
            value: rate, secondary: bpm > 0 ? bpm * rate : null, deck: current ? "current" : "prepared");
        UpdatePositions();
    }
#endif
}
