"""Calibrate conditional beat decoding from grouped out-of-fold proposals."""

import argparse
from collections import Counter, defaultdict
from dataclasses import asdict, dataclass
from hashlib import sha256
import json
from pathlib import Path
from time import perf_counter

import numpy as np
from sklearn.linear_model import Ridge
import torch

from rwc_study.cache import read_cache, track_arrays
from rwc_study.models import RATE, evidence
from rwc_study.study import aggregate, f1, paired
from .decoder import downbeat_path
from .evaluate import metrics
from .events import TemporalObservations, infer
from .gate import FEATURES, features, near_agreement
from .phase_evaluate import previous_path
from .slips import measure_slips
from .train_events import rows

CONTROLS = ("confirmed", "baseline", "joint", "hybrid")
CHEAP = ("joint", "hybrid", "baseline")
SEQUENCE = "smooth-tcn"
FAMILY = (*CHEAP, SEQUENCE)
SEED = 61121
ACCEPT = {"f1_vs_joint": .015, "cmlc_vs_joint": -.005, "local_bpm_vs_joint": -.01,
          "worst_collection_vs_joint": -.04, "f1_vs_full_tcn": -.01, "max_tcn_fraction": .75}


@dataclass(frozen=True)
class Policy:
    name: str
    cost: float
    continuity: float
    budget: float
    guard: float
    cheap_choice: bool = True


POLICIES = [Policy("cheap-experts", .012, .35, 2., -.05),
            Policy("protect-strong", .015, .35, .76, -.04, False),
            Policy("pre-gated-balanced", .015, .45, .68, -.045),
            Policy("pre-gated-continuity", .020, .80, .72, -.025),
            Policy("pre-gated-wide", .008, .22, .78, -.070),
            Policy("always-expand", .010, .45, 0., -.05)]


def ratio(row):
    numerator, _, denominator = row["local_tempo"]
    return numerator / denominator if denominator else 0.


def outcomes(row):
    return [f1(row["counts"][2]), row["continuity"][0], ratio(row)]


def collect(directory, records, model, probs=None):
    for row in records:
        wall = perf_counter()
        with track_arrays(directory, row) as arrays:
            energy = arrays["energy"]
            signal = evidence(arrays["audit"], energy)
            reference = arrays["reference"]
            downbeats = arrays["downbeats"]
            grids = {key: arrays["grid__" + key] for key in CONTROLS}
        input_ms = (perf_counter() - wall) * 1000
        total = round(RATE * row["duration"])
        start = perf_counter()
        described = {name: features(grids[name], grids, signal, energy, total) for name in CHEAP}
        gate_ms = (perf_counter() - start) * 1000
        start = perf_counter()
        values = (infer(model, signal) if probs is None else
                  np.load(probs / (row["id"] + ".npy"), allow_pickle=False))
        if values.shape != (len(signal), 2) or not np.isfinite(values).all():
            raise ValueError(f"Invalid observation clock for {row['id']}.")
        grids[SEQUENCE] = previous_path(grids["joint"], values[:, 0], total)
        described[SEQUENCE] = features(grids[SEQUENCE], grids, signal, energy, total)
        proposed_ms = (perf_counter() - start) * 1000
        scored, error = {}, {}
        for key, grid in grids.items():
            bars = downbeat_path(grid, values[:, 1])[0]
            stats, residuals = metrics(row, reference, downbeats, grid, np.asarray(bars, dtype=np.int64))
            stats["slips"] = measure_slips(reference, grid)
            scored[key], error[key] = stats, residuals
        yield {"row": row, "features": described, "scores": scored, "errors": error,
               "agree": near_agreement(grids["joint"], grids[SEQUENCE]),
               "budget_ms": [input_ms, gate_ms, proposed_ms]}


def fit(x, targets, weights):
    means = np.average(x, axis=0, weights=weights)
    centered = x - means
    spreads = np.sqrt(np.average(centered * centered, axis=0, weights=weights))
    spreads[spreads < 1e-12] = 1.
    model = Ridge(alpha=24).fit(centered / spreads, np.asarray(targets), sample_weight=weights)
    return {"mean": means.tolist(), "scale": spreads.tolist(), "coefficient": model.coef_.tolist(),
            "intercept": model.intercept_.tolist()}


