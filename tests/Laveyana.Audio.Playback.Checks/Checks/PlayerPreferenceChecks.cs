#if LAVEYANA_SHARED_UI
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Settings;

internal static partial class Program
{
    private static void CheckWaveformPreferences()
    {
        const string key = "waveform-detail-seconds";
        var store = new RecordingPreferences();
        Require(PlayerPreferences.Load(store).WaveformDetailSeconds == 15 &&
            PlayerSettings.WaveformDetailStepSeconds == 1, "The waveform default or step changed.");
        foreach (int seconds in WaveformZoomCases)
        {
            PlayerPreferences.Save(new PlayerSettings { WaveformDetailSeconds = seconds }, store);
            Require(store.Get(key, -1) == seconds && PlayerPreferences.Load(store).WaveformDetailSeconds == seconds,
                $"The {seconds}-second waveform preference did not round-trip.");
        }
        store.Set(key, 0);
        Require(PlayerPreferences.Load(store).WaveformDetailSeconds == 1, "The lower waveform limit was not enforced.");
        store.Set(key, 61);
        Require(PlayerPreferences.Load(store).WaveformDetailSeconds == 60, "The upper waveform limit was not enforced.");
        store.Set(key, "damaged");
        Require(PlayerPreferences.Load(store).WaveformDetailSeconds == 15, "A damaged waveform setting did not use the default.");
    }

    private static void CheckPlayerPreferenceWrites()
    {
        CheckComputeBudgetPreferences();
        CheckNotificationTimeoutPreferences();
        CheckVisualDelayPreferences();
        CheckIntelligentAutoMixPreferences();
        var store = new RecordingPreferences();
        var settings = new PlayerSettings { StorageDirectory = "Music", NotificationPosition = NotificationCorner.TopRight };
        PlayerPreferences.Save(settings, store);
        store.Writes.Clear();

        settings = settings with { AutoMix = false };
        PlayerPreferences.Save(settings, store);
        Require(store.Writes.SequenceEqual(["automix"]) && PlayerPreferences.Load(store).StorageDirectory == "Music",
            "Changing AutoMix rewrote unrelated preferences or lost the storage path.");

        store.Set("notification-corner", "damaged");
        store.Writes.Clear();
        settings = PlayerPreferences.Load(store);
        PlayerPreferences.Save(settings, store);
        Require(store.Writes.SequenceEqual(["notification-corner"]) &&
            store.Get("notification-corner", -1) == (int)NotificationCorner.TopLeft,
            "Saving did not repair just the malformed preference.");

        settings = settings with { FadeInMilliseconds = 400, CrossfadeMilliseconds = 3000 };
        store.FailOn = "crossfade-ms";
        store.Writes.Clear();
        bool failed = false;
        try { PlayerPreferences.Save(settings, store); }
        catch (IOException) { failed = true; }
        Require(failed && store.Writes.SequenceEqual(["fade-in-ms"]), "A storage error was hidden or rolled unrelated keys forward.");
        store.FailOn = null;
        store.Writes.Clear();
        PlayerPreferences.Save(settings, store);
        Require(store.Writes.SequenceEqual(["crossfade-ms"]) && PlayerPreferences.Load(store) == settings,
            "A retry did not persist just the missing update.");

        var equalizer = EqualizerSettings.Flat.WithEnabled(true);
        PlayerPreferences.SaveEqualizer(equalizer, store);
        store.Writes.Clear();
        PlayerPreferences.SaveEqualizer(equalizer.WithGain(2, 3), store);
        var loaded = PlayerPreferences.LoadEqualizer(store);
        Require(store.Writes.SequenceEqual(["equalizer-gain-2"]) && loaded.Enabled && loaded.GainAt(2) == 3,
            "Changing one EQ band rewrote the rest of the equalizer.");
        Console.WriteLine("OK: preferences write changes only, repair invalid values, and retry partial writes.");
    }

