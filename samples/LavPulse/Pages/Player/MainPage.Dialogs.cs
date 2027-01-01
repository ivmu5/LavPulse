using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Settings;
using Laveyana.Audio.Playback;
using Microsoft.Maui.ApplicationModel;
using System.Reflection;
#if LAVPULSE_ADAPTIVE_SETTINGS && LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Animation;
#endif
#if IOS
using IosPage = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page;
using IosStatusBarHiddenMode = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.StatusBarHiddenMode;
#endif

namespace Laveyana.LavPulse;

/// <summary>Coordinates the panels and applies player preferences.</summary>
public sealed partial class MainPage
{
    private PlayerSettings? _appearanceDraft;
    private bool _applyingAppearance;
#if LAVPULSE_ADAPTIVE_SETTINGS && LAVPULSE_OWNED_WORKSPACE
    private UiAnimationCoordinator? _settingsMotion;
#endif

    private void ApplyEqualizer(EqualizerSettings settings)
    {
        _equalizer = settings;
        _playback.SetEqualizer(settings);
        _view.SetEqualizerEnabled(settings.Enabled);
    }

    private void ToggleEqualizer(bool enabled)
    {
        ApplyEqualizer(_equalizer.WithEnabled(enabled));
        PlayerPreferences.SaveEqualizer(_equalizer);
    }

    private bool OpenEqualizer() =>
#if LAVPULSE_OWNED_WORKSPACE
        RequestPrimaryPanel(PrimaryPage.Equalizer);
#else
        OpenPanel(CreateEqualizerPanel) is not null;
#endif

    private EqualizerPanel CreateEqualizerPanel() => new(_equalizer, ApplyEqualizer, ClosePanel);

    private bool OpenSettings() =>
#if LAVPULSE_OWNED_WORKSPACE
        RequestPrimaryPanel(PrimaryPage.Settings);
#else
        OpenPanel(CreateSettingsPanel) is not null;
#endif

