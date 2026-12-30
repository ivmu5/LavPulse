"""Validate a private cross-corpus inventory and prepare a non-holdout analysis plan.

The existing RWC partitioner remains the source of RWC group assignments.
This tool checks declared identities across datasets; it cannot infer musical
relationships or independently certify annotation provenance.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import sys

PARTS = ("train", "dev", "regression", "holdout")
GENRES = ("dnb", "jungle", "breakbeat", "dubstep", "house", "techno",
          "hip-hop", "pop", "rock", "jazz", "live", "synthetic")
LABELS = {"beats", "downbeats", "tempo", "tempo_changes", "meter", "key", "structure"}
PROVENANCE = {"independent", "manual-taps", "synthetic", "unknown"}
HEX64 = re.compile(r"[0-9a-f]{64}")
HEX40 = re.compile(r"[0-9a-f]{40}")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def unique_object(items):
    result = {}
    for key, value in items:
        if key in result:
            raise ValueError(f"duplicate JSON key: {key}")
        result[key] = value
    return result


def read_manifest(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique_object)


def require_text(obj, field):
    value = obj.get(field)
    if not isinstance(value, str) or not value.strip() or value != value.strip():
        raise ValueError(f"missing or invalid {field}")
    return value


def require_hash(obj, field, pattern=HEX64):
    value = require_text(obj, field)
    if not pattern.fullmatch(value):
        raise ValueError(f"invalid {field}")
    return value


def validate(manifest, previous=()):
    if not isinstance(manifest, dict) or type(manifest.get("schema")) is not int or manifest["schema"] != 1:
        raise ValueError("unsupported corpus schema")
    require_text(manifest, "corpus_version")
    require_hash(manifest, "source_revision", HEX40)
    rows = manifest.get("recordings")
    if not isinstance(rows, list):
        raise ValueError("recordings must be a list")
    prior_groups = {row["group"] for m in previous for row in m["recordings"]}
    prior_audio = {row["audio_sha256"] for m in previous for row in m["recordings"]}
    ids, groups, hashes = set(), {}, {}
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("recording must be an object")
        item = require_text(row, "id")
        group = require_text(row, "group")
        part = require_text(row, "split")
        genre = require_text(row, "genre")
        provenance = require_text(row, "annotation_origin")
        for field in ("dataset", "source", "rights_basis", "audio_path", "annotation_path"):
            require_text(row, field)
        audio = require_hash(row, "audio_sha256")
        require_hash(row, "annotation_sha256")
        labels = row.get("labels")
        if (not isinstance(labels, list) or not labels or
                any(not isinstance(label, str) or label not in LABELS for label in labels) or
                len(set(labels)) != len(labels) or ("downbeats" in labels and "beats" not in labels)):
            raise ValueError(f"{item}: invalid labels")
        if item in ids:
            raise ValueError(f"duplicate id: {item}")
        ids.add(item)
        if part not in PARTS or genre not in GENRES or provenance not in PROVENANCE:
            raise ValueError(f"{item}: invalid split, genre or annotation origin")
        if groups.setdefault(group, part) != part:
            raise ValueError(f"{item}: related group crosses splits")
        if audio in hashes:
            raise ValueError(f"{item}: identical audio must occur only once in the inventory")
        hashes[audio] = item
        if type(row.get("previously_exposed")) is not bool:
            raise ValueError(f"{item}: explicitly declare previously_exposed")
        if part == "holdout":
            if (row["previously_exposed"] or provenance != "independent" or genre == "synthetic"
                    or group in prior_groups or audio in prior_audio):
                raise ValueError(f"{item}: holdout is not independently eligible")
    return rows


def inventory(rows):
    by_part = {part: [r for r in rows if r["split"] == part] for part in PARTS}
    return {
        "recordings": len(rows),
        "split_counts": {part: len(items) for part, items in by_part.items()},
        "groups": {part: len({r["group"] for r in items}) for part, items in by_part.items()},
        "genres": dict(sorted(Counter(r["genre"] for r in rows).items())),
        "missing_genres": sorted(set(GENRES) - {r["genre"] for r in rows}),
        "holdout_labels": dict(sorted(Counter(label for r in by_part["holdout"] for label in r["labels"]).items())),
        "holdout_genres": dict(sorted(Counter(r["genre"] for r in by_part["holdout"]).items())),
        "note": "Inventory only; declared grouping and independent provenance require review."
    }


def plan(path, manifest, rows, part, manifest_sha):
    if part not in ("train", "dev", "regression"):
        raise ValueError("holdout requires a separate frozen acceptance protocol")
    selected = [r for r in rows if r["split"] == part]
    if not selected:
        raise ValueError(f"no recordings in {part}")
    result = []
    for row in selected:
        audio = (path.parent / row["audio_path"]).resolve(strict=True)
        annotation = (path.parent / row["annotation_path"]).resolve(strict=True)
        if not audio.is_file() or not annotation.is_file():
            raise ValueError(f"{row['id']}: recording and annotation must be files")
        if digest(audio) != row["audio_sha256"] or digest(annotation) != row["annotation_sha256"]:
            raise ValueError(f"{row['id']}: artifact digest mismatch")
        if audio.suffix.lower() not in (".wav", ".mp3", ".ogg", ".oga"):
            raise ValueError(f"{row['id']}: portable baseline requires WAV, MP3 or Ogg/Vorbis")
        result.append({"id": row["id"], "audioPath": str(audio),
                       "audioSha256": row["audio_sha256"],
                       "annotationSha256": row["annotation_sha256"]})
    return {"schema": 1, "sourceRevision": manifest["source_revision"],
            "corpusVersion": manifest["corpus_version"], "manifestSha256": manifest_sha,
            "split": part, "recordings": sorted(result, key=lambda x: x["id"])}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("--previous", type=Path, action="append", default=[],
                        help="Previously exposed inventories; compare against every recording.")
    parser.add_argument("--plan", choices=("train", "dev", "regression"),
                        help="Verify selected local artifacts and emit a private portable run plan.")
    args = parser.parse_args()
    try:
        # Validate past inventories before using their identities as a leakage guard.
        previous = [read_manifest(p) for p in args.previous]
        for m in previous:
            validate(m)
        raw = args.manifest.read_bytes()
        manifest = json.loads(raw, object_pairs_hook=unique_object)
        rows = validate(manifest, previous)
        result = (plan(args.manifest, manifest, rows, args.plan, hashlib.sha256(raw).hexdigest())
                  if args.plan else inventory(rows))
        print(json.dumps(result, indent=2, sort_keys=True, ensure_ascii=False))
    except (ValueError, OSError) as exc:
        parser.exit(1, f"Corpus validation failed: {exc}\n")


if __name__ == "__main__":
    main()
