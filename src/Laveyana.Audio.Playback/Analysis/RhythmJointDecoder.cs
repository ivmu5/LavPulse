namespace Laveyana.Audio.Playback;

internal readonly record struct RhythmAuditState(long Frame,double Bpm,double PhaseCycles,
    double TempoEvidence,double PhaseEvidence,double Margin)
{
    // Local attack activity, not a posterior probability of musical rhythm.
    internal bool Inactive {get;init;}
    internal long InactiveBoundaryFrame {get;init;} = -1;
}
internal readonly record struct RhythmAuditBeat(long Frame,long Index,bool Observed)
{
    internal double LowEvidence {get;init;}
    internal double HighEvidence {get;init;}
    internal int ActivityRegion {get;init;}
}
internal sealed record RhythmAuditPath(RhythmAuditState[] States,RhythmAuditBeat[] Beats)
{
    internal static RhythmAuditPath Empty {get;}=new([],[]);
}
/// <summary>A phase lane on a rational multiple of the baseline tempo trajectory.
/// Not a verified meter, downbeat, or calibrated probability.</summary>
internal sealed record RhythmMetricPath(int Numerator,int Denominator,int Lane,int LaneCount,
    double MeanTempoEvidence,double MeanPhaseEvidence,RhythmAuditPath Path);

internal sealed record RhythmAuditResult(RhythmAuditPath Baseline,RhythmAuditPath Joint,RhythmAuditPath Alternative)
{
    internal RhythmAuditPath HybridTempogram { get; init; } = RhythmAuditPath.Empty;
    internal RhythmMetricPath[] MetricPaths { get; init; } = [];
    internal bool MetricBudgetReached { get; init; }
    internal RhythmMetricPath[] RefinedMetricPaths { get; init; } = [];
    internal bool RefinedMetricBudgetReached { get; init; }
    internal RhythmRoleSelection RoleSelection { get; init; } = RhythmRoleSelection.Empty;
    internal RhythmEnvelopePath[] EnvelopePaths { get; init; } = [];
    internal static RhythmAuditResult Empty {get;}=new(RhythmAuditPath.Empty,RhythmAuditPath.Empty,RhythmAuditPath.Empty);
}

/// <summary>Two-pass audit baseline and joint beam share features but never use taps or legacy BPM.</summary>
internal static partial class RhythmJointDecoder
{
    internal const int Version=5;
    internal const int Rate=RhythmAuditFlux.Rate,Hop=RhythmAuditFlux.HopFrames,Stride=200,PhaseCount=32,MinBpm=40,MaxBpm=240,
        TempoCount=MaxBpm-MinBpm+1;
    private static readonly double[] Prior=Enumerable.Range(MinBpm,TempoCount)
        .Select(b=>.070*Math.Pow(Math.Log2(b/120d)/.65,2)).ToArray();
    private const double TempoCostScale = 2.5, TempoCostCap = .66;
    private static readonly double[] TempoLogCoordinates = Enumerable.Range(MinBpm, TempoCount)
        .Select(bpm => TempoCostScale * Math.Log2(bpm)).ToArray();
    private static readonly double[,] TempoCosts=BuildCosts();
    private static readonly double TempoCoordinateError = MeasureTempoCoordinateError();
    private static readonly double[] Smooth = BuildPhaseSmoothing();
    private static readonly double[] PhaseCosts = Enumerable.Range(0, PhaseCount)
        .Select(distance => .35 * Math.Abs(WrapSigned(distance / (double)PhaseCount))).ToArray();

    private static double[] BuildPhaseSmoothing()
    {
        var weights = Enumerable.Range(-5, 11).Select(i => Math.Exp(-.5 * Math.Pow(i / 1.2, 2))).ToArray();
        double sum = weights.Sum();
        for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
        return weights;
    }

    internal static double DiscretePhaseCost(int target, int source) =>
        PhaseCosts[(target - source + PhaseCount) % PhaseCount];

