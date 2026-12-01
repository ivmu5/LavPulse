"""Select an anchored phase decoder on development recordings and replay it unchanged."""

import argparse
from collections import defaultdict
from dataclasses import asdict
from hashlib import sha256
import json
from pathlib import Path
from time import perf_counter

import numpy as np
import torch

from rwc_study.models import RATE, evidence
from rwc_study.cache import read_cache, track_arrays
from rwc_study.study import aggregate, f1, paired
from .continuity import continuity_spans
from .decoder import acoustic_observations, decode_tempo, generate, grid_guide, regularize_phase, tempo_likelihood
from .evaluate import metrics
from .events import TemporalObservations, infer
from .phase_segments import SegmentSettings, segment_offsets
from .phase_states import PhaseSettings, refine_phase
from .train_events import rows

CANDIDATES = {
    "local": PhaseSettings(5, 1, .075, .05),
    "wide": PhaseSettings(12, 1, .075, .05),
    "dwell": PhaseSettings(12, 6, .075, .05),
    "contrast": PhaseSettings(12, 6, .075, .22),
    "cautious": PhaseSettings(12, 6, .15, .12),
    "permissive": PhaseSettings(12, 6, .025, .12),
}
SEGMENTS = {
    "global-20ms": SegmentSettings(0, 4),
    "global-50ms": SegmentSettings(0, 10),
    "segments-8s-30ms": SegmentSettings(8, 6),
    "segments-16s-30ms": SegmentSettings(16, 6),
    "segments-16s-60ms": SegmentSettings(16, 12),
    "segments-acoustic": SegmentSettings(16, 6, acoustic_only=True),
}
BASELINE = "joint"
PREVIOUS = "sequence-smooth"


def previous_path(beats, event, total):
    period = grid_guide(beats, len(event))
    if period is None:
        centers, scores = tempo_likelihood(event)
        period = decode_tempo(centers, scores, len(event))
        return generate(event, period, total)
    return regularize_phase(generate(event, period, total), period, event, 4)


def summarize(per_track, errors):
    result = aggregate(per_track, errors)
    result["at20ms_macro_f1"] = float(np.mean([f1(r["at20ms"]) for r in per_track]))
    result["phase_time"] = {field: float(np.mean([r["phase_time"][field] for r in per_track]))
                            for field in ("longest_seconds", "coherent_seconds", "half_phase_seconds")}
    duration = sum(r["phase_time"]["scored_seconds"] for r in per_track)
    result["phase_time"]["fraction_coherent"] = sum(r["phase_time"]["coherent_seconds"] for r in per_track) / duration
    result["by_collection"] = {
        group: aggregate([r for r in per_track if r["collection"] == group])
        for group in sorted({r["collection"] for r in per_track})
    }
    return result


def choose(summaries, configs):
    baseline = summaries[BASELINE]
    allowed = []
    for name in configs:
        trial = summaries[name]
        if (trial["scores"][70]["macro_f1"] >= baseline["scores"][70]["macro_f1"] + .01
                and trial["mean_continuity"][0] >= baseline["mean_continuity"][0] - .005
                and trial["local_tempo_acc1"] >= baseline["local_tempo_acc1"] - .02
                and all(group["scores"][70]["macro_f1"] >= baseline["by_collection"][key]["scores"][70]["macro_f1"] - .05
                        for key, group in trial["by_collection"].items())):
            allowed.append(name)
    if allowed:
        return max(allowed, key=lambda n: summaries[n]["scores"][70]["macro_f1"]), True
    return max(configs, key=lambda n: summaries[n]["mean_continuity"][0]), False


