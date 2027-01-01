using Laveyana.LavPulse.AudioOutput;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    /// <summary>Keeps the cursor and pending transition when playback is paused and resumed.</summary>
    private async Task PlayAsync(bool restartAtEnd = true, CachedTrack? resumedAfterEnd = null)
    {
        if (_closed || _worker is not null || _playback.Snapshot.Current is not { } current)
        {
            return;
        }

        if (restartAtEnd && current.Position >= current.Track.Waveform.TotalFrames)
        {
            _playback.Seek(current.Track, 0);
        }

        using var stop = new CancellationTokenSource();
        _stop = stop;
        // Start Android's foreground service before allowing the activity to go into background.
        UpdateSystemPlayback(current, force: true, overridePlaying: true);
        try { _systemPlayback.EnsureRunning(); }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("audio.system-playback", ex);
            _view.Status.Text = $"Системный плеер недоступен: {ex.Message}";
        }
        _positions.Start();
        if (_windowVisible) _view.StartPlaybackVisuals(() => _playback.Spectrum);
        _view.Status.Text = "";
        if (_diagnostics.IsEnabled(DiagnosticCategory.Audio))
            _diagnostics.Record(DiagnosticCategory.Audio, "playback.started", track: DiagnosticTrackKey(_library.Find(current.Track)));
        var output = new PlatformAudioOutput();
        SetVisualDelayOutput(output);
#if ANDROID
        _diagnosticPlatformOutput = output;
        _lastAndroidRoute = null;
        _lastAndroidUnderruns = 0;
#endif
        CachedTrack? ended = null;
        try
        {
            // Control-thread admission only; never change the budget from the audio callback.
            _library.SetComputeBudget(_settings.ComputeBudget, playing: true);
            _worker = _playback.RunAsync(output, _settings.FadeInMilliseconds, stop.Token);
            UpdateQueue();
            await _worker;
            var finished = _playback.Snapshot;
            if (!stop.IsCancellationRequested && !_pausing && !finished.IsMixing &&
                finished.Current is { } last && last.Position >= last.Track.Waveform.TotalFrames)
                ended = last.Track;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The window lifecycle can cancel output immediately.
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("audio.output", ex);
            if (!_closed) _view.Status.Text = $"Ошибка воспроизведения. {ex.Message}";
        }
        finally
        {
            // A control-side failure (for example UpdateQueue) must not restore
            // the idle budget or discard the worker while audio is still running.
            if (_worker is { IsCompleted: false } pending)
            {
                try { stop.Cancel(); }
                catch (Exception ex) { RecordDiagnosticFailure("audio.stop", ex); }
                try { await pending; }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception ex) { RecordDiagnosticFailure("audio.output.cleanup", ex); }
            }
#if ANDROID
            _diagnosticPlatformOutput = null;
