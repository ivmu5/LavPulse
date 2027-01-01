using Laveyana.Maui.UI.Themes;

namespace Laveyana.LavPulse.Controls;

/// <summary>One user-selectable writable storage volume or folder.</summary>
public readonly record struct LibraryStorageOption(string Directory, string Label);

public enum PlayerPalette
{
    // Preserve numeric preferences; append new palettes after Custom.
    LavPulse = 0,
    Ocean = 1,
    Warm = 2,
    Custom = 3,
    Mint = 4
}

/// <summary>Appearance of the detailed deck waveform; beat markers come from the saved rhythm analysis.</summary>
public enum DeckWaveformMode { Color, BeatGrid, Transients }

public enum SpectrumColorMode
{
    Split,
    FrequencyGradient,
    Monochrome
}

/// <summary>Limits how often the master spectrum redraws, with no app limit in automatic mode.</summary>
public enum SpectrumFrameRate
{
    Automatic = 0,
    Fps30 = 30,
    Fps60 = 60,
    Fps90 = 90,
    Fps120 = 120,
    Fps144 = 144,
    Fps165 = 165,
    Fps240 = 240,
    Fps360 = 360
}

public enum VisualDelayMode { Manual, Automatic, Off }

public enum PlayerTheme { System, Dark, Light }

public enum DarkBackground { Classic, Amoled }

public enum NotificationCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Contains the user-facing preferences for playback and the player visuals.</summary>
public sealed record PlayerSettings
{
    public const int MinimumWaveformDetailSeconds = 1;
    public const int DefaultWaveformDetailSeconds = 15;
    public const int MaximumWaveformDetailSeconds = 60;
    public const int WaveformDetailStepSeconds = 1;
    public const int MaximumSpectrumPaddingRows = 28;
    public const int MaximumSpectrumWidthPercent = 45;
    public const int DefaultComputeBudget = ComputeBudgetPolicy.Automatic;

    public static int MigrateLegacyComputeBudget(int requested) => ComputeBudgetPolicy.MigrateLegacy(requested);

    public static int ResolveComputeBudget(int requested) =>
        ComputeBudgetPolicy.Resolve(requested, Environment.ProcessorCount);

    public static int ResolveOrdinaryComputeBudget(int requested, bool playing = false) =>
        ComputeBudgetPolicy.OrdinaryLimit(requested, Environment.ProcessorCount, playing);

    public ListSwipeAction QueueSwipeRight { get; init; } = ListSwipeAction.PlayNext;
    public ListSwipeAction QueueSwipeLeft { get; init; } = ListSwipeAction.RemoveFromQueue;
    public ListSwipeAction LibrarySwipeRight { get; init; } = ListSwipeAction.AddToQueue;
    public ListSwipeAction LibrarySwipeLeft { get; init; } = ListSwipeAction.RemoveFromStorage;

