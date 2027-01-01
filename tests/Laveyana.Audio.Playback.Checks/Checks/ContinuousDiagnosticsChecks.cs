using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Laveyana.LavPulse.Diagnostics;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static async Task CheckContinuousDiagnosticsAsync(string directory)
    {
        string logs = Path.Combine(directory, "continuous-diagnostics");
        var session = new DiagnosticSession(logs, "test-version", new(DiagnosticLevel.Off), capacity: 4);
        session.Record(DiagnosticCategory.Error, "disabled");
        Require(!Directory.Exists(logs), "Disabled diagnostics created storage.");
        Require(DiagnosticOptions.MigrateLevel(0) == DiagnosticLevel.Off &&
            DiagnosticOptions.MigrateLevel(1) == DiagnosticLevel.Basic &&
            DiagnosticOptions.MigrateLevel(2) == DiagnosticLevel.Extended &&
            DiagnosticOptions.MigrateLevel(3) == DiagnosticLevel.Research,
            "Old level selections must retain their meanings.");
        session.Configure(new(DiagnosticLevel.Basic, DiagnosticCategory.All, 1, 1));

        for (int i = 0; i < 10_000; i++) session.Record(DiagnosticCategory.Interface, "burst", value: i);
        var operation = Guid.NewGuid();
        string track = new('a', 64);
        var capture = session.StartCapture(TimeSpan.FromMinutes(1), 1);
        Require(capture.HasValue, "An enabled journal could not start a capture.");
        Require(session.MarkCapture(true, "failed at C:\\Users\\private\\music.mp3 token=keep-this-out"),
            "Marking an active capture failed.");
        session.RecordFailure("terminal", DiagnosticTestException(), operation, track);
        session.Record(DiagnosticCategory.Error, "research-only", level: DiagnosticLevel.Research);
        Require(session.StopCapture() == capture, "Stopping did not return the correct capture id.");
        await session.DisposeAsync();
        Require(session.DroppedRecords > 0, "A saturated diagnostic queue must report loss.");

        var log = Directory.GetFiles(logs, "*_Error.jsonl").Single();
        await File.AppendAllTextAsync(log, "{\"partial\":");
        string expired = Path.Combine(logs, "expired_Interface.jsonl");
        File.WriteAllBytes(expired, new byte[131072]);
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-3));
        await session.ApplyStorageLimitsAsync(default);
        Require(!File.Exists(expired), "Retention failed to delete an expired diagnostic segment.");

        var selection = new DiagnosticSelection(DiagnosticCategory.Error, Session: session.Id, Operation: operation,
            Capture: capture, Tracks: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { track.ToUpperInvariant() });
        var summary = await session.InspectAsync(selection, default);
        Require(summary.Events == 1 && summary.Recent[0].Event == "terminal" &&
            summary.Recent[0].Failure is [var outer, var inner] && outer.Methods.Length > 0 &&
            inner.Type == typeof(IOException).FullName, "Critical context or truncated-record recovery failed.");
        Require(DiagnosticText.IsTrackId(track) && !DiagnosticText.IsTrackId("private-file.wav"), "Track key validation failed.");
        var captures = await session.ListSessionsAsync(default);
        Require(captures.Any(item => item.Capture == capture && item.Ended), "The capture termination marker was lost.");

        string archive = Path.Combine(directory, "continuous-diagnostics.zip");
        string second = Path.Combine(directory, "continuous-diagnostics-with-id.zip");
        await Task.WhenAll(session.ExportAsync(archive, selection, default),
            session.ExportAsync(second, selection with { IncludeTrackIds = true }, default));
        VerifyDiagnosticArchive(archive, expectedTrack: null);
        VerifyDiagnosticArchive(second, expectedTrack: track);

        string comments = Path.Combine(directory, "continuous-diagnostics-with-note.zip");
        await session.ExportAsync(comments, new(DiagnosticCategory.System, Capture: capture, IncludeComments: true), default);
        using (var zip = ZipFile.OpenRead(comments))
        using (var reader = new StreamReader(zip.GetEntry("events/System.jsonl")!.Open()))
        {
            string json = await reader.ReadToEndAsync();
            Require(json.Contains("redacted") && !json.Contains("private") && !json.Contains("keep-this-out"),
                "A user marker exported an unredacted path or token.");
        }

        string cancelled = Path.Combine(directory, "cancelled-diagnostics.zip");
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                await session.ExportAsync(cancelled, new(DiagnosticCategory.All), cancel.Token,
                    progress: new InlineDiagnosticProgress(_ => cancel.Cancel()));
                throw new InvalidOperationException("The attempted export ignored cancellation.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        Require(!File.Exists(cancelled) && !Directory.GetFiles(directory, "cancelled-diagnostics.zip.*.partial").Any(),
            "Cancellation left a destination or partial archive.");
        string existing = Path.Combine(directory, "existing-diagnostics.zip");
        await File.WriteAllTextAsync(existing, "original");
        try
        {
            await session.ExportAsync(existing, new(DiagnosticCategory.All), default);
            throw new InvalidOperationException("Export replaced an existing destination.");
        }
        catch (IOException) { }
        Require(await File.ReadAllTextAsync(existing) == "original" &&
            !Directory.GetFiles(directory, "existing-diagnostics.zip.*.partial").Any(), "Failed publication modified its destination.");

        await session.ClearAsync(DiagnosticCategory.Error, default);
        Require(!File.Exists(log) && (await session.InspectAsync(selection, default)).Events == 0, "Cleared events remained accessible.");
        await CheckDiagnosticFailureSourcesAsync(directory);
        await CheckCombinedDiagnosticArchiveAsync(directory);
        await CheckIntelligentAutoMixArchiveAsync(directory);
        await CheckDiagnosticRecoveryAsync(directory);
        await CheckDiagnosticCaptureLimitAsync(directory);
        CheckDiagnosticAnomalyWindows();
        Console.WriteLine("OK: diagnostic modes, priority, metadata, atomic export and cancellation, hashes, privacy, capture bounds, recovery and cleanup.");
    }

    private static async Task CheckCombinedDiagnosticArchiveAsync(string directory)
    {
        string evidence = Path.Combine(directory, "unified-test-evidence.zip");
        using (var trackZip = ZipFile.Open(evidence, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(trackZip.CreateEntry("README.txt").Open()))
            writer.Write("existing track report format");
        var journal = new DiagnosticSession(Path.Combine(directory, "combined-journal"), "test", new(DiagnosticLevel.Basic));
        journal.Record(DiagnosticCategory.Interface, "page.opened");
        await journal.DisposeAsync();
        foreach (bool withJournal in new[] { false, true })
        {
            string path = Path.Combine(directory, $"combined-{withJournal}.zip");
            await journal.ExportAsync(path, new(withJournal ? DiagnosticCategory.Interface : DiagnosticCategory.None),
                default, trackEvidence: evidence);
            using var zip = ZipFile.OpenRead(path);
            using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            var root = manifest.RootElement;
            Require(root.GetProperty("records").GetInt32() == (withJournal ? 1 : 0) &&
                root.GetProperty("includesTrackEvidence").GetBoolean() &&
                !root.GetProperty("includesOriginalAudio").GetBoolean() &&
                (zip.GetEntry("events/Interface.jsonl") is not null) == withJournal,
                "Combined or track-only archive included the wrong data.");
            using var nested = zip.GetEntry("analyzer/track-report.zip")!.Open();
            Require(SHA256.HashData(nested).SequenceEqual(SHA256.HashData(File.ReadAllBytes(evidence))),
                "Unified export changed the standalone track report bytes.");
        }
    }

    private static async Task CheckIntelligentAutoMixArchiveAsync(string directory)
    {
        var trace = new IntelligentAutoMixTrace();
        trace.SetTraceEnabled(true);
        long sequence = trace.Record(IntelligentAutoMixStartReason.MissingOrInvalidGrid, 120000, 120000,
            480000, 360000, 0, 1, false, null, false, false);
        trace.RecordCompletion(sequence, 384, 1);
        trace.Record(IntelligentAutoMixStartReason.MissingOrInvalidGrid, 120000, 120000,
            480000, 360000, 0, 1, false, null, false, false);
        var evidence = trace.ReadSnapshot();
        var settings = new Dictionary<string, string>
        {
            ["sampleRateHz"] = PlaybackFormat.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["maxBlockFrames"] = PlaybackFormat.BlockFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        DiagnosticSession.AddIntelligentAutoMixConfiguration(settings, evidence);
        var context = new DiagnosticArchiveContext(DiagnosticEnvironment.Read("test"), settings, evidence);
        var journal = new DiagnosticSession(Path.Combine(directory, "automix-journal"), "test", new(DiagnosticLevel.Basic));
        await journal.DisposeAsync();
        var selection = new DiagnosticSelection(DiagnosticCategory.Audio, Session: journal.Id);
        string archive = Path.Combine(directory, "automix-evidence.zip");
        await journal.ExportAsync(archive, selection, default, context);
        using (var zip = ZipFile.OpenRead(archive))
        {
            var entry = zip.GetEntry(DiagnosticSession.IntelligentAutoMixTracePath)!;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            string csv = await reader.ReadToEndAsync();
            string[] lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Require(lines.Length == 3 && lines[0].StartsWith("traceSequence,startSequence,startAgeMs,reason,") &&
                lines[0].EndsWith(",completedReplacedFrames,completedStarvedReads") &&
                lines[1].Split(',').Length == 22 && lines[1].Contains(",MissingOrInvalidGrid,120000,120000,480000,360000,0,1,False,") &&
                lines[1].EndsWith(",384,1") && lines[2].Split(',').Length == 22 && lines[2].EndsWith(",,") &&
                !csv.Contains("test-version") && !csv.Contains(".mp3"),
                "The archive did not publish bounded numeric transition evidence.");
            using var configuration = JsonDocument.Parse(zip.GetEntry("configuration.json")!.Open());
            Require(configuration.RootElement.GetProperty("intelligentAutoMixTraceSchema").GetString() == "2" &&
                configuration.RootElement.GetProperty("intelligentAutoMixTraceRetained").GetString() == "2" &&
                configuration.RootElement.GetProperty("intelligentAutoMixFallbackStarted").GetString() == "2",
                "The completion trace configuration did not match the captured rows.");
            using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            var inventory = manifest.RootElement.GetProperty("entries").EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == DiagnosticSession.IntelligentAutoMixTracePath);
            Require(inventory.GetProperty("bytes").GetInt64() == entry.Length &&
                inventory.GetProperty("sha256").GetString() == Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(csv))),
                "The automix snapshot is missing an authentic inventory hash.");
        }
        DiagnosticSelection[] filtered =
        [
            selection with { Categories = DiagnosticCategory.System },
            selection with { Session = Guid.NewGuid() },
            selection with { Capture = Guid.NewGuid() },
            selection with { Operation = Guid.NewGuid() },
            selection with { Since = DateTimeOffset.UtcNow.AddDays(-1) },
            selection with { Tracks = new HashSet<string> { new('a', 64) } },
            selection with { ErrorsOnly = true }
        ];
        for (int i = 0; i < filtered.Length; i++)
        {
            string path = Path.Combine(directory, $"automix-filtered-{i}.zip");
            await journal.ExportAsync(path, filtered[i], default, context);
            using var zip = ZipFile.OpenRead(path);
            Require(zip.GetEntry(DiagnosticSession.IntelligentAutoMixTracePath) is null,
                "Unfiltered playback-session evidence escaped the requested diagnostic scope.");
        }
    }

    private static async Task CheckDiagnosticFailureSourcesAsync(string directory)
    {
        string logs = Path.Combine(directory, "diagnostic-sources");
        var journal = new DiagnosticSession(logs, "test", new(DiagnosticLevel.Basic,
            FailureSources: DiagnosticFailureSource.Analyzer | DiagnosticFailureSource.Crash));
        journal.RecordFailure("application.disabled", new IOException());
        journal.RecordFailure("analysis.failed", new IOException(), source: DiagnosticFailureSource.Analyzer);
        journal.RecordFailure("process.unhandled", new IOException(), fatal: true);
        journal.Record(DiagnosticCategory.Analysis, "analysis.complete");
        journal.Record(DiagnosticCategory.Error, "anomaly.disabled", severity: DiagnosticSeverity.Anomaly);
        await journal.DisposeAsync();
        var errors = new DiagnosticSelection(DiagnosticCategory.Error);
        var summary = await journal.InspectAsync(errors, default);
        Require(summary.Events == 2 && summary.Recent.All(e => e.FailureSource.HasValue),
            "Failure collection sources were not independent.");
        Require((await journal.InspectAsync(errors with { FailureSources = DiagnosticFailureSource.Analyzer }, default)).Events == 1 &&
            (await journal.InspectAsync(errors with { FailureSources = DiagnosticFailureSource.Crash }, default)).Events == 1 &&
            (await journal.InspectAsync(errors with { FailureSources = DiagnosticFailureSource.None }, default)).Events == 0 &&
            (await journal.InspectAsync(new(DiagnosticCategory.Analysis, FailureSources: DiagnosticFailureSource.None), default)).Events == 1,
            "Failure filters affected the wrong source or analysis results.");
        var legacy = summary.Recent.Single(e => e.Event == "analysis.failed") with { FailureSource = null };
        Require(legacy.EffectiveFailureSource == DiagnosticFailureSource.Analyzer &&
            (legacy with { Event = "ui.unhandled", Severity = DiagnosticSeverity.Critical }).EffectiveFailureSource == DiagnosticFailureSource.Crash,
            "Legacy error classification changed.");
        string archive = Path.Combine(directory, "diagnostic-source-filter.zip");
        await journal.ExportAsync(archive, errors with { FailureSources = DiagnosticFailureSource.Analyzer }, default);
        using var zip = ZipFile.OpenRead(archive);
        using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        Require(manifest.RootElement.GetProperty("records").GetInt32() == 1 &&
            manifest.RootElement.GetProperty("failureSources")[0].GetString() == "Analyzer",
            "Source selection was not represented in the archive.");
    }

    private static void VerifyDiagnosticArchive(string path, string? expectedTrack)
    {
        using var zip = ZipFile.OpenRead(path);
        using var manifestStream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var root = manifest.RootElement;
        Require(root.GetProperty("schemaVersion").GetInt32() == 2 && root.GetProperty("records").GetInt32() == 1,
            "The archive does not describe the selected events.");
        foreach (var item in root.GetProperty("entries").EnumerateArray())
        {
            var entry = zip.GetEntry(item.GetProperty("path").GetString()!)!;
            using var stream = entry.Open();
            Require(item.GetProperty("bytes").GetInt64() == entry.Length &&
                item.GetProperty("sha256").GetString() == Convert.ToHexStringLower(SHA256.HashData(stream)),
                "The archive inventory did not match streamed content.");
        }
        using var reader = new StreamReader(zip.GetEntry("events/Error.jsonl")!.Open());
        string json = reader.ReadToEnd();
        Require(json.Contains("test-version") && !json.Contains("file-secret") &&
            (expectedTrack is null ? !json.Contains("\"track\"") : json.Contains(expectedTrack)),
            "A fault leaked its message, or track ID consent was ignored.");
    }

    private static Exception DiagnosticTestException()
    {
        try
        {
            try { throw new IOException("file-secret in C:\\Users\\private\\configuration"); }
            catch (IOException inner) { throw new InvalidOperationException("token=file-secret", inner); }
        }
        catch (InvalidOperationException failure) { return failure; }
    }

    private static async Task CheckDiagnosticRecoveryAsync(string directory)
    {
        string logs = Path.Combine(directory, "diagnostic-recovery");
        var interrupted = Guid.NewGuid();
        var capture = Guid.NewGuid();
        var utc = DateTimeOffset.UtcNow.AddMinutes(-2);
        Directory.CreateDirectory(logs);
        var start = new DiagnosticEvent(interrupted, 0, Stopwatch.Frequency, utc, DiagnosticCategory.System,
            "session.start", "fixture", null, null, null, null, null);
        var record = start with { Event = "capture.start", Utc = utc.AddSeconds(1), Capture = capture };
        await File.WriteAllTextAsync(Path.Combine(logs, $"fixture_{interrupted:N}_System.jsonl"),
            JsonSerializer.Serialize(start, DiagnosticJson.Default.DiagnosticEvent) + "\n" +
            JsonSerializer.Serialize(record, DiagnosticJson.Default.DiagnosticEvent) + "\n{\"truncated\":");

        var session = new DiagnosticSession(logs, "restart", new(DiagnosticLevel.Minimal));
        session.Record(DiagnosticCategory.Interface, "excluded-in-minimal");
        session.RecordFailure("handled-in-minimal", DiagnosticTestException());
        session.RecordFailure("process.unhandled", DiagnosticTestException(), fatal: true);
        Require(Directory.GetFiles(logs, "*_fatal_Error.jsonl").Length == 1,
            "The terminating failure was not durable before awaiting the worker.");
        await session.ObservePreviousSessionAsync(default);
        await session.DisposeAsync();
        var current = await session.InspectAsync(new(DiagnosticCategory.All, Session: session.Id), default);
        Require(current.Recent.Any(entry => entry.Event == "capture.recovered" && entry.Capture == capture) &&
            current.Recent.Any(entry => entry.Event == "session.incomplete" && entry.Operation == interrupted) &&
            current.Recent.Any(entry => entry.Event == "process.unhandled" && entry.Severity == DiagnosticSeverity.Critical) &&
            !current.Recent.Any(entry => entry.Event is "excluded-in-minimal" or "handled-in-minimal"),
            "Recovery or the Minimal severity policy failed.");

        string unavailable = Path.Combine(directory, "diagnostic-unwritable");
        await File.WriteAllTextAsync(unavailable, "blocks diagnostic directory creation");
        var blocked = new DiagnosticSession(unavailable, "unwritable", new());
        blocked.RecordFailure("process.unhandled", DiagnosticTestException(), fatal: true);
        await blocked.DisposeAsync();
        Require(blocked.DroppedRecords > 0, "Storage failures must be counted without escaping the diagnostic writer.");
    }

    private static async Task CheckDiagnosticCaptureLimitAsync(string directory)
    {
        string logs = Path.Combine(directory, "capture-size-limit");
        var session = new DiagnosticSession(logs, "capture-limit", new(DiagnosticLevel.Research, MaxMiB: 4), capacity: 4096);
        Guid? id = session.StartCapture(TimeSpan.FromMinutes(10), 1);
        string payload = new('x', 500);
        for (int i = 0; i < 4000; i++) session.Record(DiagnosticCategory.Analysis, "payload", detail: payload);
        for (int i = 0; i < 100 && session.ActiveCaptureId.HasValue; i++) await Task.Delay(20);
        Require(session.ActiveCaptureId is null, "A capture remained active above its byte limit.");
        var until = session.StartCapture(TimeSpan.FromSeconds(1), 1);
        Require(until.HasValue, "A completed capture could not be restarted.");
        for (int i = 0; i < 100 && session.ActiveCaptureId.HasValue; i++) await Task.Delay(20);
        Require(session.ActiveCaptureId is null, "A quiet capture remained active past its duration.");
        await session.DisposeAsync();
        var capture = await session.InspectAsync(new(DiagnosticCategory.All, Capture: id), default);
        Require(capture.Events > 0 && capture.SelectedBytes <= 1048576 &&
            capture.Recent.Any(entry => entry.Event == "capture.end" && entry.Detail == "size-limit"),
            "The stored capture exceeded its size budget or lacked a reason.");
    }

    private static void CheckDiagnosticAnomalyWindows()
    {
        var detector = new DiagnosticAnomalies();
        long tick = Stopwatch.Frequency;
        Require(DiagnosticAnomalies.FrameTarget(60, 120) == 60 &&
            DiagnosticAnomalies.FrameTarget(120, 0) == 120 && DiagnosticAnomalies.FrameTarget(0, 30) == 30,
            "The detector must use the achievable cadence on Auto and on low-refresh devices.");
        Require(!detector.RepeatedFailure("io", tick) && !detector.RepeatedFailure("io", 2 * tick) &&
            detector.RepeatedFailure("io", 3 * tick) && !detector.RepeatedFailure("io", 4 * tick), "Error burst detection is unstable.");
        Require(detector.FrameRate(120, 120, tick) is null && detector.FrameRate(45, 120, 11 * tick) == "frames.sudden-drop" &&
            detector.FrameRate(50, 0, 12 * tick) is null, "A frame budget observation was misclassified.");
        var movedDisplay = new DiagnosticAnomalies();
        movedDisplay.FrameRate(120, 120, tick);
        Require(movedDisplay.FrameRate(60, 60, 11 * tick) is null,
            "Changing to a 60 Hz display must not be reported as a dropped-frame anomaly.");
        const long mib = 1048576;
        Require(!detector.MemoryGrowth(100 * mib, tick) && !detector.MemoryGrowth(121 * mib, 31 * tick) &&
            !detector.MemoryGrowth(142 * mib, 61 * tick) && detector.MemoryGrowth(170 * mib, 91 * tick),
            "An isolated sample and sustained memory growth were not distinguished.");
    }

    private static async Task RunDiagnosticBenchmarkAsync()
    {
        string root = Directory.CreateTempSubdirectory("lavpulse-diagnostic-bench-").FullName;
        try
        {
            const int count = 1000, rounds = 5;
            Console.WriteLine("Level,MedianNsPerIteration,MedianAllocatedBytesPerIteration,MedianDrainedKiB,MedianDropped");
            foreach (var level in Enum.GetValues<DiagnosticLevel>())
            {
                var timings = new double[rounds];
                var allocations = new double[rounds];
                var sizes = new double[rounds];
                var dropped = new long[rounds];
                for (int round = 0; round < rounds; round++)
                {
                    string logs = Path.Combine(root, $"{level}-{round}");
                    var session = new DiagnosticSession(logs, "benchmark", new(level), capacity: 4096);
                    for (int i = 0; i < 200; i++) ProduceDiagnosticSample(session, i);
                    long memory = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < count; i++) ProduceDiagnosticSample(session, i);
                    timings[round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
                    allocations[round] = (GC.GetAllocatedBytesForCurrentThread() - memory) / (double)count;
                    await session.DisposeAsync();
                    var summary = await session.InspectAsync(new(DiagnosticCategory.None), default);
                    sizes[round] = summary.StoredBytes / 1024d;
                    dropped[round] = session.DroppedRecords;
                }
                Array.Sort(timings); Array.Sort(allocations); Array.Sort(sizes); Array.Sort(dropped);
                Console.WriteLine(FormattableString.Invariant(
                    $"{level},{timings[2]:F1},{allocations[2]:F2},{sizes[2]:F1},{dropped[2]}"));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void ProduceDiagnosticSample(DiagnosticSession session, int sample)
    {
        session.Record(DiagnosticCategory.System, "system.memory", value: sample);
        session.Record(DiagnosticCategory.Audio, "render.timing", value: sample, level: DiagnosticLevel.Extended);
        session.Record(DiagnosticCategory.Analysis, "analysis.hypothesis", value: sample, level: DiagnosticLevel.Research);
    }

    private sealed class InlineDiagnosticProgress(Action<DiagnosticExportProgress> action) : IProgress<DiagnosticExportProgress>
    {
        public void Report(DiagnosticExportProgress value) => action(value);
    }
}

