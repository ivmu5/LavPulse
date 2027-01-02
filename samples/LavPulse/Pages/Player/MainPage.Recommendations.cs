using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Controls;
using Laveyana.LavPulse.Diagnostics;

namespace Laveyana.LavPulse;

public sealed partial class MainPage
{
    private const int RecommendationLimit = 3;
    private const int RecommendationScanLimit = 512;
    private sealed record RecommendedTrack(TrackFile File, MixRecommendationAssessment Match, bool Recent);
    private RecommendedTrack[] _recommended = [];
    private TrackFile[] _recommendationFiles = [];
    private readonly Queue<TrackFile> _recentRecommendations = new();
    private readonly Dictionary<TrackFile, string> _recommendationPreparation = new();
    private CancellationTokenSource? _recommendationRequest;
    private Task _recommendationWorker = Task.CompletedTask;
    private CachedTrack? _recommendationTrack;
    private TrackBeatGrid? _recommendationRhythm;
    private double? _recommendationTarget;
    private int _recommendationScanOffset;
    private Guid _recommendationOperation;
    private string _recommendationMessage = "Начните воспроизведение трека";

    private void SelectRecommendations(bool enabled)
    {
        if (_manualDeckMode && enabled)
        {
            _view.ShowQueueFeed();
            return;
        }
        if (_closed || _recommendations == enabled) return;
        _recommendations = enabled;
        CancelRecommendationSearch();
        SetRecommended([], enabled && _shownCurrent is not null ? "Поиск треков для сведения…" : "Начните воспроизведение трека");
        _recommendationTrack = null;
        _recommendationRhythm = null;
        _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.mode", value: enabled ? 1 : 0);
        // Keep the currently rendering fade intact. The next promotion will
        // select from the newly chosen feed, never overwrite a leased voice.
        if (!_playback.Snapshot.IsMixing && TrySetSelection(null))
            _ = SelectDefaultAsync();
        UpdateQueue();
    }

    private void CancelRecommendationSearch()
    {
        var request = _recommendationRequest;
        _recommendationRequest = null;
        request?.Cancel();
    }

    private void SetRecommended(RecommendedTrack[] items, string message)
    {
        _recommended = items;
        _recommendationFiles = items.Select(item => item.File).ToArray();
        _recommendationMessage = message;
        foreach (var file in _recommendationPreparation.Keys.Where(file => !_recommendationFiles.Contains(file)).ToArray())
            _recommendationPreparation.Remove(file);
    }

    private void RememberPlayedTrack(TrackFile file)
    {
        // Prefer freshness without making small libraries run out of music.
        if (_recentRecommendations.Contains(file)) return;
        _recentRecommendations.Enqueue(file);
        while (_recentRecommendations.Count > 16) _recentRecommendations.Dequeue();
    }

    private bool IsSelectedSource(TrackFile file) => _recommendations
        ? _recommendationFiles.Contains(file) : _queue.Contains(file);

    private Task EnsureRecommendationsAsync(bool force = false)
    {
        if (_closed || !_recommendations || _playback.Snapshot is not { IsMixing: false, Current: { } playing } ||
            !ReferenceEquals(playing.Track, _shownCurrent))
            return Task.CompletedTask;
        var current = playing.Track;
        var rhythm = current.EffectiveRhythm;
        var tempo = _playback.MasterTempo;
        if (!force && ReferenceEquals(_recommendationTrack, current) &&
            ReferenceEquals(_recommendationRhythm, rhythm))
            return _recommendationWorker;
        CancelRecommendationSearch();
        if (!ReferenceEquals(_recommendationTrack, current))
            SetRecommended([], "Поиск треков для сведения…");
        _recommendationTrack = current;
        _recommendationRhythm = rhythm;
        _recommendationTarget = tempo.TargetBpm;
        _recommendationPreparation.Clear();
        var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _recommendationRequest = request;
        Guid operation = _recommendationOperation = Guid.NewGuid();
        _recommendationWorker = FindRecommendationsAsync(current, tempo, operation, request);
        UpdateQueue();
        return _recommendationWorker;
    }

    private bool IsRecommendationRequest(CachedTrack current, CancellationTokenSource request) =>
        !_closed && _recommendations && !request.IsCancellationRequested &&
        ReferenceEquals(_recommendationRequest, request) && ReferenceEquals(_shownCurrent, current) &&
        _playback.Snapshot is { IsMixing: false, Current: { } playing } && ReferenceEquals(playing.Track, current);

