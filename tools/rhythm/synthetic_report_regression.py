"""Score known synthetic MP3-pack references against fresh diagnostic grids.

Private archives remain local. References are bound to report tracks by the
SHA-256 of MP3 bytes, never by title, tags, or tap annotations. Whole-track
scores report zero offset and a caller-declared source-sample offset; optionally
check the packet skip metadata and decoded duration with local ffprobe. This is
known regression evidence, not an independent holdout or decoder delay fix.
"""

import argparse
import csv
import io
from collections import defaultdict
from fractions import Fraction
import hashlib
import json
from pathlib import Path, PurePosixPath
import subprocess
import tempfile
import zipfile

import numpy as np

from report_regression import (RATE, coordinates, grid, read_json,
                               summarize, unique_entries, verified_report)
from confidence_audit import describe, GRID_SUCCESS_F1, score_value
from event_confidence import beat_scores, event_row, summarize_events
from meter_coverage import checked_regions, decompose, KEYS
from rhythm_metrics import local_tempos, timing_errors
from rwc_sequence.slips import measure_slips, STATE_NAMES

TOLS = (20, 30, 50, 70, 100, 180)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def pack_inventory(archive):
    entries = unique_entries(archive)
    files = sorted(name for name in entries if name.startswith("audio/") and name.endswith(".mp3"))
    if not files:
        raise ValueError("empty synthetic MP3 pack")
    records = {}
    rates = set()
    for name in files:
        stem = PurePosixPath(name).stem
        data = read_json(archive, f"reference/{stem}.json")
        total, rate = data["sample_count"], data["sample_rate"]
        if (data["id"] != stem or type(total) is not int or total <= 0
                or type(rate) is not int or rate <= 0 or rate > 192000):
            raise ValueError("invalid reference identity or source clock")
        beats = data["beats"]
        if (not isinstance(beats, list) or type(data["beat_count"]) is not int
                or data["beat_count"] != len(beats) or len(beats) in (1, 2, 3)
                or any(type(v["downbeat"]) is not bool for v in beats)):
            raise ValueError("invalid reference beat inventory")
        positions = coordinates([v["sample"] for v in beats], total)
        downbeats = coordinates([v["sample"] for v in beats if v["downbeat"]], total)
        with archive.open(name) as stream:
            identity = hashlib.file_digest(stream, "sha256").hexdigest()
        if identity in records:
            raise ValueError("duplicate synthetic MP3 digest")
        records[identity] = dict(member=name, rate=rate, total=total,
                                 beats=positions, downbeats=downbeats)
        rates.add(rate)
    if len(rates) != 1:
        raise ValueError("fixed sample offset requires one source sample rate")
    return records, rates.pop()


def clock_frames(values, rate, offset):
    # Python's round uses nearest-even; Fraction avoids floating rounding at
    # the exact source-to-canonical clock conversion boundary.
    return [round(Fraction((int(v)+offset)*RATE, rate)) for v in values]


