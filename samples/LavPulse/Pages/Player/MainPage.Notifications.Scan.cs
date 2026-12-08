using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private Task _libraryNotificationScan = Task.CompletedTask;

    private void StartLibraryNotificationScan(TrackLibrarySelection selection, bool replace)
    {
        if (_closed) return;
        if (!_libraryNotificationScan.IsCompleted)
        {
            _view.ShowNotification("Анализ медиатеки", "Анализ уже выполняется. Используйте кнопки в уведомлении.");
            return;
        }
        RequestOperationNotificationAccess();
        _libraryNotificationScan = RunLibraryNotificationScanAsync(selection, replace);
    }

    private async Task RunLibraryNotificationScanAsync(TrackLibrarySelection selection, bool replace)
    {
        using var batch = new TrackScanBatch(PlayerSettings.ResolveAnalysisParallelism(_settings.AnalysisParallelism), _lifetime.Token);
        var notice = _view.ShowNotification(replace ? "Повторный анализ" : "Анализ медиатеки",
            "Подготовка списка треков…", running: true, category: "library-analysis");
        bool stopping = false;
        void Stop()
        {
            if (stopping || !notice.IsRunning) return;
            stopping = true;
            batch.Stop();
            notice.Update("Остановка анализа…", actions: []);
        }
        notice.Update("Подготовка списка треков…", 0, [new("Остановить", Stop)]);
        var recent = new Queue<string>();
        try
        {
            var files = await ListLibraryScanTracksAsync(selection, batch.Token);
            batch.Token.ThrowIfCancellationRequested();
            if (!replace) files = files.Where(file => !_library.HasAnalysis(file)).ToArray();
            if (files.Count == 0)
            {
                notice.Complete("Анализ медиатеки", "Нет треков для анализа.");
                return;
            }
            var result = await batch.RunAsync(files, (file, token) => ScanLibraryTrackAsync(file, replace, token),
                (active, finished, total) =>
                {
                    if (_closed || stopping) return;
                    var actions = new List<NotificationAction> { new("Остановить", Stop) };
                    foreach (var file in active)
                    {
                        var current = file;
                        actions.Add(new("Пропустить: " + current.Name, () =>
                        {
                            if (!stopping && notice.IsRunning) batch.Skip(current);
                        }));
                    }
                    string names = string.Join("\n", active.Select(file => file.Name));
                    notice.Update($"Обработано {finished} / {total} · В работе: {active.Count}\n{names}" +
                        (recent.Count == 0 ? "" : "\nПоследние результаты:\n" + string.Join("\n", recent)),
                        finished / (double)total, actions);
                },
                file =>
                {
                    if (!_closed && file.LocalPath is { } path && _view.Panel is TrackLibraryPanel panel)
                        panel.RefreshCompletedAnalysis(path);
                }, _trackStore.ReadTrackStorageSizeAsync, row =>
                {
                    string last = $"{row.File.Name}: {row.Outcome switch
                    {
                        TrackScanOutcome.Scanned => "готово",
                        TrackScanOutcome.Skipped => "пропущен",
                        TrackScanOutcome.Stopped => "остановлен",
                        _ => "ошибка"
                    }} · {row.Elapsed.TotalSeconds:F1} с";
                    if (row.BeforeBytes is long before && row.AfterBytes is long after)
                        last += $" · {before / 1048576d:F1} → {after / 1048576d:F1} МБ";
                    recent.Enqueue(last);
                    if (recent.Count > 3) recent.Dequeue();
                });
            if (!_closed)
                notice.Complete(batch.Token.IsCancellationRequested ? "Анализ остановлен" : "Анализ завершён",
                    $"Проанализировано: {result.Scanned} · Пропущено: {result.Skipped} · Ошибок: {result.Failed}" +
                    (batch.Token.IsCancellationRequested ? $" · Не завершено: {files.Count - result.Scanned - result.Skipped - result.Failed}" : "") +
                    (recent.Count == 0 ? "" : "\nПоследние результаты:\n" + string.Join("\n", recent)),
                    retain: true, outcome: batch.Token.IsCancellationRequested ? OperationOutcome.Cancelled : OperationOutcome.Succeeded);
        }
        catch (OperationCanceledException) when (batch.Token.IsCancellationRequested)
        {
            if (!_closed) notice.Complete("Анализ остановлен", "Операция отменена.", outcome: OperationOutcome.Cancelled);
        }
        catch (Exception ex)
        {
            if (!_closed) notice.Complete("Ошибка анализа", ex.Message, retain: true, outcome: OperationOutcome.Failed);
        }
    }

}
