#!/usr/bin/env python3
"""Replay numeric intelligent-automix gate/trace invariants, not audio or grid analysis."""
import argparse
import collections
import csv
import hashlib
import io
import json
import math
import zipfile

TRACE = "audio/intelligent-automix-starts.csv"
PREFIX = "intelligentAutoMix"
REASONS = (
    "NoPreparedPlan", "Aligned", "UnsupportedOverlap", "MissingOrInvalidGrid",
    "DistantIntro", "NoBoundedAnchor", "InsufficientPairs", "WeakLocalRhythm",
    "IncompatibleTempo", "UnmeteredBoundary", "PhaseMismatch", "HarmonyClash",
    "SpeedChanged", "RhythmChanged", "SuccessorAdvanced", "SuccessorTooShort",
    "MissedBoundary", "SuccessorNotReadyAtBoundary", "OverlapChanged",
)
COLUMNS = (
    "traceSequence", "startSequence", "startAgeMs", "reason", "configuredFadeFrames",
    "actualFadeFrames", "outgoingTotalFrames", "outgoingStartFrame", "incomingStartFrame",
    "speed", "waitedForAlignedSuccessor", "plannedFadeFrames", "plannedMatchedBeats",
    "plannedMeanPhaseErrorFrames", "plannedMaximumPhaseErrorFrames", "plannedOutgoingBpm",
    "plannedIncomingBpm", "plannedSelectionScore", "plannedOutgoingAccepted", "plannedIncomingAccepted",
)


COMPLETION_COLUMNS = ("completedReplacedFrames", "completedStarvedReads")
COLUMNS_V2 = COLUMNS + COMPLETION_COLUMNS
EXTENDED_COLUMNS = ("manual", "enhanced", "plannedStartFrame", "plannedIncomingRate",
                    "plannedOutgoingStride", "plannedIncomingStride", "appliedIncomingRate", "preparedAudioReady")
COLUMNS_V3 = COLUMNS_V2 + EXTENDED_COLUMNS
COLUMNS_V4 = COLUMNS_V3 + ("plannedIncomingStartFrame",)
COLUMNS_V5 = COLUMNS_V4 + ("masterTempo", "plannedOutgoingRate")

def require(condition, message):
    if not condition:
        raise ValueError(message)


def nonnegative(value):
    result = int(value)
    require(result >= 0, "negative count or frame coordinate")
    return result


def finite(value):
    result = float(value)
    require(math.isfinite(result), "non-finite trace metric")
    return result


def boolean(value):
    require(value in ("True", "False"), "invalid Boolean trace metric")
    return value == "True"


def read_entry(archive, path, limit, inventory=None):
    entries = [entry for entry in archive.infolist() if entry.filename == path]
    require(len(entries) == 1 and entries[0].file_size <= limit, f"invalid bounded entry: {path}")
    with archive.open(entries[0]) as stream:
        data = stream.read(limit + 1)
    require(len(data) <= limit, f"oversized entry: {path}")
    if inventory is not None:
        expected = inventory.get(path)
        require(expected is not None and expected["bytes"] == len(data) and
                expected["sha256"] == hashlib.sha256(data).hexdigest(),
                f"manifest mismatch: {path}")
    return data


