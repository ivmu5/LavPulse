using System.IO;
using System.Runtime.CompilerServices;
using System.Reflection;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;
using Laveyana.LavPulse.Diagnostics;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    // Only the "В отчёт" action opens a range/comment editor. Manual rhythm taps are
    // recorded directly by pressing "Ритм" without opening or replacing the player.
    private void OpenReportMarker(CachedTrack track, long position, TrackMarkMode mode)
    {
        if (_closed || _view.Panel is not null) return;
#if LAVPULSE_OWNED_WORKSPACE
        _ = RequestReportMarkerAsync(track, position, mode);
#else
        OpenPanel(() => CreateReportMarkerPanel(track, position, mode));
#endif
    }

    private TrackReportMarkPanel CreateReportMarkerPanel(CachedTrack track, long position, TrackMarkMode mode)
    {
        TrackReportMarkPanel? panel = null;
        panel = new(track, position, mode,
            mark => ReferenceEquals(_view.Panel, panel) && !_closed
                ? AddReportMarkAsync(track, mark) : Task.FromResult(false),
            () =>
            {
                // A late save completion must never close another screen.
                if (ReferenceEquals(_view.Panel, panel)) ClosePanel();
            });
        return panel;
    }

    // Weak keys prevent diagnostic reports from keeping evicted PCM/waveform/artwork objects alive.
    private readonly ConditionalWeakTable<CachedTrack, Task<string>> _tapAnalysisReports = new();
    private Task _pendingBeatWrites = Task.CompletedTask;
    private static readonly string? DiagnosticAppVersion =
        typeof(MainPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    private void RecordBassTap(CachedTrack track, long frame, Guid passId)
    {
        if (_closed || _worker is null || IsStopping || _view.Panel is not null)
        {
            return;
        }
        QueueBeatTap(track, frame, passId, _playback.EffectiveVisualDelayMilliseconds);
    }

    private void QueueBeatTap(CachedTrack track, long frame, Guid passId, int visualDelayMilliseconds)
    {
        // Capture the timestamp and calibration before any asynchronous work or queueing.
        var tap = ManualBeatTap.Capture(frame, DateTimeOffset.UtcNow,
            visualDelayMilliseconds, track.Waveform with { Rhythm = track.EffectiveRhythm },
            DiagnosticAppVersion) with { PassId = passId };
        _pendingBeatWrites = SaveBassTapAsync(_pendingBeatWrites, track, frame, tap);
    }

    private async Task SaveBassTapAsync(Task previous, CachedTrack track, long frame, ManualBeatTap tap)
    {
        try
        {
            if (_library.Find(track) is not { LocalPath: { } path })
                throw new FileNotFoundException("Оригинальный аудиофайл недоступен.");
            string id = Path.GetFileNameWithoutExtension(path);
            await previous;
            if (!File.Exists(path))
                throw new FileNotFoundException("Оригинальный аудиофайл недоступен.");
            var analysisTask = _tapAnalysisReports.GetValue(track, key => Task.Run(() =>
                TrackAnalysisReport.Create(key.Name, key.Waveform, key.AudioInfo, key.Title, key.Artist, key.Album)));
            string analysis = await analysisTask;
            // Do not serialize the growing report on the UI thread. Accepted taps are
            // drained on normal shutdown, even after the playback lifetime is cancelled.
            int count = await Task.Run(() => _reports.AppendBeatTapAsync(id, track.Name, track.Title, track.Artist,
                analysis, tap, CancellationToken.None, track.Waveform));
            var saved = await _reports.ReadTrackAsync(id, CancellationToken.None);
            if (_diagnostics.IsEnabled(Diagnostics.DiagnosticCategory.Analysis, Diagnostics.DiagnosticLevel.Research))
            {
                var metrics = new Dictionary<string, double>
                {
                    ["audioFrames"] = tap.Frame, ["sampleRateHz"] = PlaybackFormat.SampleRate,
                    ["visualDelayMs"] = tap.VisualDelayMilliseconds, ["timingToleranceMs"] = tap.TimingToleranceMilliseconds
                };
                if (tap.NearestBeatFrame is { } beat) metrics["offsetFromBeatFrames"] = tap.Frame - beat;
                if (tap.NearestTransientFrame is { } onset) metrics["offsetFromOnsetFrames"] = tap.Frame - onset;
                if (tap.LocalBpm is { } bpm) metrics["localBpm"] = bpm;
                _diagnostics.Record(Diagnostics.DiagnosticCategory.Analysis, "rhythm.tap", tap.PassId,
                    DiagnosticTextId(id), level: Diagnostics.DiagnosticLevel.Research, metrics: metrics);
            }
            if (!_closed && saved is not null) ShowAdaptiveGrid(track, saved);
            if (!_closed && count == 1) NotifyStatus("Диагностика", $"«{track.Title}» добавлен в отчёт.");
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("rhythm.tap-save", ex);
            if (_tapAnalysisReports.TryGetValue(track, out var task) && task.IsFaulted)
                _tapAnalysisReports.Remove(track);
            if (!_closed)
            {
                NotifyStatus("Ошибка отчёта", "Не удалось сохранить удар: " + ex.Message);
            }
        }
    }

    private static string? DiagnosticTextId(string id) => Diagnostics.DiagnosticText.IsTrackId(id.AsSpan()) ? id : null;

    private void RecordAnalysisFeedback(CachedTrack track, TrackBeatGrid? displayedGrid, TrackAnalysisFeedback feedback)
    {
        if (_closed) return;
        _pendingBeatWrites = SaveAnalysisFeedbackAsync(_pendingBeatWrites, track, displayedGrid,
            feedback with { AppVersion = DiagnosticAppVersion });
    }

    private async Task SaveAnalysisFeedbackAsync(Task previous, CachedTrack track, TrackBeatGrid? grid,
        TrackAnalysisFeedback feedback)
    {
        try
        {
            if (_library.Find(track) is not { LocalPath: { } path })
                throw new FileNotFoundException("Оригинальный аудиофайл недоступен.");
            string id = Path.GetFileNameWithoutExtension(path);
            await previous;
            await Task.Run(async () =>
            {
                // Capture the actual grid selected at the gesture, not a fresh export-time rescan.
                var waveform = track.Waveform with { Rhythm = grid };
                string analysis = TrackAnalysisReport.Create(track.Name, waveform, track.AudioInfo, track.Title, track.Artist, track.Album);
                long[] beats = grid?.BeatFrames.ToArray() ?? [];
                long[] transients = grid?.TransientFrames.ToArray() ?? [];
                using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                hash.AppendData(System.Text.Encoding.UTF8.GetBytes(analysis));
                hash.AppendData(new[] { feedback.AdaptiveGrid ? (byte)1 : (byte)0 });
                hash.AppendData(BitConverter.GetBytes(beats.Length));
                hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(beats.AsSpan()));
                hash.AppendData(BitConverter.GetBytes(transients.Length));
                hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(transients.AsSpan()));
                string snapshotId = Convert.ToHexString(hash.GetHashAndReset());
                var snapshot = new AnalysisFeedbackSnapshot(snapshotId, analysis, beats, transients, grid?.Bpm,
                    grid?.Confidence, waveform.TotalFrames, feedback.AdaptiveGrid);
                await _reports.AddFeedbackAsync(id, track.Name, track.Title, track.Artist,
                    feedback with { SnapshotId = snapshotId }, snapshot, CancellationToken.None);
            });
            if (_diagnostics.IsEnabled(DiagnosticCategory.Analysis))
                _diagnostics.Record(DiagnosticCategory.Analysis, "analysis.feedback", track: DiagnosticTrackKey(_library.Find(track)),
                    value: feedback.Frame, secondary: feedback.Positive ? 1 : -1);
            if (!_closed) NotifyStatus("Диагностика", feedback.Positive ? "Положительная оценка сохранена." : "Ошибка анализа добавлена в отчёт.");
        }
        catch (Exception ex) { if (!_closed) NotifyStatus("Ошибка отчёта", "Не удалось сохранить оценку: " + ex.Message); }
    }

    private void RestoreDeckGrid(CachedTrack track) => _ = RestoreBassTapsAsync(track);

    private async Task RestoreBassTapsAsync(CachedTrack track)
    {
        try
        {
            if (_closed) return;
            var file = _library.Find(track);
            if (file?.LocalPath is not { } path) return;
            string id = Path.GetFileNameWithoutExtension(path);
            var token = _lifetime.Token;
            while (!_closed && !token.IsCancellationRequested)
            {
                var writes = _pendingBeatWrites;
                await writes;
                var saved = await Task.Run(() => _reports.ReadTrackAsync(id, token), token);
                if (_closed) return;
                // The preview read started before another edit or clear. Do
                // not repaint a stale selection over the completed write.
                if (!ReferenceEquals(writes, _pendingBeatWrites)) continue;
                if (saved is not null) ShowAdaptiveGrid(track, saved);
                return;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed) System.Diagnostics.Debug.WriteLine("Could not restore manual beats: " + ex);
        }
    }

    private void ShowAdaptiveGrid(CachedTrack track, TrackIssueReport report)
    {
        var grid = AdaptiveGridAnalyzer.GetDisplayGrid(track.Waveform, report.AdaptiveGrid, report.UseAdaptiveGrid);
        if (grid is not null && !track.CanUseAcceptedRhythm(grid)) grid = null;
        int count = report.BeatTaps?.Count ?? 0;
        long[] markers = (report.EffectiveBeatTaps ?? ManualTapPasses.Effective(report.BeatTaps ?? []))
            .Select(tap => tap.Frame).ToArray();
        _view.CurrentDeck.SetAdaptiveGridState(track, grid, count, markers, report.AcceptedGrid is not null);
        _view.IncomingDeck.SetAdaptiveGridState(track, grid, count, markers, report.AcceptedGrid is not null);
    }

    private void SelectAdaptiveGrid(CachedTrack track, bool enabled)
    {
        if (_closed) return;
        _pendingBeatWrites = SelectAdaptiveGridAsync(_pendingBeatWrites, track, enabled);
    }

    private async Task SelectAdaptiveGridAsync(Task previous, CachedTrack track, bool enabled)
    {
        try
        {
            await previous;
            if (_library.Find(track) is not { LocalPath: { } path }) return;
            string id = Path.GetFileNameWithoutExtension(path);
            await Task.Run(() => _reports.SetAdaptiveGridEnabledAsync(id, enabled, CancellationToken.None));
            var saved = await _reports.ReadTrackAsync(id, CancellationToken.None);
            if (!_closed && saved is not null) ShowAdaptiveGrid(track, saved);
        }
        catch (Exception ex) { NotifyStatus("Ритм", "Не удалось изменить сетку: " + ex.Message); }
    }

    private void SetAcceptedGrid(CachedTrack track, TrackBeatGrid? preview)
    {
        if (_closed) return;
        _pendingBeatWrites = SetAcceptedGridAsync(_pendingBeatWrites, track, preview);
    }

    private async Task SetAcceptedGridAsync(Task previous, CachedTrack track, TrackBeatGrid? preview)
    {
        try
        {
            await previous;
            if (_library.Find(track) is not { LocalPath: { } path }) return;
            string id = Path.GetFileNameWithoutExtension(path);
            bool updated = await Task.Run(() => _reports.SetAcceptedGridAsync(id, track, preview,
                CancellationToken.None));
            if (_closed) return;
            if (updated)
            {
                _playback.RefreshIntelligentAutoMixPlan();
                UpdateMixPreview();
                _library.InvalidateMixRhythm(path);
            }
            var saved = await _reports.ReadTrackAsync(id, CancellationToken.None);
            if (_closed) return;
            if (saved is not null) ShowAdaptiveGrid(track, saved);
            NotifyStatus("Ритм", updated
                ? preview is null ? "Восстановлена исходная рабочая сетка." : "Уточнённая сетка принята."
                : "Сетка изменилась или непригодна для принятия. Проверьте предпросмотр.");
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("rhythm.accepted-grid", ex);
            if (!_closed) NotifyStatus("Ритм", "Не удалось изменить рабочую сетку: " + ex.Message);
        }
    }

    private async Task<bool> AddReportMarkAsync(CachedTrack track, TrackReportSelection selection)
    {
        if (_closed) return false;
        try
        {
            if (_library.Find(track) is not { LocalPath: { } path } || !File.Exists(path))
                throw new FileNotFoundException("Оригинальный аудиофайл недоступен.");
            string id = Path.GetFileNameWithoutExtension(path);
            long end = track.Waveform.TotalFrames;
            long startFrame = Math.Clamp(selection.StartFrame, 0, end);
            long endFrame = Math.Clamp(selection.EndFrame, startFrame, end);
            var kind = selection.Mode == TrackMarkMode.StrongRhythm
                ? TrackReportMarkKind.StrongRhythm : TrackReportMarkKind.Problem;
            string analysis = await Task.Run(() => TrackAnalysisReport.Create(
                track.Name, track.Waveform, track.AudioInfo, track.Title, track.Artist, track.Album),
                _lifetime.Token);
            await _reports.AddAsync(id, track.Name, track.Title, track.Artist, analysis,
                new TrackIssueMark(startFrame, endFrame, selection.Comment, DateTimeOffset.UtcNow, kind,
                    selection.TimingToleranceMilliseconds, selection.PossibleMissingBeats,
                    selection.SuggestedBpm), _lifetime.Token);
            NotifyStatus("Диагностика", selection.Mode == TrackMarkMode.StrongRhythm
                ? $"Отмечен сильный ритм «{track.Title}»"
                : $"Комментарий добавлен в отчёт «{track.Title}»");
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            NotifyStatus("Ошибка отчёта", "Не удалось сохранить отметку: " + ex.Message);
            return false;
        }
    }

    private async Task<string> ReportSummaryAsync()
    {
        await _pendingBeatWrites;
        var reports = await _reports.ReadAllAsync(_lifetime.Token);
        return $"Треков: {reports.Length}; комментариев и участков: {reports.Sum(r => r.Marks.Count)}; " +
            $"ручных ударов: {reports.Sum(r => r.BeatTaps?.Count ?? 0)}; оценок: {reports.Sum(r => r.Feedback?.Length ?? 0)}";
    }

    private Task<string?> ExportReportZipAsync(bool includeAudio) => ExportReportZipAsync(includeAudio, compact: false);

    private async Task<string?> ExportReportZipAsync(bool includeAudio, bool compact, bool annotationsOnly = false)
    {
        if (_closed) return null;
        if (_pickerOpen || _archiveExportInProgress)
            return "Другая операция выбора файла или экспорта уже выполняется.";
        _archiveExportInProgress = true;
        try { return await ExportReportZipCoreAsync(includeAudio, compact, annotationsOnly); }
        finally { _archiveExportInProgress = false; }
    }

    private async Task<string?> ExportReportZipCoreAsync(bool includeAudio, bool compact, bool annotationsOnly)
    {
        await _pendingBeatWrites.WaitAsync(_lifetime.Token);
        _lifetime.Token.ThrowIfCancellationRequested();
        var reports = await _reports.ReadAllAsync(_lifetime.Token);
        if (reports.Length == 0)
        {
#if WINDOWS
            _view.ShowNotification("Экспорт отчёта", "Отчёт пуст. Нет сохранённых отметок или комментариев.");
#endif
            throw new InvalidOperationException("Отчёт пуст. Нет сохранённых отметок или комментариев.");
        }
        string suggested = (annotationsOnly ? "LavPulse_Annotations_" : "LavPulse_Report_") + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
#if WINDOWS
        return await ExportWindowsReportAsync(reports, suggested, includeAudio, compact, annotationsOnly);
#else
        RequestOperationNotificationAccess();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = cancel.Token;
        var notice = _view.ShowNotification("Экспорт отчёта", $"Подготовка {reports.Length} треков…",
            running: true, category: "report-export");
        var actions = new NotificationAction[] { new("Отменить", cancel.Cancel) };
        notice.Update("Подготовка ZIP…", 0, actions);
        var progress = new Progress<ReportExportProgress>(state =>
        {
            if (_closed || token.IsCancellationRequested || !notice.IsRunning) return;
            notice.Update($"Обработано {state.Completed} / {state.Total} треков",
                .98 * state.Completed / Math.Max(1, state.Total), actions);
        });
        string temporary = Path.Combine(FileSystem.CacheDirectory, Guid.NewGuid().ToString("N") + ".zip");
        bool sharedWithSystem = false;
        try
        {
            string platform = DeviceInfo.Current.Platform.ToString();
            int errors = await TrackArchivePacking(Task.Run(() => TrackReportArchive.CreateAsync(reports, temporary,
                _trackStore.ReportAudioPath, token, _library.AnalyzeDiagnosticAsync,
                DiagnosticAppVersion, platform, progress, includeAudio: includeAudio, compact: compact,
                annotationsOnly: annotationsOnly, acquireCompute: _library.AcquireExportComputeAsync), token));
            token.ThrowIfCancellationRequested();
            notice.Update("Выберите, куда сохранить архив…", .99, actions, waiting: true);
#if ANDROID
            if (Window?.Handler?.PlatformView is not MainActivity activity)
                throw new InvalidOperationException("Выбор файла недоступен.");
            var uri = await activity.PickReportDocumentAsync(suggested, token);
            if (uri is null)
            {
                notice.Complete("Экспорт отменён", "Файл назначения не выбран.", outcome: OperationOutcome.Cancelled);
                return null;
            }
            notice.Update("Запись ZIP…", .99, actions);
            await using var source = File.OpenRead(temporary);
            await using var target = Android.App.Application.Context.ContentResolver?.OpenOutputStream(uri, "w")
                ?? throw new IOException("Не удалось открыть файл назначения.");
            await source.CopyToAsync(target, token);
            await target.FlushAsync(token);
            string message = "ZIP-архив сохранён.";
#else
            await Share.Default.RequestAsync(new ShareFileRequest("Сохранить отчёт LavPulse", new ShareFile(temporary)));
            sharedWithSystem = true;
            string message = "ZIP передан в системное меню экспорта.";
#endif
            if (!_closed)
                notice.Complete("Экспорт отчёта", message + (errors == 0 ? "" : $" Без свежей диагностики: {errors}."));
            return message;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) notice.Complete("Экспорт отменён", "Операция отменена.", outcome: OperationOutcome.Cancelled);
            return null;
        }
        catch (Exception ex)
        {
            if (!_closed) notice.Complete("Ошибка экспорта", ex.Message, retain: true, outcome: OperationOutcome.Failed);
            throw;
        }
        finally
        {
            // The share sheet may still read its file after returning.
            if (!sharedWithSystem)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
#endif
    }

    private void NotifyStatus(string title, string message)
    {
        if (_closed) return;
        _view.ShowNotification(title, message);
    }

    private async Task<string> ClearReportsAsync()
    {
        if (!await _view.ConfirmActionAsync("Очистить отчёты?",
            "Будут удалены комментарии, ручные отметки, принятые сетки и оценки анализа. Аудиофайлы и исходный анализ сохранятся.",
            "Очистить", "Отмена"))
            return "Очистка отменена.";
        var clear = ClearReportsCoreAsync(_pendingBeatWrites);
        _pendingBeatWrites = clear;
        return await clear;
    }

    private async Task<string> ClearReportsCoreAsync(Task previous)
    {
        try
        {
            await previous;
            await Task.Run(() => _reports.ClearAsync(_lifetime.Token));
            if (!_closed)
            {
                _playback.RefreshIntelligentAutoMixPlan();
                UpdateMixPreview();
                _library.InvalidateMixRhythm(null);
                _view.CurrentDeck.ClearBassTaps();
                _view.IncomingDeck.ClearBassTaps();
            }
            const string message = "Замечания, ручные удары, принятые сетки и оценки анализа удалены.";
            NotifyStatus("Отчёты очищены", message);
            return message;
        }
        catch (Exception ex)
        {
            RecordDiagnosticFailure("rhythm.reports-clear", ex);
            const string message = "Не удалось очистить отчёты.";
            if (!_closed) NotifyStatus("Диагностика", message);
            return message;
        }
    }
}




