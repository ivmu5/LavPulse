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
    Console.Error.WriteLine("Usage: <archives-folder> <annotations-folder> <report-folder> [--quick | --report summary|standard|full] [--metadata CSV] [--clip-reference-tail]");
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
string run = Path.Combine(options.Output, "RWC_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff"));
Directory.CreateDirectory(run);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var token = cts.Token;
var rows = new List<object>();
var failures = new List<object>();
var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var totals = new RwcMetrics();
var archives = new List<object>();
string[] expected = ["RWC-C.zip", "RWC-G.zip", "RWC-J.zip", "RWC-P.zip", "RWC-R.zip"];
int successful = 0, matched = 0, clippedReferences = 0;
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
            using var archive = ZipFile.OpenRead(path);
            var wavs = archive.Entries.Where(e => e.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).ToArray();
            archives.Add(new { name, wavCount = wavs.Length, bytes = new FileInfo(path).Length });
            foreach (var entry in wavs)
            {
                token.ThrowIfCancellationRequested();
                string id = Path.GetFileNameWithoutExtension(entry.Name);
                string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
                string trackFile = Path.Combine(run, (rows.Count + failures.Count).ToString("D4") + ".json");
                Console.WriteLine($"[{seen.Count + 1}/{RwcCatalog.Recordings}] {name}: {entry.FullName}");
                try
                {
                    if (!RwcCatalog.IsRecording(id) || char.ToUpperInvariant(id[4]) != name[4] ||
                        expectedIds is not null && !expectedIds.Contains(id))
                        throw new InvalidDataException("Unexpected audio identifier: " + id);
                    if (!seen.Add(id)) throw new InvalidDataException("Duplicate audio identifier: " + id);
                    using (var src = entry.Open())
                    using (var dst = File.Create(temp))
                        await src.CopyToAsync(dst, token);
                    using var wav = File.OpenRead(temp);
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
                    RwcReference annotation = new("missing", null, [], []);
                    if (refs.TryGetValue(id, out var files))
                    {
                        annotation = files.Length == 1
                            ? RwcReference.ReadFile(files[0], duration, options.ClipReferenceTail)
                            : new("ambiguous", null, [], []);
                    }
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
                    var summary = new { id, archive = name, entry = entry.FullName, sha256 = hash, duration, nativeRate, nativeChannels, bits,
                        annotationStatus = annotation.Status, annotationError = annotation.Error,
                        annotationOriginalCount = annotation.OriginalCount, annotationOutsideTailCount = annotation.OutsideTailCount,
                        annotationClippedCount = annotation.ClippedCount,
                        referenceBpm, bpm = result.Rhythm?.Bpm, confidence = result.Rhythm?.Confidence, analysisMs = watch.Elapsed.TotalMilliseconds,
                        realTimeFactor = watch.Elapsed.TotalSeconds / duration, auditTruncated = trace?.AuditTruncated,
                        scores, details = options.Mode == RwcReportMode.Summary ? null : Path.GetFileName(trackFile) };
                    if (options.Mode != RwcReportMode.Summary)
                    {
                        var details = new { summary, reference, downbeats, candidates, result.Rhythm, result.MusicalKey, result.MusicProfile, result.Timing,
                            trace = !detailed || trace is null ? null : new { trace.StageTimings, trace.AuditFeatureMs, trace.AuditDecodeMs, trace.TemplateMs, trace.Attempts, trace.PhaseAttempts, trace.BridgeAttempts, trace.SectionPhasePath,
                                energy = trace.Energy.Select(e => new { e.Low, e.Mid, e.High }),
                                spectral = trace.SpectralFlux.Select(f => new { f.Frame, f.Sub, f.Bass, f.LowMid, f.Mid, f.High }),
                                auditFlux = trace.AuditFlux.Select(f => new { f.Frame, f.Sub, f.Bass, f.LowMid, f.Mid, f.High }) } };
                        await using (var stream = File.Create(trackFile + ".tmp"))
                            await JsonSerializer.SerializeAsync(stream, details, json, token);
                        File.Move(trackFile + ".tmp", trackFile);
                    }
                    rows.Add(summary);
                    processed.Add(id);
                    successful++;
                    if (scores is not null)
                    {
                        totals.Add(name, reference.Length, scores);
                        matched++;
                        clippedReferences += annotation.ClippedCount;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(new { archive = name, entry = entry.FullName, error = ex.ToString() });
                    Console.Error.WriteLine(ex.Message);
                }
                finally { File.Delete(temp); File.Delete(trackFile + ".tmp"); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { failures.Add(new { archive = name, error = ex.ToString() }); }
    }
}
catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled; packaging completed tracks."); }
finally
{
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
        detailed, successful, matched, cancelled = token.IsCancellationRequested, elapsedSeconds = total.Elapsed.TotalSeconds, archives, failures, tracks = rows,
        aggregate = totals.Snapshot(),
        unusedAnnotations = refs.Keys.Where(k => !seen.Contains(k)).Order().ToArray() };
    await File.WriteAllTextAsync(Path.Combine(run, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions(json) { WriteIndented = true }));
    ZipFile.CreateFromDirectory(run, run + ".zip", CompressionLevel.Optimal, false);
    Console.WriteLine("Report: " + run + ".zip");
}
return token.IsCancellationRequested ? 130 : RwcCatalog.Complete(successful, failures.Count, unprocessed.Length) ? 0 : 1;

static double Median(double[] values)
{
    Array.Sort(values);
    return (values[(values.Length-1)/2] + values[values.Length/2]) / 2;
}
