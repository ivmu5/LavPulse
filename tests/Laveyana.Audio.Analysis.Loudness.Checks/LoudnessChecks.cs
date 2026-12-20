using System.Text.Json;
using Laveyana.Audio.Analysis.Loudness;
using Laveyana.Audio.Playback;

internal static class LoudnessChecks
{
    internal static void Run()
    {
        var loud = new TrackLoudnessAnalyzer();
        var quiet = new TrackLoudnessAnalyzer();
        var silence = new TrackLoudnessAnalyzer();
        float[] block = new float[9600], half = new float[9600];
        for(int n=0;n<60;n++)
        {
            for(int i=0;i<4800;i++)
            {
                float v=(float)(.25*Math.Sin(Math.Tau*1000*(n*4800L+i)/48000));
                block[2*i]=block[2*i+1]=v;
                half[2*i]=half[2*i+1]=v*.5f;
            }
            loud.Add(block);quiet.Add(half);silence.Add(new float[9600]);
        }
        var a=loud.Finish();var b=quiet.Finish();
        Require(a.IntegratedLufs is float al&&b.IntegratedLufs is float bl&&Math.Abs(al-bl-6.0206)<.01 && Math.Abs(al+12.0345)<.03,
            "Loudness did not scale by 6 dB.");
        Require(a.SamplePeakDbfs is float peak&&Math.Abs(peak+12.0412)<.01&&
            a.ShortTerm.Length==4&&a.IsValid(288000)&&silence.Finish().IntegratedLufs is null,
            "Loudness peak, short-term windows or silence failed.");
        Require(a.RecommendedGainDb() is float gain&&gain<=6&&gain+a.SamplePeakDbfs.GetValueOrDefault()<=-3+.001,
            "Suggested gain exceeds sample-peak headroom.");
        // Different chunk boundaries must not change any loudness measurement.
        var chunked=new TrackLoudnessAnalyzer();
        for(int n=0;n<60;n++)
        {
            for(int i=0;i<4800;i++)
            {
                float v=(float)(.25*Math.Sin(Math.Tau*1000*(n*4800L+i)/48000));
                block[2*i]=block[2*i+1]=v;
            }
            for(int i=0;i<block.Length;i+=246)
                chunked.Add(block.AsSpan(i,Math.Min(246,block.Length-i)));
        }
        var split=chunked.Finish();
        Require(a.IntegratedLufs==split.IntegratedLufs&&a.SamplePeakDbfs==split.SamplePeakDbfs&&
            a.LoudnessRange==split.LoudnessRange&&a.ShortTerm.SequenceEqual(split.ShortTerm),
            "LUFS depended on PCM chunk boundaries.");
        try { chunked.Add([.1f]); throw new InvalidOperationException("Partial loudness stereo frame accepted."); }
        catch(ArgumentException) { }
        var empty = new TrackLoudnessAnalyzer().Finish();
        Require(empty.IntegratedLufs is null && empty.SamplePeakDbfs is null &&
            empty.LoudnessRange is null && empty.ShortTerm.Length == 0 && empty.IsValid(0),
            "An empty stream produced loudness measurements.");

        var malformed = new TrackLoudnessAnalyzer();
        malformed.Add([float.NaN, float.PositiveInfinity, 2f, -2f]);
        var bounded = malformed.Finish();
        Require(bounded.SamplePeakDbfs == 0f && bounded.IntegratedLufs is null,
            "Nonfinite or out-of-range PCM was not normalized.");

        Require(!(a with{ShortTerm=[a.ShortTerm[0],a.ShortTerm[0]]}).IsValid(288000),
            "Duplicate loudness timestamp passed validation.");

        var restored = JsonSerializer.Deserialize<TrackLoudness>(JsonSerializer.Serialize(a));
        Require(restored is not null && restored.IntegratedLufs == a.IntegratedLufs &&
            restored.SamplePeakDbfs == a.SamplePeakDbfs && restored.LoudnessRange == a.LoudnessRange &&
            restored.ShortTerm.SequenceEqual(a.ShortTerm) && restored.IsValid(288000),
            "Persisted loudness result did not round-trip.");

        Console.WriteLine("OK: standalone 48 kHz stereo loudness, chunking, gain, malformed PCM and JSON.");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
