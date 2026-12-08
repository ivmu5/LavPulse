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
