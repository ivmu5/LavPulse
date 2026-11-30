"""Validate split RWC reports, then cache numeric traces locally for repeated experiments."""
from __future__ import annotations
import argparse
from collections import Counter
import json
from pathlib import Path, PurePosixPath
from zipfile import ZipFile

import numpy as np

from .cache import FeatureCache, SCHEMA, cache_lock, write_json


def matrix(records, keys, dtype=np.float32):
    return np.fromiter((r[key] for r in records for key in keys), dtype=dtype,
                       count=len(records)*len(keys)).reshape(len(records), len(keys))


def prepare(archives, output, *, resume=False, compressed=False):
    output.mkdir(parents=True, exist_ok=True)
    with cache_lock(output):
        prepare_locked(archives, output, resume, compressed)


def prepare_locked(archives, output, resume, compressed):
    manifest = None
    details = {}
    for archive in archives:
        with ZipFile(archive) as z:
            for entry in z.infolist():
                if entry.is_dir():
                    continue
                basename = PurePosixPath(entry.filename).name
                if basename == "manifest.json":
                    if manifest is not None:
                        raise ValueError("More than one run manifest.")
                    manifest = json.loads(z.read(entry))
                elif basename.endswith(".json") and basename[:-5].isdigit():
                    if basename in details:
                        raise ValueError(f"Duplicate file {basename}")
                    details[basename] = (archive, entry.filename)
    if manifest is None:
        raise ValueError("Expected an RWC run manifest.")
    declared = {row["details"]: row for row in manifest["tracks"]}
    if len(declared) != len(manifest["tracks"]) or set(details) != set(declared):
        raise ValueError("The detailed records do not match the run manifest.")
    cache = FeatureCache(output, archives, resume, compressed)
    retained = []
    trace_counts = Counter()
    reused = 0
    for archive in archives:
        with ZipFile(archive) as z:
            for name, (path, entry) in sorted(details.items()):
                if path != archive:
                    continue
                expected=declared[name]
                stem=name[:-5]
                checkpoint=cache.restore(stem, expected)
                if checkpoint is not None:
                    row, counts=checkpoint
                    retained.append(row)
                    trace_counts.update(counts)
                    reused += 1
                    continue
                source=json.loads(z.read(entry))
                summary=source["summary"]
                if summary != expected:
                    raise ValueError(f"Manifest mismatch {name}")
                rhythm=source.get("Rhythm") or {}
                trace=source.get("trace") or {}
                reference=np.array(source["reference"], dtype=np.float64)
                if summary["annotationStatus"] == "ok" and (not len(reference) or np.any(np.diff(reference)<=0)):
                    raise ValueError(f"Non-increasing reference {name}")
                grids={}
                for variant, beats in source["candidates"].items():
                    frames=np.asarray(beats, dtype=np.int64)
                    if len(frames) and (np.any(np.diff(frames)<=0) or frames[0]<0 or frames[-1]>=round(summary["duration"]*48000)):
                        raise ValueError(f"Invalid {variant} frame clock at {name}")
                    grids["grid__"+variant]=frames
                audit = trace.get("auditFlux") or []
                energy = trace.get("energy") or []
                flux = trace.get("spectral") or []
                if any(r["Frame"] != j * 480 for j,r in enumerate(audit)):
                    raise ValueError(f"Audit clock differs from 480 frames at {name}")
                if any(r["Frame"] != 1024 + j * 960 for j,r in enumerate(flux)):
                    raise ValueError(f"Spectral clock differs at {name}")
                if energy and len(energy) != (round(summary["duration"]*48000)+479)//480:
                    raise ValueError(f"Invalid energy clock at {name}")
                counts={"audit_frames":len(audit),"energy_frames":len(energy),"spectral_frames":len(flux)}
                arrays=dict(
                         reference=reference, downbeats=np.asarray(source["downbeats"], dtype=np.float64),
                         audit=matrix(audit,("Sub","Bass","LowMid","Mid","High")),
                         energy=matrix(energy,("Low","Mid","High")),
                         spectral=matrix(flux,("Sub","Bass","LowMid","Mid","High")),
                         onsets=matrix(rhythm.get("OnsetDiagnostics",[]),("Frame","Strength","Accent"),np.float64),
                         sections=matrix(rhythm.get("Sections",[]),("StartFrame","EndFrame","Bpm","Confidence","OnsetCount","MatchedBeats"),np.float64),
                         beat_estimates=matrix(rhythm.get("BeatEstimates",[]),("Frame","Confidence","CorrectionFrames","MatchedOnset","EnergyBreak","Confirmed"),np.float64),
                         windows=matrix(rhythm.get("Windows",[]),("StartFrame","EndFrame","Bpm","Confidence","OnsetCount","Accepted"),np.float64),
                         **grids)
                row={"summary":summary,"timing":source["Timing"],"stage_timings":trace.get("StageTimings") or [],
                                 "music_profile":bool(source.get("MusicProfile")), "has_key":bool(source.get("MusicalKey")),
                                 "attempts":trace.get("Attempts",[]),
                                 "phase_attempts":trace.get("PhaseAttempts",[]),
                                 "phase_path":trace.get("SectionPhasePath",[])}
                cache.save(stem, arrays, row, counts)
                retained.append(row)
                trace_counts.update(counts)
                if len(retained)%40==0:
                    print(f"{len(retained)}/{len(details)} checked",flush=True)
    index={"manifest":{k:v for k,v in manifest.items() if k!="tracks"},
           "tracks":retained,"trace_counts":trace_counts}
    if cache.fingerprint is not None:
        index["feature_cache"]={"schema":SCHEMA,"fingerprint":cache.fingerprint}
    write_json(output/"index.json",index)
    print("Validated:",len(details), "reused:",reused, "trace frames:",dict(trace_counts), flush=True)

if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output",type=Path,required=True)
    parser.add_argument("--resume",action="store_true",help="Keep and verify per-track checkpoints.")
    parser.add_argument("--compressed",action="store_true",help="Use lossless per-track NPZ compression.")
    parser.add_argument("archives",nargs="+",type=Path)
    args=parser.parse_args()
    prepare(args.archives,args.output,resume=args.resume,compressed=args.compressed)
