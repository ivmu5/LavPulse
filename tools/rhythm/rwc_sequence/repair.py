"""Conservative arbitration and bracketed local correction with fixed endpoints."""

from itertools import combinations

import numpy as np

from rwc_study.models import HOP, RATE, nearest
from .gate import near_agreement
from .slips import runs


def veto(grids, threshold, max_drop):
    agree, a, b = max((near_agreement(grids[a], grids[b]), a, b)
                      for a, b in combinations(("joint", "hybrid", "baseline"), 2))
    if agree < threshold:
        return None
    alternative = grids["smooth-tcn"]
    if max(near_agreement(grids[a], alternative), near_agreement(grids[b], alternative)) >= agree - max_drop:
        return None
    # Prefer Joint if it belongs to the supported pair. Make the tie stable
    # when the consensus consists of Hybrid and Baseline.
    return "joint" if "joint" in (a, b) else "baseline"


def phase_support(frames, energy):
    tick = np.arange(len(energy))
    observed = frames[:-1] / HOP
    half = observed + .5 * np.diff(frames) / HOP
    first = np.interp(observed + 3, tick, energy)
    opposite = np.interp(half + 3, tick, energy)
    return float(np.mean(first - opposite))


def bracketed(base, alternative, companions, energy, *, span=64, min_gain=.02):
    if len(base) < 10 or len(alternative) < 6 or not len(energy):
        return base.copy(), []
    # Only protect long runs where two other decoders corroborate the beat
    # sequence, including the number of interbeat intervals.
    gaps = np.diff(base)
    scale = np.r_[gaps[0], np.minimum(gaps[1:], gaps[:-1]), gaps[-1]]
    tolerance = np.minimum(.120 * scale, RATE * .060)
    agreement = np.ones(len(base), dtype=bool)
    for guide in companions:
        if not len(guide):
            return base.copy(), []
        difference, indexes = nearest(guide, base)
        comparable = np.r_[np.diff(indexes) == 1, True]
        agreement &= (difference <= tolerance) & comparable
    locked = np.zeros(len(base), dtype=bool)
    for start, end in runs(agreement):
        if agreement[start] and end - start >= 6:
            locked[start:end] = True

    _, alignments = nearest(alternative, base)
    normalized = np.log1p(energy / max(1e-8, float(np.mean(energy))))
    rebuilt = base.copy()
    accepted = []
    for start, end in runs(locked):
        if locked[start] or start == 0 or end == len(base) or not 4 <= end - start <= span:
            continue
        first, last = start - 1, end
        ai, aj = alignments[first], alignments[last]
        if aj - ai != last - first:
            continue
        if max(abs(alternative[ai] - base[first]), abs(alternative[aj] - base[last])) > min(tolerance[first], tolerance[last]):
            continue
        original = base[first:last + 1]
        proposal = np.r_[base[first], alternative[ai + 1:aj], base[last]]
        intervals = np.diff(proposal)
        if np.any(intervals <= 0) or np.any(abs(intervals / np.diff(original) - 1) > .24):
            continue
        if phase_support(proposal, normalized) < phase_support(original, normalized) + min_gain:
            continue
        rebuilt[start:end] = proposal[1:-1]
        accepted.append((int(base[first]), int(base[last])))
    return rebuilt, accepted
