using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace Laveyana.LavPulse.Diagnostics;

/// <summary>Collects bounded application events and persists them in rotating local segments.</summary>
internal sealed partial class DiagnosticSession : IAsyncDisposable
{
    internal static readonly DiagnosticCategory[] Categories =
    [
        DiagnosticCategory.Interface, DiagnosticCategory.Analysis, DiagnosticCategory.Audio,
        DiagnosticCategory.System, DiagnosticCategory.Error, DiagnosticCategory.Catalog
    ];

    private const int SegmentBytes = 128 * 1024;
    private const int MaxRecordBytes = 8 * 1024;
    private const int BatchCapacity = 256;
    private static readonly byte[] Newline = [(byte)'\n'];
    private readonly string _directory, _appVersion, _filePrefix;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Channel<QueuedEvent> _regular, _critical;
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly SemaphoreSlim _storage = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<DiagnosticCategory, Segment> _segments = [];
    private readonly Dictionary<DiagnosticCategory, long> _clearTimes = [];
    private readonly Task _writer;
    private readonly object _captureGate = new();
    private CaptureState? _capture;
    private DiagnosticOptions _options;
    private int _wakePending, _disposed, _nextSegment, _fatalWritten;
    private bool _recordedStart;
    private long _lost, _lastStorageTrim, _knownBytes;

    public Guid Id { get; } = Guid.NewGuid();
    public DateTimeOffset StartedUtc { get; } = DateTimeOffset.UtcNow;
    public DiagnosticOptions Options => Volatile.Read(ref _options);
    public long DroppedRecords => Interlocked.Read(ref _lost);
    public Guid? ActiveCaptureId => Volatile.Read(ref _capture)?.Id;

    public DiagnosticSession(string directory, string appVersion, DiagnosticOptions options, int capacity = 2048)
    {
        _directory = directory;
        _appVersion = appVersion;
        _options = options.Validated;
        _filePrefix = StartedUtc.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + "_" + Id.ToString("N");
        _regular = CreateChannel(capacity);
        _critical = CreateChannel(128);
        _writer = Task.Run(WriteLoopAsync);
        RecordSessionStart();
    }

