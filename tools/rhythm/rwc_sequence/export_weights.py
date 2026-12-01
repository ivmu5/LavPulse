"""Export locally trained TCN weights to the dependency-free C# diagnostic runner."""
import argparse
import json
from pathlib import Path

import torch


def export(path):
    state = torch.load(path, weights_only=True, map_location="cpu")

    def layer(name):
        return {"Kernel": state[name+".weight"].reshape(-1).tolist(),
                "Bias": state[name+".bias"].reshape(-1).tolist()}

    return {"Version":1, "Projection":layer("network.0"), "Blocks":[
        {"Temporal":layer(f"network.{i}.temporal"),"Mix":layer(f"network.{i}.mix")}
        for i in range(2,8)], "Readout":layer("network.8")}


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("trained_state",type=Path)
    p.add_argument("local_output",type=Path)
    args=p.parse_args()
    with args.local_output.open("x",encoding="utf-8") as output:
        json.dump(export(args.trained_state),output,separators=(",",":"),allow_nan=False)


if __name__=="__main__":
    main()
