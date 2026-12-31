import io
import unittest
import zipfile

import numpy as np

from synthetic_candidate_oracle import families, oracle, score, summarize_tracks


class CandidateOracleTests(unittest.TestCase):
    def test_exact_oracle_uses_one_path_at_all_tolerances(self):
        ref=np.arange(4,dtype=np.int64)*24000+48000
        baseline=score(ref[:3],ref,120)
        high70=score(ref+2400,ref,120) # +50 ms, full F1 only at 70
        track={'confirmed':[baseline],'joint':[high70]}
        picked=oracle(track,('confirmed','joint'))
        self.assertIs(picked,high70)
        self.assertEqual(picked['at20'],(0,4,4))
        result=summarize_tracks([track])
        self.assertEqual(result['named_oracle']['improved_tracks'],1)
        self.assertEqual(result['named_oracle']['summary']['at70']['macro_f1'],1.)
        self.assertEqual(result['named_oracle']['summary']['at20']['macro_f1'],0.)
        self.assertEqual(result['joint-alternative']['nonempty'],0)
        self.assertIsNone(result['joint-alternative']['paired_confirmed']['at70'])
        self.assertIs(oracle({'confirmed':[high70],'joint':[high70]},('confirmed','joint')),high70)

    def test_metric_inventory_and_count_validation(self):
        for n in (2,3):
            blob=io.BytesIO()
            with zipfile.ZipFile(blob,'w') as bundle:
                bundle.writestr('metric-paths.csv',f'id,beat_count\nprivate,{n}\n')
                bundle.writestr('metric-beats.csv','id,frame\nprivate,100\nprivate,200\n')
            with zipfile.ZipFile(blob) as bundle:
                if n==2:
                    grids=families(bundle,'','metric',1000,set(bundle.namelist()))
                    self.assertEqual(len(grids),1)
                    np.testing.assert_array_equal(grids[0],[100,200])
                else:
                    with self.assertRaisesRegex(ValueError,'count mismatch'):
                        families(bundle,'','metric',1000,set(bundle.namelist()))


if __name__=='__main__':unittest.main()
