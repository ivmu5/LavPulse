using System.Diagnostics;
using Microsoft.Maui.Dispatching;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private long? _lastPlayerInteraction;
    private long? _lastEditorInteraction;
    private IDispatcherTimer? _queueReturnTimer;
    private double _playerOffset;
    private double? _restorePlayerOffset;
    private double? _programmaticOffset;
    private bool _programmaticScroll;
    private bool _followingTrack;
    private bool _switchingViewport;
    private bool _positionScheduled;
    private int _returnScrollAttempts;
    private double _lastQueueScrollY;
    private bool _queuePointerInside;
    private bool _queueInputHeld;
    private long? _queueScrollEvidence;
    private bool QueueReturnPaused => _queuePointerInside || _queueInputHeld;

    private bool PlayerQueueIdle => QueueViewport.CanFollow(_lastPlayerInteraction, Stopwatch.GetTimestamp(),
        ListSettings.QueueReturnSeconds, QueueReturnPaused);
    private bool CanFollowTrack => _dragging is null && (IsEditing
        ? QueueViewport.CanFollow(_lastEditorInteraction, Stopwatch.GetTimestamp(), QueueViewport.EditorReturnSeconds, QueueReturnPaused)
        : PlayerQueueIdle);

    private bool CanObserveQueueInput => IsLoaded && _rowAnimationsEnabled && !_showRecommendations &&
        !_queue.InputTransparent && _queueScroll.IsVisible && _queue.Opacity > 0 &&
        PlayerView.FindPlayerFor(this) is { Panel: null, HasActionOverlay: false };

    private void SetQueueInputPresence(bool pointerInside, bool held)
    {
        bool wasPaused = QueueReturnPaused;
        _queuePointerInside = pointerInside;
        _queueInputHeld = held;
        if (wasPaused == QueueReturnPaused) return;
        if (QueueReturnPaused)
        {
            // Merely hovering must not interrupt normal track accompaniment.
            if (ActiveQueueInteraction is not null) _followingTrack = false;
            StopQueueReturn();
        }
        else
        {
            long now = Stopwatch.GetTimestamp();
            if (IsEditing) _lastEditorInteraction = QueueViewport.ResumeAfterPresence(_lastEditorInteraction, now);
            else _lastPlayerInteraction = QueueViewport.ResumeAfterPresence(_lastPlayerInteraction, now);
            _returnScrollAttempts = 0;
            // A clean pointer exit is not a request to reposition the list.
            // Resume only the positioning request already deferred by contact.
            ScheduleQueuePosition();
            ArmQueueReturn();
        }
    }

    private void ResetQueueInput()
    {
        _queueScrollEvidence = null;
        SetQueueInputPresence(false, false);
    }

#if LAVPULSE_NEXT_SHARED_UI
    private double TrackRowsHeight => TrackListLayout.RowsHeight(_visibleTracks.Count);
#else
    private double TrackRowsHeight => TrackListLayout.RowsHeight(_tracks.Count);
