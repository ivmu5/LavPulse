"""Summarize and pair LavPulse RWC manifests without reading audio or feature traces."""

import argparse
from contextlib import ExitStack
import json
from pathlib import Path
from statistics import mean, median
import sys
from zipfile import BadZipFile, ZipFile

TOLERANCES = ("at50ms", "at70ms", "at100ms")
MAX_MANIFEST = 32 * 1024 * 1024


def load_manifest(paths):
    if isinstance(paths, Path):
        paths = [paths]
    if not paths:
        raise ValueError("Expected an RWC run path.")
    if all(path.suffix.lower() == ".zip" and not path.is_dir() for path in paths):
        with ExitStack() as stack:
            manifests = []
            for path in paths:
                archive = stack.enter_context(ZipFile(path))
                manifests.extend(
                    (archive, entry) for entry in archive.infolist()
                    if entry.filename.rsplit("/", 1)[-1] == "manifest.json"
                )
            if len(manifests) != 1:
                raise ValueError("Expected one manifest.json across the ZIP parts of one RWC run.")
            archive, entry = manifests[0]
            if entry.file_size > MAX_MANIFEST:
                raise ValueError("RWC manifest exceeds 32 MiB.")
            with archive.open(entry) as source:
                raw = source.read(MAX_MANIFEST + 1)
    else:
        if len(paths) != 1:
            raise ValueError("Only ZIP parts can be combined for one RWC run.")
        path = paths[0]
        if path.is_dir():
            path = path / "manifest.json"
        with path.open("rb") as source:
            raw = source.read(MAX_MANIFEST + 1)
    if len(raw) > MAX_MANIFEST:
        raise ValueError("RWC manifest exceeds 32 MiB.")
    manifest = json.loads(raw)
    if not isinstance(manifest, dict) or not isinstance(manifest.get("tracks"), list):
        raise ValueError("Expected an RWC benchmark manifest with tracks.")
    return manifest


def observations(manifest, path, *, include_missing=False):
    cards = {}
    counts = {"tracks": 0, "no_reference": 0, "no_selected_path": 0}
    seen = set()
    for row in manifest["tracks"]:
        key = row["archive"], row["id"]
        if key in seen:
            raise ValueError(f"Duplicate track identifier: {key!r}.")
        seen.add(key)
        counts["tracks"] += 1
        if row["annotationStatus"] != "ok":
            counts["no_reference"] += 1
            continue
        scores = row.get("scores") or {}
        path_scores = scores.get(path)
        if path_scores is None:
            counts["no_selected_path"] += 1
            if not include_missing or not scores:
                continue
            reference_scores = next(iter(scores.values()))
            path_scores = {window: {"hits": 0, "referenceCount": reference_scores[window]["referenceCount"],
                                    "predictedCount": 0} for window in TOLERANCES}
        metrics = {}
        for tolerance in TOLERANCES:
            score = path_scores[tolerance]
            hits, reference, predicted = (score[name] for name in ("hits", "referenceCount", "predictedCount"))
            if any(type(n) is not int or n < 0 for n in (hits, reference, predicted)) or (
                reference == 0 or hits > min(reference, predicted)
            ):
                raise ValueError(f"Invalid counts for {key!r} at {tolerance}.")
            metrics[tolerance] = hits, reference, predicted
        if any(metric[1:] != metrics[TOLERANCES[0]][1:] for metric in metrics.values()):
            raise ValueError(f"Observation counts vary with tolerance for {key!r}.")
        cards[key] = (row.get("sha256"), row.get("analysisMs"), metrics)
    return cards, counts


def f1(hits, reference, predicted):
    return 2 * hits / (reference + predicted)


def aggregate(cards):
    result = {"tracks": len(cards)}
    for tolerance in TOLERANCES:
        metrics = [row[2][tolerance] for row in cards]
        if not metrics:
            result[tolerance] = None
            continue
        hits, reference, predicted = map(sum, zip(*metrics, strict=True))
        result[tolerance] = {
            "macro_f1": mean(f1(*metric) for metric in metrics),
            "micro_f1": f1(hits, reference, predicted),
            "micro_precision": hits / predicted if predicted else 0,
            "micro_recall": hits / reference,
            "tracks_with_predictions": sum(metric[2] > 0 for metric in metrics),
            "reference_count": reference,
            "predicted_count": predicted,
        }
    return result


