using System.Diagnostics;
using System.Text;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Diagnostics;

internal sealed partial class DiagnosticSession
{
    internal const string IntelligentAutoMixTracePath = "audio/intelligent-automix-starts.csv";

    // This is a snapshot of the exporting playback session, not journal data.
    // Avoid including it for captures, other sessions, track/date/operation
    // selections or error-only exports where its scope cannot be guaranteed.
    internal bool IncludesCurrentAutomixTrace(DiagnosticSelection selection) =>
        (selection.Categories & DiagnosticCategory.Audio) != 0 &&
        (selection.Session is null || selection.Session == Id) &&
        selection.Since is null && selection.Until is null && selection.Operation is null &&
        selection.Track is null && (selection.Tracks is null or { Count: 0 }) &&
        selection.Capture is null && !selection.ErrorsOnly;

    private static byte[] SerializeIntelligentAutoMixTrace(IntelligentAutoMixDiagnostics evidence)
    {
        var csv = new StringBuilder("traceSequence,startSequence,startAgeMs,reason,configuredFadeFrames,actualFadeFrames," +
            "outgoingTotalFrames,outgoingStartFrame,incomingStartFrame,speed,waitedForAlignedSuccessor,plannedFadeFrames," +
            "plannedMatchedBeats,plannedMeanPhaseErrorFrames,plannedMaximumPhaseErrorFrames,plannedOutgoingBpm,plannedIncomingBpm," +
            "plannedSelectionScore,plannedOutgoingAccepted,plannedIncomingAccepted\n");
        foreach (var start in evidence.RecentStarts)
        {
            double age = Stopwatch.GetElapsedTime(start.TimestampTicks, evidence.CapturedTimestampTicks).TotalMilliseconds;
            // Numeric fields and enum names only; no escaping of user text is
            // needed because the render trace cannot carry names, IDs or paths.
            csv.Append(FormattableString.Invariant(
                $"{start.TraceSequence},{start.StartSequence},{age:R},{start.Reason},{start.ConfiguredFadeFrames},{start.ActualFadeFrames},{start.OutgoingTotalFrames},{start.OutgoingStartFrame},{start.IncomingStartFrame},{start.Speed:R},{start.WaitedForAlignedSuccessor},{start.PlannedFadeFrames},{start.PlannedMatchedBeats},{start.PlannedMeanPhaseErrorFrames:R},{start.PlannedMaximumPhaseErrorFrames},{start.PlannedOutgoingBpm:R},{start.PlannedIncomingBpm:R},{start.PlannedSelectionScore:R},{start.PlannedOutgoingAccepted},{start.PlannedIncomingAccepted}\n"));
        }
        return Encoding.UTF8.GetBytes(csv.ToString());
    }
}
