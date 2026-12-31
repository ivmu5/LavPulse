import unittest

from rhythm_metrics import RATE
from structure_metrics import aggregate_structure, estimate_sections, measure_structure, reference_sections


def ref(a,b,label):
    return dict(start_frame=a*RATE,end_frame=b*RATE,label=label)


def pred(a,b,kind):
    return dict(StartFrame=a*RATE,EndFrame=b*RATE,Kind=kind)


class StructureMetricsTests(unittest.TestCase):
    def score(self, reference, predicted, total=20*RATE):
        return aggregate_structure([measure_structure(reference_sections(reference,total),
                                  estimate_sections(predicted,total),total)])

    def test_boundaries_and_semantics_are_independent(self):
        result = self.score([ref(0,4,"intro"),ref(4,10,"drop"),ref(10,20,None)],
                            [pred(0,4,1),pred(4,8,7),pred(8,10,5),pred(10,20,2)])
        self.assertEqual(result["boundary_tolerances_ms"][500]["micro_f1"],.8)
        semantic = result["semantic"]
        self.assertEqual(semantic["coverage"],.4)
        self.assertEqual(semantic["accuracy"],.4)
        self.assertEqual(semantic["conditional_accuracy"],1.)
        self.assertEqual(semantic["predicted_on_unlabeled_frames"],10*RATE)

    def test_missing_and_negative_control(self):
        result = self.score([ref(0,10,"intro"),ref(10,20,"drop")],[])
        self.assertEqual(result["boundary_tolerances_ms"][3000]["micro_f1"],0.)
        self.assertEqual(result["semantic"]["coverage"],0.)
        self.assertIsNone(result["semantic"]["conditional_accuracy"])
        control = self.score([ref(0,20,None)],[pred(0,7,7),pred(7,20,7)])
        self.assertEqual(control["boundary_tolerances_ms"][500]["false_boundaries_on_controls"],1)
        self.assertIsNone(control["semantic"]["accuracy"])

    def test_one_to_one_and_gap(self):
        result = self.score([ref(0,8,"intro"),ref(8,9,"outro"),ref(9,20,None)],
                            [pred(0,8,2),pred(9,20,7)])
        self.assertEqual(result["boundary_tolerances_ms"][500]["hits"],2)
        self.assertEqual(result["semantic"]["correct_frames"],0)
        self.assertEqual(result["semantic"]["predicted_on_labeled_frames"],8*RATE)
        single = self.score([ref(0,8,None),ref(8,9,None),ref(9,20,None)],
                            [pred(0,8,7),pred(8,20,7)])
        self.assertEqual(single["boundary_tolerances_ms"][3000]["hits"],1)

    def test_invalid_timelines_rejected(self):
        for rows in ([ref(0,9,None),ref(10,20,None)], [ref(0,20,"made_up")],
                     [ref(0,19,None)], [dict(start_frame=0,end_frame=20*RATE)]):
            with self.assertRaises(ValueError):
                reference_sections(rows,20*RATE)
        for rows in ([pred(0,12,7),pred(11,20,7)], [pred(0,20,8)]):
            with self.assertRaises(ValueError):
                estimate_sections(rows,20*RATE)


if __name__ == "__main__":
    unittest.main()
