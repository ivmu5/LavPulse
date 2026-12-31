using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Laveyana.Audio;
using Laveyana.Audio.Playback;
#if LAVPULSE_ENCODED_ANALYSIS
using Laveyana.Audio.Analysis.Encoded;
#endif
#if LAVPULSE_SPLIT_EQUALIZER
using Laveyana.Audio.Processing.Equalizer;
#endif
using Laveyana.LavPulse.Tracks;

const int rate = PlaybackFormat.SampleRate;
const int blockFrames = PlaybackFormat.BlockFrames;
const int channels = PlaybackFormat.Channels;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string target = args.Length == 0 ? "all" : args[0];
if (target == "stress") return QueueLoadBenchmark.Run(args);
if (target == "analysis-memory") return QueueLoadBenchmark.RunMemory(args);
if ((target == "analysis-pair" ? args.Length != 2 : args.Length > 1) || target is not ("all" or "tempo" or "equalizer" or "queue" or "analysis" or "archive" or
    "fft" or "audit" or "crossfade" or "mixer" or "encoded" or "analysis-pair"))
{
    Console.Error.WriteLine("Usage — LavPulse.Benchmarks [all|tempo|equalizer|queue|analysis|archive|fft|audit|crossfade|mixer|encoded|stress|analysis-memory|analysis-pair <path>]");
    return 2;
}
var version = typeof(TrackPreparation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
Console.Error.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
Console.Error.WriteLine($"LavPulse {version}");
Console.WriteLine("scenario,repeats,mean_ms,p50_ms,p95_ms,p99_ms,mean_allocated_bytes,gen0,gen1,gen2,peak_process_mib,median_rtf,operations_per_sec,zip_bytes,sha256,max_ms");
if (target is "all" or "tempo") RunTempo();
if (target is "all" or "equalizer") RunEqualizer();
if (target is "all" or "queue") RunQueue();
if (target is "all" or "analysis") RunAnalysis();
if (target is "all" or "archive") RunArchive();
if (target is "all" or "fft") RunFft();
if (target is "all" or "audit") RunAudit();
if (target is "all" or "crossfade") RunCrossfade();
if (target is "all" or "mixer") RunMixer();
if (target == "encoded") RunEncoded();
if (target == "analysis-pair") RunAnalysisPair(args[1]);
return 0;

static void RunFft()
{
    foreach (int size in new[] { 512, 2048, 4096, 8192 })
    {
        var plan = new RadixTwoFftPlan(size);
        var input = new Complex[size];
        var work = new Complex[size];
        var signal = StereoSignal(size);
        for (int i = 0; i < size; i++)
            input[plan.Reverse(i)] = new Complex(signal[2 * i], signal[2 * i + 1]);
        Measure($"radix2-fft-{size}", 128, 1024, () =>
        {
            input.AsSpan().CopyTo(work);
            plan.Transform(work);
        }, () => Hash<Complex>(work));
    }
}

static void RunAudit()
{
    const int seconds = 120;
    int count = seconds * RhythmAuditFlux.Rate;
    int hop = RhythmAuditFlux.HopFrames;
    var spectrum = new RhythmSpectrumFrame[count];
    var env = new RhythmEnergy[count];
    var random = new Random(291126);
    double phase = 0;
    for (int i = 0; i < count; i++)
    {
        phase += 1d / (i < count / 2 ? 49 : 40);
        float pulse = (float)Math.Exp(-10 * (phase - Math.Floor(phase)));
        float noise = random.NextSingle() * .04f;
        spectrum[i] = new RhythmSpectrumFrame((long)i * hop, pulse, .7f * pulse, .2f * pulse + noise, noise, .5f * pulse);
        env[i] = new RhythmEnergy(pulse, .4f * pulse, .1f * pulse + noise);
    }

    RhythmAuditResult? result = null;
    Measure("diagnostic-audit-decoder", 3, 18,
        () => result = RhythmJointDecoder.Analyze(spectrum, (long)count * hop, default, env, hop),
        () => Hash<long>(new[] { result!.Baseline, result.Joint, result.HybridTempogram, result.Alternative }
            .Concat(result.MetricPaths.Select(path => path.Path))
            .Concat(result.RefinedMetricPaths.Select(path => path.Path))
            .SelectMany(path => path.Beats.Select(beat => beat.Frame).Prepend(path.Beats.LongLength)).ToArray()),
        inputSeconds: seconds);
}

static void RunCrossfade()
{
    var outgoing = StereoSignal(blockFrames);
    var incoming = StereoSignal(blockFrames + 1)[..outgoing.Length];
    var block = new float[outgoing.Length];
    // Resolve the current module or the original Playback type when comparing older checkouts.
    var fadeType = Type.GetType("Laveyana.Audio.Processing.Transitions.HyperbolicFade, Laveyana.Audio.Processing.Transitions")
        ?? typeof(PlaybackFormat).Assembly.GetType("Laveyana.Audio.Playback.HyperbolicFade", throwOnError: true)!;
    const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    var gains = fadeType.GetMethod("Gains", flags)!.CreateDelegate<Func<float, (float Incoming, float Outgoing)>>();
    var method = fadeType.GetMethod("Mix", flags);
    CrossfadeMix mix = method is null ? ScalarMix : method.CreateDelegate<CrossfadeMix>();
    const int fadeLength = 12 * rate;
    int position = 0;
    void Render(float[] output)
    {
        outgoing.AsSpan().CopyTo(output);
        mix(output, incoming, position, fadeLength);
        position = (position + blockFrames) % (fadeLength - blockFrames + 1);
    }
    Measure("hyperbolic-crossfade", 512, 4096, () => Render(block), () =>
    {
        position = 0;
        return HashAudio(Render, block, 4096);
    }, inputSeconds: blockFrames / (double)rate);

    void ScalarMix(Span<float> output, ReadOnlySpan<float> input, int first, int length)
    {
        for (int i = 0; i < output.Length / 2; i++)
        {
            var (enter, leave) = gains((float)(first + i) / (length - 1));
            output[2 * i] = output[2 * i] * leave + input[2 * i] * enter;
            output[2 * i + 1] = output[2 * i + 1] * leave + input[2 * i + 1] * enter;
        }
    }
}

static void RunMixer()
{
    var block = new float[blockFrames * channels];
    var tracks = new[] { 1021, 1019, 1009, 997 }.Select(StereoSignal).ToArray();
    foreach (int decks in new[] { 2, 4 })
    {
        PcmMixer Create() => new(tracks.Take(decks).Select(samples => new PcmInput(new RepeatPcm(samples), .2f)));
        var mixer = Create();
        Measure($"pcm-mixer-{decks}-decks", 512, 4096, () => mixer.Render(block), () =>
        {
            var fresh = Create();
            return HashAudio(buffer => fresh.Render(buffer), block, 4096);
        }, inputSeconds: blockFrames / (double)rate);
    }
}

static void RunTempo()
{
    // Resolve the same entry point on earlier source revisions too.
    var method = typeof(RhythmJointDecoder).GetMethod("TempoPath", BindingFlags.NonPublic | BindingFlags.Static)!;
    var decode = method.CreateDelegate<Func<double[,], CancellationToken, int[]>>();
    int[] path = [];
    foreach (int windows in new[] { 150, 1800 })
    {
        var random = new Random(291126);
        var scores = new double[windows, RhythmJointDecoder.TempoCount];
        for (int w = 0; w < windows; w++)
            for (int bpm = 0; bpm < scores.GetLength(1); bpm++)
                scores[w, bpm] = Math.Exp(-.01 * Math.Pow(bpm - 70 - 12 * Math.Sin(w * .07), 2)) * .16 +
                    random.NextDouble() * .09;
        Measure($"diagnostic-tempo-{windows}", 8, windows == 150 ? 40 : 16,
            () => path = decode(scores, default), () => Hash<int>(path));
    }
}

static void RunEqualizer()
{
    var pcm = StereoSignal(blockFrames);
    var block = new float[blockFrames * channels];
    foreach (int bands in new[] { 0, 1, 6, 10 })
    {
        var profile = EqualizerSettings.Flat.WithEnabled(bands > 0);
        for (int i = 0; i < bands; i++) profile = profile.WithGain(i, (i & 1) == 0 ? 8 : -7);
        MasterEqualizerSource Create()
        {
            var filter = new MasterEqualizerSource(new RepeatPcm(pcm));
            filter.Configure(profile);
            filter.Reset();
            return filter;
        }
        var eq = Create();
        Measure($"master-equalizer-{bands}", 512, 4096,
            () => ReadBlock(eq, block), () =>
            {
                var fresh = Create();
                return HashAudio(buffer => ReadBlock(fresh, buffer), block, 4096);
            }, inputSeconds: blockFrames / (double)rate);
    }
}

static void RunQueue()
{
    string directory = Directory.CreateTempSubdirectory("lavpulse-bench-").FullName;
    try
    {
        string path = Path.Combine(directory, "signal.pcm");
        var pcm = StereoSignal(blockFrames);
        var block = new float[pcm.Length];
        using (var writer = new BinaryWriter(File.Create(path)))
            for (int repeat = 0; repeat < 128; repeat++)
                foreach (float sample in pcm) writer.Write((short)Math.Round(sample * 32767));
        var track = new CachedTrack("Synthetic", path, new TrackWaveform([], 128L * blockFrames, blockFrames));
        QueueSource Create()
        {
            var source = new QueueSource();
            source.SetFirst(track);
            source.SetRepeatOne(true);
            return source;
        }
        using var queue = Create();
        Measure("pcm-queue-single-deck", 512, 4096,
            () => ReadBlock(queue, block), () => Signature(seek: false), inputSeconds: blockFrames / (double)rate);
        int position = 0;
        Measure("pcm-queue-with-seek", 512, 4096,
            () => SeekAndRead(queue, block, ref position), () => Signature(seek: true),
            inputSeconds: blockFrames / (double)rate);

        string Signature(bool seek)
        {
            using var fresh = Create();
            int start = 0;
            return HashAudio(buffer =>
            {
                if (seek) SeekAndRead(fresh, buffer, ref start);
                else ReadBlock(fresh, buffer);
            }, block, 4096);
        }

        void SeekAndRead(QueueSource source, float[] buffer, ref int index)
        {
            index = (index + 8191) % (127 * blockFrames);
            if (!source.TrySeek(track, index)) throw new InvalidOperationException("The benchmark seek was refused.");
            ReadBlock(source, buffer);
        }
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void RunAnalysis()
{
    const int seconds = 30;
    const int clickPeriod = rate / 2;
    var pcm = new float[clickPeriod * channels];
    for (int frame = 0; frame < clickPeriod; frame++)
    {
        double t = frame / (double)rate;
        pcm[2 * frame] = (float)(.7 * Math.Exp(-60 * t) * Math.Sin(Math.Tau * 90 * t));
        pcm[2 * frame + 1] = (float)(.45 * Math.Exp(-40 * t) * Math.Sin(Math.Tau * 740 * t));
    }
    string? baseline = null;
    foreach (bool diagnostic in new[] { false, true })
    {
        TrackWaveform? result = null;
        Measure(diagnostic ? "pcm-analysis-diagnostic" : "pcm-analysis", 3, 12, () =>
        {
            var source = new RepeatPcm(pcm, rate * seconds);
            result = TrackWaveform.Analyze(source, default, diagnostic ? new TrackRhythmTrace() : null);
        }, () => WaveformSignature(result!), inputSeconds: seconds);
        string signature = WaveformSignature(result!);
        if (!diagnostic) baseline = signature;
        else if (baseline != signature)
            throw new InvalidOperationException("Diagnostic analysis changed persisted waveform evidence.");
    }
}

static string WaveformSignature(TrackWaveform waveform) =>
    Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(waveform)));

static void RunAnalysisPair(string path)
{
    path = Path.GetFullPath(path);
    if (!File.Exists(path)) throw new FileNotFoundException("Analysis input not found.", path);
    string directory = Directory.CreateTempSubdirectory("lavpulse-analysis-pair-").FullName;
    try
    {
        var preparation = new TrackPreparation(directory);
        var ordinary = preparation.AnalyzeAsync(path, default).GetAwaiter().GetResult();
        string reference = WaveformSignature(ordinary.Waveform);
        double seconds = ordinary.Waveform.TotalFrames / (double)rate;
        TrackDiagnosticSnapshot? audit = null;
        string StandardSignature() => WaveformSignature(ordinary.Waveform);
        string AuditSignature() => WaveformSignature(audit!.Waveform);
        // Same input, inline analysis and decoder; hashes outside timed loops.
        Measure("encoded-analysis-standard", 1, 5,
            () => ordinary = preparation.AnalyzeAsync(path, default).GetAwaiter().GetResult(),
            StandardSignature, inputSeconds: seconds);
        Measure("encoded-analysis-diagnostic", 1, 5,
            () => audit = preparation.AnalyzeDiagnosticAsync(path, default).GetAwaiter().GetResult(),
            AuditSignature, inputSeconds: seconds);
        if (reference != StandardSignature() || reference != AuditSignature() ||
            System.Text.Json.JsonSerializer.Serialize(ordinary.Info) != System.Text.Json.JsonSerializer.Serialize(audit!.Info) ||
            audit.Trace.StageTimings.Length == 0)
            throw new InvalidOperationException("Analysis modes diverged or diagnostic evidence is absent.");
        Console.Error.WriteLine($"Parity passed; diagnostic spectral frames={audit.Trace.AuditFlux.Count}, timing stages={audit.Trace.StageTimings.Length}");
    }
    finally { Directory.Delete(directory, recursive: true); }
}

static void RunEncoded()
{
    const int seconds = 12;
    const int frames = rate * seconds;
    const int period = rate / 2;
    string directory = Directory.CreateTempSubdirectory("lavpulse-encoded-bench-").FullName;
    try
    {
        string path = Path.Combine(directory, "fixture.wav");
        string staging = Path.Combine(directory, "staging");
        string playbackCache = Path.Combine(directory, "playback");
        // A deterministic, bounded PCM test signal (not a music recording).
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            int length = frames * PlaybackFormat.Pcm16FrameBytes;
            writer.Write("RIFF"u8); writer.Write(36 + length);
            writer.Write("WAVE"u8); writer.Write("fmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)channels); writer.Write(rate);
            writer.Write(rate * PlaybackFormat.Pcm16FrameBytes);
            writer.Write((short)PlaybackFormat.Pcm16FrameBytes); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(length);
            for (int i = 0; i < frames; i++)
            {
                double t = (i % period) / (double)rate;
                writer.Write((short)(20000 * Math.Exp(-60 * t) * Math.Sin(Math.Tau * 90 * t)));
                writer.Write((short)(13000 * Math.Exp(-40 * t) * Math.Sin(Math.Tau * 740 * t)));
            }
        }

        var preparation = new TrackPreparation(playbackCache);
        (TrackWaveform Waveform, TrackAudioInfo? Info) result = default;
        string Signature()
        {
            if (result.Waveform is null || result.Waveform.TotalFrames != frames ||
                result.Info is not { SampleRate: rate } ||
                Directory.EnumerateFiles(directory, "*.pcm", SearchOption.AllDirectories).Any() ||
                (Directory.Exists(staging) && Directory.EnumerateFiles(staging).Any()))
                throw new InvalidOperationException("Encoded analysis changed duration, properties or temporary ownership.");
            // The waveform's timing and decoder backend are JsonIgnore; this
            // checksum compares persisted evidence, not wall-clock measurements.
            return Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                new { result.Waveform, result.Info })));
        }

        Measure("encoded-file-legacy", 2, 12,
            () => result = preparation.AnalyzeAsync(path, default).GetAwaiter().GetResult(),
            Signature, inputSeconds: seconds);

