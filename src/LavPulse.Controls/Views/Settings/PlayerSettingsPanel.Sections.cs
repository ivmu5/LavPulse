namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerSettingsPanel
{
    private View CreateComputeBudgetSection()
    {
        int processors = Environment.ProcessorCount;
        int maximum = ComputeBudgetPolicy.MaximumFor(processors);
        int automatic = ComputeBudgetPolicy.Resolve(ComputeBudgetPolicy.Automatic, processors);
        int selected = Math.Clamp(_settings.ComputeBudget, ComputeBudgetPolicy.Automatic, maximum);
        View parallelism;
        if (maximum <= 8)
        {
            (int Value, string Label)[] options =
            [
                .. Enumerable.Range(ComputeBudgetPolicy.Minimum, maximum).Select(count => (count, count.ToString()))
            ];
            parallelism = Select("Вычислительный бюджет", options, selected, preview: null,
                value => _settings = _settings with { ComputeBudget = value }, maxColumns: 4,
                trailing: (ComputeBudgetPolicy.Automatic, $"Авто\n({automatic})"));
        }
        else
        {
            var number = Number($"Вычислительный бюджет (1–{maximum}, 0 — Авто)", "",
                new(0, maximum, 0, 1), selected, value => _settings = _settings with { ComputeBudget = value });
            var auto = MixerStyle.Button($"Авто\n({automatic})");
            auto.LineBreakMode = LineBreakMode.WordWrap;
            auto.VerticalOptions = LayoutOptions.Fill;
            void UpdateAuto() => MixerStyle.UseColor(auto, BackgroundColorProperty,
                number.Input.Value == 0 ? MixerColor.Selected : MixerColor.Button);
            auto.Clicked += (_, _) => { number.Input.SelectPreset(0); UpdateAuto(); };
            number.Input.ValueChanged += _ => UpdateAuto();
            SemanticProperties.SetDescription(auto, $"Автоматический вычислительный бюджет, {automatic}");
            UpdateAuto();
            var compact = new Grid
            {
                ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 6
            };
            compact.Add(number.Row);
            compact.Add(auto, 1);
            parallelism = compact;
        }
        var workerHint = MixerStyle.Label("Общий лимит для анализа, декодирования, тегов и обложек. " +
            "Один слот зарезервирован для подготовки PCM. Авто при воспроизведении освобождает ещё один " +
            "обычный слот, если это возможно. При бюджете 1 подготовка и одна фоновая задача могут " +
            "выполняться одновременно. Это не количество всех потоков процесса.", 11, MixerColor.Muted);
        return Section("Вычислительные ресурсы", parallelism, workerHint);
    }

    private View CreateAnalysisSection()
    {
        var scrollReturn = Number("Возврат к активным трекам", "с",
            new(0, PlayerSettings.MaximumScanReturnSeconds, PlayerSettings.DefaultScanReturnSeconds, 1),
            _settings.ScanReturnSeconds, value => _settings = _settings with { ScanReturnSeconds = value });
        var hint = MixerStyle.Label("После ручной прокрутки история остаётся на экране до истечения указанного времени. " +
            "0 — не возвращаться автоматически. Настройка не влияет на очередь воспроизведения.", 11, MixerColor.Muted);
        var analysisAhead = Number("Анализировать следующих треков", "тр.",
            new(0, PlayerSettings.MaximumQueueAnalysisLookahead, PlayerSettings.DefaultQueueAnalysisLookahead, 1),
            _settings.QueueAnalysisLookahead, value => _settings = _settings with { QueueAnalysisLookahead = value });
        var pcmAhead = Number("Предзагружать следующих треков", "тр.",
            new(1, PlayerSettings.MaximumQueuePcmLookahead, PlayerSettings.DefaultQueuePcmLookahead, 1),
            _settings.QueuePcmLookahead, value => _settings = _settings with { QueuePcmLookahead = value });
        var queueHint = MixerStyle.Label("Анализ сохраняет BPM и волны без полного PCM. 0 отключает отдельный фоновый анализ. " +
            "Предзагрузка готовит звук для переходов (минимум 1); она также анализирует ещё не изученные треки. " +
            "PCM вне заданного горизонта удаляется, когда деки его больше не используют.", 11, MixerColor.Muted);
        return new VerticalStackLayout { Spacing = 8, Children =
            { Section("Очередь и предзагрузка", analysisAhead.Row, pcmAhead.Row, queueHint),
              Section("Прокрутка анализа", scrollReturn.Row, hint) } };
    }

    private View CreatePlaybackSection()
    {
        var defaults = new PlayerSettings();
        var fadeIn = Number("Нарастание громкости при запуске", "мс", new(0, 3000, defaults.FadeInMilliseconds, 50),
            _settings.FadeInMilliseconds, value => _settings = _settings with { FadeInMilliseconds = value });
        var fadeOut = Number("Затухание громкости при паузе", "мс", new(0, 3000, defaults.FadeOutMilliseconds, 50),
            _settings.FadeOutMilliseconds, value => _settings = _settings with { FadeOutMilliseconds = value });
        var crossfade = Number("Длительность перехода", "мс", new(0, 12000, defaults.CrossfadeMilliseconds, 100),
            _settings.CrossfadeMilliseconds, value => _settings = _settings with { CrossfadeMilliseconds = value });
        var intelligentAutoMix = Toggle("Интеллектуальный автомикс", _settings.IntelligentAutoMix,
            value => _settings = _settings with { IntelligentAutoMix = value });
        var masterTempo = Toggle("Общий BPM DJ-сета", _settings.ContinuousMasterTempo,
            value => _settings = _settings with { ContinuousMasterTempo = value });
        var autoMix = Toggle("Автоматический переход в конце", _settings.AutoMix,
            value => _settings = _settings with { AutoMix = value });
        var transitionHint = MixerStyle.Label("При автоматическом или ручном переходе подбирает входной удар, " +
            "при необходимости пропускает часть вступления и подстраивает темп только следующего трека (80–120%). " +
            "Общий BPM сохраняет темп между треками и плавно корректирует большие отклонения; без этой настройки темп возвращается к исходному. " +
            "При недостаточных данных используется обычный кроссфейд.", 11, MixerColor.Muted);
        var normalize = Toggle("Выравнивать громкость треков (LUFS)", _settings.NormalizeLoudness,
            value => _settings = _settings with { NormalizeLoudness = value });
        var loudnessHint = MixerStyle.Label("Цель −14 LUFS, усиление не более 6 дБ. " +
            "Треки без измерения остаются без коррекции. Это не лимитер и не гарантия true peak.", 11, MixerColor.Muted);
        var sections = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Section("Плавное воспроизведение", Pair(fadeIn.Row, fadeOut.Row)),
                Section("Переход между треками", autoMix, crossfade.Row, intelligentAutoMix, masterTempo, transitionHint),
                Section("Громкость", normalize, loudnessHint)
            }
        };
        var queueReturn = Number("Возврат к текущему треку", "с",
            new(0, PlayerSettings.MaximumQueueReturnSeconds, PlayerSettings.DefaultQueueReturnSeconds, 1),
            _settings.QueueReturnSeconds, value => _settings = _settings with { QueueReturnSeconds = value });
        sections.Add(Section("Очередь воспроизведения", queueReturn.Row,
            MixerStyle.Label("После бездействия текущий трек выравнивается по верхнему краю списка. 0 — не возвращаться автоматически.", 11, MixerColor.Muted)));
        return sections;
    }

    private View CreateSystemSection()
    {
        var sections = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { CreateVisualDelaySection(), CreateFileAssociationSection() }
        };
