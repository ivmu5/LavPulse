using Laveyana.LavPulse.Controls;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Settings;

/// <summary>Stores player settings in the platform's local preferences.</summary>
internal static class PlayerPreferences
{
    /// <summary>Loads the saved master EQ without changing the default bypass for new installs.</summary>
    public static EqualizerSettings LoadEqualizer(IPreferences? store = null)
    {
        var preferences = store ?? Preferences.Default;
        var settings = EqualizerSettings.Flat.WithEnabled(Read(preferences, "equalizer-enabled", false))
            .WithOutputGain(Read(preferences, "equalizer-output-gain", 0d));
        for (int band = 0; band < EqualizerSettings.Frequencies.Count; band++)
        {
            settings = settings.WithGain(band, Read(preferences, $"equalizer-gain-{band}", 0d));
        }
        return settings;
    }

    public static void SaveEqualizer(EqualizerSettings settings, IPreferences? preferences = null)
    {
        var store = preferences ?? Preferences.Default;
        WriteChanged(store, "equalizer-enabled", settings.Enabled);
        WriteChanged(store, "equalizer-output-gain", settings.OutputGainDb);
        for (int band = 0; band < EqualizerSettings.Frequencies.Count; band++)
        {
            WriteChanged(store, $"equalizer-gain-{band}", settings.GainAt(band));
        }
    }

