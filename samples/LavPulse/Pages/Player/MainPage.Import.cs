using System.Diagnostics;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Tracks;
using Laveyana.LavPulse.Diagnostics;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private const int ImportBatchSize = 16;
    private const int QueueNoticePreviewSize = 8;
    private static readonly TimeSpan ImportCheckpointInterval = TimeSpan.FromMilliseconds(500);

    private TrackFile[] _analysisQueue = [];
    private readonly SemaphoreSlim _importGate = new(1);

    private Task<(IReadOnlyList<TrackFile> Tracks, int Updated)> ImportLocalTracksAsync(IReadOnlyList<TrackFile> files, bool loadFirst = false) =>
        ImportLocalTracksAsync(files.Select(file => new FolderTrack(file, [])).ToArray(), loadFirst);

    private async Task<(IReadOnlyList<TrackFile> Tracks, int Updated)> ImportLocalTracksAsync(IReadOnlyList<FolderTrack> files, bool loadFirst,
        bool alreadyLocal = false, bool addToQueue = true)
    {
        if (_closed) return ([], 0);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = cancel.Token;
        PlayerNotification? notice = null;
        NotificationAction[]? actions = null;
        if (!alreadyLocal && files.Count != 0)
        {
            RequestOperationNotificationAccess();
            notice = _view.ShowNotification("Импорт музыки", $"Подготовка {files.Count} файлов…", running: true, category: "import");
            actions = [new("Остановить", cancel.Cancel)];
            notice.Update("Подготовка импорта…", actions: actions);
        }
        var requested = new List<TrackFile>();
        Queue<string>? queuePreview = null;
        int updated = 0;
        try
        {
            await (_restoreQueue ??= RestoreLocalQueueAsync());
            await _importGate.WaitAsync(token);
            var conflicts = new List<(TrackFile File, TrackEditorRequest Request)>();
            var automatic = new List<(TrackFile File, TrackCatalogDraft Draft)>();
            var inspected = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var changedMetadata = new HashSet<string>(inspected.Comparer);
            int metadataErrors = 0;
            int pending = 0;
            long lastCheckpoint = Stopwatch.GetTimestamp();
            long lastNotice = 0;
            int visited = 0, failedCopies = 0;
            try
            {
                foreach (var item in files)
                {
                    token.ThrowIfCancellationRequested();
                    var file = item.File;
                    if (notice is not null && (lastNotice == 0 || Stopwatch.GetElapsedTime(lastNotice) >= TimeSpan.FromMilliseconds(200)))
                    {
                        lastNotice = Stopwatch.GetTimestamp();
                        notice.Update($"Обработано {visited} / {files.Count} файлов", visited / (double)files.Count);
                    }
                    visited++;
                    if (!TrackFile.IsSupportedAudio(file.Name)) continue;
                    TrackFile local;
                    try { local = alreadyLocal ? file : await Task.Run(() => _trackStore.CopyAsync(file, token, _library.AcquireBackgroundComputeAsync), token); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _view.Status.Text = $"Не удалось сохранить {file.Name}. {ex.Message}";
                        failedCopies++;
                        continue;
                    }
                    if (_closed) break;
                    var canonical = _library.Add(new[] { local }, [])[0];
                    if (!alreadyLocal && local.LocalPath is { } path && inspected.Add(path))
                    {
                        try
                        {
                            if (await _library.InspectImportMetadataAsync(local, token) is { } proposal)
                            {
                                var draft = TrackCatalogText.Parse(proposal.Suggested);
                                if (proposal.HasConflict && _diagnostics.IsEnabled(DiagnosticCategory.Catalog))
                                    _diagnostics.Record(DiagnosticCategory.Catalog, "metadata.conflict",
                                        track: DiagnosticTrackKey(local), value: proposal.TitleConflict ? 1 : 0,
                                        secondary: proposal.ArtistConflict ? 1 : 0);
                                if (proposal.HasConflict || TrackCatalogText.AmbiguousCredits(proposal.Suggested.Artist) ||
                                    TrackCatalogText.AmbiguousCredits(proposal.Parsed.Artist))
                                    conflicts.Add((canonical, new TrackEditorRequest(proposal, draft) { File = canonical }));
                                else automatic.Add((canonical, draft));
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            metadataErrors++;
                            Debug.WriteLine(ex);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    if (_closed) break;
                    bool remember = !alreadyLocal && _trackStore.Remember(local, item.Folders);
                    bool add = addToQueue && !_queue.Contains(canonical);
                    if (add)
                    {
                        _queue.AddRange(new[] { canonical });
                        if (alreadyLocal)
                        {
                            queuePreview ??= new(QueueNoticePreviewSize);
                            if (queuePreview.Count == QueueNoticePreviewSize) queuePreview.Dequeue();
                            queuePreview.Enqueue(canonical.Name);
                        }
                    }
                    requested.Add(canonical);
                    if (!add && !remember) continue;
                    pending++;
                    if (addToQueue ? add : remember) updated++;
                    bool first = add && loadFirst && _playback.Snapshot.Current is null && !IsLoadingFirst;
                    if (alreadyLocal || (!first && pending < ImportBatchSize &&
                        Stopwatch.GetElapsedTime(lastCheckpoint) < ImportCheckpointInterval)) continue;
                    await FlushAsync();
                }
                if (pending > 0) await FlushAsync();
                if (automatic.Count > 0)
                {
                    try
                    {
                        await _library.SaveCatalogEditsAsync(automatic, token);
                        foreach (var edit in automatic) changedMetadata.Add(edit.File.LocalPath!);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { metadataErrors += automatic.Count; Debug.WriteLine(ex); }
                }
                if (conflicts.Count > 0 && !_closed)
                {
                    notice?.Update("Требуется подтвердить метаданные.", .98, actions, waiting: true);
                    TrackCatalogDraft[]? choices = null;
                    try
                    {
                        choices = await _view.ReviewTrackCatalogAsync(conflicts.Select(x => x.Request).ToArray(),
                            await _trackStore.ReadParentOptionsAsync(token),
                            (await _trackStore.ReadCatalogAsync(token)).Artists, token,
                            InformationPageOpened, RefreshAfterInformationPageClosed);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        metadataErrors += conflicts.Count;
                        Debug.WriteLine(ex);
                    }
                    notice?.Update("Сохранение каталога…", .99, actions);
                    if (choices is not null)
                    {
                        try
                        {
                            var edits = choices.Select((choice, i) => (conflicts[i].File, choice)).ToArray();
                            await _library.SaveCatalogEditsAsync(edits, token);
                            foreach (var edit in edits)
                            {
                                changedMetadata.Add(edit.File.LocalPath!);
                                if (_diagnostics.IsEnabled(DiagnosticCategory.Catalog))
                                    _diagnostics.Record(DiagnosticCategory.Catalog, "metadata.reviewed",
                                        track: DiagnosticTrackKey(edit.File), value: edit.Item2.Artists.Length,
                                        secondary: edit.Item2.Versions.Length);
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        { metadataErrors += conflicts.Count; Debug.WriteLine(ex); }
                    }
                }
                if (!_closed && changedMetadata.Count > 0)
                {
                    _view.RefreshImportedMetadata();
                    if (_view.Panel is Laveyana.LavPulse.Controls.TrackLibraryPanel panel)
                        panel.RefreshImportedMetadata(changedMetadata);
                    UpdateQueue();
                    UpdateSystemPlayback(_playback.PresentedSnapshot.Current, force: true);
                }
                if (metadataErrors > 0 && !_closed)
                    _view.Status.Text = $"Импорт завершён. Не удалось обработать метаданные: {metadataErrors}.";
            }
            finally
            {
                try
                {
                    if (pending > 0)
                    {
                        var save = FlushAsync();
                        if (!alreadyLocal) await save;
                    }
                }
                finally { _importGate.Release(); }
            }

            if (!_closed)
                notice?.Complete("Импорт завершён", $"Доступно треков: {requested.Count} · Добавлено: {updated}" +
                    (failedCopies + metadataErrors == 0 ? "" : $" · Ошибок: {failedCopies + metadataErrors}"),
                    outcome: requested.Count == 0 && failedCopies > 0 ? OperationOutcome.Failed : OperationOutcome.Succeeded);

            Task FlushAsync()
            {
                pending = 0;
                lastCheckpoint = Stopwatch.GetTimestamp();
                var save = SaveQueueAsync();
                if (addToQueue && !_closed)
                {
                    if (loadFirst && _queue.Tracks.Count > 0 && _playback.Snapshot.Current is null && !IsLoadingFirst)
                        _ = LoadFirstAsync();
                    UpdateQueue();
                    if (queuePreview is { Count: > 0 })
                    {
                        try { _view.ShowQueueAdditions(queuePreview.ToArray(), updated); }
                        catch (Exception failure) { RecordDiagnosticFailure("notification.queue-add", failure); }
                    }
                }
                return save;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) notice?.Complete("Импорт остановлен", $"Обработано треков: {requested.Count}.",
                outcome: OperationOutcome.Cancelled);
        }
        catch (Exception ex)
        {
            if (!_closed) notice?.Complete("Ошибка импорта", ex.Message, outcome: OperationOutcome.Failed);
            throw;
        }
        return (requested, updated);
    }

    /// <summary>Keeps each local copy and starts analysis as the files appear in the queue.</summary>
    private async Task AddFilesAsync(IReadOnlyList<TrackFile> files)
    {
        await ImportLocalTracksAsync(files, loadFirst: true);
        if (!_closed && !IsLoadingFirst) await SelectDefaultAsync();
    }
}
