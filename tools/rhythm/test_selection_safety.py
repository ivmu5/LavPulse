import unittest

import numpy as np

from rwc_sequence.selection_safety import build_guard, distance, mix_coverage
from rwc_study.models import RATE


class SelectionSafetyTests(unittest.TestCase):
    def test_mix_requires_consecutive_predictions_after_alignment(self):
        beat = np.arange(12) * .5
        grid = RATE * (beat + .06)
        self.assertEqual(mix_coverage(beat, grid, 8), [0, 5, 5])
        extra = np.sort(np.r_[beat, 2.25])
        self.assertEqual(mix_coverage(beat, RATE * extra, 8), [0, 0, 5])
        self.assertEqual(mix_coverage(beat, np.empty(0), 8), [0, 0, 5])

    def test_mix_rejects_cumulative_drift(self):
        beat = np.arange(12) * .5
        self.assertEqual(mix_coverage(beat, RATE * np.arange(12) * .506, 8), [0, 0, 5])

    def test_domain_distance_handles_constant_and_correlated_features(self):
        x = np.arange(10.)
        guard = build_guard(np.column_stack([x, x, np.ones(len(x))]))
        self.assertGreater(distance(np.array([30., 0, 1]), guard), guard["quantiles"][.99])
        self.assertEqual(distance(np.array([2.]), build_guard(np.ones((3, 1)))), 0.)
        with self.assertRaises(ValueError):
            build_guard(np.array([[np.inf], [1.]]))
