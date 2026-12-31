"""Compare exported grids with sparse manual taps; never use as ground truth.

Only schema-2 diagnostics and schema-18 rhythm traces are supported. Output
aggregates by analyzer revision; no file/track names or annotations are emitted.
"""

import argparse
from collections import defaultdict
from contextlib import contextmanager
import csv
import hashlib
import io
import json
from pathlib import Path
import tempfile
import zipfile

import numpy as np

from baseline_corpus import unique_object
from confidence_audit import describe, GRID_SUCCESS_F1, score_value
from rhythm_metrics import series_counts

RATE = 48000
TOLERANCES = (70, 180)
ENTRY = "analyzer/track-report.zip"


def read_json(archive, name):
    return json.loads(archive.read(name), object_pairs_hook=unique_object)


def unique_entries(archive):
    names = archive.namelist()
    if len(names) != len(set(names)):
        raise ValueError("duplicate archive entries")
    return set(names)


def coordinates(values, total):
    if (not isinstance(values, list) or
            any(type(x) is not int or not 0 <= x < total for x in values) or
            any(a >= b for a, b in zip(values, values[1:]))):
        raise ValueError("invalid or unordered frame coordinates")
    return np.asarray(values, dtype=np.int64)


def grid(archive, name, total):
    with archive.open(name) as stream, io.TextIOWrapper(stream, encoding="utf-8-sig", newline="") as reader:
        rows = csv.DictReader(reader)
        if not rows.fieldnames or "frame" not in rows.fieldnames:
            raise ValueError("missing frame column")
        return coordinates([int(row["frame"]) for row in rows], total)