def counts(estimated, reference, ms):
    # Same exact, whole-track maximum-cardinality matches as the existing
    # timing matcher. Its secondary objective only affects residuals.
    return len(timing_errors(estimated, reference, ms*RATE//1000)), len(estimated), len(reference)


def metric(rows):
    summary = summarize(rows)
    if summary is None:
        return None
    summary["references"] = summary.pop("taps")
    hits, pred, refs = summary["hits"], summary["predictions"], summary["references"]
    summary["macro_precision"] = sum(h/p if p else 0. for h,p,r in rows)/len(rows)
    summary["macro_recall"] = sum(h/r if r else 0. for h,p,r in rows)/len(rows)
    summary["micro_precision"] = hits/pred if pred else 0.
    summary["micro_recall"] = hits/refs if refs else 0.
    return summary


def phase(errors):
    errors = np.concatenate(errors) if errors else np.empty(0)
    if not len(errors):
        return None
    return dict(matches=len(errors), signed_mean_ms=float(np.mean(errors)),
                mean_abs_ms=float(np.mean(abs(errors))),
                p95_abs_ms=float(np.quantile(abs(errors), .95)),
                p99_abs_ms=float(np.quantile(abs(errors), .99)))


def aggregate(items, offset):
    beats = {ms: [] for ms in TOLS}
    downbeats, residuals = [], []
    hits = [0, 0, 0]
    local = [0, 0, 0]
    negative = [0, 0, 0]
    grid_confidence, stable_tempo_confidence = [], []
    events = defaultdict(list)
    downbeat_coverage = dict.fromkeys(KEYS, 0)
    interval_diagnostics = []
    n = 0
    for item in items:
        reference, total, confirmed, down = (item[k] for k in ("reference", "total", "confirmed", "down"))
        ref = coordinates(clock_frames(reference["beats"], reference["rate"], offset), total)
        down_ref = coordinates(clock_frames(reference["downbeats"], reference["rate"], offset), total)
        for ms in (20, 70):
            events[f"confirmed_beats{ms}"].append(
                event_row(ref, confirmed, item["beat_scores"], ms*RATE//1000))
            if item["predicted"] is not None:
                events[f"all_predicted_beats{ms}"].append(
                    event_row(ref, item["predicted"], item["beat_scores"], ms*RATE//1000))
        events["meter_section_score_on_downbeats70"].append(
            event_row(down_ref, down, item["down_scores"], 70*RATE//1000))
        coverage = decompose(down_ref, confirmed, down, item["meter_regions"], 70*RATE//1000)
        for key, value in coverage.items():
            downbeat_coverage[key] += value
        if not len(ref):
            negative[0] += 1
            negative[1] += len(confirmed)
            negative[2] += len(down)
            continue
        n += 1
        interval_diagnostics.append(measure_slips(ref/RATE, confirmed))
        for ms in TOLS:
            beats[ms].append(counts(confirmed, ref, ms))
        h,p,r = beats[70][-1]
        grid_confidence.append((item["confidence"], 2*h/(p+r) >= GRID_SUCCESS_F1))
        if len(down_ref):
            downbeats.append(counts(down, down_ref, 70))
        residuals.append(-timing_errors(confirmed, ref, 70*RATE//1000)/(RATE/1000))
        # Static reference median BPM on the original integer PCM clock.
        ratio = (item["bpm"] or 0.)/(60*reference["rate"]/float(np.median(np.diff(reference["beats"]))))
        intervals = np.diff(reference["beats"])
        if np.mean(abs(intervals/np.median(intervals)-1) <= .04) >= .9:
            stable_tempo_confidence.append((item["confidence"], abs(ratio-1) <= .04))
        for i, factors in enumerate(((1,), (.5, 1, 2), (1/3, .5, 1, 2, 3))):
            hits[i] += int(any(abs(ratio/f-1) <= .04 for f in factors))
        centers = np.arange(4, total/RATE-4, 4)
        rt, et = local_tempos(ref/RATE, centers), local_tempos(confirmed/RATE, centers)
        valid = np.isfinite(rt)
        paired = valid & np.isfinite(et)
        local[0] += int(np.count_nonzero(paired & (abs(rt-et) <= .04*rt)))
        local[1] += int(np.count_nonzero(paired))
        local[2] += int(np.count_nonzero(valid))
    return dict(offset_source_samples=offset, beats={ms: metric(rows) for ms,rows in beats.items()},
                downbeats70=metric(downbeats), phase70=phase(residuals),
                global_tempo=dict(tracks=n, strict_hits=hits[0], octave_hits=hits[1], legacy_meter_hits=hits[2]),
                local_tempo=dict(correct=local[0], available=local[1], labeled=local[2]),
                grid_confidence70=describe(grid_confidence),
                stable_global_tempo_shared_rhythm_score=describe(stable_tempo_confidence),
                event_confidence_audit={name: summarize_events(rows) for name, rows in sorted(events.items())},
                downbeat_reference_coverage70=downbeat_coverage,
                interval_diagnostics=dict(
                    tracks=len(interval_diagnostics),
                    reference_domain_seconds=sum(row["domain_sec"] for row in interval_diagnostics),
                    state_seconds={name: sum(row["seconds"][name] for row in interval_diagnostics)
                                   for name in STATE_NAMES},
                    phase_episodes=sum(len(row["episodes"]) for row in interval_diagnostics),
                    boundary_jumps=sum(row["phase_boundary_jumps"] for row in interval_diagnostics)),
                negative_controls=dict(tracks=negative[0], false_beats=negative[1], false_downbeats=negative[2]))


def probe_packet_clock(pack, reference, total, offset):
    # Optional independent source metadata check; no decoder PCM or audio bytes
    # leave the local host. Never estimate an offset by optimizing beat scores.
    with tempfile.TemporaryDirectory() as directory:
        path = Path(directory)/"source.mp3"
        with pack.open(reference["member"]) as stream, path.open("wb") as tmp:
            for block in iter(lambda: stream.read(1024*1024), b""):
                tmp.write(block)
        # Closed before probing for Windows file-sharing compatibility.
        result = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "a:0",
                                 "-show_packets", "-show_streams", "-show_entries",
                                 "packet=duration,side_data_list:stream=sample_rate,time_base",
                                 "-of", "json", str(path)], capture_output=True, check=True)
    decoded = json.loads(result.stdout)
    packets, stream = decoded["packets"], decoded["streams"][0]
    rate = int(stream["sample_rate"])
    native = Fraction(stream["time_base"])*sum(p["duration"] for p in packets)*rate
    side = packets[0].get("side_data_list", [])
    skip = [s["skip_samples"] for s in side if s["side_data_type"] == "Skip Samples"]
    if len(skip) != 1 or rate != reference["rate"] or native.denominator != 1:
        raise ValueError("no unambiguous packet clock metadata")
    return skip[0] == offset, -(-int(native)*RATE//rate) == total


def csv_rows(bundle, name):
    with bundle.open(name) as stream, io.TextIOWrapper(stream, encoding="utf-8-sig", newline="") as reader:
        return list(csv.DictReader(reader))


def optional_score(value):
    return score_value(float(value)) if value not in (None, "") else None


def compare(pack, references, bundle, offset, verify_clock):
    entries = unique_entries(bundle)
    roots = {n.removesuffix("/annotations.json") for n in entries
             if n.startswith("tracks/") and n.endswith("/annotations.json")}
    summaries = {n.removesuffix("/diagnostics/rhythm-summary.json") for n in entries
                 if n.endswith("/diagnostics/rhythm-summary.json")}
    if not roots or roots != summaries:
        raise ValueError("incomplete report")
    seen, matched = set(), set()
    by_revision = defaultdict(list)
    clock_checks = [0, 0]
    for root in sorted(roots):
        diagnostic = root+"/diagnostics/"
        summary = read_json(bundle, diagnostic+"rhythm-summary.json")
        annotations = read_json(bundle, root+"/annotations.json")
        if (not isinstance(annotations, list) or len(annotations) != 1
                or annotations[0]["Id"] != summary["track"]):
            raise ValueError("mismatched report identity")
        identity = summary["track"].lower()
        if identity in seen:
            raise ValueError("duplicate report identity")
        seen.add(identity)
        if identity not in references:
            continue
        reference = references[identity]
        matched.add(identity)
        total = summary["audioFrames"]
        revision = summary["analyzerVersion"]
        if (summary["schemaVersion"] != 1 or summary["traceSchema"] != 18
                or summary["sampleRateHz"] != RATE or type(total) is not int or total <= 0
                or summary["outcome"] not in ("grid", "no-estimate", "low-confidence")
                or not isinstance(revision, str) or not revision):
            raise ValueError("unsupported rhythm schema or clock")
        metadata = bundle.read(diagnostic+"metadata.txt").decode("utf-8-sig").splitlines()
        if ("Origin: fresh analysis at export, not the saved report analysis.txt" not in metadata
                or "Decoder: NLayer" not in metadata):
            raise ValueError("expected fresh NLayer diagnostic analysis")
        beat_file = diagnostic+"beats.csv"
        if beat_file in entries:
            confirmed = grid(bundle, beat_file, total)
        elif summary["outcome"] == "no-estimate" and summary["beats"] == 0:
            confirmed = np.empty(0, dtype=np.int64)
        else:
            raise ValueError("missing grid export")
        if len(confirmed) != summary["beats"]:
            raise ValueError("invalid confirmed grid")
        prediction_file = diagnostic+"predicted-beats.csv"
        predicted = grid(bundle, prediction_file, total) if prediction_file in entries else None
        estimates = diagnostic+"beat-evidence.csv"
        evidence = []
        if estimates in entries:
            for row in csv_rows(bundle, estimates):
                if row["confirmed"] not in ("0", "1"):
                    raise ValueError("invalid beat evidence flag")
                evidence.append(dict(Frame=int(row["frame"]), Confirmed=row["confirmed"] == "1",
                                     Confidence=optional_score(row["confidence"])))
            if evidence and predicted is None:
                raise ValueError("missing predicted grid for beat evidence")
        beat_confidence = beat_scores(evidence, predicted, confirmed)
        down_file = diagnostic+"downbeats.csv"
        down = (grid(bundle, down_file, total) if down_file in entries
                else np.empty(0, dtype=np.int64))
        down_scores = ({int(row["frame"]): optional_score(row.get("confidence"))
                        for row in csv_rows(bundle, down_file)} if down_file in entries else {})
        section_file = diagnostic+"sections.csv"
        meter_regions = (checked_regions([(int(row["start_frame"]), int(row["end_frame_exclusive"]))
                                          for row in csv_rows(bundle, section_file)], total)
                         if section_file in entries and down_file in entries else None)
        if summary["outcome"] != "grid":
            confirmed = np.empty(0, dtype=np.int64)
        # Score profile downbeats as exported even if the beat grid abstained.
        bpm = summary["bpm"] if summary["outcome"] == "grid" else None
        if bpm is not None and (type(bpm) not in (int,float) or not np.isfinite(bpm) or bpm <= 0):
            raise ValueError("invalid BPM")
        if verify_clock:
            skip, duration = probe_packet_clock(pack, reference, total, offset)
            clock_checks[0] += int(skip)
            clock_checks[1] += int(duration)
        confidence = score_value(summary["confidence"]) if summary["outcome"] == "grid" else None
        by_revision[revision].append(dict(reference=reference, total=total,
                                          confirmed=confirmed, down=down, bpm=bpm, confidence=confidence,
                                          predicted=predicted, beat_scores=beat_confidence, down_scores=down_scores,
                                          meter_regions=meter_regions))
    if not matched:
        raise ValueError("no content-hash matches")
    return dict(pack_tracks=len(references), report_tracks=len(roots), matched_tracks=len(matched),
                missing_pack_tracks=len(references)-len(matched), unmatched_report_tracks=len(roots)-len(matched),
                missing_negative_controls=sum(1 for k,v in references.items() if k not in matched and not len(v["beats"])),
                packet_clock=(dict(checked=len(matched), matches_declared_skip=clock_checks[0],
                                   matches_untrimmed_packet_length=clock_checks[1]) if verify_clock else None),
                cohorts={revision: dict(tracks=len(items), raw=aggregate(items, 0),
                                        fixed_offset=aggregate(items, offset))
                         for revision,items in sorted(by_revision.items())})


def evaluate(pack_path, report_path, offset, *, verify_clock=False):
    if type(offset) is not int or offset < 0:
        raise ValueError("declare a nonnegative fixed source-sample offset")
    with zipfile.ZipFile(pack_path) as pack, verified_report(report_path) as bundle:
        references, rate = pack_inventory(pack)
        result = compare(pack, references, bundle, offset, verify_clock)
    return dict(schema=1, reference="known generated synthetic regression, not independent holdout",
                pack_sha256=digest(pack_path), report_sha256=digest(report_path),
                sample_rate=RATE, source_sample_rate=rate, fixed_offset_source_samples=offset,
                fixed_offset_ms=offset*1000/rate,
                clock_note="fixed metadata/assumed offset is a sensitivity variant, not verified PCM leading alignment",
                confidence_target="nonempty reference whole-track F1 >= 0.8 at 70 ms (uncalibrated score)",
                **result)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pack", type=Path)
    parser.add_argument("report", type=Path)
    parser.add_argument("--offset-source-samples", type=int, required=True)
    parser.add_argument("--verify-mp3-clock", action="store_true", help="requires local ffprobe")
    args = parser.parse_args()
    print(json.dumps(evaluate(args.pack, args.report, args.offset_source_samples,
                              verify_clock=args.verify_mp3_clock), indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