    private Channel<QueuedEvent> CreateChannel(int capacity) =>
        Channel.CreateBounded<QueuedEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, AllowSynchronousContinuations = false
        }, _ => Interlocked.Increment(ref _lost));

    public void Configure(DiagnosticOptions options)
    {
        lock (_captureGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var previous = Interlocked.Exchange(ref _options, options.Validated);
            if (previous.Level == DiagnosticLevel.Off && options.Level != DiagnosticLevel.Off) RecordSessionStart();
            if (options.Level == DiagnosticLevel.Off)
            {
                if (_capture is { } capture) EndCapture(capture, "disabled");
                if (_recordedStart) RecordLifecycle("session.end");
                _recordedStart = false;
            }
        }
    }

    private void RecordSessionStart()
    {
        if (Options.Level == DiagnosticLevel.Off) return;
        _recordedStart = true;
        RecordLifecycle("session.start");
    }

    public bool IsEnabled(DiagnosticCategory category, DiagnosticLevel level = DiagnosticLevel.Basic)
    {
        var options = Volatile.Read(ref _options);
        return options.Level >= level && (options.Categories & category) != 0;
    }

    // Only application-owned event names, safe identifiers and allowlisted details belong here.
    public void Record(DiagnosticCategory category, string eventName, Guid? operation = null, string? track = null,
        double? value = null, double? secondary = null, string? detail = null, DiagnosticLevel level = DiagnosticLevel.Basic,
        DiagnosticSeverity severity = DiagnosticSeverity.Information, string? deck = null, Dictionary<string, double>? metrics = null,
        DiagnosticFailureSource? failureSource = null)
    {
        if (!IsEnabled(category, level) || Volatile.Read(ref _disposed) != 0) return;
        // Honor the caller's event level; only RecordFailure has its own
        // fixed Basic/Minimal threshold. Keep severity and source orthogonal.
        var source = severity == DiagnosticSeverity.Critical ? DiagnosticFailureSource.Crash :
            failureSource ?? DiagnosticFailureSource.Application;
        if (category == DiagnosticCategory.Error && (Options.FailureSources & source) == 0) return;
        var capture = Volatile.Read(ref _capture);
        var item = CreateEvent(category, eventName, operation, track, value, secondary,
            detail is null ? null : DiagnosticText.Limit(detail, 512), severity) with
        {
            Capture = capture?.Id, Deck = deck, Metrics = metrics,
            FailureSource = category == DiagnosticCategory.Error ? source : null
        };
        Enqueue(item, capture);
    }

    private static double? Finite(double? value) => value is double number && double.IsFinite(number) ? number : null;

    private DiagnosticEvent CreateEvent(DiagnosticCategory category, string name, Guid? operation = null,
        string? track = null, double? value = null, double? secondary = null, string? detail = null,
        DiagnosticSeverity severity = DiagnosticSeverity.Information) =>
        new(Id, Stopwatch.GetTimestamp() - _started, Stopwatch.Frequency, DateTimeOffset.UtcNow,
            category, name, _appVersion, operation, track, Finite(value), Finite(secondary), detail, severity);

    private void Enqueue(DiagnosticEvent item, CaptureState? capture = null, bool lifecycle = false)
    {
        var channel = lifecycle || item.Category == DiagnosticCategory.Error || item.Severity == DiagnosticSeverity.Anomaly
            ? _critical : _regular;
        if (channel.Writer.TryWrite(new(item, capture, lifecycle)) && Interlocked.Exchange(ref _wakePending, 1) == 0)
            _signal.Release();
    }

    public bool IsFailureEnabled(DiagnosticFailureSource source, bool fatal = false)
    {
        var options = Volatile.Read(ref _options);
        return options.Level >= (fatal ? DiagnosticLevel.Minimal : DiagnosticLevel.Basic) &&
            (options.Categories & DiagnosticCategory.Error) != 0 &&
            (options.FailureSources & source) != 0;
    }

    public void RecordFailure(string name, Exception? failure, Guid? operation = null, string? track = null,
        bool fatal = false, DiagnosticFailureSource source = DiagnosticFailureSource.Application)
    {
        if (fatal) source = DiagnosticFailureSource.Crash;
        if (!IsFailureEnabled(source, fatal) || Volatile.Read(ref _disposed) != 0) return;
        try
        {
            var capture = Volatile.Read(ref _capture);
            var item = CreateEvent(DiagnosticCategory.Error, name, operation, track, failure?.HResult,
                detail: failure?.GetType().FullName, severity: fatal ? DiagnosticSeverity.Critical : DiagnosticSeverity.Error)
                with { Capture = capture?.Id, Failure = failure is null ? null : DiagnosticException.Read(failure), FailureSource = source };
            if (!fatal)
            {
                Enqueue(item, capture);
                return;
            }
            if (Interlocked.Exchange(ref _fatalWritten, 1) != 0) return;
            // A terminating runtime may not give the worker another turn. Use a single bounded segment.
            Directory.CreateDirectory(_directory);
            using var stream = new FileStream(Path.Combine(_directory, _filePrefix + "_fatal_Error.jsonl"),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            stream.Write(SerializeEvent(item));
            stream.Write(Newline);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _lost);
            Debug.WriteLine(ex.GetType().Name);
        }
    }

    public Guid? StartCapture(TimeSpan duration, int maxMiB)
    {
        lock (_captureGate)
        {
            if (Options.Level == DiagnosticLevel.Off || Volatile.Read(ref _disposed) != 0) return null;
            if (_capture is { } active) return active.Id;
            var lifetime = TimeSpan.FromSeconds(Math.Clamp(duration.TotalSeconds, 1, 7200));
            var capture = new CaptureState((long)Math.Clamp(maxMiB, 1, Options.MaxMiB) * 1048576);
            RecordLifecycle("capture.start", capture.Id, value: lifetime.TotalSeconds, secondary: capture.MaxBytes);
            Volatile.Write(ref _capture, capture);
            capture.Timer = new Timer(_ => EndCapture(capture, "duration-limit"), null, lifetime, Timeout.InfiniteTimeSpan);
            return capture.Id;
        }
    }

    public Guid? StopCapture()
    {
        lock (_captureGate)
        {
            if (_capture is not { } capture) return null;
            EndCapture(capture, "user");
            return capture.Id;
        }
    }

    public bool MarkCapture(bool problem, string? note)
    {
        lock (_captureGate)
        {
            if (_capture is not { } capture || Options.Level == DiagnosticLevel.Off ||
                Volatile.Read(ref _disposed) != 0) return false;
            var item = CreateEvent(DiagnosticCategory.System, problem ? "capture.problem" : "capture.marker",
                detail: string.IsNullOrWhiteSpace(note) ? null : DiagnosticText.Note(note),
                severity: problem ? DiagnosticSeverity.Warning : DiagnosticSeverity.Information) with { Capture = capture.Id };
            Enqueue(item, capture, lifecycle: true);
            return true;
        }
    }

    private void EndCapture(CaptureState capture, string reason)
    {
        lock (_captureGate)
        {
            if (!ReferenceEquals(_capture, capture)) return;
            Volatile.Write(ref _capture, null);
            capture.Timer?.Dispose();
            RecordLifecycle("capture.end", capture.Id, reason);
        }
    }

    private void RecordLifecycle(string name, Guid? capture = null, string? detail = null, double? value = null, double? secondary = null) =>
        Enqueue(CreateEvent(DiagnosticCategory.System, name, detail: detail, value: value, secondary: secondary) with
        { Capture = capture }, lifecycle: true);

    private static byte[] SerializeEvent(DiagnosticEvent entry)
    {
        if (entry.Metrics is { } metrics && metrics.Any(pair => !double.IsFinite(pair.Value)))
            entry = entry with { Metrics = metrics.Where(pair => double.IsFinite(pair.Value)).ToDictionary() };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry, DiagnosticJson.Default.DiagnosticEvent);
        if (bytes.Length <= MaxRecordBytes) return bytes;
        return JsonSerializer.SerializeToUtf8Bytes(entry with { Failure = null, Metrics = null, Detail = null },
            DiagnosticJson.Default.DiagnosticEvent);
    }

    private async Task WriteLoopAsync()
    {
        var batch = new List<QueuedEvent>(BatchCapacity);
        try
        {
            while (true)
            {
                await _signal.WaitAsync(_stop.Token).ConfigureAwait(false);
                Interlocked.Exchange(ref _wakePending, 0);
                if (!_critical.Reader.TryPeek(out _)) await Task.Delay(150, _stop.Token).ConfigureAwait(false);
                await DrainAsync(batch).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            await DrainAsync(batch).ConfigureAwait(false);
        }
    }

    private async Task DrainAsync(List<QueuedEvent> batch)
    {
        while (true)
        {
            batch.Clear();
            while (batch.Count < BatchCapacity && (_critical.Reader.TryRead(out var entry) || _regular.Reader.TryRead(out entry)))
                batch.Add(entry);
            if (batch.Count == 0) return;
            try { await WriteBatchAsync(batch).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.Add(ref _lost, batch.Count);
                Debug.WriteLine(ex);
            }
        }
    }

    private async Task WriteBatchAsync(List<QueuedEvent> batch)
    {
        await _storage.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Options.Level == DiagnosticLevel.Off && !batch.Exists(item => item.Lifecycle)) return;
            Directory.CreateDirectory(_directory);
            foreach (var group in batch.GroupBy(item => item.Event.Category))
            {
                FileStream? stream = null;
                long lastClear = _clearTimes.GetValueOrDefault(group.Key, long.MinValue);
                try
                {
                    foreach (var queued in group)
                    {
                        var entry = queued.Event;
                        if (entry.ElapsedTicks <= lastClear || !queued.Lifecycle && !IsEnabled(group.Key, DiagnosticLevel.Minimal)) continue;
                        byte[] bytes = SerializeEvent(entry);
                        if (queued.Capture is { } capture)
                        {
                            // Reserve space for start, end and the one durable fatal record.
                            if (capture.WrittenBytes + bytes.Length + Newline.Length <= capture.MaxBytes - 3 * MaxRecordBytes)
                                capture.WrittenBytes += bytes.Length + Newline.Length;
                            else
                            {
                                bytes = SerializeEvent(entry with { Capture = null, Detail = entry.Event.StartsWith("capture.", StringComparison.Ordinal)
                                    ? null : entry.Detail });
                                EndCapture(capture, "size-limit");
                            }
                        }
                        if (!_segments.TryGetValue(entry.Category, out var segment) ||
                            segment.Bytes + bytes.Length + Newline.Length > SegmentBytes)
                        {
                            if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
                            stream = null;
                            string name = $"{_filePrefix}_{_nextSegment++:D8}_{entry.Category}.jsonl";
                            _segments[entry.Category] = segment = new Segment(Path.Combine(_directory, name));
                        }
                        stream ??= new FileStream(segment.Path, FileMode.Append, FileAccess.Write, FileShare.Read,
                            16 * 1024, FileOptions.Asynchronous);
                        await stream.WriteAsync(bytes).ConfigureAwait(false);
                        await stream.WriteAsync(Newline).ConfigureAwait(false);
                        segment.Bytes += bytes.Length + Newline.Length;
                        _knownBytes += bytes.Length + Newline.Length;
                    }
                }
                finally
                {
                    if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
                }
            }
            if (_lastStorageTrim == 0 || _knownBytes > Options.MaxMiB * 1048576L ||
                Stopwatch.GetElapsedTime(_lastStorageTrim) >= TimeSpan.FromMinutes(1)) TrimStorage();
        }
        finally { _storage.Release(); }
    }

    private void TrimStorage()
    {
        var options = Options;
        long remaining = options.MaxMiB * 1048576L;
        var cutoff = DateTime.UtcNow.AddDays(-options.RetentionDays);
        foreach (var file in LogFiles())
        {
            long length = file.Length;
            if (file.LastWriteTimeUtc >= cutoff && length <= remaining) remaining -= length;
            else DeleteLog(file);
        }
        _knownBytes = options.MaxMiB * 1048576L - remaining;
        _lastStorageTrim = Stopwatch.GetTimestamp();
    }

    private FileInfo[] LogFiles() => Directory.Exists(_directory)
        ? new DirectoryInfo(_directory).EnumerateFiles("*.jsonl").OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal).ToArray()
        : [];

    private void DeleteLog(FileInfo file)
    {
        file.Delete();
        foreach (var category in Categories)
            if (_segments.TryGetValue(category, out var segment) && segment.Path == file.FullName) _segments.Remove(category);
    }

    public async Task ApplyStorageLimitsAsync(CancellationToken token)
    {
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try { TrimStorage(); }
        finally { _storage.Release(); }
    }

    public async Task ClearAsync(DiagnosticCategory categories, CancellationToken token)
    {
        await _storage.WaitAsync(token).ConfigureAwait(false);
        try
        {
            long now = Stopwatch.GetTimestamp() - _started;
            foreach (var category in Categories)
                if ((categories & category) != 0) _clearTimes[category] = now;
            foreach (var file in LogFiles())
            {
                token.ThrowIfCancellationRequested();
                if (SelectedFile(file, categories)) DeleteLog(file);
            }
            _lastStorageTrim = 0;
        }
        finally { _storage.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0) return;
        lock (_captureGate)
        {
            if (_capture is { } capture) EndCapture(capture, "shutdown");
            if (_recordedStart) RecordLifecycle("session.end");
        }
        _regular.Writer.TryComplete();
        _critical.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        await _writer.ConfigureAwait(false);
        _stop.Dispose();
    }

    private sealed class Segment(string path)
    {
        public string Path { get; } = path;
        public long Bytes { get; set; }
    }

    private readonly record struct QueuedEvent(DiagnosticEvent Event, CaptureState? Capture, bool Lifecycle);

    private sealed class CaptureState(long maxBytes)
    {
        internal Guid Id { get; } = Guid.NewGuid();
        internal long MaxBytes { get; } = maxBytes;
        internal long WrittenBytes { get; set; }
        internal Timer? Timer { get; set; }
    }
}
