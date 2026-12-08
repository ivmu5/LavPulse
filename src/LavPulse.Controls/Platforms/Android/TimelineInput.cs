using Android.Views;
using NativeView = Android.Views.View;

namespace Laveyana.LavPulse.Controls;

internal static partial class TimelineInput
{
    /// <summary>Uses local coordinates even when a touch moves beyond the waveform's bounds.</summary>
    public static void Attach(GraphicsView view, Func<PointF, bool> begin, Action<PointF> move, Action<PointF> end, Action cancel)
    {
        bool tracking = false;
        IViewParent? captureParent = null;

        PointF Position(NativeView native, MotionEvent motion)
        {
            float density = native.Resources?.DisplayMetrics?.Density ?? 1;
            if (!float.IsFinite(density) || density <= 0) density = 1;
            return new PointF(motion.GetX() / density, motion.GetY() / density);
        }

        void ReleaseParent()
        {
            var parent = captureParent;
            captureParent = null;
            parent?.RequestDisallowInterceptTouchEvent(false);
        }

        void Touch(object? sender, NativeView.TouchEventArgs args)
        {
            if (sender is not NativeView native || args.Event is not { } motion)
            {
                return;
            }

            switch (motion.ActionMasked)
            {
                case MotionEventActions.Down:
                    tracking = begin(Position(native, motion));
                    if (tracking)
                    {
                        captureParent = native.Parent;
                        captureParent?.RequestDisallowInterceptTouchEvent(true);
                    }
                    args.Handled = tracking;
                    break;
                case MotionEventActions.Move when tracking:
                    move(Position(native, motion));
                    args.Handled = true;
                    break;
                case MotionEventActions.Up when tracking:
                    tracking = false;
                    try { end(Position(native, motion)); }
                    finally
                    {
                        ReleaseParent();
                        args.Handled = true;
                    }
                    break;
                case MotionEventActions.Cancel or MotionEventActions.PointerDown when tracking:
                    tracking = false;
                    try { cancel(); }
                    finally
                    {
                        ReleaseParent();
                        args.Handled = true;
                    }
                    break;
            }
        }

        view.HandlerChanged += (_, _) =>
        {
            if (view.Handler?.PlatformView is NativeView native)
            {
                native.Touch += Touch;
            }
        };
        view.HandlerChanging += (_, args) =>
        {
            if (args.OldHandler?.PlatformView is NativeView native)
            {
                native.Touch -= Touch;
                tracking = false;
                try { cancel(); }
                finally { ReleaseParent(); }
            }
        };
    }
}
