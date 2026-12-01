"""Compare training boundaries, feature robustness and weight precision at fixed TCN size."""

import argparse
import json
from pathlib import Path
from time import perf_counter

import numpy as np
from sklearn.metrics import average_precision_score
import torch

from rwc_study.cache import read_cache, track_arrays
from rwc_study.models import RATE, evidence
from rwc_study.study import f1, f1_counts
from .events import TemporalObservations, infer, masked_loss, supervision
from .phase_evaluate import previous_path
from .train_events import BATCH, CONTEXT, FIELD, SEED, load, rows


def edge_batch(examples, rng):
    values, targets, masks, real = [], [], [], []
    for selected in rng.integers(len(examples), size=BATCH):
        feats, labels, weight = examples[selected]
        start = rng.integers(max(1, len(feats) - FIELD + 1))
        full = np.arange(start - CONTEXT, start + FIELD + CONTEXT)
        keep = (full >= 0) & (full < len(feats))
        indices = np.clip(full, 0, len(feats) - 1)
        j = indices[CONTEXT:CONTEXT + FIELD]
        values.append(feats[indices].T)
        targets.append(labels[:, j])
        masks.append(weight[:, j] * keep[CONTEXT:CONTEXT + FIELD])
        real.append(keep)
    return [torch.from_numpy(np.asarray(item)) for item in (values, targets, masks, real)]


def forward_masked(model, sequence, mask):
    sequence = sequence * mask[:, None]
    for layer in model.network:
        sequence = layer(sequence) * mask[:, None]
    return sequence


def training(examples, mode, epochs, steps):
    started = perf_counter()
    rng = np.random.default_rng(SEED)
    disturbances = np.random.default_rng(SEED + 100)
    torch.manual_seed(SEED)
    model = TemporalObservations()
    optimizer = torch.optim.AdamW(model.parameters(), lr=.0015, weight_decay=.003)
    for _ in range(epochs * steps):
        x, y, mask, valid = edge_batch(examples, rng)
        if mode == "mask-drop":
            for i in range(len(x)):
                if disturbances.random() < .5:
                    offset = disturbances.integers(CONTEXT, CONTEXT + FIELD - 100)
                    duration = disturbances.integers(10, 100)
                    x[i, :, offset:offset + duration] *= .18
        optimizer.zero_grad(set_to_none=True)
        logits = forward_masked(model, x, valid)[:, :, CONTEXT:CONTEXT + FIELD]
        loss = masked_loss(logits, y, mask)
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 5)
        optimizer.step()
    return model, perf_counter() - started


def reduced_weights(base, mode):
    state = {}
    for name, value in base.state_dict().items():
        if mode == "fp16-storage":
            state[name] = value.half().float()
        elif value.ndim >= 2:
            flattened = value.flatten(1)
            scale = flattened.abs().amax(1, keepdim=True).clamp(min=1e-10) / 127
            state[name] = (torch.round(flattened / scale) * scale).reshape_as(value)
        else:
            state[name] = value
    new = TemporalObservations()
    new.load_state_dict(state)
    return new


def altered(audit, energy):
    rng = np.random.default_rng(41309)
    noise = rng.exponential(size=audit.shape).astype(np.float32)
    drop = audit.copy(), energy.copy()
    for center in range(400, len(audit), 1900):
        drop[0][center:center + 100] *= .10
        drop[1][center:center + 100] *= .10
    return {"clean": evidence(audit, energy), "quiet": evidence(audit * .05, energy * .05),
            "noise": evidence(audit + noise * (.5 * np.quantile(audit, .75, axis=0)), energy),
            "missing_attacks": evidence(*drop)}


def assess(models, directory, development):
    results = {name: {} for name in models}
    rows_out = []
    for row in development:
        with track_arrays(directory, row) as arrays:
            source = altered(arrays["audit"], arrays["energy"])
            ref, down, guide = arrays["reference"], arrays["downbeats"], arrays["grid__joint"]
        truth, mask = supervision(len(source["clean"]), ref, down)
        total = round(RATE * row["duration"])
        baseline = infer(models["original"], source["clean"])
        for condition, features in source.items():
            for name, model in models.items():
                activation = baseline if name == "original" and condition == "clean" else infer(model, features)
                chosen = previous_path(guide, activation[:, 0], total)
                score = f1(f1_counts(ref, chosen, 70))
                ap = []
                for k in range(2):
                    v = mask[k] > 0
                    targets = truth[k, v] >= .36
                    ap.append(float(average_precision_score(targets, activation[v, k])) if targets.any() else None)
                record = {"id": row["id"], "method": name, "condition": condition, "beat_ap": ap[0], "bar_ap": ap[1],
                          "f1_70": score, "activation_mean_abs_vs_original_clean": float(abs(activation - baseline).mean())}
                rows_out.append(record)
    for name in results:
        for test in sorted({record["condition"] for record in rows_out}):
            selected = [record for record in rows_out if record["method"] == name and record["condition"] == test]
            results[name][test] = {field: float(np.mean([r[field] for r in selected if r[field] is not None]))
                                   for field in ("beat_ap", "bar_ap", "f1_70", "activation_mean_abs_vs_original_clean")}
    return {"summaries": results, "tracks": rows_out}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("data", "split", "weights", "output"):
        p.add_argument(name, type=Path)
    p.add_argument("--epochs", default=9, type=int)
    p.add_argument("--steps", default=100, type=int)
    a = p.parse_args()
    torch.set_num_threads(2)
    split = json.loads(a.split.read_bytes())
    index, directory = read_cache(a.data)
    net = TemporalObservations()
    net.load_state_dict(torch.load(a.weights, map_location="cpu", weights_only=True))
    models = {"original": net, **{key: reduced_weights(net, key) for key in ("fp16-storage", "int8-storage")}}
    examples = [load(directory, rec) for rec in rows(index, split, "train")]
    times = {}
    for mode in ("mask", "mask-drop"):
        models[mode], times[mode] = training(examples, mode, a.epochs, a.steps)
        print(mode, times[mode], flush=True)
    result = assess(models, directory, rows(index, split, "dev"))
    result.update(train_seconds=times, epochs=a.epochs, steps=a.steps, split="dev", parameter_count=4730,
                  weight_storage_only=True, classifier_dtype="float32")
    a.output.write_text(json.dumps(result, indent=2, allow_nan=False) + "\n")
    for name, conditions in result["summaries"].items():
        print(name, {k: round(v["f1_70"], 4) for k, v in conditions.items()})


if __name__ == "__main__":
    main()
