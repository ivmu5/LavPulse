"""Calibrate distinct track-level outcomes of the archived confirmed grid."""
import argparse
import json
from pathlib import Path

import numpy as np
from sklearn.isotonic import IsotonicRegression

OUTCOMES = ("tempo_within_4pct", "phase_20ms_given_four_matches", "cmlc_at_least_half")
PARTS = ("train","dev","test")


def measures(score, truth):
    p = np.clip(score, 1e-6, 1-1e-6)
    bins = np.minimum((score*5).astype(int),4)
    reliability = []
    for index in sorted(set(bins.tolist())):
        group = bins==index
        reliability.append({"n":int(group.sum()),"prediction":float(np.mean(score[group])),
                            "observed":float(np.mean(truth[group]))})
    return {
        "brier":float(np.mean((score-truth)**2)),
        "log_loss":float(np.mean(-truth*np.log(p)-(1-truth)*np.log(1-p))),
        "rate":float(np.mean(truth)),
        "reliability":reliability,
        "coverage_at_075":float(np.mean(score>=.75)),
        "observed_rate_at_075":(float(np.mean(truth[score>=.75])) if (score>=.75).any() else None),
    }


def quality(index, tracks):
    output = []
    for result in tracks:
        if result["method"]!="confirmed":
            continue
        record = index[result["id"]]
        score = record["scores"]["confirmed"]["at70ms"]
        phase = score["hits"]>=4 and score["meanAbsoluteErrorMs"] is not None and score["meanAbsoluteErrorMs"]<=20
        targets = (abs(record["bpm"]/record["referenceBpm"]-1)<=.04, phase, result["continuity"][0]>=.5)
        output.append([record["confidence"],*targets])
    return np.asarray(output,dtype=np.float64)


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("index",type=Path)
    p.add_argument("scores",type=Path)
    p.add_argument("output",type=Path)
    a=p.parse_args()
    index={item["summary"]["id"]:item["summary"] for item in json.loads(a.index.read_text())["tracks"]}
    data={part:quality(index,json.loads((a.scores/f"{part}_tracks.json").read_text())) for part in PARTS}
    fit=data["train"]
    out={}
    for i, name in enumerate(OUTCOMES,1):
        model = IsotonicRegression(out_of_bounds="clip").fit(fit[:,0],fit[:,i])
        out[name]={}
        for part in ("dev","test"):
            values=data[part]
            out[name][part]={"raw_as_probability_diagnostic":measures(values[:,0],values[:,i]),
                             "calibrated":measures(model.predict(values[:,0]),values[:,i])}
    a.output.write_text(json.dumps(out,indent=2,allow_nan=False)+"\n")


if __name__=="__main__":
    main()