    private static void CheckIntelligentAutoMixPreferences()
    {
        const string key = "intelligent-automix";
        var store = new RecordingPreferences();
        var defaults = PlayerPreferences.Load(store);
        Require(defaults.AutoMix && defaults.IntelligentAutoMix && defaults.ContinuousMasterTempo && defaults.CrossfadeMilliseconds == 6000,
            "Smart transitions are not enabled for a fresh profile.");
        store.Set("automix", false);
        var migrated = PlayerPreferences.Load(store);
        Require(!migrated.AutoMix && migrated.IntelligentAutoMix && !store.ContainsKey(key),
            "Manual smart transitions should be enabled independently, without writing preferences.");

        PlayerPreferences.Save(migrated with { IntelligentAutoMix = false }, store);
        store.Writes.Clear();
        Require(!PlayerPreferences.Load(store).IntelligentAutoMix, "An explicit opt-out was lost.");
        var optedIn = migrated with { IntelligentAutoMix = true };
        PlayerPreferences.Save(optedIn, store);
        Require(store.Writes.SequenceEqual([key]) && PlayerPreferences.Load(store) == optedIn,
            "The intelligent transition preference did not persist independently.");

        store.Writes.Clear();
        var enabled = optedIn with { AutoMix = true };
        PlayerPreferences.Save(enabled, store);
        Require(store.Writes.SequenceEqual(["automix"]) && PlayerPreferences.Load(store) == enabled,
            "Turning on AutoMix discarded the intelligent transition preference.");

        store.Set(key, "damaged");
        var repaired = PlayerPreferences.Load(store);
        Require(repaired.AutoMix && repaired.IntelligentAutoMix,
            "Malformed intelligent transition preferences did not restore the default.");
        store.Writes.Clear();
        PlayerPreferences.Save(repaired, store);
        Require(store.Writes.SequenceEqual([key]) && store.Get(key, false),
            "Saving did not repair just the malformed intelligent transition preference.");
        store.Writes.Clear();
        var legacyRelease = repaired with { ContinuousMasterTempo = false };
        PlayerPreferences.Save(legacyRelease, store);
        Require(store.Writes.SequenceEqual(["continuous-master-tempo"]) && PlayerPreferences.Load(store) == legacyRelease,
            "The shared tempo setting did not persist independently of intelligent mixing.");
    }

    private static void CheckNotificationTimeoutPreferences()
    {
        const string pinnedKey = "notification-pinned-seconds", transientKey = "notification-transient-seconds";
        var store = new RecordingPreferences();
        var defaults = PlayerPreferences.Load(store);
        Require(defaults.PinnedNotificationSeconds == 5 && defaults.TransientNotificationSeconds == 8,
            "Notification default timeouts changed.");
        foreach (int seconds in Enumerable.Range(3, 58))
        {
            var settings = defaults with { PinnedNotificationSeconds = seconds, TransientNotificationSeconds = 63 - seconds };
            PlayerPreferences.Save(settings, store);
            var loaded = PlayerPreferences.Load(store);
            Require(loaded.PinnedNotificationSeconds == seconds && loaded.TransientNotificationSeconds == 63 - seconds,
                "Notification timeout did not round-trip independently.");
        }
        store.Set(pinnedKey, 17);
        store.Set(transientKey, 49);
        var custom = PlayerPreferences.Load(store);
        Require(custom.PinnedNotificationSeconds == 17 && custom.TransientNotificationSeconds == 49,
            "Existing non-preset timeouts were discarded.");
        store.Writes.Clear();
        PlayerPreferences.Save(custom with { PinnedNotificationSeconds = 18 }, store);
        Require(store.Writes.SequenceEqual([pinnedKey]), "Changing one timeout rewrote the other preference.");
        store.Set(pinnedKey, 2);
        store.Set(transientKey, 61);
        var clamped = PlayerPreferences.Load(store);
        Require(clamped.PinnedNotificationSeconds == 3 && clamped.TransientNotificationSeconds == 60,
            "Notification timeout bounds were not enforced.");
        store.Set(pinnedKey, "damaged");
        store.Set(transientKey, "damaged");
        var repaired = PlayerPreferences.Load(store);
        Require(repaired.PinnedNotificationSeconds == 5 && repaired.TransientNotificationSeconds == 8,
            "Malformed notification timeouts did not fall back to defaults.");
    }