def predict(fitted, inputs):
    standardized = (inputs - np.asarray(fitted["mean"])) / np.asarray(fitted["scale"])
    return np.asarray(fitted["coefficient"]) @ standardized + np.asarray(fitted["intercept"])


def pre_features(measured):
    fields = measured["features"]
    return np.r_[fields["joint"], fields["hybrid"] - fields["joint"], fields["baseline"] - fields["joint"]]


def post_features(measured):
    fields = measured["features"]
    return np.r_[pre_features(measured), fields[SEQUENCE] - fields["joint"], measured["agree"]]


def fit_gate(train):
    weights = Counter(item["group"] for item in train)
    equal_groups = len(train) / len(weights)
    weight = [equal_groups / weights[item["group"]] for item in train]
    cheap, extra, quality = [], [], []
    for item in train:
        scores = item["scores"]
        baseline = np.array(outcomes(scores["joint"]))
        cheap.append(np.r_[outcomes(scores["hybrid"]) - baseline, outcomes(scores["baseline"]) - baseline])
        gain = np.array(outcomes(scores[SEQUENCE])) - baseline
        extra.append(gain)
        quality.append(np.r_[baseline, float(baseline[1] >= .6)])
    x = np.asarray([pre_features(tr) for tr in train])
    return {"cheap": fit(x, cheap, weight), "quality": fit(x, quality, weight), "budget": fit(x, extra, weight),
            "proposal": fit(np.asarray([post_features(tr) for tr in train]), extra, weight)}


def choose(item, model, policy):
    x = pre_features(item)
    strength = predict(model["cheap"], x).reshape(2, 3)
    primary = "joint"
    incumbent = np.zeros(3)
    objective = lambda shift: shift[0] + policy.continuity * shift[1] + .20 * shift[2]
    if policy.cheap_choice:
        for name, gain in zip(CHEAP[1:], strength, strict=True):
            if item["features"][name][0] and gain[1] >= policy.guard and objective(gain) >= objective(incumbent) + policy.cost:
                primary, incumbent = name, gain
    # This decision uses only features present before the neural proposal.
    raw_quality = predict(model["quality"], x)
    expected = predict(model["budget"], x) - incumbent
    run = (objective(expected) >= policy.cost and raw_quality[3] < policy.budget) or policy.name == "always-expand"
    if policy.name == "cheap-experts":
        run = False
    if run and item["features"][SEQUENCE][0]:
        gain = predict(model["proposal"], post_features(item)) - incumbent
        if gain[1] >= policy.guard and objective(gain) >= policy.cost:
            return SEQUENCE, True
    return primary, bool(run)


def comparisons(rows, peers):
    def cml(before, after):
        groups = defaultdict(list)
        for a, b in zip(before, after, strict=True):
            groups[a["group"]].append(b["continuity"][0] - a["continuity"][0])
        counts = np.asarray([len(group) for group in groups.values()])
        sums = np.asarray([sum(group) for group in groups.values()])
        i = np.random.default_rng(SEED).integers(len(groups), size=(10000, len(groups)))
        boot = sums[i].sum(1) / counts[i].sum(1)
        return {"delta": float(sums.sum() / counts.sum()), "group_bootstrap_95": np.quantile(boot, [.025, .975]).tolist()}

    out = {}
    for peer, earlier in peers.items():
        all_rows = earlier + rows
        delta = [f1(row["counts"][2]) - f1(base["counts"][2]) for base, row in zip(earlier, rows, strict=True)]
        worst = sorted(zip(delta, (r["id"] for r in rows)), key=lambda row: row[0])[:5]
        out[peer] = {"f1": {window: paired(all_rows, peer, rows[0]["method"], window) for window in (30, 50, 70, 100, 180)},
                     "cmlc": cml(earlier, rows), "worst_f1_70": worst}
    return out


