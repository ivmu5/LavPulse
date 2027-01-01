using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Laveyana.Audio.Playback;

internal static class AutomixStudyChecks
{
    private const int Rate = PlaybackFormat.SampleRate;
    private const long Frames = 16L * Rate;
    private const string Secret = "private-study-fixture";
    private const string SectionsHeader = "start_frame,end_frame_exclusive,bpm,confidence,onsets,matched_beats";

    internal static void Run(string directory)
    {
        string standalone = Path.Combine(directory, "automix-study-standalone.zip");
        Create(standalone, zip =>
        {
            WriteGrid(zip, Secret + "/a/", Secret + "-id-a");
            WriteGrid(zip, Secret + "/b/", Secret + "-id-b");
            WriteGrid(zip, Secret + "/weak/", Secret + "-id-weak", weak: true);
            WriteNoEstimate(zip, Secret + "/empty/", Secret + "-id-empty");
            Write(zip, Secret + "/irrelevant.audio", "not a usable source; this must not be opened by the study");
        });
        var result = AutomixStudyReplay.Analyze(AutomixStudyArchive.Read(standalone));
        Require(result.Tracks == 4 && result.ConfirmedGridTracks == 2 && result.TracksWithMixEvidence == 2 &&
            result.OrderedPairs == 12 && result.Windows.Select(w => w.WindowMilliseconds)
                .SequenceEqual(new[] { 2500, 4000, 6000, 8000, 12000 }), "Study projection or window counts changed.");
        foreach (var row in result.Windows)
        {
            Require(row.OrderedPairs == 12 && row.Baseline.AcceptedPairs == 2 && row.Centered.AcceptedPairs == 2 &&
                row.Baseline.Rejections.GetValueOrDefault(nameof(IntelligentAutoMixStartReason.MissingOrInvalidGrid)) == 10 &&
                row.Centered.Rejections.GetValueOrDefault(nameof(IntelligentAutoMixStartReason.MissingOrInvalidGrid)) == 10 &&
                row.Baseline.Rejections.Values.Sum() == 10 && row.Centered.Rejections.Values.Sum() == 10 &&
                row.Common.Pairs == 2 && row.RescuedPairs == 0 && row.LostPairs == 0 && row.NeitherAcceptedPairs == 10 &&
                row.Common.CenteredEqualMeanErrorPairs == 2 && row.Common.CenteredLowerMeanErrorPairs == 0 &&
                row.Common.CenteredHigherMeanErrorPairs == 0 && row.Common.CenteredMinusBaselineMeanPhaseErrorMs == 0 &&
                row.Baseline.MeanOfPlanMeanPhaseErrorMs == 0 && row.Centered.MaximumPlanPhaseErrorMs == 0 &&
                row.Baseline.MeanPlannedFadeMs == row.WindowMilliseconds,
                "Study lost no-grid denominators or misreported exact aligned pairs.");
        }

        string nested = Path.Combine(directory, "automix-study-nested.zip");
        Create(nested, zip =>
        {
            using (var destination = zip.CreateEntry(AutomixStudyArchive.NestedReport).Open())
            using (var source = File.OpenRead(standalone)) source.CopyTo(destination);
            Write(zip, Secret + "/irrelevant.jsonl", "invalid unrelated data");
        });
        string json = AutomixStudyReplay.Serialize(result);
        string nestedJson = AutomixStudyReplay.Serialize(AutomixStudyReplay.Analyze(AutomixStudyArchive.Read(nested)));
        Require(json == nestedJson && !json.Contains(Secret, StringComparison.Ordinal) &&
            !json.Contains(standalone, StringComparison.Ordinal), "Study output depends on ZIP layout or leaks input identity.");

        string negative = Path.Combine(directory, "automix-study-negative.zip");
        Create(negative, zip =>
        {
            WriteNoEstimate(zip, "empty1/", Secret + "-empty1");
            WriteNoEstimate(zip, "empty2/", Secret + "-empty2");
        });
        var negatives = AutomixStudyReplay.Analyze(AutomixStudyArchive.Read(negative));
        Require(negatives.Windows.All(row => row.OrderedPairs == 2 && row.NeitherAcceptedPairs == 2 &&
            row.Baseline.AcceptedPairs == 0 && row.Centered.AcceptedPairs == 0 &&
            row.Baseline.MeanOfPlanMeanPhaseErrorMs is null && row.Centered.MaximumPlanPhaseErrorMs is null &&
            row.Common.CenteredMinusBaselineMeanPhaseErrorMs is null),
            "No-estimate projections must not fabricate phase measurements.");

        Reject(directory, "missing-table", zip => WriteGrid(zip, Secret + "/", Secret, missingSection: true));
        Reject(directory, "count", zip => WriteGrid(zip, Secret + "/", Secret, wrongCount: true));
        Reject(directory, "coordinates", zip => WriteGrid(zip, Secret + "/", Secret, duplicateBeat: true));
        Reject(directory, "clock", zip => WriteGrid(zip, Secret + "/", Secret, sampleRate: 44100));
        Reject(directory, "outcome", zip => WriteGrid(zip, Secret + "/", Secret, wrongOutcome: true));
        Reject(directory, "duplicate-id", zip =>
        {
            WriteNoEstimate(zip, "a/", Secret);
            WriteNoEstimate(zip, "b/", Secret);
        });
        Reject(directory, "duplicate-entry", zip =>
        {
            WriteNoEstimate(zip, Secret + "/", Secret);
            Write(zip, Secret + "/rhythm-summary.json", "{}");
        });
        Reject(directory, "oversized-summary", zip =>
            Write(zip, Secret + "/rhythm-summary.json", new string('x', 64 * 1024 + 1)));
        Reject(directory, "too-many-tracks", zip =>
        {
            for (int i = 0; i <= AutomixStudyArchive.MaximumTracks; i++)
                WriteNoEstimate(zip, i + "/", Secret + i);
        });
        Reject(directory, "no-summary", zip => Write(zip, Secret + "/unrelated.json", "{}"));
        Console.WriteLine("OK: bounded rhythm-only automix ZIP replay, aggregate accounting and input rejection.");
    }

