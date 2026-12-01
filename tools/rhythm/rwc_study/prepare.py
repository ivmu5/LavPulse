"""Validate RWC report details and publish a reusable snapshot of their numeric arrays."""

import argparse
from collections import Counter
from pathlib import Path

import numpy as np

from rwc_report import detail_stem, open_report
from .cache import FeatureCache, cache_lock

RATE = 48000


def matrix(records, keys, dtype=np.float32):
    values = np.fromiter((row[key] for row in records for key in keys), dtype=dtype,
                         count=len(records) * len(keys)).reshape(len(records), len(keys))
    if not np.isfinite(values).all():
        raise ValueError("Non-finite RWC feature.")
    return values


def timestamps(records, name):
    values = np.asarray(records, dtype=np.float64)
    if values.ndim != 1 or not np.isfinite(values).all() or np.any(values < 0) or np.any(np.diff(values) <= 0):
        raise ValueError(f"Invalid reference clock at {name!r}.")
    return values


def numeric_record(source, name, domain):
    summary = source["summary"]
    duration = summary["duration"]
    if type(duration) not in (int, float) or not np.isfinite(duration) or duration <= 0:
        raise ValueError(f"Invalid duration at {name!r}.")
    total = round(duration * RATE)
    rhythm = source.get("Rhythm") or {}
    trace = source.get("trace") or {}
    reference = timestamps(source["reference"], name)
    downbeats = timestamps(source["downbeats"], name)
    if summary["annotationStatus"] == "ok" and (not len(reference)
            or (reference[-1] >= duration if domain == "clip-tail" else reference[-1] > duration + .1)):
        raise ValueError(f"Reference lies outside its declared domain at {name!r}.")
    if not np.isin(downbeats, reference).all():
        raise ValueError(f"Downbeat missing from reference at {name!r}.")
    grids = {}
    for variant, beats in source["candidates"].items():
        if not isinstance(beats, list) or any(type(beat) is not int or not 0 <= beat < total for beat in beats):
            raise ValueError(f"Invalid {variant} frame clock at {name!r}.")
        frames = np.asarray(beats, dtype=np.int64)
        if np.any(np.diff(frames) <= 0):
            raise ValueError(f"Invalid {variant} frame order at {name!r}.")
        grids["grid__" + variant] = frames
    audit = trace.get("auditFlux") or []
    energy = trace.get("energy") or []
    flux = trace.get("spectral") or []
    if any(row["Frame"] != j * 480 for j, row in enumerate(audit)):
        raise ValueError(f"Invalid audit clock at {name!r}.")
    if any(row["Frame"] != 1024 + j * 960 for j, row in enumerate(flux)):
        raise ValueError(f"Invalid spectral clock at {name!r}.")
    if energy and len(energy) != (total + 479) // 480:
        raise ValueError(f"Invalid energy clock at {name!r}.")
    counts = {"audit_frames": len(audit), "energy_frames": len(energy), "spectral_frames": len(flux)}
    arrays = dict(reference=reference, downbeats=downbeats,
                  audit=matrix(audit, ("Sub", "Bass", "LowMid", "Mid", "High")),
                  energy=matrix(energy, ("Low", "Mid", "High")),
                  spectral=matrix(flux, ("Sub", "Bass", "LowMid", "Mid", "High")),
                  onsets=matrix(rhythm.get("OnsetDiagnostics", []), ("Frame", "Strength", "Accent"), np.float64),
                  sections=matrix(rhythm.get("Sections", []), ("StartFrame", "EndFrame", "Bpm", "Confidence",
                                                               "OnsetCount", "MatchedBeats"), np.float64),
                  beat_estimates=matrix(rhythm.get("BeatEstimates", []), ("Frame", "Confidence", "CorrectionFrames",
                                                                        "MatchedOnset", "EnergyBreak", "Confirmed"), np.float64),
                  windows=matrix(rhythm.get("Windows", []), ("StartFrame", "EndFrame", "Bpm", "Confidence",
                                                             "OnsetCount", "Accepted"), np.float64), **grids)
    row = {"summary": summary, "timing": source["Timing"], "stage_timings": trace.get("StageTimings") or [],
           "music_profile": bool(source.get("MusicProfile")), "has_key": bool(source.get("MusicalKey")),
           "attempts": trace.get("Attempts", []), "phase_attempts": trace.get("PhaseAttempts", []),
           "phase_path": trace.get("SectionPhasePath", [])}
    return arrays, row, counts


def prepare(archives, output, *, resume=False, compressed=False):
    output.mkdir(parents=True, exist_ok=True)
    with cache_lock(output), open_report(archives, require_details=True) as report:
        cache = FeatureCache(output, report.archives, resume, compressed)
        manifest = report.manifest
        domain = manifest.get("annotationDomain", "strict")
        if domain not in ("strict", "clip-tail"):
            raise ValueError(f"Unknown reference domain: {domain!r}.")
        retained = []
        trace_counts = Counter(audit_frames=0, energy_frames=0, spectral_frames=0)
        restored = []
        for summary in manifest["tracks"]:
            name = summary.get("details")
            if name is None:
                retained.append({"summary": summary})
                continue
            stem = detail_stem(name)
            checkpoint = cache.restore(stem, summary)
            if checkpoint is None:
                arrays, row, counts = numeric_record(report.detail(name), name, domain)
                cache.save(stem, arrays, row, counts)
            else:
                row, counts, directory = checkpoint
                restored.append((stem, directory))
            retained.append(row)
            trace_counts.update(counts)
            if len(retained) % 40 == 0:
                print(f"{len(retained)}/{len(manifest['tracks'])} checked", flush=True)
        index = {"manifest": {k: v for k, v in manifest.items() if k != "tracks"},
                 "tracks": retained, "trace_counts": trace_counts}
        cache.publish(index, restored)
        print("Validated:", len(report.declared), "reused:", len(restored), "trace frames:", dict(trace_counts), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--resume", action="store_true", help="Keep and verify per-track checkpoints.")
    parser.add_argument("--compressed", action="store_true", help="Use lossless per-track NPZ compression.")
    parser.add_argument("archives", nargs="+", type=Path)
    args = parser.parse_args()
    prepare(args.archives, args.output, resume=args.resume, compressed=args.compressed)
