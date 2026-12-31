using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Laveyana.Audio.Analysis.Encoded;
using Laveyana.Audio.Playback;

internal static class AnalysisBaselineReplay
{
    private sealed record Recording(string Id, string AudioPath, string AudioSha256, string AnnotationSha256);

    // Offline only. A complete run is published atomically; the input and existing output
    // are never changed. The plan is private and must not be checked into the repository.
    internal static async Task RunAsync(string planPath, string outputPath)
    {
        using var lifetime = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; lifetime.Cancel(); };
        Console.CancelKeyPress += cancel;
        string? temporary = null;
        DirectoryInfo? staging = null;
        try
        {
            using var plan = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, lifetime.Token));
            var root = plan.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1)
                throw new InvalidDataException("Unsupported baseline plan schema.");
            string part = Required(root, "split");
            if (part is not ("train" or "dev" or "regression"))
                throw new InvalidDataException("Independent holdout requires frozen acceptance.");
            var rows = root.GetProperty("recordings").EnumerateArray().Select(row =>
                new Recording(Required(row, "id"), Required(row, "audioPath"),
                    Hash(row, "audioSha256", 64), Hash(row, "annotationSha256", 64))).ToArray();
            if (rows.Length == 0 || rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Length)
                throw new InvalidDataException("Expected a nonempty plan with unique IDs.");

            outputPath = Path.GetFullPath(outputPath);
            if (File.Exists(outputPath)) throw new IOException("Baseline output already exists.");
            string candidate = Path.Combine(Path.GetDirectoryName(outputPath)!, $".baseline-{Guid.NewGuid():N}.tmp");
            staging = Directory.CreateTempSubdirectory("lavpulse-baseline-");
            var analyzer = new EncodedTrackAnalyzer(staging.FullName);
            using var process = Process.GetCurrentProcess();
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = candidate;
                using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                writer.WriteNumber("schema", 1);
                writer.WriteString("declaredSourceRevision", Hash(root, "sourceRevision", 40));
                writer.WriteString("corpusVersion", Required(root, "corpusVersion"));
                writer.WriteString("manifestSha256", Hash(root, "manifestSha256", 64));
                writer.WriteString("split", part);
                writer.WriteString("runtime", RuntimeInformation.FrameworkDescription);
                writer.WriteString("os", RuntimeInformation.OSDescription);
                writer.WriteString("architecture", RuntimeInformation.ProcessArchitecture.ToString());
                writer.WriteNumber("logicalProcessors", Environment.ProcessorCount);
                writer.WriteString("encodedAssembly", typeof(EncodedTrackAnalyzer).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
                writer.WriteNumber("sampleRate", PlaybackFormat.SampleRate);
                writer.WriteBoolean("parallelKey", false);
                writer.WriteStartArray("recordings");
                foreach (var row in rows)
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (!Path.IsPathFullyQualified(row.AudioPath) || Path.GetExtension(row.AudioPath).ToLowerInvariant()
                        is not (".wav" or ".mp3" or ".ogg" or ".oga"))
                        throw new InvalidDataException($"Unsupported portable audio input for {row.Id}.");
                    // Feed the same open handle that was hashed, not a second path lookup.
                    await using var input = File.OpenRead(row.AudioPath);
                    string actual = Convert.ToHexString(await SHA256.HashDataAsync(input, lifetime.Token));
                    if (!actual.Equals(row.AudioSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Audio digest mismatch for {row.Id}.");
                    input.Position = 0;
                    var file = TrackFile.FromStream(Path.GetFileName(row.AudioPath),
                        () => Task.FromResult<Stream>(input));

                    process.Refresh();
                    var cpu = process.TotalProcessorTime;
                    long allocated = GC.GetTotalAllocatedBytes(precise: true);
                    var watch = Stopwatch.StartNew();
                    var result = await analyzer.AnalyzeAsync(file, lifetime.Token);
                    watch.Stop();
                    long allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
                    process.Refresh();
                    double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    long peakWorkingSet = process.PeakWorkingSet64;
                    var waveform = result.Waveform;
                    var rhythm = waveform.Rhythm ??
                        throw new InvalidDataException($"Missing analysis result for {row.Id}.");
                    if (!TrackRhythmAnalyzer.IsValid(rhythm, waveform.TotalFrames))
                        throw new InvalidDataException($"Invalid rhythm result for {row.Id}.");
                    double duration = waveform.TotalFrames / (double)PlaybackFormat.SampleRate;
                    JsonSerializer.Serialize(writer, new
                    {
                        id = row.Id,
                        audioSha256 = row.AudioSha256,
                        annotationSha256 = row.AnnotationSha256,
                        totalFrames = waveform.TotalFrames,
                        decoderBackend = waveform.DecoderBackend,
                        elapsedMs = watch.Elapsed.TotalMilliseconds,
                        processCpuMs = cpuMs,
                        managedAllocatedBytes = allocatedBytes,
                        processLifetimePeakWorkingSetBytes = peakWorkingSet,
                        realTimeFactor = watch.Elapsed.TotalSeconds / duration,
                        timing = waveform.Timing,
                        rhythm = new
                        {
                            rhythm.Bpm, rhythm.Confidence, rhythm.HasBeatGrid,
                            rhythm.BeatFrames, rhythm.PredictedBeatFrames, rhythm.Sections,
                            rhythm.BeatEstimates, rhythm.RhythmHypotheses, rhythm.Windows, rhythm.AnalysisStatus
                        },
                        musicalKey = waveform.MusicalKey,
                        musicProfile = waveform.MusicProfile
                    });
                    writer.Flush();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            lifetime.Token.ThrowIfCancellationRequested();
            File.Move(candidate, outputPath, overwrite: false);
            temporary = null;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            if (temporary is not null) File.Delete(temporary);
            staging?.Delete(recursive: true);
        }
    }

    internal static async Task CheckAsync(string directory)
    {
        string audio = Path.Combine(directory, "baseline-input.wav");
        using var wave = TrackPreparationChecks.CreateWave();
        byte[] bytes = wave.ToArray();
        await File.WriteAllBytesAsync(audio, bytes);
        string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string plan = Path.Combine(directory, "baseline-plan.json");
        string output = Path.Combine(directory, "baseline-result.json");
        async Task WritePlan(string hash, string split = "regression")
        {
            await File.WriteAllBytesAsync(plan, JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1, sourceRevision = new string('a', 40), corpusVersion = "fixture",
                manifestSha256 = new string('b', 64), split,
                recordings = new[] { new { id = "fixture", audioPath = audio,
                    audioSha256 = hash, annotationSha256 = new string('c', 64) } }
            }));
        }
        await WritePlan(digest);
        await RunAsync(plan, output);
        byte[] original = await File.ReadAllBytesAsync(output);
        using var json = JsonDocument.Parse(original);
        var row = json.RootElement.GetProperty("recordings")[0];
        if (row.GetProperty("id").GetString() != "fixture" ||
            row.GetProperty("totalFrames").GetInt64() != PlaybackFormat.SampleRate / 2 ||
            row.GetProperty("audioSha256").GetString() != digest ||
            row.GetProperty("rhythm").GetProperty("HasBeatGrid").GetBoolean() ||
            row.GetProperty("rhythm").GetProperty("RhythmHypotheses").ValueKind != JsonValueKind.Array ||
            row.GetProperty("rhythm").GetProperty("Windows").ValueKind != JsonValueKind.Array ||
            row.GetProperty("rhythm").GetProperty("AnalysisStatus").ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Unexpected production baseline fixture.");
        try
        {
            await RunAsync(plan, output);
            throw new InvalidOperationException("Existing baseline output was overwritten.");
        }
        catch (IOException) { }
        if (!(await File.ReadAllBytesAsync(output)).SequenceEqual(original))
            throw new InvalidOperationException("Existing baseline bytes changed.");

        string failed = Path.Combine(directory, "baseline-failed.json");
        await WritePlan(new string('0', 64));
        try
        {
            await RunAsync(plan, failed);
            throw new InvalidOperationException("An incorrect audio digest was accepted.");
        }
        catch (InvalidDataException) { }
        await WritePlan(digest, "holdout");
        try
        {
            await RunAsync(plan, failed);
            throw new InvalidOperationException("Unfrozen holdout was accepted.");
        }
        catch (InvalidDataException) { }
        if (File.Exists(failed) || Directory.EnumerateFiles(directory, ".baseline-*.tmp").Any())
            throw new InvalidOperationException("Failed baseline published a partial result.");
        Console.WriteLine("OK: portable baseline export, digest, holdout and output ownership.");
    }

    private static string Required(JsonElement element, string property) =>
        element.GetProperty(property).GetString() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException($"Missing {property}.");

    private static string Hash(JsonElement element, string property, int length)
    {
        string value = Required(element, property);
        if (value.Length != length || value.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException($"Invalid {property}.");
        return value;
    }
}
