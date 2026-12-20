using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Caching;

internal static partial class CachingChecks
{
    internal static void CheckCursorContracts()
    {
        Require(new DeckCursor(10,-1).Position==0&&new DeckCursor(10,12).Position==10,
            "Initial cursor position bypassed seek bounds.");
        try { _=new DeckCursor(-1,0);throw new InvalidOperationException("Negative cursor length accepted."); }
        catch(ArgumentOutOfRangeException) { }
    }

    internal static void CheckTruncatedRead(string directory)
    {
        string path = Path.Combine(directory,"truncated-stress.pcm");
        File.WriteAllBytes(path,[0,0,0,0]);
        using (var source = new CachedPcmSource(path,new DeckCursor(2,0)))
        {
            Require(source.Read(new float[2]) == 1,"First valid cache frame was lost.");
            try { source.Read(new float[2]); throw new Exception("Truncated PCM silently accepted."); }
            catch (EndOfStreamException) { }
            Require(source.LastReadFrames == 0,"Failed cache read retained stale frame count.");
            source.Dispose();
            try { source.Read(new float[2]); throw new Exception("Disposed PCM reader accepted a read."); }
            catch (ObjectDisposedException) { }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal static partial class CachingChecks
{
    internal static async Task CheckPublicContractAsync(string directory)
    {
        float[] input = [.25f, -.5f, 1, -1, 0, .5f];
        var original = new FixtureSource(input);
        using var output = new MemoryStream();
        IPcmSource recording = PcmCache.Record(original, output);
        var block = new float[4];
        Require(recording.Read([]) == 0 && original.Reads == 0, "Empty cache recording consumed input.");
        Expect<ArgumentException>(() => recording.Read(new float[1]));
        Require(original.Reads == 0, "A partial destination consumed input.");
        Require(recording.Read(block) == 2 && block.SequenceEqual(input.Take(4)),
            "Recording changed the first input block.");
        block[2] = 9;
        block[3] = 9;
        Require(recording.Read(block) == 1 && block.SequenceEqual([0f,.5f,9f,9f]) &&
            recording.Read(block) == 0, "Recording changed a partial block or its tail.");

        byte[] expected = [0x00,0x20,0x00,0xc0,0xff,0x7f,0x00,0x80,0x00,0x00,0x00,0x40];
        Require(output.CanWrite && output.ToArray().SequenceEqual(expected),
            "Recording changed the signed little-endian PCM16 cache bytes.");
        Expect<ArgumentException>(() => PcmCache.Record(new FixtureSource(input, 44100), output));
        using var unwritable = new MemoryStream(Array.Empty<byte>(), writable: false);
        Expect<ArgumentException>(() => PcmCache.Record(original, unwritable));
        long written = output.Length;
        var bad = PcmCache.Record(new InvalidSource(), output);
        Expect<InvalidDataException>(() => bad.Read(block));
        Require(output.Length == written, "Invalid source count partially wrote the cache.");

        string path = Path.Combine(directory, "public-cache.pcm");
        await File.WriteAllBytesAsync(path, expected);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (bool prefetch in new[] { false, true })
        {
            using var reader = PcmCache.Open(path, 3, start: -5, prefetch: prefetch);
            Require(reader.SampleRate == CanonicalPcmFormat.SampleRate && reader.Length == 3 && reader.Position == 0,
                "Reader changed the declared format or start position.");
            Expect<ArgumentOutOfRangeException>(() => reader.ReadyFor(-1, 1));
            Expect<ArgumentOutOfRangeException>(() => reader.ReadyFor(CanonicalPcmFormat.BlockFrames + 1, 1));
            Expect<ArgumentOutOfRangeException>(() => reader.ReadyFor(1, double.NaN));
            Expect<ArgumentOutOfRangeException>(() => reader.ReadAtRate(block, 1.5));
            Expect<ArgumentException>(() => reader.Read(new float[1]));
            Require(reader.Position == 0, "An invalid operation advanced the reader.");
            await WaitForPrefetch(() => reader.ReadyFor(2, 1), timeout.Token);
            Require(reader.Read(block) == 2 && reader.Position == 2 && reader.LastReadFrames == 2 && !reader.Starved &&
                block.SequenceEqual([.25f,-.5f,32767f / 32768,-1f]),
                "Recorded PCM round trip changed samples or transport.");
            reader.Seek(1);
            Require(reader.Position == 1 && reader.RemainingAtRate(1) == 2, "Public seek did not publish its new frame.");
            await WaitForPrefetch(() => reader.ReadyFor(2, 1), timeout.Token);
            Require(reader.Read(block) == 2 && block.SequenceEqual([32767f / 32768,-1f,0f,.5f]),
                "Public seek did not return the requested cached frames.");
            reader.Seek(100);
            Require(reader.Position == 3 && reader.RemainingAtRate(1) == 0 && reader.Read(block) == 0 && !reader.Starved,
                "EOF and starvation were not distinguished.");
            reader.Dispose();
            Expect<ObjectDisposedException>(() => reader.Read(block));
            Expect<ObjectDisposedException>(() => reader.Seek(0));
        }

        Expect<ArgumentOutOfRangeException>(() => PcmCache.Open(path, -1));
        Expect<ArgumentOutOfRangeException>(() => PcmCache.Open(path, long.MaxValue));
        Console.WriteLine("OK: public PCM recording, cache bytes, seek, bounds, EOF and ownership.");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class FixtureSource(float[] input, int rate = CanonicalPcmFormat.SampleRate) : IPcmSource
    {
        private int _offset;
        internal int Reads;
        public int SampleRate => rate;
        public int Read(Span<float> destination)
        {
            Reads++;
            int count = Math.Min(destination.Length, input.Length - _offset) & ~1;
            input.AsSpan(_offset, count).CopyTo(destination);
            _offset += count;
            return count / 2;
        }
    }

    private sealed class InvalidSource : IPcmSource
    {
        public int SampleRate => CanonicalPcmFormat.SampleRate;
        public int Read(Span<float> destination) => destination.Length;
    }
}
