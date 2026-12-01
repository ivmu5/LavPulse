"""Annotation-free measurements for gating a beat-path proposal."""

import numpy as np
from scipy.ndimage import median_filter

from rwc_study.models import HOP, RATE, nearest, phase_match

FEATURES = ("has_grid", "span", "log_period", "gap_fraction", "interval_instability", "unstable_span",
            "phase_contrast_mean", "phase_contrast_p20", "phase_contrast_min_band", "band_agreement",
            "phase_contrast_deviation", "held_energy_contrast", "attack_support", "attack_contrast", "acoustic_repeat",
            "agree_joint", "agree_hybrid", "agree_baseline", "predict_count")


def features(grid, controls, signal, energy, total):
    span = (grid[-1] - grid[0]) / total if len(grid) >= 2 else 0.
    if len(grid) < 5:
        return np.r_[0., span, np.zeros(len(FEATURES) - 2)]
    intervals = np.diff(grid).astype(np.float64)
    median = np.median(intervals)
    local = median_filter(intervals, 9, mode="nearest")
    variation = abs(np.log(intervals / local))
    beats = grid[:-1] / HOP
    steps = intervals / HOP
    positions = np.arange(len(signal))
    spectral = np.asarray(signal[:, :5])
    base = np.stack([np.interp(beats, positions, band) for band in spectral.T], axis=1)
    opposite = np.stack([np.interp(beats + .5 * steps, positions, band) for band in spectral.T], axis=1)
    contrast = base - opposite
    bands = np.mean(contrast, axis=0)
    mean_contrast = np.mean(contrast, axis=1)
    # Offset raw low-band energy partly into the strike. The TCN consumes only
    # positive envelope rises, so this is complementary shape information.
    low = np.log1p(energy[:, 0] / max(1e-8, np.mean(energy[:, 0])))
    held_energy = np.interp(beats + 3, positions, low) - np.interp(beats + .5 * steps + 3, positions, low)
    neighborhood = np.column_stack([np.interp(beats + offset, positions, spectral.mean(axis=1)) for offset in (-3, 0, 3)])
    attack = neighborhood.max(axis=1)
    between = np.column_stack([np.interp(beats + .5 * steps + offset, positions, spectral.mean(axis=1))
                               for offset in (-3, 0, 3)]).max(axis=1)
    clock = np.arange(0, len(signal), 4, dtype=np.float64)
    period = median / HOP
    a = np.interp(clock, positions, spectral.mean(axis=1))
    b = np.interp(clock + period, positions, spectral.mean(axis=1))
    a, b = a - a.mean(), b - b.mean()
    repeated = np.dot(a, b) / max(1e-6, np.linalg.norm(a) * np.linalg.norm(b))
    agree = [phase_match(grid, controls[name]) for name in ("joint", "hybrid", "baseline")]
    return np.r_[1., span, np.log(median / (RATE / 2)), np.mean(intervals > 1.5 * local),
                 np.mean(variation > .175), np.quantile(variation, .9), mean_contrast.mean(),
                 np.quantile(mean_contrast, .2), bands.min(), np.mean(bands > 0), mean_contrast.std(),
                 held_energy.mean(), attack.mean(), (attack - between).mean(), repeated,
                 agree, len(grid) * median / total]


def near_agreement(left, right, tolerance_ms=70):
    if len(left) == 0 or len(right) == 0:
        return 0.
    limit = RATE * tolerance_ms / 1000
    return float((np.count_nonzero(nearest(left, right)[0] <= limit) +
                  np.count_nonzero(nearest(right, left)[0] <= limit)) / (len(left) + len(right)))
