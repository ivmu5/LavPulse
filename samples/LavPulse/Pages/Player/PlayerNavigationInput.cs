#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;

namespace Laveyana.LavPulse;

/// <summary>Routes native synchronous Back/Forward through the window's shared input layers.</summary>
/// <remarks>The managed application delegates all screen history to the coordinator; callbacks handle transient surfaces.</remarks>
internal sealed class PlayerNavigationInput : IDisposable
{
    private readonly IUiDispatcher _owner;
    private readonly CancellationToken _stopping;
    private readonly IDisposable[] _registrations;
    private int _routing, _disposed;
    private UiNavigationService? _coordinator;

    internal UiInputRouter Router { get; }

    internal PlayerNavigationInput(IUiDispatcher owner, CancellationToken stopping,
        Func<bool> available, Func<bool> dismissOverlay, Func<bool> dismissFocus,
        Func<bool> backFromChild, Func<bool> backFromPanel, Func<ValueTask<bool>>? forward,
        Func<bool>? dismissQueueTransient = null)
    {
        _owner = owner;
        _stopping = stopping;
        // Preserve the established player gesture policy: a held Back is still Back.
        // Home remains a separate managed command; do not jump across unsaved editors.
        Router = new UiNavigationConfigurationBuilder()
            .Input(bindings => bindings.DisableHold(UiInputGesture.MouseBack)
                .DisableHold(UiInputGesture.AltLeft))
            .Build().CreateInputRouter(owner);
        var registrations = new List<IDisposable>
        {
            Register(UiInputLayer.Overlay, UiInputAction.Back, dismissOverlay),
            Router.Register(UiInputLayer.Focus, (request, token) =>
            {
                if (Volatile.Read(ref _disposed) != 0 || _stopping.IsCancellationRequested || !available() || token.IsCancellationRequested)
                    return ValueTask.FromResult(new UiInputOutcome(UiInputStatus.Cancelled));
                return ValueTask.FromResult(new UiInputOutcome(request.Action == UiInputAction.Back &&
                    request.Source != UiInputSource.Control && dismissQueueTransient?.Invoke() == true
                    ? UiInputStatus.Handled : UiInputStatus.NotHandled));
            }),
            Register(UiInputLayer.Focus, UiInputAction.Back, dismissFocus),
            Register(UiInputLayer.NestedScope, UiInputAction.Back, backFromPanel),
            Register(UiInputLayer.NestedScope, UiInputAction.Back, backFromChild)
        };
        // Compatibility bridge tests may supply an independent Forward route;
        // the managed application registers none.
        if (forward is not null)
            registrations.Add(RegisterAsync(UiInputLayer.NestedScope, UiInputAction.Forward, forward));
        _registrations = registrations.ToArray();

        IDisposable Register(UiInputLayer layer, UiInputAction action, Func<bool> callback) =>
            RegisterAsync(layer, action, () => ValueTask.FromResult(callback()));

        IDisposable RegisterAsync(UiInputLayer layer, UiInputAction action, Func<ValueTask<bool>> callback) =>
            Router.Register(layer, async (input, token) =>
            {
                if (Volatile.Read(ref _disposed) != 0 || _stopping.IsCancellationRequested || !available() || token.IsCancellationRequested)
                    return new UiInputOutcome(UiInputStatus.Cancelled);
                if (input.Action != action) return new UiInputOutcome(UiInputStatus.NotHandled);
                bool handled = await callback().ConfigureAwait(false);
                return new UiInputOutcome(_stopping.IsCancellationRequested || token.IsCancellationRequested
                    ? UiInputStatus.Cancelled : handled ? UiInputStatus.Handled : UiInputStatus.NotHandled);
            });
    }

    // Production supplies the primary presenter; command-only mode is used by bridge tests.
    internal UiNavigationService AttachCoordinator(Func<UiNavigationScope, UiNavigationService> attach,
        UiNavigationScope? primary = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_coordinator is not null) throw new InvalidOperationException("The input coordinator is already attached.");
        var root = primary ?? new UiNavigationScope(new CommandOnlyPresenter(),
            new UiNavigationOptions { Mode = UiNavigationMode.Selection });
        try { return _coordinator = attach(root); }
        catch
        {
            root.RequestStop();
            throw;
        }
    }

    internal Task StopAsync() => _coordinator?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    private sealed class CommandOnlyPresenter : IUiNavigationPresenter
    {
        public ValueTask<IUiNavigationActivation> PrepareAsync(UiNavigationPresentation transition, CancellationToken token) =>
            ValueTask.FromException<IUiNavigationActivation>(
                new InvalidOperationException("The player visual presenter has not been migrated."));
    }

    internal bool TryRoute(UiInputAction action, UiInputSource source, UiInputGesture? gesture = null)
    {
        if (Volatile.Read(ref _disposed) != 0 || _stopping.IsCancellationRequested || _owner.IsDispatchRequired)
            return false;
        // The managed service owns admission and reentrancy for every source,
        // including requests from the synchronous Windows adapter.
        if (_coordinator is not null)
        {
            var managed = Router.RouteAsync(new(action, source) { Gesture = gesture }, _stopping);
            if (managed.IsCompletedSuccessfully) return Consume(managed.Result);
            _ = ObserveAsync(managed, releaseBridge: false);
            return true;
        }

        // Before coordinator attachment, guard the synchronous bridge itself.
        if (Interlocked.CompareExchange(ref _routing, 1, 0) != 0) return true;
        bool deferred = false;
        try
        {
            var route = Router.RouteAsync(new(action, source) { Gesture = gesture }, _stopping);
            if (route.IsCompletedSuccessfully) return Consume(route.Result);
            // Do not fall through to native Back while a request is still in flight.
            deferred = true;
            _ = ObserveAsync(route, releaseBridge: true);
            return true;
        }
        finally
        {
            if (!deferred) Volatile.Write(ref _routing, 0);
        }
    }

    private async Task ObserveAsync(ValueTask<UiInputOutcome> route, bool releaseBridge)
    {
        try { Consume(await route.ConfigureAwait(false)); }
        catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
        finally { if (releaseBridge) Volatile.Write(ref _routing, 0); }
    }

    private static bool Consume(UiInputOutcome outcome)
    {
        if (outcome.Error is { } error)
            System.Diagnostics.Debug.WriteLine($"LavPulse navigation input: {error.Message}");
        return outcome.Status != UiInputStatus.NotHandled;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _coordinator?.RequestStop();
        foreach (var registration in _registrations) registration.Dispose();
    }
}
#endif
