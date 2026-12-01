"""Generate out-of-group TCN observations for training a downstream gate."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
from time import perf_counter

import numpy as np
from sklearn.model_selection import GroupKFold
import torch

from rwc_study.cache import read_cache
from .events import TemporalObservations, infer, masked_loss
from .train_events import BATCH, CONTEXT, FIELD, SEED, batch, load, rows


def build(data, split_path, output, epochs=9, steps=100, folds=5):
    split_bytes = split_path.read_bytes()
    split = json.loads(split_bytes)
    cache, directory = read_cache(data)
    training = rows(cache, split, "train")
    groups = [split[row["id"]][1] for row in training]
    output.mkdir()
    examples = [load(directory, row) for row in training]
    protocol = {"split_sha256": sha256(split_bytes).hexdigest(), "epochs": epochs, "steps": steps,
                "batch": BATCH, "seed": SEED, "parts": []}
    for fold, (keep, predict) in enumerate(GroupKFold(n_splits=folds).split(examples, groups=groups)):
        started = perf_counter()
        torch.manual_seed(SEED)
        rng = np.random.default_rng(SEED)
        network = TemporalObservations()
        optimizer = torch.optim.AdamW(network.parameters(), lr=.0015, weight_decay=.003)
        local = [examples[i] for i in keep]
        held_groups = sorted({groups[i] for i in predict})
        training_groups = sorted({groups[i] for i in keep})
        if set(held_groups) & set(training_groups):
            raise ValueError("Training overlapped with held-out musical groups.")
        for _ in range(epochs * steps):
            signal, target, observed = batch(local, rng)
            optimizer.zero_grad(set_to_none=True)
            logits = network(signal)[:, :, CONTEXT:CONTEXT + FIELD]
            loss = masked_loss(logits, target, observed)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(network.parameters(), 5)
            optimizer.step()
        for i in predict:
            values = infer(network, examples[i][0])
            np.save(output / (training[i]["id"] + ".npy"), values, allow_pickle=False)
        protocol["parts"].append({"fold": fold, "held_groups": held_groups, "fit_groups": training_groups,
                                  "held_ids": [training[i]["id"] for i in predict],
                                  "seconds": perf_counter() - started})
        print(f"Fold {fold}: {len(keep)} fit, {len(predict)} held", flush=True)
    (output / "protocol.json").write_text(json.dumps(protocol, indent=2) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("data", type=Path)
    parser.add_argument("split", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--threads", type=int, default=2)
    args = parser.parse_args()
    torch.set_num_threads(args.threads)
    build(args.data, args.split, args.output)


if __name__ == "__main__":
    main()