    private async Task FindRecommendationsAsync(CachedTrack current, MasterTempoStatus tempo,
        Guid operation, CancellationTokenSource request)
    {
        await Task.Yield();
        var token = request.Token;
        try
        {
            if (!IsRecommendationRequest(current, request)) return;
            var queue = _queue.CaptureTracks();
            var upcoming = _queue.GetUpcoming(16);
            var active = _library.Find(current);
            var recent = _recentRecommendations.ToHashSet();
            int crossfade = _settings.CrossfadeMilliseconds;
            _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.search-start", operation, DiagnosticTrackKey(active),
                tempo.TargetBpm, tempo.EffectiveBpm, metrics: new() { ["limit"] = RecommendationLimit, ["crossfadeMs"] = crossfade, ["intelligentEnabled"] = _settings.IntelligentAutoMix ? 1 : 0 });

            // Resolve originals on a background lane, canonicalize identities
            // on the page owner, then read at most one bounded window per set.
            var library = await _library.RunCatalogWorkAsync(t =>
                Task.FromResult(_trackStore.RecommendationFiles(t)), token);
            if (!IsRecommendationRequest(current, request)) return;
            var all = _library.Add(queue.Concat(library), []).Where(file => !ReferenceEquals(file, active)).ToArray();
            int offset = all.Length == 0 ? 0 : _recommendationScanOffset % all.Length;
            var scan = upcoming.Concat(all.Skip(offset)).Concat(all.Take(offset))
                .Where(file => !ReferenceEquals(file, active)).Distinct().Take(RecommendationScanLimit).ToArray();
            _recommendationScanOffset = all.Length == 0 ? 0 : (offset + Math.Max(1, scan.Length - upcoming.Length)) % all.Length;
            var result = await _library.RunCatalogWorkAsync(async t =>
            {
                var best = new List<RecommendedTrack>(RecommendationLimit + 1);
                int compatible = 0, rejected = 0, failed = 0;
                var reasons = new Dictionary<IntelligentAutoMixStartReason, int>();
                foreach (var file in scan)
                {
                    t.ThrowIfCancellationRequested();
                    MixRecommendationAssessment match;
                    try { match = await _library.AssessRecommendationAsync(current, file, crossfade, tempo, t).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        failed++;
                        _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.assess-failed", operation,
                            DiagnosticTrackKey(file), detail: ex.GetType().Name, severity: DiagnosticSeverity.Warning);
                        continue;
                    }
                    if (_diagnostics.IsEnabled(DiagnosticCategory.Audio, DiagnosticLevel.Extended))
                        _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.assessed", operation, DiagnosticTrackKey(file),
                            match.IsEligible ? match.Score : null, match.IsEligible ? match.IncomingBpm : null,
                            detail: match.Reason.ToString(), level: DiagnosticLevel.Extended,
                            metrics: match.IsEligible ? RecommendationMetrics(match) : null);
                    if (!match.IsEligible)
                    {
                        rejected++;
                        reasons[match.Reason] = reasons.GetValueOrDefault(match.Reason) + 1;
                        continue;
                    }
                    compatible++;
                    best.Add(new(file, match, recent.Contains(file)));
                    best.Sort((a, b) =>
                    {
                        int freshness = a.Recent.CompareTo(b.Recent);
                        if (freshness != 0) return freshness;
                        int score = b.Match.Score.CompareTo(a.Match.Score);
                        return score != 0 ? score : StringComparer.Ordinal.Compare(a.File.Name, b.File.Name);
                    });
                    if (best.Count > RecommendationLimit) best.RemoveAt(best.Count - 1);
                }
                return (Items: best.ToArray(), Compatible: compatible, Rejected: rejected, Failed: failed, Reasons: reasons);
            }, token);
            if (!IsRecommendationRequest(current, request)) return;

            var previous = _selectedByUser && _selected is { } selected && result.Items.Any(item => ReferenceEquals(item.File, selected))
                ? selected : null;
            SetRecommended(result.Items, result.Items.Length == 0
                ? "Нет подходящих проанализированных треков" : "");
            _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.search-complete", operation, DiagnosticTrackKey(active),
                result.Items.Length, result.Compatible, metrics: new()
                {
                    ["libraryCandidates"] = all.Length, ["scanned"] = scan.Length,
                    ["compatible"] = result.Compatible, ["rejected"] = result.Rejected, ["failed"] = result.Failed
                });
            foreach (var (reason, count) in result.Reasons)
                _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.rejection-count", operation,
                    DiagnosticTrackKey(active), count, detail: reason.ToString());
            for (int i = 0; i < _recommended.Length; i++)
            {
                var item = _recommended[i];
                var metrics = RecommendationMetrics(item.Match);
                metrics["rank"] = i + 1;
                _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.ranked", operation, DiagnosticTrackKey(item.File),
                    item.Match.Score, item.Match.IncomingBpm, metrics: metrics);
            }

            // Default to the highest-ranked candidate, but preserve an explicit
            // user choice that survived a target/rhythm refresh.
            if (previous is null && _selected is not null && !TrySetSelection(null)) return;
            UpdateQueue();
            if (_recommended.Length > 0)
                await SelectRecommendedTrackAsync(previous ?? _recommended[0].File, previous is not null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.search-cancelled", operation);
        }
        catch (Exception ex)
        {
            if (IsRecommendationRequest(current, request))
            {
                SetRecommended([], "Не удалось подобрать треки");
                RecordDiagnosticFailure("recommendation.search", ex);
                UpdateQueue();
            }
        }
        finally
        {
            if (ReferenceEquals(_recommendationRequest, request)) _recommendationRequest = null;
            request.Dispose();
        }
    }

    private static Dictionary<string, double> RecommendationMetrics(MixRecommendationAssessment match) => new()
    {
        ["score"] = match.Score, ["outgoingBpm"] = match.OutgoingBpm, ["incomingBpm"] = match.IncomingBpm,
        ["incomingRate"] = match.IncomingRate, ["incomingStartFrame"] = match.IncomingStartFrame,
        ["outgoingStartFrame"] = match.OutgoingStartFrame, ["matchedBeats"] = match.MatchedBeats,
        ["outgoingStride"] = match.OutgoingStride, ["incomingStride"] = match.IncomingStride
    };

    private async Task SelectRecommendedTrackAsync(TrackFile file, bool byUser = true)
    {
        var current = _shownCurrent;
        Guid operation = _recommendationOperation;
        while (!_closed && _recommendations && current is not null && ReferenceEquals(current, _shownCurrent) &&
            !_playback.Snapshot.IsMixing && _recommendationFiles.Contains(file))
        {
            if (!TrySetSelection(file, byUser)) return;
            _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.selected", operation, DiagnosticTrackKey(file),
                detail: byUser ? "manual" : "automatic");
            UpdateQueue();
            if (await ArmAsync(file) || _closed || !_recommendations || !ReferenceEquals(current, _shownCurrent) ||
                !ReferenceEquals(_selected, file) || _playback.Snapshot.IsMixing) return;
            // Do not repeatedly choose a failed original. The remaining
            // admitted candidates are still independently prepared.
            _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.prepare-failed", operation,
                DiagnosticTrackKey(file), severity: DiagnosticSeverity.Warning);
            SetRecommended(_recommended.Where(item => !ReferenceEquals(item.File, file)).ToArray(),
                "Не удалось подготовить подходящие треки");
            if (!TrySetSelection(null)) return;
            UpdateQueue();
            if (_recommended.Length == 0) return;
            file = _recommended[0].File;
            byUser = false;
        }
    }

    private QueueTrackItem ReadRecommendationItem(TrackFile file)
    {
        var item = ReadQueueItem(file);
        var candidate = _recommended.FirstOrDefault(entry => ReferenceEquals(entry.File, file));
        if (candidate is null) return item;
        string preparation = _library.RecommendationPreparationState(file);
        string state = preparation == "failed" ? "Ошибка загрузки" :
            ReferenceEquals(_selected, file) ? item.IsLoaded ? "Выбран" : "Выбран · загрузка" :
            item.IsLoaded ? "Готов" : "Подготовка";
        return item with
        {
            IsRecommendedSelection = ReferenceEquals(_selected, file),
            RecommendationInfo = $"{state} · {candidate.Match.IncomingBpm:0} BPM · {candidate.Match.IncomingRate:P0}"
        };
    }

    private void RecordRecommendationPreparation()
    {
        if (!_recommendations) return;
        foreach (var file in _recommendationFiles)
        {
            string state = _library.RecommendationPreparationState(file);
            if (_recommendationPreparation.GetValueOrDefault(file) == state) continue;
            _recommendationPreparation[file] = state;
            _diagnostics.Record(DiagnosticCategory.Audio, "recommendation.preparation", _recommendationOperation,
                DiagnosticTrackKey(file), detail: state);
        }
    }
}

