using Laveyana.Audio.Playback;
using System.Text.Json;

namespace Laveyana.LavPulse.Tracks;

/// <summary>
/// Persists comments independently of the movable MP3/PCM library. Does not upload data.
/// One atomic JSON replacement protects annotations if the app is terminated while saving.
/// </summary>
internal sealed class TrackReportStore(string filePath)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<TrackIssueReport>? _items;

    public async Task<TrackIssueReport[]> ReadAllAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            return _items!.Select(x => x with
            {
                Marks = [.. x.Marks],
                BeatTaps = [.. (x.BeatTaps ?? [])],
                Feedback = [.. (x.Feedback ?? [])],
                FeedbackSnapshots = [.. (x.FeedbackSnapshots ?? [])]
            }).ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>Entering manual BPM annotation enrolls the track immediately, even before a mark is saved.</summary>
    public async Task<bool> RegisterAsync(string id, string fileName, string title, string? artist,
        string analysis, CancellationToken token)
    {
        ValidateId(id);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            int index = _items!.FindIndex(report => report.Id == id);
            var previous = new List<TrackIssueReport>(_items);
            if (index >= 0)
            {
                // Existing user annotations remain intact when manual editing resumes.
                var current = _items[index];
                _items[index] = current with
                {
                    FileName = fileName, Title = title, Artist = artist, Analysis = analysis
                };
            }
            else _items.Add(new(id, fileName, title, artist, analysis, []));

            try { await PersistAsync(token).ConfigureAwait(false); }
            catch { _items = previous; throw; }
            return index < 0;
        }
        finally { _gate.Release(); }
    }

    public async Task AddAsync(string id, string fileName, string title, string? artist,
        string analysis, TrackIssueMark mark, CancellationToken token)
    {
        ValidateId(id);
        if (mark.StartFrame < 0 || mark.EndFrame < mark.StartFrame ||
            (mark.Kind == TrackReportMarkKind.Problem && string.IsNullOrWhiteSpace(mark.Comment)) ||
            mark.Comment.Length > 3000 || mark.TimingToleranceMilliseconds is < 0 or > 1500 ||
            mark.PossibleMissingBeats is < 0 or > 3 ||
            (mark.SuggestedBpm is double bpm && (!double.IsFinite(bpm) || bpm is < 40 or > 300)))
            throw new ArgumentException("Некорректный диапазон или комментарий.", nameof(mark));

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            var existing = _items!.FindIndex(x => x.Id == id);
            var previous = new List<TrackIssueReport>(_items);
            if (existing >= 0)
            {
                var item = _items[existing];
                _items[existing] = item with
                {
                    FileName = fileName, Title = title, Artist = artist, Analysis = analysis,
                    Marks = [.. item.Marks, mark]
                };
            }
            else _items.Add(new(id, fileName, title, artist, analysis, [mark]));
            try { await PersistAsync(token).ConfigureAwait(false); }
            catch { _items = previous; throw; }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Stores a bass tap and auto-enrolls its track in a single atomic operation.</summary>
    public async Task<int> AppendBeatTapAsync(string id, string fileName, string title, string? artist,
        string analysis, ManualBeatTap tap, CancellationToken token, Laveyana.Audio.Playback.TrackWaveform? waveform = null)
    {
        ValidateId(id);
        if (tap.Frame < 0 || tap.TimingToleranceMilliseconds is < 0 or > 1500 ||
            tap.VisualDelayMilliseconds is < 0 or > 1500)
            throw new ArgumentOutOfRangeException(nameof(tap));

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            var before = new List<TrackIssueReport>(_items!);
            int index = _items!.FindIndex(item => item.Id == id);
            TrackIssueReport item = index < 0
                ? new TrackIssueReport(id, fileName, title, artist, analysis, [])
                : _items[index];
            var taps = item.BeatTaps is { } current ? new List<ManualBeatTap>(current) : [];
            if (taps.Count >= 20_000)
                throw new InvalidOperationException("Достигнут лимит ручных ударов для одного трека.");
            taps.Add(tap);
            item = item with
            {
                FileName = fileName, Title = title, Artist = artist,
                Analysis = index < 0 ? analysis : item.Analysis,
                BeatTaps = taps,
                EffectiveBeatTaps = ManualTapPasses.Effective(taps),
                // The old proposal was derived from a different tap history.
                // Keep all user evidence, but do not publish stale derived data
                // if the current waveform is unavailable for recomputation.
                AdaptiveGrid = waveform is null ? null : AdaptiveGridAnalyzer.Analyze(waveform, taps)
            };
            if (index < 0) _items.Add(item);
            else _items[index] = item;
            try { await PersistAsync(token).ConfigureAwait(false); }
            catch { _items = before; throw; }
            return taps.Count;
        }
        finally { _gate.Release(); }
    }

    public async Task AddFeedbackAsync(string id, string fileName, string title, string? artist,
        TrackAnalysisFeedback feedback, AnalysisFeedbackSnapshot snapshot, CancellationToken token)
    {
        ValidateId(id);
        if (!AnalysisFeedbackReasons.IsValid(feedback.Positive, feedback.Reason, feedback.Detail) ||
            feedback.Frame < 0 || feedback.Frame > snapshot.TotalFrames ||
            feedback.AdaptiveGrid != snapshot.Adaptive || feedback.SnapshotId != snapshot.Id)
            throw new ArgumentException("Некорректная оценка анализа.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            int index = _items!.FindIndex(r => r.Id == id);
            var previous = new List<TrackIssueReport>(_items);
            var item = index < 0 ? new TrackIssueReport(id, fileName, title, artist, snapshot.Analysis, []) : _items[index];
            var history = item.Feedback ?? [];
            var snapshots = item.FeedbackSnapshots ?? [];
            if (history.Length >= 20000) throw new InvalidOperationException("Достигнут лимит оценок для трека.");
            if (!snapshots.Any(x => x.Id == snapshot.Id)) snapshots = [.. snapshots, snapshot];
            item = item with { FileName = fileName, Title = title, Artist = artist,
                Feedback = [.. history, feedback], FeedbackSnapshots = snapshots };
            if (index < 0) _items.Add(item); else _items[index] = item;
            try { await PersistAsync(token).ConfigureAwait(false); }
            catch { _items = previous; throw; }
        }
        finally { _gate.Release(); }
    }

    public async Task<TrackIssueReport?> ReadTrackAsync(string id, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            return _items!.FirstOrDefault(x => x.Id == id);
        }
        finally { _gate.Release(); }
    }

    public async Task SetAdaptiveGridEnabledAsync(string id, bool enabled, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            int index = _items!.FindIndex(x => x.Id == id);
            if (index < 0) return;
            var previous = _items[index];
            _items[index] = previous with { UseAdaptiveGrid = enabled };
            try { await PersistAsync(token).ConfigureAwait(false); }
            catch { _items[index] = previous; throw; }
        }
        finally { _gate.Release(); }
    }

    public async Task ClearAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            var prior = _items;
            _items = [];
            try { await PersistAsync(token).ConfigureAwait(false); }
            catch { _items = prior; throw; }
        }
        finally { _gate.Release(); }
    }

    private static void ValidateId(string id)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigitUpper))
            throw new ArgumentException("Неверный идентификатор импортированного трека.", nameof(id));
    }

    private async Task EnsureLoadedAsync(CancellationToken token)
    {
        if (_items is not null) return;
        if (!File.Exists(filePath))
        {
            _items = [];
            return;
        }
        await using var source = File.OpenRead(filePath);
        _items = await JsonSerializer.DeserializeAsync(source,
            TrackReportJson.Default.ListTrackIssueReport, token).ConfigureAwait(false) ?? [];
    }

    private async Task PersistAsync(CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 16 * 1024, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(output, _items,
                    TrackReportJson.Default.ListTrackIssueReport, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            File.Move(temporary, filePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
