using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NativeControls = Microsoft.UI.Xaml.Controls;

namespace Laveyana.LavPulse;

/// <summary>Window-scoped DJ input; normal player and focus traversal retain their original shortcuts.</summary>
internal static class DjKeyboardInput
{
    internal static void Attach(Microsoft.Maui.Controls.Window window, MainPage page)
    {
        UIElement? root = null;
        bool disposed = false;

        KeyEventHandler down = (_, args) =>
        {
            if (args.Handled || !page.CanHandleDjKeys || IsTextInput(args.OriginalSource)) return;
            try
            {
                if (page.TryDjKeyDown(args.Key, args.KeyStatus.WasKeyDown)) args.Handled = true;
            }
            catch (Exception failure) { page.ReportDjKeyFailure(failure); }
        };
        KeyEventHandler up = (_, args) =>
        {
            try
            {
                // Release a captured arrow even if focus changed in the meantime.
                if (page.TryDjKeyUp(args.Key)) args.Handled = true;
            }
            catch (Exception failure) { page.ReportDjKeyFailure(failure); }
        };

        void Ensure(object? sender, EventArgs args)
        {
            if (disposed) return;
            var next = (window.Handler?.PlatformView as Microsoft.UI.Xaml.Window)?.Content as UIElement;
            if (ReferenceEquals(root, next)) return;
            Release();
            root = next;
            if (root is not null)
            {
                root.PreviewKeyDown += down;
                root.PreviewKeyUp += up;
            }
        }

        void Release()
        {
            page.CancelDjGestures();
            if (root is null) return;
            root.PreviewKeyDown -= down;
            root.PreviewKeyUp -= up;
            root = null;
        }

        void Deactivated(object? sender, EventArgs args) => page.CancelDjGestures();

        window.Created += Ensure;
        window.Activated += Ensure;
        window.Deactivated += Deactivated;
        window.Destroying += (_, _) =>
        {
            disposed = true;
            window.Created -= Ensure;
            window.Activated -= Ensure;
            window.Deactivated -= Deactivated;
            Release();
        };
    }

    private static bool IsTextInput(object? source)
    {
        for (var element = source as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is NativeControls.TextBox or NativeControls.PasswordBox or NativeControls.RichEditBox or NativeControls.ComboBox or NativeControls.AutoSuggestBox) return true;
        return false;
    }
}
