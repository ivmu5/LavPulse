#if WINDOWS
using System.Diagnostics;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private Task _reportExportWorker = Task.CompletedTask;
    private bool _reportExportInProgress;

    private async Task<string?> ExportWindowsReportAsync(IReadOnlyList<TrackIssueReport> reports, string suggested, bool includeAudio, bool compact, bool annotationsOnly)
    {
        if (_closed || _pickerOpen || _reportExportInProgress)
        {
            if (!_closed) _view.ShowNotification("Экспорт отчёта", "Другая операция выбора файла или экспорта уже выполняется.");
            return null;
        }
        _reportExportInProgress = true;
        try
        {
            if (Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native)
                throw new InvalidOperationException("Системное окно сохранения недоступно.");
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(suggested)
            };
            picker.FileTypeChoices.Add("ZIP", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(native));
            Windows.Storage.StorageFile? picked;
            _pickerOpen = true;
            try { picked = await picker.PickSaveFileAsync(); }
            finally { _pickerOpen = false; }
            if (_closed || picked is null) return null;
            string path = picked.Path;
            if (string.IsNullOrWhiteSpace(path)) throw new IOException("Путь сохранения недоступен.");
            var work = SaveWindowsReportAsync(reports, path, includeAudio, compact, annotationsOnly);
            _reportExportWorker = work;
            return await work;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_closed) _view.ShowNotification("Ошибка экспорта", ex.Message);
            throw;
        }
        finally { _reportExportInProgress = false; }
    }

    private async Task<string?> SaveWindowsReportAsync(IReadOnlyList<TrackIssueReport> reports, string path, bool includeAudio, bool compact, bool annotationsOnly)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var notice = _view.ShowNotification("Экспорт отчёта", $"Подготовка {reports.Count} треков…", running: true, category: "report-export");
        bool stopping = false;
        var actions = new NotificationAction[] { new("Отменить", () =>
        {
            if (stopping || !notice.IsRunning) return;
            stopping = true;
            notice.Update("Отмена экспорта…", actions: []);
            cancel.Cancel();
        }) };
        notice.Update($"Подготовка {reports.Count} треков…", 0, actions);
        var progress = new Progress<ReportExportProgress>(state =>
        {
            if (_closed || stopping || !notice.IsRunning) return;
            int errors = state.DiagnosticErrors;
            string stage = state.Stage switch
            {
                "analyzing" => "Анализ: " + state.Track,
                "packing" => "Упаковка: " + state.Track,
                "finalizing" => "Завершение архива…",
                _ => "Подготовка…"
            };
            notice.Update($"{state.Completed} / {state.Total} треков\n{stage}" +
                (errors > 0 ? $"\nНедоступна свежая диагностика: {errors}" : ""),
                state.Stage == "finalizing" ? .99 : .99 * state.Completed / state.Total);
        });
        try
        {
            string platform = DeviceInfo.Current.Platform.ToString();
            int errors = await Task.Run(() => TrackReportArchive.CreateAsync(reports, path, _trackStore.ReportAudioPath,
                cancel.Token, _library.AnalyzeDiagnosticAsync, DiagnosticAppVersion, platform, progress, includeAudio: includeAudio, compact: compact, annotationsOnly: annotationsOnly, acquireCompute: _library.AcquireExportComputeAsync), cancel.Token);
            string message = "ZIP сохранён: " + Path.GetFileName(path) +
                (includeAudio ? "\nС аудио" : "\nБез аудио");
            if (!_closed)
                notice.Complete("Отчёт сохранён", message + (errors > 0 ? $"\nБез свежей диагностики: {errors}" : ""),
                    (NotificationAction[])[new("Открыть папку", () => OpenReportLocation(path, folder: true)),
                     new("Открыть отчёт", () => OpenReportLocation(path, folder: false))], retain: true);
            return message;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            if (!_closed) notice.Complete("Экспорт отменён", "Архив не был опубликован.", outcome: OperationOutcome.Cancelled);
            return null;
        }
        catch (Exception ex)
        {
            if (!_closed) notice.Complete("Ошибка экспорта", ex.Message, retain: true, outcome: OperationOutcome.Failed);
            return "Ошибка экспорта: " + ex.Message;
        }
    }

    private void OpenReportLocation(string path, bool folder)
    {
        try
        {
            string target = folder ? Path.GetDirectoryName(path)! : path;
            if (folder ? !Directory.Exists(target) : !File.Exists(target))
                throw new FileNotFoundException("Файл или папка больше недоступны.");
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) { NotifyStatus("Не удалось открыть", ex.Message); }
    }
}
#endif
