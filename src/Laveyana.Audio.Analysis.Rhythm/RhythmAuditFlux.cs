using Laveyana.Audio;
using System.Numerics;

namespace Laveyana.Audio.Playback;

/// <summary>Audit-inspired 16 kHz stereo-power flux, 100 Hz, on the native PCM clock.
/// Centered FIR decimation differs from FFmpeg and has its own feature version.</summary>
internal sealed class RhythmAuditFlux
{
    internal const int Version=1, HopFrames=480, Rate=100, MaxFrames=1_000_000;
    private const int Size=512, Decimation=3, FilterSize=63, Delay=31, Hop=160;
    private static readonly double[] Fir=BuildFir();
    private static readonly double[] Hann=Enumerable.Range(0,Size)
        .Select(i=>.5-.5*Math.Cos(Math.Tau*i/(Size-1))).ToArray();
    private static readonly RadixTwoFftPlan Fft=new(Size);
    private static readonly int[] BinBand=Enumerable.Range(0,Size/2).Select(i=>
    {
        double hz=i*16000d/Size;
        return hz<30||hz>=7900?-1:hz<100?0:hz<220?1:hz<600?2:hz<2000?3:4;
    }).ToArray();
    // Band membership is constant; avoid recounting the same FFT bins every hop.
    private static readonly int[] BandCounts=Enumerable.Range(0,5)
        .Select(b=>Math.Max(1,BinBand.Skip(1).Count(v=>v==b))).ToArray();
    // The mirrored half keeps the oldest-to-newest window contiguous at wrap.
    private readonly double[] _firL=new double[2*FilterSize],_firR=new double[2*FilterSize];
    private readonly float[] _left=new float[Size],_right=new float[Size];
    private readonly Complex[] _fft=new Complex[Size];
    private readonly double[] _previous=new double[Size/2];
    private readonly List<RhythmSpectrumFrame> _frames=[];
    private long _nativeCount,_sampleCount;
    private int _firWrite,_write;
    private bool _hasPrevious,_finished;
    internal IReadOnlyList<RhythmSpectrumFrame> Frames=>_frames;
    internal bool Truncated {get;private set;}

    internal void Add(ReadOnlySpan<float> stereo,CancellationToken token)
    {
        if(_finished)throw new InvalidOperationException("Audit flux already finished.");
        if((stereo.Length&1)!=0)throw new ArgumentException("Stereo frames required.",nameof(stereo));
        token.ThrowIfCancellationRequested();
        for(int i=0;i<stereo.Length;i+=2)
        {
            if(_frames.Count>=MaxFrames){Truncated=true;return;}
            PushNative(stereo[i],stereo[i+1],token);
        }
    }

    internal void Finish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(_finished)return;
        _finished=true;
        long real=_nativeCount;
        if(real==0||Truncated)return;
        for(int i=0;i<Delay&&_frames.Count<MaxFrames;i++)PushNative(0,0,token);
        // Finish is idempotent. The last desired center is strictly inside
        // the original PCM, even if padding extends the analysis window.
        long lastCenter=(real-1)/HopFrames*HopFrames/Decimation;
        while(_sampleCount<lastCenter+Size/2&&_frames.Count<MaxFrames)PushSample(0,0,token);
        Truncated=lastCenter/Hop+1>_frames.Count;
    }

    private void PushNative(float left,float right,CancellationToken token)
    {
        _firL[_firWrite]=_firL[_firWrite+FilterSize]=left;
        _firR[_firWrite]=_firR[_firWrite+FilterSize]=right;
        if(++_firWrite==FilterSize)_firWrite=0;
        long center=_nativeCount++-Delay;
        if(center<0||center%Decimation!=0)return;
        var (l,r)=FilterWindow(_firL.AsSpan(_firWrite,FilterSize),_firR.AsSpan(_firWrite,FilterSize),Fir);
        PushSample((float)l,(float)r,token);
    }

    internal static (double Left,double Right) FilterWindow(ReadOnlySpan<double> left,
        ReadOnlySpan<double> right, ReadOnlySpan<double> coefficients)
    {
        double l=0,r=0;
        int k=0;
        if(Vector.IsHardwareAccelerated)
        {
            var vL=Vector<double>.Zero;
            var vR=Vector<double>.Zero;
            for(;k<=coefficients.Length-Vector<double>.Count;k+=Vector<double>.Count)
            {
                var weights=new Vector<double>(coefficients[k..]);
                vL+=weights*new Vector<double>(left[k..]);
                vR+=weights*new Vector<double>(right[k..]);
            }
            l=Vector.Sum(vL);
            r=Vector.Sum(vR);
        }
        for(;k<coefficients.Length;k++)
        {
            l+=coefficients[k]*left[k];
            r+=coefficients[k]*right[k];
        }
        return (l,r);
    }

    private void PushSample(float left,float right,CancellationToken token)
    {
        _left[_write]=left;_right[_write]=right;
        _write=(_write+1)&(Size-1);_sampleCount++;
        long center=_sampleCount-Size/2;
        if(center<0||center%Hop!=0)return;
        token.ThrowIfCancellationRequested();
        for(int i=0;i<Size;i++)
        {
            int src=(_write+i)&(Size-1);
            _fft[Fft.Reverse(i)]=new Complex(_left[src]*Hann[i],_right[src]*Hann[i]);
        }
        Fft.Transform(_fft,token);
        Span<double> flux=stackalloc double[5];
        flux.Clear();
        for(int i=1;i<Size/2;i++)
        {
            int band=BinBand[i];if(band<0)continue;
            Complex a=_fft[i],b=_fft[Size-i];
            double power=(a.Real*a.Real+a.Imaginary*a.Imaginary+b.Real*b.Real+b.Imaginary*b.Imaginary)*.5;
            double value=Math.Log(1+100*Math.Sqrt(power)/Size);
            if(_hasPrevious)flux[band]+=Math.Max(0,value-_previous[i]);
            _previous[i]=value;
        }
        for(int b=0;b<5;b++)flux[b]/=BandCounts[b];
        _frames.Add(new(center*Decimation,(float)flux[0],(float)flux[1],(float)flux[2],(float)flux[3],(float)flux[4]));
        _hasPrevious=true;
    }

    private static double[] BuildFir()
    {
        const double cutoff=7200d/48000;
        var fir=new double[FilterSize];
        for(int i=0;i<fir.Length;i++)
        {
            int x=i-Delay;
            double sinc=x==0?2*cutoff:Math.Sin(Math.Tau*cutoff*x)/(Math.PI*x);
            fir[i]=sinc*(.54-.46*Math.Cos(Math.Tau*i/(FilterSize-1)));
        }
        double sum=fir.Sum();
        for(int i=0;i<fir.Length;i++)fir[i]/=sum;
        return fir;
    }
}
