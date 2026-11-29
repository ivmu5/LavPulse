namespace Laveyana.Audio.Playback;

internal static partial class RhythmJointDecoder
{
    internal const int BeamWidth=16;
    private const int MaxBeamSeeds = 16;
    private readonly record struct Node(int Bpm,int Phase,double Tempo,double Evidence,double Score,int Parent);

    private static (RhythmAuditPath Best,RhythmAuditPath Alternative) Joint(Input input,double[,] scores,
        long total,CancellationToken token)
    {
        int n=input.Centers.Length;var history=new Node[n][];
        Span<double> bestScores = stackalloc double[PhaseCount];
        Span<int> parents = stackalloc int[PhaseCount];
        Span<int> peaks = stackalloc int[6];
        Span<double> peakScores = stackalloc double[peaks.Length];
        var seeds = new List<int>(MaxBeamSeeds);
        var candidates = new Node[MaxBeamSeeds * PhaseCount];
        var keys = new (double Score, int Order)[candidates.Length];
        for(int w=0;w<n;w++)
        {
            token.ThrowIfCancellationRequested();int center=input.Centers[w];
            seeds.Clear();
            void Add(int bpm)
            {
                if (bpm < MinBpm || bpm > MaxBpm || seeds.Count == MaxBeamSeeds) return;
                foreach (int seed in seeds)
                    if (Math.Abs(seed - bpm) <= 1) return;
                seeds.Add(bpm);
            }
            int peakCount = 0;
            for (int j = 0; j < TempoCount; j++)
            {
                double evidence = scores[w,j];
                if ((j > 0 && evidence < scores[w,j-1]) || (j < TempoCount - 1 && evidence < scores[w,j+1]))
                    continue;
                double score = evidence - Prior[j];
                // Insert strictly ahead of weaker peaks. Scanning in BPM
                // order retains ascending BPM when two scores are equal.
                int k = Math.Min(peakCount, peaks.Length - 1);
                if (peakCount == peaks.Length && score <= peakScores[k]) continue;
                for (; k > 0 && score > peakScores[k-1]; k--)
                {
                    peaks[k] = peaks[k-1];
                    peakScores[k] = peakScores[k-1];
                }
                peaks[k] = MinBpm + j;
                peakScores[k] = score;
                peakCount = Math.Min(peakCount + 1, peaks.Length);
            }
            foreach(int bpm in peaks[..peakCount])Add(bpm);
            if(w>0)
                for (int i = 0; i < Math.Min(history[w-1].Length, 4); i++) Add(history[w-1][i].Bpm);
            foreach(int bpm in peaks[..Math.Min(peakCount, 2)])
            {
                Add(bpm*2);Add((int)Math.Round(bpm/2d));Add((int)Math.Round(bpm*1.5));Add((int)Math.Round(bpm/1.5));
            }
            int candidateCount = 0;
            foreach(int bpm in seeds)
            {
                double frequency=bpm/(60d*Rate);
                var profile=Fold(input,Math.Max(0,center-200),Math.Min(input.Length,center+201),i=>(i-center)*frequency);
                double evidence=scores[w,bpm-MinBpm];
                bestScores.Fill(w == 0 ? 0 : double.NegativeInfinity);
                parents.Fill(-1);
                if (w > 0)
                {
                    var previous = history[w-1];
                    // For each target phase, visit predecessors in their
                    // original order. Their tempo and predicted phase can
                    // be reused across all target bins.
                    for (int j = 0; j < previous.Length; j++)
                    {
                        Node a = previous[j];
                        double predicted = a.Phase / (double)PhaseCount + (a.Bpm + bpm) * Stride / (120d * Rate);
                        double tempoCost = TempoCosts[a.Bpm-MinBpm,bpm-MinBpm];
                        for (int p = 0; p < PhaseCount; p++)
                        {
                            double phaseError = Math.Abs(WrapSigned(p / (double)PhaseCount - predicted));
                            double value = a.Score - (tempoCost + .50 * phaseError);
                            if (value > bestScores[p])
                            {
                                bestScores[p] = value;
                                parents[p] = j;
                            }
                        }
                    }
                }
                for(int p=0;p<PhaseCount;p++)
                {
                    double phase=profile[(PhaseCount-p)%PhaseCount];
                    double emission=evidence-Prior[bpm-MinBpm]+1.5*phase;
                    double score = bestScores[p] + emission;
                    candidates[candidateCount] = new(bpm,p,evidence,phase,score,parents[p]);
                    keys[candidateCount] = (-score, candidateCount);
                    candidateCount++;
                }
            }
            Array.Sort(keys, 0, candidateCount);
            var chosen = new Node[BeamWidth];
            int count = 0;
            for (int i = 0; i < candidateCount; i++)
            {
                Node node = candidates[keys[i].Order];
                bool overlaps = false;
                for (int j = 0; j < count; j++)
                {
                    Node prior = chosen[j];
                    if (Math.Abs(prior.Bpm - node.Bpm) > 1 ||
                        Math.Abs(WrapSigned((prior.Phase - node.Phase) / (double)PhaseCount)) >= .12)
                        continue;
                    overlaps = true;
                    break;
                }
                if (overlaps) continue;
                chosen[count++] = node;
                if (count == BeamWidth) break;
            }
            if (count < chosen.Length) Array.Resize(ref chosen, count);
            history[w] = chosen;
        }
        var primaryStates=Backtrack(history,0,input,token);
        RhythmAuditState[] alternateStates=[];
        for(int k=1;k<history[^1].Length;k++)
        {
            if (!IsDistinct(history, k, primaryStates, token)) continue;
            alternateStates = Backtrack(history, k, input, token);
            break;
        }
        return (Reconstruct(primaryStates,input,total,token),
            alternateStates.Length==0?RhythmAuditPath.Empty:Reconstruct(alternateStates,input,total,token));
    }

