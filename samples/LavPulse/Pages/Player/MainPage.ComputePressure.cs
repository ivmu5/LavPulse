using System.Diagnostics;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private Task _computePressureWorker = Task.CompletedTask;

    // Temporary calibration-only opt-in. The normal Auto mode uses the
    // conservative processor/playback policy until native acceptance.
    private readonly bool _experimentalComputePressure =
        AppContext.TryGetSwitch("LavPulse.Experimental.AdaptiveComputePressure", out bool enabled) && enabled;

    // Independent of report settings and UI refresh. No audio callback or
    // dispatcher timer runs the process sampling or admission decisions.
    private async Task MonitorComputePressureAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        long stamp = 0, revision = -1, late = 0, starved = 0;
        TimeSpan? previousCpu = null;
        bool cpuSupported = true;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var policy = _library.ComputePressureSnapshot();
                if (!policy.Automatic || policy.Ceiling == 1 ||
                    (!policy.Demand && policy.Limit == policy.Ceiling))
                {
                    stamp = 0;
                    previousCpu = null;
                    continue;
                }

                long now = Stopwatch.GetTimestamp();
                long nextLate = _playback.ComputeLateBlocks;
                long nextStarved = _playback.PcmPrefetch.StarvedReads;
                TimeSpan? cpuTime = null;
                if (cpuSupported)
                {
                    try
                    {
                        using var process = Process.GetCurrentProcess();
                        cpuTime = process.TotalProcessorTime;
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or
                        System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException)
                    {
                        // Unsupported platform: use audio pressure only.
                        cpuSupported = false;
                    }
                }

                double elapsed = stamp == 0 ? 0 : Stopwatch.GetElapsedTime(stamp, now).TotalSeconds;
                bool valid = revision == policy.Revision && elapsed >= 1 && elapsed <= 8;
                double? cpu = valid && cpuTime is { } current && previousCpu is { } previous && current >= previous
                    ? Math.Clamp((current - previous).TotalSeconds * 100 / (elapsed * Environment.ProcessorCount), 0, 100)
                    : null;
                bool audioPressure = valid && policy.Playing &&
                    (nextLate >= late && nextLate - late >= 2 || nextStarved > starved);
                // No demand means it is safe to remove a stale reduction even
                // without a valid sample. The policy rechecks demand under lock.
                var (before, after) = _library.ObserveComputePressure(policy.Revision, cpu, audioPressure,
                    valid || !policy.Demand);
                stamp = now;
                revision = policy.Revision;
                previousCpu = cpuTime;
                late = nextLate;
                starved = nextStarved;
                if (before != after && _diagnostics.IsEnabled(DiagnosticCategory.System, DiagnosticLevel.Extended))
                    _diagnostics.Record(DiagnosticCategory.System, "compute.pressure-adjusted",
                        value: before, secondary: after, level: DiagnosticLevel.Extended, metrics: new()
                        {
                            ["cpuPercent"] = cpu ?? -1, ["audioPressure"] = audioPressure ? 1 : 0,
                            ["playing"] = policy.Playing ? 1 : 0, ["ceiling"] = policy.Ceiling
                        });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
