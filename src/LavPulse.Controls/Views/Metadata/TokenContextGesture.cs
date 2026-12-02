namespace Laveyana.LavPulse.Controls;

internal static class TokenContextGesture
{
    internal static void Attach(View view, Func<Task> open)
    {
#if !ANDROID
        var secondary = new TapGestureRecognizer { Buttons = ButtonsMask.Secondary };
        secondary.Tapped += async (_, _) => await open();
        view.GestureRecognizers.Add(secondary);
#endif
#if ANDROID
        global::Android.Views.View? native = null;
        bool longClickable = false, contextClickable = false;
        void Hold(object? sender, global::Android.Views.View.LongClickEventArgs args)
        {
            args.Handled = true;
            _ = open();
        }
        void Context(object? sender, global::Android.Views.View.ContextClickEventArgs args)
        {
            args.Handled = true;
            _ = open();
        }
        void Detach()
        {
            if (native is null) return;
            native.LongClick -= Hold;
            native.ContextClick -= Context;
            native.LongClickable = longClickable;
            native.ContextClickable = contextClickable;
            native = null;
        }
        view.HandlerChanged += (_, _) =>
        {
            Detach();
            if (view.Handler?.PlatformView is not global::Android.Views.View source) return;
            native = source;
            longClickable = native.LongClickable;
            contextClickable = native.ContextClickable;
            native.LongClickable = native.ContextClickable = true;
            native.LongClick += Hold;
            native.ContextClick += Context;
        };
        view.HandlerChanging += (_, _) => Detach();
#elif IOS || MACCATALYST
        global::UIKit.UILongPressGestureRecognizer? hold = null;
        view.HandlerChanged += (_, _) =>
        {
            if (view.Handler?.PlatformView is not global::UIKit.UIView native) return;
            hold = new global::UIKit.UILongPressGestureRecognizer(gesture =>
            {
                if (gesture.State == global::UIKit.UIGestureRecognizerState.Began) _ = open();
            }) { MinimumPressDuration = .55, CancelsTouchesInView = true };
            native.AddGestureRecognizer(hold);
        };
        view.HandlerChanging += (_, args) =>
        {
            if (args.OldHandler?.PlatformView is global::UIKit.UIView native && hold is not null)
            { native.RemoveGestureRecognizer(hold); hold.Dispose(); hold = null; }
        };
#endif
    }
}
