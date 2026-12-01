"""Separate conditional bar-recognition errors from upstream beat errors."""

import argparse
from collections import defaultdict
from hashlib import sha256
import json
from pathlib import Path
from time import perf_counter

import numpy as np
import torch

from rwc_study.cache import track_arrays
from rwc_study.models import RATE, evidence
from rwc_study.study import f1, f1_counts
from .adaptive_study import load_records
from .bars import BAR_LENGTHS, decode_bars
from .decoder import downbeat_path
from .events import TemporalObservations, infer
from .phase_evaluate import previous_path

CONFIGS = {"relative": (0., 2, (2, 3, 4, 6)), "contrast": (.35, 2, (2, 3, 4, 6)),
           "wide-meter": (.35, 2, (2, 3, 4, 5, 6, 7)), "local-meter": (.35, 1, (2, 3, 4, 5, 6, 7))}
ACCEPT = {"reference_gain": .02, "estimated_tolerance": .005}


def measure(times, bars, reference, downbeats):
    estimated = np.asarray(bars, np.int64)
    score = f1_counts(downbeats, estimated, 70)
    boundaries = np.searchsorted(reference, downbeats)
    if not np.array_equal(reference[boundaries], downbeats):
        raise ValueError("Every annotated bar must be a labelled beat.")
    length_ref = np.diff(boundaries)
    length_grid = np.diff(np.searchsorted(times, estimated))
    nearest = np.searchsorted(estimated, np.rint(downbeats * RATE).astype(np.int64) - 3360)
    correct = 0
    for i, index in enumerate(nearest[:-1]):
        if index + 1 < len(estimated) and nearest[i + 1] == index + 1 and length_ref[i] == length_grid[index]:
            ends = np.array([estimated[index], estimated[index + 1]]) / RATE
            correct += int(np.all(abs(ends - downbeats[i:i + 2]) <= .070))
    return score, (correct, len(length_ref))


def summarize(per_record):
    results = {}
    for method, records in per_record.items():
        counts = [row["beats"] for row in records]
        total = np.sum(counts, axis=0)
        correct, all_bars = np.sum([row["matched_bars"] for row in records], axis=0)
        results[method] = {"n": len(records), "macro_f1_70": float(np.mean([f1(row) for row in counts])),
                           "micro_f1_70": f1(total), "precision": float(total[0] / total[2]) if total[2] else 0.,
                           "recall": float(total[0] / total[1]), "bar_boundary_and_length_recall": float(correct / all_bars),
                           "p50_runtime_ms": float(np.median([row["ms"] for row in records]))}
    return results


def evaluate(directory, records, groups, net, configs):
    per_record = defaultdict(list)
    for rec in records:
        with track_arrays(directory, rec) as archive:
            reference = archive["reference"]
            downbeats = archive["downbeats"]
            if len(downbeats) < 3:
                continue
            signal = evidence(archive["audit"], archive["energy"])
            joint = archive["grid__joint"]
            hybrid = archive["grid__hybrid"]
        probs = infer(net, signal)
        follow = previous_path(joint, probs[:, 0], round(rec["duration"] * RATE))
        truth = np.rint(reference * RATE).astype(np.int64)
        for guide, grid in (("reference", truth), ("joint", joint), ("hybrid", hybrid), ("sequence", follow)):
            for name in ("current", *configs):
                start = perf_counter()
                if name == "current":
                    predicted = downbeat_path(grid, probs[:, 1])[0]
                else:
                    mix, dwell, lengths = configs[name]
                    predicted, _ = decode_bars(grid, probs[:, 1], signal, contrast=mix, dwell=dwell, sizes=np.array(lengths))
                elapsed = (perf_counter() - start) * 1000
                beat_counts, bars = measure(grid, predicted, reference, downbeats)
                per_record[guide + "/" + name].append({"id": rec["id"], "beats": beat_counts,
                    "group": groups[rec["id"]][0], "matched_bars": bars, "ms": elapsed})
    return {"scores": summarize(per_record), "rows": per_record}


def freeze(results):
    scores = results["scores"]
    score = lambda guide, method: scores[guide + "/" + method]["macro_f1_70"]
    allowed = [name for name in CONFIGS if score("reference", name) >= score("reference", "current") + ACCEPT["reference_gain"]
               and all(score(guide, name) >= score(guide, "current") - ACCEPT["estimated_tolerance"]
                       for guide in ("joint", "hybrid", "sequence"))]
    choice = max(allowed or list(CONFIGS), key=lambda method: np.mean([score(key, method) for key in ("reference", "joint", "hybrid", "sequence")]))
    return choice, bool(allowed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("data", "split", "weights", "output"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--freeze", type=Path, required=True)
    parser.add_argument("--cohort", choices=("dev", "test", "external"), required=True)
    args = parser.parse_args()
    torch.set_num_threads(2)
    net = TemporalObservations()
    net.load_state_dict(torch.load(args.weights, map_location="cpu", weights_only=True))
    weight_id = sha256(args.weights.read_bytes()).hexdigest()
    configs = CONFIGS
    if args.cohort != "dev":
        locked = json.loads(args.freeze.read_text())
        if locked["sha256"] != weight_id:
            parser.error("The weights differ from the development freeze.")
        configs = {locked["method"]: locked["config"]}
    result = evaluate(*load_records(args.data, args.split, args.cohort), net, configs)
    if args.cohort == "dev":
        choice, passed = freeze(result)
        locked = {"method": choice, "config": configs[choice], "passed": passed, "criteria": ACCEPT, "sha256": weight_id}
        with args.freeze.open("x") as output:
            json.dump(locked, output, indent=2)
    result.update(freeze=locked, cohort=args.cohort, lengths=BAR_LENGTHS.tolist())
    args.output.write_text(json.dumps(result, indent=2, allow_nan=False) + "\n")
    for name, row in result["scores"].items():
        print(f"{name:25} F1@70 {row['macro_f1_70']:.4f}, correct bars {row['bar_boundary_and_length_recall']:.4f}")


if __name__ == "__main__":
    main()
