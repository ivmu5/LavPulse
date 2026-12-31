import unittest

import numpy as np
from hypothesis_margin_audit import score_windows, describe_margins


class HypothesisMarginTests(unittest.TestCase):
    def test_margin_and_family_exclusion(self):
        ref = np.array([10000, 30000, 50000, 70000])
        preferred = dict(score=.8, preferred=True, family_only=False, frames=ref+6000)
        alternative = dict(score=.77, preferred=False, family_only=False, frames=ref)
        family = dict(score=.99, preferred=False, family_only=True, frames=ref)
        rows = score_windows([((0, 100000), [preferred, alternative, family])], ref)
        result = describe_margins(rows, 1)
        self.assertEqual(result["evaluated_windows"], 1)
        self.assertAlmostEqual(rows[0][0], .03)
        self.assertEqual(rows[0][1:], (0., 1.))
        self.assertEqual(result["bins"][1]["alternative_gain_at_least_point05"], 1)

    def test_short_reference_is_excluded(self):
        self.assertEqual(score_windows([((0, 100000), [])], np.array([1, 2])), [])
