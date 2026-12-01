"""Evaluate the new candidates on fixed partitions and preserve archival comparability."""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import sys
from time import perf_counter

import numpy as np
import torch

from rwc_study.models import HOP, RATE, evidence
from rwc_study.cache import read_cache, track_arrays
from rwc_study.study import aggregate, f1, f1_counts, local_tempos, measure, paired
from .decoder import (
    acoustic_observations, decode_tempo, downbeat_path, generate, grid_guide, guarded_alignment,
    regularize_phase, tempo_families, tempo_likelihood,
)
from .events import infer
from .train_events import MODELS, rows

CONTROLS = ("confirmed", "predicted", "baseline", "joint", "hybrid")
PRIMARY = "joint"


def grids_for(signal, models, archived, total):
    elapsed = {}
    start = perf_counter()
    observations = {"broad": acoustic_observations(signal, "broad"),
                    "bass": acoustic_observations(signal, "bass")}
    elapsed["broadband_ms"] = (perf_counter()-start)*1000
    conditional = {}
    for name, model in models.items():
        start = perf_counter()
        probabilities = infer(model, signal)
        observations[name] = probabilities[:,0]
        conditional[name] = probabilities[:,1]
        elapsed[f"{name}_infer_ms"] = (perf_counter()-start)*1000

    start = perf_counter()
    n = len(signal)
    centers, score = tempo_likelihood(observations["broad"])
    broad_guide = decode_tempo(centers, score, n)
    variations = {"broad": generate(observations["broad"], broad_guide, total)}
    c, s = tempo_likelihood(observations["bass"])
    variations["bass"] = generate(observations["bass"], decode_tempo(c,s,n), total)
    elapsed["acoustic_generation_ms"] = (perf_counter()-start)*1000
    for name in models:
        start = perf_counter()
        x = observations[name]
        c, s = tempo_likelihood(x)
        variations[f"{name}-acoustic-tempo"] = generate(x,broad_guide,total)
        variants = (("own-drift", decode_tempo(c,s,n)),
                    ("own-jump", decode_tempo(c,s,n,mode="jumps")))
        for variant, period in variants:
            variations[f"{name}-{variant}"] = generate(x,period,total)
        for source in ("joint","hybrid"):
            period = grid_guide(archived[source], n)
            variations[f"{name}-{source}-tempo"] = (generate(x,period,total) if period is not None
                                                     else variations[f"{name}-own-drift"])
            if name == "tcn":
                path = variations[f"{name}-{source}-tempo"]
                for strength in (1, 4, 12):
                    variations[f"{name}-{source}-smooth-{strength}"] = (
                        regularize_phase(path,period,x,strength) if period is not None else path)
                variations[f"{name}-{source}-guarded"] = guarded_alignment(archived[source],path,x)
        for i, seed in enumerate(tempo_families(s), 1):
            period = decode_tempo(c,s,n,family=seed)
            variations[f"{name}-family-{i}"] = generate(x,period,total)
        elapsed[f"{name}_generation_ms"] = (perf_counter()-start)*1000
    return variations, conditional, elapsed, observations


def metrics(record, reference, downbeats, grid, estimated_downbeats):
    row = {"row":record, "reference":reference}
    centers = np.arange(4, record["duration"]-4, 4)
    ref_tempo = local_tempos(reference, centers)
    stats, errors = measure(row, grid, ref_tempo, centers)
    stats["at20ms"] = f1_counts(reference,grid,20)
    stats["downbeats70"] = (f1_counts(downbeats,estimated_downbeats,70)
                            if len(downbeats) and estimated_downbeats is not None else None)
    stats["id"] = record["id"]
    stats["reference_bpm"] = record["referenceBpm"]
    return stats, errors


