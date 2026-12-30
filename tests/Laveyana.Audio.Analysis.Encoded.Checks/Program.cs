using Laveyana.Audio;
using Laveyana.Audio.Analysis.Encoded;
using Laveyana.Audio.Decoding;
using Laveyana.Audio.Playback;

string directory = Path.Combine(Path.GetTempPath(), $"lavpulse-encoded-check-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
try
{
    var forbidden = new[] { "Laveyana.Audio.Playback", "Laveyana.Audio.Storage", "Laveyana.Audio.Analysis.Scheduling",
        "Laveyana.LavPulse", "Microsoft.Maui" };
    Require(!typeof(EncodedTrackAnalyzer).Assembly.GetReferencedAssemblies().Any(a =>
        forbidden.Any(name => a.Name == name || a.Name?.StartsWith(name + ".", StringComparison.Ordinal) == true)),
        "Encoded analysis references playback, storage, scheduling or UI.");

    string staging = Path.Combine(directory, "staging");
    var analyzer = new EncodedTrackAnalyzer(staging);
    var unavailable = TrackFile.FromStream("unavailable.flac", () =>
        throw new InvalidOperationException("Unsupported native-only selection was opened."));
    await ExpectAsync<InvalidDataException>(() => analyzer.AnalyzeAsync(unavailable));
    Require(!Directory.Exists(staging), "Unsupported native-only selection created a staging directory.");

    using (var preCanceled = new CancellationTokenSource())
    {
        preCanceled.Cancel();
        var neverOpen = TrackFile.FromStream("cancel.wav", () =>
            throw new InvalidOperationException("Pre-cancelled selection was opened."));
        await ExpectAsync<OperationCanceledException>(() => analyzer.AnalyzeAsync(neverOpen, preCanceled.Token));
        Require(!Directory.Exists(staging), "Pre-cancelled selection created a staging directory.");
    }

    byte[] wave = CreateWave();
    MemoryStream? opened = null;
    var file = TrackFile.FromStream("tone.WAV", () => Task.FromResult<Stream>(opened = new MemoryStream(wave)));
    var result = await analyzer.AnalyzeAsync(file);
    Require(opened is { CanRead: false } && !Directory.Exists(staging), "Seekable source copied or left open.");
    Require(result.Waveform.TotalFrames == 24000 && result.Waveform.DecoderBackend == "RIFF/WAVE" &&
        result.Info is { SampleRate: 48000, BitrateKbps: 1536, ChannelMode: TrackChannelMode.Stereo },
        "Encoded analysis lost duration, backend or native properties.");
    using (var stream = new MemoryStream(wave))
    using (var pcm = AudioDecoder.OpenWave(stream))
    {
        var baseline = TrackWaveform.Analyze(pcm, default);
        Require(result.Waveform.TotalFrames == baseline.TotalFrames &&
            result.Waveform.Points.SequenceEqual(baseline.Points) &&
            (result.Waveform.Rhythm?.BeatFrames ?? []).SequenceEqual(baseline.Rhythm?.BeatFrames ?? []),
            "Encoded analysis changed waveform or grid.");
    }

    var nonseekable = new NonSeekable(wave);
    var streamed = await analyzer.AnalyzeAsync(TrackFile.FromStream("stream.wav", () => Task.FromResult<Stream>(nonseekable)));
    Require(nonseekable.Disposed && streamed.Waveform.Points.SequenceEqual(result.Waveform.Points) &&
        !Directory.EnumerateFiles(staging).Any(), "Non-seekable input leaked or produced a different result.");

    int copies = 0;
    var custom = TrackFile.FromStream("custom.wav", () => throw new InvalidOperationException("Superseded factory used.")) with
    {
        CopyToAsync = async (target, token) => { copies++; await target.WriteAsync(wave, token); }
    };
    var tags = await analyzer.ReadMetadataAsync(custom, default);
    var copied = await analyzer.AnalyzeAsync(custom, parallelKey: true);
    Require(copies == 2 && tags.Title == "custom" && copied.Waveform.Points.SequenceEqual(result.Waveform.Points) &&
        !Directory.EnumerateFiles(staging).Any(), "Custom copy or parallel path changed the contract.");

    using (var canceled = new CancellationTokenSource())
    {
        var blocked = new TrackFile("cancel.wav", async (destination, token) =>
        {
            await destination.WriteAsync(wave.AsMemory(0, 60), token);
            canceled.Cancel();
            token.ThrowIfCancellationRequested();
        });
        await ExpectAsync<OperationCanceledException>(() => analyzer.AnalyzeAsync(blocked, canceled.Token));
        Require(!Directory.EnumerateFiles(staging).Any(), "Cancellation retained staged input.");
    }

    var malformed = new TrackFile("broken.wav", (destination, token) =>
        destination.WriteAsync(wave.AsMemory(0, 60), token).AsTask());
    await ExpectAsync<InvalidDataException>(() => analyzer.AnalyzeAsync(malformed));
    Require(!Directory.EnumerateFiles(staging).Any(), "Malformed input retained staged input.");

    string path = Path.Combine(directory, "prepared.pcm");
    var prepared = await analyzer.PrepareAsync(file, path, tags, result, default);
    Require(ReferenceEquals(prepared.Waveform, result.Waveform) &&
        ReferenceEquals(prepared.Metadata, tags) && prepared.Info == result.Info &&
        new FileInfo(path).Length == 24000L * CanonicalPcmFormat.Pcm16FrameBytes,
        "PCM preparation failed to reuse matching analysis and metadata.");
    await ExpectAsync<IOException>(() => analyzer.PrepareAsync(file, path, tags, result, default));
    Require(File.Exists(path) && new FileInfo(path).Length == 24000L * CanonicalPcmFormat.Pcm16FrameBytes,
        "Failed preparation deleted someone else's output.");
    File.Delete(path);

    var mismatch = (result.Waveform with { TotalFrames = result.Waveform.TotalFrames - 1 }, result.Info);
    var corrected = await analyzer.PrepareAsync(file, path, null, mismatch, default);
    Require(corrected.Waveform.TotalFrames == result.Waveform.TotalFrames &&
        !ReferenceEquals(corrected.Waveform, mismatch.Item1), "Mismatched cached frame count was not reanalyzed.");
    File.Delete(path);

    await ExpectAsync<InvalidDataException>(() => analyzer.PrepareAsync(malformed, path, null, null, default));
    Require(!File.Exists(path) && !Directory.EnumerateFiles(staging).Any(), "Failed preparation retained output.");
    Console.WriteLine("OK: independent encoded analysis, staged inputs, tags, cancellation, PCM ownership and reuse.");
}
finally { Directory.Delete(directory, recursive: true); }

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task ExpectAsync<TException>(Func<Task> run) where TException : Exception
{
    try { await run(); }
    catch (TException) { return; }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static byte[] CreateWave()
{
    const int rate = 48000, channels = 2, frames = 24000, length = frames * channels * sizeof(short);
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
    writer.Write("RIFF"u8); writer.Write(36 + length);
    writer.Write("WAVE"u8); writer.Write("fmt "u8); writer.Write(16);
    writer.Write((short)1); writer.Write((short)channels); writer.Write(rate);
    writer.Write(rate * channels * sizeof(short)); writer.Write((short)(channels * sizeof(short)));
    writer.Write((short)16); writer.Write("data"u8); writer.Write(length);
    for (int i = 0; i < frames; i++)
    {
        short sample = (short)(8000 * Math.Sin(Math.Tau * 440 * i / rate));
        writer.Write(sample); writer.Write(sample);
    }
    writer.Flush();
    return stream.ToArray();
}

sealed class NonSeekable(byte[] data) : Stream
{
    private readonly MemoryStream _source = new(data);
    public bool Disposed { get; private set; }
    public override bool CanRead => !Disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => _source.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => _source.Read(buffer);
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) { Disposed = true; _source.Dispose(); }
        base.Dispose(disposing);
    }
}
