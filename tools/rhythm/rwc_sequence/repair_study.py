"""Measure consensus protection and bounded span repair after a frozen adaptive gate."""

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
from .adaptive_study import CHEAP, CONTROLS, Policy, SEQUENCE, choose, comparisons, load_records, summarize
from .decoder import downbeat_path
from .evaluate import metrics
from .events import TemporalObservations, infer
from .gate import features, near_agreement
from .phase_evaluate import previous_path
from .repair import bracketed, veto
from .slips import measure_slips

OPTIONS = {"veto": (.82, .18, False), "strict-veto": (.90, .14, False),
           "veto-and-splice": (.82, .18, True), "splice-only": (0., 0., True)}


def evaluate(directory, records, groups, net, frozen, opts):
    outcomes, residuals = defaultdict(list), defaultdict(list)
    policy = Policy(**frozen["policy"])
    for row in records:
        started = perf_counter()
        with track_arrays(directory, row) as arrays:
            energy, reference, downbeats = arrays["energy"], arrays["reference"], arrays["downbeats"]
            x = evidence(arrays["audit"], energy)
            grids = {name: arrays["grid__" + name] for name in CONTROLS}
        total = round(RATE * row["duration"])
        observed = infer(net, x)
        grids[SEQUENCE] = previous_path(grids["joint"], observed[:, 0], total)
        props = {key: features(grids[key], grids, x, energy, total) for key in (*CHEAP, SEQUENCE)}
        item = {"features": props, "agree": near_agreement(grids["joint"], grids[SEQUENCE])}
        selected, ran = choose(item, frozen["gate"], policy)
        time = (perf_counter() - started) * 1000
        routes = {key: (grid, key, key == SEQUENCE, [], 0.) for key, grid in grids.items()}
        routes["adaptive"] = (grids[selected], selected, ran, [], time)
        for key, (threshold, drop, splice) in opts.items():
            stamp = perf_counter()
            primary = selected
            if selected == SEQUENCE and threshold:
                primary = veto(grids, threshold, drop) or selected
            if key == "splice-only":
                primary = "joint"
            final, spans = grids[primary], []
            if splice and primary in CHEAP and (ran or key == "splice-only"):
                final, spans = bracketed(grids[primary], grids[SEQUENCE],
                                         tuple(grids[j] for j in CHEAP if j != primary), energy[:, 0])
            routes[key] = (final, primary, ran or key == "splice-only", spans, time + (perf_counter() - stamp) * 1000)
        group, collection = groups[row["id"]]
        for key, (grid, name, invoked, spans, runtime) in routes.items():
            bars = np.asarray(downbeat_path(grid, observed[:, 1])[0], np.int64)
            score, error = metrics(row, reference, downbeats, grid, bars)
            score.update(method=key, selected=name, group=group, collection=collection, tcn_invoked=invoked,
                         effort_ms=runtime, splices=spans, slips=measure_slips(reference, grid))
            outcomes[key].append(score)
            residuals[key].append(error)
    peers = {name: outcomes[name] for name in (*CONTROLS, SEQUENCE, "adaptive")}
    return {"methods": {key: {**summarize(reports, residuals[key]),
                              "compared_to": comparisons(reports, {m: rows for m, rows in peers.items() if m != key}),
                              "repaired_spans": sum(len(row["splices"]) for row in reports)}
                        for key, reports in outcomes.items()}, "tracks": outcomes}


def choose_on_dev(report):
    base = report["methods"]["adaptive"]
    f70 = lambda result: result["scores"][70]["macro_f1"]
    def qualified(result):
        return (f70(result) >= f70(base) - .005 and result["mean_continuity"][0] >= base["mean_continuity"][0]
                and result["local_tempo_acc1"] >= base["local_tempo_acc1"] - .005)
    acceptable = [name for name in OPTIONS if qualified(report["methods"][name])]
    winner = max(acceptable or list(OPTIONS), key=lambda k: f70(report["methods"][k]) + .45 * report["methods"][k]["mean_continuity"][0])
    return winner, bool(acceptable)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("data", "split", "weights", "adaptive", "output"):
        p.add_argument(name, type=Path)
    p.add_argument("--freeze", type=Path, required=True)
    p.add_argument("--cohort", choices=("dev", "test", "external"), required=True)
    a = p.parse_args()
    torch.set_num_threads(2)
    network = TemporalObservations()
    network.load_state_dict(torch.load(a.weights, map_location="cpu", weights_only=True))
    adaptive = json.loads(a.adaptive.read_bytes())
    signature = sha256(a.adaptive.read_bytes()).hexdigest()
    if adaptive["tcn_sha256"] != sha256(a.weights.read_bytes()).hexdigest():
        p.error("Inconsistent sequence weights.")
    if a.cohort == "dev":
        options = OPTIONS
    else:
        frozen = json.loads(a.freeze.read_text())
        if frozen["adaptive_sha"] != signature:
            p.error("Inconsistent adaptive gate.")
        options = {frozen["winner"]: frozen["settings"]}
    report = evaluate(*load_records(a.data, a.split, a.cohort), network, adaptive, options)
    if a.cohort == "dev":
        winner, passed = choose_on_dev(report)
        frozen = {"winner": winner, "settings": OPTIONS[winner], "passed": passed, "adaptive_sha": signature}
        with a.freeze.open("x") as output:
            json.dump(frozen, output, indent=2)
    report.update(freeze=frozen, cohort=a.cohort)
    a.output.write_text(json.dumps(report, indent=2, allow_nan=False) + "\n")
    for key, row in report["methods"].items():
        print(f"{key:23} F1@70 {row['scores'][70]['macro_f1']:.4f}, CMLc {row['mean_continuity'][0]:.4f}, spans {row['repaired_spans']}")


if __name__ == "__main__":
    main()