    public static PlayerSettings Load(IPreferences? store = null)
    {
        var preferences = store ?? Preferences.Default;
        T ReadSetting<T>(string key, T fallback) => Read(preferences, key, fallback);
        Color LoadPaletteColor(string key, Color fallback)
        {
            var color = Color.FromInt(ReadSetting(key, fallback.ToInt()));
            return color.Alpha == 1 ? color : fallback;
        }

        var defaults = new PlayerSettings();
        var spectrumFrameRate = (SpectrumFrameRate)ReadSetting(
            "spectrum-frame-rate", (int)defaults.SpectrumFrameRate);
        return new PlayerSettings
        {
            QueueSwipeRight = (ListSwipeAction)Math.Clamp(ReadSetting("queue-swipe-right",(int)defaults.QueueSwipeRight),0,(int)ListSwipeAction.Menu),
            QueueSwipeLeft = (ListSwipeAction)Math.Clamp(ReadSetting("queue-swipe-left",(int)defaults.QueueSwipeLeft),0,(int)ListSwipeAction.Menu),
            LibrarySwipeRight = (ListSwipeAction)Math.Clamp(ReadSetting("library-swipe-right",(int)defaults.LibrarySwipeRight),0,(int)ListSwipeAction.Menu),
            LibrarySwipeLeft = (ListSwipeAction)Math.Clamp(ReadSetting("library-swipe-left",(int)defaults.LibrarySwipeLeft),0,(int)ListSwipeAction.Menu),
            FadeInMilliseconds = Math.Clamp(ReadSetting("fade-in-ms", defaults.FadeInMilliseconds), 0, 3000),
            FadeOutMilliseconds = Math.Clamp(ReadSetting("fade-out-ms", defaults.FadeOutMilliseconds), 0, 3000),
            CrossfadeMilliseconds = Math.Clamp(ReadSetting("crossfade-ms", defaults.CrossfadeMilliseconds), 0, 12000),
            VisualDelayMilliseconds = Math.Clamp(ReadSetting("visual-delay-ms", defaults.VisualDelayMilliseconds), 0, 1500),
            VisualDelayMode = (VisualDelayMode)Math.Clamp(ReadSetting("visual-delay-mode", (int)defaults.VisualDelayMode), 0, (int)VisualDelayMode.Off),
            VisualDelayCorrectionMilliseconds = Math.Clamp(ReadSetting("visual-delay-correction-ms", defaults.VisualDelayCorrectionMilliseconds), -1500, 1500),
            AutoMix = ReadSetting("automix", defaults.AutoMix),
            IntelligentAutoMix = ReadSetting("intelligent-automix", defaults.IntelligentAutoMix),
            ContinuousMasterTempo = ReadSetting("continuous-master-tempo", defaults.ContinuousMasterTempo),
            NormalizeLoudness = ReadSetting("normalize-loudness", defaults.NormalizeLoudness),
            StorageDirectory = ReadSetting("library-storage-requested", defaults.StorageDirectory),
            ComputeBudget = LoadComputeBudget(preferences),
            QueueAnalysisLookahead = Math.Clamp(ReadSetting("queue-analysis-lookahead", defaults.QueueAnalysisLookahead),
                0, PlayerSettings.MaximumQueueAnalysisLookahead),
            QueuePcmLookahead = Math.Clamp(ReadSetting("queue-pcm-lookahead", defaults.QueuePcmLookahead),
                1, PlayerSettings.MaximumQueuePcmLookahead),
            QueueReturnSeconds = Math.Clamp(ReadSetting("queue-return-seconds", defaults.QueueReturnSeconds),
                0, PlayerSettings.MaximumQueueReturnSeconds),
            ScanReturnSeconds = Math.Clamp(ReadSetting("scan-return-seconds", defaults.ScanReturnSeconds),
                0, PlayerSettings.MaximumScanReturnSeconds),
            ShowOnLockScreen = ReadSetting("show-player-on-lock-screen", defaults.ShowOnLockScreen),
            HideStatusBar = ReadSetting("hide-status-bar", defaults.HideStatusBar),
            WaveformOverview = ReadSetting("waveform-overview", defaults.WaveformOverview),
            WaveformOverviewBeatGrid = ReadSetting("waveform-overview-beat-grid", defaults.WaveformOverviewBeatGrid),
            DetailedWaveform = (DeckWaveformMode)Math.Clamp(
                ReadSetting("detailed-waveform-mode", (int)defaults.DetailedWaveform),
                0, (int)DeckWaveformMode.Transients),
            WaveformDetailSeconds = ReadSetting("waveform-detail-seconds", defaults.WaveformDetailSeconds),
            Theme = (PlayerTheme)Math.Clamp(ReadSetting("interface-theme", (int)defaults.Theme), 0, (int)PlayerTheme.Light),
            NotificationPosition = (NotificationCorner)Math.Clamp(ReadSetting("notification-corner", (int)defaults.NotificationPosition), 0, (int)NotificationCorner.BottomRight),
            PinnedNotificationSeconds = Math.Clamp(ReadSetting("notification-pinned-seconds", defaults.PinnedNotificationSeconds), 3, 60),
            TransientNotificationSeconds = Math.Clamp(ReadSetting("notification-transient-seconds", defaults.TransientNotificationSeconds), 3, 60),
            DarkBackground = (DarkBackground)Math.Clamp(ReadSetting("dark-background", (int)defaults.DarkBackground),
                0, (int)DarkBackground.Amoled),
            Palette = (PlayerPalette)Math.Clamp(ReadSetting("palette", (int)defaults.Palette), 0, (int)PlayerPalette.Mint),
            CustomColors = new PlayerColors(
                LoadPaletteColor("custom-palette-accent", defaults.CustomColors.Accent),
                LoadPaletteColor("custom-palette-alternate", defaults.CustomColors.Alternate),
                LoadPaletteColor("custom-palette-low", defaults.CustomColors.WaveLow),
                LoadPaletteColor("custom-palette-mid", defaults.CustomColors.WaveMid)),
            SpectrumColors = (SpectrumColorMode)Math.Clamp(ReadSetting("spectrum-colors", (int)defaults.SpectrumColors),
                0, (int)SpectrumColorMode.Monochrome),
            SpectrumFrameRate = Enum.IsDefined(spectrumFrameRate) ? spectrumFrameRate : defaults.SpectrumFrameRate,
            SpectrumLevelBrightness = ReadSetting("spectrum-level-brightness", defaults.SpectrumLevelBrightness),
            SpectrumMinimumBrightnessPercent = Math.Clamp(
                ReadSetting("spectrum-minimum-brightness", defaults.SpectrumMinimumBrightnessPercent), 0, 100),
            SpectrumFullBrightnessPercent = Math.Clamp(
                ReadSetting("spectrum-full-brightness", defaults.SpectrumFullBrightnessPercent), 1, 100),
            SpectrumTopPaddingRows = Math.Clamp(
                ReadSetting("spectrum-top-padding", defaults.SpectrumTopPaddingRows), 0, PlayerSettings.MaximumSpectrumPaddingRows),
            SpectrumBottomPaddingRows = Math.Clamp(
                ReadSetting("spectrum-bottom-padding", defaults.SpectrumBottomPaddingRows), 0, PlayerSettings.MaximumSpectrumPaddingRows),
            SpectrumWidthPercent = Math.Clamp(
                ReadSetting("spectrum-width", defaults.SpectrumWidthPercent), 0, PlayerSettings.MaximumSpectrumWidthPercent),
            ShowSpectrum = ReadSetting("show-spectrum", defaults.ShowSpectrum),
            ShowPeaks = ReadSetting("show-peaks", defaults.ShowPeaks)
        };
    }

