using Laveyana.Audio.Analysis.Loudness;
using Laveyana.Audio.Analysis.Tonality;
using Laveyana.Audio.Analysis.Waveform;
using System.Numerics;

namespace Laveyana.Audio.Playback;

public sealed record TrackWaveform(IReadOnlyList<WaveformPoint> Points, long TotalFrames, int FramesPerPoint)
{
    /// <summary>Estimated musical rhythm and detected transients, produced by the analysis pass.</summary>
    public TrackBeatGrid? Rhythm { get; init; }
    public TrackMusicalKey? MusicalKey { get; init; }
    public TrackMusicProfile? MusicProfile { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public TrackAnalysisTiming? Timing { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DecoderBackend { get; init; }

    /// <summary>Reads normalized interleaved stereo PCM at 48 kHz and reduces it to a bounded set of display points.
    /// Nonfinite samples become zero and samples outside [-1,1] are clamped.</summary>
    public static TrackWaveform Analyze(IPcmSource source, CancellationToken token) =>
        Analyze(source, token, null);

    /// <summary>Analyze offline PCM using an optional independent key/loudness worker.
    /// The caller must own any extra compute budget; the source remains caller-owned.</summary>
    public static TrackWaveform Analyze(IPcmSource source, CancellationToken token, bool parallelKey) =>
        Analyze(source, token, null, parallelKey);

    internal static TrackWaveform Analyze(IPcmSource source, CancellationToken token, TrackRhythmTrace? trace,
        bool parallelKey = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        // All cached frame coordinates and rhythm/profile calculations use the
        // playback rate. Reject an incompatible custom source instead of
        // producing silently mis-scaled BPM and timestamps.
        if (source.SampleRate != CanonicalPcmFormat.SampleRate)
            throw new ArgumentException("Analysis requires 48 kHz stereo PCM.", nameof(source));
        using var pipeline = parallelKey ? new ParallelKeyAnalysis(source.SampleRate, token) : null;
        try
        {
            return AnalyzeCore(source, pipeline?.Token ?? token, trace, pipeline);
        }
        catch (OperationCanceledException) when (pipeline is not null && !token.IsCancellationRequested)
        {
            // The consumer may have cancelled the producer because it failed.
            // Await its original exception instead of reporting a user cancellation.
            pipeline.Join();
            throw;
        }
    }

    private static TrackWaveform AnalyzeCore(IPcmSource source, CancellationToken token,
        TrackRhythmTrace? trace, ParallelKeyAnalysis? pipeline)
    {
        const int channels = CanonicalPcmFormat.Channels;
        var filter = new WaveformBandFilter(source.SampleRate);
        var envelope = new WaveformEnvelopeBuilder(source.SampleRate);
        var pcm = new float[4096 * channels];
        // Rhythm uses 10 ms energy windows even when the 25 Hz display waveform is reduced.
        // Keep this envelope only during analysis; the persisted result contains beat/onset positions.
        int rhythmHopFrames = Math.Max(1, source.SampleRate / 100);
        int framesInRhythmHop = 0;
        Vector4 rhythmSum = Vector4.Zero;
        var rhythmEnergy = new List<RhythmEnergy>();
        var spectralFlux = new RhythmSpectralFlux();
        var auditFlux = trace is null ? null : new RhythmAuditFlux();
        long auditTicks = 0, readTicks = 0, normalizationTicks = 0, spectralTicks = 0,
            loudnessTicks = 0, keyOrQueueTicks = 0, waveformTicks = 0;
        bool detailed = trace is not null;
        static long Stamp(bool enabled) => enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        static double Milliseconds(long ticks) => ticks * 1000d / System.Diagnostics.Stopwatch.Frequency;
        long totalFrames = 0;
        var key = pipeline is null ? new MusicalKeyAnalyzer(source.SampleRate) : null;
        var loudness = pipeline is null && source.SampleRate == CanonicalPcmFormat.SampleRate
            ? new TrackLoudnessAnalyzer() : null;
        var watch = System.Diagnostics.Stopwatch.StartNew();

        while (true)
        {
            token.ThrowIfCancellationRequested();
            long stage = Stamp(detailed);
            int frames = source.Read(pcm);
            if (detailed) readTicks += Stamp(true) - stage;
            token.ThrowIfCancellationRequested();
            if (frames == 0)
            {
                break;
            }

            if ((uint)frames > (uint)(pcm.Length / channels))
                throw new InvalidDataException("Аудиоисточник вернул некорректное количество кадров.");
            totalFrames += frames;
            // Custom PCM sources can bypass decoder validation. Prevent one
            // nonfinite sample from poisoning both recursive band filters.
            var block = pcm.AsSpan(0, frames * channels);
            stage = Stamp(detailed);
            PcmNormalization.Copy(block,block);
            if (detailed) normalizationTicks += Stamp(true) - stage;
            stage = Stamp(detailed);
            spectralFlux.Add(block, token);
            if (detailed) spectralTicks += Stamp(true) - stage;
            if (auditFlux is not null)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                auditFlux.Add(block, token);
                auditTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
            }
            stage = Stamp(detailed);
            loudness?.Add(block);
            if (detailed) loudnessTicks += Stamp(true) - stage;
            stage = Stamp(detailed);
            if (pipeline is null) key!.Add(block, token);
            else pipeline.Submit(block);
            if (detailed) keyOrQueueTicks += Stamp(true) - stage;
            stage = Stamp(detailed);
            int offset = 0;
            while (offset < frames)
            {
                int count = Math.Min(frames - offset, envelope.FramesRemaining);
                Vector4 peak = Vector4.Zero;
                int end = (offset + count) * channels;
                for (int sample = offset * channels; sample < end; sample += channels)
                {
                    var bands = filter.Process(pcm[sample], pcm[sample + 1]);
                    peak = Vector4.Max(peak, bands);
                    rhythmSum += bands;
                    if (++framesInRhythmHop == rhythmHopFrames)
                    {
                        float inverse = 1f / framesInRhythmHop;
                        rhythmEnergy.Add(new RhythmEnergy(rhythmSum.Y * inverse, rhythmSum.Z * inverse,
                            rhythmSum.W * inverse));
                        rhythmSum = Vector4.Zero;
                        framesInRhythmHop = 0;
                    }
                }
                offset += count;
                envelope.AppendPeak(peak, count);
            }
            if (detailed) waveformTicks += Stamp(true) - stage;
        }

        if (framesInRhythmHop > 0)
        {
            float inverse = 1f / framesInRhythmHop;
            rhythmEnergy.Add(new RhythmEnergy(rhythmSum.Y * inverse, rhythmSum.Z * inverse,
                rhythmSum.W * inverse));
        }

        if (totalFrames == 0)
        {
            throw new InvalidDataException("В файле нет аудиоданных.");
        }

        pipeline?.CompleteInput();
        if (auditFlux is not null)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            auditFlux.Finish(token);
            auditTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
        }
        double readMs = watch.Elapsed.TotalMilliseconds;
        var reduced = envelope.Finish();
        var waveform = new TrackWaveform(reduced.Points, totalFrames, reduced.FramesPerPoint);
        long legacyStarted = Stamp(detailed);
        var rhythm = TrackRhythmAnalyzer.AnalyzeEnergy(rhythmEnergy, rhythmHopFrames, totalFrames, token, trace);
        long legacyTicks = detailed ? Stamp(true) - legacyStarted : 0;
        if (trace is not null) trace.SpectralFlux = spectralFlux.Frames;
        long hypothesesStarted = Stamp(detailed);
        rhythm = rhythm with { RhythmHypotheses = RhythmHypothesisAnalyzer.Analyze(spectralFlux.Frames, rhythm, totalFrames, token) };
        long hypothesesTicks = detailed ? Stamp(true) - hypothesesStarted : 0;
        if (trace is not null && auditFlux is not null)
        {
            trace.AuditFlux = auditFlux.Frames;
            trace.AuditTruncated = auditFlux.Truncated;
            trace.AuditFeatureMs = auditTicks * 1000d / System.Diagnostics.Stopwatch.Frequency;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            trace.AuditResult = RhythmJointDecoder.Analyze(auditFlux.Frames, totalFrames, token, rhythmEnergy, rhythmHopFrames);
            trace.AuditDecodeMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            started = System.Diagnostics.Stopwatch.GetTimestamp();
            trace.Templates = RhythmTemplateAnalyzer.Analyze(trace.AuditResult,rhythm.BeatFrames,token);
            trace.TemplateMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        double rhythmMs = watch.Elapsed.TotalMilliseconds - readMs;
        long finishStarted = Stamp(detailed);
        var musicalKey = pipeline is null ? key!.Finish() : pipeline.Join();
        var localKeys = pipeline is null ? key!.FinishLocal() : pipeline.LocalKeys;
        // The incomplete final FFT window has no local tonal evidence.
        // Represent it explicitly rather than borrowing the global estimate.
        long keyEnd = localKeys.Length == 0 ? 0 : localKeys[^1].EndFrame;
        if (keyEnd < totalFrames && localKeys.Length < 8192)
            localKeys = [..localKeys, new TrackKeySection(keyEnd,totalFrames,null)];
        var measuredLoudness = pipeline is null ? loudness?.Finish() : pipeline.Loudness;
        long finishTicks = detailed ? Stamp(true) - finishStarted : 0;
        long profileStarted = Stamp(detailed);
        var profile = new TrackMusicProfile
        {
            LocalKeyVersion = TrackMusicProfile.CurrentLocalKeyVersion,
            LocalKeys = localKeys,
            LoudnessVersion = measuredLoudness is null ? 0 : TrackLoudness.Version,
            Loudness = measuredLoudness
        };
        waveform = waveform with { Rhythm = rhythm, MusicalKey = musicalKey };
        profile = TrackMusicProfileAnalyzer.Derive(waveform, profile, token);
        token.ThrowIfCancellationRequested();
        double totalMs = watch.Elapsed.TotalMilliseconds;
        if (trace is not null)
            trace.StageTimings = new[]
            {
                new RhythmStageTiming("pcm_source_read", Milliseconds(readTicks)),
                new RhythmStageTiming("normalization", Milliseconds(normalizationTicks)),
                new RhythmStageTiming("legacy_spectral_flux", Milliseconds(spectralTicks)),
                new RhythmStageTiming("audit_spectral_flux", Milliseconds(auditTicks)),
                new RhythmStageTiming("inline_loudness", Milliseconds(loudnessTicks)),
                new RhythmStageTiming(pipeline is null ? "inline_key" : "key_queue_submit_wait", Milliseconds(keyOrQueueTicks)),
                new RhythmStageTiming("waveform_energy", Milliseconds(waveformTicks)),
                new RhythmStageTiming("legacy_rhythm", Milliseconds(legacyTicks)),
                new RhythmStageTiming("spectral_hypotheses", Milliseconds(hypothesesTicks)),
                new RhythmStageTiming("audit_paths", trace.AuditDecodeMs),
                new RhythmStageTiming("crossfit_templates", trace.TemplateMs),
                new RhythmStageTiming("key_loudness_finalize_join", Milliseconds(finishTicks)),
                new RhythmStageTiming("music_profile", Milliseconds(Stamp(true) - profileStarted)),
                new RhythmStageTiming("total_wall", totalMs)
            };
        return waveform with { MusicProfile = profile, Timing = new(readMs, rhythmMs,
            totalMs - readMs - rhythmMs, totalMs) };
    }
}
