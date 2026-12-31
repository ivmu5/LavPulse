import unittest

import numpy as np
from meter_coverage import checked_regions, decompose


class MeterCoverageTests(unittest.TestCase):
    def test_partition_misses_and_matches(self):
        ref = np.array([100, 200, 300, 400, 500])
        grid = np.array([100, 300, 400, 500])
        down = np.array([100, 450])
        regions = checked_regions([(0, 150), (250, 350), (350, 480)], 600)
        result = decompose(ref, grid, down, regions, 5)
        self.assertEqual(result, dict(matched=1, missing_confirmed_beat=1,
                                     no_downbeats_in_region=1,
                                     emitted_region_phase_or_timing_miss=1,
                                     unknown_region=1))
        self.assertEqual(sum(result.values()), len(ref))

    def test_unavailable_regions_do_not_imply_abstention(self):
        self.assertEqual(decompose([100], [100], [], None, 5)["unknown_region"], 1)
        with self.assertRaises(ValueError):
            checked_regions([(10, 30), (29, 50)], 100)
