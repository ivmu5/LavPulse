using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Laveyana.Audio.Playback;

if (args is ["--self-test"])
{
    RwcChecks.Run();
    return 0;
}
RwcOptions options;
HashSet<string>? expectedIds;
try
{
    options = RwcOptions.Parse(args);
    expectedIds = options.Metadata is null ? null : RwcCatalog.Read(File.ReadLines(options.Metadata));
}
catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    Console.Error.WriteLine("Usage: <archives-folder> <annotations-folder> <report-folder> [--quick | --report summary|standard|full] [--metadata CSV] [--clip-reference-tail] [--resume NAME]");
    return 2;
}
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
bool detailed = options.Mode == RwcReportMode.Full;
var json = new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
var refs = Directory.EnumerateFiles(options.Annotations, "*.csv", SearchOption.AllDirectories)
    .Where(p => Path.GetFileName(Path.GetDirectoryName(p)) is "RWC-C" or "RWC-G" or "RWC-J" or "RWC-P" or "RWC-R")
    .Where(p => Path.GetFileName(p).StartsWith("RWC_", StringComparison.OrdinalIgnoreCase))
    .GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
    .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
Directory.CreateDirectory(options.Output);
string run = Path.Combine(options.Output, options.ResumeName ?? "RWC_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff"));
Directory.CreateDirectory(run);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var token = cts.Token;
RwcCheckpoint? opened = null;
if (options.ResumeName is not null)
{
    try { opened = await RwcCheckpoint.OpenAsync(run, options, expectedIds, token); }
    catch (OperationCanceledException) { return 130; }
    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
    {
        Console.Error.WriteLine(error.Message);
        return 2;
    }
}
using var checkpoint = opened;
var rows = new List<RwcTrackSummary>();
var failures = new List<object>();
var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var totals = new RwcMetrics();
var archives = new List<object>();
string[] expected = ["RWC-C.zip", "RWC-G.zip", "RWC-J.zip", "RWC-P.zip", "RWC-R.zip"];
int resumed = 0, matched = 0, clippedReferences = 0;
string[] unprocessed = [];
var total = Stopwatch.StartNew();
try
{
    foreach (string name in expected)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(options.Archives, name);
        if (!File.Exists(path)) { failures.Add(new { archive = name, error = "Archive missing" }); continue; }
        try
        {
            await using var archiveStream = File.OpenRead(path);
            string? archiveHash = null;
            double? identityMs = null;
            if (checkpoint is not null)
            {
                long started = Stopwatch.GetTimestamp();
                archiveHash = Convert.ToHexString(await SHA256.HashDataAsync(archiveStream, token));
                archiveStream.Position = 0;
                identityMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
            var wavs = archive.Entries.Where(e => e.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).ToArray();
            archives.Add(new { name, wavCount = wavs.Length, bytes = archiveStream.Length, sha256 = archiveHash, identityMs });
            foreach (var entry in wavs)
            {
                token.ThrowIfCancellationRequested();
                string id = Path.GetFileNameWithoutExtension(entry.Name);
                Console.WriteLine($"[{seen.Count + 1}/{RwcCatalog.Recordings}] {name}: {entry.FullName}");
                string? temp = null;
                try
                {
                    if (!RwcCatalog.IsRecording(id) || char.ToUpperInvariant(id[4]) != name[4] ||
                        expectedIds is not null && !expectedIds.Contains(id))
                        throw new InvalidDataException("Unexpected audio identifier: " + id);
                    if (!seen.Add(id)) throw new InvalidDataException("Duplicate audio identifier: " + id);
                    string? detailsName = options.Mode == RwcReportMode.Summary ? null :
                        (checkpoint is null ? (rows.Count + failures.Count).ToString("D4") : id) + ".json";
                    refs.TryGetValue(id, out var files);
                    var referenceSource = await RwcReferenceSnapshot.ReadAsync(files, token);
                    var input = checkpoint is null || referenceSource.Error is not null ? null :
                        new RwcCheckpoint.Input(archiveHash!, entry.FullName, referenceSource.Fingerprint);
                    if (input is not null && await checkpoint!.RestoreAsync(id, name, input, detailsName, token) is { } restored)
                    {
                        AddCompleted(restored);
                        resumed++;
                        continue;
                    }
                    temp = checkpoint?.WorkingWave ?? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
                    using (var src = entry.Open())
                    using (var dst = File.Create(temp))
                        await src.CopyToAsync(dst, token);
                    using var wav = File.OpenRead(temp);
                    if (wav.Length != entry.Length) throw new InvalidDataException("Extracted WAV length differs from ZIP entry.");
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(wav, token));
                    wav.Position = 0;
                    using var decoder = new WaveSampleDecoder(wav);
                    int nativeRate = decoder.SampleRate, nativeChannels = decoder.Channels, bits = decoder.BitsPerSample;
                    using var pcm = new Mp3PcmSource(decoder);
                    var trace = options.Quick ? null : new TrackRhythmTrace { Decoder = decoder.Codec };
                    var watch = Stopwatch.StartNew();
                    var result = TrackWaveform.Analyze(pcm, token, trace);
                    watch.Stop();
                    double duration = result.TotalFrames / (double)PlaybackFormat.SampleRate;
                    var annotation = referenceSource.Evaluate(duration, options.ClipReferenceTail);
                    double[] reference = annotation.Beats, downbeats = annotation.Downbeats;
                    var candidates = new Dictionary<string, long[]> { ["confirmed"] = result.Rhythm?.BeatFrames ?? [], ["predicted"] = result.Rhythm?.PredictedBeatFrames ?? [] };
                    if (trace is not null)
                    {
                        var audit = trace.AuditResult;
                        candidates["baseline"] = audit.Baseline.Beats.Select(b => b.Frame).ToArray();
                        candidates["joint"] = audit.Joint.Beats.Select(b => b.Frame).ToArray();
                        candidates["alternative"] = audit.Alternative.Beats.Select(b => b.Frame).ToArray();
                        candidates["hybrid"] = audit.HybridTempogram.Beats.Select(b => b.Frame).ToArray();
                        foreach (var p in audit.MetricPaths)
                            candidates[$"metric_{p.Numerator}_{p.Denominator}_{p.Lane}"] = p.Path.Beats.Select(b => b.Frame).ToArray();
                        foreach (var p in audit.RefinedMetricPaths)
                            candidates[$"refined_{p.Numerator}_{p.Denominator}_{p.Lane}"] = p.Path.Beats.Select(b => b.Frame).ToArray();
                        foreach (var p in audit.EnvelopePaths)
                            candidates["envelope_" + p.Name] = p.Path.Beats.Select(b => b.Frame).ToArray();
                    }
                    var scores = annotation.Status == "ok" ? RwcMetrics.Score(reference, candidates) : null;
                    double? referenceBpm = reference.Length > 1 ? 60 / Median(reference.Zip(reference.Skip(1), (a,b) => b-a).ToArray()) : null;
                    var summary = new RwcTrackSummary(id, name, entry.FullName, hash, duration, nativeRate, nativeChannels, bits,
                        annotation.Status, annotation.Error, annotation.OriginalCount, annotation.OutsideTailCount, annotation.ClippedCount,
                        referenceBpm, result.Rhythm?.Bpm, result.Rhythm?.Confidence, watch.Elapsed.TotalMilliseconds,
                        watch.Elapsed.TotalSeconds / duration, trace?.AuditTruncated, scores, detailsName);
                    if (detailsName is not null)
                    {
                        var details = new { summary = JsonSerializer.SerializeToElement(summary, RwcCheckpoint.ReportJson),
                            reference, downbeats, candidates, result.Rhythm, result.MusicalKey, result.MusicProfile, result.Timing,
                            trace = !detailed || trace is null ? null : new { trace.StageTimings, trace.AuditFeatureMs, trace.AuditDecodeMs, trace.TemplateMs, trace.Attempts, trace.PhaseAttempts, trace.BridgeAttempts, trace.SectionPhasePath,
                                energy = trace.Energy.Select(e => new { e.Low, e.Mid, e.High }),
                                spectral = trace.SpectralFlux.Select(f => new { f.Frame, f.Sub, f.Bass, f.LowMid, f.Mid, f.High }),
                                auditFlux = trace.AuditFlux.Select(f => new { f.Frame, f.Sub, f.Bass, f.LowMid, f.Mid, f.High }) } };
                        await RwcCheckpoint.WriteJsonAsync(Path.Combine(run, detailsName), details, json, token, durable: checkpoint is not null);
                    }
                    if (input is not null) await checkpoint!.WriteAsync(summary, input, token);
                    AddCompleted(summary);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(new { archive = name, entry = entry.FullName, error = ex.ToString() });
                    Console.Error.WriteLine(ex.Message);
                }
                finally { if (temp is not null) File.Delete(temp); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { failures.Add(new { archive = name, error = ex.ToString() }); }
    }
}
catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled; packaging completed tracks."); }
finally
{
    int successful = rows.Count;
    unprocessed = expectedIds?.Where(id => !processed.Contains(id)).Order().ToArray() ?? [];
    var manifest = new { dataset = "https://doi.org/10.5281/zenodo.18656623", annotations = "https://github.com/rwc-music/rwc-annotations",
        annotationCommit = Environment.GetEnvironmentVariable("LAVPULSE_RWC_ANNOTATION_COMMIT"),
        license = "CC BY-NC 4.0", attribution = "Goto, Hashiguchi, Nishimura, Oka (2002/2003); Balke et al. (2026)",
        expectedWorks = RwcCatalog.Works, expectedRecordings = RwcCatalog.Recordings, expectedTracks = RwcCatalog.Recordings,
        expectedIdsVerified = expectedIds is not null, unprocessedRecordings = unprocessed,
        annotationDomain = options.ClipReferenceTail ? "clip-tail" : "strict", excludedReferenceRecordings = successful-matched, clippedReferences,
        version = typeof(TrackWaveform).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        reportMode = options.Quick ? "quick" : options.Mode.ToString().ToLowerInvariant(),
        detailed, successful, matched, resumedRecordings = resumed, analyzedRecordings = successful - resumed,
        cancelled = token.IsCancellationRequested, elapsedSeconds = total.Elapsed.TotalSeconds, archives, failures, tracks = rows,
        aggregate = totals.Snapshot(),
        unusedAnnotations = refs.Keys.Where(k => !seen.Contains(k)).Order().ToArray() };
    await RwcCheckpoint.WriteJsonAsync(Path.Combine(run, "manifest.json"), manifest,
        new JsonSerializerOptions(RwcCheckpoint.ReportJson) { WriteIndented = true }, default, durable: false);
    string temporaryZip = run + ".zip.tmp";
    try
    {
        using (var zip = new ZipArchive(File.Create(temporaryZip), ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(Path.Combine(run, "manifest.json"), "manifest.json", CompressionLevel.Optimal);
            foreach (var row in rows)
                if (row.Details is { } file) zip.CreateEntryFromFile(Path.Combine(run, file), file, CompressionLevel.Optimal);
        }
        File.Move(temporaryZip, run + ".zip", overwrite: true);
    }
    finally { File.Delete(temporaryZip); }
    Console.WriteLine("Report: " + run + ".zip");
}
return token.IsCancellationRequested ? 130 : RwcCatalog.Complete(rows.Count, failures.Count, unprocessed.Length) ? 0 : 1;

void AddCompleted(RwcTrackSummary row)
{
    if (row.Scores is { } scores)
    {
        totals.Add(row.Archive, scores["confirmed"]["at70ms"].ReferenceCount, scores);
        matched++;
        clippedReferences += row.AnnotationClippedCount;
    }
    rows.Add(row);
    processed.Add(row.Id);
}

static double Median(double[] values)
{
    Array.Sort(values);
    return (values[(values.Length-1)/2] + values[values.Length/2]) / 2;
}
