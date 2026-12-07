#if LAVPULSE_SHARED_OVERLAY_EXIT
namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerView
{
    private const double SharedExitFadeSeconds = .15;
    private bool _sharedExitClockAttached;
#if WINDOWS
    private bool _sharedExitQueued;
    private double _sharedExitTimestamp;
    private long _sharedExitGeneration;
#endif

    private void SetSharedExitClock(bool enabled)
    {
        if (_sharedOverlayHost is not { } host || _sharedExitClockAttached == enabled) return;
        _sharedExitClockAttached = enabled;
        try
        {
            host.ConfigureExitFrames(enabled ? OnSharedExitDemandChanged : null);
        }
        catch (Exception failure)
        {
            _sharedExitClockAttached = false;
            System.Diagnostics.Debug.WriteLine(failure);
        }
#if WINDOWS
        ++_sharedExitGeneration;
#endif
        SyncUiFrames();
    }

    private void OnSharedExitDemandChanged()
    {
        // The host may be in a visual transaction here. Only update frame
        // demand; never call back into Show, Close or FinishExit.
#if WINDOWS
        ++_sharedExitGeneration;
#endif
        SyncUiFrames();
    }

    private void AdvanceSharedExit(double timestamp)
    {
        if (!_sharedExitClockAttached || _uiFramesSuspended ||
            _sharedOverlayHost is not { NeedsExitFrames: true } host) return;
#if WINDOWS
        // Final exit frame removes a visual tree node. Keep that operation
        // outside CompositionTarget.Rendering, as with deck layout commits.
        _sharedExitTimestamp = timestamp;
        if (_sharedExitQueued) return;
        _sharedExitQueued = true;
        long generation = _sharedExitGeneration;
        if (!Dispatcher.Dispatch(() =>
        {
            _sharedExitQueued = false;
            if (!_sharedExitClockAttached || _uiFramesSuspended ||
                generation != _sharedExitGeneration || !ReferenceEquals(_sharedOverlayHost, host)) return;
            host.AdvanceExitFrame(_sharedExitTimestamp);
        }))
            _sharedExitQueued = false;
#else
        host.AdvanceExitFrame(timestamp);
#endif
    }
}
#endif
