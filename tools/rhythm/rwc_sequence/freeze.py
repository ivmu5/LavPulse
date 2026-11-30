"""Choose an experiment on development quality, before external or regression scoring."""
import argparse
import hashlib
import json
from pathlib import Path


def compare(algorithms):
    baseline = algorithms["joint"]
    candidates = []
    for name, result in algorithms.items():
        if name in ("confirmed", "predicted", "joint", "baseline", "hybrid") or name.endswith("-oracle"):
            continue
        by_collection = min(group["scores"]["70"]["macro_f1"] -
                            baseline["by_collection"][k]["scores"]["70"]["macro_f1"]
                            for k, group in result["by_collection"].items())
        numerics = {
            "name":name,
            "f1_70":result["scores"]["70"]["macro_f1"],
            "f1_delta":result["scores"]["70"]["macro_f1"]-baseline["scores"]["70"]["macro_f1"],
            "cmlc_delta":result["mean_continuity"][0]-baseline["mean_continuity"][0],
            "local_bpm_delta":result["local_tempo_acc1"]-baseline["local_tempo_acc1"],
            "worst_collection_delta":by_collection,
        }
        numerics["passes_development_gate"] = (numerics["f1_delta"]>=.01 and numerics["cmlc_delta"]>=-.015
            and numerics["local_bpm_delta"]>=-.02 and by_collection>=-.05)
        candidates.append(numerics)
    passed = [c for c in candidates if c["passes_development_gate"]]
    return (max(passed,key=lambda c:c["f1_70"])["name"] if passed else "joint"), candidates


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("development",type=Path)
    p.add_argument("models",type=Path)
    p.add_argument("output",type=Path)
    a=p.parse_args()
    data=json.loads(a.development.read_text())
    if data["partition"]!="dev":
        raise ValueError("Use the development partition for a freeze.")
    chosen, choices=compare(data["algorithms"])
    digests={kind:hashlib.sha256((a.models/f"{kind}.pt").read_bytes()).hexdigest() for kind in ("linear","tcn")}
    a.output.write_text(json.dumps({"source_partition":"dev","baseline":"joint","chosen":chosen,
                                    "model_sha256":digests,"options":choices},indent=2,allow_nan=False)+"\n")
    print(chosen)


if __name__=="__main__":
    main()
