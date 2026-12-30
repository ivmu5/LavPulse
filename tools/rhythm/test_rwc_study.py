from itertools import product
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import numpy as np
from rwc_study.models import HOP, candidate_features, evidence, phase_refine
from rwc_study.partition import partition
from rwc_study.study import aggregate, f1_counts, TOLS


class RwcStudyTests(unittest.TestCase):
    def test_phase_path_maximizes_anchored_objective(self):
        beats = np.array([4, 12, 20, 28]) * HOP + 11
        signal = np.random.default_rng(170).uniform(0, 1, 34)
        radius, smoothness, anchor = 2, .19, .05

        def score(shifts):
            times = beats / HOP + shifts
            return (np.interp(times, np.arange(len(signal)), signal).sum()
                    - anchor * np.square(shifts/radius).sum()
                    - smoothness * np.abs(np.diff(shifts)).sum())

        moved = phase_refine(beats, signal, len(signal)*HOP, radius, smoothness, anchor)
        observed = (moved-beats)//HOP
        best = max(score(np.array(s)) for s in product(range(-radius, radius+1), repeat=len(beats)))
        self.assertAlmostEqual(score(observed), best)
        np.testing.assert_array_equal(beats % HOP, moved % HOP)

    def test_grid_stays_ordered_and_silence_keeps_anchors(self):
        grid = np.array([0, 1, 100, 900, 4799])
        source = np.arange(10) / 10
        path = phase_refine(grid, source, 4800, 8, .025, .10)
        self.assertEqual(len(path), len(grid))
        self.assertTrue((np.diff(path)>0).all())
        self.assertGreaterEqual(path[0], 0)
        self.assertLess(path[-1], 4800)
        np.testing.assert_array_equal(phase_refine(grid, source*0, 4800, 8, .025, .10), grid)

    def test_clock_and_duplicate_primary(self):
        beats = np.arange(8) * HOP * 50
        x = evidence(np.zeros((401, 5)), np.zeros((401, 3)))
        names, _ = candidate_features(
            {"baseline": beats, "hybrid": beats, "joint": beats}, x, x[:, 0], 401*HOP, True)
        self.assertEqual(names, ["joint"])
        np.testing.assert_array_equal(evidence(np.zeros((1, 5)), np.zeros((1, 3))), np.zeros((1, 8)))
        with self.assertRaisesRegex(ValueError, "aligned"):
            evidence(np.zeros((2, 5)), np.zeros((1, 3)))

    def test_partition_keeps_shared_works_performers_and_audio_together(self):
        metadata = """RWCID;CollID;Title;Artist;Variation
RWC_J001;J;Jive (Piano Solo);A;Instrumentation 1
RWC_J006;J;Jive (Guitar Solo);B;Instrumentation 2
RWC_C010A;C;First;B;
RWC_C010B;C;Second;D;
RWC_P001;P;Other;E;
RWC_R003;R;Separate;F;
"""
        ids = ("RWC_J001", "RWC_J006", "RWC_C010A", "RWC_C010B", "RWC_P001", "RWC_R003")
        rows = [{"id": key, "sha256": str(i if i != 4 else 3)} for i,key in enumerate(ids)]
        with TemporaryDirectory() as directory:
            catalog = Path(directory) / "metadata.csv"
            catalog.write_text(metadata, encoding="utf-8")
            split = partition(rows, catalog)
            self.assertEqual(split, partition(rows[::-1], catalog))
        self.assertEqual(len({split[key] for key in ids[:-1]}), 1)
        self.assertNotEqual(split[ids[0]][1], split[ids[-1]][1])

    def test_baseline_metrics_distinguish_octaves_and_triples(self):
        def track(bpm, counts):
            return dict(bpm=bpm, reference_bpm=120, counts=[counts]*len(TOLS),
                        span=1, continuity=[0]*4, local_tempo=[0, 0, 0], local_logerr=0)
        rows = [track(120, (2, 4, 2)), track(60, (1, 2, 2)),
                track(40, (1, 2, 4)), track(None, (0, 4, 0))]
        summary = aggregate(rows, [np.array([0., 10., 20., 30.])])
        self.assertAlmostEqual(summary["tempo_acc1"], .25)
        self.assertAlmostEqual(summary["tempo_acc_octave"], .5)
        self.assertAlmostEqual(summary["tempo_acc2"], .75)
        self.assertAlmostEqual(summary["scores"][70]["macro_precision"], .4375)
        self.assertAlmostEqual(summary["scores"][70]["macro_recall"], .375)
        self.assertAlmostEqual(summary["phase_matched"]["p99_abs"], 29.7)

    def test_fresh_frame_tolerance_boundary_is_inclusive(self):
        ref = np.array([48000], dtype=np.int64)
        for ms in (20, 70):
            step = 48000*ms//1000
            self.assertEqual(f1_counts(ref/48000, ref+step, ms, reference_frames=ref), (1, 1, 1))
            self.assertEqual(f1_counts(ref/48000, ref+step+1, ms, reference_frames=ref), (0, 1, 1))
            self.assertEqual(f1_counts(ref/48000, ref-step, ms, reference_frames=ref), (1, 1, 1))

    def test_tolerances_keep_the_same_prediction_denominator(self):
        reference = np.array([.5, 1, 1.5])
        grid = np.rint(np.array([.55, .58, 1, 1.64]) * 48000).astype(np.int64)
        self.assertEqual(f1_counts(reference, grid, 30), (1, 3, 4))
        self.assertEqual(f1_counts(reference, grid, 70), (2, 3, 4))
        self.assertEqual(f1_counts(reference, grid, 180), (3, 3, 4))


if __name__ == "__main__":
    unittest.main()
