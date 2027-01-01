using Laveyana.Audio.Playback;
using Laveyana.LavPulse.Tracks;
using System.Text.Json;

internal static partial class Program
{
    private static async Task CheckMixRhythmEvidenceAsync(string root)
    {
        const long total = 8 * Rate;
        var strong = MixTestRhythm(total, 0);
        var weak = MixTestRhythm(total, 0, confidence: .43f);
        var unsupported = MixTestRhythm(total, 0, confidence: .34f);
        Require(MixRhythmEvidence.HasSupportedRegion(strong, total) &&
            !MixRhythmEvidence.HasSupportedRegion(weak, total) &&
            MixRhythmEvidence.HasSupportedRegion(weak, total, accepted: true) &&
            !MixRhythmEvidence.HasSupportedRegion(unsupported, total, accepted: true) &&
            !MixRhythmEvidence.HasSupportedRegion(null, total) &&
            !MixRhythmEvidence.HasSupportedRegion(strong with { BeatFrames = [] }, total),
            "Mix evidence advertised missing or weak confirmed rhythm, or rejected supported rhythm.");
        Require(MixRhythmEvidence.HasSupportedRegion(strong with { Sections = [], Confidence = .50f }, total) &&
            !MixRhythmEvidence.HasSupportedRegion(strong with { Sections = [], Confidence = .49f }, total, accepted: true),
            "Legacy rhythm evidence did not match the planner's threshold.");
        long boundary = strong.BeatFrames[3];
        int remaining = strong.BeatFrames.Length - 3;
        var fragmented = strong with { Sections = [
            new(0, boundary, 120, .9f, 3, 3),
            new(boundary, total, 120, .2f, remaining, remaining)] };
        Require(!MixRhythmEvidence.HasSupportedRegion(fragmented, total, accepted: true),
            "A clipped three-beat fragment or weak region was marked mixable.");
        var later = fragmented with { Sections = [fragmented.Sections[0],
            fragmented.Sections[1] with { Confidence = .9f }] };
        Require(MixRhythmEvidence.HasSupportedRegion(later, total, accepted: true),
            "A supported later rhythm region was lost because the first section was clipped.");
        var malformed = strong with { BeatFrames = strong.BeatFrames.Reverse().ToArray() };
        Require(!MixRhythmEvidence.HasSupportedRegion(malformed, total), "Unsorted beats were advertised as mixable.");

        var wave = new TrackWaveform([], total, 1920) { Rhythm = weak };
        var track = new CachedTrack("Rhythm.mp3", Path.Combine(root, "mix-rhythm.pcm"), wave);
        Require(!track.HasMixRhythm && track.TrySetAcceptedRhythm(weak) && track.HasMixRhythm &&
            !track.TrySetAcceptedRhythm(malformed) && track.HasMixRhythm &&
            track.TrySetAcceptedRhythm(unsupported) && !track.HasMixRhythm &&
            track.TrySetAcceptedRhythm(null) && !track.HasMixRhythm,
            "The prepared track did not publish rhythm evidence atomically with its accepted grid.");

        string id = new string('A', 64);
        string file = Path.Combine(root, "mix-rhythm-reports.json");
        var proposal = new AdaptiveGridResult(AdaptiveGridAnalyzer.Version, total, weak, weak, [], weak.Sections);
        var report = new TrackIssueReport(id, "Rhythm.mp3", "Rhythm", null, "baseline", [])
        { AdaptiveGrid = proposal, UseAdaptiveGrid = true };
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new List<TrackIssueReport> { report },
            TrackReportJson.Default.ListTrackIssueReport));
        var store = new TrackReportStore(file);
        Require(!await store.ReadMixRhythmAsync(id, wave, false, default),
            "A preview incorrectly marked unloaded music as mixable.");
        await store.RestoreAcceptedGridAsync(id, track, default);
        var saved = await store.ReadTrackAsync(id, default);
        Require(await store.SetAcceptedGridAsync(id, track, saved!.AdaptiveGrid!.Grid, default) && track.HasMixRhythm,
            "Explicit acceptance did not publish supported rhythm evidence.");
        var restarted = new TrackReportStore(file);
        Require(await restarted.ReadMixRhythmAsync(id, wave, false, default),
            "Explicit supported rhythm did not survive restart for an unloaded track.");
        var changed = wave with { Rhythm = unsupported };
        Require(!await restarted.ReadMixRhythmAsync(id, changed, false, default),
            "Same-duration reanalysis incorrectly retained an old accepted rhythm marker.");
        await restarted.RestoreAcceptedGridAsync(id, track, default);
        Require(await restarted.SetAcceptedGridAsync(id, track, null, default) && !track.HasMixRhythm &&
            !await restarted.ReadMixRhythmAsync(id, wave, false, default),
            "Reset did not remove the marker both from the prepared and unloaded track.");
        await restarted.ClearAsync(default);
        Require(!await restarted.ReadMixRhythmAsync(id, wave, false, default),
            "Clearing reports retained a stale rhythm marker.");
        Console.WriteLine("OK: mix rhythm evidence, shared thresholds, accepted snapshot and persisted badge projection.");
    }
}
