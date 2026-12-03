using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Diagnostics;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using SharedUi = Laveyana.Maui.UI.Controls.Ui;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private static readonly string[] DiagnosticLevels = ["Отключена", "Базовая", "Расширенная", "Исследовательская"];

    private View CreateDiagnosticSettings()
    {
        var diagnostic = _diagnostics;
        var level = SharedUi.Button(DiagnosticLevels[(int)diagnostic.Options.Level] + " ▾");
        var collection = SharedUi.Button("Категории сбора ▾");
        var retention = SharedUi.Button($"Хранить {diagnostic.Options.RetentionDays} дн. ▾");
        var limit = SharedUi.Button($"Лимит {diagnostic.Options.MaxMiB} МиБ ▾");
        var exportCategories = SharedUi.Button("Категории просмотра и экспорта ▾");
        var clear = SharedUi.Button("Очистить выбранные категории");
        var clearAll = SharedUi.Button("Очистить весь журнал");
        var export = SharedUi.Button("Подготовить ZIP", primary: true);
        var history = SharedUi.Button("Последние события");
        var status = SharedUi.Text("");
        status.LineBreakMode = LineBreakMode.WordWrap;
        var start = new Entry { Placeholder = "С даты (ГГГГ-ММ-ДД)" };
        var end = new Entry { Placeholder = "По дату (ГГГГ-ММ-ДД)" };
        var session = new Entry { Placeholder = "ID сессии, если нужен" };
        var operation = new Entry { Placeholder = "ID операции, если нужен" };
        var track = SharedUi.Button("Все треки ▾");
        var trackIds = new CheckBox();
        var includeIds = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 6 };
        var trackIdLabel = SharedUi.Text("Включить идентификаторы треков");
        trackIdLabel.VerticalOptions = LayoutOptions.Center;
        includeIds.Add(trackIds);
        includeIds.Add(trackIdLabel, 1);
        SemanticProperties.SetDescription(trackIds, trackIdLabel.Text);
        var categories = DiagnosticCategory.All;
        string? selectedTrack = null;
        bool busy = false;

        level.Clicked += async (_, _) =>
        {
            var choice = await PlayerView.ChooseDropdownAsync(level, "Уровень диагностики", DiagnosticLevels.Select((name, i) =>
                new ActionMenuOption(i.ToString(), name, Selected: i == (int)diagnostic.Options.Level)).ToArray());
            if (!int.TryParse(choice, out int index)) return;
            ChangeDiagnosticOptions(diagnostic.Options with { Level = (DiagnosticLevel)index });
            level.Text = DiagnosticLevels[index] + " ▾";
        };
        collection.Clicked += async (_, _) =>
        {
            var option = diagnostic.Options;
            if (await ChooseDiagnosticCategoriesAsync(collection, "Категории сбора", option.Categories) is { } selected)
                ChangeDiagnosticOptions(option with { Categories = selected });
        };
        exportCategories.Clicked += async (_, _) =>
        {
            if (await ChooseDiagnosticCategoriesAsync(exportCategories, "Категории просмотра и экспорта", categories) is { } selected)
                categories = selected;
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
            await RefreshAsync(trim: true);
        };
        track.Clicked += async (_, _) =>
        {
            string? current = _shownCurrent is { } playing ? DiagnosticTrackKey(_library.Find(playing)) : null;
            var choices = new List<ActionMenuOption> { new("all", "Все треки", Selected: selectedTrack is null) };
            if (current is not null) choices.Add(new(current, "Текущий трек", Selected: selectedTrack == current));
            var selected = await PlayerView.ChooseDropdownAsync(track, "Трек", choices);
            if (selected is null) return;
            selectedTrack = selected == "all" ? null : selected;
            track.Text = selectedTrack is null ? "Все треки ▾" : "Выбранный трек ▾";
        };
        history.Clicked += async (_, _) => await RunAsync(async () =>
        {
            var selection = Selection();
            var summary = await Task.Run(() => diagnostic.InspectAsync(selection, _lifetime.Token));
            string message = summary.Recent.Length == 0 ? "За выбранный период событий нет." :
                string.Join("\n", summary.Recent.Select(e => $"{e.Utc.ToLocalTime():dd.MM HH:mm:ss} · {e.Event}" +
                    (e.Value is { } value ? $" · {value:0.##}" : "") + (e.Detail is { } detail ? $" · {detail}" : "")));
            await _view.NotifyActionAsync("Последние события", message);
        });
        clear.Clicked += async (_, _) => await ClearAsync(categories);
        clearAll.Clicked += async (_, _) => await ClearAsync(DiagnosticCategory.All);
        export.Clicked += async (_, _) => await RunAsync(async () =>
        {
            var selection = Selection();
            var preview = await Task.Run(() => diagnostic.InspectAsync(selection, _lifetime.Token));
            if (preview.Events == 0)
            {
                status.Text = "По заданным условиям событий нет.";
                return;
            }
            string description = string.Join(", ", DiagnosticSession.Categories.Where(value => (selection.Categories & value) != 0)
                .Select(DiagnosticCategoryName));
            bool confirmed = await _view.ConfirmActionAsync("Экспорт диагностики",
                $"{description}\nСобытий: {preview.Events:N0}\nДо сжатия: {preview.SelectedBytes / 1024d:F1} КиБ", "Сохранить ZIP");
            if (confirmed) status.Text = await SaveDiagnosticArchiveAsync(selection) ?? "Экспорт отменён.";
        });

        var panel = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                SharedUi.Text("Журнал работы приложения", bold: true), level, collection, retention, limit, status, history,
                SharedUi.Text("Фильтры просмотра и экспорта", bold: true), exportCategories, start, end, session, operation, track,
                includeIds, export, clear, clearAll
            }
        };
        panel.Loaded += async (_, _) => await RefreshAsync(trim: false);
        return panel;

        DiagnosticSelection Selection()
        {
            var since = ReadDate(start.Text, endOfDay: false);
            var until = ReadDate(end.Text, endOfDay: true);
            if (since.HasValue && until.HasValue && since > until) throw new FormatException("Дата начала позже даты окончания.");
            return new(categories, since, until, ParseDiagnosticId(session.Text), ParseDiagnosticId(operation.Text), selectedTrack, trackIds.IsChecked);
        }

        Task RefreshAsync(bool trim) => RunAsync(async () =>
        {
            if (trim) await Task.Run(() => diagnostic.ApplyStorageLimitsAsync(_lifetime.Token));
            var summary = await Task.Run(() => diagnostic.InspectAsync(new(DiagnosticCategory.None), _lifetime.Token));
            status.Text = $"Журнал: {summary.StoredBytes / 1048576d:F2} МиБ\nСессия: {diagnostic.Id:N}\n" +
                $"Начало: {diagnostic.StartedUtc.ToLocalTime():g} · Отброшено записей: {diagnostic.DroppedRecords:N0}";
        });

        Task ClearAsync(DiagnosticCategory selected) => RunAsync(async () =>
        {
            if (selected == DiagnosticCategory.None ||
                !await _view.ConfirmActionAsync("Очистка диагностики", "Удалить записанные события выбранных категорий?", "Очистить")) return;
            await Task.Run(() => diagnostic.ClearAsync(selected, _lifetime.Token));
            status.Text = "Категории очищены.";
        });

        async Task RunAsync(Func<Task> action)
        {
            if (busy || _closed) return;
            busy = true;
            try { await action(); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception ex) { if (!_closed) status.Text = ex.Message; }
            finally { busy = false; }
        }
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

    private async Task<string?> SaveDiagnosticArchiveAsync(DiagnosticSelection selection)
    {
        var token = _lifetime.Token;
        string name = $"LavPulse_Diagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
        string temporary = Path.Combine(FileSystem.CacheDirectory, Guid.NewGuid().ToString("N") + ".zip");
        bool sharedWithSystem = false;
        try
        {
            await Task.Run(() => _diagnostics.ExportAsync(temporary, selection, token), token);
#if WINDOWS
            if (Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return null;
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
            picker.FileTypeChoices.Add("ZIP", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(native));
            var file = await picker.PickSaveFileAsync();
            if (file is null) return null;
            await Task.Run(() => File.Copy(temporary, file.Path, overwrite: true), token);
#elif ANDROID
            if (Window?.Handler?.PlatformView is not MainActivity activity) return null;
            var uri = await activity.PickReportDocumentAsync(name, token);
            if (uri is null) return null;
            await using var target = Android.App.Application.Context.ContentResolver?.OpenOutputStream(uri, "w")
                ?? throw new IOException("Не удалось открыть выбранный файл.");
            await using var source = File.OpenRead(temporary);
            await source.CopyToAsync(target, token);
#else
            await Share.Default.RequestAsync(new ShareFileRequest("Сохранить журнал диагностики", new ShareFile(temporary) { ContentType = "application/zip" }));
            sharedWithSystem = true;
#endif
            return sharedWithSystem ? "Архив передан в меню экспорта." : "Архив диагностики сохранён.";
        }
        finally
        {
            if (!sharedWithSystem)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
