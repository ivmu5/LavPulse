namespace Laveyana.LavPulse.Controls;

public sealed partial class PlayerSettingsPanel
{
    public Func<bool, Task<string?>>? ExportCompactReport { private get; set; }
    public Func<Task<string?>>? ExportAnnotationsReport { private get; set; }
    private bool _compactReport;

    private View CreateReportSection()
    {
        if (_diagnostics is null) return CreateStandaloneReportSection();
        var content = new VerticalStackLayout { Spacing = 10 };
        content.Add(Section("Отчёты и диагностика", _diagnostics()));
        // Preserve the old standalone ZIP contract for report replay tools.
        content.Add(new MixerDisclosure("Отдельные отчёты треков и их очистка", CreateStandaloneTrackReports));
        if (_performanceReport is not null)
            content.Add(new MixerDisclosure("Производительность", _performanceReport));
        return content;
    }

    private View CreateStandaloneReportSection()
    {
        var result = CreateStandaloneTrackReports();
        return _performanceReport is null ? result : new VerticalStackLayout
        {
            Spacing = 10,
            Children = { result, new MixerDisclosure("Производительность", _performanceReport) }
        };
    }

    private View CreateStandaloneTrackReports()
    {
        var summary = MixerStyle.Label("Загрузка отчётов…", 12, MixerColor.Muted);
        var message = MixerStyle.Label("", 12, MixerColor.Accent);
        message.LineBreakMode = LineBreakMode.WordWrap;
        var includeAudio = new CheckBox { IsChecked = _includeReportAudio };
        MixerStyle.UseColor(includeAudio, CheckBox.ColorProperty, MixerColor.Accent);
        SemanticProperties.SetDescription(includeAudio, "Экспортировать вместе с аудио");
        includeAudio.CheckedChanged += (_, args) => _includeReportAudio = args.Value;
        var audioOption = ControlRow("Экспортировать вместе с аудио", includeAudio);
        var compact = new CheckBox { IsChecked = _compactReport, IsEnabled = ExportCompactReport is not null };
        MixerStyle.UseColor(compact, CheckBox.ColorProperty, MixerColor.Accent);
        SemanticProperties.SetDescription(compact, "Компактный формат LPTR, экспериментально");
        compact.CheckedChanged += (_, args) => _compactReport = args.Value;
        var compactOption = ControlRow("Компактный формат LPTR", compact);
        var archive = MixerStyle.Button("Экспорт ZIP", primary: true);
        var annotations = MixerStyle.Button("Экспорт отметок и комментариев");
        var clear = MixerStyle.Button("Очистить отчёты");
        foreach (var control in new[] { archive, annotations, clear })
            control.HorizontalOptions = LayoutOptions.Fill;
        includeAudio.IsEnabled = _exportReportZip is not null;
        archive.IsEnabled = _exportReportZip is not null;
        annotations.IsEnabled = ExportAnnotationsReport is not null;
        clear.IsEnabled = _clearReports is not null;

        async Task Refresh()
        {
            if (_reportSummary is null) return;
            try { summary.Text = await _reportSummary(); }
            catch (Exception ex) { summary.Text = "Не удалось загрузить отчёты: " + ex.Message; }
        }

        async Task RunAsync(Button button, Func<Task<string?>> action)
        {
            compact.IsEnabled = includeAudio.IsEnabled = archive.IsEnabled = annotations.IsEnabled = clear.IsEnabled = false;
#if WINDOWS
            message.Text = !ReferenceEquals(button, clear) ? "Выберите место сохранения. Прогресс появится в уведомлении." : "Подготовка отчёта…";
#else
            message.Text = "Подготовка отчёта…";
#endif
            try
            {
                var result = await action();
                message.Text = result ?? "Экспорт отменён.";
                await Refresh();
            }
            catch (OperationCanceledException) { message.Text = "Операция отменена."; }
            catch (Exception ex) { message.Text = "Ошибка отчёта: " + ex.Message; }
            finally
            {
                compact.IsEnabled = ExportCompactReport is not null;
                includeAudio.IsEnabled = _exportReportZip is not null;
                archive.IsEnabled = _exportReportZip is not null;
                annotations.IsEnabled = ExportAnnotationsReport is not null;
                clear.IsEnabled = _clearReports is not null;
            }
        }
        archive.Clicked += async (_, _) =>
        {
            bool withAudio = includeAudio.IsChecked;
            var operation = compact.IsChecked ? ExportCompactReport : _exportReportZip;
            await RunAsync(archive, async () => operation is null ? null : await operation(withAudio));
        };
        annotations.Clicked += async (_, _) =>
            await RunAsync(annotations, async () => ExportAnnotationsReport is { } export ? await export() : null);
        clear.Clicked += async (_, _) =>
            await RunAsync(clear, async () => _clearReports is null ? null : await _clearReports());

        var help = MixerStyle.Label("«Ритм» — ручная отметка басового удара и автоматическое добавление трека в отчёт. " +
            "«В отчёт» — комментарий к выбранному участку. " +
            "ZIP включает диагностику. Экспорт отметок сохраняет нажатия, комментарии и сводки треков. " +
            "Галочка добавляет оригинальные аудиофайлы; без неё архив значительно меньше. " +
            "Экспорт выполняется локально, без автоматической отправки данных.", 11, MixerColor.Muted);
        var result = Section("Отдельный ZIP треков", summary, archive, annotations,
            new MixerDisclosure("Параметры экспорта", () => new VerticalStackLayout
            {
                Spacing = 6,
                Children = { audioOption, compactOption, help }
            }),
            new MixerDisclosure("Управление отчётами", () => clear), message);
        // Open only this section on demand, so no background reads happen during playback.
        _ = Refresh();
        return result;
    }
}
