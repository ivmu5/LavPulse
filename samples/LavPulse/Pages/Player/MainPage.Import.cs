using System.Diagnostics;
using Laveyana.LavPulse.Tracks;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private const int ImportBatchSize = 16;
    private static readonly TimeSpan ImportCheckpointInterval = TimeSpan.FromMilliseconds(500);

    private TrackFile[] _analysisQueue = [];
    private readonly SemaphoreSlim _importGate = new(1);

    private Task<(IReadOnlyList<TrackFile> Tracks, int Updated)> ImportLocalTracksAsync(IReadOnlyList<TrackFile> files, bool loadFirst = false) =>
        ImportLocalTracksAsync(files.Select(file => new FolderTrack(file, [])).ToArray(), loadFirst);

    private async Task<(IReadOnlyList<TrackFile> Tracks, int Updated)> ImportLocalTracksAsync(IReadOnlyList<FolderTrack> files, bool loadFirst,
        bool alreadyLocal = false, bool addToQueue = true)
    {
        if (_closed) return ([], 0);
        var token = _lifetime.Token;
        var requested = new List<TrackFile>();
        int updated = 0;
        try
        {
            await (_restoreQueue ??= RestoreLocalQueueAsync());
            await _importGate.WaitAsync(token);
            var conflicts = new List<(TrackFile File, TrackImportMetadataProposal Proposal)>();
            var inspected = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var changedMetadata = new HashSet<string>(inspected.Comparer);
            int metadataErrors = 0;
            int pending = 0;
            long lastCheckpoint = Stopwatch.GetTimestamp();
            try
            {
                foreach (var item in files)
                {
                    token.ThrowIfCancellationRequested();
                    var file = item.File;
                    if (!TrackFile.IsSupportedAudio(file.Name)) continue;
                    TrackFile local;
                    try { local = alreadyLocal ? file : await Task.Run(() => _trackStore.CopyAsync(file, token), token); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _view.Status.Text = $"Не удалось сохранить {file.Name}. {ex.Message}";
                        continue;
                    }
                    if (_closed) break;
                    var canonical = _library.Add([local], [])[0];
                    if (!alreadyLocal && local.LocalPath is { } path && inspected.Add(path))
                    {
                        try
                        {
                            if (await _library.InspectImportMetadataAsync(local, token) is { } proposal)
                            {
                                if (proposal.HasConflict) conflicts.Add((canonical, proposal));
                                else
                                {
                                    await _library.SetImportedMetadataAsync(canonical, proposal.Suggested, token);
                                    changedMetadata.Add(path);
                                }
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
                        _queue.AddRange([canonical]);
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
                if (conflicts.Count > 0 && !_closed)
                {
                    if (pending > 0) await FlushAsync();
                    var choices = await _view.ReviewImportMetadataAsync(conflicts.Select(x => x.Proposal).ToArray(), token);
                    if (choices is not null)
                    {
                        for (int i = 0; i < choices.Length; i++)
                        {
                            try
                            {
                                await _library.SetImportedMetadataAsync(conflicts[i].File, choices[i], token);
                                changedMetadata.Add(conflicts[i].File.LocalPath!);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            { metadataErrors++; Debug.WriteLine(ex); }
                        }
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
                }
                return save;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return (requested, updated);
    }

    /// <summary>Keeps each local copy and starts analysis as the files appear in the queue.</summary>
    private async Task AddFilesAsync(IReadOnlyList<TrackFile> files)
    {
        await ImportLocalTracksAsync(files, loadFirst: true);
        if (!_closed && !IsLoadingFirst) await SelectDefaultAsync();
    }
}