def counts(predicted, taps, ms):
    hits, predictions, references = series_counts(
        predicted, taps, ms*RATE//1000, RATE,
        observation_padding=max(TOLERANCES)*RATE//1000)
    return int(hits), int(predictions), int(references)


def f1(row):
    h, p, r = row
    return 2*h/(p+r) if p+r else 0.


def summarize(rows):
    if not rows:
        return None
    h, p, r = map(sum, zip(*rows))
    return dict(tracks=len(rows), hits=h, predictions=p, taps=r,
                macro_f1=sum(map(f1, rows))/len(rows),
                micro_f1=2*h/(p+r) if p+r else 0.)


def compare(bundle):
    entries = unique_entries(bundle)
    roots = sorted(name.removesuffix("/annotations.json") for name in entries
                   if name.startswith("tracks/") and name.endswith("/annotations.json"))
    summaries = {name.removesuffix("/diagnostics/rhythm-summary.json")
                 for name in entries if name.endswith("/diagnostics/rhythm-summary.json")}
    if not roots or set(roots) != summaries:
        raise ValueError("incomplete or empty report")
    cohorts = defaultdict(list)
    identities = set()
    for root in roots:
        diagnostic = root+"/diagnostics/"
        summary = read_json(bundle, diagnostic+"rhythm-summary.json")
        annotations = read_json(bundle, root+"/annotations.json")
        if (not isinstance(annotations, list) or len(annotations) != 1
                or annotations[0]["Id"] != summary["track"] or summary["track"] in identities):
            raise ValueError("missing, mismatched or duplicate track identity")
        identities.add(summary["track"])
        total = summary["audioFrames"]
        if (summary["schemaVersion"] != 1 or summary["traceSchema"] != 18
                or summary["sampleRateHz"] != RATE or type(total) is not int or total <= 0):
            raise ValueError("unsupported diagnostic clock or schema")
        if summary["outcome"] not in ("grid", "no-estimate", "low-confidence"):
            raise ValueError("unsupported rhythm outcome")
        beat_file = diagnostic+"beats.csv"
        if beat_file in entries:
            confirmed = grid(bundle, beat_file, total)
        elif summary["outcome"] == "no-estimate" and summary["beats"] == 0:
            confirmed = np.empty(0, dtype=np.int64)
        else:
            raise ValueError("missing grid export")
        if len(confirmed) != summary["beats"]:
            raise ValueError("grid does not match summary")
        if summary["outcome"] != "grid":
            confirmed = np.empty(0, dtype=np.int64)
        row = annotations[0]
        taps = coordinates([x["Frame"] for x in row.get("EffectiveBeatTaps") or []], total)
        revision = summary["analyzerVersion"]
        if not isinstance(revision, str) or not revision:
            raise ValueError("missing analyzer revision")
        item = dict(taps=len(taps))
        cohorts[revision].append(item)
        if len(taps) < 4:
            continue
        item["confirmed"] = {ms: counts(confirmed, taps, ms) for ms in TOLERANCES}
        item["confidence"] = (score_value(summary["confidence"]) if summary["outcome"] == "grid" else None,
                              f1(item["confirmed"][70]) >= GRID_SUCCESS_F1)
        if diagnostic+"joint-beats.csv" in entries:
            joint = grid(bundle, diagnostic+"joint-beats.csv", total)
            item["joint"] = {ms: counts(joint, taps, ms) for ms in TOLERANCES}
        adaptive = row.get("AdaptiveGrid")
        if adaptive is not None:
            if adaptive["TotalFrames"] != total:
                raise ValueError("adaptive grid clock mismatch")
            edited = coordinates(adaptive["Grid"]["BeatFrames"], total)
            if not adaptive["Grid"]["HasBeatGrid"]:
                edited = np.empty(0, dtype=np.int64)
            item["adaptive"] = {ms: counts(edited, taps, ms) for ms in TOLERANCES}
    result = {}
    for revision, items in sorted(cohorts.items()):
        selected = [item for item in items if "confirmed" in item]
        result[revision] = dict(tracks=len(items), excluded_insufficient_taps=len(items)-len(selected),
                                observed_taps=sum(item["taps"] for item in selected),
                                confirmed={ms: summarize([item["confirmed"][ms] for item in selected])
                                           for ms in TOLERANCES},
                                confidence_proxy70=describe(item["confidence"] for item in selected))
        for candidate in ("joint", "adaptive"):
            paired = [item for item in selected if candidate in item]
            result[revision][candidate] = {
                ms: dict(confirmed=summarize([item["confirmed"][ms] for item in paired]),
                         candidate=summarize([item[candidate][ms] for item in paired]))
                for ms in TOLERANCES}
    return result


@contextmanager
def verified_report(path):
    # The outer manifest authenticates bytes against its declared digest, not
    # their origin. No archive member is extracted to a filesystem path.
    with zipfile.ZipFile(path) as outer, tempfile.SpooledTemporaryFile(max_size=8*1024*1024) as nested:
        unique_entries(outer)
        manifest = read_json(outer, "manifest.json")
        if manifest["format"] != "LavPulse.Diagnostics" or manifest["schemaVersion"] != 2:
            raise ValueError("unsupported diagnostics manifest")
        rows = [row for row in manifest["entries"] if row["path"] == ENTRY]
        if len(rows) != 1 or rows[0]["bytes"] != outer.getinfo(ENTRY).file_size:
            raise ValueError("missing or inconsistent nested report manifest entry")
        digest = hashlib.sha256()
        with outer.open(ENTRY) as stream:
            for chunk in iter(lambda: stream.read(1024*1024), b""):
                digest.update(chunk)
                nested.write(chunk)
        if digest.hexdigest() != rows[0]["sha256"]:
            raise ValueError("nested report digest mismatch")
        with zipfile.ZipFile(nested) as bundle:
            yield bundle


def evaluate(path):
    with verified_report(path) as bundle:
        return dict(schema=1, reference="sparse-effective-manual-taps",
                    candidate_adaptive="fit-to-user-feedback-not-independent",
                    confidence_target="tap-window F1 >= 0.8 at 70 ms (uncalibrated proxy)",
                    sample_rate=RATE, observation_padding_ms=max(TOLERANCES),
                    cohorts=compare(bundle))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    print(json.dumps(evaluate(args.archive), indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
