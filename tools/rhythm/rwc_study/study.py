"""Freeze RWC models on train/dev, then score only the chosen configurations on test."""
import argparse
from collections import Counter
import json
from pathlib import Path
from time import perf_counter
import warnings

import mir_eval.beat
import numpy as np

from .models import (RATE, HOP, candidate_features, choose_candidate, event_evidence,
                    evidence, fit_events, fit_ranker, label_samples, onset_signals, phase_refine)
from .partition import PARTS, partition
from .cache import read_cache, track_arrays
from rhythm_metrics import timing_errors

TOLS = (30, 50, 70, 100, 180)
CONTROLS = (
    "confirmed", "predicted", "baseline", "joint", "hybrid",
    "envelope_envelope-hybrid", "envelope_envelope-refined-decay",
)
SEED = 20261130
ALPHAS = (0.5, 2.0, 8.0, 32.0)
MARGINS = (0.0, .025, .05)
PHASE_OPTIONS = tuple((name, radius, smoothness, .10)
                      for name in ("broad", "bass", "rise", "event")
                      for radius in (4, 8) for smoothness in (0.0, .025))
RANK_LIMITS = (True, False)


def f1_counts(reference, grid, ms, *, reference_frames=None):
    # Preserve the archived RWC seconds-domain results. Fresh canonical-frame
    # annotations use integer arithmetic so an exact tolerance edge is inclusive.
    if reference_frames is None:
        actual = reference.tolist()
        predicted = (grid / RATE).tolist()
        threshold = ms / 1000
    else:
        actual = reference_frames.tolist()
        predicted = grid.tolist()
        threshold = ms * RATE // 1000
    i = j = hits = 0
    while i < len(actual) and j < len(predicted):
        delta = predicted[j] - actual[i]
        if delta < -threshold:
            j += 1
        elif delta > threshold:
            i += 1
        else:
            hits += 1
            i += 1
            j += 1
    return hits, len(actual), len(predicted)


def f1(count):
    hits, refs, estimates = count
    return 2 * hits / (refs + estimates)


def grid_for(track, name):
    return track["grids"].get(name, np.empty(0, dtype=np.int64))


def load_tracks(rows, data):
    for row in rows:
        summary = row["summary"]
        with track_arrays(data, summary) as source:
            track = {
                "row": summary, "total": round(summary["duration"] * RATE),
                "reference": source["reference"], "signals": evidence(source["audit"], source["energy"]),
                "grids": {name[6:]: source[name] for name in source.files if name.startswith("grid__")},
            }
        yield track


def get_f1(track, name):
    return track["row"]["scores"][name]["at70ms"]["f1"]


def features(track, signal, limited, primary):
    return candidate_features(track["grids"], track["signals"], signal, track["total"], limited, primary)


def phase_path(track, primary, signals, params):
    kind, radius, smoothness, anchor = params
    return phase_refine(grid_for(track, primary), signals[kind], track["total"], radius, smoothness, anchor)