def evaluate(corpus, records, groups, data, model, configs):
    scored, residuals, elapsed = defaultdict(list), defaultdict(list), defaultdict(list)
    # Exclude first-call JIT cost from hot timings.
    phase = next((c for c in configs.values() if isinstance(c, PhaseSettings)), None)
    if phase is not None:
        refine_phase(np.array([0, 480, 960]), 1440, np.zeros(3), np.zeros(3), phase)
    for rec in records:
        with track_arrays(data, rec) as trace:
            features = evidence(trace["audit"], trace["energy"])
            reference = trace["reference"]
            original = trace["grid__joint"]
        total = round(rec["duration"] * RATE)
        observations = infer(model, features)[:, 0]
        broad = acoustic_observations(features, "broad")
        entrants = {
            BASELINE: (original, np.zeros(len(original))),
            PREVIOUS: (previous_path(original, observations, total), np.empty(0)),
        }
        for name, config in configs.items():
            decode = segment_offsets if isinstance(config, SegmentSettings) else refine_phase
            start = perf_counter()
            entrants[name] = decode(original, total, observations, broad, config)
            elapsed[name].append((perf_counter() - start) * 1000)
        for method, (grid, bins) in entrants.items():
            result, errors = metrics(rec, reference, np.empty(0), grid, None)
            phase = bins if isinstance(configs.get(method), PhaseSettings) else np.empty(0)
            state = np.where(phase < -5, -1, np.where(phase > 5, 1, 0))
            group, collection = groups[rec["id"]]
            result.update(method=method, group=group, collection=collection, phase_time=continuity_spans(reference, grid),
                          lane_switches=int(np.count_nonzero(np.diff(state))),
                          moved_beats=int(np.count_nonzero(bins)), beats=len(grid))
            scored[method].append(result)
            residuals[method].append(errors)

    summaries = {key: summarize(records, residuals[key]) for key, records in scored.items()}
    return {
        "corpus": corpus,
        "tracks": len(records),
        "algorithms": summaries,
        "tracks_by_method": scored,
        "comparisons_vs_joint": {key: paired(scored[BASELINE] + records, BASELINE, key, 70)
                                 for key, records in scored.items() if key != BASELINE},
        "timing_ms_p50_p95_max": {key: np.quantile(values, [.5, .95, 1]).tolist() for key, values in elapsed.items()},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("data", type=Path)
    parser.add_argument("split", type=Path)
    parser.add_argument("weights", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--cohort", choices=("dev", "test", "external"), required=True)
    parser.add_argument("--freeze", type=Path, required=True)
    parser.add_argument("--family", choices=("phase", "segments"), default="phase")
    args = parser.parse_args()
    fingerprint = sha256(args.weights.read_bytes()).hexdigest()
    model = TemporalObservations()
    model.load_state_dict(torch.load(args.weights, map_location="cpu", weights_only=True))
    torch.set_num_threads(2)
    if args.cohort == "external":
        index = json.loads(args.split.read_text())
        records = index["records"]
        groups = {r["id"]: (r["group"], r["collection"]) for r in records}
        corpus = index["corpus"]
        arrays = args.data
    else:
        split = json.loads(args.split.read_text())
        index, arrays = read_cache(args.data)
        records = list(rows(index, split, args.cohort))
        groups = {r["id"]: (split[r["id"]][1], r["id"][4]) for r in records}
        corpus = "RWC-" + args.cohort
    configs = CANDIDATES if args.family == "phase" else SEGMENTS
    if args.cohort != "dev":
        frozen = json.loads(args.freeze.read_text())
        if (frozen["cohort"] != "dev" or fingerprint != frozen["weights_sha256"]
                or frozen.get("family", "phase") != args.family or frozen["candidate"] not in configs):
            parser.error("Expected a development freeze for the same decoder family and TCN weights.")
        configs = {frozen["candidate"]: type(configs[frozen["candidate"]])(**frozen["settings"])}
    if not records or len(groups) != len(records):
        parser.error("No unique recordings in the selected cohort.")
    outcome = evaluate(corpus, records, groups, arrays, model, configs)
    if args.cohort == "dev":
        selected, passed = choose(outcome["algorithms"], configs)
        frozen = {"cohort": "dev", "family": args.family, "candidate": selected, "passed": passed,
                  "settings": asdict(configs[selected]), "weights_sha256": fingerprint}
        with args.freeze.open("x") as stream:
            json.dump(frozen, stream, indent=2, allow_nan=False)
    outcome["freeze"] = frozen
    args.output.write_text(json.dumps(outcome, indent=2, allow_nan=False) + "\n")
    for key, row in outcome["algorithms"].items():
        print(f"{key:18} F1@70 {row['scores'][70]['macro_f1']:.4f} "
              f"CMLc {row['mean_continuity'][0]:.4f} longest {row['phase_time']['longest_seconds']:.2f} s")
    print("Selected:", frozen["candidate"], "passed development gate:", frozen["passed"])


if __name__ == "__main__":
    main()
