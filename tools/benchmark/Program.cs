using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

const int rate = PlaybackFormat.SampleRate;
const int blockFrames = PlaybackFormat.BlockFrames;
const int channels = PlaybackFormat.Channels;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string target = args.Length == 0 ? "all" : args[0];
if (args.Length > 1 || target is not ("all" or "tempo" or "equalizer" or "queue" or "analysis" or "archive"))
{
    Console.Error.WriteLine("Usage — LavPulse.Benchmarks [all|tempo|equalizer|queue|analysis|archive]");
    return 2;
}
var version = typeof(TrackWaveform).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
Console.Error.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
Console.Error.WriteLine($"LavPulse {version}");
Console.WriteLine("scenario,repeats,mean_ms,p50_ms,p95_ms,p99_ms,mean_allocated_bytes,gen0,gen1,gen2,peak_process_mib,median_rtf,operations_per_sec,zip_bytes,sha256");
if (target is "all" or "tempo") RunTempo();
if (target is "all" or "equalizer") RunEqualizer();
if (target is "all" or "queue") RunQueue();
if (target is "all" or "analysis") RunAnalysis();
if (target is "all" or "archive") RunArchive();
return 0;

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
        var eq = new MasterEqualizerSource(new RepeatPcm(pcm));
        var profile = EqualizerSettings.Flat.WithEnabled(bands > 0);
        for (int i = 0; i < bands; i++) profile = profile.WithGain(i, (i & 1) == 0 ? 8 : -7);
        eq.Configure(profile);
        eq.Reset();
        Measure($"master-equalizer-{bands}", 512, 4096,
            () => ReadBlock(eq, block), () => Hash<float>(block), inputSeconds: blockFrames / (double)rate);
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
        using var queue = new QueueSource();
        queue.SetFirst(new CachedTrack("Synthetic", path, new TrackWaveform([], 128L * blockFrames, blockFrames)));
        queue.SetRepeatOne(true);
        Measure("pcm-queue-single-deck", 512, 4096,
            () => ReadBlock(queue, block), () => Hash<float>(block), inputSeconds: blockFrames / (double)rate);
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
    foreach (bool diagnostic in new[] { false, true })
    {
        TrackWaveform? result = null;
        Measure(diagnostic ? "pcm-analysis-diagnostic" : "pcm-analysis", 3, 12, () =>
        {
            var source = new RepeatPcm(pcm, rate * seconds);
            result = TrackWaveform.Analyze(source, default, diagnostic ? new TrackRhythmTrace() : null);
        }, () => Hash<long>(result!.Rhythm!.BeatFrames), inputSeconds: seconds);
    }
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
    Console.WriteLine($"{scenario},{repetitions},{elapsed.Average():F6},{median:F6},{Percentile(.95):F6},{Percentile(.99):F6},{allocated / (double)repetitions:F0},{gen0},{gen1},{gen2},{peak:F1},{rtf:F6},{1000 / elapsed.Average():F3},{size},{signature()}");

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
