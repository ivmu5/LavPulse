using Laveyana.Audio.Caching;
using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.Encoded;

public sealed partial class EncodedTrackAnalyzer
{
    private static bool CanAnalyzeInPlace(Stream source)
    {
        if (!source.CanSeek) return false;
        try
        {
            _ = source.Length;
            source.Position = 0;
            return true;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException)
        {
            return false;
        }
    }

    private (TrackWaveform Waveform, TrackAudioInfo? Info) DecodeWaveform(Stream source,
        string extension, PcmOutput? output, TrackWaveform? waveform, CancellationToken token, TrackRhythmTrace? trace = null, bool parallelKey = false)
    {
        extension = extension.ToLowerInvariant();
        bool mp3 = extension == ".mp3";
        bool vorbis = extension is ".ogg" or ".oga";
        long encodedBytes = source.Length;

        (TrackWaveform, TrackAudioInfo?) Record(IMp3SampleDecoder native, string backend)
        {
            using var decoder = new Mp3PcmSource(native);
            int rate = decoder.NativeRate, channels = decoder.NativeChannels;
            string codec = native.Codec ?? extension.TrimStart('.').ToUpperInvariant();
            int bits = native is WaveSampleDecoder wave ? wave.BitsPerSample : 0;
            var result = AnalyzeOrRecord(decoder, output, waveform, token, trace, parallelKey);
            if (trace is not null) trace.Decoder = backend;
            if (!ReferenceEquals(result, waveform)) result = result with { DecoderBackend = backend };
            if (mp3) return (result, null);
            int bitrate = bits > 0 ? (int)((long)rate * channels * bits / 1000)
                : (int)Math.Clamp(Math.Round(encodedBytes * 8d * CanonicalPcmFormat.SampleRate /
                    Math.Max(1, result.TotalFrames) / 1000), 0, int.MaxValue);
            return (result, new TrackAudioInfo(codec, rate, bitrate, vorbis || extension == ".flac",
                channels == 1 ? TrackChannelMode.Mono : TrackChannelMode.Stereo));
        }

        if (extension == ".wav")
            return Record(new WaveSampleDecoder(source), "RIFF/WAVE");

        Exception? platformError = null;
        if (_openPlatformDecoder is not null)
        {
            try
            {
                if (_openPlatformDecoder(source, token) is { } platformDecoder)
                    return Record(platformDecoder, "platform");
            }
            catch (InvalidDataException ex)
            {
                token.ThrowIfCancellationRequested();
                platformError = ex;
                System.Diagnostics.Debug.WriteLine(ex);
                output?.Discard();
            }
            source.Position = 0;
        }

        if (mp3)
        {
            using var managedDecoder = new Mp3PcmSource(source);
            var result = AnalyzeOrRecord(managedDecoder, output, waveform, token, trace, parallelKey);
            if (trace is not null) trace.Decoder = "NLayer";
            if (!ReferenceEquals(result, waveform)) result = result with { DecoderBackend = "NLayer" };
            return (result, null);
        }
        if (vorbis)
            return Record(new VorbisSampleDecoder(source), "NVorbis");
        throw new InvalidDataException("Системный декодер не поддерживает этот аудиофайл.", platformError);
    }

    private static TrackWaveform AnalyzeOrRecord(Mp3PcmSource decoder, PcmOutput? output, TrackWaveform? waveform,
        CancellationToken token, TrackRhythmTrace? trace = null, bool parallelKey = false)
    {
        if (output is null) return TrackWaveform.Analyze(decoder, token, trace, parallelKey);

        long frames = 0;
        using (var pcm = output.Open())
        {
            var recording = PcmCache.Record(decoder, pcm);
            if (waveform is null) return TrackWaveform.Analyze(recording, token, trace, parallelKey);

            var buffer = new float[4096 * CanonicalPcmFormat.Channels];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = recording.Read(buffer);
                if (read == 0) break;
                frames += read;
            }
        }
        token.ThrowIfCancellationRequested();
        if (frames == waveform.TotalFrames) return waveform;

        // A different decoder can produce a different count of padded frames for the same MP3.
        using var recorded = PcmCache.Open(output.Path, frames);
        return TrackWaveform.Analyze(recorded, token, trace, parallelKey);
    }

}
