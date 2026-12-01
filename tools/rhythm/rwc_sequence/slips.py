"""Reference-only rhythm diagnostics on the intervals between annotated beats."""

import numpy as np

from rwc_study.models import RATE

STATE_NAMES = ("correct", "phase_error", "offbeat", "half_tempo", "double_tempo",
               "third_tempo", "triple_tempo", "other_tempo", "missing")
TEMPO_LEVELS = np.array([1., .5, 2., 1 / 3, 3.])
LEVEL_STATES = np.array([0, 3, 4, 5, 6])


def nearest_offset(points, reference):
    right = np.searchsorted(points, reference)
    forward = points[np.clip(right, 0, len(points) - 1)] - reference
    backward = points[np.clip(right - 1, 0, len(points) - 1)] - reference
    return np.where(abs(backward) <= abs(forward), backward, forward)


def runs(states):
    ends = np.r_[0, np.flatnonzero(states[1:] != states[:-1]) + 1, len(states)]
    return zip(ends[:-1], ends[1:])


def measure_slips(reference, frames, phase_tol=.175, tempo_tol=.175, minimum_beats=3):
    beats = np.asarray(reference, np.float64)
    grid = np.asarray(frames, np.float64) / RATE
    if (beats.ndim != 1 or grid.ndim != 1 or len(beats) < 2 or not np.isfinite(beats).all()
            or not np.isfinite(grid).all() or np.any(np.diff(beats) <= 0) or np.any(np.diff(grid) <= 0)):
        raise ValueError("Rhythm diagnostics require ordered finite beats and reference intervals.")
    steps = np.diff(beats)
    states = np.full(len(steps), 8, dtype=np.int8)
    jumps = 0
    interval_change = 0.
    if len(grid) >= 2:
        mid = beats[:-1] + steps / 2
        left = np.searchsorted(grid, mid, side="right") - 1
        existing = (left >= 0) & (left < len(grid) - 1)
        periods = np.diff(grid)[np.clip(left, 0, len(grid) - 2)]
        ratio = steps / periods
        errors = abs(np.log(ratio[:, None] / TEMPO_LEVELS))
        nearest = np.argmin(errors, axis=1)
        supported = np.min(errors, axis=1) <= np.log1p(tempo_tol)
        states[existing] = np.where(supported, LEVEL_STATES[nearest], 7)[existing]
        same = states == 0
        offset = nearest_offset(grid, beats)
        phase = (offset[:-1] / steps + .5) % 1 - .5
        near = np.minimum(.070, phase_tol * steps)
        aligned = (abs(offset[:-1]) <= near) & (abs(offset[1:]) <= near)
        states[same & ~aligned] = np.where(abs(phase) >= .35, 2, 1)[same & ~aligned]
        comparable = same[1:] & same[:-1]
        phase_change = (np.diff(phase) + .5) % 1 - .5
        jumps = int(np.count_nonzero(comparable & (abs(phase_change) >= .25)))
        log_changes = abs(np.diff(np.log(ratio)))[existing[1:] & existing[:-1]]
        interval_change = float(np.quantile(log_changes, .95)) if len(log_changes) else 0.

    # Treat ordinary phase errors and half-period lock as one interruption.
    bad_phase = (states == 1) | (states == 2)
    episodes = []
    short_errors = 0
    longest_correct = max((beats[end] - beats[start] for start, end in runs(states) if states[start] == 0), default=0.)
    for start, end in runs(bad_phase):
        if not bad_phase[start]:
            continue
        if end - start < minimum_beats:
            short_errors += 1
            continue
        follows_correct = bool(start > 0 and states[start - 1] == 0)
        next_states = states[end:]
        recovery = np.flatnonzero((next_states[:-1] == 0) & (next_states[1:] == 0))
        episodes.append({"start_sec": float(beats[start]), "end_sec": float(beats[end]),
                         "length_sec": float(beats[end] - beats[start]), "from_correct": follows_correct,
                         "recovery_sec": float(beats[end + recovery[0]] - beats[start]) if len(recovery) else None})
    return {"domain_sec": float(beats[-1] - beats[0]), "seconds": {name: float(steps[states == i].sum())
            for i, name in enumerate(STATE_NAMES)}, "episodes": episodes, "short_phase_errors": short_errors,
            "phase_boundary_jumps": jumps, "log_interval_change_p95": interval_change,
            "longest_correct_seconds": float(longest_correct)}