#endif

    private void OnQueueScrolled(object? sender, ScrolledEventArgs args)
    {
        if (args.ScrollY != _lastQueueScrollY)
        {
            DismissDeleteAction();
            bool reachedTarget = _programmaticOffset is double y && Math.Abs(args.ScrollY - y) <= 1;
            if (reachedTarget) _programmaticOffset = null;
            if (reachedTarget && _followingTrack) ScheduleQueuePosition();
            if (!_programmaticScroll && !reachedTarget && !_switchingViewport && _dragging is null &&
                CanObserveQueueInput)
            {
#if WINDOWS || ANDROID
                long now = Stopwatch.GetTimestamp();
                if (QueueViewport.HasScrollEvidence(_queueInputHeld, _queueScrollEvidence, now))
                {
                    // Inertial scroll events keep the evidence alive; the
                    // return delay restarts at the last actual movement.
                    _queueScrollEvidence = now;
                    RecordQueueInteraction(manualScroll: true);
                }
#else
                RecordQueueInteraction(manualScroll: true);
#endif
            }
            _lastQueueScrollY = args.ScrollY;
        }
    }

    private void RecordQueueInteraction(bool manualScroll = false)
    {
        // Row taps and swipe actions should not disable normal player follow.
        // Editor interaction still protects selections and drag operations.
        if (!IsEditing && !manualScroll) return;
        long time = Stopwatch.GetTimestamp();
        if (IsEditing) _lastEditorInteraction = time;
        else _lastPlayerInteraction = time;
        _followingTrack = false;
        _returnScrollAttempts = 0;
        _restorePlayerOffset = null;
        _programmaticOffset = null;
        _switchingViewport = false;
        ArmQueueReturn();
    }

    private long? ActiveQueueInteraction => IsEditing ? _lastEditorInteraction : _lastPlayerInteraction;
    private int ActiveReturnSeconds => IsEditing ? QueueViewport.EditorReturnSeconds : ListSettings.QueueReturnSeconds;
    private bool QueueReturnBlocked => _queueInputHeld || _dragging is not null || _selectionActionRunning || _programmaticScroll ||
        _queue.InputTransparent || _queue.Opacity == 0 || PlayerView.FindPlayerFor(this)?.HasActionOverlay == true;

    private void StopQueueReturn() => _queueReturnTimer?.Stop();

    private void ArmQueueReturn()
    {
        StopQueueReturn();
        if (!IsLoaded || !_rowAnimationsEnabled || _showRecommendations || QueueReturnPaused ||
            ActiveReturnSeconds <= 0 || ActiveQueueInteraction is not { } last) return;
        var remaining = QueueViewport.RemainingFollowDelay(last, Stopwatch.GetTimestamp(), ActiveReturnSeconds);
        if (remaining <= TimeSpan.Zero)
        {
            if (!QueueReturnBlocked)
            {
                // Stop retrying an unresponsive native scroll host; a later size
                // change or new interaction can schedule a fresh attempt.
                if (_returnScrollAttempts >= 8)
                {
                    StopQueueReturn();
                    return;
                }
                if (_currentTrack is not { } track || IndexOf(track) < 0)
                {
                    ClearQueueInteraction();
                    return;
                }
                _restorePlayerOffset = null;
                _followingTrack = true;
                ScheduleQueuePosition();
            }
            // Keep the idle request until native scrolling actually reaches
            // the target. Layout changes and delayed native scroll events
            // must not consume the request prematurely.
            remaining = TimeSpan.FromMilliseconds(250);
        }
        if (_queueReturnTimer is null)
        {
            _queueReturnTimer = Dispatcher.CreateTimer();
            _queueReturnTimer.IsRepeating = false;
            // Re-arm outside the timer callback: native one-shot timers can
            // stop themselves after invoking Tick.
            _queueReturnTimer.Tick += (_, _) => Dispatcher.Dispatch(ArmQueueReturn);
        }
        _queueReturnTimer.Interval = remaining;
        _queueReturnTimer.Start();
    }

    private void ClearQueueInteraction()
    {
        if (IsEditing) _lastEditorInteraction = null;
        else _lastPlayerInteraction = null;
        _returnScrollAttempts = 0;
        StopQueueReturn();
    }

    private void PrepareViewportChange(bool editing)
    {
        StopQueueReturn();
        _returnScrollAttempts = 0;
        _switchingViewport = true;
        if (editing)
        {
            _playerOffset = _queueScroll.ScrollY;
            _lastEditorInteraction = null;
            _followingTrack = _currentTrack is not null;
            _restorePlayerOffset = _followingTrack ? null : 0;
        }
        else
        {
            _followingTrack = _currentTrack is not null && PlayerQueueIdle;
            _restorePlayerOffset = _followingTrack ? null : _playerOffset;
        }
    }

    private void ScheduleQueuePosition()
    {
        if (_positionScheduled || (!_followingTrack && _restorePlayerOffset is null) || !IsLoaded) return;
        _positionScheduled = true;
        if (!Dispatcher.Dispatch(() =>
        {
            _positionScheduled = false;
            PositionQueue();
        }))
            _positionScheduled = false;
    }

    private void PositionQueue()
    {
        if ((!_followingTrack && _restorePlayerOffset is null) || !_rowAnimationsEnabled || _showRecommendations ||
            QueueReturnBlocked || _queueScroll.Height <= 0 ||
            (_followingTrack && _restorePlayerOffset is null && !CanFollowTrack))
            return;

        double viewport = _queueScroll.ViewportHeight;
        if (viewport <= 0) return;
        // A new editor/player layout can still report its previous viewport on the first dispatch.
        if (_switchingViewport && IsEditing && Math.Abs(viewport - _queueScroll.HeightRequest) > 1) return;

        // Use the native viewport, not a stale requested height. End padding
        // must allow even the last track to align with the top edge.
        if (!IsEditing && _tracks.Count > 0)
            _queueScroll.SetEndPadding(QueueViewport.EndPadding(viewport, TrackListLayout.RowHeight));
        double contentHeight = _queueScroll.ContentHeight;
        int index = _followingTrack && _currentTrack is { } track ? IndexOf(track) : -1;
        if (index < 0 && _restorePlayerOffset is null)
        {
            _followingTrack = false;
            _switchingViewport = false;
            if (ActiveQueueInteraction is not null && CanFollowTrack) ClearQueueInteraction();
            return;
        }
        double offset = index >= 0
            ? QueueViewport.TrackOffset(index, RowStride, TrackListLayout.RowHeight, viewport, contentHeight, IsEditing)
            : Math.Clamp(_restorePlayerOffset.GetValueOrDefault(), 0, Math.Max(0, contentHeight - viewport));

        // Wait for the native scroll content to include any new space after the last row.
        if (offset > 0 && _queueScroll.MeasuredContentHeight + 1 < offset + viewport) return;

        if (QueueViewport.NeedsPosition(_queueScroll.ScrollY, offset))
        {
            if (ActiveQueueInteraction is not null && CanFollowTrack) _returnScrollAttempts++;
            _ = ApplyQueuePositionAsync(offset);
            return;
        }
        _followingTrack = false;
        _restorePlayerOffset = null;
        _switchingViewport = false;
        if (ActiveQueueInteraction is not null && CanFollowTrack) ClearQueueInteraction();
    }

    private async Task ApplyQueuePositionAsync(double offset)
    {
        _programmaticOffset = offset;
        _programmaticScroll = true;
        try { await _queueScroll.ScrollToAsync(0, offset, animated: false); }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            _programmaticScroll = false;
            // Avoid a tight dispatch loop if the native scroll is clamped or
            // not laid out yet. An idle timer or size event will retry.
            if (!QueueViewport.NeedsPosition(_queueScroll.ScrollY, offset)) ScheduleQueuePosition();
        }
    }
}
