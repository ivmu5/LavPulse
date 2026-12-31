import hashlib
import io
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import zipfile

import numpy as np

from synthetic_report_regression import clock_frames, counts, evaluate
from report_regression import ENTRY


class SyntheticReportRegressionTests(unittest.TestCase):
    def fixture(self, path, *, missing=False, abstain=False):
        pack, report = path/"pack.zip", path/"report.zip"
        native_beats = [44100, 66150, 88200, 110250]
        ref = dict(id="private-positive", sample_rate=44100, sample_count=220500,
                   beat_count=len(native_beats), beats=[dict(sample=v,downbeat=i==0)
                   for i,v in enumerate(native_beats)])
        negative = dict(id="private-negative", sample_rate=44100, sample_count=220500,
                        beat_count=0, beats=[])
        content = b"test MP3 bytes, no sound"
        with zipfile.ZipFile(pack,"w") as z:
            z.writestr("audio/private-positive.mp3",content)
            z.writestr("audio/private-negative.mp3",b"negative fixture")
            z.writestr("reference/private-positive.json",json.dumps(ref))
            z.writestr("reference/private-negative.json",json.dumps(negative))
        identity = hashlib.sha256(content if not missing else b"other bytes").hexdigest().upper()
        beats = clock_frames(native_beats, 44100, 1105)
        nested = io.BytesIO()
        folder = "tracks/private-positive/"
        with zipfile.ZipFile(nested,"w") as z:
            summary = dict(schemaVersion=1,traceSchema=18,sampleRateHz=48000,
                           audioFrames=242000,track=identity,analyzerVersion="test-version",
                           outcome="no-estimate" if abstain else "grid",bpm=0 if abstain else 120,
                           confidence=0 if abstain else .85,beats=0 if abstain else 4)
            z.writestr(folder+"annotations.json",json.dumps([dict(Id=identity,Title="unrelated label")]))
            z.writestr(folder+"diagnostics/rhythm-summary.json",json.dumps(summary))
            z.writestr(folder+"diagnostics/metadata.txt",
                       "Origin: fresh analysis at export, not the saved report analysis.txt\nDecoder: NLayer\n")
            if not abstain:
                z.writestr(folder+"diagnostics/beats.csv","frame\n"+"\n".join(map(str,beats)))
                z.writestr(folder+"diagnostics/downbeats.csv","frame\n"+str(beats[0]))
        blob = nested.getvalue()
        with zipfile.ZipFile(report,"w") as z:
            z.writestr(ENTRY,blob)
            z.writestr("manifest.json",json.dumps(dict(format="LavPulse.Diagnostics",schemaVersion=2,
                        entries=[dict(path=ENTRY,bytes=len(blob),sha256=hashlib.sha256(blob).hexdigest())])))
        return pack, report

    def test_hash_identity_both_clocks_and_missing_control(self):
        with TemporaryDirectory() as d:
            pack, report = self.fixture(Path(d))
            result = evaluate(pack, report, 1105)
            self.assertEqual(result["matched_tracks"],1)
            self.assertEqual(result["missing_negative_controls"],1)
            cohort = result["cohorts"]["test-version"]
            self.assertEqual(cohort["raw"]["beats"][20]["macro_f1"],0.)
            self.assertEqual(cohort["fixed_offset"]["beats"][20]["macro_f1"],1.)
            self.assertEqual(cohort["fixed_offset"]["downbeats70"]["micro_f1"],1.)
            self.assertEqual(cohort["fixed_offset"]["phase70"]["mean_abs_ms"],0.)
            self.assertEqual(cohort["fixed_offset"]["grid_confidence70"]["successes"],1)
            self.assertEqual(cohort["fixed_offset"]["downbeat_reference_coverage70"]["matched"],1)
            intervals = cohort["fixed_offset"]["interval_diagnostics"]
            self.assertEqual(intervals["tracks"],1)
            self.assertAlmostEqual(sum(intervals["state_seconds"].values()),intervals["reference_domain_seconds"])
            rendered = json.dumps(result,allow_nan=False)
            self.assertNotIn("private-positive",rendered)
            self.assertNotIn("unrelated label",rendered)

    def test_nonestimate_and_hash_mismatch(self):
        with TemporaryDirectory() as d:
            pack, report = self.fixture(Path(d), abstain=True)
            result = evaluate(pack, report, 0)["cohorts"]["test-version"]["raw"]
            self.assertEqual(result["beats"][70]["macro_f1"],0.)
            self.assertEqual(result["grid_confidence70"]["missing_score"],1)
            pack, report = self.fixture(Path(d), missing=True)
            with self.assertRaisesRegex(ValueError,"no content-hash"):
                evaluate(pack,report,0)

    def test_exact_tolerance_edge(self):
        self.assertEqual(counts(np.array([48960]),np.array([48000]),20),(1,1,1))
        self.assertEqual(counts(np.array([48961]),np.array([48000]),20),(0,1,1))


if __name__ == "__main__":
    unittest.main()
