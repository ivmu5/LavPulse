namespace Laveyana.Audio.Analysis.Scheduling;

/// <summary>Coordinates the adaptive policy and shared compute scheduler under one control-plane gate.
/// The owner supplies bounded settings and pressure measurements; no device APIs are used.</summary>
public sealed class ComputeBudgetController
{
    private readonly object _gate = new();
    private readonly AdaptiveComputeBudget _policy;

    public ComputeBudgetController(int ceiling)
    {
        _policy = new(ceiling);
        Slots = new(_policy.Limit);
    }

    /// <summary>Use this scheduler to acquire leases; change its limit only through Configure/ObservePressure.</summary>
    public TrackAnalysisSlots Slots { get; }

    public void Configure(int ceiling, bool automatic, bool playing)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(ceiling, int.MaxValue);
        lock (_gate)
        {
            _policy.Configure(ceiling, automatic, playing);
            Slots.SetParallelism(_policy.Limit);
        }
    }

    public (long Revision, bool Automatic, bool Playing, int Ceiling, int Limit, bool Demand) PressureSnapshot()
    {
        lock (_gate)
            return (_policy.Revision, _policy.Automatic, _policy.Playing, _policy.Ceiling, _policy.Limit, HasDemand());
    }

    /// <summary>Ignore obsolete measurements and cancellation; invalid samples reset pressure evidence.</summary>
    public (int Before, int After) ObservePressure(long revision, double? cpu, bool audioPressure, bool valid,
        CancellationToken token = default)
    {
        lock (_gate)
        {
            int before = _policy.Limit;
            if (token.IsCancellationRequested || revision != _policy.Revision) return (before, before);
            if (!valid)
            {
                _policy.ResetEvidence();
                return (before, before);
            }
            _policy.Observe(cpu, audioPressure, HasDemand());
            Slots.SetParallelism(_policy.Limit);
            return (before, _policy.Limit);
        }
    }

    private bool HasDemand()
    {
        var usage = Slots.UsageSnapshot();
        return usage.OrdinaryActive > 0 || usage.WaitingOrdinary > 0 || usage.WaitingPriority > 0;
    }
}
