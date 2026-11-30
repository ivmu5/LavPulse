using System.Text.Json.Serialization;
using Laveyana.Audio.Playback;

internal readonly record struct BeatScore(
    [property: JsonPropertyName("hits")] int Hits,
    [property: JsonPropertyName("referenceCount")] int ReferenceCount,
    [property: JsonPropertyName("predictedCount")] int PredictedCount,
    [property: JsonPropertyName("precision")] double Precision,
    [property: JsonPropertyName("recall")] double Recall,
    [property: JsonPropertyName("f1")] double F1,
    [property: JsonPropertyName("meanSignedErrorMs")] double? MeanSignedErrorMs,
    [property: JsonPropertyName("meanAbsoluteErrorMs")] double? MeanAbsoluteErrorMs);

internal sealed class RwcMetrics
{
    private static readonly int[] Tolerances = [20, 30, 50, 70, 100, 180];
    private readonly Dictionary<(string Collection, string Path, string Tolerance), Totals> _totals = [];
    private readonly Dictionary<string, (int Tracks, long References)> _coverage = [];

    internal static Dictionary<string, Dictionary<string, BeatScore>> Score(double[] reference,
        Dictionary<string, long[]> candidates)
    {
        var row = new Dictionary<string, Dictionary<string, BeatScore>>(candidates.Count);
        foreach (var (path, frames) in candidates)
        {
            var predicted = frames.Distinct().Order().Select(f => f / (double)PlaybackFormat.SampleRate).ToArray();
            var scores = new Dictionary<string, BeatScore>(Tolerances.Length);
            foreach (int ms in Tolerances)
            {
                string name = $"at{ms}ms";
                scores.Add(name, Score(reference, predicted, ms / 1000d));
            }
            row.Add(path, scores);
        }
        return row;
    }

    internal void Add(string collection, int referenceCount, Dictionary<string, Dictionary<string, BeatScore>> row)
    {
        CountReference("all", referenceCount);
        CountReference(collection, referenceCount);
        foreach (var (path, scores) in row)
            foreach (var (window, score) in scores)
            {
                Accumulate("all", path, window, score);
                Accumulate(collection, path, window, score);
            }
    }

    internal object Snapshot()
    {
        string[] paths = _totals.Keys.Select(key => key.Path).Distinct().Order().ToArray();
        var absent = new Totals();
        return _coverage.ToDictionary(group => group.Key, group => paths.ToDictionary(path => path,
            path => Tolerances.Select(ms => $"at{ms}ms").ToDictionary(window => window, window =>
                _totals.GetValueOrDefault((group.Key, path, window), absent).Snapshot(group.Value))));
    }

    private void CountReference(string collection, int count)
    {
        var (tracks, references) = _coverage.GetValueOrDefault(collection);
        _coverage[collection] = (tracks + 1, references + count);
    }

    private void Accumulate(string collection, string path, string window, BeatScore score)
    {
        var key = (collection, path, window);
        if (!_totals.TryGetValue(key, out var totals)) _totals.Add(key, totals = new Totals());
        totals.Add(score);
    }

    private static BeatScore Score(double[] reference, double[] predicted, double tolerance)
    {
        int i = 0, j = 0, hits = 0;
        double signed = 0, absolute = 0;
        while (i < reference.Length && j < predicted.Length)
        {
            double delta = predicted[j] - reference[i];
            if (delta < -tolerance) ++j;
            else if (delta > tolerance) ++i;
            else
            {
                signed += delta;
                absolute += Math.Abs(delta);
                ++hits;
                ++i;
                ++j;
            }
        }
        return new(hits, reference.Length, predicted.Length,
            predicted.Length == 0 ? 0 : hits / (double)predicted.Length,
            hits / (double)reference.Length, 2d * hits / (reference.Length + predicted.Length),
            hits == 0 ? null : 1000 * signed / hits, hits == 0 ? null : 1000 * absolute / hits);
    }

    private sealed class Totals
    {
        private long _hits, _pred;
        private int _paths, _nonempty;
        private double _f1;
        internal void Add(BeatScore score)
        {
            _hits += score.Hits;
            _pred += score.PredictedCount;
            _f1 += score.F1;
            ++_paths;
            if (score.PredictedCount > 0) ++_nonempty;
        }

        internal object Snapshot((int Tracks, long References) coverage) => new
        {
            tracks = coverage.Tracks, tracksWithPath = _paths, tracksWithPredictions = _nonempty,
            referenceCount = coverage.References, predictedCount = _pred, hits = _hits,
            macroF1 = _f1 / coverage.Tracks, microF1 = 2d * _hits / (coverage.References + _pred),
            microPrecision = _pred == 0 ? 0 : _hits / (double)_pred, microRecall = _hits / (double)coverage.References
        };
    }
}
