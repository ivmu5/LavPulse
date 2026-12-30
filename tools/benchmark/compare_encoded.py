#!/usr/bin/env python3
"""Compare the deterministic encoded-analysis benchmark without invented thresholds."""
import argparse
import csv
import math
import re
import sys
import tempfile
from pathlib import Path

LEGACY = "encoded-file-legacy"
DIRECT = "encoded-file-independent"
STAGED = "encoded-file-staged"
METRICS = ("mean_ms", "p50_ms", "p95_ms", "p99_ms", "mean_allocated_bytes", "median_rtf")


def read(path):
    with path.open(newline="", encoding="utf-8-sig") as source:
        rows = list(csv.DictReader(source))
    results = {}
    for row in rows:
        name = row["scenario"]
        if name in results:
            raise ValueError(f"{path}: duplicate scenario {name}")
        signature = row["sha256"]
        if not re.fullmatch(r"[0-9A-Fa-f]{64}", signature):
            raise ValueError(f"{path}: invalid signature for {name}")
        values = {key: float(row[key]) for key in METRICS}
        if int(row["repeats"]) < 1 or any(not math.isfinite(v) or v < 0 for v in values.values()):
            raise ValueError(f"{path}: invalid metric or repeat count for {name}")
        results[name] = (signature.upper(), values)
    return results


def compare(before, after):
    required = {LEGACY, DIRECT, STAGED}
    if LEGACY not in before or not required.issubset(after):
        raise ValueError("Expected the baseline legacy row and all three candidate encoded rows.")
    reference, baseline = before[LEGACY]
    for name in sorted(required):
        if after[name][0] != reference:
            raise ValueError(f"Result parity failed: {name} has a different analysis signature.")

    rows = []
    for name in (LEGACY, DIRECT, STAGED):
        values = after[name][1]
        for metric in METRICS:
            old, new = baseline[metric], values[metric]
            delta = (new - old) / old * 100 if old else None
            rows.append((name, metric, old, new, delta))
    return rows


def self_test():
    sig = "A" * 64
    metrics = {key: 10.0 for key in METRICS}
    before = {LEGACY: (sig, metrics)}
    candidate = {
        LEGACY: (sig, {key: 9.0 for key in METRICS}),
        DIRECT: (sig, metrics),
        STAGED: (sig, {key: 12.0 for key in METRICS})
    }
    rows = compare(before, candidate)
    assert rows[0][-1] == -10.0 and rows[-1][-1] == 20.0
    with tempfile.TemporaryDirectory() as temporary:
        path = Path(temporary) / "metrics.csv"
        with path.open("w", newline="", encoding="utf-8") as target:
            writer = csv.writer(target)
            writer.writerow(("scenario", "repeats", "sha256", *METRICS))
            writer.writerow((LEGACY, 12, sig, *metrics.values()))
        assert read(path) == before
    candidate[STAGED] = ("B" * 64, metrics)
    try:
        compare(before, candidate)
    except ValueError:
        pass
    else:
        raise AssertionError("Different signatures were accepted.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", nargs="?", type=Path)
    parser.add_argument("candidate", nargs="?", type=Path)
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test()
        print("OK: encoded comparison parser and parity checks.")
        return 0
    if args.baseline is None or args.candidate is None:
        parser.error("baseline and candidate CSV paths are required")
    try:
        rows = compare(read(args.baseline), read(args.candidate))
    except (OSError, KeyError, ValueError, TypeError) as error:
        print(f"Encoded comparison failed: {error}", file=sys.stderr)
        return 1
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(("scenario", "metric", "baseline_legacy", "candidate", "delta_percent"))
    for name, metric, old, new, delta in rows:
        writer.writerow((name, metric, f"{old:.6f}", f"{new:.6f}", "" if delta is None else f"{delta:.3f}"))
    print("All encoded result signatures match. Timing changes are measurements, not pass/fail thresholds.", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
