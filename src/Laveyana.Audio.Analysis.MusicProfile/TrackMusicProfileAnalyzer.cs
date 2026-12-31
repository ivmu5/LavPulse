using Laveyana.Audio.Playback;

namespace Laveyana.Audio.Analysis.MusicProfile;

public static class TrackMusicProfileAnalyzer
{
    public static TrackMusicProfile Derive(in MusicProfileInput waveform, TrackMusicProfile? existing = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if(existing is null||!existing.IsValid(waveform.TotalFrames)) existing=new();
        if (existing.HasCurrentDerived) return existing;
        ArgumentNullException.ThrowIfNull(waveform.Points);
        var energy = existing.EnergyVersion == TrackMusicProfile.CurrentEnergyVersion
            ? existing.Energy : BuildEnergy(waveform, token);
        return existing with
        {
            MeterVersion = TrackMusicProfile.CurrentMeterVersion,
            EnergyVersion = TrackMusicProfile.CurrentEnergyVersion,
            StructureVersion = TrackMusicProfile.CurrentStructureVersion,
            Energy = energy,
            Meter = existing.MeterVersion == TrackMusicProfile.CurrentMeterVersion
                ? existing.Meter : BuildMeter(waveform, token),
            Structure = existing.StructureVersion == TrackMusicProfile.CurrentStructureVersion &&
                existing.EnergyVersion == TrackMusicProfile.CurrentEnergyVersion
                ? existing.Structure : BuildStructure(energy, token)
        };
    }

