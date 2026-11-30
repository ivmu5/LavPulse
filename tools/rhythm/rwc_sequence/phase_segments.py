"""Translate groups of beats together and limit motion at segment boundaries."""

from dataclasses import dataclass

import numpy as np

from rwc_study.models import RATE
from .phase_states import support_at

SHIFT_UNIT = RATE // 200


@dataclass(frozen=True)
class SegmentSettings:
    seconds: int
    radius: int
    anchor: float = .025
    movement: float = .025
    acoustic_only: bool = False


def segment_offsets(beats, total_frames, event, broad, config):
    """Return predicted frames and one signed shift in 5 ms steps per beat."""
    beats = np.asarray(beats, dtype=np.int64)
    if len(beats) < 2:
        return beats.copy(), np.zeros(len(beats), np.int8)
    if (beats[0] < 0 or beats[-1] >= total_frames or np.any(np.diff(beats) <= 0)
            or len(event) == 0 or len(event) != len(broad)
            or not np.isfinite(event).all() or not np.isfinite(broad).all()):
        raise ValueError("Invalid beat, feature or PCM coordinates.")
    if (config.seconds < 0 or not 1 <= config.radius <= 24
            or not np.isfinite([config.anchor, config.movement]).all()
            or min(config.anchor, config.movement) < 0):
        raise ValueError("Invalid segment decoder settings.")

    slots = beats // (config.seconds * RATE) if config.seconds else np.zeros(len(beats), np.int64)
    cuts = np.r_[0, np.flatnonzero(np.diff(slots)) + 1, len(beats)]
    steps = np.arange(-config.radius, config.radius + 1)
    shifts = steps * SHIFT_UNIT
    targets = beats[:, None] + shifts
    signal = broad if config.acoustic_only else .88 * event + .12 * broad
    support = support_at(signal, targets)
    penalty = config.anchor * (steps / config.radius) ** 2
    aggregate = np.add.reduceat(support, cuts[:-1], axis=0)
    aggregate = (aggregate - np.diff(cuts)[:, None] * penalty) / np.mean(np.diff(cuts))
    admissible = (targets[cuts[:-1]] >= 0) & (targets[cuts[1:] - 1] < total_frames)
    aggregate[~admissible] = -np.inf

    # Columns are destination shifts. Adjacent shifts can differ by at most
    # 20 ms, or 18% of the guide interbeat interval when that is tighter.
    change = np.abs(shifts[:, None] - shifts)
    transition = config.movement * change / (4 * SHIFT_UNIT)
    previous = aggregate[0]
    parents = np.empty(aggregate.shape, np.int8)
    for i, cut in enumerate(cuts[1:-1], 1):
        limit = min(4 * SHIFT_UNIT, (18 * (beats[cut] - beats[cut - 1])) // 100)
        possible = previous[:, None] - transition
        possible[change > limit] = -np.inf
        parents[i] = np.argmax(possible, axis=0)
        previous = aggregate[i] + possible[parents[i], np.arange(len(steps))]
    selected = np.empty(len(cuts) - 1, np.int8)
    # Prefer the smallest displacement at equal final cost.
    ties = np.flatnonzero(previous == previous.max())
    selected[-1] = ties[np.argmin(np.abs(steps[ties]))]
    for i in range(len(selected) - 1, 0, -1):
        selected[i - 1] = parents[i, selected[i]]
    bins = np.repeat(steps[selected], np.diff(cuts)).astype(np.int8)
    return beats + bins.astype(np.int64) * SHIFT_UNIT, bins
