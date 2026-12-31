import unittest

import numpy as np
from event_confidence import beat_scores, event_row, summarize_events
from rhythm_metrics import matching_pairs, timing_errors


class EventConfidenceTests(unittest.TestCase):
    def test_one_reference_cannot_satisfy_two_score_bins(self):
        ref = np.array([100])
        pred = np.array([95, 101])
        row = event_row(ref, pred, {95: .99, 101: .5}, 10)
        result = summarize_events([row])
        self.assertEqual(result["matches"], 1)
        self.assertEqual(result["false_predictions"], 1)
        self.assertEqual(result["event_micro_score_bins"]["high_score_failures"], 1)
        self.assertEqual(result["event_micro_score_bins"]["bins"][2]["successes"], 1)
        self.assertEqual(matching_pairs(pred, ref, 10), [(1, 0)])
        self.assertEqual(timing_errors(pred, ref, 10).tolist(), [-1])

    def test_cardinality_before_error(self):
        # The closest edge to reference 0 would leave only one match.
        pred = np.array([0, 5])
        ref = np.array([4, 9])
        self.assertEqual(matching_pairs(pred, ref, 4), [(0, 0), (1, 1)])

    def test_missing_scores_and_negative_control(self):
        result = summarize_events([event_row(np.array([]), np.array([10]), {}, 5),
                                   event_row(np.array([30]), np.array([]), {}, 5)])
        self.assertEqual(result["references"], 1)
        self.assertEqual(result["missed_references"], 1)
        self.assertEqual(result["false_predictions"], 1)
        self.assertEqual(result["event_micro_score_bins"]["missing_score"], 1)
        self.assertEqual(result["event_micro_score_bins"]["successes"], 0)

    def test_evidence_contract(self):
        rows = [dict(Frame=10, Confirmed=True, Confidence=.8),
                dict(Frame=20, Confirmed=False, Confidence=.3)]
        self.assertEqual(beat_scores(rows, [10, 20], [10]), {10: .8, 20: .3})
        self.assertEqual(beat_scores([], [10], [10]), {})
        with self.assertRaises(ValueError):
            beat_scores(rows, [10, 20], [20])
        with self.assertRaises(ValueError):
            beat_scores(rows, [10], [10])


if __name__ == "__main__":
    unittest.main()
