using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private DeckView? _leavingDeck;
    private DeckSlide? _deckEntrance;
    private DeckSlide? _deckExit;
    private DeckSlide? _deckExitReady;
#if WINDOWS
    private bool _deckLayoutQueued;
#endif
    private PlayingTrack? _waitingForOverviewCollapse;
    private bool _playheadsAnimating;
    private bool _queueAnimating;
    private bool _uiClockActive;
    private bool _uiFramesSuspended;
    private PlayingTrack? _latestCurrent;
    private PlayingTrack? _latestIncoming, _latestPrepared;
    private bool _latestCanSeek;
    private bool _latestOverview;

    /// <summary>Starts both playhead animation and spectrum rendering on the same display clock.</summary>
    public void StartPlaybackVisuals(Func<ISpectrumSource?> getSpectrum)
    {
        SetPlayheadAnimation(Panel is null);
        Spectrum.Start(getSpectrum);
    }

    public void StopPlaybackVisuals()
    {
        Spectrum.Stop();
        SetPlayheadAnimation(false);
    }

    private void SetPlayheadAnimation(bool enabled)
    {
        CurrentDeck.SetPlayheadAnimation(enabled);
        IncomingDeck.SetPlayheadAnimation(enabled && !_latestPrepared.HasValue);
        _playheadsAnimating = enabled;
        SyncUiFrames();
    }

    public void SnapPlayheadsOnNextPosition()
    {
        CurrentDeck.SnapOnNextPosition();
        IncomingDeck.SnapOnNextPosition();
    }

    public void RestartDisplayClock()
    {
        _uiFramesSuspended = false;
#if LAVPULSE_SHARED_OVERLAY_EXIT
        SetSharedExitClock(true);
#endif
#if LAVPULSE_NEXT_SHARED_UI
        _notificationHost?.PauseDisplayFrames(false);
#endif
        SyncUiFrames();
        Spectrum.RestartDisplayClock();
    }

    private void SyncUiFrames()
    {
        UpdateOverlayBackdropTarget();
        if (_uiFramesSuspended && BackdropNeedsFrames) FinishOverlayBackdrop();
        if (_uiFramesSuspended && (_detailMotion is not null || _storageChart?.NeedsFrames == true || _feedbackMenu?.NeedsFrames == true))
            FinishDetailFrames();
#if LAVPULSE_NEXT_SHARED_UI
        bool notificationFrames = _notificationHost?.NeedsDisplayFrames == true;
#else
        const bool notificationFrames = false;
#endif
        bool needed = !_uiFramesSuspended && (BackdropNeedsFrames || notificationFrames || _overlayReveal is not null || _detailMotion is not null || _storageChart?.NeedsFrames == true ||
            _feedbackMenu?.NeedsFrames == true ||
#if LAVPULSE_OWNED_WORKSPACE
            _sharedOverlayReveal is not null ||
#endif
#if LAVPULSE_SHARED_OVERLAY_EXIT
            _sharedOverlayHost?.NeedsExitFrames == true ||
#endif
            (Panel switch
        {
            TrackLibraryPanel library => library.NeedsScanFrames,
            null => _queueAnimating || _deckEntrance is not null || _deckExit is not null ||
                _waitingForOverviewCollapse is not null ||
                (!_queue.IsEditing && (_playheadsAnimating || CurrentDeck.IsScrubbing || IncomingDeck.IsScrubbing ||
                    CurrentDeck.IsOverviewAnimating || IncomingDeck.IsOverviewAnimating)),
            _ => false
        }));
        if (_uiClockActive == needed) return;
        _uiClockActive = needed;
        Spectrum.SetUiCallback(this, needed ? DrawUiFrame : null);
    }

    private void DrawUiFrame(double time)
    {
        try { DrawUiFrameCore(time); }
        catch (Exception ex)
        {
            PlaybackUiDiagnostics.RecordFailure("display.callback", ex);
#if ANDROID
            global::Android.Util.Log.Error("LavPulse.Deck", "Display callback failed: " + ex);
#endif
            throw;
        }
    }

    private void DrawUiFrameCore(double time)
    {
        AdvanceOverlayBackdrop(time);
#if LAVPULSE_NEXT_SHARED_UI
        _notificationHost?.AdvanceDisplayFrame(time);
#endif
        AdvanceOverlayReveal(time);
#if LAVPULSE_OWNED_WORKSPACE
        AdvanceSharedOverlayReveal(time);
#endif
#if LAVPULSE_SHARED_OVERLAY_EXIT
        AdvanceSharedExit(time);
#endif
        AdvanceDetailFrames(time);
        if (Panel is TrackLibraryPanel library)
        {
            library.DrawScanFrame(time);
            SyncUiFrames();
            return;
        }
        if (Panel is not null) { SyncUiFrames(); return; }
        if (_queueAnimating) _queue.DrawFrame(time);
        if (_deckEntrance is { } entrance && entrance.Advance(time))
        {
            _deckEntrance = null;
            TraceDeckTransition("incoming: animation completed");
        }
        if (_deckExit is { } exit && !ReferenceEquals(_deckExitReady, exit) && exit.Advance(time))
            _deckExitReady = exit;
        if (!_queue.IsEditing)
        {
            CurrentDeck.AdvanceOverview(time);
            IncomingDeck.AdvanceOverview(time);
            // The second deck enters only after the active deck's lower waveform is fully collapsed.
            ScheduleDeckLayoutCommit();
            if (_playheadsAnimating)
            {
                double now = DeckPlayhead.Now;
                CurrentDeck.DrawPlayhead(now);
                if (!ReferenceEquals(IncomingDeck, _leavingDeck)) IncomingDeck.DrawPlayhead(now);
            }
            CurrentDeck.DrawScrubFrame();
            if (!ReferenceEquals(IncomingDeck, _leavingDeck)) IncomingDeck.DrawScrubFrame();
        }
        SyncUiFrames();
    }

    private void ScheduleDeckLayoutCommit()
    {
        if (_deckExitReady is null && (_waitingForOverviewCollapse is null || !CurrentDeck.IsOverviewCollapsed))
            return;
#if WINDOWS
        // CompositionTarget.Rendering must not change the visual tree or
        // reveal a newly bound GraphicsView while WinUI is composing a frame.
        // MAUI's Windows dispatcher queues this work on DispatcherQueue.
        if (_deckLayoutQueued) return;
        _deckLayoutQueued = true;
        if (!Dispatcher.Dispatch(() =>
        {
            _deckLayoutQueued = false;
            CommitDeckLayout();
        })) _deckLayoutQueued = false;
#else
        CommitDeckLayout();
#endif
    }

    private void CommitDeckLayout()
    {
        if (_uiFramesSuspended || Panel is not null || _queue.IsEditing) return;
        if (_deckExitReady is { } exit && ReferenceEquals(_deckExit, exit))
        {
            TraceDeckTransition("outgoing: commit completed exit");
            CompleteDeckExit(exit.Deck);
            CurrentDeck.Show(_latestCurrent, _latestCanSeek, _latestOverview, animateOverview: true);
        }
        if (_waitingForOverviewCollapse is { } waiting && CurrentDeck.IsOverviewCollapsed)
        {
            _waitingForOverviewCollapse = null;
            if (_latestIncoming is { } expected && ReferenceEquals(expected.Track, waiting.Track))
            {
                TraceDeckTransition("incoming: overview collapsed, committing layout");
                ShowEnteringDeck(expected);
            }
        }
        SyncUiFrames();
    }

    /// <summary>Moves physical deck views without replacing the outgoing waveform during its exit.</summary>
    public void ShowDecks(QueueSnapshot snapshot, bool canSeek, bool showOverview) =>
        ShowDecks(snapshot, canSeek, showOverview, null);

    public void ShowDecks(QueueSnapshot snapshot, bool canSeek, bool showOverview, PlayingTrack? prepared)
    {
        _latestPrepared = snapshot.Incoming is null ? prepared : null;
        RememberDecks(snapshot, canSeek, showOverview);
        if (snapshot.Incoming is null && prepared is null) _queue.ClearPreparedCover();
        if (_queue.IsEditing) return;
        if (snapshot.Current is { } current && CurrentDeck.DisplayedTrack is { } previous && !ReferenceEquals(previous, current.Track))
        {
            // A very short audio mix can complete before the collapse: never hide the new current track.
            _waitingForOverviewCollapse = null;
            ShowEnteringDeck(current);
            (CurrentDeck, IncomingDeck) = (IncomingDeck, CurrentDeck);
            IncomingDeck.FreezeForExit();
            _leavingDeck = IncomingDeck;
            // Hold the layout until the visual collapse is complete. A height
            // change here would resize the queue and both waveforms on every tick.
            if (ReferenceEquals(_deckEntrance?.Deck, IncomingDeck)) _deckEntrance = null;
            _deckExitReady = null;
            _deckExit = new(IncomingDeck, -12, 0, .98, PlayerMotion.TrackHandoffSeconds, collapse: true);
            SyncUiFrames();
        }

        CurrentDeck.SetPlayheadAnimation(_playheadsAnimating);
        IncomingDeck.SetPlayheadAnimation(_playheadsAnimating && !_latestPrepared.HasValue);
        CurrentDeck.Show(snapshot.Current, canSeek && _leavingDeck is null, showOverview && _leavingDeck is null,
            animateOverview: true);
        if (snapshot.Incoming is { } incoming)
        {
            if (_leavingDeck is null && !ReferenceEquals(IncomingDeck.DisplayedTrack, incoming.Track) &&
                !CurrentDeck.IsOverviewCollapsed)
            {
                // Queue the next deck while the lower progress waveform folds away.
                _waitingForOverviewCollapse = incoming;
                IncomingDeck.Show(null, false, showOverview: false);
                SyncUiFrames();
            }
            else
            {
                _waitingForOverviewCollapse = null;
                ShowEnteringDeck(incoming);
            }
        }
        else
        {
            _waitingForOverviewCollapse = null;
            if (_leavingDeck is null)
            {
                if (ReferenceEquals(_deckEntrance?.Deck, IncomingDeck)) _deckEntrance = null;
                IncomingDeck.TranslationY = 0;
                IncomingDeck.Opacity = IncomingDeck.Scale = 1;
                IncomingDeck.Show(_latestPrepared, canSeek && _latestPrepared.HasValue,
                    showOverview: _latestPrepared.HasValue);
            }
        }
        SyncDeckSpacing();
    }

    private void ShowEnteringDeck(PlayingTrack track)
    {
        if (_leavingDeck is { } previous)
        {
            CompleteDeckExit(previous);
        }
        var entering = IncomingDeck;
        bool firstFrame = !ReferenceEquals(entering.DisplayedTrack, track.Track);
        if (firstFrame)
        {
            TraceDeckTransition("incoming: prepare visual slot");
            entering.TranslationY = 16;
            entering.Opacity = 0;
            entering.Scale = .98;
        }
        entering.Show(track, false, showOverview: false);
        if (firstFrame) TraceDeckTransition("incoming: waveform and controls bound");
        SyncDeckSpacing();
        if (firstFrame)
        {
            if (_deckEntrance is { } previousEntrance && !ReferenceEquals(previousEntrance.Deck, entering))
            {
                previousEntrance.Deck.TranslationY = 0;
                previousEntrance.Deck.Opacity = previousEntrance.Deck.Scale = 1;
            }
            _deckEntrance = new(entering, 0, 1, 1, PlayerMotion.TrackHandoffSeconds);
            TraceDeckTransition("incoming: animation scheduled");
            SyncUiFrames();
        }
    }

    private void CompleteDeckExit(DeckView deck)
    {
        _deckExit = null;
        _deckExitReady = null;
        _leavingDeck = null;
        deck.Show(null, false, showOverview: false);
        deck.TranslationX = deck.TranslationY = 0;
        deck.Clip = null;
        deck.Opacity = deck.Scale = 1;
        Grid.SetRow(CurrentDeck, 0);
        Grid.SetRow(IncomingDeck, 1);
        SyncDeckSpacing();
    }

    private void SyncDeckSpacing()
    {
        double spacing = CurrentDeck.IsVisible && IncomingDeck.IsVisible ? 8 : 0;
        if (_decks.RowSpacing != spacing) _decks.RowSpacing = spacing;
    }

    /// <summary>Prepares the hidden artwork card for the already loaded next track.</summary>
    public void PrepareNextCover(CachedTrack track) => _queue.PrepareNextCover(track);

    private static void TraceDeckTransition(string message)
    {
        PlaybackUiDiagnostics.Record("Deck", message);
#if ANDROID
        global::Android.Util.Log.Info("LavPulse.Deck", message);
#endif
    }

    private sealed class DeckSlide(DeckView deck, double to, double toOpacity, double toScale, double duration, bool collapse = false)
    {
        private readonly double _from = deck.TranslationY;
#if !ANDROID && !WINDOWS
        private readonly double _height = Math.Max(0, deck.Height);
        private readonly Microsoft.Maui.Controls.Shapes.RectangleGeometry? _clip = collapse
            ? new Microsoft.Maui.Controls.Shapes.RectangleGeometry() : null;
#endif
        private readonly double _fromOpacity = deck.Opacity;
        private readonly double _fromScale = deck.Scale;
        private double? _start;
        public DeckView Deck { get; } = deck;

        public bool Advance(double time)
        {
            _start ??= time;
            double progress = Math.Clamp((time - _start.Value) / duration, 0, 1);
            double eased = PlayerMotion.Ease(progress);
            Deck.TranslationY = _from + (to - _from) * eased;
            // Windows and Android use a fixed-slot fade and translation.
#if !ANDROID && !WINDOWS
            if (collapse && _height > 0 && double.IsFinite(Deck.Width) && Deck.Width > 0)
            {
                double height = Math.Max(0, _height * (1 - eased));
                if (_clip is not null)
                {
                    _clip.Rect = new Rect(0, 0, Math.Max(0, Deck.Width), height);
                    if (!ReferenceEquals(Deck.Clip, _clip)) Deck.Clip = _clip;
                }
            }
#else
            _ = collapse;
#endif
            Deck.Opacity = _fromOpacity + (toOpacity - _fromOpacity) * eased;
            Deck.Scale = _fromScale + (toScale - _fromScale) * eased;
            return progress >= 1;
        }
    }

    public void ResetAnimations()
    {
        CancelPreviousHold();
        _uiFramesSuspended = true;
#if LAVPULSE_SHARED_OVERLAY_EXIT
        SetSharedExitClock(false);
#endif
        // Hiding the window must not leave a captured gesture or wheel active.
        if (_feedbackMenu is { } feedback)
        {
            feedback.StopInput();
            try { DismissFeedbackMenu(feedback); }
            catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        }
#if LAVPULSE_NEXT_SHARED_UI
        _notificationHost?.PauseDisplayFrames(true);
#endif
        FinishOverlayReveal();
#if LAVPULSE_OWNED_WORKSPACE
        FinishSharedOverlayReveal();
#endif
        FinishDetailFrames();
        Spectrum.Stop();
        SuspendPlayerAnimations();
    }

    /// <summary>Stops animations belonging to the player controls while a panel is open.</summary>
    public void SuspendPlayerAnimations()
    {
        SetPlayheadAnimation(false);
        ResetDeckMotion();
        _queue.Reset();
        SyncUiFrames();
    }

    private void ResetDeckMotion()
    {
        _waitingForOverviewCollapse = null;
        if (_leavingDeck is { } leaving) CompleteDeckExit(leaving);
        CurrentDeck.CancelScrub();
        IncomingDeck.CancelScrub();
        CurrentDeck.CancelOverviewAnimation();
        IncomingDeck.CancelOverviewAnimation();
        _deckEntrance = null;
        CurrentDeck.TranslationX = IncomingDeck.TranslationX = 0;
        CurrentDeck.TranslationY = IncomingDeck.TranslationY = 0;
        CurrentDeck.Clip = IncomingDeck.Clip = null;
        SyncDeckSpacing();
        CurrentDeck.Opacity = IncomingDeck.Opacity = 1;
        CurrentDeck.Scale = IncomingDeck.Scale = 1;
    }

    private void RememberDecks(QueueSnapshot snapshot, bool canSeek, bool showOverview)
    {
        _latestCurrent = snapshot.Current;
        _latestIncoming = snapshot.Incoming;
        _latestCanSeek = canSeek;
        _latestOverview = showOverview;
    }

    private void ShowDecksAtRest()
    {
        _waitingForOverviewCollapse = null;
        CurrentDeck.Show(_latestCurrent, _latestCanSeek, _latestOverview);
        IncomingDeck.Show(_latestIncoming ?? _latestPrepared, _latestIncoming is null && _latestPrepared.HasValue && _latestCanSeek,
            showOverview: _latestIncoming is null && _latestPrepared.HasValue);
        SyncDeckSpacing();
    }

    /// <summary>Restores the visible player straight to the mixer's latest position.</summary>
    public void ResumeAnimations(QueueSnapshot snapshot, bool canSeek, bool showOverview, bool animatePlayheads = false)
    {
        _latestPrepared = null;
        RememberDecks(snapshot, canSeek, showOverview);
        ShowDecksAtRest();
        _queue.ShowCurrent(snapshot.Current?.Track);
        if (snapshot.Incoming is { } incoming) _queue.ShowIncoming(incoming.Track);
        _queue.ResumeAnimations();
        SetPlayheadAnimation(animatePlayheads);
    }
}

