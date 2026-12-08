using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Diagnostics;
using Laveyana.LavPulse.Tracks;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    // Both archive entry points use the same UI-owned admission. Track
    // packing separately so shutdown can drain storage work without waiting
    // indefinitely for an external system picker.
    private bool _archiveExportInProgress;
    private Task _archivePackingWorker = Task.CompletedTask;

    private Task<T> TrackArchivePacking<T>(Task<T> work)
    {
        _archivePackingWorker = work;
        return work;
    }

    private Task TrackArchivePacking(Task work)
    {
        _archivePackingWorker = work;
        return work;
    }

    private async Task<string?> ReadSavedDiagnosticArchiveAsync()
    {
        var file = await WithPickerAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Выберите ZIP отчёта LavPulse" }));
        if (file is null) return null;
        var token = _lifetime.Token;
        return await Task.Run(async () =>
        {
            await using var source = await file.OpenReadAsync().ConfigureAwait(false);
            if (source.CanSeek) return await DiagnosticSession.PreviewArchiveAsync(source, token).ConfigureAwait(false);
            // Some document providers return a forward-only stream. Keep ZIP seeking on disk.
            string path = Path.Combine(FileSystem.CacheDirectory, Guid.NewGuid().ToString("N") + ".preview");
            await using var buffer = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await source.CopyToAsync(buffer, token).ConfigureAwait(false);
            buffer.Position = 0;
            return await DiagnosticSession.PreviewArchiveAsync(buffer, token).ConfigureAwait(false);
        }, token);
    }

    private async Task<TrackIssueReport[]> ReadDiagnosticReportTracksAsync(
        IReadOnlyDictionary<string, string> selected, bool includeComments, bool annotationsOnly = false)
    {
        await _pendingBeatWrites.WaitAsync(_lifetime.Token);
        var saved = await _reports.ReadAllAsync(_lifetime.Token);
        // TrackReportArchive requires an uppercase SHA-256 content ID.
        // Old journal-only identifiers must not enter the track archive.
        static bool ValidId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);
        var byId = saved.Where(report => ValidId(report.Id))
            .GroupBy(report => report.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var reports = selected.Count == 0 ? byId.Values.ToArray() :
            selected.Where(pair => ValidId(pair.Key) && (!annotationsOnly || byId.ContainsKey(pair.Key)))
                .Select(pair => byId.TryGetValue(pair.Key, out var report) ? report :
                    new TrackIssueReport(pair.Key, pair.Value, pair.Value, null, "", [])).ToArray();
        return reports.Select(report => report with
        {
            Id = report.Id.ToUpperInvariant(),
            FileName = DiagnosticText.Note(report.FileName),
            Title = DiagnosticText.Note(report.Title),
            Artist = report.Artist is { } artist ? DiagnosticText.Note(artist) : null,
            Analysis = ScrubAnalysis(report.Analysis),
            Marks = report.Marks.Select(mark => mark with
            { Comment = includeComments ? DiagnosticText.Note(mark.Comment ?? "") : "" }).ToList(),
            Feedback = (report.Feedback ?? []).Select(feedback => feedback with
            { Detail = includeComments && feedback.Detail is { } detail ? DiagnosticText.Note(detail) : null }).ToArray(),
            FeedbackSnapshots = (report.FeedbackSnapshots ?? []).Select(snapshot => snapshot with
            { Analysis = ScrubAnalysis(snapshot.Analysis) }).ToArray()
        }).ToArray();

        static string ScrubAnalysis(string text) => string.Join('\n', text.Split('\n').Select(DiagnosticText.Note));
    }

    private async Task<string?> SaveDiagnosticArchiveAsync(DiagnosticSelection selection,
        TrackIssueReport[] reports, bool includeAudio, bool compact = true, bool annotationsOnly = false)
    {
        if (_closed) return null;
        if (_pickerOpen || _archiveExportInProgress)
            return "Другая операция выбора файла или экспорта уже выполняется.";
        _archiveExportInProgress = true;
        try { return await SaveDiagnosticArchiveCoreAsync(selection, reports, includeAudio, compact, annotationsOnly); }
        finally { _archiveExportInProgress = false; }
    }

    private async Task<string?> SaveDiagnosticArchiveCoreAsync(DiagnosticSelection selection,
        TrackIssueReport[] reports, bool includeAudio, bool compact, bool annotationsOnly)
    {
        RequestOperationNotificationAccess();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = cancel.Token;
        var notice = _view.ShowNotification("Экспорт диагностики", "Подготовка ZIP…", running: true, category: "diagnostic-export");
        NotificationAction[] stop = [new("Отменить", () => { if (notice.IsRunning) cancel.Cancel(); })];
        notice.Update("Подготовка ZIP…", 0, stop);
        var progress = new Progress<DiagnosticExportProgress>(state =>
        {
            if (_closed || token.IsCancellationRequested || !notice.IsRunning) return;
            string label = state.Stage == "events" ? "Упаковка журнала…" : "Завершение архива…";
            notice.Update(label, .45 + .54 * state.Fraction, stop);
        });
        string directory = Path.Combine(FileSystem.CacheDirectory, "diagnostic-exports");
        string name = $"LavPulse_Diagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
        string temporary = Path.Combine(directory, name[..^4] + "_" + Guid.NewGuid().ToString("N")[..8] + ".zip");
        string? evidence = reports.Length > 0 ? Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tracks") : null;
        bool sharedWithSystem = false;
        int researchErrors = 0;
        try
        {
            Directory.CreateDirectory(directory);
            // Share providers can finish reading after the sheet returns. Keep the latest shared archive until the next export.
            foreach (var old in new DirectoryInfo(directory).EnumerateFiles().OrderByDescending(file => file.LastWriteTimeUtc).Skip(1))
                RemoveTemporaryExport(old.FullName);
            if (evidence is not null)
            {
                var trackProgress = new Progress<ReportExportProgress>(state =>
                {
                    if (!_closed && notice.IsRunning && !token.IsCancellationRequested)
                        notice.Update($"Исследовательские данные {state.Completed} / {state.Total}", .44 * state.Completed / state.Total, stop);
                });
                string platform = DeviceInfo.Current.Platform.ToString();
                researchErrors = await TrackArchivePacking(Task.Run(() => TrackReportArchive.CreateAsync(reports, evidence, _trackStore.ReportAudioPath,
                    token, annotationsOnly ? null : _library.AnalyzeDiagnosticAsync, DiagnosticAppVersion, platform, trackProgress,
                    includeAudio: includeAudio && !annotationsOnly, compact: compact && !annotationsOnly,
                    annotationsOnly: annotationsOnly, acquireCompute: _library.AcquireExportComputeAsync), token));
            }
            token.ThrowIfCancellationRequested();
            var context = ReadDiagnosticContext();
            await TrackArchivePacking(Task.Run(async () =>
            {
                // Journal packing never invokes the analyzer. Acquire before
                // its storage lock and release before any picker or publication.
                using var packing = await _library.AcquireExportComputeAsync(token).ConfigureAwait(false);
                await _diagnostics.ExportAsync(temporary, selection, token, context, progress, evidence,
                    includeAudio && !annotationsOnly)
                    .ConfigureAwait(false);
            }, token));
            token.ThrowIfCancellationRequested();
            notice.Update("Выберите, куда сохранить архив…", .99, stop, waiting: true);

            string message;
            NotificationAction[] open = [];
#if WINDOWS
            if (Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native)
                throw new InvalidOperationException("Системное окно сохранения недоступно.");
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
            picker.FileTypeChoices.Add("ZIP", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(native));
            Windows.Storage.StorageFile? file;
            _pickerOpen = true;
            try { file = await picker.PickSaveFileAsync(); }
            finally { _pickerOpen = false; }
            if (file is null)
            {
                notice.Complete("Экспорт отменён", "Файл назначения не выбран.", outcome: OperationOutcome.Cancelled);
                return null;
            }
            await CopyDiagnosticArchiveAsync(temporary, file.Path, token);
            message = "Архив диагностики сохранён.";
            open = [new("Открыть папку", () => OpenReportLocation(file.Path, folder: true)),
                new("Открыть архив", () => OpenReportLocation(file.Path, folder: false))];
#elif ANDROID
            if (Window?.Handler?.PlatformView is not MainActivity activity)
                throw new InvalidOperationException("Системное окно сохранения недоступно.");
            var uri = await activity.PickReportDocumentAsync(name, token);
            if (uri is null)
            {
                notice.Complete("Экспорт отменён", "Файл назначения не выбран.", outcome: OperationOutcome.Cancelled);
                return null;
            }
            token.ThrowIfCancellationRequested();
            notice.Update("Запись ZIP в выбранное хранилище…", .99, actions: []);
            // A document provider need not offer an atomic rename. Complete the selected document once publication begins.
            await using (var target = global::Android.App.Application.Context.ContentResolver?.OpenOutputStream(uri, "wt")
                ?? throw new IOException("Не удалось открыть выбранный файл."))
            await using (var source = File.OpenRead(temporary))
            {
                await source.CopyToAsync(target);
                await target.FlushAsync();
            }
            message = "Архив диагностики сохранён.";
            open = [new("Открыть архив", () =>
            {
                try
                {
                    using var intent = new global::Android.Content.Intent(global::Android.Content.Intent.ActionView);
                    intent.SetDataAndType(uri, "application/zip");
                    intent.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission);
                    activity.StartActivity(intent);
                }
                catch (global::Android.Content.ActivityNotFoundException)
                { NotifyStatus("Архив сохранён", "На устройстве нет приложения для открытия ZIP."); }
            })];
#else
            await Share.Default.RequestAsync(new ShareFileRequest("Сохранить журнал диагностики",
                new ShareFile(temporary) { ContentType = "application/zip" }));
            sharedWithSystem = true;
            message = "Архив передан в меню экспорта.";
#endif
            if (!_closed)
                notice.Complete("Экспорт диагностики", message + (researchErrors == 0 ? "" : $" Ошибок свежего анализа: {researchErrors}."),
                    open, retain: true);
            return message;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) notice.Complete("Экспорт отменён", "Подготовка архива прекращена.", outcome: OperationOutcome.Cancelled);
            return null;
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("diagnostics.archive-export", ex);
            if (!_closed) notice.Complete("Ошибка экспорта", ex.GetType().Name, retain: true, outcome: OperationOutcome.Failed);
            return "Не удалось сохранить архив. " + ex.GetType().Name;
        }
        finally
        {
            if (!sharedWithSystem) RemoveTemporaryExport(temporary);
            if (evidence is not null) RemoveTemporaryExport(evidence);
        }
    }

    private static void RemoveTemporaryExport(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

#if WINDOWS
    private static async Task CopyDiagnosticArchiveAsync(string sourcePath, string destination, CancellationToken token)
    {
        string partial = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var source = File.OpenRead(sourcePath))
            await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, true))
                await source.CopyToAsync(target, token);
            token.ThrowIfCancellationRequested();
            File.Move(partial, destination, overwrite: true);
        }
        finally { RemoveTemporaryExport(partial); }
    }
#endif
}
