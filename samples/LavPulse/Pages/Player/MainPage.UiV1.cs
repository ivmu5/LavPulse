using Laveyana.Audio.Playback;
#if LAVPULSE_V1_UI
using Laveyana.LavPulse.Controls;
using Laveyana.Maui.UI.Animation;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.State.Collections;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windowing;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
#if LAVPULSE_V1_UI
    private readonly UiObservableCollection<TrackFile> _previewRows = new();
    private IReadOnlyList<TrackFile> _previewQueueSnapshot = [];
    private UiWorkspaceWindow? _previewWorkspace;
    private UiAnimationCoordinator? _previewAnimation;
    private UiThemeManager? _previewTheme;
    private PreviewBackgroundWork? _previewWork;

    internal UiInputRouter? PreviewInput { get; private set; }

    internal void UseUiV1(Window window, UiScope application)
    {
        var player = Content ?? throw new InvalidOperationException("The mixer view has not been created.");
        Content = null;
        try
        {
            var owner = new MauiUiDispatcher(window.Dispatcher);
            var definition = new UiWorkspaceBuilder().View(UiWorkspaceSlots.Content, _ => player)
                .Fallback("mixer", profile => profile.Place(new(UiWorkspaceSlots.Content))).Build();
            var workspace = new UiWorkspaceFactory(definition).Attach(window, application, owner);
            _previewWorkspace = workspace;
            _previewWork = new(application.Services.GetRequiredService<UiJobScheduler>());
            _previewTheme = workspace.UseTheme();
#if WINDOWS
            _previewAnimation = workspace.UseAnimations(Laveyana.Maui.UI.Windows.Display.UiWindowsFrameLoop.Start);
#elif ANDROID
            _previewAnimation = workspace.UseAnimations(draw => Laveyana.Maui.UI.Android.Display.UiAndroidFrameLoop.Start(draw) ??
                throw new InvalidOperationException("No Android display source."));
#else
            _previewAnimation = workspace.UseAnimations();
#endif
            var router = new UiInputRouter(owner);
            PreviewInput = router;
            var overlayInput = router.Register(UiInputLayer.Overlay, (input, _) =>
                ValueTask.FromResult(input.Action is UiInputAction.Back or UiInputAction.Cancel && TryDismissOverlay()
                    ? new UiInputOutcome(UiInputStatus.Handled) : default));
            var navigationInput = router.Register(UiInputLayer.Workspace, (input, _) =>
            {
                bool handled = input.Action switch
                {
                    UiInputAction.Back => TryNavigateBack(),
                    UiInputAction.Forward => TryNavigateForward(),
                    _ => false,
                };
                return ValueTask.FromResult(handled ? new UiInputOutcome(UiInputStatus.Handled) : default);
            });
            _view.UseV1Overlays(workspace.UseOverlays(router));
            window.Destroying += (_, _) => { overlayInput.Dispose(); navigationInput.Dispose(); };
            ApplyPreviewTheme(_settings);
        }
        catch
        {
            if (_previewWorkspace is { } workspace) _ = workspace.DisposeAsync();
            if (_previewWork is { } work) _ = work.DisposeAsync();
            throw;
        }
    }

    private void ApplyPreviewTheme(PlayerSettings settings)
    {
        if (_previewTheme is null || _previewAnimation is null) return;
        var colors = PlayerColors.For(settings);
        _previewTheme.Apply(new()
        {
            Mode = _view.IsLightAppearance ? UiThemeMode.Light : UiThemeMode.Dark,
            DarkBackground = settings.DarkBackground == DarkBackground.Amoled ? UiDarkBackground.Amoled : UiDarkBackground.Classic,
            Preset = UiPalettePreset.Custom,
            CustomPalette = new(colors.Accent, colors.Alternate, colors.WaveLow, colors.WaveMid),
            FontFamily = "Inter",
        });
        _previewAnimation.Configure(new() { FrameRate = (UiFrameRate)(int)settings.SpectrumFrameRate });
#if WINDOWS
        _previewAnimation.SetReducedMotion(!Laveyana.Maui.UI.Windows.Display.UiWindowsFrameLoop.SystemAnimationsEnabled);
#elif ANDROID
        _previewAnimation.SetReducedMotion(!Laveyana.Maui.UI.Android.Display.UiAndroidFrameLoop.SystemAnimationsEnabled);
#endif
    }

    private IReadOnlyList<TrackFile> RefreshPreviewRows(IReadOnlyList<TrackFile> tracks)
    {
        if (_previewWorkspace is null) return tracks;
        if (!_previewRows.SequenceEqual(tracks))
        {
            using (_previewRows.BeginUpdate())
            {
                _previewRows.Clear();
                _previewRows.AddRange(tracks);
            }
            _previewQueueSnapshot = _previewRows.ToArray();
        }
        return _previewQueueSnapshot;
    }
#endif

    private Task AnalyzeUpcomingAsync(TrackFile file)
    {
#if LAVPULSE_V1_UI
        if (_previewWork is not null)
            return _previewWork.RunAsync(PlayerBackgroundOperation.Analysis,
                stopping => _library.ScanLibraryTrackAsync(file, replaceAnalysis: false, stopping), _lifetime.Token);
#endif
        return _library.AnalyzeAsync(file);
    }

    private Task<T> CopyImportAsync<T>(Func<CancellationToken, Task<T>> copy, CancellationToken token)
    {
#if LAVPULSE_V1_UI
        if (_previewWork is not null) return _previewWork.RunAsync(PlayerBackgroundOperation.Import, copy, token);
#endif
        return Task.Run(() => copy(token), token);
    }

    private Task<T> WriteArchiveAsync<T>(Func<CancellationToken, Task<T>> write, CancellationToken token)
    {
#if LAVPULSE_V1_UI
        if (_previewWork is not null) return _previewWork.RunAsync(PlayerBackgroundOperation.Archive, write, token);
#endif
        return Task.Run(() => write(token), token);
    }

    private async Task WriteArchiveAsync(Func<CancellationToken, Task> write, CancellationToken token) =>
        await WriteArchiveAsync(async stopping => { await write(stopping).ConfigureAwait(false); return true; }, token);
}
