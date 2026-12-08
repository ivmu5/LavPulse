using NativeView = global::Android.Views.View;
using NativeViewParent = global::Android.Views.IViewParent;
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
        NativeViewParent? interceptParent = null;
        object? pressedItem = null;
        Point down = default;
        double density = 1, threshold = 12;
        bool tracking = false, captured = false, suppress = false;
        bool wasClickable = false, wasLongClickable = false, wasContextClickable = false;
        int[] location = new int[2];

        bool ResetTouch(NativeView native)
        {
            bool wasCaptured = captured;
            captured = tracking = false;
            pressedItem = null;
            // Return interception to the parent that granted it, even after reparenting.
            var parent = interceptParent;
            interceptParent = null;
            try
            {
                native.CancelLongPress();
                native.Pressed = false;
            }
            finally { parent?.RequestDisallowInterceptTouchEvent(false); }
            return wasCaptured;
        }

        void Cancel(NativeView native)
        {
            if (ResetTouch(native)) pan(GestureStatus.Canceled, 0, 0);
        }

        void Touch(object? sender, NativeView.TouchEventArgs args)
        {
            if (sender is not NativeView native || !ReferenceEquals(attached, native) || args.Event is not { } motion) return;
            args.Handled = false;
            switch (motion.ActionMasked)
            {
                case MotionAction.Down:
                    Cancel(native);
                    if (!ReferenceEquals(attached, native)) return;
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
                    if (enabled() && native.Parent is { } parent)
                    {
                        interceptParent = parent;
                        parent.RequestDisallowInterceptTouchEvent(true);
                    }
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
                        args.Handled = true;
                        pan(GestureStatus.Started, 0, 0);
                        if (!captured || !ReferenceEquals(attached, native)) return;
                    }
                    pan(GestureStatus.Running, x, y);
                    args.Handled = true;
                    break;

                case MotionAction.Up:
                    var expected = pressedItem;
                    bool sameItem = ReferenceEquals(expected, item());
                    bool complete = captured && enabled() && sameItem;
                    bool click = tracking && !captured && !suppress && sameItem &&
                        TrackListLayout.ClassifyTouch((motion.RawX - down.X) / density,
                            (motion.RawY - down.Y) / density, threshold) == ListTouchIntent.Pending;
                    bool hadTouch = tracking || suppress;
                    args.Handled = hadTouch;
                    suppress = false;
                    if (!hadTouch) return;
                    bool wasCaptured = ResetTouch(native);
                    if (wasCaptured)
                    {
                        if (complete)
                        {
                            pan(GestureStatus.Running, (motion.RawX - down.X) / density, (motion.RawY - down.Y) / density);
                            complete = ReferenceEquals(attached, native) && ReferenceEquals(expected, item()) && enabled();
                        }
                        pan(complete ? GestureStatus.Completed : GestureStatus.Canceled, 0, 0);
                    }
                    // Perform the native click only for the row touched on ACTION_DOWN.
                    if (click && ReferenceEquals(attached, native) && ReferenceEquals(expected, item()))
                        native.PerformClick();
                    break;

                case MotionAction.PointerDown:
                case MotionAction.Cancel:
                    suppress |= tracking || captured;
                    args.Handled = suppress;
                    if (motion.ActionMasked == MotionAction.Cancel) suppress = false;
                    Cancel(native);
                    break;

                default:
                    args.Handled = suppress;
                    break;
            }
        }

        void Hold(object? sender, NativeView.LongClickEventArgs args)
        {
            if (sender is not NativeView native || !ReferenceEquals(attached, native) || !tracking || captured || !enabled() ||
                !ReferenceEquals(pressedItem, item())) return;
            args.Handled = true;
            var anchor = PlayerPoint(down);
            suppress = true;
            Cancel(native);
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
            if (sender is not NativeView native || !ReferenceEquals(attached, native) || !enabled() || item() is not { } expected) return;
            args.Handled = true;
            Cancel(native);
            if (!ReferenceEquals(attached, native) || !ReferenceEquals(expected, item())) return;
            native.GetLocationOnScreen(location);
            // ContextClick identifies the view, but carries no pointer coordinates.
            hold(PlayerPoint(new Point(location[0] + native.Width / 2d, location[1] + native.Height / 2d)));
        }

        void Click(object? sender, EventArgs args)
        {
            if (sender is NativeView native && ReferenceEquals(native, attached) &&
                !tracking && !captured && !suppress && item() is not null) tap();
        }

        void Detach()
        {
            if (attached is not { } native) return;
            attached = null;
            suppress = false;
            native.Touch -= Touch;
            native.LongClick -= Hold;
            native.ContextClick -= Context;
            native.Click -= Click;
            bool wasCaptured;
            try { wasCaptured = ResetTouch(native); }
            finally
            {
                native.Clickable = wasClickable;
                native.LongClickable = wasLongClickable;
                native.ContextClickable = wasContextClickable;
            }
            if (wasCaptured) pan(GestureStatus.Canceled, 0, 0);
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
