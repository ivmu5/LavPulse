namespace Laveyana.LavPulse.Controls;

/// <summary>Resolves managed compute admission, not physical process thread count.</summary>
internal static class ComputeBudgetPolicy
{
    public const int Automatic = 0;
    public const int Minimum = 1;
    private const int LegacyMaximumScans = 8;

    public static int MaximumFor(int processors) => Math.Max(Minimum, processors);

    // Keep the historical automatic load envelope until native measurement
    // supports a more aggressive policy. Manual selection is not capped at eight.
    public static int Resolve(int requested, int processors)
    {
        int maximum = MaximumFor(processors);
        int automatic = Math.Min(LegacyMaximumScans, Math.Max(1, maximum / 2)) + 1;
        return Math.Clamp(requested <= Automatic ? automatic : requested, Minimum, maximum);
    }

    // One lane is reserved for preparation. At the minimum, permit one ordinary
    // operation as well: otherwise background work would be permanently starved.
    public static int OrdinaryLimit(int requested, int processors, bool playing = false)
    {
        int idle = Math.Max(1, Resolve(requested, processors) - 1);
        // During playback leave one additional ordinary lane unused in auto mode.
        // Manual requests remain authoritative; the PCM reserve is unchanged.
        return requested <= Automatic && playing ? Math.Max(1, idle - 1) : idle;
    }

    // The old preference counted scans and excluded the decoder reserve.
    // Preserve auto mode and the old requested scan envelope, independently
    // of the current device; clamp the effective budget only when resolving it.
    public static int MigrateLegacy(int requested) => requested <= 0
        ? Automatic : Math.Min(requested, LegacyMaximumScans) + 1;
}
