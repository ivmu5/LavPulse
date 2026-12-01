import itertools
import unittest

import numpy as np

from rwc_sequence.lanes import best_paths, generate_lanes, phase_seeds


class PhaseLaneTests(unittest.TestCase):
    def test_exact_k_best_against_enumeration(self):
        rng = np.random.default_rng(42)
        offsets = np.array([-.10, 0, .10])
        ticks = np.arange(0, 300, 60)[:, None] + [-6, 0, 6]
        for k in (1, 2, 4):
            for _ in range(4):
                evidence = rng.normal(size=ticks.shape)
                evidence[-1, 0] = -np.inf
                result, score = best_paths(ticks, evidence, offsets, k, 1.75, .12)
                exhaustive = []
                for path in itertools.product(range(3), repeat=len(ticks)):
                    selected = offsets[list(path)]
                    if np.any(abs(np.diff(selected)) > .12):
                        continue
                    total = evidence[np.arange(len(path)), path].sum() - 1.75 * np.sum(np.diff(selected)**2)
                    exhaustive.append(total)
                np.testing.assert_allclose(score, sorted(exhaustive, reverse=True)[:k])
                self.assertEqual(len(set(map(tuple, result))), k)

    def test_phase_modes_survive_competing_subdivision(self):
        ticks = np.arange(2000)
        period = 50
        a = np.exp(-.5 * ((ticks % period - 12) / 2)**2)
        b = .92 * np.exp(-.5 * ((ticks % period - 37) / 2)**2)
        guide = 480*ticks[12::period]
        peaks = phase_seeds(ticks / period, a + b, 2)
        self.assertAlmostEqual(abs(peaks[0] - peaks[1]), .5)
        result = generate_lanes(guide, a + b, a, 960000, seeds=2, ranks=2, factors=(1, 2, .5))
        self.assertEqual(len(result), 12)
        for candidate in result:
            median_gap = np.median(np.diff(candidate.frames))
            self.assertLessEqual(abs(median_gap - 24000 / candidate.family), 100)
            self.assertGreater(candidate.frames[-1], 900000)

    def test_silence_has_no_lanes(self):
        self.assertEqual(generate_lanes(np.arange(20)*24000, np.zeros(1000), np.zeros(1000), 480000), [])
