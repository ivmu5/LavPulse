"""Fit compact observation models using train/dev only. Store weights in a local work directory."""
import argparse
import json
from pathlib import Path
from time import perf_counter

import numpy as np
from sklearn.metrics import average_precision_score
import torch

from rwc_study.models import evidence
from rwc_study.cache import read_cache, track_arrays
from .events import LinearObservations, TemporalObservations, infer, masked_loss, supervision

SEED = 14071
MODELS = {"linear": LinearObservations, "tcn": TemporalObservations}
SPANS = (1, 3, 6, 9)
BATCH = 6
FIELD = 768
CONTEXT = 128


def rows(index, split_map, part):
    if isinstance(index, Path):
        index, _ = read_cache(index)
    report = index["tracks"]
    return sorted((r["summary"] for r in report if r["summary"]["annotationStatus"]=="ok"
                   and split_map[r["summary"]["id"]][0]==part), key=lambda r:r["id"])


def load(data, row):
    with track_arrays(data, row) as z:
        x = evidence(z["audit"], z["energy"])
        time = z["reference"]
        y, m = supervision(len(x), time, z["downbeats"])
    return x, y, m


def batch(data, rng):
    signals, targets, masks = [], [], []
    for key in rng.integers(len(data), size=BATCH):
        x, y, m = data[key]
        start = rng.integers(max(1, len(x)-FIELD+1))
        clip = np.clip(np.arange(start-CONTEXT, start+FIELD+CONTEXT), 0, len(x)-1)
        central = np.arange(start, start+FIELD)
        valid = central < len(x)
        j = np.minimum(central, len(x)-1)
        signals.append(x[clip].T)
        targets.append(y[:, j])
        masks.append(m[:, j]*valid)
    return [torch.from_numpy(np.asarray(s)) for s in (signals, targets, masks)]


def development(model, dev):
    beat_ap, downbeat_ap = [], []
    for x, y, m in dev:
        scores = infer(model, x)
        for h, target in enumerate((beat_ap, downbeat_ap)):
            keep = m[h]>0
            positives = y[h,keep] >= .36
            if positives.any():
                target.append(average_precision_score(positives, scores[keep,h]))
    return float(np.mean(beat_ap)), float(np.mean(downbeat_ap)) if downbeat_ap else None


def train(kind, data, dev, output, steps):
    rng = np.random.default_rng(SEED)
    torch.manual_seed(SEED)
    model = MODELS[kind]()
    options = torch.optim.AdamW(model.parameters(), lr=.0015, weight_decay=.003)
    best, history = -1.0, []
    start_time = perf_counter()
    for epoch in range(1, max(SPANS)+1):
        model.train()
        losses = []
        for _ in range(steps):
            x, y, m = batch(data, rng)
            options.zero_grad(set_to_none=True)
            score = model(x)[:, :, CONTEXT:CONTEXT+FIELD]
            loss = masked_loss(score, y, m)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 5)
            options.step()
            losses.append(float(loss.detach()))
        if epoch in SPANS:
            ap, db_ap = development(model, dev)
            history.append({"epoch":epoch, "beat_ap":ap, "downbeat_ap":db_ap,
                            "masked_training_loss":float(np.mean(losses)), "elapsed_s": perf_counter()-start_time})
            print(kind, history[-1], flush=True)
            if ap > best:
                best = ap
                torch.save(model.state_dict(), output/f"{kind}.pt")
    return {"parameters":sum(p.numel() for p in model.parameters()), "steps_per_epoch": steps,
            "best_epoch":max(history, key=lambda s:s["beat_ap"])["epoch"], "history":history}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("data", type=Path)
    p.add_argument("split", type=Path)
    p.add_argument("output", type=Path)
    p.add_argument("--threads", type=int, default=4)
    p.add_argument("--steps", type=int, default=100)
    p.add_argument("--model", choices=MODELS)
    a = p.parse_args()
    torch.set_num_threads(a.threads)
    a.output.mkdir(parents=True, exist_ok=True)
    split_map = json.loads(a.split.read_text())
    index, arrays = read_cache(a.data)
    train_data = [load(arrays, row) for row in rows(index, split_map, "train")]
    dev = [load(arrays, row) for row in rows(index, split_map, "dev")]
    print(len(train_data), "train recordings,", len(dev), "development recordings", flush=True)
    for kind in (a.model,) if a.model else MODELS:
        history = train(kind, train_data, dev, a.output, a.steps)
        (a.output/f"{kind}.json").write_text(json.dumps(history, indent=2, allow_nan=False)+"\n")


if __name__ == "__main__":
    main()
