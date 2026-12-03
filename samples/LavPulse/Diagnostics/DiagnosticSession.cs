using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Laveyana.LavPulse.Diagnostics;

[Flags]
internal enum DiagnosticCategory
{
    None = 0, Interface = 1, Analysis = 2, Audio = 4, System = 8, Error = 16, Catalog = 32,
    All = Interface | Analysis | Audio | System | Error | Catalog
}

internal enum DiagnosticLevel { Off, Basic, Extended, Research }

internal sealed record DiagnosticOptions(DiagnosticLevel Level = DiagnosticLevel.Basic,
    DiagnosticCategory Categories = DiagnosticCategory.All, int MaxMiB = 16, int RetentionDays = 7)
{
    internal DiagnosticOptions Validated => this with
    {
        MaxMiB = Math.Clamp(MaxMiB, 1, 128),
        RetentionDays = Math.Clamp(RetentionDays, 1, 90),
        Categories = Categories & DiagnosticCategory.All
    };
}

internal readonly record struct DiagnosticEvent(Guid Session, long ElapsedTicks, long ClockFrequency, DateTimeOffset Utc,
    DiagnosticCategory Category, string Event, string AppVersion, Guid? Operation, string? Track,
    double? Value, double? Secondary, string? Detail);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DiagnosticEvent))]
internal sealed partial class DiagnosticJson : JsonSerializerContext;

/// <summary>Collects bounded application events and persists them in rotating local segments.</summary>
internal sealed partial class DiagnosticSession : IAsyncDisposable
{
    internal static readonly DiagnosticCategory[] Categories =
    [
        DiagnosticCategory.Interface, DiagnosticCategory.Analysis, DiagnosticCategory.Audio,
        DiagnosticCategory.System, DiagnosticCategory.Error, DiagnosticCategory.Catalog
    ];

    private const int SegmentBytes = 128 * 1024;
    private const int BatchCapacity = 256;
    private static readonly byte[] Newline = [(byte)'\n'];
    private readonly string _directory, _appVersion, _filePrefix;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Channel<DiagnosticEvent> _regular, _critical;
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly SemaphoreSlim _storage = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<DiagnosticCategory, Segment> _segments = [];
    private readonly Dictionary<DiagnosticCategory, long> _clearTimes = [];
    private readonly Task _writer;
    private DiagnosticOptions _options;
    private int _wakePending, _disposed, _nextSegment;
    private long _lost, _lastStorageTrim, _knownBytes;

    public Guid Id { get; } = Guid.NewGuid();
    public DateTimeOffset StartedUtc { get; } = DateTimeOffset.UtcNow;
    public DiagnosticOptions Options => Volatile.Read(ref _options);
    public long DroppedRecords => Interlocked.Read(ref _lost);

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

    private Channel<DiagnosticEvent> CreateChannel(int capacity) =>
        Channel.CreateBounded<DiagnosticEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, AllowSynchronousContinuations = false
        }, _ => Interlocked.Increment(ref _lost));

    public void Configure(DiagnosticOptions options)
    {
        var previous = Interlocked.Exchange(ref _options, options.Validated);
        if (previous.Level == DiagnosticLevel.Off && options.Level != DiagnosticLevel.Off) RecordSessionStart();
    }

    private void RecordSessionStart()
    {
        if (IsEnabled(DiagnosticCategory.System))
            Record(DiagnosticCategory.System, "session.start",
                detail: $"{RuntimeInformation.OSDescription} | {RuntimeInformation.ProcessArchitecture} | {RuntimeInformation.FrameworkDescription}");
    }

    public bool IsEnabled(DiagnosticCategory category, DiagnosticLevel level = DiagnosticLevel.Basic)
    {
        var options = Volatile.Read(ref _options);
        return options.Level >= level && (options.Categories & category) != 0;
    }

    // Only application-owned event names, safe identifiers and allowlisted details belong here.
    public void Record(DiagnosticCategory category, string eventName, Guid? operation = null, string? track = null,
        double? value = null, double? secondary = null, string? detail = null, DiagnosticLevel level = DiagnosticLevel.Basic)
    {
        if (!IsEnabled(category, level) || Volatile.Read(ref _disposed) != 0) return;
        var item = new DiagnosticEvent(Id, Stopwatch.GetTimestamp() - _started, Stopwatch.Frequency, DateTimeOffset.UtcNow,
            category, eventName, _appVersion, operation, track, Finite(value), Finite(secondary), detail);
        var channel = category == DiagnosticCategory.Error ? _critical : _regular;
        if (channel.Writer.TryWrite(item) && Interlocked.Exchange(ref _wakePending, 1) == 0) _signal.Release();
    }

    private static double? Finite(double? value) => value is double number && double.IsFinite(number) ? number : null;

    private async Task WriteLoopAsync()
    {
        var batch = new List<DiagnosticEvent>(BatchCapacity);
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

    private async Task DrainAsync(List<DiagnosticEvent> batch)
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

    private async Task WriteBatchAsync(List<DiagnosticEvent> batch)
    {
        await _storage.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Options.Level == DiagnosticLevel.Off) return;
            Directory.CreateDirectory(_directory);
            foreach (var group in batch.GroupBy(item => item.Category))
            {
                if (!IsEnabled(group.Key)) continue;
                FileStream? stream = null;
                long lastClear = _clearTimes.GetValueOrDefault(group.Key, long.MinValue);
                try
                {
                    foreach (var entry in group)
                    {
                        if (entry.ElapsedTicks <= lastClear || !IsEnabled(group.Key)) continue;
                        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry, DiagnosticJson.Default.DiagnosticEvent);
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
        if (IsEnabled(DiagnosticCategory.System))
            _regular.Writer.TryWrite(new DiagnosticEvent(Id, Stopwatch.GetTimestamp() - _started, Stopwatch.Frequency,
                DateTimeOffset.UtcNow, DiagnosticCategory.System, "session.end", _appVersion, null, null, null, null, null));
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
}
