"""Stress tempo changes and missing attacks with known synthetic beat times."""
import argparse
import json
from pathlib import Path

import numpy as np

from rwc_study.study import f1, f1_counts
from .decoder import decode_tempo, generate, tempo_likelihood

CASES = ("constant", "drift", "jump", "gap", "offbeat", "subdivision")
TEMPI = (60, 84, 112, 148, 188, 248)


def observation_case(tempo, case):
    n = 6800
    t = np.arange(n)
    bpm = np.full(n, float(tempo))
    if case=="drift":
        bpm *= 1+.27*np.sin(t/n*1.5*np.pi)
    if case=="jump":
        bpm[n//2:] *= 1.20
    phase = np.cumsum(bpm / 6000)
    distance = abs(np.mod(phase,1) - .5)
    pulse = np.exp(-.5 * (distance / .029)**2)
    if case=="subdivision":
        pulse += .87*np.exp(-.5*(np.abs(np.mod(phase+.5,1)-.5)/.028)**2)
    if case=="offbeat":
        weak = np.mod(np.floor(phase),4)==2
        pulse *= np.where(weak,.40,1)
        pulse += np.where(weak,.81,0)*np.exp(-.5*(np.abs(np.mod(phase+.5,1)-.5)/.025)**2)
    if case=="gap":
        pulse[n//3:n//2] *= 0
    rng = np.random.default_rng(1507+tempo+CASES.index(case))
    pulse += .023*rng.random(n)
    grid_s = np.interp(np.arange(.5,phase[-1],1),phase,t)/100
    return pulse,bpm,grid_s


def run():
    rows = []
    for bpm in TEMPI:
        for case in CASES:
            pulse, reference_bpm, reference = observation_case(bpm,case)
            c, s = tempo_likelihood(pulse)
            inferred = decode_tempo(c,s,len(pulse))
            for method, period in (("inferred",inferred),("ideal-contour",6000/reference_bpm)):
                grid = generate(pulse,period,len(pulse)*480)
                measured_bpm = 6000 / period
                row = {"case":case,"bpm":bpm,"method":method,
                       "f1_30":f1(f1_counts(reference,grid,30)),
                       "f1_70":f1(f1_counts(reference,grid,70)),
                       "tempo_frame_acc4":float(np.mean(abs(measured_bpm/reference_bpm-1)<=.04)),
                       "median_relative_tempo_error":float(np.median(abs(measured_bpm/reference_bpm-1)))}
                if case=="jump":
                    right = np.flatnonzero(abs(measured_bpm[len(pulse)//2:]/reference_bpm[-1]-1) <= .04)
                    row["recovery_seconds"] = int(right[0])/100 if len(right) else None
                rows.append(row)
    return rows


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output",type=Path)
    args=parser.parse_args()
    args.output.write_text(json.dumps(run(),indent=2,allow_nan=False)+"\n")
