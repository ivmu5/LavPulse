"""Compare global and local robust interval gates for a variable-tempo guide."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
from time import perf_counter

import numpy as np
from scipy.ndimage import median_filter
import torch

from rwc_sequence.adaptive_study import CONTROLS, comparisons, load_records, summarize
from rwc_sequence.decoder import generate, grid_guide, regularize_phase
from rwc_sequence.evaluate import metrics
from rwc_sequence.events import TemporalObservations, infer
from rwc_sequence.phase_evaluate import previous_path
from rwc_sequence.slips import measure_slips
from rwc_study.cache import track_arrays
from rwc_study.models import HOP, RATE, evidence

METHODS = ("global-guide", "local-guide", "local-wide")
THRESHOLDS = {"f1_gain": .005, "cmlc_delta_min": -.005, "local_tempo_delta_min": -.01}


def local_guide(grid, length, wide=False):
    if len(grid) < 5:
        return None
    beats = np.asarray(grid, dtype=np.float64) / HOP
    steps = np.diff(beats)
    local_median = median_filter(steps, size=9, mode="nearest")
    lo, hi = (12., 300.) if wide else (20., 200.)
    keep = (steps >= np.maximum(lo, .53 * local_median)) & (steps <= np.minimum(hi, 1.65 * local_median))
    if not np.any(keep):
        return None
    midpoints = ((beats[:-1] + beats[1:]) / 2)[keep]
    return np.interp(np.arange(length), midpoints, median_filter(steps[keep], size=7, mode="nearest"))


def probe_ramp():
    intervals = []
    position, step = 19, 76
    while position < 5000:
        intervals.append(position)
        position += step
        step = max(32, step - 1)
    count = intervals[-1] + 20
    clock = np.array(intervals) * HOP
    signal = np.zeros(count, dtype=np.float32)
    signal[intervals] = .9
    guide = clock + 6 * HOP
    result = {}
    for method, period in (("global-guide", grid_guide(guide, count)), ("local-guide", local_guide(guide, count))):
        path = regularize_phase(generate(signal, period, count * HOP), period, signal, 4)
        offsets = abs(path - clock) if len(path) == len(clock) else None
        result[method] = {"reference_beats": len(clock), "predicted_beats": len(path),
                          "max_error_ms": float(np.max(offsets) * 1000 / RATE) if offsets is not None else None,
                          "first_period_frames": float(period[0]), "final_period_frames": float(period[-1])}
    return result


def compare(directory, records, groups, net, alternatives):
    methods = (*CONTROLS, "global-guide", *alternatives)
    tracks = {name: [] for name in methods}
    errors = {name: [] for name in methods}
    for record in records:
        grouping = groups[record["id"]]
        with track_arrays(directory, record) as item:
            reference = item["reference"]
            downbeat = item["downbeats"]
            signal = infer(net, evidence(item["audit"], item["energy"]))[:, 0]
            grids = {name: item["grid__" + name] for name in CONTROLS}
        joint = grids["joint"]
        total = max(1, round(RATE * record["duration"]))
        timings = {}
        started = perf_counter()
        grids["global-guide"] = previous_path(joint, signal, total)
        timings["global-guide"] = (perf_counter() - started) * 1000
        for option in alternatives:
            started = perf_counter()
            period = local_guide(joint, len(signal), option == "local-wide")
            grids[option] = grids["global-guide"] if period is None else regularize_phase(
                generate(signal, period, total), period, signal, 4)
            timings[option] = (perf_counter() - started) * 1000
        for name, grid in grids.items():
            score, residuals = metrics(record, reference, downbeat, grid, None)
            tracks[name].append({**score, "group": grouping[0], "collection": grouping[1], "method": name, "selected": name,
                                 "tcn_invoked": name in METHODS, "effort_ms": timings.get(name, 0.),
                                 "slips": measure_slips(reference, grid)})
            errors[name].append(residuals)
    peers = {name: tracks[name] for name in ("confirmed", "joint", "hybrid", "global-guide")}
    return {name: {**summarize(values, errors[name]),
                   "compared_to": comparisons(values, {k: v for k, v in peers.items() if k != name})}
            for name, values in tracks.items()}, tracks


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("data", "index", "weights", "output", "freeze"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--cohort", required=True, choices=("dev", "test", "external"))
    args = parser.parse_args()
    digest = sha256(args.weights.read_bytes()).hexdigest()
    if args.cohort == "dev":
        options = METHODS[1:]
        if args.freeze.exists():
            parser.error("Use a fresh development freeze path.")
    else:
        freeze = json.loads(args.freeze.read_text())
        if freeze["weights_sha256"] != digest or freeze["method"] not in METHODS[1:]:
            parser.error("Inconsistent frozen tempo guide.")
        options = (freeze["method"],)
    torch.set_num_threads(2)
    net = TemporalObservations()
    net.load_state_dict(torch.load(args.weights, map_location="cpu", weights_only=True))
    summary, tracks = compare(*load_records(args.data, args.index, args.cohort), net, options)
    if args.cohort == "dev":
        baseline = summary["global-guide"]
        f1 = lambda row: row["scores"][70]["macro_f1"]
        acceptable = [name for name in options if f1(summary[name]) - f1(baseline) >= THRESHOLDS["f1_gain"]
                      and summary[name]["mean_continuity"][0] - baseline["mean_continuity"][0] >= THRESHOLDS["cmlc_delta_min"]
                      and summary[name]["local_tempo_acc1"] - baseline["local_tempo_acc1"] >= THRESHOLDS["local_tempo_delta_min"]]
        winner = max(acceptable or options, key=lambda name: f1(summary[name]) + .4 * summary[name]["mean_continuity"][0])
        freeze = {"method": winner, "passed": bool(acceptable), "criteria": THRESHOLDS, "weights_sha256": digest}
        with args.freeze.open("x") as stream:
            json.dump(freeze, stream, indent=2)
    report = {"cohort": args.cohort, "summary": summary, "tracks": tracks, "freeze": freeze, "synthetic": probe_ramp()}
    args.output.write_text(json.dumps(report, indent=2, allow_nan=False) + "\n")
    print(json.dumps({name: [row["scores"][70]["macro_f1"], row["mean_continuity"][0], row["local_tempo_acc1"]]
                      for name, row in summary.items()}, indent=2))
    print(report["synthetic"], freeze)


if __name__ == "__main__":
    main()