#if LAVPULSE_ENCODED_ANALYSIS
        string reference = Signature();
        var analyzer = new EncodedTrackAnalyzer(staging);
        var direct = TrackFile.FromPath(path);
        var staged = new TrackFile("fixture.wav", async (destination, token) =>
        {
            await using var source = File.OpenRead(path);
            await source.CopyToAsync(destination, token).ConfigureAwait(false);
        });

        void Independent(string name, TrackFile input, bool expectStaging)
        {
            Measure(name, 2, 12,
                () => result = analyzer.AnalyzeAsync(input, default).GetAwaiter().GetResult(),
                Signature, inputSeconds: seconds);
            if (Signature() != reference || Directory.Exists(staging) != expectStaging)
                throw new InvalidOperationException("Independent encoded analysis diverged from Playback or changed staging behavior.");
        }
        Independent("encoded-file-independent", direct, false);
        Independent("encoded-file-staged", staged, true);
#endif
    }
    finally { Directory.Delete(directory, recursive: true); }
}

static void RunArchive()
{
    const int frames = 480 * 18000;
    var random = new Random(291126);
    var scores = new float[240, 401];
    for (int row = 0; row < scores.GetLength(0); row++)
        for (int column = 0; column < scores.GetLength(1); column++)
            scores[row, column] = random.NextSingle();
    var energy = Enumerable.Range(0, frames / 480)
        .Select(_ => new RhythmEnergy(random.NextSingle(), random.NextSingle(), random.NextSingle())).ToArray();
    var trace = new TrackRhythmTrace
    {
        HopFrames = 480, Energy = energy, MinimumBpm = 40, BpmResolution = .5, TempoScores = scores,
        RawTempoScores = scores, PhaseScores = scores, ConfidenceScores = scores, PeriodicityScores = scores
    };
    var source = new TrackDiagnosticSnapshot(new TrackWaveform([], frames, 480), null, trace);
    var report = new TrackIssueReport(new string('A', 64), "Synthetic.wav", "Synthetic", null, "", []);
    using var bytes = new MemoryStream(capacity: 8 * 1024 * 1024);
    Measure("diagnostic-zip", 3, 12, () =>
    {
        bytes.SetLength(0);
        using var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true);
        TrackDiagnosticCsv.WriteAsync(zip, "diagnostics/", report, source, default).GetAwaiter().GetResult();
    }, () =>
    {
        bytes.Position = 0;
        using var zip = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[32 * 1024];
        foreach (var entry in zip.Entries)
        {
            // Informational version is expected to vary between builds.
            if (entry.Name == "metadata.txt") continue;
            using var stream = entry.Open();
            int count;
            while ((count = stream.Read(buffer)) != 0) hash.AppendData(buffer, 0, count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }, archiveSize: () => bytes.Length);
}

static void Measure(string scenario, int warmup, int repetitions, Action operation, Func<string> signature,
    double inputSeconds = 0, Func<long>? archiveSize = null)
{
    for (int i = 0; i < warmup; i++) operation();
    var elapsed = new double[repetitions];
    int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
    long allocated = GC.GetTotalAllocatedBytes(precise: true);
    for (int i = 0; i < elapsed.Length; i++)
    {
        long start = Stopwatch.GetTimestamp();
        operation();
        elapsed[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
    gen0 = GC.CollectionCount(0) - gen0;
    gen1 = GC.CollectionCount(1) - gen1;
    gen2 = GC.CollectionCount(2) - gen2;
    Array.Sort(elapsed);
    double median = Percentile(.5);
    double? rtf = inputSeconds > 0 ? median / (1000 * inputSeconds) : null;
    long? size = archiveSize?.Invoke();
    using var process = Process.GetCurrentProcess();
    double peak = process.PeakWorkingSet64 / 1048576d;
    Console.WriteLine($"{scenario},{repetitions},{elapsed.Average():F6},{median:F6},{Percentile(.95):F6},{Percentile(.99):F6},{allocated / (double)repetitions:F0},{gen0},{gen1},{gen2},{peak:F1},{rtf:F6},{1000 / elapsed.Average():F3},{size},{signature()},{elapsed[^1]:F6}");

    double Percentile(double p) => elapsed[(int)Math.Ceiling(p * elapsed.Length) - 1];
}

static float[] StereoSignal(int frames)
{
    var result = new float[frames * channels];
    for (int i = 0; i < frames; i++)
    {
        result[2 * i] = (float)(.5 * Math.Sin(Math.Tau * 9 * i / frames));
        result[2 * i + 1] = (float)(.4 * Math.Cos(Math.Tau * 31 * i / frames));
    }
    return result;
}

static string Hash<T>(T[] data) where T : unmanaged =>
    Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(data.AsSpan())));

static string HashAudio(Action<float[]> render, float[] block, int repeats)
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (int i = 0; i < repeats; i++)
    {
        render(block);
        hash.AppendData(MemoryMarshal.AsBytes(block.AsSpan()));
    }
    return Convert.ToHexString(hash.GetHashAndReset());
}

static void ReadBlock(IPcmSource source, float[] block)
{
    if (source.Read(block) != blockFrames) throw new InvalidOperationException("Incomplete benchmark block.");
}

sealed class RepeatPcm(float[] data, int totalFrames = int.MaxValue) : IPcmSource
{
    private int _index;
    private int _remaining = totalFrames;
    public int SampleRate => PlaybackFormat.SampleRate;

    public int Read(Span<float> destination)
    {
        int frames = Math.Min(_remaining, destination.Length / PlaybackFormat.Channels);
        Span<float> samples = destination[..(frames * PlaybackFormat.Channels)];
        while (!samples.IsEmpty)
        {
            int count = Math.Min(samples.Length, data.Length - _index);
            data.AsSpan(_index, count).CopyTo(samples);
            samples = samples[count..];
            _index += count;
            if (_index == data.Length) _index = 0;
        }
        _remaining -= frames;
        return frames;
    }
}

delegate void CrossfadeMix(Span<float> output, ReadOnlySpan<float> input, int fadePosition, int fadeLength);
