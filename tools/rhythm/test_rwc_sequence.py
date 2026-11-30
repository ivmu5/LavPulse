from itertools import combinations
import unittest

import numpy as np
import torch

from rwc_sequence.decoder import generate, guarded_alignment, positions, smooth_residuals, downbeat_path
from rwc_sequence.events import TemporalObservations, infer, supervision


class RwcSequenceTests(unittest.TestCase):
    def test_position_dp_matches_exhaustive_paths_on_small_grid(self):
        phase = np.arange(15)/4.0
        evidence = np.random.default_rng(372).uniform(-.1,.25,len(phase))
        result = positions(evidence,phase,3,.30)

        def valid(path):
            increments = np.diff(phase[list(path)])
            return phase[path[0]]<=1.2 and phase[-1]-phase[path[-1]]<=1.2 and (
                (increments>=.7).all() and (increments<=1.3).all())

        def score(path):
            return evidence[list(path)].sum() - 3*np.square(np.diff(phase[list(path)])-1).sum()

        paths = (s for length in range(1,8) for s in combinations(range(len(phase)),length) if valid(s))
        self.assertAlmostEqual(score(result),max(score(s) for s in paths))

    def test_tridiagonal_solver_matches_dense_system(self):
        generator = np.random.default_rng(3090)
        x = generator.normal(size=31)
        w = generator.uniform(.1,1,len(x))
        link = generator.uniform(0,10,len(x)-1)
        link[5] = link[17] = 0
        n = len(x)
        edge = np.eye(n,k=1)[:-1] - np.eye(n)[:-1]
        system = np.diag(w) + edge.T @ (link[:,None]*edge)
        np.testing.assert_allclose(smooth_residuals(x,w,link),np.linalg.solve(system,w*x),atol=1e-12)

    def test_tempo_guide_recovers_beats_without_acoustic_attacks(self):
        signal = np.zeros(1000)
        signal[15::50] = 1
        signal[365:635] = 0
        grid = generate(signal,np.full(len(signal),50),480*len(signal))
        self.assertGreater(np.count_nonzero((grid>=365*480)&(grid<635*480)),3)
        self.assertEqual(len(generate(np.zeros(1000),np.full(1000,50),480000)),0)
        self.assertTrue(np.all(np.diff(grid)>0))

    def test_guarded_alignment_conserves_beat_count_and_interval(self):
        left = 480*np.arange(20,2000,46)
        right = left + 480*np.resize(np.array([5,6,10,0]),len(left))
        evidence = np.zeros(2048)
        evidence[right//480] = 1
        grid = guarded_alignment(left,right,evidence)
        self.assertEqual(len(grid),len(left))
        self.assertGreater(np.count_nonzero(left!=grid),0)
        self.assertTrue(np.all(np.abs(np.diff(grid)/np.diff(left)-1)<=.14))
        np.testing.assert_array_equal(guarded_alignment(left,right+23*480,evidence),left)

    def test_bar_states_respect_cyclic_position(self):
        grid = np.arange(24,dtype=np.int64)*50*480
        evidence = np.full(1200,.06)
        evidence[::150] = .95
        bars, sizes, _ = downbeat_path(grid,evidence)
        np.testing.assert_array_equal(bars,grid[::3])
        self.assertTrue((sizes==3).all())

    def test_unknown_annotation_spans_are_not_negatives(self):
        y, mask = supervision(1500,np.array([1,1.5,2,8,8.5,9.]),np.array([1,8.]))
        self.assertEqual(mask[0,0],0)
        self.assertEqual(mask[0,550],0)
        self.assertEqual(mask[0,110],1)
        self.assertEqual(mask[1,110],0)
        self.assertEqual(y[1,100],1)

    def test_chunked_inference_retains_full_network_context(self):
        torch.manual_seed(7)
        torch.set_num_threads(1)
        x = np.random.default_rng(18).random((547,8),dtype=np.float32)
        network = TemporalObservations()
        a = infer(network,x,chunk=67)
        b = infer(network,x,chunk=len(x))
        np.testing.assert_allclose(a,b,atol=2e-6,rtol=0)


if __name__ == "__main__":
    unittest.main()
