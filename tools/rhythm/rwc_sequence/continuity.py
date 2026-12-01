"""Absolute durations of metrical agreement between two beat sequences."""

import numpy as np

from rwc_study.models import RATE


def continuity_spans(reference, frames, tolerance=.070):
    """Measure consecutive one-to-one matches with compatible beat intervals."""
    i = j = 0
    predicted = (frames / RATE).tolist()
    reference = reference.tolist()
    pairs = []
    while i < len(reference) and j < len(predicted):
        delta = predicted[j] - reference[i]
        if delta < -tolerance:
            j += 1
        elif delta > tolerance:
            i += 1
        else:
            pairs.append((i, j))
            i += 1
            j += 1

    durations = [0.0] if pairs else []
    for (a, b), (i, j) in zip(pairs, pairs[1:]):
        dt = reference[i] - reference[a]
        if i == a + 1 and j == b + 1 and abs((predicted[j] - predicted[b]) / dt - 1) <= .175:
            durations[-1] += dt
        else:
            durations.append(0.0)

    # A beat displaced by half a local reference period can be a subdivision.
    # Count it only when the predicted interval also agrees with the tempo.
    half_phase_seconds = 0.0
    if len(predicted) > 1 and len(reference) > 1:
        time = np.asarray(predicted)
        grid = np.asarray(reference)
        slot = np.searchsorted(grid, time, side="right") - 1
        valid = (slot >= 0) & (slot < len(grid) - 1)
        slot = np.clip(slot, 0, len(grid) - 2)
        reference_period = grid[slot + 1] - grid[slot]
        phase = (time - grid[slot]) / reference_period
        predicted_period = np.r_[np.diff(time), 0.0]
        half_phase = valid & (phase >= .35) & (phase <= .65)
        half_phase &= abs(predicted_period / reference_period - 1) <= .175
        half_phase_seconds = float(predicted_period[half_phase].sum())

    return {
        "matched": len(pairs),
        "runs": len(durations),
        "coherent_seconds": sum(durations),
        "longest_seconds": max(durations, default=0.0),
        "scored_seconds": reference[-1] - reference[0] if reference else 0.0,
        "half_phase_seconds": half_phase_seconds,
    }