    private static void CheckVisualDelayPreferences()
    {
        var store = new RecordingPreferences();
        store.Set("visual-delay-ms", 180);
        var legacy = PlayerPreferences.Load(store);
        Require(legacy.VisualDelayMode == VisualDelayMode.Manual && legacy.VisualDelayMilliseconds == 180,
            "Legacy manual compensation changed.");
        var value = legacy with { VisualDelayMode = VisualDelayMode.Automatic, VisualDelayCorrectionMilliseconds = -30 };
        PlayerPreferences.Save(value, store);
        Require(PlayerPreferences.Load(store) == value, "Visual delay mode or correction did not round-trip.");
        Require(VisualDelayPolicy.Resolve(VisualDelayMode.Automatic, 180, -30, null) == 0 &&
            VisualDelayPolicy.Resolve(VisualDelayMode.Automatic, 180, 40, null) == 40 &&
            VisualDelayPolicy.Resolve(VisualDelayMode.Automatic, 180, -30, 100) == 70 &&
            VisualDelayPolicy.Resolve(VisualDelayMode.Manual, 180, -30, 100) == 180 &&
            VisualDelayPolicy.Resolve(VisualDelayMode.Off, 180, 400, 100) == 0 &&
            VisualDelayPolicy.Resolve(VisualDelayMode.Automatic, 180, -500, 100) == 0,
            "Additional delay modes, fallback or bounds failed.");
        const long stamp = 10_000_000_000;
        Require(VisualDelayPolicy.EstimateResidual(48000, 38400, stamp, stamp + 100_000_000, 48000) == 100 &&
            VisualDelayPolicy.EstimateResidual(48000, 48000, stamp, stamp, 48000) == 0 &&
            VisualDelayPolicy.EstimateResidual(48000, 38400, stamp, stamp + 2_000_000_000, 48000) is null &&
            VisualDelayPolicy.EstimateResidual(2400, (long)uint.MaxValue - 2399, stamp, stamp, 48000) == 100,
            "Timestamp age, residual or head wrap was misinterpreted.");

        var estimator = new VisualDelayEstimator();
        estimator.Observe(7, 100, 100, 100);
        estimator.Observe(7, 200, 200, 110);
        Require(estimator.Residual is null && estimator.NeedsWarmup, "Unconfirmed residual was applied.");
        estimator.Observe(7, 300, 300, 1400);
        Require(estimator.Residual == 110 && estimator.IsStable && !estimator.NeedsWarmup,
            "An isolated timestamp outlier overrode the stable median.");
        estimator.SetRoute(7);
        Require(estimator.Residual == 110, "Route-only poll discarded a confirmed estimate.");
        estimator.Observe(7, 300, 300, 0);
        Require(estimator.Residual == 110 && estimator.NeedsWarmup, "One stalled timestamp caused a delay jump.");
        estimator.Observe(7, 0, 0, null);
        estimator.Observe(7, 0, 0, null);
        Require(estimator.Residual is null && !estimator.NeedsWarmup, "Stale estimate survived an unavailable clock.");
        estimator.Observe(7, 400, 400, 30);
        estimator.Observe(7, 500, 500, 40);
        estimator.Observe(7, 600, 600, 50);
        Require(estimator.Residual == 40, "Valid timestamps did not recover after an outage.");
        estimator.SetRoute(8);
        Require(estimator.Residual is null && estimator.NeedsWarmup, "A new route inherited the previous residual.");
        estimator.Observe(8, 20, 700, 300);
        estimator.Observe(8, 40, 800, 300);
        estimator.Observe(8, 60, 900, 300);
        Require(estimator.Residual == 300, "New route did not establish its own estimate.");
        estimator.Reset();
        Require(estimator.RouteId is null && estimator.Residual is null, "Output replacement retained a route estimate.");
    }

    private static void CheckComputeBudgetPreferences()
    {
        var store = new RecordingPreferences();
        Require(PlayerPreferences.Load(store).ComputeBudget == 0, "New installs must use automatic compute admission.");
        store.Set("analysis-parallelism", 0);
        Require(PlayerPreferences.Load(store).ComputeBudget == 0, "Legacy automatic mode was lost.");
        store.Set("analysis-parallelism", 4);
        var migrated = PlayerPreferences.Load(store);
        Require(migrated.ComputeBudget == 5 && !store.ContainsKey("compute-budget"),
            "Reading legacy preferences changed storage or lost the reserved lane.");
        PlayerPreferences.Save(migrated, store);
        Require(store.Get("compute-budget", -1) == 5 && store.Get("analysis-parallelism", -1) == 4,
            "The migrated budget was not persisted or the previous preference was destroyed.");
        PlayerPreferences.Save(migrated with { ComputeBudget = 32 }, store);
        Require(PlayerPreferences.Load(store).ComputeBudget == 32, "A manual budget above eight did not round-trip.");
        store.Set("compute-budget", "damaged");
        Require(PlayerPreferences.Load(store).ComputeBudget == 0, "Malformed new budget resurrected the stale legacy limit.");
        store.Set("compute-budget", -2);
        Require(PlayerPreferences.Load(store).ComputeBudget == 0, "A negative new budget did not fall back to auto.");
    }

    private sealed class RecordingPreferences : IPreferences
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
        public List<string> Writes { get; } = [];
        public string? FailOn { get; set; }

        public bool ContainsKey(string key, string? sharedName = null) => _values.ContainsKey(key);
        public void Remove(string key, string? sharedName = null) => _values.Remove(key);
        public void Clear(string? sharedName = null) => _values.Clear();
        public T Get<T>(string key, T defaultValue, string? sharedName = null) =>
            _values.TryGetValue(key, out var value) ? (T)value! : defaultValue;

        public void Set<T>(string key, T value, string? sharedName = null)
        {
            if (key == FailOn) throw new IOException("Injected preference write failure.");
            Writes.Add(key);
            _values[key] = value;
        }
    }
}
#endif