def calibration_report(material, model):
    predictions = np.asarray([predict(model["quality"], pre_features(track)) for track in material])
    actual = np.asarray([outcomes(track["scores"]["joint"]) for track in material])
    truth = actual[:, 1] >= .6
    probability = predictions[:, 3].clip(0, 1)
    log = probability.clip(1e-6, 1 - 1e-6)
    reliability = []
    for i in range(5):
        mask = np.minimum((5 * probability).astype(int), 4) == i
        if mask.any():
            reliability.append({"n": int(mask.sum()), "forecast": float(probability[mask].mean()),
                                "observed": float(truth[mask].mean())})
    return {"joint_cmlc_06_brier": float(np.mean((probability - truth) ** 2)),
            "joint_cmlc_06_log_loss": float(np.mean(-truth.astype(float) * np.log(log) - (~truth) * np.log1p(-log))),
            "joint_cmlc_06_base_rate": float(truth.mean()), "reliability": reliability,
            "quality_mae": np.mean(abs(predictions[:, :3] - actual), axis=0).tolist()}


def summarize(per_track, residual):
    result = aggregate(per_track, residual)
    result["at20ms"] = {
        "macro_f1": float(np.mean([f1(row["at20ms"]) for row in per_track])),
        "micro_f1": f1(tuple(np.asarray([row["at20ms"] for row in per_track]).sum(axis=0))),
    }
    labels = [r["downbeats70"] for r in per_track if r["downbeats70"] is not None]
    result["downbeat_f1_70"] = float(np.mean([f1(label) for label in labels])) if labels else None
    slips = [row["slips"] for row in per_track]
    duration = sum(s["domain_sec"] for s in slips)
    result["rhythm_intervals"] = {key: sum(s["seconds"][key] for s in slips) / duration for key in slips[0]["seconds"]}
    result["phase_interruptions"] = {
        "count": sum(len(s["episodes"]) for s in slips),
        "largest_seconds": max((e["length_sec"] for s in slips for e in s["episodes"]), default=0.),
        "mean_longest_correct_seconds": float(np.mean([s["longest_correct_seconds"] for s in slips])),
        "boundary_jumps": sum(s["phase_boundary_jumps"] for s in slips),
    }
    result["by_collection"] = {key: aggregate([r for r in per_track if r["collection"] == key])
                               for key in sorted({r["collection"] for r in per_track})}
    calls = [r["tcn_invoked"] for r in per_track]
    result["tcn_fraction"] = float(np.mean(calls))
    result["selected"] = dict(Counter(r["selected"] for r in per_track))
    result["cost_proxy_ms_p50_p95_p99"] = np.quantile([r["effort_ms"] for r in per_track], [.5, .95, .99]).tolist()
    return result


def display(material, model, policies):
    groups, errors = defaultdict(list), defaultdict(list)
    for item in material:
        scores = item["scores"]
        routes = {key: (key, key == SEQUENCE) for key in (*CONTROLS, SEQUENCE)}
        routes.update({p.name: choose(item, model, p) for p in policies})
        routes["oracle-f1"] = (max(FAMILY, key=lambda mode: f1(scores[mode]["counts"][2])), True)
        preprocessing, cheap, expensive = item["budget_ms"]
        for name, (key, invoked) in routes.items():
            groups[name].append({**scores[key], "method": name, "group": item["group"], "collection": item["collection"],
                                 "selected": key, "tcn_invoked": invoked,
                                 "effort_ms": preprocessing + cheap + (expensive if invoked else 0.)})
            errors[name].append(item["errors"][key])
    peers = {name: groups[name] for name in ("confirmed", "joint", "hybrid", SEQUENCE)}
    result = {key: {**summarize(reports, errors[key]),
                    "compared_to": comparisons(reports, {m: rows for m, rows in peers.items() if m != key})}
              for key, reports in groups.items()}
    return {"algorithms": result, "per_track": groups, "calibration": calibration_report(material, model)}