    private PlayerSettingsPanel CreateSettingsPanel()
    {
        var settings = new PlayerSettingsPanel(_settings, value => ApplySettings(value), ClosePanel, PreviewAppearance,
                GetStorageOptions(), PickStorageFolderAsync,
                ExportReportZipAsync, ReportSummaryAsync, ClearReportsAsync,
                typeof(MainPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
#if WINDOWS
                , openDefaultApps: WinUI.WindowsFileAssociation.OpenDefaultAppsAsync
#endif
                , performanceReport: CreatePerformanceView, diagnostics: CreateDiagnosticSettings);
        settings.UpdateVisualDelaySource(_visualDelayDescription);
        settings.ExportCompactReport = audio => ExportReportZipAsync(audio, compact: true);
        settings.ExportAnnotationsReport = () => ExportReportZipAsync(includeAudio: false, compact: false, annotationsOnly: true);
#if LAVPULSE_ADAPTIVE_SETTINGS && LAVPULSE_OWNED_WORKSPACE
#if WINDOWS
        _settingsMotion?.SetReducedMotion(!Laveyana.Maui.UI.Windows.Display.UiWindowsFrameLoop.SystemAnimationsEnabled);
#elif ANDROID
        _settingsMotion?.SetReducedMotion(!Laveyana.Maui.UI.Android.Display.UiAndroidFrameLoop.SystemAnimationsEnabled);
#endif
        settings.UseSectionAnimations(_settingsMotion);
#endif
#if LAVPULSE_OWNED_WORKSPACE
        settings.PaletteNavigationRequested = (editing, colors) => _ = RequestPaletteEditingAsync(settings, editing, colors);
#if LAVPULSE_ADAPTIVE_OVERLAYS
        settings.PaletteOverlayScope = _paletteNavigation;
#endif
        settings.PaletteEditingChanged += editing => ObservePaletteVisibility(settings, editing);
#else
        settings.PaletteEditingChanged += editing =>
        {
            if (_closed || !ReferenceEquals(_view.Panel, settings)) return;
            if (editing) RecordOpeningScreen();
            else _forwardNavigation.Push(new(PlayerRouteKind.PaletteEditor));
        };
#endif
        return settings;
    }

#if !LAVPULSE_OWNED_WORKSPACE
    private TPanel? OpenPanel<TPanel>(Func<TPanel> createPanel) where TPanel : View
    {
        if (_closed || _view.Panel is not null) return null;
        long start = StartPageMeasurement();
        TPanel panel;
        try
        {
            // Complete configuration before changing the visual tree.
            panel = createPanel();
            using var activation = PreparePrimaryPanel(panel);
            activation.ApplyOrRestore();
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("ui.panel-open", ex);
            _view.Status.Text = $"Не удалось открыть панель. {ex.Message}";
            return null;
        }

        // Closing the queue editor and recording history are commit-side effects;
        // neither should run when a provisional panel fails to attach.
        RunPanelPostCommit(() => _view.CommitPrimaryPanel());
        RecordOpeningScreen();
        RunPanelPostCommit(() =>
        {
            _diagnostics.Record(Diagnostics.DiagnosticCategory.Interface, "page.opened", detail: typeof(TPanel).Name);
            RecordPageMeasurement(start, typeof(TPanel).Name);
        });
        return panel;
    }
#endif

    private void ClosePanel()
    {
        if (_view.Panel is not { } panel ||
            panel is not (TrackLibraryPanel or PlayerSettingsPanel or EqualizerPanel or TrackReportMarkPanel)) return;
#if LAVPULSE_OWNED_WORKSPACE
        _ = RequestPrimaryCloseAsync(panel);
#else
        ++_informationRequest;
        try
        {
            // Saving equalizer edits can fail. Do not remove the editor until it succeeds.
            SaveOpenEqualizer();
            using var activation = PreparePrimaryPanel(null);
            activation.ApplyOrRestore();
        }
        catch (Exception failure)
        {
            RecordDiagnosticFailure("ui.panel-close", failure);
            _view.Status.Text = $"Не удалось закрыть панель. {failure.Message}";
            return;
        }

        RecordClosingPanel(panel);
        RunPanelPostCommit(() => _diagnostics.Record(Diagnostics.DiagnosticCategory.Interface,
            "page.closed", detail: panel.GetType().Name));
#endif
    }

    private PlayerPanelActivation<View> PreparePrimaryPanel(View? next)
    {
        var previous = _view.Panel;
        var draft = _appearanceDraft;
        return new(previous, next,
            panel => PresentPrimaryPanel(panel, panel is null ? null : draft),
            panel => PresentPrimaryPanel(panel, draft),
            ReleasePrimaryPanel);
    }

    private void PresentPrimaryPanel(View? panel, PlayerSettings? draft)
    {
        var snapshot = _playback.PresentedSnapshot;
        if (panel is null) UpdatePositions(snapshot);
        _view.ShowPanel(panel, closeQueueEditor: false);
        if (!ReferenceEquals(_appearanceDraft, draft))
        {
            _appearanceDraft = draft;
            RefreshAppearance();
        }
        if (panel is not null) _view.SuspendPlayerAnimations();
        UpdatePositionRefreshInterval();
        UpdateSpectrumAnalysis();
        if (panel is null && IsPlayerVisible)
        {
            RestorePlayer(snapshot);
            if (_worker is not null) _view.StartPlaybackVisuals(() => _playback.Spectrum);
        }
    }

    private void ReleasePrimaryPanel(View panel)
    {
        // Only release a panel after it has left the visual tree permanently.
        if (panel is TrackLibraryPanel library) RunPanelPostCommit(library.Cancel);
    }

    private void RunPanelPostCommit(Action action)
    {
        try { action(); }
        catch (Exception failure)
        {
            // Post-commit reporting cannot retroactively turn a successful transition into a failure.
            try { RecordDiagnosticFailure("ui.panel-cleanup", failure); }
            catch (Exception reporting) { System.Diagnostics.Debug.WriteLine(reporting); }
        }
    }

    private void SaveOpenEqualizer()
    {
        if (_view.Panel is EqualizerPanel equalizer)
        {
            equalizer.CommitPendingEdits();
            PlayerPreferences.SaveEqualizer(_equalizer);
        }
    }

    private void PreviewAppearance(PlayerSettings draft)
    {
        _appearanceDraft = _settings with
        {
            Theme = draft.Theme,
            NotificationPosition = draft.NotificationPosition,
            DarkBackground = draft.DarkBackground,
            HideStatusBar = draft.HideStatusBar,
            Palette = draft.Palette,
            CustomColors = draft.CustomColors,
            SpectrumColors = draft.SpectrumColors,
            SpectrumFrameRate = draft.SpectrumFrameRate,
            WaveformDetailSeconds = draft.WaveformDetailSeconds
        };
        RefreshAppearance();
    }

    internal void RefreshAppearance()
    {
        if (_applyingAppearance || _closed) return;
        _applyingAppearance = true;
        try
        {
            var settings = _appearanceDraft ?? _settings;
#if LAVPULSE_ADAPTIVE_SETTINGS && LAVPULSE_OWNED_WORKSPACE
            var frameRate = (UiFrameRate)(int)settings.SpectrumFrameRate;
            if (_settingsMotion is { } motion && motion.Settings.FrameRate != frameRate)
                motion.Configure(motion.Settings with { FrameRate = frameRate });
#endif
#if !WINDOWS
            var app = Application.Current;
            if (app is not null)
                app.UserAppTheme = settings.Theme switch
                {
                    PlayerTheme.Light => AppTheme.Light,
                    PlayerTheme.Dark => AppTheme.Dark,
                    _ => AppTheme.Unspecified
                };
#endif
            _view.ApplyAppearance(settings);
            _view.SetNotificationPosition(settings.NotificationPosition);
            _view.SetNotificationTimeouts(_settings.PinnedNotificationSeconds, _settings.TransientNotificationSeconds);
            BackgroundColor = _view.BackgroundColor;
#if ANDROID
            if (Window?.Handler?.PlatformView is MainActivity activity)
                activity.ApplySystemBarAppearance(_view.IsLightAppearance, settings.HideStatusBar);
#elif IOS
            IosPage.SetPrefersStatusBarHidden(this, settings.HideStatusBar ? IosStatusBarHiddenMode.True : IosStatusBarHiddenMode.False);
#endif
        }
        finally { _applyingAppearance = false; }
    }

    private void ApplySettings(PlayerSettings value, bool save = true)
    {
        _appearanceDraft = null;
        bool replanRecommendations = value.CrossfadeMilliseconds != _settings.CrossfadeMilliseconds ||
            value.IntelligentAutoMix != _settings.IntelligentAutoMix || value.ContinuousMasterTempo != _settings.ContinuousMasterTempo;
        _settings = value;
        ConfigureManualDeckMode();
        _playback.ConfigureMix(value.AutoMix, value.IntelligentAutoMix, value.CrossfadeMilliseconds);
        _playback.SetMasterTempoEnabled(value.IntelligentAutoMix && value.ContinuousMasterTempo);
        if (replanRecommendations && _recommendations) _ = EnsureRecommendationsAsync(force: true);
        _playback.SetLoudnessNormalization(value.NormalizeLoudness);
        ApplyVisualDelay();
        _library.SetComputeBudget(value.ComputeBudget, playing: _worker is not null);
        _playback.SetComputePressureEnabled(_experimentalComputePressure && value.ComputeBudget <= 0);
        UpdateSpectrumAnalysis();
        RefreshAppearance();
        if (save)
        {
            try { PlayerPreferences.Save(value); }
            catch (Exception ex)
            {
                RecordDiagnosticFailure("settings.save", ex);
                throw;
            }
            RecordDiagnosticState("settings.changed");
#if ANDROID
            if (Window?.Handler?.PlatformView is MainActivity activity)
                activity.SetPlayerOnLockScreen(value.ShowOnLockScreen);
#endif
        }
        UpdateQueue();
    }
}





