"""Measure separable tempo/phase proposals and the limits of their automatic scoring."""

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
from rwc_study.study import f1
from .adaptive_study import CONTROLS, SEQUENCE, comparisons, load_records, summarize
from .decoder import acoustic_observations, downbeat_path
from .evaluate import metrics
from .events import TemporalObservations, infer
from .gate import features
from .lanes import MULTIPLIERS, generate_lanes
from .phase_evaluate import previous_path
from .slips import measure_slips

TESTS = ("same-best", "same-consensus", "families-acoustic", "families-consensus")
PROTOCOL = {"min_f1_gain_vs_joint": .015, "max_cmlc_loss_vs_joint": .005,
            "max_local_bpm_loss_vs_joint": .01, "min_f1_vs_sequence": -.01}


def objective(frame_features, family, contrast_only):
    _, cover, _, gaps, unstable, _, contrast, lower, _, cross, _, energy, _, attack_delta, periodic, *rest = frame_features
    joint, hybrid, baseline, _ = rest
    penalty = .018 * abs(np.log2(family))
    acoustic = .20 * contrast + .18 * lower + .08 * (cross - .5) + .17 * energy + .26 * attack_delta + .11 * periodic
    if contrast_only:
        return acoustic - penalty
    agreement = .15 * np.median((joint, hybrid, baseline)) + .07 * max(joint, hybrid, baseline)
    return acoustic + agreement - .13 * unstable - .10 * gaps - .08 * (1 - cover) - penalty


def trials(directory, records, groups, net, selected, former=None):
    outcome, residuals = defaultdict(list), defaultdict(list)
    portfolio = []
    for row in records:
        with track_arrays(directory, row) as arrays:
            signal = evidence(arrays["audit"], arrays["energy"])
            energy, reference, downbeats = arrays["energy"], arrays["reference"], arrays["downbeats"]
            grids = {name: arrays["grid__" + name] for name in CONTROLS}
        total = round(RATE * row["duration"])
        probs = infer(net, signal)
        event, conditional = probs[:, 0], probs[:, 1]
        grids[SEQUENCE] = previous_path(grids["joint"], event, total)
        broad = acoustic_observations(signal, "broad")
        started = perf_counter()
        same = generate_lanes(grids["joint"], event, broad, total)
        ordinary_ms = (perf_counter() - started) * 1000
        started = perf_counter()
        extra = generate_lanes(grids["joint"], event, broad, total, seeds=2, ranks=1, factors=MULTIPLIERS[1:])
        extra += generate_lanes(grids["hybrid"], event, broad, total, seeds=2, ranks=1, basis="hybrid")
        extra_ms = (perf_counter() - started) * 1000
        paths = same + extra
        baseline_pool = list(grids)
        base_features = features(grids["joint"], grids, signal, energy, total)
        measure = {"joint": (objective(base_features, 1, True), objective(base_features, 1, False))}
        lookup, names, details = {}, [], []
        seen = {grid.tobytes() for grid in grids.values()}
        for i, hypothesis in enumerate(paths):
            if hypothesis.frames.tobytes() in seen:
                continue
            seen.add(hypothesis.frames.tobytes())
            name = f"lane-{i}"
            names.append(name)
            fields = features(hypothesis.frames, grids, signal, energy, total)
            measure[name] = (objective(fields, hypothesis.family, True), objective(fields, hypothesis.family, False))
            lookup[i] = name
            grids[name] = hypothesis.frames
            details.append({"name": name, "basis": hypothesis.basis, "phase": hypothesis.phase, "rank": hypothesis.rank,
                            "family": hypothesis.family, "score": hypothesis.score})
        here = [lookup[i] for i in range(len(same)) if i in lookup]
        start = here[:1] if same else []
        candidates = {
            "same-best": (start[0] if start else "joint"),
            "same-consensus": max(("joint", *here), key=lambda x: measure[x][1]),
            "families-acoustic": max(("joint", *names), key=lambda x: measure[x][0]),
            "families-consensus": max(("joint", *names), key=lambda x: measure[x][1]),
        }
        # Metrics are measured after all deployable choices have been made.
        scores, errors = {}, {}
        for name, grid in grids.items():
            bar = np.asarray(downbeat_path(grid, conditional)[0], np.int64) if name in baseline_pool or name in candidates.values() else None
            stats, residual = metrics(row, reference, downbeats, grid, bar)
            scores[name], errors[name] = stats, residual
        rank = lambda name: f1(scores[name]["counts"][2])
        retrospective = {
            "oracle-base": max(baseline_pool, key=rank),
            "oracle-one-lane": max(baseline_pool + start, key=rank),
            "oracle-phase-diverse": max(baseline_pool + here, key=rank),
            "oracle-tempo-families": max(grids, key=rank),
        }
        routes = {**{key: key for key in baseline_pool}, **{key: candidates[key] for key in selected}, **retrospective}
        group, collection = groups[row["id"]]
        for key, name in routes.items():
            stats = scores[name]
            stats.setdefault("slips", None)
            if stats["slips"] is None:
                stats["slips"] = measure_slips(reference, grids[name])
            timing = ordinary_ms + (extra_ms if key.startswith("families") else 0.) if key in TESTS else 0.
            outcome[key].append({**stats, "method": key, "selected": name, "group": group, "collection": collection,
                                 "tcn_invoked": key in TESTS or key == SEQUENCE, "effort_ms": timing})
            residuals[key].append(errors[name])
        top = {name: rank(name) for name in retrospective.values()}
        previous = None if former is None else former[row["id"]]
        portfolio.append({"id": row["id"], "score": {key: top[value] for key, value in retrospective.items()},
                          "previous_expanded": previous,
                          "combined_expanded": None if previous is None else max(max(top.values()), previous),
                          "lanes": [{**entry, "f1_70": rank(entry["name"])} for entry in details],
                          "timing_ms": [ordinary_ms, extra_ms]})
    peers = {name: outcome[name] for name in (*CONTROLS, SEQUENCE)}
    return {"methods": {key: {**summarize(reports, residuals[key]),
                              "compared_to": comparisons(reports, {m: rows for m, rows in peers.items() if m != key})}
                        for key, reports in outcome.items()}, "tracks": outcome, "portfolio": portfolio}


