using Laveyana.Audio;
using Laveyana.Audio.Playback;
using Laveyana.Audio.Decoding;

internal static class DecodingChecks
{
    internal static void CheckNativeRate()
    {
        var decoder = new BlockDecoder(2, [[.25f, -.5f, 2, -2], [.75f, -.25f]]);
        using var stereo = new Mp3PcmSource(decoder);
        Span<float> block = stackalloc float[5];
        block[4] = 10;
        Require(stereo.Read(block[..2]) == 1 && block[..2].SequenceEqual([.25f, -.5f]),
            "Native-rate reading changed stereo samples.");
        Require(stereo.Read(block) == 2 && block.SequenceEqual([1, -1, .75f, -.25f, 10]),
            "Native-rate reading lost a frame across a decoder block boundary.");
        Require(stereo.Read(block) == 0 && stereo.Read(block) == 0 && decoder.Reads == 3,
            "Native-rate reading did not stop at the end of the stream.");

        using var mono = new Mp3PcmSource(new BlockDecoder(1, [[-.75f], [2]]));
        Require(mono.Read(block[..4]) == 2 && block[..4].SequenceEqual([-.75f, -.75f, 1, 1]),
            "Native-rate mono samples were not copied into both channels.");
    }

    internal static void CheckDecoderContracts()
    {
        float[] samples=Enumerable.Range(0,64).Select(i=>(i%8) switch
        {
            0=>float.NaN,1=>float.PositiveInfinity,2=>float.NegativeInfinity,
            3=>2f,4=>-2f,_=>i/64f
        }).ToArray();
        using(var source=new Mp3PcmSource(new BlockDecoder(2,[samples])))
        {
            var output=new float[samples.Length+1];
            output[^1]=10;
            Require(source.Read(output)==samples.Length/2&&
                output[..samples.Length].SequenceEqual(samples.Select(v=>float.IsFinite(v)?Math.Clamp(v,-1,1):0))&&
                output[^1]==10,"Native normalization or unused buffer tail changed.");
        }
        var throwing=new MetadataFailureDecoder();
        try { using var invalid=new Mp3PcmSource(throwing);throw new InvalidOperationException("Invalid decoder constructed."); }
        catch(IOException) { }
        Require(throwing.Disposals==1,"Decoder constructor failure leaked native resources.");
        var decoder=new BlockDecoder(1,[[.25f,.5f]],44100);
        var resampled=new Mp3PcmSource(decoder);
        Require(resampled.Read([])==0&&resampled.Read(new float[1])==0&&decoder.Reads==0,
            "Empty resampler read consumed decoder frames.");
        Require(resampled.Read(new float[8])==3,"Resampler lost a final fractional frame.");
        resampled.Dispose();
        resampled.Dispose();
        Require(decoder.Disposals==1,"Decoder disposed more than once.");
        try { resampled.Read(new float[2]);throw new InvalidOperationException("Disposed decoder accepted read."); }
        catch(ObjectDisposedException) { }
        float[] tooSmall=[7];
        try { Pcm16.Decode([1,2],tooSmall);throw new InvalidOperationException("Short PCM destination accepted."); }
        catch(ArgumentException) { }
        Require(tooSmall[0]==7,"PCM decoding wrote before validating destination.");
        // RIFF PCM8 mono with one odd-sized data byte and mandatory padding.
        byte[] wav=new byte[46];
        using(var memory=new MemoryStream(wav))
        using(var writer=new BinaryWriter(memory))
        {
            writer.Write("RIFF"u8);writer.Write(38);writer.Write("WAVEfmt "u8);
            writer.Write(16);writer.Write((short)1);writer.Write((short)1);
            writer.Write(48000);writer.Write(48000);writer.Write((short)1);writer.Write((short)8);
            writer.Write("data"u8);writer.Write(1);writer.Write((byte)160);writer.Write((byte)0);
        }
        using(var valid=new WaveSampleDecoder(new MemoryStream(wav)))
        {
            float[] value=new float[1];
            Require(valid.ReadSamples(value)==1&&value[0]==.25f,"Padded PCM8 data was rejected.");
        }
        Array.Resize(ref wav,45);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4),37);
        try { using var invalid=new WaveSampleDecoder(new MemoryStream(wav));throw new InvalidOperationException("Unpadded odd WAV chunk accepted."); }
        catch(InvalidDataException) { }
        Console.WriteLine("OK: decoder empty reads, disposal, PCM validation and RIFF padding.");
    }

    internal static void CheckPcm16Conversion()
    {
        // Cover all signed values and a non-vector-sized tail.
        var pcm = new short[ushort.MaxValue + 4];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = unchecked((short)(i + short.MinValue));
        var samples = new float[pcm.Length + 1];
        Array.Fill(samples, 2f);
        Pcm16.Decode(pcm, samples);
        for (int i = 0; i < pcm.Length; i++)
        {
            Require(samples[i] == pcm[i] / 32768f, "PCM16 conversion changed a sample.");
        }
        Require(samples[^1] == 2f, "PCM16 conversion wrote past the decoded samples.");

        // Exercise rounding midpoints, normalized extremes, non-finite samples and a partial vector.
        var input = new float[3 * pcm.Length + 5];
        for (int i = 0; i < pcm.Length; i++)
        {
            float midpoint = (pcm[i] + .5f) / short.MaxValue;
            input[i * 3] = MathF.BitDecrement(midpoint);
            input[i * 3 + 1] = midpoint;
            input[i * 3 + 2] = MathF.BitIncrement(midpoint);
        }
        new[] { -1f, 1f, float.NaN, float.NegativeInfinity, float.PositiveInfinity }.CopyTo(input, 128);
        var encoded = new short[input.Length + 1];
        encoded[^1] = 123;
        Pcm16.Encode(input, encoded);
        for (int i = 0; i < input.Length; i++)
        {
            float sample = input[i];
            short expected = !float.IsFinite(sample) ? (short)0 : sample <= -1f ? short.MinValue :
                sample >= 1f ? short.MaxValue : (short)MathF.Round(sample * short.MaxValue);
            Require(encoded[i] == expected, "PCM16 encoding changed the scalar rounding or clipping rule.");
        }
        Require(encoded[^1] == 123, "PCM16 encoding wrote past the input samples.");
    }

    private sealed class MetadataFailureDecoder : IMp3SampleDecoder
    {
        public int Channels=>throw new IOException("metadata failure");
        public int SampleRate=>48000;
        public int Disposals{get;private set;}
        public int ReadSamples(float[] destination)=>0;
        public void Dispose()=>Disposals++;
    }

    internal sealed class BlockDecoder(int channels, float[][] blocks,int sampleRate=CanonicalPcmFormat.SampleRate) : IMp3SampleDecoder
    {
        public int Channels => channels;
        public int SampleRate => sampleRate;
        public int Reads { get; private set; }
        public int Disposals { get; private set; }

        public int ReadSamples(float[] destination)
        {
            int block = Reads++;
            if (block >= blocks.Length) return 0;
            blocks[block].CopyTo(destination, 0);
            return blocks[block].Length;
        }

        public void Dispose() => Disposals++;
    }

    internal static void CheckPublicEntryPoint()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("RIFF"u8); writer.Write(40); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(48000); writer.Write(96000); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(4); writer.Write((short)8192); writer.Write((short)-16384);
        }
        stream.Position = 0;
        using var source = AudioDecoder.OpenWave(stream);
        float[] output = new float[5];
        output[4] = 9;
        Require(source.NativeRate == 48000 && source.NativeChannels == 1 &&
            source.SampleRate == CanonicalPcmFormat.SampleRate &&
            source.Read(output) == 2 && output.SequenceEqual([.25f,.25f,-.5f,-.5f,9f]) &&
            source.Read(output) == 0, "Public WAV entry point changed PCM or frame contract.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