    public int FadeInMilliseconds { get; init; } = 300;
    public int FadeOutMilliseconds { get; init; } = 300;
    public int CrossfadeMilliseconds { get; init; } = 6000;
    /// <summary>Extra UI presentation delay for Bluetooth and output-device buffering (audio is unaffected).</summary>
    public int VisualDelayMilliseconds { get; init; } = 0;
    public VisualDelayMode VisualDelayMode { get; init; } = VisualDelayMode.Manual;
    public int VisualDelayCorrectionMilliseconds { get; init; }
    public bool AutoMix { get; init; } = true;
    /// <summary>Opt-in rhythm-informed automatic transitions; false preserves the legacy crossfade.</summary>
    public bool IntelligentAutoMix { get; init; } = true;
    public bool ContinuousMasterTempo { get; init; } = true;
    public bool NormalizeLoudness { get; init; }
    /// <summary>Zero selects the compute budget automatically. Includes the PCM preparation reserve,
    /// except at the minimum where one ordinary lane and one reserved lane may coexist.</summary>
    public int ComputeBudget { get; init; } = DefaultComputeBudget;
    public const int DefaultQueueAnalysisLookahead = 10;
    public const int MaximumQueueAnalysisLookahead = 100;
    public const int DefaultQueuePcmLookahead = 1;
    public const int MaximumQueuePcmLookahead = 20;
    public int QueueAnalysisLookahead { get; init; } = DefaultQueueAnalysisLookahead;
    public int QueuePcmLookahead { get; init; } = DefaultQueuePcmLookahead;
    public const int DefaultQueueReturnSeconds = 3;
    public const int MaximumQueueReturnSeconds = 60;
    /// <summary>Idle seconds before returning to the playing track in the main queue; zero disables automatic return after scrolling.</summary>
    public int QueueReturnSeconds { get; init; } = DefaultQueueReturnSeconds;
    public const int DefaultScanReturnSeconds = 10;
    public const int MaximumScanReturnSeconds = 60;
    /// <summary>Seconds of inactivity before returning to active scans; zero disables return after manual scrolling.</summary>
    public int ScanReturnSeconds { get; init; } = DefaultScanReturnSeconds;
    /// <summary>Empty = private app storage; otherwise a selected drive or folder containing LavPulse/library.</summary>
    public string StorageDirectory { get; init; } = "";
    public bool ShowOnLockScreen { get; init; }
    public bool HideStatusBar { get; init; } = true;
    public bool WaveformOverview { get; init; }
    public bool WaveformOverviewBeatGrid { get; init; }
    public DeckWaveformMode DetailedWaveform { get; init; } = DeckWaveformMode.Transients;
    private readonly int _waveformDetailSeconds = DefaultWaveformDetailSeconds;
    public int WaveformDetailSeconds
    {
        get => _waveformDetailSeconds;
        init => _waveformDetailSeconds = Math.Clamp(value, MinimumWaveformDetailSeconds, MaximumWaveformDetailSeconds);
    }
    public PlayerPalette Palette { get; init; }
    public PlayerColors CustomColors { get; init; } = PlayerColors.For(PlayerPalette.LavPulse);
    public PlayerTheme Theme { get; init; } = PlayerTheme.Dark;
    public NotificationCorner NotificationPosition { get; init; } = NotificationCorner.TopLeft;
    public int PinnedNotificationSeconds { get; init; } = 5;
    public int TransientNotificationSeconds { get; init; } = 8;
    public DarkBackground DarkBackground { get; init; }
    public SpectrumColorMode SpectrumColors { get; init; } = SpectrumColorMode.FrequencyGradient;
    public SpectrumFrameRate SpectrumFrameRate { get; init; }
    public bool SpectrumLevelBrightness { get; init; } = true;
    public int SpectrumMinimumBrightnessPercent { get; init; } = 5;
    public int SpectrumFullBrightnessPercent { get; init; } = 70;
    public int SpectrumTopPaddingRows { get; init; }
    public int SpectrumBottomPaddingRows { get; init; }
    public int SpectrumWidthPercent { get; init; } = 20;
    public bool ShowSpectrum { get; init; } = true;
    public bool ShowPeaks { get; init; } = true;
}

public readonly record struct PlayerColors(Color Accent, Color Alternate, Color WaveLow, Color WaveMid)
{
    private static PlayerColors FromShared(UiPalettePreset preset)
    {
        UiPalette colors = UiPaletteCatalog.Get(preset);
        return new(colors.Accent, colors.Alternate, colors.Low, colors.Mid);
    }

    private static readonly PlayerColors LavPulse = FromShared(UiPalettePreset.Laveyana);
    private static readonly PlayerColors Ocean = FromShared(UiPalettePreset.Ocean);
    private static readonly PlayerColors Warm = FromShared(UiPalettePreset.Warm);
    private static readonly PlayerColors Mint = FromShared(UiPalettePreset.Mint);

    internal static PlayerColors For(PlayerSettings settings) =>
        settings.Palette == PlayerPalette.Custom ? settings.CustomColors : For(settings.Palette);

    internal static PlayerColors For(PlayerPalette palette) => palette switch
    {
        PlayerPalette.Ocean => Ocean,
        PlayerPalette.Warm => Warm,
        PlayerPalette.Mint => Mint,
        _ => LavPulse
    };
}