    private static bool IsDistinct(Node[][] history, int candidate, RhythmAuditState[] primary, CancellationToken token)
    {
        int count = 0, required = Math.Max(1, (history.Length + 3) / 4);
        for (int w = history.Length - 1; w >= 0; w--)
        {
            token.ThrowIfCancellationRequested();
            var node = history[w][candidate];
            var first = primary[w];
            if (Math.Abs(first.Bpm - node.Bpm) > .04 * first.Bpm ||
                Math.Abs(WrapSigned(first.PhaseCycles - node.Phase / (double)PhaseCount)) >= .20)
                if (++count >= required) return true;
            candidate = node.Parent;
        }
        return false;
    }

    private static RhythmAuditState[] Backtrack(Node[][] history,int winner,Input input,CancellationToken token)
    {
        int n=history.Length;var states=new RhythmAuditState[n];
        for(int w=n-1;w>=0;w--)
        {
            token.ThrowIfCancellationRequested();var node=history[w][winner];
            // Beam members are retained in descending score order.
            double other = history[w][winner == 0 && history[w].Length > 1 ? 1 : 0].Score;
            states[w]=new(input.Centers[w]*(long)Hop,node.Bpm,node.Phase/(double)PhaseCount,node.Tempo,node.Evidence,node.Score-other);
            winner=node.Parent;
        }
        return states;
    }

    private static RhythmAuditPath Reconstruct(RhythmAuditState[] states,Input input,long total,CancellationToken token)
    {
        int n=states.Length;
        var cycles=new double[input.Length];cycles[0]=states[0].PhaseCycles;
        for(int w=0;w<n;w++)
        {
            token.ThrowIfCancellationRequested();
            int start=input.Centers[w],end=w+1<n?input.Centers[w+1]:input.Length-1;
            double first=states[w].Bpm/(60*Rate),last=w+1<n?states[w+1].Bpm/(60*Rate):first;
            bool jump=Math.Abs(first-last)>.08*Math.Max(first,last);
            double Advance(int delta)
            {
                double length=Math.Max(1,end-start),x=delta/length;
                return jump?first*Math.Min(delta,length/2)+last*Math.Max(0,delta-length/2):
                    delta*(first+.5*(last-first)*x);
            }
            double predicted=cycles[start]+Advance(end-start);
            double correction=w+1<n?WrapSigned(states[w+1].PhaseCycles-predicted):0;
            for(int i=start+1;i<=end;i++)cycles[i]=cycles[start]+Advance(i-start)+correction*(i-start)/Math.Max(1,end-start);
        }
        return new(states,Emit(input,cycles,total,token));
    }
}
