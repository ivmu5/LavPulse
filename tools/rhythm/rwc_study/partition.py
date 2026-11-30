"""Group RWC recordings by work, audio hash and credited performer before splitting."""
from collections import Counter
import csv
import hashlib
import re
import unicodedata

import numpy as np

PARTS = ("train", "dev", "test")
COLLECTIONS = "CGJPR"


def canonical(s):
    return "".join(c for c in unicodedata.normalize("NFKC", s).casefold() if c.isalnum())


def partition(rows, metadata_path):
    with metadata_path.open(encoding="utf-8-sig", newline="") as stream:
        metadata = {row["RWCID"]: row for row in csv.DictReader(stream, delimiter=";")}
    parents = {row["id"]: row["id"] for row in rows}

    def root(key):
        while parents[key] != key:
            key = parents[key]
        return key

    identities = {}
    for record in rows:
        key = record["id"]
        meta = metadata[key]
        title = meta["Title"]
        if meta["CollID"] == "J" and meta["Variation"].startswith("Instrumentation"):
            title = title.partition(" (")[0]
        work = re.fullmatch(r"RWC_([CGJPR]\d{3})[A-Z]?", key)[1]
        keys = (("family", work), ("work", canonical(title)),
                ("audio", record["sha256"]), ("performer", canonical(meta["Artist"])))
        for typ, identity in keys:
            if not identity:
                continue
            owner = identities.setdefault((typ, identity), key)
            a, b = sorted((root(key), root(owner)))
            parents[b] = a

    groups = {}
    for key in parents:
        groups.setdefault(root(key), []).append(key)
    counts = Counter(key[4] for key in parents)
    scale = np.array([max(1, counts[letter]) for letter in COLLECTIONS])
    targets = np.array([.60, .20, .20])[:, None] * scale
    totals = np.zeros_like(targets)
    assignments = {}
    increments = {}
    order = sorted(groups, key=lambda k: (-len(groups[k]), hashlib.sha256(("rwc-v1:" + k).encode()).digest()))
    for group in order:
        keys = sorted(groups[group])
        multiple = Counter(key[4] for key in keys)
        increment = np.array([multiple[letter] for letter in COLLECTIONS])
        penalty = np.sum(((totals+increment-targets)/scale)**2 - ((totals-targets)/scale)**2, axis=1)
        idx = int(np.argmin(penalty))
        totals[idx] += increment
        assignments[group] = idx
        increments[group] = increment

    # Cover a missing collection where a whole group can move without removing
    # the only representation of another collection in its current partition.
    for idx, col in zip(*np.nonzero(totals == 0), strict=True):
        if totals[idx, col]:
            continue
        moves = []
        for group, old in assignments.items():
            inc = increments[group]
            if old == idx or not inc[col] or np.any((inc > 0) & (inc == totals[old])):
                continue
            source, destination = (totals[old]-targets[old])/scale, (totals[idx]-targets[idx])/scale
            step = inc / scale
            cost = np.sum((source-step)**2 - source**2 + (destination+step)**2 - destination**2)
            moves.append((cost, group))
        if moves:
            _, group = min(moves)
            totals[assignments[group]] -= increments[group]
            totals[idx] += increments[group]
            assignments[group] = idx
    return {key: (PARTS[assignments[group]], group) for group, ids in groups.items() for key in ids}
