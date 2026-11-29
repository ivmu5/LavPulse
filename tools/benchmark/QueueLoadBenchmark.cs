using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;

internal static class QueueLoadBenchmark
{
    private const int Rate = PlaybackFormat.SampleRate;
    private const int Block = PlaybackFormat.BlockFrames;
    private const int Channels = PlaybackFormat.Channels;
    private const int TrackFrames = 240 * Block;

    public static int Run(string[] args)
    {
        if (args.Length != 4 || !int.TryParse(args[1], out int blocks) || blocks is < 1024 or > 1_000_000 ||
            !int.TryParse(args[2], out int analyzers) || analyzers is < 0 or > 8 ||
            !int.TryParse(args[3], out int exports) || exports is < 0 or > 1)
        {
            Console.Error.WriteLine("Usage — stress <blocks:1024..1000000> <analyzers:0..8> <exporters:0..1>");
            return 2;
        }

        string directory = Directory.CreateTempSubdirectory("lavpulse-queue-workload-").FullName;
        try { RunQueue(directory, blocks, analyzers, exports); }
        finally { Directory.Delete(directory, recursive: true); }
        return 0;
    }

    private static void RunQueue(string directory, int blocks, int analyzers, int exports)
    {
        var first = CreateTrack(directory, 0);
        var second = CreateTrack(directory, 1);
        using var queue = new QueueSource();
        queue.SetFirst(first);
        queue.SetAutoMix(false);
        queue.SetCrossfadeDuration(300);
        var signal = AnalysisSignal();
        using var cancellation = new CancellationTokenSource();
        using var ready = new CountdownEvent(analyzers + exports);
        int analyses = 0, archives = 0;
        var workers = Enumerable.Range(0, analyzers).Select(_ => Start(() =>
        {
            TrackWaveform.Analyze(new RepeatSignal(signal, Rate * 20), cancellation.Token);
            Interlocked.Increment(ref analyses);
        })).ToList();
        if (exports > 0)
        {
            workers.Add(Start(() =>
            {
                Export(directory, cancellation.Token);
                Interlocked.Increment(ref archives);
            }));
        }

        var buffer = new float[Block * Channels];
        var durations = new long[blocks];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long renderBytes = 0, controlBytes = 0;
        int late = 0;
        ready.Wait();
        long budget = Stopwatch.Frequency * Block / Rate;
        var timer = Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < blocks; i++)
            {
                long initial = GC.GetAllocatedBytesForCurrentThread();
                var track = queue.Snapshot.Current!.Value.Track;
                if (i % 64 == 0)
                {
                    if (!queue.SetNext(ReferenceEquals(track, first) ? second : first) || !queue.RequestMix())
                        throw new InvalidOperationException("Could not arm a synthetic transition.");
                }
                else if (i % 64 == 37 && !queue.TrySeek(track, (i * 313L) % (TrackFrames - 100 * Block)))
                    throw new InvalidOperationException("Could not seek the synthetic track.");
                long before = GC.GetAllocatedBytesForCurrentThread();
                controlBytes += before - initial;
                long start = Stopwatch.GetTimestamp();
                int rendered = queue.Read(buffer);
                long elapsed = Stopwatch.GetTimestamp() - start;
                renderBytes += GC.GetAllocatedBytesForCurrentThread() - before;
                if (rendered != Block) throw new InvalidOperationException("Unexpected end of the synthetic PCM.");
                durations[i] = elapsed;
                if (elapsed > budget) late++;
                hash.AppendData(MemoryMarshal.AsBytes(buffer.AsSpan()));
            }
        }
        finally
        {
            timer.Stop();
            cancellation.Cancel();
            Task.WaitAll(workers.ToArray());
        }

        Array.Sort(durations);
        using var process = Process.GetCurrentProcess();
        Console.WriteLine("blocks,pcm_minutes,wall_seconds,analyzers,exporters,analyses,archives,bytes_per_read,control_bytes_per_block,late,p50_us,p95_us,p99_us,p99_9_us,max_us,peak_mib,sha256");
        Console.WriteLine(FormattableString.Invariant(
            $"{blocks},{blocks * (double)Block / Rate / 60:F3},{timer.Elapsed.TotalSeconds:F3},{analyzers},{exports},{analyses},{archives},{renderBytes / (double)blocks:F3},{controlBytes / (double)blocks:F3},{late},{Us(.5):F3},{Us(.95):F3},{Us(.99):F3},{Us(.999):F3},{Us(1):F3},{process.PeakWorkingSet64 / 1048576d:F2},{Convert.ToHexString(hash.GetHashAndReset())}"));
        double Us(double p) => durations[(int)Math.Ceiling(p * blocks) - 1] * 1e6 / Stopwatch.Frequency;

        Task Start(Action work) => Task.Factory.StartNew(() =>
        {
            ready.Signal();
            while (!cancellation.IsCancellationRequested)
            {
                try { work(); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public static int RunMemory(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out int workers) || workers is < 1 or > 8 ||
            args[2] is not ("standard" or "audit"))
        {
            Console.Error.WriteLine("Usage — analysis-memory <workers:1..8> <standard|audit>");
            return 2;
        }
        bool audit = args[2] == "audit";
        var signal = AnalysisSignal();
        using var ready = new CountdownEvent(workers);
        using var start = new ManualResetEventSlim();
        long checksum = 0;
        var jobs = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
        {
            ready.Signal();
            start.Wait();
            TrackRhythmTrace? trace = audit ? new() : null;
            var wave = TrackWaveform.Analyze(new RepeatSignal(signal, Rate * 120), default, trace);
            Interlocked.Add(ref checksum, wave.TotalFrames + wave.Rhythm!.BeatFrames.Length + (trace?.Energy?.Count ?? 0));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        ready.Wait();
        using var process = Process.GetCurrentProcess();
        long liveBefore = GC.GetTotalMemory(forceFullCollection: true);
        long startRss = process.WorkingSet64;
        long startAllocations = GC.GetTotalAllocatedBytes(precise: true);
        var timer = Stopwatch.StartNew();
        start.Set();
        Task.WaitAll(jobs);
        timer.Stop();
        long allocations = GC.GetTotalAllocatedBytes(precise: true) - startAllocations;
        process.Refresh();
        long peak = process.PeakWorkingSet64;
        long beforeCollection = process.WorkingSet64;
        long liveAfter = GC.GetTotalMemory(forceFullCollection: true);
        process.Refresh();
        Console.WriteLine("workers,mode,wall_ms,tracks_per_second,allocation_mib,live_before_mib,live_after_mib,start_rss_mib,peak_rss_mib,rss_before_gc_mib,rss_after_gc_mib,checksum");
        Console.WriteLine(FormattableString.Invariant(
            $"{workers},{args[2]},{timer.Elapsed.TotalMilliseconds:F1},{workers / timer.Elapsed.TotalSeconds:F2},{MiB(allocations):F2},{MiB(liveBefore):F2},{MiB(liveAfter):F2},{MiB(startRss):F2},{MiB(peak):F2},{MiB(beforeCollection):F2},{MiB(process.WorkingSet64):F2},{checksum}"));
        return 0;

        static double MiB(long bytes) => bytes / 1048576d;
    }

    private static CachedTrack CreateTrack(string directory, int id)
    {
        string path = Path.Combine(directory, $"tone-{id}.pcm");
        using var writer = new BinaryWriter(File.Create(path));
        for (int i = 0; i < TrackFrames; i++)
        {
            writer.Write((short)(((17 + id * 4) * i % 3001) - 1500));
            writer.Write((short)(((19 + id * 10) * i % 2999) - 1499));
        }
        return new CachedTrack($"Synthetic {id}", path, new TrackWaveform([], TrackFrames, Block));
    }

    private static float[] AnalysisSignal()
    {
        var signal = new float[Rate];
        for (int i = 0; i < signal.Length / Channels; i++)
        {
            double t = i / (double)Rate;
            signal[i * Channels] = (float)(Math.Exp(-40 * t) * Math.Sin(75 * Math.Tau * t));
            signal[i * Channels + 1] = (float)(.7 * Math.Exp(-45 * t) * Math.Cos(330 * Math.Tau * t));
        }
        return signal;
    }

    private static void Export(string directory, CancellationToken token)
    {
        int hop = Rate / 100;
        var energy = new RhythmEnergy[120 * 100];
        for (int i = 0; i < energy.Length; i++)
            energy[i] = new((i % 97) / 97f, (i % 13) / 13f, (i % 17) / 17f);
        var trace = new TrackRhythmTrace { HopFrames = hop, Energy = energy };
        var data = new TrackDiagnosticSnapshot(new TrackWaveform([], energy.Length * hop, hop), null, trace);
        var report = new TrackIssueReport(new string('A', 64), "Synthetic.wav", "Synthetic", null, "", []);
        using var file = File.Create(Path.Combine(directory, "stress-export.zip"));
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        TrackDiagnosticCsv.WriteAsync(zip, "diagnostics/", report, data, token).GetAwaiter().GetResult();
    }

    private sealed class RepeatSignal(float[] source, int length) : IPcmSource
    {
        private int _offset, _remaining = length;
        public int SampleRate => Rate;
        public int Read(Span<float> destination)
        {
            int count = Math.Min(_remaining, destination.Length / Channels);
            for (int i = 0; i < count * Channels; i++)
            {
                destination[i] = source[_offset++];
                if (_offset == source.Length) _offset = 0;
            }
            _remaining -= count;
            return count;
        }
    }
}
