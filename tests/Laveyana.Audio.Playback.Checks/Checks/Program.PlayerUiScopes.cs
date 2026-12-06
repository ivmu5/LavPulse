#if LAVEYANA_SHARED_UI
using Laveyana.LavPulse;
using Laveyana.Maui.UI.Core;
using Microsoft.Extensions.DependencyInjection;

internal static partial class Program
{
    private static async Task CheckPlayerUiScopesAsync()
    {
        var factory = new CountingPlayerScopeFactory();
        var owner = new PlayerUiScopes(new UiScopeFactory(factory));
        var first = owner.OpenWindow();
        var second = owner.OpenWindow();
        Require(factory.Created == 3, "Windows must share one application scope.");
        Require(first.Scope.Kind == UiScopeKind.Window && second.Scope.Kind == UiScopeKind.Window,
            "Player scopes must represent windows.");
        var firstToken = first.Scope.Stopping;
        var secondToken = second.Scope.Stopping;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(firstToken);
        await Task.WhenAll(first.DisposeAsync().AsTask(), first.DisposeAsync().AsTask());
        Require(firstToken.IsCancellationRequested && linked.IsCancellationRequested &&
            !secondToken.IsCancellationRequested && factory.Disposed.SequenceEqual(new[] { 2 }),
            "Closing one window must stop its work only and release its scope exactly once.");
        await second.DisposeAsync();
        Require(factory.Disposed.SequenceEqual(new[] { 2, 3, 1 }),
            "The application scope must close after the final window.");

        var reopened = owner.OpenWindow();
        Require(factory.Created == 5 && !reopened.Scope.Stopping.IsCancellationRequested,
            "Reopening must create a fresh application and window scope.");
        factory.FailDisposalId = 5;
        bool failure = false;
        try { await reopened.DisposeAsync(); }
        catch (AggregateException) { failure = true; }
        Require(failure && factory.Disposed.SequenceEqual(new[] { 2, 3, 1, 5, 4 }),
            "A failed child disposal must still release its application scope.");
        factory.FailDisposalId = 0;
        var recovered = owner.OpenWindow();
        await recovered.DisposeAsync();
        Require(factory.Created == 7 && factory.Disposed.SequenceEqual(new[] { 2, 3, 1, 5, 4, 7, 6 }),
            "The scope owner must recover after a teardown failure.");
        Console.WriteLine("OK: shared UI application/window ownership and shutdown.");
    }

    private sealed class CountingPlayerScopeFactory : IServiceScopeFactory
    {
        internal int Created { get; private set; }
        internal List<int> Disposed { get; } = new();
        internal int FailDisposalId { get; set; }
        public IServiceScope CreateScope() => new Scope(this, ++Created);

        private sealed class Scope(CountingPlayerScopeFactory owner, int id) : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;
            public object? GetService(Type serviceType) => null;
            public void Dispose()
            {
                owner.Disposed.Add(id);
                if (owner.FailDisposalId == id)
                    throw new InvalidOperationException("Injected scope disposal failure.");
            }
        }
    }
}
#endif
