using NativeView = global::Android.Views.View;
using MotionAction = global::Android.Views.MotionEventActions;
using ViewConfiguration = global::Android.Views.ViewConfiguration;

namespace Laveyana.LavPulse.Controls;

internal partial class TrackListRow
{
    // One listener owns both horizontal swipe and native long-click.
    // Use screen-space deltas, because the foreground itself translates.
    static partial void AttachAndroidGestures(View view, Func<object?> item, Func<bool> enabled,
        Action<GestureStatus,double,double> pan, Action tap, Action<Point?> hold)
    {
        NativeView? attached = null;
        object? pressedItem = null;
        Point down = default;
        double density = 1, threshold = 12;
        bool tracking = false, captured = false, suppress = false, interceptHeld = false;
        bool wasClickable = false, wasLongClickable = false, wasContextClickable = false;
        int[] location = new int[2];

        void Intercept(NativeView native, bool disallow)
        {
            if (interceptHeld == disallow) return;
            interceptHeld = disallow;
            native.Parent?.RequestDisallowInterceptTouchEvent(disallow);
        }

        void Cancel(NativeView native)
        {
            if (captured) pan(GestureStatus.Canceled, 0, 0);
            captured = tracking = false;
            pressedItem = null;
            native.CancelLongPress();
            native.Pressed = false;
            Intercept(native, false);
        }

        void Touch(object? sender, NativeView.TouchEventArgs args)
        {
            if (sender is not NativeView native || args.Event is not { } motion) return;
            args.Handled = false;
            switch (motion.ActionMasked)
            {
                case MotionAction.Down:
                    Cancel(native);
                    suppress = false;
                    if ((motion.ButtonState & global::Android.Views.MotionEventButtonState.Secondary) != 0) return;
                    if (item() is not { } current) return;
                    density = Math.Max(.1, native.Resources?.DisplayMetrics?.Density ?? 1);
                    threshold = Math.Max(12, (ViewConfiguration.Get(native.Context!)?.ScaledTouchSlop ?? 12) / density);
                    pressedItem = current;
                    down = new Point(motion.RawX, motion.RawY);
                    tracking = true;
                    // Give the child the first movement; immediately hand a
                    // vertical gesture back to the native ScrollView.
                    Intercept(native, enabled());
                    break;

                case MotionAction.Move:
                    if (!tracking) { args.Handled = suppress; return; }
                    if ((captured && !enabled()) || !ReferenceEquals(pressedItem, item()))
                    {
                        suppress = true;
                        Cancel(native);
                        args.Handled = suppress;
                        return;
                    }
                    double x = (motion.RawX - down.X) / density;
                    double y = (motion.RawY - down.Y) / density;
                    if (!captured)
                    {
                        switch (TrackListLayout.ClassifyTouch(x, y, threshold))
                        {
                            case ListTouchIntent.Pending: return;
                            case ListTouchIntent.Vertical:
                                suppress = true;
                                Cancel(native);
                                return;
                        }
                        if (!enabled())
                        {
                            suppress = true;
                            Cancel(native);
                            return;
                        }
                        captured = suppress = true;
                        native.CancelLongPress();
                        native.Pressed = false;
                        pan(GestureStatus.Started, 0, 0);
                    }
                    pan(GestureStatus.Running, x, y);
                    args.Handled = true;
                    break;

                case MotionAction.Up:
                    bool sameItem = ReferenceEquals(pressedItem, item());
                    bool complete = captured && enabled() && sameItem;
                    bool click = tracking && !captured && !suppress && sameItem &&
                        TrackListLayout.ClassifyTouch((motion.RawX - down.X) / density,
                            (motion.RawY - down.Y) / density, threshold) == ListTouchIntent.Pending;
                    bool wasCaptured = captured;
                    bool hadTouch = tracking || suppress;
                    captured = tracking = false;
                    pressedItem = null;
                    Intercept(native, false);
                    if (wasCaptured)
                    {
                        native.CancelLongPress();
                        native.Pressed = false;
                        if (complete)
                        {
                            pan(GestureStatus.Running, (motion.RawX - down.X) / density, (motion.RawY - down.Y) / density);
                            pan(GestureStatus.Completed, 0, 0);
                        }
                        else pan(GestureStatus.Canceled, 0, 0);
                    }
                    args.Handled = hadTouch;
                    suppress = false;
                    if (hadTouch)
                    {
                        native.CancelLongPress();
                        native.Pressed = false;
                        // Perform the native click only after checking that
                        // this is still the row touched on ACTION_DOWN.
                        if (click) native.PerformClick();
                    }
                    break;

                case MotionAction.PointerDown:
                case MotionAction.Cancel:
                    suppress |= tracking || captured;
                    Cancel(native);
                    args.Handled = suppress;
                    if (motion.ActionMasked == MotionAction.Cancel) suppress = false;
                    break;

                default:
                    args.Handled = suppress;
                    break;
            }
        }

        void Hold(object? sender, NativeView.LongClickEventArgs args)
        {
            if (sender is not NativeView native || !tracking || captured || !enabled() ||
                !ReferenceEquals(pressedItem, item())) return;
            args.Handled = true;
            var anchor = PlayerPoint(down);
            suppress = true;
            Cancel(native);
            native.Pressed = false;
            hold(anchor);
        }

        Point? PlayerPoint(Point screen)
        {
            if (FindPlayer(view)?.Handler?.PlatformView is not NativeView root) return null;
            root.GetLocationOnScreen(location);
            double rootDensity = Math.Max(.1, root.Resources?.DisplayMetrics?.Density ?? 1);
            return new Point((screen.X - location[0]) / rootDensity, (screen.Y - location[1]) / rootDensity);
        }

        void Context(object? sender, NativeView.ContextClickEventArgs args)
        {
            if (sender is not NativeView native || !enabled() || item() is null) return;
            args.Handled = true;
            Cancel(native);
            native.GetLocationOnScreen(location);
            // ContextClick identifies the view, but carries no pointer coordinates.
            hold(PlayerPoint(new Point(location[0] + native.Width / 2d, location[1] + native.Height / 2d)));
        }

        void Click(object? sender, EventArgs args)
        {
            if (!tracking && !captured && !suppress && item() is not null) tap();
        }

        void Detach()
        {
            if (attached is not { } native) return;
            Cancel(native);
            suppress = false;
            native.Touch -= Touch;
            native.LongClick -= Hold;
            native.ContextClick -= Context;
            native.Click -= Click;
            native.Clickable = wasClickable;
            native.LongClickable = wasLongClickable;
            native.ContextClickable = wasContextClickable;
            attached = null;
        }

        void Attach()
        {
            if (view.Handler?.PlatformView is not NativeView native || ReferenceEquals(attached,native)) return;
            Detach();
            attached = native;
            wasClickable = native.Clickable;
            wasLongClickable = native.LongClickable;
            wasContextClickable = native.ContextClickable;
            native.Clickable = true;
            native.LongClickable = true;
            native.ContextClickable = true;
            native.Click += Click;
            native.LongClick += Hold;
            native.ContextClick += Context;
            native.Touch += Touch;
        }
        view.HandlerChanged += (_, _) => Attach();
        view.HandlerChanging += (_, _) => Detach();
        Attach();
    }
}