    internal static RhythmAuditResult Analyze(IReadOnlyList<RhythmSpectrumFrame> raw,long totalFrames,
        CancellationToken token,IReadOnlyList<RhythmEnergy>? envelope=null,int envelopeHop=0)
    {
        token.ThrowIfCancellationRequested();
        if(raw.Count>RhythmAuditFlux.MaxFrames||totalFrames<=0)throw new InvalidDataException("Audit feature bounds.");
        for(int i=0;i<raw.Count;i++)
        {
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            if(raw[i].Frame!=(long)i*Hop||raw[i].Frame>=totalFrames)
                throw new InvalidDataException("Invalid audit feature clock.");
            for(int b=0;b<5;b++)
                if(!float.IsFinite(raw[i].Band(b))||raw[i].Band(b)<0)
                    throw new InvalidDataException("Invalid audit spectral value.");
        }
        if(raw.Count<400)return RhythmAuditResult.Empty;
        var input=Prepare(raw,token);
        if(input.Activity.All(x=>x<=1e-6))return RhythmAuditResult.Empty;
        var (scores, hybridScores) = TempoEvidence(input, token);
        var baseline=Baseline(input,scores,totalFrames,token,out var baselineCycles);
        var (joint,alternative)=Joint(input,scores,totalFrames,token);
        var hybrid = Baseline(input, hybridScores, totalFrames, token, out _);
        var (metricPaths,budgetReached)=MetricPaths(input,scores,baseline,baselineCycles,totalFrames,token);
        var (refinedPaths,refinedBudget)=MetricPaths(input,scores,baseline,baselineCycles,totalFrames,token,refined:true);
        var annotatedBaseline=AnnotateActivity(baseline,input,token);
        var events=RhythmEventClassifier.Analyze(raw,input.Bands,input.Gate,token);
        var roles=RhythmMetricSelector.Select(events,annotatedBaseline,metricPaths,totalFrames,token);
        var envelopePaths=EnvelopePhasePaths(input,baseline,baselineCycles,envelope,envelopeHop,totalFrames,token,refinedPaths,scores);
        return new(annotatedBaseline,AnnotateActivity(joint,input,token),
            AnnotateActivity(alternative,input,token))
        {
            HybridTempogram = AnnotateActivity(hybrid, input, token),
            MetricPaths=metricPaths,MetricBudgetReached=budgetReached,RoleSelection=roles,
            RefinedMetricPaths=refinedPaths,RefinedMetricBudgetReached=refinedBudget,EnvelopePaths=envelopePaths
        };
    }

    private sealed record Input(float[,] Bands,double[] Low,double[] High,double[] Activity,int[] Centers,double Gate,
        long[] Boundaries)
    {
        internal int Length=>Low.Length;
        // Per-analysis cache. No global mutable scratch or cross-track state.
        private readonly Dictionary<int,double[]> _tapers=new();
        internal double[] Taper(int length)
        {
            if(!_tapers.TryGetValue(length,out var values))
            {
                values=Enumerable.Range(0,length).Select(i=>Hann(i,length)).ToArray();
                _tapers.Add(length,values);
            }
            return values;
        }
    }