    private static void Reject(string directory, string suffix, Action<ZipArchive> fill)
    {
        string path = Path.Combine(directory, "automix-study-bad-" + suffix + ".zip");
        Create(path, fill);
        try
        {
            _ = AutomixStudyArchive.Read(path);
            throw new InvalidOperationException("Malformed study archive was accepted: " + suffix);
        }
        catch (AutomixStudyInputException ex)
        {
            Require(!ex.Message.Contains(Secret, StringComparison.Ordinal) &&
                !ex.Message.Contains(path, StringComparison.Ordinal), "Invalid study error leaked input identity.");
        }
    }

    private static void WriteGrid(ZipArchive zip, string prefix, string identity, bool weak = false,
        bool wrongCount = false, bool missingSection = false, bool duplicateBeat = false,
        int sampleRate = Rate, bool wrongOutcome = false)
    {
        long[] beats = Enumerable.Range(0, 32).Select(n => Rate / 10L + n * (Rate / 2L)).ToArray();
        if (duplicateBeat) beats[1] = beats[0];
        Write(zip, prefix + "rhythm-summary.json", JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            sampleRateHz = sampleRate,
            audioFrames = Frames,
            track = identity,
            outcome = weak || wrongOutcome ? "low-confidence" : "grid",
            bpm = 120,
            confidence = weak ? .2f : .9f,
            beats = beats.Length + (wrongCount ? 1 : 0),
            tempoSections = weak ? 0 : 1
        }));
        Write(zip, prefix + "beats.csv", "frame\n" +
            string.Join("\n", beats.Select(b => b.ToString(CultureInfo.InvariantCulture))) + "\n");
        if (!missingSection)
            Write(zip, prefix + "sections.csv", SectionsHeader + "\n" + (weak ? "" :
                string.Create(CultureInfo.InvariantCulture, $"0,{Frames},120,0.9,{beats.Length},{beats.Length}\n")));
    }

    private static void WriteNoEstimate(ZipArchive zip, string prefix, string identity) =>
        Write(zip, prefix + "rhythm-summary.json", JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            sampleRateHz = Rate,
            audioFrames = Frames,
            track = identity,
            outcome = "no-estimate",
            beats = 0,
            tempoSections = 0
        }));

    private static void Create(string path, Action<ZipArchive> fill)
    {
        using var output = File.Create(path);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        fill(zip);
    }

    private static void Write(ZipArchive zip, string key, string value)
    {
        using var output = zip.CreateEntry(key).Open();
        using var writer = new StreamWriter(output, new UTF8Encoding(false));
        writer.Write(value);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
