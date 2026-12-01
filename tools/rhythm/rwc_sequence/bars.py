"""Bar-boundary graph with minimum dwell in the current beat-count state."""

import numpy as np
from numba import njit
from scipy.ndimage import uniform_filter1d

from rwc_study.models import HOP

BAR_LENGTHS = np.array([2, 3, 4, 5, 6, 7], dtype=np.int64)


@njit(cache=True)
def bar_boundaries(logits, lengths, dwell, change_cost, prior):
    n = len(logits)
    width = len(lengths)
    costs = np.full((n, width, dwell), -np.inf)
    previous = np.full((n, width, dwell), -1, np.int32)
    for k in range(width):
        for i in range(min(n, lengths[k])):
            costs[i, k, 0] = logits[i] - prior[k] * i
    best = -np.inf
    final = -1
    for i in range(n):
        for k in range(width):
            size = lengths[k]
            for age in range(dwell):
                value = costs[i, k, age]
                if not np.isfinite(value):
                    continue
                packed = (i * width + k) * dwell + age
                if i + size >= n:
                    ending = value - prior[k] * (n - 1 - i)
                    if ending > best:
                        best = ending
                        final = packed
                    continue
                j = i + size
                for right in range(width):
                    if k == right:
                        next_age = min(age + 1, dwell - 1)
                        candidate = value + logits[j] - prior[k] * size
                    else:
                        if age < dwell - 1:
                            continue
                        next_age = 0
                        candidate = value + logits[j] - prior[k] * size - change_cost
                    if candidate > costs[j, right, next_age]:
                        costs[j, right, next_age] = candidate
                        previous[j, right, next_age] = packed

    frames, meters = [], []
    while final >= 0:
        age = final % dwell
        k = final // dwell % width
        i = final // dwell // width
        frames.append(i)
        meters.append(lengths[k])
        final = previous[i, k, age]
    return np.array(frames[::-1], dtype=np.int64), np.array(meters[::-1], dtype=np.int64)


def observations(grid, conditional, signal, contrast):
    tick = np.arange(len(conditional))
    previous = np.r_[grid[0], grid[:-1]] / HOP
    center = grid / HOP
    prob = np.interp(center, tick, conditional).clip(1e-4, 1 - 1e-4)
    posterior = np.log(prob) - np.log1p(-prob)
    # Subtract the local conditional-head average. Compare sustained acoustic
    # accents in a neighborhood of each beat if that input is available.
    relative = posterior - uniform_filter1d(posterior, 9, mode="nearest")
    low = .45 * signal[:, 0] + .35 * signal[:, 1] + .20 * signal[:, 5]
    accents = np.maximum.reduce([np.interp(center + phase, tick, low) for phase in (-2, 0, 2)])
    weak = np.interp((previous + center) / 2, tick, low)
    difference = accents - weak
    change = np.clip(difference.std(), .06, 1.)
    relative += contrast * (difference - uniform_filter1d(difference, 9, mode="nearest")) / change
    return relative - .22


def decode_bars(grid, conditional, signal, *, contrast, dwell=2, sizes=BAR_LENGTHS):
    if len(grid) < 4:
        return np.empty(0, np.int64), np.empty(0, np.int64)
    local = observations(grid, conditional, signal, contrast)
    if np.ptp(local) <= 1e-8:
        return np.empty(0, np.int64), np.empty(0, np.int64)
    prior = np.where(sizes == 4, .0, .04)
    indices, bars = bar_boundaries(local, sizes, dwell, 1.45, prior)
    return grid[indices], bars
