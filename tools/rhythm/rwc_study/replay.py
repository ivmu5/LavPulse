"""Recalculate recorded beat counts from the reference and grids in one cache snapshot."""

import argparse
import json
from pathlib import Path

from .cache import read_cache, track_arrays
from .study import f1_counts


def verify(data):
    index, directory = read_cache(data)
    checked, tracks = 0, 0
    results = {}
    for row in index["tracks"]:
        record = row["summary"]
        if record["annotationStatus"] != "ok":
            continue
        scores = record.get("scores") or {}
        with track_arrays(directory, record) as arrays:
            track = {}
            for path, masks in scores.items():
                reference, beats = arrays["reference"], arrays["grid__" + path]
                track[path] = {}
                for window, saved in masks.items():
                    count = f1_counts(reference, beats, int(window[2:-2]))
                    expected = tuple(saved[key] for key in ("hits", "referenceCount", "predictedCount"))
                    if count != expected:
                        raise ValueError(f"Beat counts differ at {record['id']}, {path}, {window}: {count} != {expected}.")
                    track[path][window] = count
                    checked += 1
            tracks += 1
            results[record["id"]] = track
    return {"tracks": tracks, "comparisons": checked, "counts": results}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("data", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    result = verify(args.data)
    if args.output is not None:
        args.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(f"Verified {result['comparisons']} beat counts across {result['tracks']} recordings.")


if __name__ == "__main__":
    main()
