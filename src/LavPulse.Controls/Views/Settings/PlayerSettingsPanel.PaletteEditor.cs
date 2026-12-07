using System.Globalization;
using System.Threading;
#if LAVPULSE_OWNED_WORKSPACE
using Laveyana.Maui.UI.Navigation;
#endif

namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerSettingsPanel
{
    public event Action<bool>? PaletteEditingChanged;
    private PaletteEditor? _paletteEditor;

    public bool IsPaletteEditorOpen => _paletteEditor is not null;

#if LAVPULSE_OWNED_WORKSPACE
    /// <summary>Open, cancel or accept a palette draft through the window's navigation owner.</summary>
    public Action<bool, PlayerColors?>? PaletteNavigationRequested { get; set; }
#if LAVPULSE_ADAPTIVE_OVERLAYS
    public UiNavigationScope? PaletteOverlayScope { get; set; }
#endif
    public bool CanNavigatePalette => PlayerView.FindPlayerFor(this) is not { } player ||
        (_paletteEditor is { } editor ? player.HasOnlyCustomActionOverlay(editor) : !player.HasActionOverlay);

    public IUiNavigationActivation PreparePaletteTransition(bool editing, PlayerColors? acceptedColors)
    {
        if (!CanNavigatePalette) throw new InvalidOperationException("Another overlay owns the window.");
        return new PaletteActivation(this, _paletteEditor,
            editing ? _paletteEditor ?? CreatePaletteEditor() : null, acceptedColors);
    }

    private sealed class PaletteActivation(PlayerSettingsPanel panel, PaletteEditor? previous,
        PaletteEditor? next, PlayerColors? acceptedColors) : IUiNavigationActivation
    {
        private readonly PlayerSettings _previousSettings = panel._settings;
        private bool _attempted, _settingsChanged;

        public ValueTask ApplyAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(panel._paletteEditor, previous) || !panel.CanNavigatePalette)
                throw new InvalidOperationException("The palette changed before apply.");
            if (ReferenceEquals(previous, next)) return ValueTask.CompletedTask;
            _attempted = true;
            if (previous is not null && !panel.TryClosePaletteEditor())
                throw new InvalidOperationException("The palette could not close.");
            if (next is not null && !panel.AttachPaletteEditor(next))
                throw new InvalidOperationException("The palette could not open.");
            if (next is null && acceptedColors is { } colors)
            {
                _settingsChanged = true;
                panel.AcceptPaletteColors(colors);
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask RollbackAsync()
        {
            if (!_attempted) return ValueTask.CompletedTask;
            Exception? failure = null;
            try
            {
                if (_settingsChanged)
                {
                    panel._settings = _previousSettings;
                    panel._previewAppearance?.Invoke(_previousSettings);
                    panel.ShowSection(panel._activeSection, commit: false);
                }
            }
            catch (Exception error) { failure = error; }

            try
            {
                if (!ReferenceEquals(panel._paletteEditor, previous))
                {
                    panel.TryClosePaletteEditor();
                    if (previous is not null && !panel.AttachPaletteEditor(previous))
                        throw new InvalidOperationException("The previous palette could not be restored.");
                }
            }
            catch (Exception error) when (failure is not null)
            {
                throw new AggregateException(failure, error);
            }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#endif

    private void RequestPaletteOpen()
    {
#if LAVPULSE_OWNED_WORKSPACE
        if (PaletteNavigationRequested is { } request) { request(true, null); return; }
#endif
        TryOpenPaletteEditor();
    }

    public bool TryOpenPaletteEditor()
    {
        if (_paletteEditor is not null) return false;
        return AttachPaletteEditor(CreatePaletteEditor());
    }

    private PaletteEditor CreatePaletteEditor()
    {
        PaletteEditor? editor = null;
        editor = new(_settings, colors =>
        {
            if (!ReferenceEquals(_paletteEditor, editor)) return;
#if LAVPULSE_OWNED_WORKSPACE
            if (PaletteNavigationRequested is { } request) { request(false, colors); return; }
#endif
            _settings = _settings with { Palette = PlayerPalette.Custom, CustomColors = colors };
            _previewAppearance?.Invoke(_settings);
            TryClosePaletteEditor();
            ShowSection(_activeSection, commit: false);
        }, () =>
        {
            if (!ReferenceEquals(_paletteEditor, editor)) return;
#if LAVPULSE_OWNED_WORKSPACE
            if (PaletteNavigationRequested is { } request) { request(false, null); return; }
#endif
            TryClosePaletteEditor();
        }, useLocalBackdrop: PlayerView.FindPlayerFor(this) is null);
        return editor;
    }

    private void AcceptPaletteColors(PlayerColors colors)
    {
        _settings = _settings with { Palette = PlayerPalette.Custom, CustomColors = colors };
        _previewAppearance?.Invoke(_settings);
        ShowSection(_activeSection, commit: false);
    }

    private bool AttachPaletteEditor(PaletteEditor editor)
    {
        if (_paletteEditor is not null) return false;
        var player = PlayerView.FindPlayerFor(this);
        _paletteEditor = editor;
        if (player is not null)
        {
#if LAVPULSE_ADAPTIVE_OVERLAYS
            if (PaletteOverlayScope is { } scope)
            {
                try
                {
                    if (!player.TryShowSharedCustomOverlay(editor, scope, PaletteEditorClosed))
                    {
                        _paletteEditor = null;
                        return false;
                    }
                }
                catch
                {
                    _paletteEditor = null;
                    throw;
                }
            }
            else
#endif
            if (!player.TryShowCustomActionOverlay(editor, PaletteEditorClosed,
#if LAVPULSE_OWNED_WORKSPACE
                navigationOwned: PaletteNavigationRequested is not null
#else
                navigationOwned: false
#endif
                ))
            {
                _paletteEditor = null;
                return false;
            }
        }
        else
        {
            _paletteEditorHost.Content = editor;
            _settingsLayout.IsEnabled = false;
            _paletteEditorHost.IsVisible = true;
        }
        PaletteEditingChanged?.Invoke(true);
        return true;
    }

    /// <summary>Dismisses the palette editor first when the platform's Back action is used.</summary>
    public bool TryClosePaletteEditor()
    {
        if (_paletteEditor is not { } editor) return false;
        if (PlayerView.FindPlayerFor(this) is { } player)
        {
            if (player.TryCloseCustomActionOverlay(editor)) return true;
#if LAVPULSE_ADAPTIVE_OVERLAYS
            if (PaletteOverlayScope is not null) return false;
#endif
        }
        PaletteEditorClosed();
        return true;
    }

    private void PaletteEditorClosed()
    {
        _paletteEditor = null;
        _paletteEditorHost.IsVisible = false;
        _paletteEditorHost.Content = null;
        _settingsLayout.IsEnabled = true;
        PaletteEditingChanged?.Invoke(false);
    }

    private sealed class PaletteEditor : ContentView
    {
        private enum Role { Accent, Alternate, Low, Mid }

        private static readonly (Role Value, string Label)[] Roles =
            [(Role.Accent, "Акцент"), (Role.Alternate, "Дополнительный цвет"), (Role.Low, "Низкие"), (Role.Mid, "Средние")];
        private static readonly string[] Channels = ["R", "G", "B"];
        private readonly BoxView[] _swatches = new BoxView[Roles.Length];
        private readonly Slider[] _channels = new Slider[Channels.Length];
        private readonly Label[] _channelValues = new Label[Channels.Length];
        private readonly PaletteColorPicker _picker = new();
        private readonly Entry _hex = new()
        {
            Placeholder = "#RRGGBB",
            MaxLength = 7,
            FontFamily = "Inter",
            MinimumWidthRequest = 110
        };
        private readonly Label _validation = MixerStyle.Label("Формат цвета: #RRGGBB", 12, MixerColor.Preview);
        private readonly Button _apply = MixerStyle.Button("Сохранить", primary: true, icon: "player_confirm.png");
        private readonly PlayerSettings _spectrumAppearance;
        private readonly PlayerSettings _appearance;
        private readonly SpectrumDrawable _spectrum;
        private readonly GraphicsView _preview;
        private PlayerColors _colors;
        private Role _role;
        private bool _updatingInputs;

        public PaletteEditor(PlayerSettings settings, Action<PlayerColors> apply, Action dismiss, bool useLocalBackdrop)
        {
            _colors = settings.CustomColors;
            _appearance = settings with { Palette = PlayerPalette.Custom };
            var previewSettings = settings with { SpectrumLevelBrightness = false };
            _spectrumAppearance = SpectrumPreviewSettings(previewSettings, settings.SpectrumColors);
            var theme = CreatePreviewTheme();
            _preview = CreateSpectrumPreview(previewSettings, theme.Visualization, settings.SpectrumColors, out _spectrum, theme.IsLight);
            _preview.HeightRequest = 48;

            var heading = MixerStyle.Label("Пользовательская палитра", 20, bold: true);
            SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
            MixerStyle.StyleEntry(_hex);
            SemanticProperties.SetDescription(_hex, "Цвет в формате RGB HEX");
            _hex.TextChanged += (_, args) =>
            {
                if (_updatingInputs) return;
                var text = (args.NewTextValue ?? string.Empty).AsSpan().Trim();
                if (text.Length > 0 && text[0] == '#') text = text[1..];
                if (text.Length == 6 && int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
                {
                    SetColor(Color.FromInt(unchecked((int)0xFF000000) | rgb), syncHex: false);
                    return;
                }
                _validation.IsVisible = true;
                _apply.IsEnabled = false;
            };

            var inputs = new VerticalStackLayout { Spacing = 7 };
            inputs.Add(Select("Цветовой элемент", Roles, Role.Accent, role =>
            {
                var swatch = new BoxView { Color = ReadColor(role), CornerRadius = 4 };
                _swatches[(int)role] = swatch;
                return swatch;
            }, role =>
            {
                _role = role;
                SyncInputs(ReadColor(role), syncHex: true);
            }));
            _picker.ColorPicked += color => SetColor(color, syncHex: true, syncPicker: false);
            inputs.Add(_picker);
            var colorControls = new VerticalStackLayout { Spacing = 7 };
            colorControls.Add(ControlRow("HEX", _hex));
            colorControls.Add(_validation);
            for (int channel = 0; channel < Channels.Length; channel++)
            {
                var slider = new Slider { Minimum = 0, Maximum = 255 };
                MixerStyle.StyleSlider(slider);
                SemanticProperties.SetDescription(slider, $"Канал {Channels[channel]}");
                _channels[channel] = slider;
                slider.ValueChanged += (_, _) =>
                {
                    if (_updatingInputs) return;
                    SetColor(Color.FromRgb((int)Math.Round(_channels[0].Value), (int)Math.Round(_channels[1].Value),
                        (int)Math.Round(_channels[2].Value)), syncHex: true);
                };
                var row = new Grid { ColumnDefinitions = [new(22), new(GridLength.Star), new(28)], ColumnSpacing = 4 };
                var label = MixerStyle.Label(Channels[channel], 13);
                label.VerticalOptions = LayoutOptions.Center;
                row.Add(label);
                row.Add(slider, 1);
                var value = MixerStyle.Label("00", 13, MixerColor.Muted);
                value.VerticalOptions = LayoutOptions.Center;
                value.HorizontalTextAlignment = TextAlignment.End;
                _channelValues[channel] = value;
                row.Add(value, 2);
                colorControls.Add(row);
            }
            colorControls.Add(MixerStyle.Label("Мастер-спектр", 13));
            colorControls.Add(_preview);
            var inputScroll = new ScrollView { Content = inputs };
            var controlScroll = new ScrollView { IsVisible = false };
            inputs.Add(colorControls);

            var cancel = MixerStyle.IconButton("player_cancel.png", 44);
            SemanticProperties.SetDescription(cancel, "Отмена");
            ToolTipProperties.SetText(cancel, "Отмена");
            cancel.Clicked += (_, _) => dismiss();
            _apply.Clicked += (_, _) => apply(_colors);
            var actions = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 8 };
            actions.Add(cancel);
            actions.Add(_apply, 1);

            var layout = new Grid
            {
                RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
                ColumnDefinitions = [new(GridLength.Star), new(0)],
                RowSpacing = 10
            };
            layout.Add(heading);
            Grid.SetColumnSpan(heading, 2);
            layout.Add(inputScroll, row: 1);
            layout.Add(controlScroll, 1, 1);
            layout.Add(actions, row: 2);
            Grid.SetColumnSpan(actions, 2);
            var dialog = new Border { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
            MixerStyle.StyleCard(dialog, layout);
            MixerStyle.UseColor(dialog, BackgroundColorProperty, MixerColor.Overlay);
            var overlay = new Grid
            {
                Padding = 16,
                Children = { dialog }
            };
            if (useLocalBackdrop) MixerStyle.UseColor(overlay, BackgroundColorProperty, MixerColor.Scrim);
            bool split = false;
            overlay.SizeChanged += (_, _) =>
            {
                bool nextSplit = overlay.Width >= 600 && overlay.Width > overlay.Height;
                if (overlay.Width > 32) dialog.WidthRequest = Math.Min(nextSplit ? 800 : 480, overlay.Width - 32);
                if (overlay.Height > 32) dialog.MaximumHeightRequest = overlay.Height - 32;
                if (split == nextSplit) return;
                split = nextSplit;
                layout.ColumnDefinitions[1].Width = split ? GridLength.Star : new GridLength(0);
                layout.ColumnSpacing = split ? 12 : 0;
                if (split)
                {
                    inputs.Children.Remove(colorControls);
                    controlScroll.Content = colorControls;
                }
                else
                {
                    controlScroll.Content = null;
                    inputs.Add(colorControls);
                }
                controlScroll.IsVisible = split;
            };
            SyncInputs(ReadColor(_role), syncHex: true);
            Content = overlay;
        }

        private Color ReadColor(Role role) => role switch
        {
            Role.Accent => _colors.Accent,
            Role.Alternate => _colors.Alternate,
            Role.Low => _colors.WaveLow,
            _ => _colors.WaveMid
        };

        private void SetColor(Color color, bool syncHex, bool syncPicker = true)
        {
            _colors = _role switch
            {
                Role.Accent => _colors with { Accent = color },
                Role.Alternate => _colors with { Alternate = color },
                Role.Low => _colors with { WaveLow = color },
                _ => _colors with { WaveMid = color }
            };
            _swatches[(int)_role].Color = color;
            var theme = CreatePreviewTheme();
            if (_spectrum.SetAppearance(theme.Visualization, _spectrumAppearance, theme.IsLight)) _preview.Invalidate();
            SyncInputs(color, syncHex, syncPicker);
        }

        private MixerTheme CreatePreviewTheme() =>
            MixerTheme.Create(_appearance with { CustomColors = _colors }, MixerTheme.SystemTheme);

        private void SyncInputs(Color color, bool syncHex, bool syncPicker = true)
        {
            _updatingInputs = true;
            color.ToRgb(out byte red, out byte green, out byte blue);
            _channels[0].Value = red;
            _channels[1].Value = green;
            _channels[2].Value = blue;
            _channelValues[0].Text = red.ToString("X2");
            _channelValues[1].Text = green.ToString("X2");
            _channelValues[2].Text = blue.ToString("X2");
            if (syncHex) _hex.Text = $"#{red:X2}{green:X2}{blue:X2}";
            if (syncPicker) _picker.SetColor(color);
            _validation.IsVisible = false;
            _apply.IsEnabled = true;
            _updatingInputs = false;
        }
    }
}