#if ANDROID
        var lockScreen = Toggle("Плеер на экране блокировки", _settings.ShowOnLockScreen,
            value => _settings = _settings with { ShowOnLockScreen = value });
        sections.Add(Section("Экран блокировки", lockScreen));
#endif
        return sections;
    }

    private View CreateSwipeSettings()
    {
        var all = Enum.GetValues<ListSwipeAction>();
        var queue = all.Where(a => a is not (ListSwipeAction.AddToQueue or ListSwipeAction.RemoveFromStorage)).ToArray();
        View Example(string title, ListSwipeAction[] choices, ListSwipeAction right, ListSwipeAction left,
            Action<ListSwipeAction> setRight, Action<ListSwipeAction> setLeft)
        {
            var leftButton = CreateSwipeChoice(right, compact: true);
            var rightButton = CreateSwipeChoice(left, compact: true);
            BindChoice(leftButton, right, setRight, choices, "Слева направо →");
            BindChoice(rightButton, left, setLeft, choices, "← Справа налево");

            var track = new Grid
            {
                ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
                ColumnSpacing = 5, Padding = new Thickness(6, 4),
                VerticalOptions = LayoutOptions.Fill
            };
            MixerStyle.UseColor(track, BackgroundColorProperty, MixerColor.Button);
            var art = new Image { WidthRequest = 23, HeightRequest = 23, VerticalOptions = LayoutOptions.Center };
            MixerStyle.UseIcon(art, Image.SourceProperty, "player_file.png");
            track.Add(art);
            var trackName = MixerStyle.Label("Трек", 12, bold: true);
            trackName.LineBreakMode = LineBreakMode.TailTruncation;
            track.Add(new VerticalStackLayout
            {
                Spacing = 2, VerticalOptions = LayoutOptions.Center,
                Children = { trackName, MixerStyle.Label("Исполнитель", 10, MixerColor.Muted) }
            }, 1);

            var sample = new Grid
            {
                ColumnDefinitions = [new(GridLength.Star), new(new GridLength(1.4, GridUnitType.Star)), new(GridLength.Star)],
                ColumnSpacing = 4, RowSpacing = 3,
                RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)]
            };
            sample.Add(DirectionLabel("→"), 0, 0);
            sample.Add(DirectionLabel("←"), 2, 0);
            sample.Add(leftButton, 0, 1);
            sample.Add(track, 1, 1);
            sample.Add(rightButton, 2, 1);
            return new VerticalStackLayout
            {
                Spacing = 5,
                Children = { MixerStyle.Label(title, 15, MixerColor.Accent, bold: true), sample }
            };
        }

        void BindChoice(Button current, ListSwipeAction selected, Action<ListSwipeAction> update,
            ListSwipeAction[] choices, string direction)
        {
            current.Clicked += async (_, _) =>
            {
                var palette = PlayerColors.For(_settings);
                var options = choices.Select(action => new ActionMenuOption(action.ToString(),
                    ListActionText.Label(action), ListActionText.Icon(action), action == selected,
                    ListActionText.Tint(action, palette))).ToArray();
                string? value = await PlayerView.ChooseDropdownAsync(current, direction, options);
                if (value is null || !Enum.TryParse<ListSwipeAction>(value, out var action) || !choices.Contains(action)) return;
                selected = action;
                update(action);
                ApplySwipeChoice(current, action);
            };
        }

        return Section("Свайпы в списках",
            Example("Очередь", queue, _settings.QueueSwipeRight, _settings.QueueSwipeLeft,
                a => _settings = _settings with { QueueSwipeRight = a },
                a => _settings = _settings with { QueueSwipeLeft = a }),
            Example("Медиатека", all, _settings.LibrarySwipeRight, _settings.LibrarySwipeLeft,
                a => _settings = _settings with { LibrarySwipeRight = a },
                a => _settings = _settings with { LibrarySwipeLeft = a }),
            MixerStyle.Label("Нажмите на действие слева или справа, чтобы изменить его. Значки и цвета совпадают со свайпами в списках.", 11, MixerColor.Muted));
    }

    private static Label DirectionLabel(string text)
    {
        var label = MixerStyle.Label(text, 13, MixerColor.Muted);
        label.HorizontalTextAlignment = TextAlignment.Center;
        return label;
    }

    private Button CreateSwipeChoice(ListSwipeAction action, bool compact)
    {
        var button = MixerStyle.Button("", stacked: compact);
        button.HorizontalOptions = LayoutOptions.Fill;
        button.VerticalOptions = LayoutOptions.Fill;
        button.FontSize = compact ? MixerStyle.PhoneFont(11, 10) : 12;
        button.Padding = compact ? new Thickness(3, 4) : new Thickness(8, 5);
        button.LineBreakMode = LineBreakMode.WordWrap;
        MixerStyle.UseReadableButtonText(button);
        button.ContentLayout = new(compact ? Button.ButtonContentLayout.ImagePosition.Top :
            Button.ButtonContentLayout.ImagePosition.Left, 4);
        ApplySwipeChoice(button, action);
        return button;
    }

    private void ApplySwipeChoice(Button button, ListSwipeAction action)
    {
        button.Text = ListActionText.Label(action);
        MixerStyle.UseIcon(button, Button.ImageSourceProperty, ListActionText.Icon(action));
        button.RemoveDynamicResource(BackgroundColorProperty);
        if (action == ListSwipeAction.None)
            MixerStyle.UseColor(button, BackgroundColorProperty, MixerColor.Surface);
        else
            button.BackgroundColor = ListActionText.Tint(action, PlayerColors.For(_settings));
        SemanticProperties.SetDescription(button, ListActionText.Label(action));
    }

    private View CreateFileAssociationSection()
    {
#if WINDOWS
        const string instructions = "Выбери LavPulse для нужных музыкальных форматов в параметрах Windows. " +
            "Также можно нажать правой кнопкой на файл → Открыть с помощью → Выбрать другое приложение.";
#elif ANDROID
        const string instructions = "Открой музыкальный файл в файловом менеджере, выбери LavPulse и нажми «Всегда», " +
            "если Android предлагает этот вариант. При необходимости сбрось прежнее приложение по умолчанию.";
#elif MACCATALYST
        const string instructions = "В Finder открой свойства музыкального файла (⌘I), выбери LavPulse в «Открывать в программе» " +
            "и нажми «Изменить все» для этого формата.";
#else
        const string instructions = "В приложении «Файлы» удерживай музыкальный файл и выбери «Открыть с помощью» → LavPulse. " +
            "Если доступен выбор «Всегда открывать в», его можно изменить в свойствах файла.";
#endif
        var status = MixerStyle.Label(instructions, 11, MixerColor.Muted);
        var content = new VerticalStackLayout { Spacing = 8, Children = { status } };
        if (_openDefaultApps is not null)
        {
            var open = MixerStyle.Button("Назначить плеером по умолчанию");
            open.HorizontalOptions = LayoutOptions.Fill;
            open.Clicked += async (_, _) =>
            {
                open.IsEnabled = false;
                try
                {
                    string? error = await _openDefaultApps();
                    status.Text = error ?? instructions;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    status.Text = "Не удалось открыть настройки ОС. " + instructions;
                }
                finally { open.IsEnabled = true; }
            };
            content.Add(open);
        }
        return Section("Открытие музыкальных файлов", content);
    }

    private View CreateDeckSection()
    {
        var detail = Number("Временной диапазон детальной волны", "с",
            new(PlayerSettings.MinimumWaveformDetailSeconds, PlayerSettings.MaximumWaveformDetailSeconds,
                PlayerSettings.DefaultWaveformDetailSeconds, PlayerSettings.WaveformDetailStepSeconds),
            _settings.WaveformDetailSeconds, value =>
            {
                _settings = _settings with { WaveformDetailSeconds = value };
                _previewAppearance?.Invoke(_settings);
            });
        var presets = MixerStyle.ActionRow(new[] { 1, 3, 5, 15, 30 }.Select(seconds =>
        {
            var button = MixerStyle.Button($"{seconds} с");
            SemanticProperties.SetDescription(button, $"Окно детальной волны, {seconds} с");
            button.Clicked += (_, _) => detail.Input.SelectPreset(seconds);
            return (View)button;
        }).ToArray());
        var detailed = Select("Детальная волна",
            [(DeckWaveformMode.Color, "Цветная"), (DeckWaveformMode.BeatGrid, "Сетка долей"),
             (DeckWaveformMode.Transients, "Удары и сетка")],
            _settings.DetailedWaveform, CreateDetailedTimelinePreview,
            mode => _settings = _settings with { DetailedWaveform = mode });
        int overviewChoice = !_settings.WaveformOverview ? 0 : _settings.WaveformOverviewBeatGrid ? 2 : 1;
        var overview = Select("Обзорная волна", [(0, "Полоса прогресса"), (1, "Цветная"), (2, "Цветная с сеткой")],
            overviewChoice, CreateTimelinePreview,
            value => _settings = _settings with { WaveformOverview = value != 0, WaveformOverviewBeatGrid = value == 2 });
        var hint = MixerStyle.Label("Сетка долей отображается на участках с определённым темпом. " +
            "Режим «Удары и сетка» дополнительно отображает обнаруженные атаки.", 11, MixerColor.Muted);
        return Section("Отображение волн", detail.Row, presets, detailed, overview, hint);
    }

    private View CreateColorSection()
    {
        var samples = new List<Action>();
        var previews = new List<(SpectrumColorMode Mode, SpectrumDrawable Drawable, GraphicsView View)>();
        void Preview(PlayerSettings settings)
        {
            _settings = settings;
            _previewAppearance?.Invoke(settings);
            var theme = MixerTheme.Create(settings, MixerTheme.SystemTheme);
            foreach (var sample in samples) sample();
            foreach (var preview in previews)
            {
                if (preview.Drawable.SetAppearance(theme.Visualization, SpectrumPreviewSettings(settings, preview.Mode), theme.IsLight))
                    preview.View.Invalidate();
            }
        }

        var themeOptions = Select("Тема", [(PlayerTheme.System, "Системная"), (PlayerTheme.Dark, "Тёмная"),
            (PlayerTheme.Light, "Светлая")], _settings.Theme,
            mode => ThemePreview(() => _settings with { Theme = mode }, mode == PlayerTheme.System, samples),
            mode => Preview(_settings with { Theme = mode }));
        var backgrounds = Select("Фон тёмной темы", [(DarkBackground.Classic, "Обычный"), (DarkBackground.Amoled, "AMOLED")],
            _settings.DarkBackground,
            background => ThemePreview(() => _settings with { Theme = PlayerTheme.Dark, DarkBackground = background }, false, samples),
            background => Preview(_settings with { DarkBackground = background }));
        var spectrum = Select("Цвет мастер-спектра",
            [(SpectrumColorMode.Split, "Два цвета"), (SpectrumColorMode.FrequencyGradient, "Градиент по частотам"),
             (SpectrumColorMode.Monochrome, "Однотонный")],
            _settings.SpectrumColors, mode =>
            {
                var theme = MixerTheme.Create(_settings, MixerTheme.SystemTheme);
                var view = CreateSpectrumPreview(_settings, theme.Visualization, mode, out var drawable, theme.IsLight);
                previews.Add((mode, drawable, view));
                return view;
            }, mode => Preview(_settings with { SpectrumColors = mode }));
        var palette = Select("Палитра", [(PlayerPalette.LavPulse, "Laveyana"), (PlayerPalette.Ocean, "Океан"),
            (PlayerPalette.Warm, "Тёплая"), (PlayerPalette.Mint, "Mint"), (PlayerPalette.Custom, "Пользовательская")], _settings.Palette,
            choice => CreatePalettePreview(PlayerColors.For(_settings with { Palette = choice })),
            choice => Preview(_settings with { Palette = choice }));
        var edit = MixerStyle.Button("Редактор палитры");
        edit.HorizontalOptions = LayoutOptions.Fill;
        edit.Clicked += (_, _) => RequestPaletteOpen();
        var sections = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { Section("Тема интерфейса", themeOptions, backgrounds) }
        };