    private static Input Prepare(IReadOnlyList<RhythmSpectrumFrame> raw,CancellationToken token)
    {
        int n=raw.Count;
        var bands=new float[5,n];var low=new double[n];var high=new double[n];var meanRaw=new double[n];
        var prefix=new double[n+1];
        for(int b=0;b<5;b++)
        {
            prefix[0]=0;
            for(int i=0;i<n;i++)
            {
                if((i&4095)==0)token.ThrowIfCancellationRequested();
                double value=raw[i].Band(b);prefix[i+1]=prefix[i]+value;meanRaw[i]+=value/5;
            }
            for(int i=0;i<n;i++)
            {
                if((i&4095)==0)token.ThrowIfCancellationRequested();
                int from=Math.Max(0,i-Rate),to=Math.Min(n,i+Rate+1);
                double sum=prefix[to]-prefix[from]+Math.Max(0,Rate-i)*raw[0].Band(b)+
                    Math.Max(0,i+Rate+1-n)*raw[^1].Band(b);
                double value=raw[i].Band(b),v=value/(value+Math.Max(0,sum)/(2*Rate+1)+1e-6);
                bands[b,i]=(float)v;
                if(b<2)low[i]+=v/2;else high[i]+=v/3;
            }
        }
        var activity=new double[n];var deque=new int[n];int head=0,tail=0,next=0;
        for(int i=0;i<n;i++)
        {
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            while(next<n&&next<=i+50)
            {
                while(tail>head&&meanRaw[deque[tail-1]]<=meanRaw[next])tail--;
                deque[tail++]=next++;
            }
            while(head<tail&&deque[head]<i-50)head++;
            activity[i]=meanRaw[deque[head]];
        }
        var sorted=(double[])activity.Clone();Array.Sort(sorted);
        double q=.9*(n-1);int qi=(int)q;
        double quantile=sorted[qi]+(sorted[Math.Min(qi+1,n-1)]-sorted[qi])*(q-qi);
        double gate=Math.Max(1e-6,.015*quantile);
        var boundaries=ActivityBoundaries(activity,gate,token);
        return new(bands,low,high,activity,Enumerable.Range(0,(n-1)/Stride+1).Select(i=>i*Stride).ToArray(),
            gate,boundaries);
    }

    private static double[,] BuildCosts()
    {
        var costs=new double[TempoCount,TempoCount];
        for(int a=0;a<TempoCount;a++)for(int b=0;b<TempoCount;b++)
            costs[a,b]=Math.Min(TempoCostScale*Math.Abs(Math.Log2((a+MinBpm)/(double)(b+MinBpm))),TempoCostCap);
        return costs;
    }

    private static double MeasureTempoCoordinateError()
    {
        double error = 0;
        for (int a = 0; a < TempoCount; a++)
            for (int b = 0; b < TempoCount; b++)
                if (TempoCosts[a,b] < TempoCostCap)
                    error = Math.Max(error, Math.Abs(Math.Abs(TempoLogCoordinates[a] - TempoLogCoordinates[b]) - TempoCosts[a,b]));
        return error;
    }
    private static double WrapSigned(double x)=>x-Math.Floor(x+.5);
    private static double Mod(double x)
    {
        double wrapped=x-Math.Floor(x);
        return wrapped>=1?0:wrapped;
    }
    private static double Hann(int i,int n)=>n<2?1:.5-.5*Math.Cos(Math.Tau*i/(n-1));

    private static double[] Fold(Input input,int start,int end,Func<int,double> cycles)
    {
        int n=end-start;
        if(n<2)return new double[PhaseCount];
        double ml=0,mh=0;
        var taper=input.Taper(n);
        for(int i=start;i<end;i++){ml+=input.Low[i]/n;mh+=input.High[i]/n;}
        Span<double> l=stackalloc double[PhaseCount],h=stackalloc double[PhaseCount],counts=stackalloc double[PhaseCount];
        l.Clear();h.Clear();counts.Clear();
        for(int i=start;i<end;i++)
        {
            double p=Mod(cycles(i))*PhaseCount;
            if (p>=PhaseCount) p=0; // roundoff at the circular boundary
            int k=(int)p,next=(k+1)%PhaseCount;
            double w=taper[i-start],v=p-k,a=w*(1-v),b=w*v;
            counts[k]+=a;counts[next]+=b;
            l[k]+=a*(input.Low[i]-ml);l[next]+=b*(input.Low[i]-ml);
            h[k]+=a*(input.High[i]-mh);h[next]+=b*(input.High[i]-mh);
        }
        for(int i=0;i<PhaseCount;i++){l[i]/=Math.Max(counts[i],1e-6);h[i]/=Math.Max(counts[i],1e-6);}
        var result=new double[PhaseCount];
        Span<double> smoothedHigh = stackalloc double[PhaseCount];
        for(int i=0;i<PhaseCount;i++)
        {
            double low=0,high=0;
            for(int k=-5;k<=5;k++)
            {
                int p=(i+k+PhaseCount)%PhaseCount;double weight=Smooth[k+5];
                low+=weight*l[p];high+=weight*h[p];
            }
            result[i] = low;
            smoothedHigh[i] = high;
        }
        // Smoothing is circular. The independently accumulated opposite
        // profile is the high profile shifted by half a cycle.
        for (int i = 0; i < PhaseCount; i++)
            result[i] = .65 * result[i] + .35 * Math.Max(smoothedHigh[i], smoothedHigh[(i + PhaseCount / 2) % PhaseCount]);
        return result;
    }