def summary(report, split, data, models):
    rows_by_method, errors_by_method, durations = defaultdict(list), defaultdict(list), defaultdict(list)
    for i, rec in enumerate(report):
        with track_arrays(data, rec) as z:
            x = evidence(z["audit"],z["energy"])
            reference, downbeats = z["reference"], z["downbeats"]
            saved = {key[6:]:z[key] for key in z.files if key.startswith("grid__")}
        total = round(rec["duration"]*RATE)
        generated, conditional, elapsed, _ = grids_for(x,models,saved,total)
        for k, ms in elapsed.items():
            durations[k].append(ms)
        entrants = {name:saved[name] for name in CONTROLS}
        for name in generated:
            entrants[name] = generated[name]
        # All methods use identical denominators. An unsupported family is an empty grid.
        empty = np.empty(0, dtype=np.int64)
        for name in models:
            for k in (1,2,3):
                entrants.setdefault(f"{name}-family-{k}",empty)
        old_best = max(rec["scores"],key=lambda k:rec["scores"][k]["at70ms"]["f1"])
        new_best = max(generated,key=lambda k:f1(f1_counts(reference,generated[k],70)))
        old_score = rec["scores"][old_best]["at70ms"]["f1"]
        new_score = f1(f1_counts(reference,generated[new_best],70))
        entrants["archived-oracle"] = saved[old_best]
        entrants["generated-oracle"] = generated[new_best]
        entrants["expanded-oracle"] = entrants["generated-oracle"] if new_score>old_score else entrants["archived-oracle"]
        for name,grid in entrants.items():
            net = name.split("-",1)[0]
            conditional_model = conditional.get(net)
            predicted_down = None if conditional_model is None else downbeat_path(grid,conditional_model)[0]
            if predicted_down is not None: predicted_down = np.asarray(predicted_down,dtype=np.int64)
            stats, errors = metrics(rec,reference,downbeats,grid,predicted_down)
            if name in CONTROLS:
                archived = rec["scores"][name]["at70ms"]
                if stats["counts"][2]!=(archived["hits"],archived["referenceCount"],archived["predictedCount"]):
                    raise ValueError(f"Archive drift for {rec['id']} and {name}.")
            stats.update(method=name, group=split[rec["id"]][1], collection=rec["id"][4])
            rows_by_method[name].append(stats)
            errors_by_method[name].append(errors)
        if (i+1)%20==0 or i+1==len(report):
            print(f"{i+1}/{len(report)} evaluated",flush=True)

    result = {"algorithms":{}, "runtime":{name:np.quantile(values,[.5,.95,.99,1]).tolist() for name,values in durations.items()}}
    if sys.platform.startswith("linux"):
        import resource
        result["peak_process_rss_kib_linux"] = resource.getrusage(resource.RUSAGE_SELF).ru_maxrss
    for name, values in rows_by_method.items():
        score = aggregate(values,errors_by_method[name])
        score["at20ms_macro_f1"]=float(np.mean([f1(r["at20ms"]) for r in values]))
        c = [v["downbeats70"] for v in values if v["downbeats70"] is not None]
        score["at70ms_downbeat_macro_f1"] = float(np.mean([f1(item) for item in c])) if c else None
        score["downbeat_scored_tracks"]=len(c)
        score["by_collection"] = {group:aggregate([r for r in values if r["collection"]==group])
                                  for group in sorted({r["collection"] for r in values})}
        result["algorithms"][name]=score
        if name!=PRIMARY:
            score["gain_vs_joint_70"]=paired(rows_by_method[PRIMARY]+values,PRIMARY,name,70)
    return result, [row for values in rows_by_method.values() for row in values]


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("data",type=Path)
    p.add_argument("split",type=Path)
    p.add_argument("models",type=Path)
    p.add_argument("output",type=Path)
    p.add_argument("--part",choices=("train","dev","test"),required=True)
    p.add_argument("--development-freeze",type=Path)
    p.add_argument("--threads",type=int,default=2)
    args=p.parse_args()
    frozen = None
    if args.part=="test":
        if args.development_freeze is None:
            p.error("Historical regression requires a development freeze.")
        frozen=json.loads(args.development_freeze.read_text())
        if frozen["source_partition"]!="dev":
            p.error("A development-partition freeze is required.")
    torch.set_num_threads(args.threads)
    models={}
    for kind, builder in MODELS.items():
        state_path = args.models/f"{kind}.pt"
        if frozen and hashlib.sha256(state_path.read_bytes()).hexdigest() != frozen["model_sha256"][kind]:
            p.error(f"{kind} weights do not match the development freeze.")
        models[kind]=builder()
        models[kind].load_state_dict(torch.load(state_path,weights_only=True,map_location="cpu"))
    split=json.loads(args.split.read_text())
    index, arrays = read_cache(args.data)
    report=rows(index,split,args.part)
    args.output.mkdir(parents=True,exist_ok=True)
    result, detail = summary(report,split,arrays,models)
    result.update(partition=args.part,frames_per_second=100,known_regression=(args.part=="test"))
    if frozen:
        result["frozen_candidate"] = frozen["chosen"]
    (args.output/f"{args.part}_summary.json").write_text(json.dumps(result,indent=2,allow_nan=False)+"\n")
    (args.output/f"{args.part}_tracks.json").write_text(json.dumps(detail,indent=2,allow_nan=False)+"\n")
    for name, met in result["algorithms"].items():
        print(f"{name:22s} f70={met['scores'][70]['macro_f1']:.4f} f30={met['scores'][30]['macro_f1']:.4f}"
              f" cmlc={met['mean_continuity'][0]:.4f} loc={met['local_tempo_acc1']:.4f}",flush=True)


if __name__=="__main__":
    main()
