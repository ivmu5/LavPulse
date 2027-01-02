using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
#if WINDOWS
    private Laveyana.LavPulse.Controls.DjWorkspaceView? _djView;
    private DjPlaybackSession? _djSession;
    private CancellationTokenSource? _djStop;
    private Task? _djOutput;
    private Task? _djExitTask;
    private IDispatcherTimer? _djTimer;
    private bool _djSwitching;
    private readonly TrackFile?[] _djFiles = new TrackFile?[4];
    private readonly TrackFile?[] _djPending = new TrackFile?[4];
    private readonly CancellationTokenSource?[] _djLoads = new CancellationTokenSource?[4];
    private readonly Guid[] _djTapPasses = new Guid[4];
    private readonly long[] _djLastTapFrames = new long[4];
    private readonly long[] _djLastTapTimes = new long[4];
    private readonly Dictionary<global::Windows.System.VirtualKey, (long At, TrackFile? File)> _djHeld = new();
    private const int DjHoldMilliseconds = 550;

    private bool DjModeActive => _djSwitching || _djSession is not null;
    internal bool CanHandleDjKeys => _djSession is not null && !_djSwitching && !_closed &&
        _windowVisible && _view.Panel is null && !_view.HasActionOverlay && !_pickerOpen;

    private async Task ToggleDjModeAsync()
    {
        if (_closed || _djSwitching) return;
        try
        {
            if (_djSession is not null) { await ExitDjModeAsync(); return; }
            if (_view.Panel is not null || _view.IsQueueEditorOpen || _view.HasActionOverlay) return;
            _djSwitching = true;
            // Keep the normal queue and its cursor. Never open a second native
            // output until the normal player has stopped and drained.
            if (_worker is { } worker)
            {
                if (!_pausing && _playback.RequestPause(_settings.FadeOutMilliseconds)) _pausing = true;
                else if (!_pausing) StopPlayback();
                try { await worker; }
                catch (OperationCanceledException) { }
                while (_worker is not null && !_closed) await Task.Yield();
            }
            if (_closed) return;
            var session = new DjPlaybackSession();
            _djSession = session;
            _djStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            session.SetVisualDelay(_playback.EffectiveVisualDelayMilliseconds);
            var view = new Laveyana.LavPulse.Controls.DjWorkspaceView();
            _djView = view;
            view.ExitRequested += async () => await ToggleDjModeAsync();
            view.DeckSelected += deck => LogDj("deck-selected", deck);
            view.LoadRequested += (deck, file) => _ = LoadDjTrackAsync(deck, file);
            view.PlayRequested += ToggleDjDeck;
            view.SyncRequested += SyncDjDeck;
            view.RateChanged += SetDjRate;
            view.VolumeChanged += SetDjVolume;
            view.SeekRequested += SeekDjDeck;
            _view.ShowDjWorkspace(view);
            RefreshDjQueue();
            RefreshDjDecks();
            _djTimer = Dispatcher.CreateTimer();
            _djTimer.Interval = TimeSpan.FromMilliseconds(33);
            _djTimer.Tick += (_, _) => { if (_windowVisible && _view.Panel is null) RefreshDjDecks(); };
            _djTimer.Start();
            var remoteToken = _djStop.Token;
            _djRemote = Task.Run(() => RunDjRemoteAsync(session, remoteToken), remoteToken);
            _diagnostics.Record(Diagnostics.DiagnosticCategory.Audio, "dj.enter");
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("dj.enter-exit", ex);
            try { await ExitDjModeAsync(); } catch (Exception cleanup) { RecordDiagnosticFailure("dj.cleanup", cleanup); }
            if (!_closed) _view.Status.Text = $"DJ: {ex.Message}";
        }
        finally { _djSwitching = false; }
    }

    private Task ExitDjModeAsync()
    {
        if (_djExitTask is { IsCompleted: false } pending) return pending;
        return _djExitTask = ExitDjModeCoreAsync();
    }

    private async Task ExitDjModeCoreAsync()
    {
        var session = _djSession;
        if (session is null) return;
        _djSwitching = true;
        CancelDjGestures();
        _djTimer?.Stop();
        _djTimer = null;
        var stop = _djStop;
        _djStop = null;
        stop?.Cancel();
        foreach (var request in _djLoads) request?.Cancel();
        try
        {
            if (_djRemote is { } remote)
                try { await remote; }
                catch (OperationCanceledException) when (stop?.IsCancellationRequested == true) { }
            if (_djOutput is { } output)
                try { await output; }
                catch (OperationCanceledException) when (stop?.IsCancellationRequested == true) { }
        }
        finally
        {
            // Invalidate all late load completions before releasing readers.
            _djSession = null;
            _djOutput = null;
            _djRemote = null;
            _djView = null;
            Array.Clear(_djFiles);
            Array.Clear(_djPending);
            Array.Clear(_djLoads);
            Array.Clear(_djTapPasses);
            Array.Clear(_djLastTapFrames);
            Array.Clear(_djLastTapTimes);
            session.Dispose();
            stop?.Dispose();
            _djSwitching = false;
            if (!_closed)
            {
                _view.ShowDjWorkspace(null);
                _library.SetComputeBudget(_settings.ComputeBudget, playing: false);
                RestorePlayer(_playback.PresentedSnapshot);
                UpdateQueue();
                ProcessSystemTrackRequests();
            }
            _diagnostics.Record(Diagnostics.DiagnosticCategory.Audio, "dj.exit");
        }
    }

    private IEnumerable<TrackFile> DjPinnedFiles() =>
        _djFiles.Concat(_djPending).OfType<TrackFile>();

    private void RefreshDjQueue()
    {
        _djView?.SetQueue(_queue.CaptureTracks(), file =>
            _library.GetDisplayMetadata(file)?.Title ?? _library.GetPrepared(file)?.Title ??
            _library.GetMetadata(file)?.Title ?? Path.GetFileNameWithoutExtension(file.Name));
    }

    private void RefreshDjDecks()
    {
        if (_djSession is not { } session || _djView is not { } view) return;
        var snapshot = session.Snapshot;
        var audible = session.PresentedSnapshot;
        for (int i = 0; i < 4; i++)
        {
            var deck = (DjDeck)i;
            var state = snapshot[deck];
            var presented = audible[deck];
            if (state.IsPlaying && ReferenceEquals(state.Track, presented.Track) && presented.Track is not null)
                state = state with { Position = presented.Position, ActualRate = presented.ActualRate };
            view.UpdateDeck(deck, state);
        }
    }

    private async Task LoadDjTrackAsync(DjDeck deck, TrackFile file)
    {
        if (_djSession is not { } session || _djStop is not { } stop || _djSwitching || _closed) return;
        if (session.Snapshot[deck].IsPlaying)
        {
            _djView?.SetStatus($"Остановите деку {deck} перед заменой трека.");
            return;
        }
        int i = (int)deck;
        var previous = _djLoads[i];
        var request = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        _djLoads[i] = request;
        _djPending[i] = file;
        previous?.Cancel();
        _djView?.SetLoading(deck, Path.GetFileNameWithoutExtension(file.Name));
        try
        {
            // A per-deck request cancels obsolete selection; cache retention
            // includes both the existing reader and the pending replacement.
            var track = await _library.PrepareAsync(file).WaitAsync(request.Token);
            if (_closed || _djSwitching || request.IsCancellationRequested || !ReferenceEquals(_djSession, session) ||
                !ReferenceEquals(_djLoads[i], request)) return;
            if (!session.Load(deck, track, _djView?.SelectedDeck))
            {
                _djView?.SetStatus($"Не удалось заменить деку {deck}: она уже воспроизводится.");
                return;
            }
            _djFiles[i] = file;
            _djTapPasses[i] = Guid.Empty;
            LogDj("load", deck);
            _djView?.SetStatus(null);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("dj.load", ex);
            if (!_closed && ReferenceEquals(_djLoads[i], request)) _djView?.SetStatus($"Дека {deck}: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_djLoads[i], request))
            {
                _djLoads[i] = null;
                _djPending[i] = null;
                _djView?.SetLoading(deck, null);
                RefreshDjDecks();
                UpdateQueueAnalysis();
            }
            request.Dispose();
        }
    }

    private void ToggleDjDeck(DjDeck deck)
    {
        if (_djSession is not { } session || _djStop is not { } stop || _djSwitching || _closed ||
            _djLoads[(int)deck] is not null) return;
        var state = session.Snapshot[deck];
        if (state.Track is null || !session.SetPlaying(deck, !state.IsPlaying)) return;
        if (!state.IsPlaying && _djOutput is null)
        {
            _library.SetComputeBudget(_settings.ComputeBudget, playing: true);
            _djOutput = RunDjOutputAsync(session, stop.Token);
        }
        _djTapPasses[(int)deck] = Guid.Empty;
        LogDj(state.IsPlaying ? "pause" : "play", deck);
        RefreshDjDecks();
    }

    private async Task RunDjOutputAsync(DjPlaybackSession session, CancellationToken token)
    {
        try { await Task.Run(() => session.RunAsync(new Laveyana.LavPulse.AudioOutput.PlatformAudioOutput(), token), token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("dj.output", ex);
            if (!_closed && ReferenceEquals(_djSession, session)) _djView?.SetStatus("Ошибка аудиовыхода DJ. Выйдите и откройте режим снова.");
        }
    }

    private void SetDjRate(DjDeck deck, double rate)
    {
        if (_djSession?.SetRate(deck, rate) == true) { LogDj("rate", deck); RefreshDjDecks(); }
    }

    private void SyncDjDeck(DjDeck deck)
    {
        if (_djSession?.SyncTempo(deck) == true) { LogDj("sync", deck); RefreshDjDecks(); }
        else _djView?.SetStatus("Для Sync запустите другую деку.");
    }

    private void SetDjVolume(DjDeck deck, float volume)
    {
        if (_djSession?.SetVolume(deck, volume) == true) { LogDj("volume", deck); RefreshDjDecks(); }
    }

    private void SeekDjDeck(DjDeck deck, long position)
    {
        if (_djSession?.Seek(deck, position) == true)
        {
            _djTapPasses[(int)deck] = Guid.Empty;
            LogDj("seek", deck);
            RefreshDjDecks();
        }
    }

    private void LogDj(string action, DjDeck deck)
    {
        if (_djSession is not { } session || !_diagnostics.IsEnabled(Diagnostics.DiagnosticCategory.Audio)) return;
        var state = session.Snapshot[deck];
        _diagnostics.Record(Diagnostics.DiagnosticCategory.Audio, $"dj.{action}",
            track: DiagnosticTrackKey(state.Track is { } track ? _library.Find(track) : null),
            value: state.Position, secondary: state.Rate, deck: deck.ToString(),
            metrics: new() { ["volume"] = state.Volume, ["playing"] = state.IsPlaying ? 1 : 0 });
    }

    internal void CancelDjGestures() => _djHeld.Clear();

    internal bool TryDjKeyDown(global::Windows.System.VirtualKey key, bool repeat)
    {
        if (!CanHandleDjKeys || _djView is not { } view || _djSession is not { } session) return false;
        switch (key)
        {
            case global::Windows.System.VirtualKey.Up: view.StepQueue(-1); return true;
            case global::Windows.System.VirtualKey.Down: view.StepQueue(1); return true;
            case global::Windows.System.VirtualKey.Left:
            case global::Windows.System.VirtualKey.Right:
                if (!repeat && !_djHeld.ContainsKey(key))
                    _djHeld[key] = (System.Diagnostics.Stopwatch.GetTimestamp(), view.SelectedTrack);
                return true;
            case global::Windows.System.VirtualKey.Shift:
            case global::Windows.System.VirtualKey.LeftShift:
            case global::Windows.System.VirtualKey.RightShift:
                if (!repeat) view.CycleDeck();
                return true;
            case global::Windows.System.VirtualKey.Escape:
                if (!repeat) _ = ToggleDjModeAsync();
                return true;
        }
        var deck = view.SelectedDeck;
        var state = session.Snapshot[deck];
        switch (key)
        {
            case global::Windows.System.VirtualKey.Enter:
                if (!repeat) ToggleDjDeck(deck);
                return true;
            case global::Windows.System.VirtualKey.Space:
                if (!repeat) RecordDjTap(deck);
                return true;
            case global::Windows.System.VirtualKey.R:
                if (!repeat) SyncDjDeck(deck);
                return true;
            case global::Windows.System.VirtualKey.A: ShiftDjCue(deck, state, -1, false); return true;
            case global::Windows.System.VirtualKey.D: ShiftDjCue(deck, state, 1, false); return true;
            case global::Windows.System.VirtualKey.Q: ShiftDjCue(deck, state, -1, true); return true;
            case global::Windows.System.VirtualKey.E: ShiftDjCue(deck, state, 1, true); return true;
            case global::Windows.System.VirtualKey.Z: StepDjRate(deck, state, -1); return true;
            case global::Windows.System.VirtualKey.X: StepDjRate(deck, state, 1); return true;
            case global::Windows.System.VirtualKey.C: SetDjVolume(deck, Math.Max(0, state.Volume - .05f)); return true;
            case global::Windows.System.VirtualKey.V: SetDjVolume(deck, Math.Min(1, state.Volume + .05f)); return true;
            default: return false;
        }
    }

    internal bool TryDjKeyUp(global::Windows.System.VirtualKey key)
    {
        if (!_djHeld.Remove(key, out var held)) return false;
        if (CanHandleDjKeys && _djView is { } view)
        {
            bool longer = System.Diagnostics.Stopwatch.GetElapsedTime(held.At).TotalMilliseconds >= DjHoldMilliseconds;
            var deck = key == global::Windows.System.VirtualKey.Left
                ? longer ? DjDeck.A : DjDeck.B : longer ? DjDeck.D : DjDeck.C;
            view.Assign(deck, held.File);
        }
        return true;
    }

    internal void ReportDjKeyFailure(Exception error) => RecordDiagnosticFailure("dj.keyboard", error);

    private void ShiftDjCue(DjDeck deck, DjDeckState state, int direction, bool fine)
    {
        if (state.Track is not { } track) return;
        var grid = track.EffectiveRhythm;
        double bpm = grid?.BpmAt(state.Position) ?? 0;
        long step = fine ? PlaybackFormat.SampleRate / 100 :
            double.IsFinite(bpm) && bpm is >= 40 and <= 240
                ? (long)Math.Round(PlaybackFormat.SampleRate * 60 / bpm) : PlaybackFormat.SampleRate / 2;
        long frame = state.Position + direction * step;
        if (!fine && grid is { HasBeatGrid: true })
        {
            int index = Array.BinarySearch(grid.BeatFrames, state.Position);
            index = index >= 0 ? index + direction : direction > 0 ? ~index : ~index - 1;
            if ((uint)index < (uint)grid.BeatFrames.Length) frame = grid.BeatFrames[index];
        }
        SeekDjDeck(deck, frame);
    }

    private void StepDjRate(DjDeck deck, DjDeckState state, int direction)
    {
        if (state.Track is not { } track) return;
        double bpm = track.EffectiveRhythm?.BpmAt(state.Position) ?? 0;
        double delta = double.IsFinite(bpm) && bpm is >= 40 and <= 240 ? .5 / bpm : .005;
        SetDjRate(deck, Math.Clamp(state.Rate + direction * delta, .8, 1.2));
    }

    private void RecordDjTap(DjDeck deck)
    {
        if (_djSession is not { } session || !session.Snapshot[deck].IsPlaying) return;
        var state = session.PresentedSnapshot[deck];
        if (!state.IsPlaying || state.Track is not { } track) return;
        int i = (int)deck;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double elapsed = _djLastTapTimes[i] == 0 ? double.PositiveInfinity :
            System.Diagnostics.Stopwatch.GetElapsedTime(_djLastTapTimes[i], now).TotalSeconds;
        if (elapsed < .075) return;
        long distance = state.Position - _djLastTapFrames[i];
        if (_djTapPasses[i] == Guid.Empty || elapsed > 5 || distance <= 0 || distance > 3.2 * PlaybackFormat.SampleRate)
            _djTapPasses[i] = Guid.NewGuid();
        _djLastTapTimes[i] = now;
        _djLastTapFrames[i] = state.Position;
        QueueBeatTap(track, state.Position, _djTapPasses[i], _playback.EffectiveVisualDelayMilliseconds);
        LogDj("beat-tap", deck);
    }
#else
    private bool DjModeActive => false;
    private Task ExitDjModeAsync() => Task.CompletedTask;
    private IEnumerable<TrackFile> DjPinnedFiles() => Array.Empty<TrackFile>();
    private void RefreshDjQueue() { }
    private void CancelDjGestures() { }
#endif
}
