using Laveyana.Audio.Analysis.Rhythm;

using Laveyana.Audio.Playback;

internal static partial class Program
{
    private static void CheckBeatGridRefinement()
    {
        const int hop = 480;
        const long period = 33000;
        const long offset = 9600;
        var beats = Enumerable.Range(0, 40).Select(i => offset + i * period).ToArray();
        long total = beats[^1] + period;
        var section = new TrackTempoSection(0, total, 88, .8f, 80, beats.Length)
            { SubdivisionFactor = 2 };
        var grid = new TrackBeatGrid(88, beats[0], .8f, [])
        {
            BeatFrames = beats,
            PredictedBeatFrames = beats,
            BeatEstimates = beats.Select(f => new TrackBeatEstimate(f, .8f, 0, true, false, true)).ToArray(),
            Sections = [section]
        };
        RhythmEnergy[] MakeEnergy(bool strongMidpoints)
        {
            var energy = Enumerable.Repeat(new RhythmEnergy(.01f, .01f, .01f),
                (int)((total - 1) / hop + 1)).ToArray();
            foreach (long frame in beats)
            {
                energy[(int)Math.Round(frame / (double)hop)] = new(.9f, .4f, .2f);
                for (int quarter = 1; quarter <= 3; quarter++)
                {
                    int i = (int)Math.Round((frame + quarter * period / 4d) / hop);
                    if (i >= energy.Length) continue;
                    energy[i] = strongMidpoints && quarter == 2
                        ? new(.1f, .9f, .5f) : new(.01f, .01f, .5f);
                }
            }
            return energy;
        }

        var energy = MakeEnergy(true);
        var refined = RhythmGridRefinement.Refine(grid, energy, hop, total, default);
        double expected = 120d * PlaybackFormat.SampleRate / period;
        Require(RhythmAnalyzer.IsValid(refined, total) &&
            Math.Abs(refined.Bpm - expected) < 1e-8 &&
            Math.Abs(refined.Sections[0].Bpm - expected) < 1e-8 &&
            refined.Sections[0].SubdivisionFactor == 1 &&
            refined.BeatFrames.Length == beats.Length * 2 - 1 &&
            refined.BeatFrames.Where((_, i) => i % 2 == 0).SequenceEqual(beats) &&
            refined.BeatFrames.Where((_, i) => i % 2 == 1)
                .SequenceEqual(beats.Take(beats.Length - 1).Select(f => f + period / 2)) &&
            refined.BeatEstimates.Where((_, i) => i % 2 == 0).SequenceEqual(grid.BeatEstimates),
            "Corroborated half-time grid was not refined without moving existing beats.");

        var slow = RhythmGridRefinement.Refine(grid, MakeEnergy(false), hop, total, default);
        Require(slow.BeatFrames.SequenceEqual(beats) &&
            Math.Abs(slow.Bpm - expected / 2) < 1e-8 &&
            RhythmAnalyzer.IsValid(slow, total),
            "Hi-hat subdivisions alone promoted the octave or stable BPM remained quantized.");

        var quiet = energy.Select(e => new RhythmEnergy(e.Low * .01f, e.Mid * .01f, e.High * .01f)).ToArray();
        Require(RhythmGridRefinement.Refine(grid, quiet, hop, total, default).BeatFrames
            .SequenceEqual(refined.BeatFrames), "Metric refinement depended on track gain.");

        // One uncertain prediction in an otherwise valid section must not be
        // silently replaced by the octave correction.
        long uncertain = beats[4] + period / 2;
        var predictions = grid.BeatEstimates.Append(new TrackBeatEstimate(uncertain, .1f, 0, false, false, false))
            .OrderBy(e => e.Frame).ToArray();
        var withPrediction = grid with
        {
            BeatEstimates = predictions,
            PredictedBeatFrames = predictions.Select(e => e.Frame).ToArray()
        };
        var unchanged = RhythmGridRefinement.Refine(withPrediction, energy, hop, total, default);
        Require(unchanged.BeatFrames.SequenceEqual(beats) &&
            unchanged.BeatEstimates.SequenceEqual(predictions),
            "An uncertain prediction was overwritten by a metric refinement.");

        // Adjacent equal-tempo sections with asymmetric evidence must not
        // produce a spurious 2:1 change across a breakdown.
        long boundary = beats[20] - period / 4;
        var divided = grid with
        {
            Sections =
            [
                section with { EndFrame = boundary, MatchedBeats = 20 },
                section with { StartFrame = boundary, MatchedBeats = 20 }
            ]
        };
        var weak = MakeEnergy(false);
        Array.Copy(weak, (int)(boundary / hop), energy, (int)(boundary / hop),
            energy.Length - (int)(boundary / hop));
        var across = RhythmGridRefinement.Refine(divided, energy, hop, total, default);
        Require(across.BeatFrames.SequenceEqual(beats) &&
            across.Sections.All(s => Math.Abs(s.Bpm - expected / 2) < 1e-8),
            "Unequal evidence across same-tempo sections created an artificial octave change.");

        // A moving tempo is not the fixed lattice required by this stage.
        var rampBeats = Enumerable.Range(0, 40).Select(i => offset + i * period - 100L * i * (i - 1)).ToArray();
        var ramp = grid with
        {
            BeatFrames = rampBeats,
            PredictedBeatFrames = rampBeats,
            BeatEstimates = rampBeats.Select(f => new TrackBeatEstimate(f, .8f, 0, true, false, true)).ToArray()
        };
        Require(RhythmGridRefinement.Refine(ramp, MakeEnergy(true), hop, total, default).BeatFrames
            .SequenceEqual(rampBeats), "A tempo ramp was interpreted as a stable octave.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            RhythmGridRefinement.Refine(grid, energy, hop, total, cancelled.Token);
            throw new InvalidOperationException("Grid refinement ignored cancellation.");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("OK: evidence-gated metric refinement, stable tempo, quiet masters and ambiguous sections.");
    }
}
