import unittest

import numpy as np

from rwc_sequence.tempo_guide_study import local_guide, probe_ramp


class LocalTempoGuideTests(unittest.TestCase):
    def test_strong_ramp_remains_in_candidates(self):
        result = probe_ramp()
        global_result = result["global-guide"]
        local_result = result["local-guide"]
        self.assertNotEqual(global_result["reference_beats"], global_result["predicted_beats"])
        self.assertEqual(local_result["reference_beats"], local_result["predicted_beats"])
        self.assertLess(local_result["max_error_ms"], 10)

    def test_wide_guide_accepts_a_plausible_but_slow_grid(self):
        guide = 480 * np.arange(6) * 230
        self.assertIsNone(local_guide(guide, 1200))
        np.testing.assert_array_equal(local_guide(guide, 1200, wide=True), np.full(1200, 230))