    private static long[] ActivityBoundaries(double[] activity,double gate,CancellationToken token)
    {
        var boundaries=new List<long>();
        // The activity envelope spans +/-0.5 seconds. A further second
        // without activity is longer than the gaps in a 40 BPM pulse.
        for(int i=0;i<activity.Length;)
        {
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            if(activity[i]>gate){i++;continue;}
            int start=i;
            while(i<activity.Length&&activity[i]<=gate)
            {
                if((i&4095)==0)token.ThrowIfCancellationRequested();
                i++;
            }
            if(start>0&&i<activity.Length&&i-start>=Rate)
                boundaries.Add((long)(start+(i-start)/2)*Hop);
        }
        return boundaries.ToArray();
    }

    private static RhythmAuditPath AnnotateActivity(RhythmAuditPath path,Input input,CancellationToken token)
    {
        if(path.States.Length==0)return path;
        var states=(RhythmAuditState[])path.States.Clone();
        var boundaries=input.Boundaries;
        for(int w=0;w<states.Length;w++)
        {
            token.ThrowIfCancellationRequested();
            int center=input.Centers[w];
            states[w]=states[w] with {Inactive=input.Activity[center]<=input.Gate,
                InactiveBoundaryFrame=-1};
        }
        int nextBoundary=0;
        for(int w=0;w<states.Length;w++)
        {
            long boundary=-1;
            while(nextBoundary<boundaries.Length&&boundaries[nextBoundary]<=states[w].Frame)
                boundary=boundaries[nextBoundary++];
            states[w]=states[w] with {InactiveBoundaryFrame=boundary};
        }
        var beats=(RhythmAuditBeat[])path.Beats.Clone();
        int region=0;
        for(int i=0;i<beats.Length;i++)
        {
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            while(region<boundaries.Length&&boundaries[region]<=beats[i].Frame)region++;
            beats[i]=beats[i] with {ActivityRegion=region};
        }
        return new(states,beats);
    }

    private static RhythmAuditBeat[] Emit(Input input,double[] cycles,long total,CancellationToken token)
    {
        var beats=new List<RhythmAuditBeat>();
        for(int i=0;i+1<cycles.Length;i++)
        {
            if((i&4095)==0)token.ThrowIfCancellationRequested();
            double a=cycles[i],b=cycles[i+1];long index=(long)Math.Floor(a)+1;
            if(b<a||index>b||input.Activity[i]<=input.Gate)continue;
            long frame=(long)Math.Round((i+(index-a)/(b-a))*Hop);
            if(frame<0||frame>=total||beats.Count>0&&(frame<=beats[^1].Frame||index<=beats[^1].Index))continue;
            double lowPeak=0,highPeak=0;
            for(int j=Math.Max(0,i-5);j<=Math.Min(input.Length-1,i+5);j++)
            {
                lowPeak=Math.Max(lowPeak,input.Low[j]);highPeak=Math.Max(highPeak,input.High[j]);
            }
            beats.Add(new(frame,index,lowPeak>=.35){LowEvidence=lowPeak,HighEvidence=highPeak});
        }
        return beats.ToArray();
    }
}
