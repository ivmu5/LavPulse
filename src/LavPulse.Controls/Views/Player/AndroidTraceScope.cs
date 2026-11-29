#if ANDROID && LAVPULSE_PERF_TRACE
using Trace = global::Android.OS.Trace;

namespace Laveyana.LavPulse.Diagnostics;

// The work enclosed by a scope runs synchronously on the same thread.
internal readonly struct AndroidTraceScope : IDisposable
{
    private readonly bool _active;

    public AndroidTraceScope(string name)
    {
        _active = OperatingSystem.IsAndroidVersionAtLeast(29) && Trace.IsEnabled;
        if (_active) Trace.BeginSection(name);
    }

    public void Dispose()
    {
        if (_active) Trace.EndSection();
    }
}
#endif
