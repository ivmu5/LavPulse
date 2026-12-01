import unittest

import numpy as np

from rwc_sequence.bars import BAR_LENGTHS, bar_boundaries, decode_bars


class BarBoundaryTests(unittest.TestCase):
    def test_strong_bar_scores_in_different_lengths(self):
        for size in (2, 3, 4, 5, 6, 7):
            with self.subTest(size=size):
                target = np.arange(1, 86, size)
                preference = np.full(86, -2.)
                preference[target] = 4.
                beats, meter = bar_boundaries(preference, BAR_LENGTHS, 2, 2., np.zeros(6))
                np.testing.assert_array_equal(beats, target)
                np.testing.assert_array_equal(meter[:-1], np.full(len(meter) - 1, size))

    def test_bar_stays_a_whole_interval_during_meter_change(self):
        first = np.arange(0, 24, 4)
        second = np.arange(24, 60, 3)
        taps = np.r_[first, second]
        preference = np.full(60, -3.)
        preference[taps] = 5.
        found, states = bar_boundaries(preference, BAR_LENGTHS, 2, 2., np.zeros(6))
        np.testing.assert_array_equal(found, taps)
        np.testing.assert_array_equal(states[:-1], np.diff(found))
        self.assertEqual(np.count_nonzero(np.diff(states[:-1])), 1)

    def test_no_bar_output_with_flat_evidence(self):
        grid = np.arange(20) * 24000
        values = np.full(1000, .4)
        bars, _ = decode_bars(grid, values, np.zeros((1000, 8)), contrast=.35)
        self.assertEqual(len(bars), 0)