    public static void Save(PlayerSettings settings, IPreferences? preferences = null)
    {
        var store = preferences ?? Preferences.Default;
        void Write<T>(string key, T value) => WriteChanged(store, key, value);

        Write("queue-swipe-right",(int)settings.QueueSwipeRight);
        Write("queue-swipe-left",(int)settings.QueueSwipeLeft);
        Write("library-swipe-right",(int)settings.LibrarySwipeRight);
        Write("library-swipe-left",(int)settings.LibrarySwipeLeft);
        Write("fade-in-ms", settings.FadeInMilliseconds);
        Write("fade-out-ms", settings.FadeOutMilliseconds);
        Write("crossfade-ms", settings.CrossfadeMilliseconds);
        Write("visual-delay-ms", settings.VisualDelayMilliseconds);
        Write("visual-delay-mode", (int)settings.VisualDelayMode);
        Write("visual-delay-correction-ms", settings.VisualDelayCorrectionMilliseconds);
        Write("automix", settings.AutoMix);
        Write("intelligent-automix", settings.IntelligentAutoMix);
        Write("continuous-master-tempo", settings.ContinuousMasterTempo);
        Write("normalize-loudness", settings.NormalizeLoudness);
        Write("library-storage-requested", settings.StorageDirectory);
        Write("compute-budget", Math.Max(0, settings.ComputeBudget));
        Write("queue-analysis-lookahead", settings.QueueAnalysisLookahead);
        Write("queue-pcm-lookahead", settings.QueuePcmLookahead);
        Write("queue-return-seconds", settings.QueueReturnSeconds);
        Write("scan-return-seconds", settings.ScanReturnSeconds);
        Write("show-player-on-lock-screen", settings.ShowOnLockScreen);
        Write("hide-status-bar", settings.HideStatusBar);
        Write("waveform-overview", settings.WaveformOverview);
        Write("waveform-overview-beat-grid", settings.WaveformOverviewBeatGrid);
        Write("detailed-waveform-mode", (int)settings.DetailedWaveform);
        Write("waveform-detail-seconds", settings.WaveformDetailSeconds);
        Write("interface-theme", (int)settings.Theme);
        Write("notification-corner", (int)settings.NotificationPosition);
        Write("notification-pinned-seconds", settings.PinnedNotificationSeconds);
        Write("notification-transient-seconds", settings.TransientNotificationSeconds);
        Write("dark-background", (int)settings.DarkBackground);
        Write("palette", (int)settings.Palette);
        Write("custom-palette-accent", settings.CustomColors.Accent.ToInt());
        Write("custom-palette-alternate", settings.CustomColors.Alternate.ToInt());
        Write("custom-palette-low", settings.CustomColors.WaveLow.ToInt());
        Write("custom-palette-mid", settings.CustomColors.WaveMid.ToInt());
        Write("spectrum-colors", (int)settings.SpectrumColors);
        Write("spectrum-frame-rate", (int)settings.SpectrumFrameRate);
        Write("spectrum-level-brightness", settings.SpectrumLevelBrightness);
        Write("spectrum-minimum-brightness", settings.SpectrumMinimumBrightnessPercent);
        Write("spectrum-full-brightness", settings.SpectrumFullBrightnessPercent);
        Write("spectrum-top-padding", settings.SpectrumTopPaddingRows);
        Write("spectrum-bottom-padding", settings.SpectrumBottomPaddingRows);
        Write("spectrum-width", settings.SpectrumWidthPercent);
        Write("show-spectrum", settings.ShowSpectrum);
        Write("show-peaks", settings.ShowPeaks);
    }

    private static int LoadComputeBudget(IPreferences preferences)
    {
        if (preferences.ContainsKey("compute-budget"))
        {
            int value = Read(preferences, "compute-budget", PlayerSettings.DefaultComputeBudget, out bool valid);
            if (valid && value >= 0) return value;
            // Do not resurrect a stale legacy setting after an explicit new setting.
            return PlayerSettings.DefaultComputeBudget;
        }
        return PlayerSettings.MigrateLegacyComputeBudget(Read(preferences, "analysis-parallelism", 0));
    }

    private static void WriteChanged<T>(IPreferences store, string key, T value)
    {
        if (store.ContainsKey(key))
        {
            var stored = Read(store, key, value, out bool valid);
            if (valid && EqualityComparer<T>.Default.Equals(stored, value)) return;
        }
        store.Set(key, value);
    }

    private static T Read<T>(IPreferences store, string key, T fallback) => Read(store, key, fallback, out _);

    private static T Read<T>(IPreferences store, string key, T fallback, out bool valid)
    {
        valid = false;
        try
        {
            var stored = store.Get(key, fallback);
            if (stored is null) return fallback;
            valid = true;
            return stored;
        }
        catch (Exception failure) when (failure is InvalidCastException or FormatException or OverflowException
#if ANDROID
            or global::Java.Lang.ClassCastException
#endif
            )
        {
            return fallback;
        }
    }
}


