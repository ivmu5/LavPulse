using System.Diagnostics;
using System.Globalization;
using System.Text;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Diagnostics;

internal sealed partial class DiagnosticSession
{
    internal const string IntelligentAutoMixTraceSchema = "2";
    internal const string IntelligentAutoMixTracePath = "audio/intelligent-automix-starts.csv";

    // Keep the configuration and the serialized trace on the same captured
    // snapshot and schema, including the archive fixtures.
    internal static void AddIntelligentAutoMixConfiguration(Dictionary<string, string> configuration,
        IntelligentAutoMixDiagnostics evidence)
    {
        configuration["intelligentAutoMixAlignedStarted"] = evidence.AlignedStarted.ToString(CultureInfo.InvariantCulture);
        configuration["intelligentAutoMixFallbackStarted"] = evidence.FallbackStarted.ToString(CultureInfo.InvariantCulture);
        configuration["intelligentAutoMixCountsScope"] = "exporting-playback-session-lifetime";
        configuration["intelligentAutoMixTraceSchema"] = MasterTempoTrace(evidence) ? "5" : OffsetTrace(evidence) ? "4" : ExtendedTrace(evidence) ? "3" : IntelligentAutoMixTraceSchema;
        configuration["intelligentAutoMixTraceCount"] = evidence.TraceCount.ToString(CultureInfo.InvariantCulture);
        configuration["intelligentAutoMixTraceClearedThrough"] = evidence.TraceClearedThrough.ToString(CultureInfo.InvariantCulture);
        configuration["intelligentAutoMixTraceRetained"] = evidence.RecentStarts.Length.ToString(CultureInfo.InvariantCulture);
        foreach (var reason in evidence.Reasons)
            configuration["intelligentAutoMixReason." + reason.Reason] = reason.Count.ToString(CultureInfo.InvariantCulture);
    }

    // This is a snapshot of the exporting playback session, not journal data.
    // Avoid including it for captures, other sessions, track/date/operation
    // selections or error-only exports where its scope cannot be guaranteed.
    internal bool IncludesCurrentAutomixTrace(DiagnosticSelection selection) =>
        (selection.Categories & DiagnosticCategory.Audio) != 0 &&
        (selection.Session is null || selection.Session == Id) &&
        selection.Since is null && selection.Until is null && selection.Operation is null &&
        selection.Track is null && (selection.Tracks is null or { Count: 0 }) &&
        selection.Capture is null && !selection.ErrorsOnly;

    private static bool MasterTempoTrace(IntelligentAutoMixDiagnostics evidence) =>
        evidence.RecentStarts.Any(start => start.MasterTempo || start.PlannedOutgoingRate is not null and not 1);

    private static bool OffsetTrace(IntelligentAutoMixDiagnostics evidence) =>
        evidence.RecentStarts.Any(start => start.PlannedIncomingStartFrame is > 0);

    private static bool ExtendedTrace(IntelligentAutoMixDiagnostics evidence) =>
        evidence.RecentStarts.Any(start => start.Manual || start.Enhanced);

    private static byte[] SerializeIntelligentAutoMixTrace(IntelligentAutoMixDiagnostics evidence)
    {
        bool master = MasterTempoTrace(evidence);
        bool offset = master || OffsetTrace(evidence);
        bool extended = offset || ExtendedTrace(evidence);
        var csv = new StringBuilder("traceSequence,startSequence,startAgeMs,reason,configuredFadeFrames,actualFadeFrames," +
            "outgoingTotalFrames,outgoingStartFrame,incomingStartFrame,speed,waitedForAlignedSuccessor,plannedFadeFrames," +
            "plannedMatchedBeats,plannedMeanPhaseErrorFrames,plannedMaximumPhaseErrorFrames,plannedOutgoingBpm,plannedIncomingBpm," +
            "plannedSelectionScore,plannedOutgoingAccepted,plannedIncomingAccepted,completedReplacedFrames,completedStarvedReads");
        if (extended) csv.Append(",manual,enhanced,plannedStartFrame,plannedIncomingRate,plannedOutgoingStride,plannedIncomingStride,appliedIncomingRate,preparedAudioReady");
        if (offset) csv.Append(",plannedIncomingStartFrame");
        if (master) csv.Append(",masterTempo,plannedOutgoingRate");
        csv.Append('\n');
        foreach (var start in evidence.RecentStarts)
        {
            double age = Stopwatch.GetElapsedTime(start.TimestampTicks, evidence.CapturedTimestampTicks).TotalMilliseconds;
            // Numeric fields and enum names only; no escaping of user text is
            // needed because the render trace cannot carry names, IDs or paths.
            csv.Append(FormattableString.Invariant(
                $"{start.TraceSequence},{start.StartSequence},{age:R},{start.Reason},{start.ConfiguredFadeFrames},{start.ActualFadeFrames},{start.OutgoingTotalFrames},{start.OutgoingStartFrame},{start.IncomingStartFrame},{start.Speed:R},{start.WaitedForAlignedSuccessor},{start.PlannedFadeFrames},{start.PlannedMatchedBeats},{start.PlannedMeanPhaseErrorFrames:R},{start.PlannedMaximumPhaseErrorFrames},{start.PlannedOutgoingBpm:R},{start.PlannedIncomingBpm:R},{start.PlannedSelectionScore:R},{start.PlannedOutgoingAccepted},{start.PlannedIncomingAccepted},{start.CompletedReplacedFrames},{start.CompletedStarvedReads}"));
            if (extended) csv.Append(FormattableString.Invariant(
                $",{start.Manual},{start.Enhanced},{start.PlannedStartFrame},{start.PlannedIncomingRate:R},{start.PlannedOutgoingStride},{start.PlannedIncomingStride},{start.AppliedIncomingRate:R},{start.PreparedAudioReady}"));
            if (offset) csv.Append(FormattableString.Invariant($",{start.PlannedIncomingStartFrame}"));
            if (master) csv.Append(FormattableString.Invariant($",{start.MasterTempo},{start.PlannedOutgoingRate:R}"));
            csv.Append('\n');
        }
        return Encoding.UTF8.GetBytes(csv.ToString());
    }
}