def select_configs(train, dev, data):
    phase_fit = []
    rank_fit = {limited: [] for limited in RANK_LIMITS}
    rng = np.random.default_rng(SEED)
    primary = max(("joint", "hybrid"), key=lambda name: np.mean(
        [row["summary"]["scores"][name]["at70ms"]["f1"] for row in dev]))
    for tr in load_tracks(train, data):
        phase_fit.append(label_samples(tr["signals"], np.rint(tr["reference"] * RATE).astype(np.int64), rng))
        signal = onset_signals(tr["signals"])["broad"]
        for limited in RANK_LIMITS:
            names, x = features(tr, signal, limited, primary)
            if len(names) >= 2:
                rank_fit[limited].append((x, np.array([get_f1(tr, name) for name in names])))
    event = fit_events(phase_fit)
    print("Training complete. Developing on", len(dev), "tracks", flush=True)
    rankers = {(limited, alpha): fit_ranker(rank_fit[limited], alpha)
               for limited in RANK_LIMITS for alpha in ALPHAS}
    rank_dev = {(limited, alpha, margin): [] for limited, alpha in rankers for margin in MARGINS}
    phase_dev = {par: [] for par in PHASE_OPTIONS}
    for tr in load_tracks(dev, data):
        signals = onset_signals(tr["signals"])
        signals["event"] = event_evidence(tr["signals"], event)
        for limited in RANK_LIMITS:
            names, x = features(tr, signals["broad"], limited, primary)
            for alpha in ALPHAS:
                for margin in MARGINS:
                    choice = choose_candidate(names, x, rankers[limited, alpha], primary, margin) if names else primary
                    rank_dev[limited, alpha, margin].append(get_f1(tr, choice))
        for par in PHASE_OPTIONS:
            g = phase_path(tr, primary, signals, par)
            phase_dev[par].append([f1(f1_counts(tr["reference"], g, ms)) for ms in (30, 50, 70)])
    rank_config = max(rank_dev, key=lambda p: np.mean(rank_dev[p]))
    phase_scores = {par: np.mean(values, axis=0) for par, values in phase_dev.items()}
    best_phase = max(phase_scores, key=lambda p: phase_scores[p] @ np.array([.2, .3, .5]))
    fixed_phase = max((p for p in phase_scores if p[0]!="event"),
                      key=lambda p: phase_scores[p] @ np.array([.2, .3, .5]))
    supervised_phase = max((p for p in phase_scores if p[0]=="event"),
                           key=lambda p: phase_scores[p] @ np.array([.2, .3, .5]))
    return ({"primary": primary, "rank": rank_config, "phase": best_phase,
             "fixed_phase": fixed_phase, "supervised_phase": supervised_phase,
             "event_samples": sum(len(y) for _,y in phase_fit),
             "event_dimensions": int(event[1].n_features_in_),
             "rank_dev": [{"params": p, "macro_f1_70": float(np.mean(v))} for p,v in rank_dev.items()],
             "phase_dev": [{"params": p, "macro_f1_30_50_70": v.tolist()} for p,v in phase_scores.items()]},
            event, rankers[rank_config[:2]])


def local_tempos(x, centers):
    steps = np.diff(x)
    middle = (x[1:] + x[:-1]) * .5
    left, right = np.searchsorted(middle, centers-4), np.searchsorted(middle, centers+4)
    return np.array([60/np.median(steps[a:b]) if b-a>=4 else np.nan for a,b in zip(left,right,strict=True)])