def select(summary):
    base = summary["joint"]
    seq = summary[SEQUENCE]
    def score(row):
        return row["scores"][70]["macro_f1"]
    acceptable = [name for name in TESTS if score(summary[name]) >= score(base) + PROTOCOL["min_f1_gain_vs_joint"]
                  and score(summary[name]) >= score(seq) + PROTOCOL["min_f1_vs_sequence"]
                  and summary[name]["mean_continuity"][0] >= base["mean_continuity"][0] - PROTOCOL["max_cmlc_loss_vs_joint"]
                  and summary[name]["local_tempo_acc1"] >= base["local_tempo_acc1"] - PROTOCOL["max_local_bpm_loss_vs_joint"]]
    return max(acceptable or TESTS, key=lambda n: score(summary[n]) + .25 * summary[n]["mean_continuity"][0]), bool(acceptable)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("data", type=Path)
    parser.add_argument("split", type=Path)
    parser.add_argument("weights", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--freeze", type=Path, required=True)
    parser.add_argument("--cohort", choices=("dev", "test", "external", "train-descriptive"), required=True)
    parser.add_argument("--previous-tracks", type=Path)
    a = parser.parse_args()
    torch.set_num_threads(2)
    net = TemporalObservations()
    net.load_state_dict(torch.load(a.weights, map_location="cpu", weights_only=True))
    fingerprint = sha256(a.weights.read_bytes()).hexdigest()
    if a.cohort == "dev":
        selected = TESTS
    else:
        frozen = json.loads(a.freeze.read_text())
        if frozen["sha256"] != fingerprint or frozen["criteria"] != PROTOCOL:
            parser.error("Weights or lane experiment protocol differ from the development freeze.")
        selected = [frozen["winner"]]
    former = (None if a.previous_tracks is None else {r["id"]: f1(r["counts"][2]) for r in json.loads(a.previous_tracks.read_text())
                                                     if r["method"] == "expanded-oracle"})
    args = load_records(a.data, a.split, "train" if a.cohort == "train-descriptive" else a.cohort)
    results = trials(*args, net, selected, former)
    if a.cohort == "dev":
        winner, passed = select(results["methods"])
        frozen = {"winner": winner, "passed": passed, "criteria": PROTOCOL, "sha256": fingerprint}
        with a.freeze.open("x") as config:
            json.dump(frozen, config, indent=2, allow_nan=False)
    results.update(freeze=frozen, cohort=a.cohort)
    a.output.write_text(json.dumps(results, indent=2, allow_nan=False) + "\n")
    for name, row in results["methods"].items():
        print(f"{name:25} F1@70 {row['scores'][70]['macro_f1']:.4f} CMLc {row['mean_continuity'][0]:.4f}")


if __name__ == "__main__":
    main()
