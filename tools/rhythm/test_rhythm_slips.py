import unittest

import numpy as np

from rwc_sequence.slips import measure_slips


class SlipMetricsTests(unittest.TestCase):
    def setUp(self):
        self.reference = np.arange(25) * .5

    def score(self, seconds):
        return measure_slips(self.reference, np.rint(seconds * 48000).astype(np.int64))

    def test_exact_half_double_and_missing(self):
        cases = ((self.reference, "correct"), (self.reference[::2], "half_tempo"),
                 (np.arange(49) * .25, "double_tempo"), (self.reference[::3], "third_tempo"),
                 (np.arange(73) / 6, "triple_tempo"), (np.empty(0), "missing"))
        for beats, state in cases:
            with self.subTest(state=state):
                result = self.score(beats)
                self.assertAlmostEqual(result["seconds"][state], 12.)
                self.assertAlmostEqual(sum(result["seconds"].values()), 12.)

    def test_sustained_half_phase_is_measured_in_seconds(self):
        grid = self.reference.copy()
        grid[5:15] += .25
        score = self.score(grid)
        self.assertGreater(score["seconds"]["offbeat"], 4.)
        self.assertEqual(len([run for run in score["episodes"] if run["length_sec"] >= 3.]), 1)
        self.assertGreater(score["longest_correct_seconds"], 3.)
        self.assertEqual(score["seconds"]["missing"], 0.)

    def test_silent_prediction_does_not_remove_reference_domain(self):
        result = self.score(self.reference[2:12])
        self.assertEqual(result["domain_sec"], 12.)
        self.assertEqual(result["seconds"]["missing"], 7.5)

    def test_very_short_and_unordered_inputs(self):
        self.assertEqual(measure_slips([0, .5], [0, 24000])["seconds"]["correct"], .5)
        with self.assertRaises(ValueError):
            measure_slips([0, .5, .5], [0, 24000])
        with self.assertRaises(ValueError):
            measure_slips([0, .5], [24000, 0])
