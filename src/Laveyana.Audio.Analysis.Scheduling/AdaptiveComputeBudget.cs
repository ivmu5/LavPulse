namespace Laveyana.Audio.Analysis.Scheduling;

/// <summary>Control-plane policy; the caller serializes all access.</summary>
internal sealed class AdaptiveComputeBudget(int ceiling)
{
    internal int Ceiling { get; private set; } = Math.Max(1, ceiling);
    internal int Limit { get; private set; } = Math.Max(1, ceiling);
    internal bool Automatic { get; private set; } = true;
    internal bool Playing { get; private set; }
    internal long Revision { get; private set; }
    private int _high, _low, _cooldown;

    internal void Configure(int ceiling, bool automatic, bool playing)
    {
        ceiling = Math.Max(1, ceiling);
        if (Ceiling == ceiling && Automatic == automatic && Playing == playing) return;
        // Preserve pressure-induced reductions across playback transitions.
        int reduction = automatic && Automatic ? Ceiling - Limit : 0;
        Ceiling = ceiling;
        Automatic = automatic;
        Playing = playing;
        Limit = automatic ? Math.Max(1, ceiling - reduction) : ceiling;
        Revision++;
        ResetEvidence();
        _cooldown = 0;
    }

    internal void ResetEvidence() => _high = _low = 0;

    // CPU is the fraction of process-visible logical CPU capacity, in percent.
    // Unknown CPU must never be treated as zero load. Audio pressure is only
    // meaningful while playback is active.
    internal void Observe(double? cpu, bool audioPressure, bool demand)
    {
        if (!Automatic || Ceiling == 1) return;
        if (!demand)
        {
            // No competing work: remove the temporary reduction, without
            // spawning new work. The next busy interval gets a fresh baseline.
            Limit = Ceiling;
            ResetEvidence();
            _cooldown = 0;
            return;
        }
        bool known = cpu is double value && double.IsFinite(value) && value >= 0 && value <= 100;
        bool urgent = Playing && audioPressure;
        bool high = known && cpu!.Value >= (Playing ? 65 : 80);
        bool low = known && cpu!.Value <= (Playing ? 40 : 55) && !urgent;
        if (_cooldown > 0) { _cooldown--; ResetEvidence(); return; }
        _high = high || urgent ? _high + 1 : 0;
        _low = low ? _low + 1 : 0;
        if (Limit > 1 && (urgent || _high >= 2))
        {
            Limit--;
            ResetEvidence();
            _cooldown = 2;
        }
        else if (Limit < Ceiling && _low >= 5)
        {
            Limit++;
            ResetEvidence();
            _cooldown = 2;
        }
        else
        {
            // Bound evidence even when the limit is already at an endpoint.
            _high = Math.Min(2, _high);
            _low = Math.Min(5, _low);
        }
    }
}