#endif
            SetVisualDelayOutput(null);
            _diagnostics.Record(DiagnosticCategory.Audio, "playback.stopped");
            _worker = null;
            _stop = null;
            if (!_closed) _library.SetComputeBudget(_settings.ComputeBudget, playing: false);
            _pausing = false;
            _positions.Stop();
            _view.StopPlaybackVisuals();
            if (!_closed)
            {
                UpdatePositions();
                UpdateQueue();
                ProcessSystemTrackRequests();
                if (ended is not null && !ReferenceEquals(ended, resumedAfterEnd)) _ = ContinueAfterNaturalEndAsync(ended);
            }
        }
    }

    // The successor may finish decoding after the last output frame. Resume
    // the same queue, not the exhausted track, only if no intervening user action won.
    private async Task ContinueAfterNaturalEndAsync(CachedTrack ended)
    {
        bool StillEnded() => !_closed && !_pausing && _worker is null && _settings.AutoMix &&
            !_repeatOne && !_playback.Snapshot.IsMixing &&
            _playback.Snapshot.Current is { } current && ReferenceEquals(current.Track, ended) &&
            current.Position >= ended.Waveform.TotalFrames;
        try
        {
            await Task.Yield();
            if (!StillEnded()) return;
            if (_selected is null) await SelectDefaultAsync();
            if (!StillEnded()) return;
            if (_selected is { } selected && await ArmAsync(selected) && StillEnded() &&
                ReferenceEquals(_selected, selected) && ReferenceEquals(_armed, selected))
                await PlayAsync(restartAtEnd: false, resumedAfterEnd: ended);
        }
        catch (Exception ex) { RecordDiagnosticFailure("audio.queue.continue", ex); }
    }

    /// <summary>Suspends player visuals and FFT while keeping playback and queue advancement active.</summary>
    internal void SetWindowVisible(bool visible)
    {
        if (_closed || _windowVisible == visible) return;

        var snapshot = _playback.PresentedSnapshot;
        // Reconcile the queue before redrawing, so a track change in the background never replays its animation.
        if (visible) UpdatePositions(snapshot);
        _windowVisible = visible;
        _diagnostics.Record(DiagnosticCategory.System, visible ? "window.foreground" : "window.background");
        RecordDiagnosticState(visible ? "foreground" : "background");
        PublishActiveOperations(visible);
        UpdateQueueAnalysis();
        UpdatePositionRefreshInterval();
        UpdateSpectrumAnalysis();
        if (!visible)
        {
            ResetVisualDelayEstimate();
            ApplyVisualDelay();
            _view.ResetAnimations();
            return;
        }

        if (IsPlayerVisible) RestorePlayer(snapshot);
        _view.RefreshMixRhythm();
        if (_worker is not null) _view.StartPlaybackVisuals(() => _playback.Spectrum);
        RefreshDisplayClock();
        ProcessSystemTrackRequests();
    }

    internal void RefreshDisplayClock()
    {
        if (!_closed && _windowVisible) _view.RestartDisplayClock();
    }

    private void UpdatePositionRefreshInterval() =>
        _positions.Interval = IsPlayerVisible ? VisibleRefreshInterval : HiddenRefreshInterval;

    private void RestorePlayer(QueueSnapshot snapshot)
    {
        bool transitioning = IsTransitioning(snapshot);
        _view.ResumeAnimations(snapshot, !IsStopping && !transitioning, showOverview: !transitioning,
            animatePlayheads: _worker is not null);
        if (_manualDeckMode) UpdateDecks(snapshot);
        UpdateQueue();
    }

    private void UpdateSpectrumAnalysis() =>
        _playback.SetSpectrumEnabled(_windowVisible && _settings.ShowSpectrum && _settings.SpectrumWidthPercent > 0);

    internal void StopPlayback()
    {
        if (_stop is { IsCancellationRequested: false } stop)
        {
            stop.Cancel();
            _view.StopPlaybackVisuals();
            if (!_closed) UpdateTransport();
        }
    }

    private void UpdatePositions() => UpdatePositions(_playback.PresentedSnapshot);

    /// <summary>Advances queue and media state, updating the player view only while it is visible.</summary>
    private void UpdatePositions(QueueSnapshot snapshot)
    {
        if (snapshot.Incoming is { } preview && !ReferenceEquals(_shownIncoming, preview.Track) &&
            (_diagnostics.IsEnabled(DiagnosticCategory.Audio) || _diagnostics.IsEnabled(DiagnosticCategory.Interface)))
        {
            _diagnosticTransition = Guid.NewGuid();
            _diagnostics.Record(DiagnosticCategory.Audio, "deck.incoming", _diagnosticTransition,
                DiagnosticTrackKey(_library.Find(preview.Track)), preview.Position, PlaybackFormat.SampleRate, deck: "incoming");
        }

        ConfigureManualDeckMode();
        UpdateDecks(snapshot);
        UpdateMasterTempo();
        UpdateSystemPlayback(snapshot.Current);
        if (snapshot.Current is not { } current)
        {
            return;
        }

        if (!ReferenceEquals(current.Track, _shownCurrent))
        {
            bool animate = IsPlayerVisible && ReferenceEquals(_shownIncoming, current.Track);
            if (_diagnostics.IsEnabled(DiagnosticCategory.Audio))
                _diagnostics.Record(DiagnosticCategory.Audio, "deck.current", _diagnosticTransition,
                    DiagnosticTrackKey(_library.Find(current.Track)), current.Position, PlaybackFormat.SampleRate, deck: "current");
            _shownIncoming = null;
            _shownCurrent = current.Track;
            SetSelection(null, null);
            if (_library.Find(current.Track) is { } file)
            {
                if (_recommendations || !_queue.Contains(file)) _queue.SetRecommendedCurrent(file);
                else _queue.SetCurrent(file);
                RememberPlayedTrack(file);
                _ = SaveQueueAsync();
            }
            if (animate)
            {
                UpdateQueueAnalysis();
                _coverAnimation = FinishCoverAsync(current.Track);
            }
            else
            {
                if (IsPlayerVisible) _view.ShowCurrent(current.Track);
                _ = SelectDefaultAsync();
            }
            UpdateTransport();
        }

        if (snapshot.Incoming is { } incoming && !ReferenceEquals(_shownIncoming, incoming.Track))
        {
            _shownIncoming = incoming.Track;
            if (IsPlayerVisible) _ = _view.BeginMixAsync(incoming.Track, _library.Find(incoming.Track));
            UpdateQueue();
        }
    }

    /// <summary>Preloads the next track while the covers move between their final positions.</summary>
    private async Task FinishCoverAsync(CachedTrack track)
    {
        var animation = _view.FinishMixAsync(track, UpdateQueue);
        var preparation = SelectDefaultAsync();
        await animation;
        if (!_closed)
        {
            UpdateDecks(_playback.Snapshot);
        }
        await preparation;
        if (!_closed)
        {
            UpdateQueue();
            ProcessSystemTrackRequests();
        }
    }

    /// <summary>Keeps scrubbing locked from the mix request through the cover handoff.</summary>
    private bool IsTransitioning(QueueSnapshot snapshot) =>
        snapshot.IsMixing || _shownIncoming is not null || _view.IsHandingOff;

    private void UpdateDecks(QueueSnapshot snapshot)
    {
        if (!IsPlayerVisible) return;
        bool allowTaps = !_closed && _worker is not null && !IsStopping;
        _view.CurrentDeck.SetBassTapEnabled(allowTaps);
        _view.IncomingDeck.SetBassTapEnabled(allowTaps && !_manualDeckMode);
        bool transitioning = IsTransitioning(snapshot) || (_manualDeckMode && _playback.Snapshot.IsMixing);
        _view.ShowDecks(snapshot, !_closed && !IsStopping && !transitioning, showOverview: !transitioning,
            prepared: _manualDeckMode ? _playback.PreparedDeck : null);
        UpdateMixPreview();
    }

    private void UpdateMixPreview()
    {
        if (!IsPlayerVisible) return;
        var snapshot = _playback.PresentedSnapshot;
        bool available = !_closed && !IsStopping && !IsTransitioning(snapshot);
        _view.CurrentDeck.SetMixPreview(available ? _playback.MixPreview : null);
        _view.CurrentDeck.SetMixStatus(available && !_manualDeckMode ? _playback.MixStatus : null);
        _view.IncomingDeck.SetMixPreview(null);
        _view.IncomingDeck.SetMixStatus(null);
    }

    private void ShowCurrent(PlayingTrack track)
    {
        _shownCurrent = track.Track;
        if (_library.Find(track.Track) is { } file) RememberPlayedTrack(file);
        if (!IsPlayerVisible) return;
        _view.ShowCurrent(track.Track);
        _view.CurrentDeck.Show(track, true);
    }

    private void ToggleAutoMix() => ApplySettings(_settings with { AutoMix = !_settings.AutoMix });

    private void ToggleRepeatOne()
    {
        _repeatOne = !_repeatOne;
        _playback.SetRepeatOne(_repeatOne);
        UpdateTransport();
    }
}





