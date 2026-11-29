using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Laveyana.Audio.Playback;

if (args.Length < 3 || args.Length > 4 || (args.Length == 4 && args[3] != "--quick"))
{
    Console.Error.WriteLine("Usage: <archives-folder> <annotations-folder> <report-folder> [--quick]");
    return 2;
}
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var input = Path.GetFullPath(args[0]);
var annotations = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
bool detailed = args.Length == 3;
var json = new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
var refs = Directory.EnumerateFiles(annotations, "*.csv", SearchOption.AllDirectories)
    .Where(p => Path.GetFileName(Path.GetDirectoryName(p)) is "RWC-C" or "RWC-G" or "RWC-J" or "RWC-P" or "RWC-R")
    .Where(p => Path.GetFileName(p).StartsWith("RWC_", StringComparison.OrdinalIgnoreCase))
    .GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
    .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
Directory.CreateDirectory(output);
string run = Path.Combine(output, "RWC_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff"));
Directory.CreateDirectory(run);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var token = cts.Token;
var rows = new List<object>();
var failures = new List<object>();
var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var archives = new List<object>();
string[] expected = ["RWC-C.zip", "RWC-G.zip", "RWC-J.zip", "RWC-P.zip", "RWC-R.zip"];
int successful = 0, matched = 0;
var total = Stopwatch.StartNew();
try
{
    foreach (string name in expected)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(input, name);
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
                Console.WriteLine($"[{seen.Count + 1}/315] {name}: {entry.FullName}");
                try
                {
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
                    var trace = detailed ? new TrackRhythmTrace { Decoder = decoder.Codec } : null;
                    var watch = Stopwatch.StartNew();
                    var result = TrackWaveform.Analyze(pcm, token, trace);
                    watch.Stop();
                    double duration = result.TotalFrames / (double)PlaybackFormat.SampleRate;
                    double[] reference = [], downbeats = [];
                    string annotationStatus = "missing";
                    string? annotationError = null;
                    if (refs.TryGetValue(id, out var files))
                    {
                        if (files.Length != 1) annotationStatus = "ambiguous";
                        else
                        {
                            try
                            {
                                var parsed = File.ReadLines(files[0]).Skip(1).Where(l => !string.IsNullOrWhiteSpace(l))
                                    .Select(l => { var c = l.Split(';'); return (Time: double.Parse(c[0], CultureInfo.InvariantCulture), Beat: int.Parse(c[1], CultureInfo.InvariantCulture)); }).ToArray();
                                if (parsed.Length == 0 || parsed.Any(p => !double.IsFinite(p.Time) || p.Time < 0 || p.Time > duration + .1) ||
                                    parsed.Zip(parsed.Skip(1)).Any(p => p.First.Time >= p.Second.Time))
                                    throw new InvalidDataException("Empty, unordered or out-of-range reference.");
                                reference = parsed.Select(p => p.Time).ToArray();
                                downbeats = parsed.Where(p => p.Beat == 1).Select(p => p.Time).ToArray();
                                annotationStatus = "ok";
                            }
                            catch (Exception ex) { annotationStatus = "invalid"; annotationError = ex.Message; }
                        }
                    }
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
                    var scores = annotationStatus == "ok" ? candidates.ToDictionary(p => p.Key, p => new { at50ms = Score(reference, p.Value, .05), at70ms = Score(reference, p.Value, .07), at100ms = Score(reference, p.Value, .1) }) : null;
                    double? referenceBpm = reference.Length > 1 ? 60 / Median(reference.Zip(reference.Skip(1), (a,b) => b-a).ToArray()) : null;
                    var summary = new { id, archive = name, entry = entry.FullName, sha256 = hash, duration, nativeRate, nativeChannels, bits, annotationStatus, annotationError,
                        referenceBpm, bpm = result.Rhythm?.Bpm, confidence = result.Rhythm?.Confidence, analysisMs = watch.Elapsed.TotalMilliseconds,
                        realTimeFactor = watch.Elapsed.TotalSeconds / duration, auditTruncated = trace?.AuditTruncated,
                        scores, details = Path.GetFileName(trackFile) };
                    var details = new { summary, reference, downbeats, candidates, result.Rhythm, result.MusicalKey, result.MusicProfile, result.Timing,
                        trace = trace is null ? null : new { trace.StageTimings, trace.AuditFeatureMs, trace.AuditDecodeMs, trace.TemplateMs, trace.Attempts, trace.PhaseAttempts, trace.BridgeAttempts, trace.SectionPhasePath,
                            energy = trace.Energy.Select(e => new { e.Low, e.Mid, e.High }),
                            spectral = trace.SpectralFlux.Select(f => new { f.Frame, f.Sub, f.Bass, f.LowMid, f.Mid, f.High }),
                            auditFlux = trace.AuditFlux.Select(f => new { f.Frame, f.Sub, f.Bass, f.LowMid, f.Mid, f.High }) } };
                    await using (var stream = File.Create(trackFile + ".tmp"))
                        await JsonSerializer.SerializeAsync(stream, details, json, token);
                    File.Move(trackFile + ".tmp", trackFile);
                    rows.Add(summary);
                    successful++;
                    if (annotationStatus == "ok") matched++;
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
    var manifest = new { dataset = "https://doi.org/10.5281/zenodo.18656623", annotations = "https://github.com/rwc-music/rwc-annotations",
        annotationCommit = Environment.GetEnvironmentVariable("LAVPULSE_RWC_ANNOTATION_COMMIT"),
        license = "CC BY-NC 4.0", attribution = "Goto, Hashiguchi, Nishimura, Oka (2002/2003); Balke et al. (2026)", expectedTracks = 315,
        version = typeof(TrackWaveform).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        detailed, successful, matched, cancelled = token.IsCancellationRequested, elapsedSeconds = total.Elapsed.TotalSeconds, archives, failures, tracks = rows,
        unusedAnnotations = refs.Keys.Where(k => !seen.Contains(k)).Order().ToArray() };
    await File.WriteAllTextAsync(Path.Combine(run, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions(json) { WriteIndented = true }));
    ZipFile.CreateFromDirectory(run, run + ".zip", CompressionLevel.Optimal, false);
    Console.WriteLine("Report: " + run + ".zip");
}
return token.IsCancellationRequested ? 130 : successful != 315 || failures.Count > 0 ? 1 : 0;

static double Median(double[] values)
{
    Array.Sort(values);
    return (values[(values.Length-1)/2] + values[values.Length/2]) / 2;
}

static object Score(double[] reference, long[] frames, double tolerance)
{
    double[] predicted = frames.Distinct().Order().Select(f => f / (double)PlaybackFormat.SampleRate).ToArray();
    int i = 0, j = 0, hits = 0;
    var errors = new List<double>();
    while (i < reference.Length && j < predicted.Length)
    {
        double delta = predicted[j] - reference[i];
        if (delta < -tolerance) j++;
        else if (delta > tolerance) i++;
        else { hits++; errors.Add(delta * 1000); i++; j++; }
    }
    double precision = predicted.Length == 0 ? 0 : hits / (double)predicted.Length;
    double recall = hits / (double)reference.Length;
    return new { hits, referenceCount = reference.Length, predictedCount = predicted.Length, precision, recall,
        f1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall),
        meanSignedErrorMs = hits == 0 ? (double?)null : errors.Average(),
        meanAbsoluteErrorMs = hits == 0 ? (double?)null : errors.Average(e => Math.Abs(e)) };
}
