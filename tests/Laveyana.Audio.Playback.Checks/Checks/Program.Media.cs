using Laveyana.Audio;
using Laveyana.Audio.Playback;

internal static partial class Program
{
    /// <summary>Checks that disabling FFT preserves playback timing and discards pre-toggle windows.</summary>
    private static void CheckSpectrumCaptureToggle()
    {
        var source = new ContinuousPcm();
        var mixer = new PcmMixer([new PcmInput(source)], 16, 2048);
        var block = new float[PlaybackFormat.BlockFrames * PlaybackFormat.Channels];
        var bands = new float[mixer.Spectrum.Bands.Count];
        mixer.Render(block);
        mixer.Render(block);
        Require(mixer.Spectrum.TryReadLevels(bands, out long first) && first == 2 * PlaybackFormat.BlockFrames,
            "No initial spectrum window.");

        // Leave one pending snapshot to ensure it cannot appear when visualization is restored.
        mixer.Render(block);
        mixer.Spectrum.SetEnabled(false);
        mixer.Render(block);
        mixer.Render(block);
        Require(!mixer.Spectrum.TryReadLevels(bands, out _) && block[0] == .25f,
            "Hidden spectrum altered audio or emitted a window.");

        mixer.Spectrum.SetEnabled(true);
        mixer.Render(block);
        Require(!mixer.Spectrum.TryReadLevels(bands, out _), "Re-enabled spectrum reused stale PCM.");
        mixer.Render(block);
        Require(mixer.Spectrum.TryReadLevels(bands, out long resumed) && resumed == 7 * PlaybackFormat.BlockFrames,
            "Spectrum did not resume on the absolute render clock.");
    }

    private static void CheckDistinctSpectrumBands()
    {
        foreach (int window in new[] { 2048, MasterSpectrum.WindowFrames })
        {
            foreach (int bin in new[] { 3, 5, 7, 10, 15, 24, 64, 128 })
            {
                double frequency = bin * (double)PlaybackFormat.SampleRate / window;
                var mixer = new PcmMixer([new PcmInput(new SpectrumTone(frequency))],
                    PlaybackFormat.SpectrumBars, window);
                var bands = mixer.Spectrum.Bands;
                var levels = new float[bands.Count];
                mixer.Render(new float[window * PlaybackFormat.Channels]);
                Require(mixer.Spectrum.TryReadLevels(levels, out long end) && end == window,
                    "Missing complete spectrum tone window.");
                double binWidth = (double)PlaybackFormat.SampleRate / window;
                for (int i = 0; i < bands.Count; i++)
                {
                    var band = bands[i];
                    Require(band.UpperHz > band.LowerHz &&
                        (i == 0 || band.LowerHz == bands[i - 1].UpperHz),
                        "Spectrum bands must be ordered and contiguous.");
                    Require(Math.Ceiling(band.UpperHz / binWidth - 1e-9) >
                        Math.Ceiling(band.LowerHz / binWidth - 1e-9),
                        "A displayed spectrum band contains no independent FFT bin.");
                }
                int strongest = Array.IndexOf(levels, levels.Max());
                Require(frequency >= bands[strongest].LowerHz && frequency < bands[strongest].UpperHz &&
                    levels.Count(level => Math.Abs(level - levels[strongest]) < .0001f) == 1,
                    "A tone was assigned to the wrong band or duplicated at the same peak level.");
                Require(levels.All(level => float.IsFinite(level) && level >= 0 && level <= 1),
                    "Spectrum produced an invalid normalized level.");
            }
        }
        Console.WriteLine("OK: distinct FFT bands and low-frequency tone isolation.");
    }

    private sealed class SpectrumTone(double frequency) : IPcmSource
    {
        private long _frame;
        public int SampleRate => PlaybackFormat.SampleRate;
        public int Read(Span<float> destination)
        {
            for (int i = 0; i < destination.Length; i += 2)
            {
                float sample = (float)(.25 * Math.Sin(Math.Tau * frequency * _frame++ / SampleRate));
                destination[i] = sample;
                destination[i + 1] = sample;
            }
            return destination.Length / 2;
        }
    }

    private static void CheckSingleInputMixer()
    {
        var input = new PcmInput(new ShortSource(2f));
        var mixer = new PcmMixer([input]);
        var output = new float[8 * PlaybackFormat.Channels];
        Array.Fill(output, 2f);
        mixer.Render(output);
        Require(output.AsSpan(0, 8).IndexOfAnyExcept(1f) < 0 &&
            output.AsSpan(8).IndexOfAnyExcept(0f) < 0, "A short read did not clamp the signal and clear the tail.");
        mixer.Render(output);
        Require(output.AsSpan().IndexOfAnyExcept(0f) < 0, "An exhausted source must fill the output with silence.");

        var continuous = new PcmInput(new ContinuousPcm(), .5f);
        var attenuated = new PcmMixer([continuous]);
        attenuated.Render(output);
        Require(output.AsSpan().IndexOfAnyExcept(.125f) < 0, "The direct mixer path ignored the input gain.");
        continuous.Gain = 1f;
        attenuated.Render(output);
        Require(output.AsSpan().IndexOfAnyExcept(.25f) < 0, "The direct mixer path ignored a new gain.");

        var summed = new PcmMixer([new PcmInput(new ShortSource()), new PcmInput(new ContinuousPcm())]);
        summed.Render(output);
        Require(output.AsSpan(0, 8).IndexOfAnyExcept(1f) < 0 &&
            output.AsSpan(8).IndexOfAnyExcept(.25f) < 0, "Multi-input gain, clipping or tail handling changed.");
        var invalid = new PcmMixer([new PcmInput(new ShortSource(float.NaN)), new PcmInput(new ContinuousPcm())]);
        invalid.Render(output);
        Require(output.AsSpan().IndexOfAnyExcept(.25f) < 0, "A nonfinite input poisoned another deck.");
        var mutedInput = new PcmInput(new ShortSource(1f),0);
        var muted = new PcmMixer([mutedInput]);
        muted.Render(output);
        Require(output.All(v=>v==0),"Muted single input was audible.");
        mutedInput.Gain = 1;
        muted.Render(output);
        Require(output.All(v=>v==0),"Muting prevented the source from advancing.");
        var mutedMix = new PcmMixer([new PcmInput(new ShortSource(float.NaN),0),new PcmInput(new ContinuousPcm())]);
        mutedMix.Render(output);
        Require(output.All(v=>v==.25f),"Muted deck contaminated the other deck.");
        var vectorOutput = new float[1026];
        var vectorMixer = new PcmMixer([new PcmInput(new ContinuousPcm(), .5f),
            new PcmInput(new ContinuousPcm(), .25f)]);
        vectorMixer.Render(vectorOutput);
        Require(vectorOutput.AsSpan().IndexOfAnyExcept(.1875f) < 0, "SIMD gain or scalar tail changed the master.");
    }

    /// <summary>Checks the audible buffer and verifies that neither deck was reset or read past the fade.</summary>
}
