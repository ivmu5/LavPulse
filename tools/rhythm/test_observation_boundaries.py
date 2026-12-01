import unittest

import torch

from rwc_sequence.events import TemporalObservations
from rwc_sequence.observation_study import forward_masked, reduced_weights


class ObservationBoundaryTests(unittest.TestCase):
    def test_padding_mask_matches_unpadded_inference_at_real_edges(self):
        torch.manual_seed(8431)
        model = TemporalObservations().eval()
        original = torch.rand(1, 8, 151)
        padded = torch.full((1, 8, 190), .6)
        padded[:, :, 13:164] = original
        keep = torch.zeros(1, 190, dtype=torch.bool)
        keep[:, 13:164] = True
        with torch.no_grad():
            actual = forward_masked(model, padded, keep)
            torch.testing.assert_close(actual[:, :, 13:164], model(original), rtol=2e-6, atol=2e-6)
        self.assertEqual(torch.count_nonzero(actual[:, :, :13]), 0)
        self.assertEqual(torch.count_nonzero(actual[:, :, 164:]), 0)

    def test_reduced_storage_does_not_change_runtime_dtype_or_shape(self):
        model = TemporalObservations()
        for mode in ("fp16-storage", "int8-storage"):
            variant = reduced_weights(model, mode)
            self.assertEqual(sum(p.numel() for p in variant.parameters()), 4730)
            self.assertTrue(all(p.dtype == torch.float32 for p in variant.parameters()))