#if ANDROID || IOS
        sections.Add(Section("Экран", Toggle("Скрывать строку состояния", _settings.HideStatusBar, value =>
        {
            _settings = _settings with { HideStatusBar = value };
            _previewAppearance?.Invoke(_settings);
        })));
#endif
        sections.Add(Section("Цветовая палитра", palette, edit, spectrum));
        return sections;
    }

    private View CreateFrameRateSection()
    {
        string autoLabel = "Авто\n(дисплей)";
        try
        {
            double refresh = Microsoft.Maui.Devices.DeviceDisplay.Current.MainDisplayInfo.RefreshRate;
            if (double.IsFinite(refresh) && refresh > 0) autoLabel = $"Авто\n({refresh:0} FPS)";
        }
        catch (Exception failure) when (failure is NotSupportedException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine(failure);
        }
        var frameRate = Select("Частота анимаций (FPS)",
            [(SpectrumFrameRate.Fps30, "30"), (SpectrumFrameRate.Fps60, "60"),
             (SpectrumFrameRate.Fps90, "90"), (SpectrumFrameRate.Fps120, "120"),
             (SpectrumFrameRate.Fps144, "144"), (SpectrumFrameRate.Fps165, "165"),
             (SpectrumFrameRate.Fps240, "240"), (SpectrumFrameRate.Fps360, "360")
            ], _settings.SpectrumFrameRate, preview: null, value =>
            {
                _settings = _settings with { SpectrumFrameRate = value };
                _previewAppearance?.Invoke(_settings);
            }, maxColumns: 4, trailing: (SpectrumFrameRate.Automatic, autoLabel));
        var hint = MixerStyle.Label("Максимальная частота обновления анимаций. Авто показывает оценку частоты основного дисплея при открытии раздела. " +
            "Реальная частота зависит от активного дисплея и производительности устройства.", 12, MixerColor.Muted);
        return new VerticalStackLayout
        {
            Spacing = 8,
            Children = { Section("Частота анимаций", frameRate, hint), CreateComputeBudgetSection() }
        };
    }

    private View CreateSpectrumSection()
    {
        var defaults = new PlayerSettings();
        var spectrum = Toggle("Мастер-спектр", _settings.ShowSpectrum,
            value => _settings = _settings with { ShowSpectrum = value });
        var peaks = Toggle("Пиковые метки", _settings.ShowPeaks,
            value => _settings = _settings with { ShowPeaks = value });
        var width = Number("Ширина с каждой стороны", "%",
            new(0, PlayerSettings.MaximumSpectrumWidthPercent, defaults.SpectrumWidthPercent, 1),
            _settings.SpectrumWidthPercent, value => _settings = _settings with { SpectrumWidthPercent = value });
        var top = Number("Отступ сверху", "полосы",
            new(0, PlayerSettings.MaximumSpectrumPaddingRows, defaults.SpectrumTopPaddingRows, 1),
            _settings.SpectrumTopPaddingRows, value => _settings = _settings with { SpectrumTopPaddingRows = value });
        var bottom = Number("Отступ снизу", "полосы",
            new(0, PlayerSettings.MaximumSpectrumPaddingRows, defaults.SpectrumBottomPaddingRows, 1),
            _settings.SpectrumBottomPaddingRows, value => _settings = _settings with { SpectrumBottomPaddingRows = value });
        return new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Section("Отображение", Pair(spectrum, peaks)),
                Section("Размеры и отступы", width.Row, Pair(top.Row, bottom.Row)),
                CreateBrightnessSection()
            }
        };
    }

    private View CreateBrightnessSection()
    {
        var defaults = new PlayerSettings();
        var brightness = Number("Минимальная яркость", "%",
            new(0, 100, defaults.SpectrumMinimumBrightnessPercent, 1), _settings.SpectrumMinimumBrightnessPercent,
            value => _settings = _settings with { SpectrumMinimumBrightnessPercent = value });
        var full = Number("Уровень сигнала для максимальной яркости", "%",
            new(1, 100, defaults.SpectrumFullBrightnessPercent, 1), _settings.SpectrumFullBrightnessPercent,
            value => _settings = _settings with { SpectrumFullBrightnessPercent = value });
        var brightnessOptions = new VerticalStackLayout
        {
            IsEnabled = _settings.SpectrumLevelBrightness,
            Children = { Pair(brightness.Row, full.Row) }
        };
        var adaptive = new CheckBox { IsChecked = _settings.SpectrumLevelBrightness };
        MixerStyle.UseColor(adaptive, CheckBox.ColorProperty, MixerColor.Accent);
        SemanticProperties.SetDescription(adaptive, "Яркость по уровню сигнала");
        adaptive.CheckedChanged += (_, args) =>
        {
            if (_loading) return;
            brightness.Input.CommitText();
            full.Input.CommitText();
            _settings = _settings with { SpectrumLevelBrightness = args.Value };
            brightnessOptions.IsEnabled = args.Value;
        };
        return Section("Яркость мастер-спектра",
            ControlRow("Яркость по уровню сигнала", adaptive), brightnessOptions);
    }
}




