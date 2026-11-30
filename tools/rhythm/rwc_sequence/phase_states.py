"""Beat-index preserving phase decoding on a supplied tempo trajectory."""

from dataclasses import dataclass

import numpy as np
from numba import njit

from rwc_study.models import HOP

PHASE_STEP = .04
MAX_SHIFT = 12


@dataclass(frozen=True)
class PhaseSettings:
    radius: int
    dwell: int
    anchor: float
    contrast: float
    movement: float = .50
    switch: float = .045


def phase_times(beats, total_frames, offsets):
    """Interpolate the adjacent beat interval on each side of an anchor."""
    intervals = np.diff(beats)
    before = np.r_[intervals[0], intervals]
    after = np.r_[intervals, intervals[-1]]
    periods = np.where(offsets < 0, before[:, None], after[:, None])
    times = np.rint(beats[:, None] + periods * offsets).astype(np.int64)
    return times, (times >= 0) & (times < total_frames)


def support_at(signal, frames):
    return np.interp(frames / HOP, np.arange(len(signal)), signal)


@njit(cache=True)
def decode_states(times, emitted, base, lanes, dwell, movement, switch):
    """Max-score path with bounded physical interval change and lane dwell."""
    count, width = times.shape
    previous = np.full((width, dwell), -np.inf)
    current = np.empty_like(previous)
    trace = np.full((count, width, dwell), -1, np.int16)
    previous[:, 0] = emitted[0]
    for i in range(1, count):
        desired = base[i] - base[i - 1]
        current.fill(-np.inf)
        for k in range(width):
            if not np.isfinite(emitted[i, k]):
                continue
            for left in range(max(0, k - 4), min(width, k + 5)):
                gap = times[i, k] - times[i - 1, left]
                if gap <= 0 or abs(gap - desired) * 100 > 18 * desired:
                    continue
                changes_lane = lanes[k] != lanes[left]
                cost = movement * abs(k - left) * PHASE_STEP
                if changes_lane:
                    cost += switch
                for age in range(dwell):
                    if changes_lane and age != dwell - 1:
                        continue
                    new_age = 0 if changes_lane else min(age + 1, dwell - 1)
                    value = previous[left, age] + emitted[i, k] - cost
                    if value > current[k, new_age]:
                        current[k, new_age] = value
                        trace[i, k, new_age] = left * dwell + age
        previous, current = current, previous

    k = np.argmax(previous[:, dwell - 1])
    age = dwell - 1
    grid = np.empty(count, np.int64)
    bins = np.empty(count, np.int8)
    for i in range(count - 1, -1, -1):
        grid[i] = times[i, k]
        bins[i] = k
        if i:
            packed = trace[i, k, age]
            k, age = packed // dwell, packed % dwell
    return grid, bins


def refine_phase(beats, total_frames, event, broad, config):
    """Return one timestamp per input beat, plus the signed phase state bins."""
    beats = np.asarray(beats, dtype=np.int64)
    if len(beats) < 2:
        return beats.copy(), np.zeros(len(beats), np.int8)
    if (beats[0] < 0 or beats[-1] >= total_frames or np.any(np.diff(beats) <= 0)
            or len(event) == 0 or len(event) != len(broad)
            or not np.isfinite(event).all() or not np.isfinite(broad).all()):
        raise ValueError("Invalid beat, feature or PCM coordinates.")
    if (not 1 <= config.radius <= MAX_SHIFT or not 1 <= config.dwell <= 32
            or not np.isfinite([config.anchor, config.contrast, config.movement, config.switch]).all()
            or min(config.anchor, config.contrast, config.movement, config.switch) < 0):
        raise ValueError("Invalid phase decoder settings.")
    offsets = PHASE_STEP * np.arange(-config.radius, config.radius + 1)
    times, valid = phase_times(beats, total_frames, offsets)
    primary = .88 * support_at(event, times) + .12 * support_at(broad, times)
    off_offsets = np.where(offsets > 0, offsets - .5, offsets + .5)
    off, _ = phase_times(beats, total_frames, off_offsets)
    emitted = primary - config.contrast * support_at(event, off)
    emitted -= config.anchor * (offsets / .48) ** 2
    emitted[~valid] = -np.inf
    lanes = np.where(offsets < -.20, -1, np.where(offsets > .20, 1, 0))
    grid, bins = decode_states(times, emitted, beats, lanes, min(config.dwell, len(beats)),
                               config.movement, config.switch)
    return grid, bins - config.radius
