import unittest

from confidence_audit import describe


class ConfidenceAuditTests(unittest.TestCase):
    def test_bins_and_missing(self):
        stats = describe([(0., False), (.2, True), (.8, False), (1., True), (None, False)])
        self.assertEqual(stats["labeled"], 5)
        self.assertEqual(stats["scored"], 4)
        self.assertEqual(stats["missing_score"], 1)
        self.assertEqual(stats["successes"], 2)
        self.assertEqual(stats["high_score_failures"], 1)
        self.assertEqual([x["count"] for x in stats["bins"]], [1, 1, 0, 0, 2])
        self.assertIsNone(stats["bins"][2]["success_rate"])
        self.assertEqual(stats["bins"][4]["success_rate"], .5)

    def test_reject_invalid_score(self):
        for value in (True, "0.5", float("nan"), float("inf"), -.1, 1.1):
            with self.subTest(value=value), self.assertRaises(ValueError):
                describe([(value, False)])

    def test_empty_is_not_success(self):
        stats = describe([])
        self.assertEqual(stats["labeled"], 0)
        self.assertTrue(all(x["mean_score"] is None for x in stats["bins"]))
