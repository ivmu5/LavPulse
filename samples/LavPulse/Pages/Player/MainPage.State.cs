using Laveyana.LavPulse.Controls;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private void UpdateQueue()
    {
        UpdateQueueAnalysis();
        RecordRecommendationPreparation();
        if (IsPlayerVisible)
        {
            _view.ShowQueue(_queue.CaptureTracks(), _queue.Current, _queue.PlayedCount, ReadQueueItem);
            _view.ShowRecommendations(_recommendationFiles, _recommendationMessage, ReadRecommendationItem);
        }
        UpdateTransport();
    }

    private QueueTrackItem ReadQueueItem(TrackFile file)
    {
        if (!_closed && !_library.HasQueueMetadataRequest(file)) _ = ReadQueueTagsAsync(file);
        var track = _library.GetPrepared(file);
        var tags = _library.GetMetadata(file);
        var display = _library.GetDisplayMetadata(file);
        return new(display?.Title ?? track?.Title ?? tags?.Title ?? Path.GetFileNameWithoutExtension(file.Name),
            display is not null ? display.Artist : track is not null ? track.Artist : tags?.Artist, tags?.Artwork ?? default, _library.IsPreparing(file))
        {
            IsLoaded = track is not null,
            IsPreparedSelection = _manualDeckMode && ReferenceEquals(_selected, file),
            HasMixRhythm = track?.HasMixRhythm ?? _library.ReadMixRhythm(file),
            PlaybackState = QueueRowPlaybackState(file,track)
        };
    }

    private QueuePlaybackState QueueRowPlaybackState(TrackFile file,CachedTrack? track)
    {
        if(track is null || _worker is null) return QueuePlaybackState.None;
        var snapshot=_playback.PresentedSnapshot;
        if(ReferenceEquals(snapshot.Incoming?.Track,track)) return QueuePlaybackState.Starting;
        if(ReferenceEquals(snapshot.Current?.Track,track))
            return snapshot.Incoming is not null ? QueuePlaybackState.Ending : QueuePlaybackState.Playing;
        return QueuePlaybackState.None;
    }

    private void UpdateTransport()
    {
        var snapshot = _playback.Snapshot;
        if (IsPlayerVisible)
        {
            bool idle = !_closed && !IsTransitioning(snapshot) && !IsStopping;
            _view.SetTransport(!_closed && snapshot.Current.HasValue && !IsStopping,
                _worker is not null && _stop?.IsCancellationRequested == false,
                idle && _selected is not null, idle && snapshot.Current.HasValue, _settings.AutoMix);
            _view.SetRepeatOne(_repeatOne);
            _view.SetMasterTempo(_playback.MasterTempo);
            if (_manualDeckMode) UpdateDecks(_playback.PresentedSnapshot);
            else UpdateMixPreview();
        }
        UpdateSystemPlayback(snapshot.Current, updateCommands: true);
    }

    private async Task AwaitImportSavesAsync()
    {
        await _importGate.WaitAsync();
        _importGate.Release();
        await _saveQueue;
    }

    /// <summary>Stops output, finishes the queue save and releases playback readers.</summary>
    internal Task CloseAsync()
    {
        // Called on the page owner; publish the completion before invoking callbacks.
        if (_closeTask is not null) return _closeTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _closeTask = completion.Task;
        _ = CompleteCloseAsync(completion);
        return _closeTask;
    }

    private async Task CompleteCloseAsync(TaskCompletionSource completion)
    {
        try
        {
            await CloseCoreAsync();
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    private async Task CloseCoreAsync()
    {
        _closed = true;
        var failures = new List<Exception>();

        void Finish(Action step)
        {
            try { step(); }
            catch (Exception failure) { failures.Add(failure); }
        }

#if LAVPULSE_OWNED_WORKSPACE
        Task StopNavigation()
        {
            try { return _navigationInput?.StopAsync() ?? Task.CompletedTask; }
            catch (Exception failure) { return Task.FromException(failure); }
        }
#endif

#if !LAVPULSE_OWNED_WORKSPACE
        _forwardNavigation.Clear();
#endif
        _trackStore.TrackStorageChanged -= OnTrackStorageChanged;
        _library.MixRhythmChanged -= OnMixRhythmChanged;
        _systemPlayback.CommandReceived -= OnSystemPlaybackCommand;
        Finish(StopPerformanceRun);
        Finish(() => _view.TryDismissActionOverlay());
        Finish(SaveOpenEqualizer);
        if (_view.Panel is TrackLibraryPanel library) Finish(library.Cancel);
        Finish(() => _lifetime.Cancel());
        Finish(CloseOperationNotifications);
        Finish(_view.ClearNotifications);
        Finish(CancelRecommendationSearch);
        Finish(() => SetSelection(null, null));
        Finish(_positions.Stop);
        Finish(_view.ResetAnimations);
        Finish(StopPlayback);

        var workers = Task.WhenAll(
#if LAVPULSE_OWNED_WORKSPACE
            StopNavigation(),
#endif
            _worker ?? Task.CompletedTask, _coverAnimation ?? Task.CompletedTask, _analysisWorker,
            _restoreQueue ?? Task.CompletedTask, AwaitImportSavesAsync(), _pendingBeatWrites, _libraryNotificationScan,
            _computePressureWorker, _archivePackingWorker, _visualDelaySample, _recommendationWorker
#if WINDOWS
            , _reportExportWorker
#endif
            );
        try
        {
            await workers;
        }
        catch (Exception) when (workers.IsFaulted)
        {
            failures.AddRange(workers.Exception!.Flatten().InnerExceptions);
        }
        catch (OperationCanceledException) when (workers.IsCanceled) { }
        finally
        {
            Finish(_systemPlayback.Dispose);
            // Navigation has drained and can no longer restore retired pages.
            Finish(() => { while (_view.TryCloseInformationPage()) { } });
            Finish(_playback.Dispose);
            Finish(_view.ReleaseNotifications);
            try { await _library.CloseAsync(); }
            catch (Exception failure) { failures.Add(failure); }
            finally
            {
                try
                {
                    try
                    {
                        foreach (var failure in failures) RecordDiagnosticFailure("window.shutdown", failure);
                    }
                    finally { await CloseDiagnosticsAsync(); }
                }
                finally
                {
                    _lifetime.Dispose();
                }
            }
        }

        if (failures.Count != 0) throw new AggregateException("Player window shutdown reported failures.", failures);
    }
}



