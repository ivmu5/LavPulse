using Laveyana.Audio.Playback;

internal static partial class RhythmReportReplay
{
    // Shift every beat by the same offset over one typical period, retaining
    // density, interval pattern and the original annotated runs.
    internal static double PhaseNull(long[] beats,long[] taps,long tolerance,long? observationPadding=null)
    {
        if(beats.Length<2||taps.Length==0)return 0;
        var intervals=new List<long>();
        for(int i=1;i<beats.Length;i++)
        {
            long gap=beats[i]-beats[i-1];
            if(gap>=PlaybackFormat.SampleRate/4&&gap<=PlaybackFormat.SampleRate*3/2)
                intervals.Add(gap);
        }
        if(intervals.Count==0)return 0;
        intervals.Sort();
        double period=intervals[intervals.Count/2],sum=0;
        var shifted=new long[beats.Length];
        for(int i=0;i<32;i++)
        {
            long offset=(long)Math.Round((i/32d-.5)*period);
            for(int j=0;j<beats.Length;j++)shifted[j]=beats[j]+offset;
            sum+=SeriesMetrics(shifted,taps,tolerance,observationPadding).F1;
        }
        return sum/32;
    }

    internal static (double P,double R,double F1) SeriesMetrics(long[] beats,long[] taps,long tolerance,
        long? observationPadding=null)
    {
        if (taps.Length==0) return default;
        long padding=observationPadding??tolerance;
        int matches=0,predictions=0,cursor=0;
        for (int start=0;start<taps.Length;)
        {
            int end=start+1;
            while (end<taps.Length && taps[end]-taps[end-1]<=2L*PlaybackFormat.SampleRate) end++;
            long lo=taps[start]-padding,hi=taps[end-1]+padding;
            while (cursor<beats.Length && beats[cursor]<lo) cursor++;
            int first=cursor;
            while (cursor<beats.Length && beats[cursor]<=hi) cursor++;
            predictions+=cursor-first;
            matches+=MatchOneToOne(beats.AsSpan(first,cursor-first),taps.AsSpan(start,end-start),tolerance);
            start=end;
        }
        return (predictions==0?0:matches/(double)predictions,matches/(double)taps.Length,
            2d*matches/(predictions+taps.Length));
    }

    internal static (double P,double R,double F1,double MaeMs) Metrics(long[] beats,long[] taps,long tolerance)
    {
        if(taps.Length==0)return (0,0,0,0);
        var span=beats.Where(b=>b>=taps[0]-tolerance&&b<=taps[^1]+tolerance).ToArray();
        var (matches,error)=MinimumTimingError(span,taps,tolerance);
        double p=span.Length==0?0:matches/(double)span.Length,r=matches/(double)taps.Length;
        return(p,r,p+r==0?0:2*p*r/(p+r),matches==0?double.NaN:error*1000d/(matches* (double)PlaybackFormat.SampleRate));
    }

    // Longest chronological chain of feasible pairs, minimizing total timing
    // error among chains with the maximum number of matches.
    private static (int Count,long Error) MinimumTimingError(
        ReadOnlySpan<long> beats,ReadOnlySpan<long> taps,long tolerance)
    {
        var tree=new (int Count,long Error)[taps.Length+1];
        static bool Better((int Count,long Error) a,(int Count,long Error) b)=>
            a.Count>b.Count || a.Count==b.Count && a.Error<b.Error;

        (int Count,long Error) Prefix(int length)
        {
            (int Count,long Error) best=default;
            for(int i=length;i>0;i-=i&-i)
                if(Better(tree[i],best))best=tree[i];
            return best;
        }

        int first=0,end=0;
        foreach(long beat in beats)
        {
            while(first<taps.Length && taps[first]<beat-tolerance)first++;
            end=Math.Max(end,first);
            while(end<taps.Length && taps[end]<=beat+tolerance)end++;
            // Descending taps prevent a second pair from using this beat.
            for(int j=end-1;j>=first;j--)
            {
                var previous=Prefix(j);
                var next=(previous.Count+1,previous.Error+Math.Abs(taps[j]-beat));
                for(int k=j+1;k<tree.Length;k+=k&-k)
                    if(Better(next,tree[k]))tree[k]=next;
            }
        }
        return Prefix(taps.Length);
    }

    private static int MatchOneToOne(ReadOnlySpan<long> beats, ReadOnlySpan<long> taps, long tolerance)
    {
        int i = 0, j = 0, matched = 0;
        while (i < beats.Length && j < taps.Length)
        {
            if (beats[i] < taps[j] - tolerance) i++;
            else if (taps[j] < beats[i] - tolerance) j++;
            else { matched++; i++; j++; }
        }
        return matched;
    }
}
