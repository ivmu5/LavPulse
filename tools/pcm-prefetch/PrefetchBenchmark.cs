using System.Diagnostics;
using System.Security.Cryptography;

namespace Laveyana.LavPulse.Research;

internal static class PrefetchBenchmark
{
    private const int Rate = 48000;
    private const int Block = 1024;
    private const int Page = 240;

    public static async Task RunAsync(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("Usage: --bench <depth-ms-or-0> <decks> <blocks> <stall-ms>");
        int depth = int.Parse(args[1]), decks = int.Parse(args[2]), blocks = int.Parse(args[3]), stall = int.Parse(args[4]);
        ArgumentOutOfRangeException.ThrowIfLessThan(decks, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decks, 4);
        ArgumentOutOfRangeException.ThrowIfLessThan(blocks, 128);
        ArgumentOutOfRangeException.ThrowIfNegative(stall);
        if (depth is not (0 or 20 or 50 or 100 or 250 or 500 or 1000))
            throw new ArgumentOutOfRangeException(nameof(depth));

        // Model one blocking input stall about every two seconds per deck,
        // at independent phases. The same indexed PCM is presented either way.
        const int extra = Rate * 2;
        var pcm = new byte[checked((blocks * Block + extra) * PcmPrefetch.FrameBytes)];
        new Random(19237).NextBytes(pcm);
        int slots = depth / 5;
        var inputs = new StalledInput[decks];
        var prefetch = new PcmPrefetch?[decks];
        var buffers = new byte[decks][];
        var durations = new long[blocks];
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(30d, blocks * Block * 2d / Rate)));
        int starved = 0, missingFrames = 0, deadline = 0;
        long allocated = 0;
        long budget = Stopwatch.Frequency * Block / Rate;
        try
        {
            for (int deck = 0; deck < decks; deck++)
            {
                inputs[deck] = new StalledInput(pcm, stall, deck * Rate / 4);
                buffers[deck] = new byte[Block * PcmPrefetch.FrameBytes];
                if (slots > 0) prefetch[deck] = new PcmPrefetch(inputs[deck], pcm.Length / PcmPrefetch.FrameBytes, Page, slots);
            }

            while (prefetch.Any(x => x is not null && x.BufferedSlots < slots))
                await Task.Delay(1, timeout.Token);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < blocks; i++)
            {
                long target = start + budget * i;
                var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), target);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, timeout.Token);
                long before = Stopwatch.GetTimestamp();
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                for (int deck = 0; deck < decks; deck++)
                {
                    var block = buffers[deck];
                    if (prefetch[deck] is { } source)
                    {
                        var r = source.Read(block);
                        if (r.Status == PrefetchStatus.Starved) starved++;
                        missingFrames += Block - r.Frames;
                    }
                    else
                    {
                        inputs[deck].ReadExactly(block);
                    }
                }
                allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
                long elapsed = Stopwatch.GetTimestamp() - before;
                durations[i] = elapsed;
                if (elapsed > budget) deadline++;
                foreach (byte[] buffer in buffers) sha.AppendData(buffer);
            }
        }
        finally
        {
            for (int deck = 0; deck < decks; deck++)
            {
                if (prefetch[deck] is { } source) await source.DisposeAsync();
                else inputs[deck]?.Dispose();
            }
        }

        Array.Sort(durations);
        double Ms(double quantile) => durations[(int)Math.Ceiling(blocks * quantile) - 1] * 1000d / Stopwatch.Frequency;
        Console.WriteLine("depth_ms,decks,blocks,stall_ms,reserved_pcm_bytes,starved_deck_reads,missing_frames,late_blocks,bytes_per_block,p50_ms,p95_ms,p99_ms,p99_9_ms,max_ms,sha256");
        Console.WriteLine(FormattableString.Invariant(
            $"{depth},{decks},{blocks},{stall},{decks * slots * Page * PcmPrefetch.FrameBytes},{starved},{missingFrames},{deadline},{allocated / (double)blocks:F2},{Ms(.50):F4},{Ms(.95):F4},{Ms(.99):F4},{Ms(.999):F4},{Ms(1):F4},{Convert.ToHexString(sha.GetHashAndReset())}"));
    }

    private sealed class StalledInput(byte[] pcm, int stall, int phaseFrames) : MemoryStream(pcm)
    {
        private const int CycleBytes = 2 * Rate * PcmPrefetch.FrameBytes;
        private long _nextStall = (Rate + phaseFrames) * PcmPrefetch.FrameBytes;

        private bool ShouldStall(int bytes)
        {
            if (stall == 0 || Position + bytes <= _nextStall) return false;
            _nextStall += CycleBytes;
            return true;
        }

        public override int Read(Span<byte> buffer)
        {
            if (ShouldStall(buffer.Length)) Thread.Sleep(stall);
            return base.Read(buffer);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (ShouldStall(buffer.Length)) await Task.Delay(stall, cancellationToken);
            return base.Read(buffer.Span);
        }
    }
}
