using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Diagnostics;
using Laveyana.LavPulse.Tracks;
using SharedUi = Laveyana.Maui.UI.Controls.Ui;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private static readonly string[] DiagnosticLevels =
        ["Отключена", "Минимальная", "Стандартная", "Расширенная", "Исследовательская"];

    private View CreateDiagnosticSettings()
    {
        var diagnostic = _diagnostics;
        var level = SharedUi.Button("Уровень · " + DiagnosticLevels[(int)diagnostic.Options.Level] + " ▾");
        var panel = new VerticalStackLayout { Spacing = 8 };
        var collection = SharedUi.Button("Категории сбора ▾");
        var failureCollection = SharedUi.Button("Источники ошибок · сбор ▾");
        var failureExport = SharedUi.Button("Источники ошибок · фильтр ▾");
        var retention = SharedUi.Button($"Хранить {diagnostic.Options.RetentionDays} дн. ▾");
        var limit = SharedUi.Button($"Лимит {diagnostic.Options.MaxMiB} МиБ ▾");
        var exportCategories = SharedUi.Button("Категории просмотра и экспорта ▾");
        var clear = SharedUi.Button("Очистить выбранные категории");
        var clearAll = SharedUi.Button("Очистить весь журнал");
        var export = SharedUi.Button("Экспорт ZIP", primary: true);
        var history = SharedUi.Button("Последние события");
        var errors = SharedUi.Button("История ошибок");
        var openArchive = SharedUi.Button("Открыть сохранённый отчёт");
        var captures = SharedUi.Button("Все сессии ▾");
        var status = SharedUi.Text("");
        status.LineBreakMode = LineBreakMode.WordWrap;
        var start = new Entry { Placeholder = "С даты (ГГГГ-ММ-ДД)" };
        var end = new Entry { Placeholder = "По дату (ГГГГ-ММ-ДД)" };
        var operation = new Entry { Placeholder = "ID операции, если нужен" };
        var trackQuery = new Entry { Placeholder = "Имя трека или ID", MaxLength = 128 };
        var track = SharedUi.Button("Выбрать треки ▾");
        bool busy = false;
        var trackIds = new CheckBox();
        var notes = new CheckBox();
        var journal = new CheckBox { IsChecked = true };
        var analysis = new CheckBox();
        var annotations = new CheckBox();
        var compact = new CheckBox { IsChecked = true };
        var audio = new CheckBox { IsEnabled = false };
        var annotationOption = Option(annotations, "Только сохранённые отметки, без повторного анализа");
        var compactOption = Option(compact, "Компактный формат LPTR");
        var audioOption = Option(audio, "Добавить оригинальные аудиофайлы");
        void RefreshExportOptions()
        {
            annotationOption.IsVisible = analysis.IsChecked;
            compactOption.IsVisible = analysis.IsChecked && !annotations.IsChecked;
            audioOption.IsVisible = analysis.IsChecked && !annotations.IsChecked;
            audio.IsEnabled = audioOption.IsVisible;
            if (!audio.IsEnabled) audio.IsChecked = false;
            export.IsEnabled = !busy && (journal.IsChecked || analysis.IsChecked);
        }
        analysis.CheckedChanged += (_, _) => RefreshExportOptions();
        annotations.CheckedChanged += (_, _) => RefreshExportOptions();
        journal.CheckedChanged += (_, _) => RefreshExportOptions();

        var duration = SharedUi.Button("До 15 мин. ▾");
        var captureSize = SharedUi.Button($"До {Math.Min(4, diagnostic.Options.MaxMiB)} МиБ ▾");
        var beginCapture = SharedUi.Button("Начать запись");
        var stopCapture = SharedUi.Button("Завершить запись");
        var marker = SharedUi.Button("Поставить отметку");
        var problem = SharedUi.Button("Отметить проблему");
        var note = new Entry { Placeholder = "Комментарий к отметке", MaxLength = 512 };
        int captureMinutes = 15, captureMiB = Math.Min(4, diagnostic.Options.MaxMiB);
        Guid? selectedSession = null, selectedCapture = null;
        var categories = DiagnosticCategory.All;
        var failureSources = DiagnosticFailureSource.All;
        var selectedTracks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        level.Clicked += async (_, _) =>
        {
            var choice = await PlayerView.ChooseDropdownAsync(level, "Уровень диагностики", DiagnosticLevels.Select((name, i) =>
                new ActionMenuOption(i.ToString(), name, Selected: i == (int)diagnostic.Options.Level)).ToArray());
            if (!int.TryParse(choice, out int index)) return;
            ChangeDiagnosticOptions(diagnostic.Options with { Level = (DiagnosticLevel)index });
            level.Text = "Уровень · " + DiagnosticLevels[index] + " ▾";
            RefreshCaptureControls();
        };
        collection.Clicked += async (_, _) =>
        {
            if (await ChooseDiagnosticCategoriesAsync(collection, "Категории сбора", diagnostic.Options.Categories) is { } selected)
                ChangeDiagnosticOptions(diagnostic.Options with { Categories = selected });
            RefreshSourceLabels();
        };
        failureCollection.Clicked += async (_, _) =>
        {
            if (await ChooseFailureSourcesAsync(failureCollection, diagnostic.Options.FailureSources) is { } selected)
                ChangeDiagnosticOptions(diagnostic.Options with { FailureSources = selected });
            RefreshSourceLabels();
        };
        failureExport.Clicked += async (_, _) =>
        {
            if (await ChooseFailureSourcesAsync(failureExport, failureSources) is { } selected)
                failureSources = selected;
            RefreshSourceLabels();
        };
        exportCategories.Clicked += async (_, _) =>
        {
            if (await ChooseDiagnosticCategoriesAsync(exportCategories, "Категории просмотра и экспорта", categories) is { } selected)
                categories = selected;
            RefreshSourceLabels();
        };
        retention.Clicked += async (_, _) =>
        {
            int? days = await ChooseNumberAsync(retention, "Срок хранения", [1, 3, 7, 14, 30, 90], diagnostic.Options.RetentionDays, "дн.");
            if (!days.HasValue) return;
            ChangeDiagnosticOptions(diagnostic.Options with { RetentionDays = days.Value });
            retention.Text = $"Хранить {days} дн. ▾";
            await RefreshAsync(trim: true);
        };
        limit.Clicked += async (_, _) =>
        {
            int? size = await ChooseNumberAsync(limit, "Максимальный размер", [1, 4, 16, 32, 64, 128], diagnostic.Options.MaxMiB, "МиБ");
            if (!size.HasValue) return;
            ChangeDiagnosticOptions(diagnostic.Options with { MaxMiB = size.Value });
            limit.Text = $"Лимит {size} МиБ ▾";
            captureMiB = Math.Min(captureMiB, size.Value);
            captureSize.Text = $"До {captureMiB} МиБ ▾";
            await RefreshAsync(trim: true);
        };
        duration.Clicked += async (_, _) =>
        {
            if (await ChooseNumberAsync(duration, "Время записи", [1, 5, 15, 30, 60, 120], captureMinutes, "мин.") is not { } minutes) return;
            captureMinutes = minutes;
            duration.Text = $"До {minutes} мин. ▾";
        };
        captureSize.Clicked += async (_, _) =>
        {
            int[] sizes = [1, 4, 16, 32, 64, 128];
            if (await ChooseNumberAsync(captureSize, "Объём записи", sizes.Where(x => x <= diagnostic.Options.MaxMiB).ToArray(),
                captureMiB, "МиБ") is not { } size) return;
            captureMiB = size;
            captureSize.Text = $"До {size} МиБ ▾";
        };
        beginCapture.Clicked += (_, _) =>
        {
            if (diagnostic.StartCapture(TimeSpan.FromMinutes(captureMinutes), captureMiB) is not { } id) return;
            status.Text = "Запись началась.";
            selectedSession = diagnostic.Id;
            selectedCapture = id;
            captures.Text = "Выбранная запись ▾";
            RecordDiagnosticState("capture.started");
            RefreshCaptureControls();
        };
        stopCapture.Clicked += (_, _) =>
        {
            if (diagnostic.ActiveCaptureId is not null) RecordDiagnosticState("capture.stopped");
            diagnostic.StopCapture();
            status.Text = "Запись завершена. Её можно просмотреть или экспортировать.";
            RefreshCaptureControls();
        };
        marker.Clicked += (_, _) => Mark(problem: false);
        problem.Clicked += (_, _) => Mark(problem: true);
        captures.Clicked += async (_, _) => await RunAsync(async () =>
        {
            var items = await Task.Run(() => diagnostic.ListSessionsAsync(_lifetime.Token));
            var choices = new List<ActionMenuOption> { new("all", "Все сессии", Selected: selectedSession is null) };
            foreach (var item in items.Take(32))
            {
                bool active = item.Capture.HasValue ? item.Capture == diagnostic.ActiveCaptureId : item.Session == diagnostic.Id;
                string label = $"{(item.Capture.HasValue ? "Запись" : "Приложение")} · {item.StartedUtc.ToLocalTime():dd.MM HH:mm:ss}";
                if (active) label += " · идёт";
                else if (!item.Ended) label += " · конец отсутствует";
                choices.Add(new((item.Capture ?? item.Session).ToString("N"), label,
                    Selected: item.Session == selectedSession && item.Capture == selectedCapture));
            }
            string? choice = await PlayerView.ChooseDropdownAsync(captures, "Сессия или запись", choices);
            if (choice is null) return;
            var selected = items.FirstOrDefault(item => (item.Capture ?? item.Session).ToString("N") == choice);
            (selectedSession, selectedCapture) = (selected?.Session, selected?.Capture);
            captures.Text = selected is null ? "Все сессии ▾" : selected.Capture.HasValue ? "Выбранная запись ▾" : "Выбранная сессия ▾";
        });
        track.Clicked += async (_, _) => await RunAsync(async () =>
        {
            string query = trackQuery.Text?.Trim() ?? "";
            var available = await Task.Run(() => _trackStore.DiagnosticTracks(query, 32), _lifetime.Token);
            var choices = new List<ActionMenuOption> { new("all", "Все треки", Selected: selectedTracks.Count == 0) };
            var names = new Dictionary<string, string>(selectedTracks, StringComparer.OrdinalIgnoreCase);
            foreach (var item in available) names.TryAdd(item.Id, item.Name);
            foreach (var item in names)
                choices.Add(new(item.Key, item.Value, Selected: selectedTracks.ContainsKey(item.Key)));
            string? selected = await PlayerView.ChooseDropdownAsync(track, "Треки · нажмите для выбора или снятия", choices);
            if (selected == "all") selectedTracks.Clear();
            else if (selected is not null && names.TryGetValue(selected, out string? name) && !selectedTracks.Remove(selected))
                selectedTracks.Add(selected, name);
            track.Text = selectedTracks.Count == 0 ? "Выбрать треки ▾" : $"Выбрано треков: {selectedTracks.Count} ▾";
        });
        history.Clicked += async (_, _) => await ShowHistoryAsync(errorsOnly: false);
        errors.Clicked += async (_, _) => await ShowHistoryAsync(errorsOnly: true);
        openArchive.Clicked += async (_, _) => await RunAsync(async () =>
        {
            if (await ReadSavedDiagnosticArchiveAsync() is { } preview)
                await ShowDetailsAsync("Сохранённый отчёт", preview);
        });
        clear.Clicked += async (_, _) => await ClearAsync(categories);
        clearAll.Clicked += async (_, _) => await ClearAsync(DiagnosticCategory.All);
        export.Clicked += async (_, _) => await RunAsync(async () =>
        {
            // Snapshot every choice before the first await. Subsequent
            // changes belong to the next export, not the current archive.
            bool includeJournal = journal.IsChecked;
            bool includeTracks = analysis.IsChecked;
            bool annotationsOnly = includeTracks && annotations.IsChecked;
            bool compactTracks = includeTracks && !annotationsOnly && compact.IsChecked;
            bool requestedAudio = includeTracks && !annotationsOnly && audio.IsChecked;
            var selected = new Dictionary<string, string>(selectedTracks, StringComparer.OrdinalIgnoreCase);
            var selection = includeJournal ? Selection() :
                new DiagnosticSelection(DiagnosticCategory.None, IncludeComments: notes.IsChecked);
            var preview = await Task.Run(() => diagnostic.InspectAsync(selection, _lifetime.Token));
            TrackIssueReport[] reports = includeTracks ? await ReadDiagnosticReportTracksAsync(selected, selection.IncludeComments, annotationsOnly) : [];
            bool includeTrace = diagnostic.IncludesCurrentAutomixTrace(selection) &&
                _playback.CaptureIntelligentAutoMixDiagnostics().RecentStarts.Length > 0;
            if (preview.Events == 0 && reports.Length == 0 && !includeTrace)
            {
                status.Text = "По заданным условиям событий и отчётов нет.";
                return;
            }
            string description = $"Событий: {preview.Events:N0}\nЖурнал до сжатия: ≈ {preview.SelectedBytes / 1024d:F1} КиБ";
            if (reports.Length > 0) description += $"\n{(annotationsOnly ? "Отметки" : compactTracks ? "Компактный анализ LPTR" : "Полный анализ")} {reports.Length} треков включают названия и ID.";
            if (includeTracks && reports.Length == 0) description += "\nОтчётов треков нет; в архив попадёт только журнал.";
            if (includeTrace)
                description += "\nДо 64 недавних запусков интеллектуального автомикса (числовые данные, без названий и аудио).";
            bool includeAudio = requestedAudio && reports.Length > 0;
            if (includeAudio)
            {
                long audioBytes = await Task.Run(() => reports.Sum(report => new FileInfo(_trackStore.ReportAudioPath(report.Id)).Length), _lifetime.Token);
                description += $"\nОригинальное аудио: {audioBytes / 1048576d:F1} МиБ.";
            }
            if (!await _view.ConfirmActionAsync("Экспорт диагностики", description, "Сохранить ZIP")) return;
            if (includeAudio && !await _view.ConfirmActionAsync("Включить оригинальное аудио?",
                "Архив будет содержать копии исходных аудиофайлов выбранных треков.", "Включить аудио")) return;
            status.Text = await SaveDiagnosticArchiveAsync(selection, reports, includeAudio, compactTracks, annotationsOnly) ?? "Экспорт отменён.";
        });

        panel.Add(status);
        panel.Add(SharedUi.Text("Содержимое архива"));
        panel.Add(Option(journal, "Журнал диагностики приложения"));
        panel.Add(Option(analysis, "Отчёты треков"));
        panel.Add(annotationOption);
        panel.Add(compactOption);
        panel.Add(audioOption);
        panel.Add(Option(notes, "Включить комментарии"));
        panel.Add(export);
        panel.Add(new MixerDisclosure("История и сохранённые архивы", () => Group(Pair(history, errors), openArchive)));
        panel.Add(new MixerDisclosure("Сбор и хранение", () => Group(level, collection, failureCollection, Pair(retention, limit))));
        panel.Add(new MixerDisclosure("Запись сценария", () =>
            Group(Pair(duration, captureSize), Pair(beginCapture, stopCapture), note, Pair(marker, problem)),
            expanded: diagnostic.ActiveCaptureId.HasValue));
        panel.Add(new MixerDisclosure("Дополнительные фильтры", () =>
            Group(SharedUi.Text("Дата, сессия и ID операции относятся только к журналу; выбор треков — к журналу и отчётам."),
                exportCategories, failureExport, start, end, captures, operation, trackQuery, track,
                Option(trackIds, "Идентификаторы треков в журнале"))));
        panel.Add(new MixerDisclosure("Очистка журнала", () => Group(clear, clearAll)));
        status.IsVisible = false;
        status.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Label.Text)) status.IsVisible = !string.IsNullOrWhiteSpace(status.Text);
        };
        foreach (var button in new[] { level, history, errors, openArchive, retention, limit, beginCapture, stopCapture, marker, problem })
            button.LineBreakMode = LineBreakMode.WordWrap;
        var captureTimer = Dispatcher.CreateTimer();
        captureTimer.Interval = TimeSpan.FromSeconds(1);
        captureTimer.Tick += (_, _) =>
        {
            if (!panel.IsLoaded)
            {
                captureTimer.Stop();
                return;
            }
            if (!_windowVisible || _view.Panel is not PlayerSettingsPanel) return;
            if (stopCapture.IsEnabled && diagnostic.ActiveCaptureId is null && !busy)
                status.Text = "Запись завершена. Её можно просмотреть или экспортировать.";
            RefreshCaptureControls();
        };
        panel.Loaded += async (_, _) =>
        {
            captureTimer.Start();
            await RefreshAsync(trim: false);
        };
        panel.Unloaded += (_, _) => captureTimer.Stop();
        panel.ParentChanged += (_, _) =>
        {
            if (panel.Parent is null) captureTimer.Stop();
        };
        RefreshCaptureControls();
        RefreshSourceLabels();
        RefreshExportOptions();
        return panel;

        void RefreshSourceLabels()
        {
            failureCollection.IsEnabled = (diagnostic.Options.Categories & DiagnosticCategory.Error) != 0;
            failureCollection.Text = "Источники ошибок · сбор: " + FailureSourceSummary(diagnostic.Options.FailureSources) + " ▾";
            failureExport.Text = "Источники ошибок · фильтр: " + FailureSourceSummary(failureSources) + " ▾";
        }

        static VerticalStackLayout Group(params View[] children)
        {
            var group = new VerticalStackLayout { Spacing = 6 };
            foreach (var child in children) group.Add(child);
            return group;
        }

        static Grid Pair(View first, View second)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 6 };
            row.Add(first);
            row.Add(second, 1);
            return row;
        }

        async Task ShowDetailsAsync(string title, string text)
        {
            if (_closed || !panel.IsLoaded || _view.Panel is not PlayerSettingsPanel) return;
            await _view.ShowInformationTextPageAsync(title, text, CloseInformationPage, _lifetime.Token, InformationPageOpened);
        }

        void RefreshCaptureControls()
        {
            bool active = diagnostic.ActiveCaptureId.HasValue;
            beginCapture.IsEnabled = !active && diagnostic.Options.Level != DiagnosticLevel.Off;
            stopCapture.IsEnabled = marker.IsEnabled = problem.IsEnabled = active;
        }

        void Mark(bool problem)
        {
            if (diagnostic.MarkCapture(problem, note.Text))
            {
                if (problem) RecordDiagnosticState("capture.problem");
                note.Text = "";
                status.Text = problem ? "Момент проблемы отмечен." : "Отметка сохранена.";
            }
            RefreshCaptureControls();
        }

        DiagnosticSelection Selection()
        {
            var since = ReadDate(start.Text, endOfDay: false);
            var until = ReadDate(end.Text, endOfDay: true);
            if (since.HasValue && until.HasValue && since > until) throw new FormatException("Дата начала позже даты окончания.");
            return new(categories, since, until, selectedSession, ParseDiagnosticId(operation.Text), IncludeTrackIds: trackIds.IsChecked,
                Capture: selectedCapture, IncludeComments: notes.IsChecked,
                Tracks: selectedTracks.Count == 0 ? null : selectedTracks.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
                FailureSources: failureSources);
        }

        Task ShowHistoryAsync(bool errorsOnly) => RunAsync(async () =>
        {
            var selection = Selection();
            if (errorsOnly) selection = selection with { Categories = DiagnosticCategory.Error, ErrorsOnly = true };
            var summary = await Task.Run(() => diagnostic.InspectAsync(selection, _lifetime.Token));
            string message = summary.Recent.Length == 0 ? "За выбранный период событий нет." :
                string.Join("\n", summary.Recent.Select(e => $"{e.Utc.ToLocalTime():dd.MM HH:mm:ss} · " +
                    (e.Category == DiagnosticCategory.Error ? FailureSourceName(e.EffectiveFailureSource) + " · " : "") + e.Event +
                    (e.Value is { } value ? $" · {value:0.##}" : "") + (e.Detail is { } detail ? $" · {detail}" : "")));
            await ShowDetailsAsync(errorsOnly ? "История ошибок" : "Последние события", message);
        });

        Task RefreshAsync(bool trim) => RunAsync(async () =>
        {
            if (trim) await Task.Run(() => diagnostic.ApplyStorageLimitsAsync(_lifetime.Token));
            var summary = await Task.Run(() => diagnostic.InspectAsync(new(DiagnosticCategory.None), _lifetime.Token));
            status.Text = $"Журнал: {summary.StoredBytes / 1048576d:F2} МиБ\n" +
                $"Начало: {diagnostic.StartedUtc.ToLocalTime():g} · Отброшено записей: {diagnostic.DroppedRecords:N0}";
        });

        Task ClearAsync(DiagnosticCategory selected) => RunAsync(async () =>
        {
            if (selected == DiagnosticCategory.None ||
                !await _view.ConfirmActionAsync("Очистка диагностики", "Удалить записанные события выбранных категорий?", "Очистить")) return;
            await Task.Run(() => diagnostic.ClearAsync(selected, _lifetime.Token));
            if ((selected & DiagnosticCategory.Audio) != 0) _playback.ClearIntelligentAutoMixTrace();
            status.Text = "Категории очищены.";
        });

        async Task RunAsync(Func<Task> action)
        {
            if (busy || _closed) return;
            busy = true;
            RefreshExportOptions();
            try { await action(); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (FormatException ex) { if (!_closed) status.Text = ex.Message; }
            catch (Exception ex)
            {
                RecordDiagnosticFailure("diagnostics.settings", ex);
                if (!_closed) status.Text = "Не удалось выполнить операцию. " + ex.GetType().Name;
            }
            finally
            {
                busy = false;
                if (!_closed) { RefreshCaptureControls(); RefreshExportOptions(); }
            }
        }
    }

    private static Grid Option(CheckBox checkbox, string caption)
    {
        var grid = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 6 };
        var label = SharedUi.Text(caption);
        label.VerticalOptions = LayoutOptions.Center;
        grid.Add(checkbox);
        grid.Add(label, 1);
        SemanticProperties.SetDescription(checkbox, caption);
        return grid;
    }

    private static Guid? ParseDiagnosticId(string? text) => string.IsNullOrWhiteSpace(text) ? null :
        Guid.TryParse(text, out var guid) ? guid : throw new FormatException("Введите полный идентификатор GUID.");

    private static DateTimeOffset? ReadDate(string? text, bool endOfDay)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var day)) throw new FormatException("Введите дату в формате ГГГГ-ММ-ДД.");
        return new DateTimeOffset(day.ToDateTime(endOfDay ? TimeOnly.MaxValue : TimeOnly.MinValue, DateTimeKind.Local));
    }

    private static async Task<int?> ChooseNumberAsync(View trigger, string title, int[] values, int current, string unit)
    {
        string? value = await PlayerView.ChooseDropdownAsync(trigger, title,
            values.Select(number => new ActionMenuOption(number.ToString(), $"{number} {unit}", Selected: number == current)).ToArray());
        return int.TryParse(value, out int number) ? number : null;
    }

    private static async Task<DiagnosticCategory?> ChooseDiagnosticCategoriesAsync(View trigger, string title, DiagnosticCategory categories)
    {
        var choices = DiagnosticSession.Categories.Select(category => new ActionMenuOption(((int)category).ToString(),
            DiagnosticCategoryName(category), Selected: (category & categories) != 0)).ToList();
        choices.Add(new("all", "Выбрать все", Selected: categories == DiagnosticCategory.All));
        choices.Add(new("none", "Снять выбор", Selected: categories == DiagnosticCategory.None));
        return await PlayerView.ChooseDropdownAsync(trigger, title, choices) switch
        {
            "all" => DiagnosticCategory.All,
            "none" => DiagnosticCategory.None,
            { } key when int.TryParse(key, out int value) => categories ^ (DiagnosticCategory)value,
            _ => null
        };
    }

    private static readonly DiagnosticFailureSource[] FailureSourceChoices =
        [DiagnosticFailureSource.Crash, DiagnosticFailureSource.Application, DiagnosticFailureSource.Analyzer];

    private static string FailureSourceName(DiagnosticFailureSource source) => source switch
    {
        DiagnosticFailureSource.Crash => "Вылеты",
        DiagnosticFailureSource.Analyzer => "Ошибки анализатора",
        _ => "Ошибки приложения"
    };

    private static string FailureSourceSummary(DiagnosticFailureSource sources) =>
        sources == DiagnosticFailureSource.All ? "все" : sources == DiagnosticFailureSource.None ? "нет" :
            string.Join(", ", FailureSourceChoices.Where(source => (sources & source) != 0).Select(FailureSourceName));

    private static async Task<DiagnosticFailureSource?> ChooseFailureSourcesAsync(View trigger, DiagnosticFailureSource sources)
    {
        var choices = FailureSourceChoices.Select(source => new ActionMenuOption(((int)source).ToString(),
            FailureSourceName(source), Selected: (sources & source) != 0)).ToList();
        choices.Add(new("all", "Выбрать все", Selected: sources == DiagnosticFailureSource.All));
        choices.Add(new("none", "Снять выбор", Selected: sources == DiagnosticFailureSource.None));
        return await PlayerView.ChooseDropdownAsync(trigger, "Источники ошибок", choices) switch
        {
            "all" => DiagnosticFailureSource.All,
            "none" => DiagnosticFailureSource.None,
            { } key when int.TryParse(key, out int value) && FailureSourceChoices.Contains((DiagnosticFailureSource)value)
                => sources ^ (DiagnosticFailureSource)value,
            _ => null
        };
    }

    private static string DiagnosticCategoryName(DiagnosticCategory category) => category switch
    {
        DiagnosticCategory.Interface => "Интерфейс",
        DiagnosticCategory.Analysis => "Музыкальный анализ",
        DiagnosticCategory.Audio => "Аудиодвижок",
        DiagnosticCategory.System => "Система",
        DiagnosticCategory.Error => "Ошибки",
        DiagnosticCategory.Catalog => "Каталог и метаданные",
        _ => category.ToString()
    };
}

