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

    public static void SaveEqualizer(EqualizerSettings settings)
    {
        Preferences.Default.Set("equalizer-enabled", settings.Enabled);
        Preferences.Default.Set("equalizer-output-gain", settings.OutputGainDb);
        for (int band = 0; band < EqualizerSettings.Frequencies.Count; band++)
        {
            Preferences.Default.Set($"equalizer-gain-{band}", settings.GainAt(band));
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
            AutoMix = ReadSetting("automix", defaults.AutoMix),
            NormalizeLoudness = ReadSetting("normalize-loudness", defaults.NormalizeLoudness),
            StorageDirectory = ReadSetting("library-storage-requested", defaults.StorageDirectory),
            AnalysisParallelism = Math.Clamp(ReadSetting("analysis-parallelism", defaults.AnalysisParallelism),
                PlayerSettings.DefaultAnalysisParallelism, PlayerSettings.MaximumAnalysisParallelism),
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
            WaveformDetailSeconds = Math.Clamp(ReadSetting("waveform-detail-seconds", defaults.WaveformDetailSeconds),
                PlayerSettings.MinimumWaveformDetailSeconds, PlayerSettings.MaximumWaveformDetailSeconds),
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

    public static void Save(PlayerSettings settings)
    {
        Preferences.Default.Set("queue-swipe-right",(int)settings.QueueSwipeRight);
        Preferences.Default.Set("queue-swipe-left",(int)settings.QueueSwipeLeft);
        Preferences.Default.Set("library-swipe-right",(int)settings.LibrarySwipeRight);
        Preferences.Default.Set("library-swipe-left",(int)settings.LibrarySwipeLeft);
        Preferences.Default.Set("fade-in-ms", settings.FadeInMilliseconds);
        Preferences.Default.Set("fade-out-ms", settings.FadeOutMilliseconds);
        Preferences.Default.Set("crossfade-ms", settings.CrossfadeMilliseconds);
        Preferences.Default.Set("visual-delay-ms", settings.VisualDelayMilliseconds);
        Preferences.Default.Set("automix", settings.AutoMix);
        Preferences.Default.Set("normalize-loudness", settings.NormalizeLoudness);
        Preferences.Default.Set("library-storage-requested", settings.StorageDirectory);
        Preferences.Default.Set("analysis-parallelism", settings.AnalysisParallelism);
        Preferences.Default.Set("queue-analysis-lookahead", settings.QueueAnalysisLookahead);
        Preferences.Default.Set("queue-pcm-lookahead", settings.QueuePcmLookahead);
        Preferences.Default.Set("queue-return-seconds", settings.QueueReturnSeconds);
        Preferences.Default.Set("scan-return-seconds", settings.ScanReturnSeconds);
        Preferences.Default.Set("show-player-on-lock-screen", settings.ShowOnLockScreen);
        Preferences.Default.Set("hide-status-bar", settings.HideStatusBar);
        Preferences.Default.Set("waveform-overview", settings.WaveformOverview);
        Preferences.Default.Set("waveform-overview-beat-grid", settings.WaveformOverviewBeatGrid);
        Preferences.Default.Set("detailed-waveform-mode", (int)settings.DetailedWaveform);
        Preferences.Default.Set("waveform-detail-seconds", settings.WaveformDetailSeconds);
        Preferences.Default.Set("interface-theme", (int)settings.Theme);
        Preferences.Default.Set("notification-corner", (int)settings.NotificationPosition);
        Preferences.Default.Set("notification-pinned-seconds", settings.PinnedNotificationSeconds);
        Preferences.Default.Set("notification-transient-seconds", settings.TransientNotificationSeconds);
        Preferences.Default.Set("dark-background", (int)settings.DarkBackground);
        Preferences.Default.Set("palette", (int)settings.Palette);
        Preferences.Default.Set("custom-palette-accent", settings.CustomColors.Accent.ToInt());
        Preferences.Default.Set("custom-palette-alternate", settings.CustomColors.Alternate.ToInt());
        Preferences.Default.Set("custom-palette-low", settings.CustomColors.WaveLow.ToInt());
        Preferences.Default.Set("custom-palette-mid", settings.CustomColors.WaveMid.ToInt());
        Preferences.Default.Set("spectrum-colors", (int)settings.SpectrumColors);
        Preferences.Default.Set("spectrum-frame-rate", (int)settings.SpectrumFrameRate);
        Preferences.Default.Set("spectrum-level-brightness", settings.SpectrumLevelBrightness);
        Preferences.Default.Set("spectrum-minimum-brightness", settings.SpectrumMinimumBrightnessPercent);
        Preferences.Default.Set("spectrum-full-brightness", settings.SpectrumFullBrightnessPercent);
        Preferences.Default.Set("spectrum-top-padding", settings.SpectrumTopPaddingRows);
        Preferences.Default.Set("spectrum-bottom-padding", settings.SpectrumBottomPaddingRows);
        Preferences.Default.Set("spectrum-width", settings.SpectrumWidthPercent);
        Preferences.Default.Set("show-spectrum", settings.ShowSpectrum);
        Preferences.Default.Set("show-peaks", settings.ShowPeaks);
    }

    private static T Read<T>(IPreferences store, string key, T fallback)
    {
        try
        {
            var stored = store.Get(key, fallback);
            return stored is null ? fallback : stored;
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
