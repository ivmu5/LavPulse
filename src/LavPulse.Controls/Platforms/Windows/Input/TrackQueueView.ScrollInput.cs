using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Laveyana.LavPulse.Controls;

internal sealed partial class TrackQueueView
{
    private ScrollViewer? _nativeQueueInput;

    private void ConfigureWindowsQueueInput()
    {
        _queueScroll.ScrollHost.HandlerChanged += (_, _) => AttachWindowsQueueInput();
        Loaded += (_, _) => AttachWindowsQueueInput();
        Unloaded += (_, _) => DetachWindowsQueueInput();
        AttachWindowsQueueInput();
    }

    private void AttachWindowsQueueInput()
    {
        var native = _queueScroll.ScrollHost.Handler?.PlatformView as ScrollViewer;
        if (ReferenceEquals(native, _nativeQueueInput)) return;
        DetachWindowsQueueInput();
        if (native is null) return;
        _nativeQueueInput = native;
        native.PointerEntered += OnQueuePointerEntered;
        native.PointerExited += OnQueuePointerExited;
        native.AddHandler(UIElement.PointerMovedEvent, (PointerEventHandler)OnQueuePointerMoved, true);
        native.AddHandler(UIElement.PointerPressedEvent, (PointerEventHandler)OnQueuePointerPressed, true);
        native.AddHandler(UIElement.PointerReleasedEvent, (PointerEventHandler)OnQueuePointerReleased, true);
        native.AddHandler(UIElement.PointerCanceledEvent, (PointerEventHandler)OnQueuePointerReleased, true);
        native.AddHandler(UIElement.PointerCaptureLostEvent, (PointerEventHandler)OnQueuePointerReleased, true);
        native.AddHandler(UIElement.PointerWheelChangedEvent, (PointerEventHandler)OnQueueWheel, true);
        native.PreviewKeyDown += OnQueueScrollKey;
    }

    private void DetachWindowsQueueInput()
    {
        if (_nativeQueueInput is not { } native) return;
        _nativeQueueInput = null;
        native.PointerEntered -= OnQueuePointerEntered;
        native.PointerExited -= OnQueuePointerExited;
        native.RemoveHandler(UIElement.PointerMovedEvent, (PointerEventHandler)OnQueuePointerMoved);
        native.RemoveHandler(UIElement.PointerPressedEvent, (PointerEventHandler)OnQueuePointerPressed);
        native.RemoveHandler(UIElement.PointerReleasedEvent, (PointerEventHandler)OnQueuePointerReleased);
        native.RemoveHandler(UIElement.PointerCanceledEvent, (PointerEventHandler)OnQueuePointerReleased);
        native.RemoveHandler(UIElement.PointerCaptureLostEvent, (PointerEventHandler)OnQueuePointerReleased);
        native.RemoveHandler(UIElement.PointerWheelChangedEvent, (PointerEventHandler)OnQueueWheel);
        native.PreviewKeyDown -= OnQueueScrollKey;
        ResetQueueInput();
    }

    private bool IsInsideQueue(PointerRoutedEventArgs args)
    {
        if (_nativeQueueInput is not { } native || !CanObserveQueueInput) return false;
        var point = args.GetCurrentPoint(native).Position;
        return point.X >= 0 && point.X < native.ActualWidth && point.Y >= 0 && point.Y < native.ActualHeight;
    }

    private void OnQueuePointerEntered(object sender, PointerRoutedEventArgs args) => OnQueuePointerMoved(sender, args);
    private void OnQueuePointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !IsInsideQueue(args))
        {
            bool held = _queueInputHeld && _nativeQueueInput is { } native &&
                args.GetCurrentPoint(native).Properties.IsLeftButtonPressed;
            SetQueueInputPresence(false, held);
        }
    }

    private void OnQueuePointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            bool held = _queueInputHeld && _nativeQueueInput is { } native &&
                args.GetCurrentPoint(native).Properties.IsLeftButtonPressed;
            if (_queueInputHeld && !held) _queueScrollEvidence = Stopwatch.GetTimestamp();
            SetQueueInputPresence(IsInsideQueue(args), held);
        }
    }

    private void OnQueuePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!IsInsideQueue(args) || _nativeQueueInput is not { } native) return;
        var point = args.GetCurrentPoint(native);
        bool mouse = args.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        if (mouse && !point.Properties.IsLeftButtonPressed) return;
        _queueScrollEvidence = Stopwatch.GetTimestamp();
        SetQueueInputPresence(mouse, true);
    }

    private void OnQueuePointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!_queueInputHeld) return;
        _queueScrollEvidence = Stopwatch.GetTimestamp();
        SetQueueInputPresence(args.Pointer.PointerDeviceType == PointerDeviceType.Mouse && IsInsideQueue(args), false);
    }

    private void OnQueueWheel(object sender, PointerRoutedEventArgs args)
    {
        if (!IsInsideQueue(args)) return;
        _queueScrollEvidence = Stopwatch.GetTimestamp();
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
            SetQueueInputPresence(true, _queueInputHeld);
    }

    private void OnQueueScrollKey(object sender, KeyRoutedEventArgs args)
    {
        if (CanObserveQueueInput && args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown
            or VirtualKey.Home or VirtualKey.End or VirtualKey.Space)
            _queueScrollEvidence = Stopwatch.GetTimestamp();
    }
}
