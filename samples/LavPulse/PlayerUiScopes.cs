#if LAVEYANA_SHARED_UI
using System;
using System.Threading;
using System.Threading.Tasks;
using Laveyana.Maui.UI.Core;

namespace Laveyana.LavPulse;

/// <summary>Owns one UI scope tree while at least one player window is alive.</summary>
internal sealed class PlayerUiScopes(UiScopeFactory factory)
{
    private readonly object _gate = new();
    private UiScope? _application;
    private int _windows;

    internal WindowLease OpenWindow()
    {
        lock (_gate)
        {
            var application = _application ??= factory.CreateApplication();
            try
            {
                var window = application.CreateChild(UiScopeKind.Window);
                _windows++;
                return new WindowLease(this, window);
            }
            catch
            {
                if (_windows == 0)
                {
                    _application = null;
                    _ = ObserveFailedOpenAsync(application);
                }
                throw;
            }
        }
    }

    private static async Task ObserveFailedOpenAsync(UiScope application)
    {
        try { await application.DisposeAsync().ConfigureAwait(false); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private async Task ReleaseAsync(UiScope window)
    {
        try
        {
            await window.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            UiScope? release = null;
            lock (_gate)
            {
                if (--_windows == 0)
                {
                    release = _application;
                    _application = null;
                }
            }
            if (release is not null)
                await release.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal sealed class WindowLease : IAsyncDisposable
    {
        private readonly Lazy<Task> _shutdown;

        internal WindowLease(PlayerUiScopes owner, UiScope scope)
        {
            Scope = scope;
            _shutdown = new(() => owner.ReleaseAsync(scope));
        }

        internal UiScope Scope { get; }

        public ValueTask DisposeAsync() => new(_shutdown.Value);
    }
}
#endif