def check_row(row, rate, max_block_frames=None):
    reason = row["reason"]
    require(reason in REASONS, "unknown outcome reason")
    configured = nonnegative(row["configuredFadeFrames"])
    actual = nonnegative(row["actualFadeFrames"])
    outgoing_total = nonnegative(row["outgoingTotalFrames"])
    outgoing_start = nonnegative(row["outgoingStartFrame"])
    incoming_start = nonnegative(row["incomingStartFrame"])
    speed = finite(row["speed"])
    waited = boolean(row["waitedForAlignedSuccessor"])
    require(configured <= 12 * rate and actual <= configured and outgoing_start <= outgoing_total
            and .75 <= speed <= 1.25, "invalid actual transition geometry")
    require(actual == 0 or actual >= 2, "one-frame promotion should have no actual overlap")
    # At unity rate, output overlap cannot consume more than the remaining source frames.
    require(speed != 1 or actual <= outgoing_total - outgoing_start + (1 if row.get("masterTempo") == "True" else 0),
            "actual overlap exceeds outgoing tail at unity speed")
    has_plan = bool(row["plannedFadeFrames"])
    master = boolean(row["masterTempo"]) if "masterTempo" in row else False
    outgoing_rate = finite(row["plannedOutgoingRate"]) if row.get("plannedOutgoingRate") else 1
    if "plannedOutgoingRate" in row:
        require(bool(row["plannedOutgoingRate"]) == has_plan and .8 <= outgoing_rate <= 1.2,
                "invalid planned outgoing rate")
        require(master or outgoing_rate == 1, "non-native outgoing rate without master tempo")
    extended = "manual" in row
    manual = boolean(row["manual"]) if extended else False
    enhanced = boolean(row["enhanced"]) if extended else False
    entry = nonnegative(row["plannedIncomingStartFrame"]) if row.get("plannedIncomingStartFrame") else 0
    if "plannedIncomingStartFrame" in row:
        require(bool(row["plannedIncomingStartFrame"]) == has_plan and entry <= 30 * rate and
                (entry == 0 or enhanced), "invalid planned incoming entry")
    if extended:
        applied = finite(row["appliedIncomingRate"])
        prepared = boolean(row["preparedAudioReady"])
        require(.8 <= applied <= 1.2 and (reason == "Aligned" or applied == 1),
                "invalid applied incoming rate")
        require(not enhanced or has_plan, "enhanced flag without plan")
        require(reason != "Aligned" or prepared, "aligned decision lacked prepared audio")
        if not has_plan:
            require(not any(row[name] for name in EXTENDED_COLUMNS[2:6]), "extended geometry without plan")
    plan_columns = COLUMNS[11:]
    require(all(bool(row[column]) == has_plan for column in plan_columns), "partially fabricated plan metrics")
    require(not has_plan or reason not in REASONS[2:12], "planner rejection should not have a plan")
    require(reason != "NoPreparedPlan" or not has_plan, "unexpected retained plan")
    require(has_plan or reason in ("NoPreparedPlan", "SpeedChanged", *REASONS[2:12]),
            "runtime fallback without retained plan")
    require(not waited or has_plan, "readiness wait without a retained plan")
    if has_plan:
        fade = nonnegative(row["plannedFadeFrames"])
        pairs = nonnegative(row["plannedMatchedBeats"])
        mean = finite(row["plannedMeanPhaseErrorFrames"])
        peak = nonnegative(row["plannedMaximumPhaseErrorFrames"])
        out_bpm = finite(row["plannedOutgoingBpm"])
        in_bpm = finite(row["plannedIncomingBpm"])
        finite(row["plannedSelectionScore"])
        boolean(row["plannedOutgoingAccepted"])
        boolean(row["plannedIncomingAccepted"])
        require(rate <= fade <= configured and (manual or configured - fade <= min(rate, configured // 3)),
                "planned overlap outside bounded tail")
        require(4 <= pairs <= 64 and 40 <= out_bpm <= 240 and 40 <= in_bpm <= 240,
                "invalid paired beat/tempo evidence")
        if enhanced:
            planned_rate = finite(row["plannedIncomingRate"])
            os, ins = int(row["plannedOutgoingStride"]), int(row["plannedIncomingStride"])
            planned_start = nonnegative(row["plannedStartFrame"])
            require((os, ins) in ((1, 1), (2, 1), (1, 2)) and .8 <= planned_rate <= 1.2,
                    "invalid extended tempo/metric geometry")
            require(abs((out_bpm * outgoing_rate / os) / (in_bpm / ins) - planned_rate) <= .001 + 1e-12,
                    "planned incoming rate does not match local tempo")
            if master:
                available_frames = math.ceil((outgoing_total - planned_start) / outgoing_rate - 1e-9)
                require(planned_start <= outgoing_total and fade <= available_frames and (manual or fade == available_frames),
                        "master boundary exceeds source")
            else:
                require(planned_start + fade <= outgoing_total and (manual or planned_start + fade == outgoing_total),
                        "extended boundary exceeds source")
            tolerance = min(rate * 35 // 1000, rate * 60 * os / (out_bpm * outgoing_rate) * .10)
        else:
            require(abs(out_bpm / in_bpm - 1) <= .035 + 1e-12, "planned tempo difference exceeds gate")
            tolerance = min(rate * 35 // 1000, rate * 60 / in_bpm * .10)
        require(0 <= mean <= peak and peak <= tolerance + 1e-9 and mean <= tolerance * .55 + 1e-9,
                "stored phase evidence exceeds alignment gate")
        if reason == "Aligned":
            if master:
                require(enhanced and abs(speed - outgoing_rate) < .001 + 1e-12 and
                        incoming_start == entry and actual == fade and abs(outgoing_start - planned_start) <= 1 and
                        abs(applied - planned_rate) <= 1e-9,
                        "aligned master transition did not execute its planned geometry")
            else:
                require(speed == 1 and incoming_start == entry and actual == fade and
                        (outgoing_start == planned_start and abs(applied - planned_rate) <= 1e-9 if enhanced
                         else outgoing_total - outgoing_start == fade),
                        "aligned decision did not execute its exact planned geometry" if enhanced else "aligned decision did not execute its exact planned tail")
        if reason in ("MissedBoundary", "SuccessorNotReadyAtBoundary"):
            require((outgoing_start > planned_start if enhanced else outgoing_total - outgoing_start < fade) and
                    waited == (reason == "SuccessorNotReadyAtBoundary"),
                    "missed boundary has contradictory timing/readiness evidence")
    if reason == "SpeedChanged":
        require(speed != 1 or master, "speed fallback did not change speed")
    if max_block_frames is not None:
        replaced, reads = (row[column] for column in COMPLETION_COLUMNS)
        require(bool(replaced) == bool(reads), "partial completion evidence")
        if replaced:
            frames, count = nonnegative(replaced), nonnegative(reads)
            require(count <= frames <= count * max_block_frames,
                    "inconsistent completed PCM gap counts")
            require(actual > 0 or frames == 0, "zero-overlap promotion cannot contain fade gaps")
    return reason


def summarize_window(configured, rows, rate, completion_supported):
    """Describe only audited retained starts at this configured overlap, never lifetime counts."""
    reasons = collections.Counter(row["reason"] for row in rows)
    actual = [int(row["actualFadeFrames"]) for row in rows]
    aligned = [row for row in rows if row["reason"] == "Aligned"]
    ms = 1000 / rate
    completed = [row for row in rows if row.get("completedReplacedFrames")]
    gap_frames = sum(int(row["completedReplacedFrames"]) for row in completed)
    gap_reads = sum(int(row["completedStarvedReads"]) for row in completed)
    return {
        "configuredFadeFrames": configured,
        "configuredFadeMs": configured * ms,
        "auditedStarts": len(rows),
        "alignedStarted": len(aligned),
        "fallbackStarted": len(rows) - len(aligned),
        "zeroOverlapStarts": actual.count(0),
        "waitedForAlignedSuccessorStarts": sum(
            row["waitedForAlignedSuccessor"] == "True" for row in rows),
        "minimumActualFadeMs": min(actual) * ms,
        "meanActualFadeMs": sum(actual) / len(actual) * ms,
        "maximumActualFadeMs": max(actual) * ms,
        # Rejected or stale plan geometry must never be treated as executed alignment.
        "alignedMeanOfPlanMeanPhaseErrorMs": (
            sum(float(row["plannedMeanPhaseErrorFrames"]) for row in aligned) / len(aligned) * ms
            if aligned else None),
        "alignedMaximumPlanPhaseErrorMs": (
            max(int(row["plannedMaximumPhaseErrorFrames"]) for row in aligned) * ms
            if aligned else None),
        # Schema 1 cannot distinguish a completed transition from an observed
        # start. Even schema 2 may omit completion (e.g. mid-fade export).
        "observedCompletions": len(completed) if completion_supported else None,
        "completionNotObservedStarts": len(rows) - len(completed) if completion_supported else None,
        "completedWithSubstitutedPcm": sum(int(row["completedReplacedFrames"]) > 0 for row in completed)
        if completed else None,
        "completedReplacedFrames": gap_frames if completed else None,
        "completedReplacedMs": gap_frames * ms if completed else None,
        "completedStarvedReads": gap_reads if completed else None,
        "reasons": dict(sorted(reasons.items())),
    }


def audit(archive):
    manifest = json.loads(read_entry(archive, "manifest.json", 128 * 1024))
    inventory = {item["path"]: item for item in manifest["entries"]}
    config = json.loads(read_entry(archive, "configuration.json", 64 * 1024, inventory))
    schema = config.get(PREFIX + "TraceSchema")
    require(schema in ("1", "2", "3", "4", "5"), "unsupported or absent automix trace schema")
    require(config.get(PREFIX + "CountsScope") == "exporting-playback-session-lifetime", "ambiguous counter scope")
    rate = nonnegative(config["sampleRateHz"])
    require(rate > 0, "invalid sample rate")
    max_block_frames = nonnegative(config["maxBlockFrames"]) if schema in ("2", "3", "4", "5") else None
    require(max_block_frames is None or 0 < max_block_frames <= rate, "invalid render block bound")
    aligned = nonnegative(config[PREFIX + "AlignedStarted"])
    fallback = nonnegative(config[PREFIX + "FallbackStarted"])
    traced = nonnegative(config[PREFIX + "TraceCount"])
    cleared = nonnegative(config[PREFIX + "TraceClearedThrough"])
    retained = nonnegative(config[PREFIX + "TraceRetained"])
    totals = {reason: nonnegative(config[PREFIX + "Reason." + reason]) for reason in REASONS}
    require(totals["Aligned"] == aligned and sum(totals.values()) == aligned + fallback,
            "inconsistent outcome counters")
    require(cleared <= traced <= aligned + fallback and retained == min(traced - cleared, 64),
            "trace scope/capacity does not match counters")
    visible = collections.Counter()
    by_window = collections.defaultdict(list)
    if TRACE in archive.namelist():
        require(retained > 0, "unexpected trace for empty history")
        data = read_entry(archive, TRACE, 64 * 1024, inventory)
        reader = csv.DictReader(io.StringIO(data.decode("utf-8")))
        require(tuple(reader.fieldnames or ()) == (COLUMNS_V5 if schema == "5" else COLUMNS_V4 if schema == "4" else COLUMNS_V3 if schema == "3" else COLUMNS_V2 if schema == "2" else COLUMNS),
                "unexpected trace columns")
        last_start, last_age, count = 0, math.inf, 0
        for row in reader:
            count += 1
            require(count <= retained, "trace exceeds declared retention")
            require(None not in row and all(value is not None for value in row.values()), "invalid trace row width")
            sequence = nonnegative(row["traceSequence"])
            start = nonnegative(row["startSequence"])
            age = finite(row["startAgeMs"])
            require(sequence == traced - retained + count and last_start < start <= aligned + fallback
                    and start >= sequence and 0 <= age <= last_age, "non-monotonic or missing trace sequence")
            visible[check_row(row, rate, max_block_frames)] += 1
            by_window[int(row["configuredFadeFrames"])].append(row)
            last_start, last_age = start, age
        require(count == retained and all(count <= totals[reason] for reason, count in visible.items()),
                "retained outcomes disagree with session totals")
    return {
        "sampleRateHz": rate,
        "traceSchema": schema,
        "alignedStarted": aligned,
        "fallbackStarted": fallback,
        "reasons": totals,
        "retainedTraceRows": retained,
        "auditedTraceRows": sum(visible.values()),
        "tracePresent": TRACE in archive.namelist(),
        "completionEvidenceAvailable": schema in ("2", "3", "4", "5") and bool(visible),
        "windowSummariesScope": "audited retained starts and observed queue promotions only; not lifetime completion counters",
        "windowSummaries": [summarize_window(window, rows, rate, schema in ("2", "3", "4", "5"))
                            for window, rows in sorted(by_window.items())],
        "scope": "numeric start and queue promotion evidence only; not full plan reconstruction, native output, PCM reconstruction, or perceptual verification",
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", help="LavPulse diagnostics ZIP exported with trace schema 1–5")
    args = parser.parse_args()
    try:
        with zipfile.ZipFile(args.archive) as source:
            result = audit(source)
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, csv.Error, zipfile.BadZipFile) as error:
        parser.exit(2, f"{parser.prog}: error: {error}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()



