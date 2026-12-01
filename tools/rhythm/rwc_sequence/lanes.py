"""Bounded K-best phase paths and explicit tempo-family hypotheses."""

from dataclasses import dataclass

import numpy as np
from numba import njit

from rwc_study.models import HOP
from .decoder import grid_guide

PHASE_BINS = np.arange(20) / 20
OFFSETS = np.arange(-3, 4) * .045
MULTIPLIERS = (1., .5, 2., 1 / 3, 3.)


@dataclass(frozen=True)
class Lane:
    basis: str
    family: float
    phase: float
    rank: int
    frames: np.ndarray
    score: float


@njit(cache=True)
def best_paths(times, emissions, offsets, count, movement, maximum_step):
    """Keep the best `count` histories per state, ordered by exact additive score."""
    n, width = emissions.shape
    previous = np.full((width, count), -np.inf)
    previous[:, 0] = emissions[0]
    current = np.empty_like(previous)
    history = np.full((n, width, count), -1, np.int16)
    for i in range(1, n):
        current.fill(-np.inf)
        for right in range(width):
            if not np.isfinite(emissions[i, right]):
                continue
            for left in range(width):
                shift = abs(offsets[right] - offsets[left])
                if shift > maximum_step or times[i, right] <= times[i - 1, left]:
                    continue
                for rank in range(count):
                    score = previous[left, rank] + emissions[i, right] - movement * shift * shift
                    for j in range(count):
                        if score <= current[right, j]:
                            continue
                        for k in range(count - 1, j, -1):
                            current[right, k] = current[right, k - 1]
                            history[i, right, k] = history[i, right, k - 1]
                        current[right, j] = score
                        history[i, right, j] = left * count + rank
                        break
        previous, current = current, previous
    final = previous.ravel().copy()
    grids = np.empty((count, n), np.int64)
    scores = np.full(count, -np.inf)
    for k in range(count):
        winner = np.argmax(final)
        if not np.isfinite(final[winner]):
            break
        scores[k] = final[winner]
        final[winner] = -np.inf
        state = winner
        for i in range(n - 1, -1, -1):
            grids[k, i] = times[i, state // count]
            state = history[i, state // count, state % count]
    return grids, scores


def phase_seeds(drive, support, limit, separation=.20):
    ticks = np.arange(len(drive))
    count = max(0, int(np.floor(drive[-1])) - 1)
    if count < 4:
        return []
    centers = np.arange(1, count + 1)[:, None] + PHASE_BINS
    clock = np.interp(centers.ravel(), drive, ticks).reshape(centers.shape)
    candidate = np.interp(clock, ticks, support)
    # Equal weight per musical cycle. Take a small local average on the circle.
    values = candidate.mean(axis=0)
    values = .75 * values + .125 * (np.roll(values, 1) + np.roll(values, -1))
    chosen = []
    for i in np.argsort(-values, kind="stable"):
        phase = PHASE_BINS[i]
        if all(abs((phase - old + .5) % 1 - .5) >= separation - 1e-12 for old in chosen):
            chosen.append(phase)
        if len(chosen) == limit:
            break
    return chosen


def generate_lanes(guide, event, broad, total, *, seeds=3, ranks=2, factors=(1.,), basis="joint"):
    if (len(event) != len(broad) or len(event) < 30 or not np.isfinite(event).all() or not np.isfinite(broad).all()
            or np.ptp(event) <= 1e-8 or not 1 <= seeds <= 5 or not 1 <= ranks <= 4):
        return []
    period = grid_guide(guide, len(event))
    if period is None:
        return []
    tick = np.arange(len(event))
    support = .82 * event + .18 * broad
    standard_drive = np.r_[0., np.cumsum(1. / period[:-1], dtype=np.float64)]
    result = []
    for factor in factors:
        drive = standard_drive * factor
        for phase in phase_seeds(drive, support, seeds):
            indices = np.arange(0, int(np.ceil(drive[-1])) + 1, dtype=np.float64) + phase
            centers = indices[(indices >= 0.) & (indices <= drive[-1])]
            if len(centers) < 4:
                continue
            phased = centers[:, None] + OFFSETS
            times = np.interp(phased.ravel(), drive, tick).reshape(phased.shape)
            beats = np.rint(times * HOP).astype(np.int64)
            emission = np.interp(times, tick, support) - .035 * (OFFSETS / .135) ** 2
            valid = (phased >= 0) & (phased <= drive[-1]) & (beats < total)
            emission[~valid] = -np.inf
            paths, scores = best_paths(beats, emission, OFFSETS, ranks, 3.5, .140)
            for rank in np.flatnonzero(np.isfinite(scores)):
                result.append(Lane(basis, float(factor), float(phase), int(rank), paths[rank],
                                   float(scores[rank] / len(centers))))
    return result
