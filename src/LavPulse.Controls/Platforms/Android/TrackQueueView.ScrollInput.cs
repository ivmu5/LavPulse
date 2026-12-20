using System.Diagnostics;
using Android.Views;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private readonly int[] _queueScreenLocation = new int[2];

    // The existing activity observes dispatch before child views consume input.
    // No interception or change to the native scrolling/gesture pipeline.
    internal void ObserveAndroidQueueTouch(MotionEvent motion)
    {
        switch (motion.ActionMasked)
        {
            case MotionEventActions.Down:
                ResetQueueInput();
                if (!CanObserveQueueInput || _queueScroll.ScrollHost.Handler?.PlatformView is not Android.Views.View native ||
                    !native.IsShown) return;
                native.GetLocationOnScreen(_queueScreenLocation);
                float x = motion.RawX - _queueScreenLocation[0], y = motion.RawY - _queueScreenLocation[1];
                if (x >= 0 && x < native.Width && y >= 0 && y < native.Height)
                {
                    _queueScrollEvidence = Stopwatch.GetTimestamp();
                    SetQueueInputPresence(false, true);
                }
                break;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                if (!_queueInputHeld) return;
                _queueScrollEvidence = Stopwatch.GetTimestamp();
                SetQueueInputPresence(false, false);
                break;
        }
    }
}