def describe(manifest, cards, counts):
    groups = {}
    for (group, _), row in cards.items():
        groups.setdefault(group, []).append(row)
    return {
        "version": manifest.get("version"),
        "dataset": manifest.get("dataset"),
        "annotation_commit": manifest.get("annotationCommit"),
        "annotation_domain": manifest.get("annotationDomain", "strict"),
        "detailed": manifest.get("detailed"),
        "cancelled": manifest.get("cancelled"),
        "reported_failures": len(manifest.get("failures") or []),
        **counts,
        "overall": aggregate(list(cards.values())),
        "by_archive": {key: aggregate(groups[key]) for key in sorted(groups)},
    }


def compare(baseline, candidate, before, after):
    left_ref, right_ref = baseline.get("annotationCommit"), candidate.get("annotationCommit")
    if left_ref and right_ref and left_ref != right_ref:
        raise ValueError("Annotation commits differ.")
    if baseline.get("dataset") != candidate.get("dataset"):
        raise ValueError("Dataset identifiers differ.")
    if baseline.get("annotationDomain", "strict") != candidate.get("annotationDomain", "strict"):
        raise ValueError("Reference domains differ. Compare strict and clipped references separately.")
    verified = bool(left_ref) and left_ref == right_ref
    keys = before.keys() & after.keys()
    paired = sorted(key for key in keys if before[key][0] and before[key][0] == after[key][0]
                    and before[key][2]["at70ms"][1] == after[key][2]["at70ms"][1])
    measures = {}
    for window in TOLERANCES:
        deltas = [f1(*after[key][2][window]) - f1(*before[key][2][window]) for key in paired]
        measures[window] = ({"macro_delta_f1": mean(deltas),
                             "improved": sum(delta > 0 for delta in deltas),
                             "regressed": sum(delta < 0 for delta in deltas),
                             "unchanged": sum(delta == 0 for delta in deltas)} if deltas else None)
    times = [(before[key][1], after[key][1]) for key in paired
             if _positive_time(before[key][1]) and _positive_time(after[key][1])]
    same_mode = (analysis_mode(baseline) is not None and analysis_mode(baseline) == analysis_mode(candidate)
                 and baseline.get("runtime") == candidate.get("runtime")
                 and baseline.get("os") == candidate.get("os"))
    return {"paired_tracks": len(paired), "candidate_only": len(after.keys() - before.keys()),
            "baseline_only": len(before.keys() - after.keys()), "mismatched_input": len(keys) - len(paired),
            "same_annotation_commit": verified, "quality_deltas": measures,
            "median_time_ratio": median(y / x for x, y in times) if same_mode and times else None,
            "timing_pairs": len(times) if same_mode else 0}


def _positive_time(value):
    return type(value) in (float, int) and 0 < value < float("inf")


def analysis_mode(manifest):
    if manifest.get("analysisMode") in ("audit", "legacy"):
        return manifest["analysisMode"]
    report = manifest.get("reportMode")
    if report == "quick":
        return "legacy"
    if report in ("summary", "standard", "full"):
        return "audit"
    detail = manifest.get("detailed")
    return {True: "audit", False: "legacy"}.get(detail) if type(detail) is bool else None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("candidate", type=Path, nargs="+", help="RWC ZIP parts, run directory or manifest.json")
    parser.add_argument("--baseline", type=Path, nargs="+", help="Optional earlier run or its ZIP parts")
    parser.add_argument("--path", default="confirmed", help="RWC candidate key, e.g. confirmed or hybrid")
    parser.add_argument("--missing-as-empty", action="store_true",
                        help="Score an unavailable candidate as zero predictions when another path supplies the reference count.")
    args = parser.parse_args()
    try:
        candidate = load_manifest(args.candidate)
        cards, counts = observations(candidate, args.path, include_missing=args.missing_as_empty)
        summary = {"schema": "lavpulse-rwc-summary-v1", "path": args.path,
                   "candidate": describe(candidate, cards, counts)}
        if args.baseline:
            baseline = load_manifest(args.baseline)
            original, counts = observations(baseline, args.path, include_missing=args.missing_as_empty)
            summary["baseline"] = describe(baseline, original, counts)
            summary["comparison"] = compare(baseline, candidate, original, cards)
    except (OSError, ValueError, BadZipFile, KeyError, TypeError) as error:
        parser.exit(2, f"{error}\n")
    json.dump(summary, sys.stdout, indent=2, allow_nan=False)
    print()


if __name__ == "__main__":
    main()