def choose_policy(scores, policies):
    joint = scores["joint"]
    sequence = scores[SEQUENCE]
    f70 = lambda row: row["scores"][70]["macro_f1"]
    accepted = []
    for policy in policies:
        row = scores[policy.name]
        if (f70(row) >= f70(joint) + ACCEPT["f1_vs_joint"] and f70(row) >= f70(sequence) + ACCEPT["f1_vs_full_tcn"]
                and row["mean_continuity"][0] >= joint["mean_continuity"][0] + ACCEPT["cmlc_vs_joint"]
                and row["local_tempo_acc1"] >= joint["local_tempo_acc1"] + ACCEPT["local_bpm_vs_joint"]
                and row["tcn_fraction"] <= ACCEPT["max_tcn_fraction"]
                and all(f70(row["by_collection"][key]) >= f70(value) + ACCEPT["worst_collection_vs_joint"]
                        for key, value in joint["by_collection"].items())):
            accepted.append(policy)
    ranked = max(accepted or policies, key=lambda p: f70(scores[p.name]) + .45 * scores[p.name]["mean_continuity"][0])
    return ranked, bool(accepted)


def load_records(data, index_path, cohort):
    index = json.loads(index_path.read_text())
    if cohort == "external":
        return data, index["records"], {r["id"]: (r["group"], r["collection"]) for r in index["records"]}
    cache, directory = read_cache(data)
    records = rows(cache, index, cohort)
    return directory, records, {r["id"]: (index[r["id"]][1], r["id"][4]) for r in records}


def tagged(material, groups):
    for item in material:
        item["group"], item["collection"] = groups[item["row"]["id"]]
        yield item


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("data", type=Path)
    parser.add_argument("index", type=Path)
    parser.add_argument("weights", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--freeze", type=Path, required=True)
    parser.add_argument("--cohort", choices=("dev", "test", "external"), required=True)
    parser.add_argument("--out-of-fold", type=Path)
    args = parser.parse_args()
    torch.set_num_threads(2)
    network = TemporalObservations()
    network.load_state_dict(torch.load(args.weights, map_location="cpu", weights_only=True))
    fingerprint = sha256(args.weights.read_bytes()).hexdigest()
    if args.cohort == "dev":
        if args.out_of_fold is None:
            parser.error("Gate training requires independent out-of-fold observations.")
        protocol = json.loads((args.out_of_fold / "protocol.json").read_text())
        if protocol["split_sha256"] != sha256(args.index.read_bytes()).hexdigest():
            parser.error("Out-of-fold observations use a different split.")
        directory, train, groups = load_records(args.data, args.index, "train")
        gate = fit_gate(list(tagged(collect(directory, train, network, args.out_of_fold), groups)))
        policies = POLICIES
    else:
        frozen = json.loads(args.freeze.read_text())
        if frozen["tcn_sha256"] != fingerprint or frozen["features"] != list(FEATURES):
            parser.error("The freeze uses different model weights or feature definitions.")
        gate, policies = frozen["gate"], [Policy(**frozen["policy"])]
    directory, records, groups = load_records(args.data, args.index, args.cohort)
    metrics_for_cohort = display(list(tagged(collect(directory, records, network), groups)), gate, policies)
    if args.cohort == "dev":
        choice, passed = choose_policy(metrics_for_cohort["algorithms"], policies)
        frozen = {"tcn_sha256": fingerprint, "features": list(FEATURES), "gate": gate, "protocol": protocol,
                  "policy": asdict(choice), "passed": passed, "criteria": ACCEPT}
        with args.freeze.open("x", encoding="utf-8") as destination:
            json.dump(frozen, destination, indent=2, allow_nan=False)
    metrics_for_cohort.update(cohort=args.cohort, policy=frozen["policy"], passed=frozen["passed"])
    args.output.write_text(json.dumps(metrics_for_cohort, indent=2, allow_nan=False) + "\n")
    for name, row in metrics_for_cohort["algorithms"].items():
        print(f"{name:25} F1@70 {row['scores'][70]['macro_f1']:.4f} CMLc {row['mean_continuity'][0]:.4f} gate {row['tcn_fraction']:.2f}")


if __name__ == "__main__":
    main()