    private static TrackEnergyPoint[] BuildEnergy(in MusicProfileInput w, CancellationToken token)
    {
        if (w.Points.Count == 0 || w.FramesPerPoint <= 0 || w.TotalFrames <= 0) return [];
        int stride = Math.Max(1, (int)Math.Ceiling(4d * CanonicalPcmFormat.SampleRate / w.FramesPerPoint));
        var rawPoints = new List<(long Start, long End, float Energy, float Bass, float Density)>();
        var attacks = w.Rhythm?.TransientFrames ?? [];
        int hit = 0;
        for (int i = 0; i < w.Points.Count; i += stride)
        {
            token.ThrowIfCancellationRequested();
            int end = Math.Min(w.Points.Count, i + stride);
            long startFrame = (long)i * w.FramesPerPoint;
            long endFrame = Math.Min(w.TotalFrames, (long)end * w.FramesPerPoint);
            if (endFrame <= startFrame) break;
            double power = 0, bass = 0, bands = 0;
            long representedFrames=0;
            for (int j = i; j < end; j++)
            {
                long frames=Math.Min(w.FramesPerPoint,endFrame-(long)j*w.FramesPerPoint);
                if(frames<=0)break;
                var p = w.Points[j];
                power += (.55*p.Peak*p.Peak + .30*p.Low*p.Low + .15*p.Mid*p.Mid)*frames;
                bass += (double)p.Low*frames;
                bands += ((double)p.Low+p.Mid+p.High)*frames;
                representedFrames+=frames;
            }
            while (hit < attacks.Length && attacks[hit] < startFrame) hit++;
            int first = hit;
            while (hit < attacks.Length && attacks[hit] < endFrame) hit++;
            float density = (float)((hit-first) * (double)CanonicalPcmFormat.SampleRate / (endFrame-startFrame));
            double amplitude = Math.Sqrt(Math.Max(0, power/Math.Max(1,representedFrames)));
            float raw = (float)Math.Clamp(amplitude * (.8 + .2*Math.Min(1,density/5)), 0, 1);
            rawPoints.Add((startFrame, endFrame, raw, (float)Math.Clamp(bass/Math.Max(1e-12,bands),0,1), density));
        }
        if (rawPoints.Count == 0) return [];
        // A one-frame tail must not outweigh seconds of evidence.
        // Select the first value reaching 90% of represented duration.
        var sorted = new (float Energy, long Frames)[rawPoints.Count];
        long represented = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            var p = rawPoints[i];
            long frames = p.End - p.Start;
            sorted[i] = (p.Energy, frames);
            represented += frames;
        }
        Array.Sort(sorted, static (a,b) => a.Energy.CompareTo(b.Energy));
        long target = represented - represented / 10;
        long accumulated = 0;
        float reference = .025f;
        foreach (var p in sorted)
        {
            accumulated += p.Frames;
            if (accumulated < target) continue;
            reference = Math.Max(reference, p.Energy);
            break;
        }
        var result = new TrackEnergyPoint[rawPoints.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var p = rawPoints[i];
            result[i] = new(p.Start,p.End,Math.Clamp(p.Energy/reference,0,1),p.Bass,p.Density);
        }
        return result;
    }

    // Keep magnitude transitions separate from semantic interpretation:
    // a quiet first window is not necessarily an intro, nor is rising energy
    // sufficient evidence for a buildup. Preserve coarse intensity boundaries
    // even when adjacent regions must both have an unknown semantic label.
    private enum EnergyRegion { Zero, NearZero, Low, Medium, High }

    private static EnergyRegion Region(TrackEnergyPoint point) =>
        point.Energy == 0 && point.BassShare == 0 && point.AttacksPerSecond == 0 ? EnergyRegion.Zero :
        point.Energy < .035f ? EnergyRegion.NearZero :
        point.Energy < .38f ? EnergyRegion.Low :
        point.Energy > .76f ? EnergyRegion.High : EnergyRegion.Medium;

    private static MusicSectionKind Label(EnergyRegion region) => region switch
    {
        EnergyRegion.Zero => MusicSectionKind.Silence,
        EnergyRegion.High => MusicSectionKind.HighEnergy,
        _ => MusicSectionKind.Unknown
    };

    private static TrackMusicSection[] BuildStructure(TrackEnergyPoint[] energy, CancellationToken token)
    {
        if (energy.Length == 0) return [];
        var sections = new List<TrackMusicSection>();
        long start = 0, end = 0;
        double weightedEnergy = 0;
        EnergyRegion previous = default;
        for (int i = 0; i < energy.Length; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            var point = energy[i];
            var region = Region(point);
            if (i == 0 || region != previous || end != point.StartFrame)
            {
                if (i > 0) sections.Add(new(start, end, Label(previous), (float)(weightedEnergy / (end - start))));
                start = point.StartFrame;
                weightedEnergy = 0;
                previous = region;
            }
            end = point.EndFrame;
            weightedEnergy += point.Energy * (double)(end - point.StartFrame);
        }
        sections.Add(new(start, end, Label(previous), (float)(weightedEnergy / (end - start))));
        return sections.ToArray();
    }

    private static TrackMeterSection[] BuildMeter(in MusicProfileInput w, CancellationToken token)
    {
        if (w.Rhythm is not { HasBeatGrid:true } rhythm || w.Points.Count == 0 ||
            w.FramesPerPoint > CanonicalPcmFormat.SampleRate / 10 || w.FramesPerPoint <= 0) return [];
        const int minimumBars = 5;
        var result=new List<TrackMeterSection>();
        int cursor=0;
        Span<double> sums=stackalloc double[4];
        Span<int> counts=stackalloc int[4], positives=stackalloc int[4];
        double[] strengthBuffer = [];
        foreach(var section in rhythm.Sections)
        {
            token.ThrowIfCancellationRequested();
            if (section is null || !double.IsFinite(section.Bpm) || section.Bpm < 40 || section.Bpm > 240 ||
                section.StartFrame < 0 || section.EndFrame <= section.StartFrame || section.EndFrame > w.TotalFrames) continue;
            while(cursor<rhythm.BeatFrames.Length&&rhythm.BeatFrames[cursor]<section.StartFrame)cursor++;
            int first=cursor;
            while(cursor<rhythm.BeatFrames.Length&&rhythm.BeatFrames[cursor]<section.EndFrame)cursor++;
            int count=cursor-first;
            if(count<3*minimumBars)continue;
            // A missing beat can rotate every later downbeat. Reject sections
            // containing such discontinuities rather than assuming a bar phase.
            double period = 60d * CanonicalPcmFormat.SampleRate / section.Bpm;
            bool discontinuous = false;
            for (int i=first+1; i<cursor; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (Math.Abs((rhythm.BeatFrames[i]-rhythm.BeatFrames[i-1])/period-1) > .35)
                { discontinuous=true; break; }
            }
            if(discontinuous)continue;
            if (strengthBuffer.Length < count) strengthBuffer = new double[count];
            var strength = strengthBuffer.AsSpan(0,count);
            double totalStrength = 0;
            for(int i=0;i<count;i++)
            {
                if((i&4095)==0)token.ThrowIfCancellationRequested();
                int bin=(int)Math.Min(w.Points.Count-1,rhythm.BeatFrames[first+i]/w.FramesPerPoint);
                double peak=0;
                for(int j=Math.Max(0,bin-1);j<=Math.Min(w.Points.Count-1,bin+1);j++)
                {
                    var p=w.Points[j];
                    peak=Math.Max(peak,.7*p.Low+.3*p.Mid);
                }
                strength[i]=peak;
                totalStrength += peak;
            }
            double mean=totalStrength/count;
            if(mean<.015)continue;
            // Compare repeated accents, requiring multiple complete bars.
            (int Meter,int Phase,double Score) best=(0,0,0),second=(0,0,0);
            for(int meter=3;meter<=4;meter++)
            {
                if(count<meter*minimumBars)continue;
                sums.Clear(); counts.Clear(); positives.Clear();
                for(int j=0;j<count;j++)
                {
                    if ((j & 4095) == 0) token.ThrowIfCancellationRequested();
                    int phase=j%meter;
                    sums[phase]+=strength[j]; counts[phase]++;
                    if(strength[j]>mean*1.1)positives[phase]++;
                }
                for(int phase=0;phase<meter;phase++)
                {
                    double strong=sums[phase],weak=totalStrength-strong;
                    int ns=counts[phase],nw=count-ns,positive=positives[phase];
                    double score=(strong/ns-weak/nw)/Math.Max(.015,mean)*(positive/(double)ns);
                    if(score>best.Score){second=best;best=(meter,phase,score);}
                    else if(score>second.Score)second=(meter,phase,score);
                }
            }
            if(best.Score<.22||best.Score-second.Score<.10)continue;
            int downbeatCount=1+(count-1-best.Phase)/best.Meter;
            var downbeats=new long[downbeatCount];
            for(int i=0;i<downbeatCount;i++)
                downbeats[i]=rhythm.BeatFrames[first+best.Phase+i*best.Meter];
            result.Add(new(section.StartFrame,section.EndFrame,best.Meter,
                (float)Math.Clamp((best.Score-second.Score)*.8,0,1),downbeats));
        }
        return result.ToArray();
    }
}
