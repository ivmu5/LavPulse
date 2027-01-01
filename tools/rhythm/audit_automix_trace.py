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


def check_row(row, rate):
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
    require(speed != 1 or actual <= outgoing_total - outgoing_start,
            "actual overlap exceeds outgoing tail at unity speed")
    has_plan = bool(row["plannedFadeFrames"])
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
        require(rate <= fade <= configured and configured - fade <= min(rate, configured // 3),
                "planned overlap outside bounded tail")
        require(4 <= pairs <= 64 and 40 <= out_bpm <= 240 and 40 <= in_bpm <= 240,
                "invalid paired beat/tempo evidence")
        require(abs(out_bpm / in_bpm - 1) <= .035 + 1e-12, "planned tempo difference exceeds gate")
        tolerance = min(rate * 35 // 1000, rate * 60 / in_bpm * .10)
        require(0 <= mean <= peak and peak <= tolerance + 1e-9 and mean <= tolerance * .55 + 1e-9,
                "stored phase evidence exceeds alignment gate")
        if reason == "Aligned":
            require(speed == 1 and incoming_start == 0 and outgoing_total - outgoing_start == actual == fade,
                    "aligned decision did not execute its exact planned tail")
        if reason in ("MissedBoundary", "SuccessorNotReadyAtBoundary"):
            require(outgoing_total - outgoing_start < fade and
                    waited == (reason == "SuccessorNotReadyAtBoundary"),
                    "missed boundary has contradictory timing/readiness evidence")
    if reason == "SpeedChanged":
        require(speed != 1, "speed fallback did not change speed")
    return reason


def summarize_window(configured, rows, rate):
    """Describe only audited retained starts at this configured overlap, never lifetime counts."""
    reasons = collections.Counter(row["reason"] for row in rows)
    actual = [int(row["actualFadeFrames"]) for row in rows]
    aligned = [row for row in rows if row["reason"] == "Aligned"]
    ms = 1000 / rate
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
        "reasons": dict(sorted(reasons.items())),
    }


def audit(archive):
    manifest = json.loads(read_entry(archive, "manifest.json", 128 * 1024))
    inventory = {item["path"]: item for item in manifest["entries"]}
    config = json.loads(read_entry(archive, "configuration.json", 64 * 1024, inventory))
    require(config.get(PREFIX + "TraceSchema") == "1", "unsupported or absent automix trace schema")
    require(config.get(PREFIX + "CountsScope") == "exporting-playback-session-lifetime", "ambiguous counter scope")
    rate = nonnegative(config["sampleRateHz"])
    require(rate > 0, "invalid sample rate")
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
        require(tuple(reader.fieldnames or ()) == COLUMNS, "unexpected trace columns")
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
            visible[check_row(row, rate)] += 1
            by_window[int(row["configuredFadeFrames"])].append(row)
            last_start, last_age = start, age
        require(count == retained and all(count <= totals[reason] for reason, count in visible.items()),
                "retained outcomes disagree with session totals")
    return {
        "sampleRateHz": rate,
        "alignedStarted": aligned,
        "fallbackStarted": fallback,
        "reasons": totals,
        "retainedTraceRows": retained,
        "auditedTraceRows": sum(visible.values()),
        "tracePresent": TRACE in archive.namelist(),
        "windowSummariesScope": "audited retained starts only; not lifetime counters or completed transitions",
        "windowSummaries": [summarize_window(window, rows, rate)
                            for window, rows in sorted(by_window.items())],
        "scope": "numeric decision evidence only; not full plan reconstruction, PCM, or perceptual verification",
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", help="LavPulse diagnostics ZIP exported with trace schema 1")
    args = parser.parse_args()
    try:
        with zipfile.ZipFile(args.archive) as source:
            result = audit(source)
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, csv.Error, zipfile.BadZipFile) as error:
        parser.exit(2, f"{parser.prog}: error: {error}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
