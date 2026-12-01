"""Test a pre-inference domain guard and practical fixed-duration mixing scores."""

import argparse
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path

import numpy as np
import torch

from rwc_sequence.adaptive_study import CHEAP, CONTROLS, Policy, SEQUENCE, choose, load_records, pre_features
from rwc_sequence.evaluate import metrics
from rwc_sequence.events import TemporalObservations, infer
from rwc_sequence.gate import features, near_agreement
from rwc_sequence.phase_evaluate import previous_path
from rwc_study.cache import track_arrays
from rwc_study.models import RATE, evidence, nearest
from rwc_study.study import f1


def mix_coverage(reference, grid, length, phase_ms=30):
    n = len(reference) - length + 1
    if n <= 0 or len(grid) < length:
        return [0, 0, max(0, n)]
    time = grid / RATE
    _, indices = nearest(time, reference)
    offsets = time[indices] - reference
    residual = np.lib.stride_tricks.sliding_window_view(offsets, length)
    index = np.lib.stride_tricks.sliding_window_view(indices, length)
    sequential = np.all(np.diff(index, axis=1) == 1, axis=1)
    drift = np.max(abs(residual - residual[:, :1]), axis=1) <= phase_ms / 1000
    onset = np.max(abs(residual), axis=1) <= phase_ms / 1000
    return [int(np.count_nonzero(sequential & onset & drift)), int(np.count_nonzero(sequential & drift)), n]


def traces(directory, records, groups, net, gate):
    for row in records:
        with track_arrays(directory, row) as arrays:
            raw, reference = arrays["energy"], arrays["reference"]
            x = evidence(arrays["audit"], raw)
            grids = {name: arrays["grid__" + name] for name in CONTROLS}
        total = round(RATE * row["duration"])
        props = {key: features(grids[key], grids, x, raw, total) for key in CHEAP}
        item = {"features": props}
        base = pre_features(item)
        if net is None:
            yield base
            continue
        grids[SEQUENCE] = previous_path(grids["joint"], infer(net, x)[:, 0], total)
        props[SEQUENCE] = features(grids[SEQUENCE], grids, x, raw, total)
        item["agree"] = near_agreement(grids["joint"], grids[SEQUENCE])
        selected, ran = choose(item, gate["gate"], Policy(**gate["policy"]))
        scores = {}
        for key in (*CONTROLS, SEQUENCE):
            values, _ = metrics(row, reference, np.empty(0), grids[key], None)
            scores[key] = {"f1_70": f1(values["counts"][2]), "cmlc": values["continuity"][0],
                           "mix": {n: mix_coverage(reference, grids[key], n) for n in (8, 16, 32)}}
        yield {"id": row["id"], "group": groups[row["id"]][0], "features": base,
               "adaptive": selected, "adaptive_ran": ran, "scores": scores}


def build_guard(x):
    if x.ndim != 2 or len(x) < 2 or not np.isfinite(x).all():
        raise ValueError("Domain guard requires at least two finite training rows.")
    mean = np.median(x, axis=0)
    low, high = np.quantile(x, [.2, .8], axis=0)
    useful = (high - low) > 1e-8
    scale = np.where(useful, high - low, 1.)
    z = ((x - mean) / scale)[:, useful]
    covariance = np.atleast_2d(np.cov(z.T)) + .25 * np.eye(z.shape[1]) if z.shape[1] else np.empty((0, 0))
    inv = np.linalg.inv(covariance)
    guard = {"center": mean.tolist(), "scale": scale.tolist(), "useful": useful.tolist(), "inverse": inv.tolist()}
    distances = [distance(row, guard) for row in x]
    guard["quantiles"] = {q: float(np.quantile(distances, q)) for q in (.90, .95, .99)}
    return guard


def distance(x, guard):
    z = ((x - guard["center"]) / guard["scale"])[guard["useful"]]
    if not len(z):
        return 0.
    return float((z @ np.asarray(guard["inverse"]) @ z) / len(z))


def report(records, guard, choices):
    names = (*CONTROLS, SEQUENCE, "adaptive", *[f"guard-{q}" for q in choices])
    scores = defaultdict(list)
    expanded = Counter()
    for row in records:
        row["distance"] = distance(row.pop("features"), guard)
        paths = {name: name for name in (*CONTROLS, SEQUENCE)}
        paths["adaptive"] = row["adaptive"]
        for q in choices:
            keep = row["distance"] <= guard["quantiles"][str(q)]
            name = f"guard-{q}"
            paths[name] = row["adaptive"] if keep else "joint"
            expanded[name] += int(keep and row["adaptive_ran"])
        expanded["adaptive"] += int(row["adaptive_ran"])
        row["choices"] = paths
        for name in names:
            scores[name].append(row["scores"][paths[name]])
    summaries = {name: {"f1_70": float(np.mean([r["f1_70"] for r in results])),
                        "cmlc": float(np.mean([r["cmlc"] for r in results])), "expansions": expanded[name],
                        "mix": {n: np.sum([r["mix"][n] for r in results], axis=0).tolist() for n in (8, 16, 32)}}
                 for name, results in scores.items()}
    return {"summary": summaries, "tracks": records}


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("data", "split", "weights", "adaptive", "output", "lock"):
        p.add_argument(name, type=Path)
    p.add_argument("--cohort", choices=("dev", "test", "external"), required=True)
    a = p.parse_args()
    torch.set_num_threads(2)
    adaptive = a.adaptive.read_bytes()
    model = json.loads(adaptive)
    if model["tcn_sha256"] != sha256(a.weights.read_bytes()).hexdigest():
        p.error("Inconsistent sequence weights.")
    net = TemporalObservations()
    net.load_state_dict(torch.load(a.weights, map_location="cpu", weights_only=True))
    signature = sha256(adaptive).hexdigest()
    if a.cohort == "dev":
        a.lock.parent.mkdir(exist_ok=True, parents=True)
        guard = build_guard(np.asarray(list(traces(*load_records(a.data, a.split, "train"), None, model))))
        guard = json.loads(json.dumps(guard))
        variants = (.9, .95, .99)
    else:
        frozen = json.loads(a.lock.read_bytes())
        if frozen["adaptive_sha"] != signature:
            p.error("The adaptive gate changed.")
        guard, variants = frozen["guard"], [frozen["quantile"]]
    result = report(list(traces(*load_records(a.data, a.split, a.cohort), net, model)), guard, variants)
    if a.cohort == "dev":
        selected = max(variants, key=lambda q: result["summary"][f"guard-{q}"]["f1_70"] + .35 * result["summary"][f"guard-{q}"]["cmlc"])
        frozen = {"quantile": selected, "guard": guard, "adaptive_sha": signature}
        with a.lock.open("x") as output:
            json.dump(frozen, output, indent=2)
    result.update(cohort=a.cohort, quantile=frozen["quantile"])
    a.output.write_text(json.dumps(result, indent=2, allow_nan=False) + "\n")
    print(json.dumps(result["summary"], indent=2))
