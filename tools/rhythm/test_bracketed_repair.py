import unittest

import numpy as np

from rwc_sequence.repair import bracketed, veto


class BracketedRepairTests(unittest.TestCase):
    def test_strong_consensus_blocks_half_phase_replacement(self):
        beat = np.arange(60) * 24000 + 4800
        paths = {"joint": beat, "hybrid": beat + 480, "baseline": beat + 960, "smooth-tcn": beat + 12000}
        self.assertEqual(veto(paths, .82, .18), "joint")
        paths["smooth-tcn"] = beat + 960
        self.assertIsNone(veto(paths, .82, .18))

    def test_splice_keeps_protected_beats_and_anchors(self):
        truth = np.arange(1, 49) * 24000
        incumbent = truth.copy()
        incumbent[15:22] += 3840
        energy = np.zeros(2500, dtype=np.float64)
        energy[truth // 480 + 3] = 1.
        recovered, spans = bracketed(incumbent, truth, (truth, truth), energy)
        self.assertEqual(len(spans), 1)
        np.testing.assert_array_equal(recovered, truth)

    def test_repair_rejects_metric_shift_inside_bracket(self):
        original = np.arange(1, 40) * 24000
        steps = original.copy()
        steps[12:22] += 4800
        double = np.arange(2, 80) * 12000
        recovered, spans = bracketed(steps, double, (original, original), np.ones(2200))
        np.testing.assert_array_equal(recovered, steps)
        self.assertEqual(spans, [])
