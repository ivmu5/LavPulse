import itertools
import unittest

import numpy as np

from rwc_sequence.continuity import continuity_spans
from rwc_sequence.phase_segments import SegmentSettings, segment_offsets
from rwc_sequence.phase_states import PHASE_STEP, PhaseSettings, decode_states, refine_phase


class PhaseContinuityTests(unittest.TestCase):
    def test_phase_viterbi_matches_exhaustive_search(self):
        rng = np.random.default_rng(815)
        base = np.array([400, 900, 1400, 1890, 2360, 2860])
        times = base[:, None] + [-56, 0, 58]
        lanes = np.array([-1, 0, 1])
        for dwell in (1, 2, 3):
            for _ in range(4):
                emitted = rng.normal(size=times.shape)
                emitted[-1, -1] = -np.inf
                _, path = decode_states(times, emitted, base, lanes, dwell, .5, .08)

                def value(path):
                    phases = [lanes[k] for k in path]
                    if any(len(list(run)) < dwell for _, run in itertools.groupby(phases)):
                        return -np.inf
                    score = emitted[0, path[0]]
                    for i, (left, right) in enumerate(zip(path, path[1:]), 1):
                        period = base[i] - base[i - 1]
                        error = times[i, right] - times[i - 1, left] - period
                        if abs(error) * 100 > 18 * period:
                            return -np.inf
                        move = .5 * abs(right - left) * PHASE_STEP
                        score += emitted[i, right] - move - .08 * (left != right)
                    return score

                expected = max(value(path) for path in itertools.product(range(3), repeat=len(base)))
                self.assertAlmostEqual(value(path), expected)

    def test_silence_preserves_original_phase(self):
        beats = np.arange(0, 14) * 24000
        silence = np.zeros(700)
        settings = PhaseSettings(12, 6, .075, .05)
        grid, bins = refine_phase(beats, 336000, silence, silence, settings)
        np.testing.assert_array_equal(grid, beats)
        np.testing.assert_array_equal(bins, np.zeros(len(beats)))
        with self.assertRaises(ValueError):
            refine_phase(beats[::-1], 336000, silence, silence, settings)

    def test_global_shift_keeps_exact_periods(self):
        beats = np.arange(1, 20) * 24000
        signal = np.zeros(1000)
        signal[beats // 480 + 3] = 1
        grid, bins = segment_offsets(beats, 480000, signal, signal, SegmentSettings(0, 10))
        np.testing.assert_array_equal(grid, beats + 1440)
        np.testing.assert_array_equal(bins, np.full(len(beats), 6))
        np.testing.assert_array_equal(np.diff(grid), np.diff(beats))

    def test_segment_changes_have_one_bounded_transition(self):
        beats = np.arange(1, 32) * 24000
        signal = np.zeros(1600)
        signal[beats[:15] // 480 + 4] = 1
        signal[beats[15:] // 480 - 4] = 1
        grid, _ = segment_offsets(beats, 768000, signal, signal, SegmentSettings(8, 10))
        difference = np.diff(grid) - np.diff(beats)
        self.assertLessEqual(np.count_nonzero(difference), 1)
        self.assertLessEqual(np.max(abs(difference)), 960)

    def test_continuity_and_half_phase_report_absolute_seconds(self):
        reference = np.arange(1, 11) * .5
        grid = (reference * 48000).astype(np.int64)
        exact = continuity_spans(reference, grid)
        self.assertEqual(exact, {"matched": 10, "runs": 1, "coherent_seconds": 4.5,
                                 "longest_seconds": 4.5, "scored_seconds": 4.5, "half_phase_seconds": 0.0})
        omitted = continuity_spans(reference, np.delete(grid, 4))
        self.assertEqual(omitted["runs"], 2)
        self.assertEqual(omitted["coherent_seconds"], 3.5)
        half = continuity_spans(reference, grid[:-1] + 12000)
        self.assertEqual(half["matched"], 0)
        self.assertEqual(half["half_phase_seconds"], 4.0)


if __name__ == "__main__":
    unittest.main()
