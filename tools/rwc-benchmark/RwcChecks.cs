using Laveyana.Audio.Playback;
using System.Text.Json;

internal static class RwcChecks
{
    internal static void Run()
    {
        Require(RwcCatalog.Works == 315 && RwcCatalog.Recordings == 328, "Dataset inventories must differ.");
        Require(RwcCatalog.Complete(328, 0, 0) && !RwcCatalog.Complete(315, 0, 0) &&
            !RwcCatalog.Complete(328, 1, 0) && !RwcCatalog.Complete(328, 0, 1), "Incorrect completion policy.");
        Require(RwcCatalog.IsRecording("RWC_G058C") && RwcCatalog.IsRecording("RWC_P065") &&
            !RwcCatalog.IsRecording("RWC_X065") && !RwcCatalog.IsRecording("RWC_G10a"), "Recording syntax.");
        var catalog = new[] { "\uFEFFRWCID;Title" }.Concat(Enumerable.Range(1, 328)
            .Select(i => $"RWC_C{i:D3};Fixture")).ToArray();
        Require(RwcCatalog.Read(catalog).Contains("rwc_c328"), "Expected inventory is case-insensitive.");
        try
        {
            RwcCatalog.Read(catalog.Append(catalog[^1]));
            throw new InvalidOperationException("Duplicate inventory row was accepted.");
        }
        catch (InvalidDataException) { }

        string[] tail = ["t;beat", ".1;1", ".9;2", "1.6;3", "2.4;1", "3.2;2"];
        var strict = RwcReference.Read(tail, 2.15, clipTail: false);
        var clipped = RwcReference.Read(tail, 2.15, clipTail: true);
        Require(strict.Status == "invalid" && strict.ClippedCount == 0 && strict.OutsideTailCount == 2,
            "Strict evaluation changed the reference.");
        Require(clipped.Status == "ok" && clipped.OriginalCount == 5 && clipped.ClippedCount == 2 &&
            clipped.Beats.SequenceEqual(new[] { .1, .9, 1.6 }) && clipped.Downbeats.SequenceEqual(new[] { .1 }),
            "Physical-domain clipping must preserve count, order, and downbeat labels.");
        string[] boundary = ["t;beat", "0;1", ".5;2", "1;3", "1.09;4"];
        Require(RwcReference.Read(boundary, 1, false).Beats.Length == 4 &&
            RwcReference.Read(boundary, 1, true).Beats.Length == 2, "Historical tolerance changed.");
        Require(RwcReference.Read(["t;beat", "-.02;1", ".5;2", "1.4;3"], 1, true).Status == "invalid" &&
            RwcReference.Read(["t;beat", "0;1", "1;2", ".5;3"], 1, true).Status == "invalid",
            "Clipping accepted an incompatible clock.");
        Require(RwcReference.Read(["t;beat", "0;1", "2;2"], 1, true).Status == "invalid",
            "Clipping accepted a one-beat prefix.");

        int rate = PlaybackFormat.SampleRate;
        var score = RwcMetrics.Score([.5,1.0], new() { ["joint"] = [rate/2, rate/2, rate/2+rate/20, rate] })["joint"];
        Require(score.Count == 6 && score["at20ms"].Hits == 2 && score["at180ms"].Hits == 2 &&
            score.Values.All(x => x.ReferenceCount == 2 && x.PredictedCount == 3), "Score denominators changed.");
        var totals = new RwcMetrics();
        totals.Add("RWC-P.zip", 2, new() { ["joint"] = score });
        totals.Add("RWC-G.zip", 3, new());
        var whole = JsonSerializer.SerializeToElement(totals.Snapshot()).GetProperty("all")
            .GetProperty("joint").GetProperty("at70ms");
        Require(whole.GetProperty("tracks").GetInt32() == 2 &&
            whole.GetProperty("referenceCount").GetInt32() == 5 &&
            whole.GetProperty("tracksWithPath").GetInt32() == 1,
            "A missing candidate was removed from the global denominator.");
        Require(RwcOptions.Parse(["a", "b", "c", "--report", "summary", "--clip-reference-tail"]) is
            { Mode: RwcReportMode.Summary, ClipReferenceTail: true, Quick: false } &&
            RwcOptions.Parse(["a", "b", "c", "--quick"]) is { Mode: RwcReportMode.Standard, Quick: true },
            "Benchmark modes are incompatible with the old quick option.");
        Console.WriteLine("RWC inventory, domain, scoring and report options passed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