def measure(track, grid, ref_tempo, centers, *, reference_frames=None):
    ref = track["reference"]
    time = grid / RATE
    counts = [f1_counts(ref, grid, ms, reference_frames=reference_frames) for ms in TOLS]
    frame_ref = np.rint(ref*RATE).astype(np.int64) if reference_frames is None else reference_frames
    residuals = -timing_errors(grid, frame_ref, 70*RATE//1000) / (RATE/1000)
    # Standard continuity with the usual 5 s start trim. F1 above covers the entire track.
    with warnings.catch_warnings():
        warnings.filterwarnings("ignore", message=".*beats are empty.*")
        cmlc, cmlt, amlc, amlt = mir_eval.beat.continuity(
            mir_eval.beat.trim_beats(ref), mir_eval.beat.trim_beats(time))
    bpm = 60 / float(np.median(np.diff(time))) if len(time) >= 4 else None
    est = local_tempos(time, centers)
    valid = np.isfinite(ref_tempo)
    paired = valid & np.isfinite(est)
    local_correct = np.count_nonzero(paired & (np.abs(est-ref_tempo) <= .04*ref_tempo))
    return ({
        "counts": counts, "bpm": bpm, "continuity": [cmlc, cmlt, amlc, amlt],
        "span": float((time[-1]-time[0])/track["row"]["duration"]) if len(time)>1 else 0.0,
        "local_tempo": [int(local_correct), int(paired.sum()), int(valid.sum())],
        "local_logerr": float(np.abs(np.log2(est[paired]/ref_tempo[paired])).sum()),
    }, residuals)


def aggregate(rows, residuals=None):
    counts = np.array([row["counts"] for row in rows])
    total = counts.sum(axis=0)
    hit, ref, pred = total.T
    p = np.divide(hit, pred, where=pred>0, out=np.zeros(len(TOLS)))
    f1mean = np.mean(2*counts[:, :, 0]/(counts[:, :, 1]+counts[:, :, 2]), axis=0)
    macro_precision = np.divide(counts[:, :, 0], counts[:, :, 2], where=counts[:, :, 2]>0,
                                out=np.zeros(counts.shape[:2])).mean(axis=0)
    macro_recall = np.divide(counts[:, :, 0], counts[:, :, 1], where=counts[:, :, 1]>0,
                             out=np.zeros(counts.shape[:2])).mean(axis=0)
    bpm_ratios = [r["bpm"]/r["reference_bpm"] for r in rows if r["bpm"] is not None]
    tempo_acc1 = np.count_nonzero(np.abs(np.array(bpm_ratios)-1)<=.04)
    tempo_acc2 = sum(any(abs(x/y-1)<=.04 for y in (1/3, .5, 1, 2, 3)) for x in bpm_ratios)
    # Keep historical acc2 (including triple meter) unchanged; octave-only is distinct.
    tempo_octave = sum(any(abs(x/y-1)<=.04 for y in (.5, 1, 2)) for x in bpm_ratios)
    errors = np.asarray(bpm_ratios)
    metric = {str(mult): int(np.count_nonzero(abs(errors/mult-1)<=.04)) for mult in (.5, 2, 1/3, 3)}
    a, b, c = np.array([r["local_tempo"] for r in rows]).sum(axis=0)
    result = {
        "n": len(rows), "scores": {ms: {"macro_f1": f1mean[i], "macro_precision": macro_precision[i],
                                        "macro_recall": macro_recall[i], "micro_f1": f1(tuple(total[i])),
                                        "micro_precision": p[i], "micro_recall": hit[i]/ref[i]}
                                  for i,ms in enumerate(TOLS)},
        "tempo_with_estimate": len(bpm_ratios), "tempo_acc1": tempo_acc1/len(rows),
        "tempo_acc2": tempo_acc2/len(rows), "tempo_acc_octave": tempo_octave/len(rows),
        "tempo_met_level_counts": metric,
        "mean_span": float(np.mean([r["span"] for r in rows])),
        "mean_continuity": np.mean([r["continuity"] for r in rows], axis=0).tolist(),
        "local_tempo_acc1": float(a/c) if c else None, "local_tempo_available": float(b/c) if c else None,
        "local_tempo_mean_abs_octave_error": sum(r["local_logerr"] for r in rows)/b if b else None,
    }
    if residuals is not None:
        delta = np.concatenate(residuals)
        result["phase_matched"] = {
            "count": len(delta),
            "signed_mean": float(np.mean(delta)), "signed_median": float(np.median(delta)),
            "mean_abs": float(np.mean(abs(delta))), "median_abs": float(np.median(abs(delta))),
            "p95_abs": float(np.quantile(abs(delta), .95)),
            "p99_abs": float(np.quantile(abs(delta), .99)),
            "signed_hist": np.histogram(delta, bins=(-np.inf,-60,-40,-20,0,20,40,60,np.inf))[0].tolist(),
        } if len(delta) else None
    return result


def paired(rows, left, right, ms):
    groups = {}
    column = TOLS.index(ms)
    differences = []
    right_by_id = {r["id"]: r for r in rows if r["method"]==right}
    for row in rows:
        if row["method"]!=left:
            continue
        lhs, rhs = row["counts"][column], right_by_id[row["id"]]["counts"][column]
        change = f1(rhs) - f1(lhs)
        differences.append(change)
        groups.setdefault(row["group"], []).append(change)
    count = np.array([len(v) for v in groups.values()])
    sums = np.array([sum(v) for v in groups.values()])
    draw = np.random.default_rng(SEED).integers(len(groups), size=(10000, len(groups)))
    samples = sums[draw].sum(1)/count[draw].sum(1)
    return {"delta": float(np.mean(differences)), "group_bootstrap_95": np.quantile(samples, [.025,.975]).tolist(),
            "up": sum(d>0 for d in differences), "down": sum(d<0 for d in differences), "groups": len(groups)}


def evaluate(rows, split, data, conf, event, ranker):
    results = []
    phase_residuals = {}
    budgets = {}
    primary = conf["primary"]
    limited, _, margin = conf["rank"]
    for tr in load_tracks(rows, data):
        start = perf_counter()
        signals = onset_signals(tr["signals"])
        names, x = features(tr, signals["broad"], limited, primary)
        name = choose_candidate(names, x, ranker, primary, margin) if names else primary
        rank_seconds = perf_counter() - start
        start = perf_counter()
        signals["event"] = event_evidence(tr["signals"], event)
        event_seconds = perf_counter() - start
        if len(tr["reference"])<=4:
            raise ValueError("Reference too short for local estimates.")
        best = max(tr["row"]["scores"], key=lambda a: get_f1(tr,a))
        # The retrospective oracle selects at 70 ms, with the same grid scored at all tolerances.
        candidates = {key: grid_for(tr, key) for key in CONTROLS}
        candidates.update({"oracle": grid_for(tr, best), "rank": grid_for(tr, name)})
        start = perf_counter()
        candidates["phase_fixed"] = phase_path(tr, primary, signals, conf["fixed_phase"])
        phase_seconds = perf_counter() - start
        candidates["phase_supervised"] = phase_path(tr, primary, signals, conf["supervised_phase"])
        # The primary and model options were chosen on dev. This combination was fixed ahead of test.
        candidates["rank_phase"] = phase_path(tr, name, signals, conf["phase"])
        reference, row = tr["reference"], tr["row"]
        centers = np.arange(4, row["duration"] - 4, 4)
        ref_tempo = local_tempos(reference, centers)
        ident, ref_bpm = row["id"], row["referenceBpm"]
        for key, grid in candidates.items():
            metrics, residuals = measure(tr, grid, ref_tempo, centers)
            if key in row["scores"]:
                for i,ms in enumerate(TOLS):
                    if ms in (50,70,100):
                        old = row["scores"][key][f"at{ms}ms"]
                        if metrics["counts"][i] != (old["hits"], old["referenceCount"], old["predictedCount"]):
                            raise ValueError(f"Archive score mismatch {ident} {key} {ms}")
            results.append({"id": ident, "collection": ident[4], "group": split[ident][1], "method": key,
                             "reference_bpm": ref_bpm, "reported_bpm": row["bpm"],
                             "source": name if key.startswith("rank") else (best if key=="oracle" else key),
                             **metrics})
            phase_residuals.setdefault(key, []).append(residuals)
        for label, seconds in (
            ("ranking", rank_seconds), ("event_inference", event_seconds), ("fixed_phase_dp", phase_seconds),
        ):
            budgets.setdefault(label, []).append(seconds*1000)
    summary = {}
    methods = list(phase_residuals)
    for method in methods:
        subset = [row for row in results if row["method"]==method]
        summary[method] = aggregate(subset, phase_residuals[method])
        summary[method]["by_collection"] = {
            coll: aggregate([r for r in subset if r["collection"]==coll])
            for coll in sorted({r["collection"] for r in subset})
        }
        summary[method]["source_counts"] = dict(Counter(row["source"] for row in subset))
    summary["paired"] = {
        key: {ms: paired(results, primary, key, ms) for ms in (30, 50, 70)}
        for key in ("rank", "phase_fixed", "phase_supervised", "rank_phase", "oracle")
    }
    summary["timing_ms"] = {
        name: dict(zip(("median","p95","max"), np.quantile(times,[.5,.95,1]).tolist(),strict=True))
        for name,times in budgets.items()
    }
    return summary, results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data", required=True, type=Path)
    parser.add_argument("--metadata", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    index, arrays = read_cache(args.data)
    rows = index["tracks"]
    splits = partition([r["summary"] for r in rows], args.metadata)
    args.output.mkdir(exist_ok=True, parents=True)
    (args.output/"split.json").write_text(json.dumps(splits, sort_keys=True, indent=2)+"\n")
    use = sorted((r for r in rows if r["summary"]["annotationStatus"]=="ok"), key=lambda r:r["summary"]["id"])
    sets = {k: [r for r in use if splits[r["summary"]["id"]][0]==k] for k in PARTS}
    for k, part in sets.items():
        print(k, len(part), dict(Counter(r["summary"]["id"][4] for r in part)), flush=True)
    conf, event, ranker = select_configs(sets["train"], sets["dev"], arrays)
    (args.output/"frozen.json").write_text(json.dumps(conf, indent=2, allow_nan=False)+"\n")
    print("Frozen:", {k:v for k,v in conf.items() if not k.endswith("_dev")}, flush=True)
    summary, results = evaluate(sets["test"], splits, arrays, conf, event, ranker)
    (args.output/"test.json").write_text(json.dumps(summary, indent=2, allow_nan=False)+"\n")
    (args.output/"test_tracks.json").write_text(json.dumps(results, indent=2, allow_nan=False)+"\n")
    for method in CONTROLS+("rank","phase_fixed","phase_supervised","rank_phase","oracle"):
        print(method, " ".join(f"{row['macro_f1']:.4f}" for row in summary[method]["scores"].values()), flush=True)


if __name__ == "__main__":
    main()
