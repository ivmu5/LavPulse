import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

from report_regression import evaluate, ENTRY


class ReportRegressionTests(unittest.TestCase):
    def make_archive(self, path, *, bad_hash=False, duplicate=False, bad_clock=False,
                     partial=False, no_taps=False, adaptive_clock=None, abstain=False):
        nested = io.BytesIO()
        folder = "tracks/private"
        beats = [48000, 72000, 96000, 120000]
        total = 240000
        with zipfile.ZipFile(nested, "w") as bundle:
            summary = dict(schemaVersion=1, traceSchema=18, track="id", analyzerVersion="v1",
                           sampleRateHz=44100 if bad_clock else 48000, audioFrames=total,
                           outcome="no-estimate" if abstain else "grid", beats=0 if abstain else 4, confidence=.85)
            taps = [] if no_taps else [dict(Frame=x) for x in beats]
            annotation = dict(Id="id", EffectiveBeatTaps=taps,
                              AdaptiveGrid=dict(TotalFrames=adaptive_clock or total,
                                                Grid=dict(HasBeatGrid=True, BeatFrames=beats)))
            bundle.writestr(folder+"/annotations.json", json.dumps([annotation]))
            bundle.writestr(folder+"/diagnostics/rhythm-summary.json", json.dumps(summary))
            if not partial and not abstain:
                bundle.writestr(folder+"/diagnostics/beats.csv", "frame\n"+"\n".join(map(str, beats)))
            if duplicate:
                bundle.writestr(folder+"/annotations.json", "[]")
        raw = nested.getvalue()
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr(ENTRY, raw)
            archive.writestr("manifest.json", json.dumps(dict(
                format="LavPulse.Diagnostics", schemaVersion=2,
                entries=[dict(path=ENTRY, bytes=len(raw),
                              sha256="0"*64 if bad_hash else hashlib.sha256(raw).hexdigest())])))

    def test_exact_and_missing_candidate(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)/"report.zip"
            self.make_archive(path)
            stats = evaluate(path)["cohorts"]["v1"]
            self.assertEqual(stats["confirmed"][70]["macro_f1"], 1.)
            self.assertEqual(stats["confirmed"][70]["predictions"], 4)
            self.assertEqual(stats["adaptive"][180]["candidate"]["macro_f1"], 1.)
            self.assertIsNone(stats["joint"][70]["candidate"])
            self.assertEqual(stats["confidence_proxy70"]["successes"], 1)
            self.assertNotIn("private", json.dumps(stats))

    def test_missing_taps_are_not_negative_labels(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)/"report.zip"
            self.make_archive(path, no_taps=True)
            stats = evaluate(path)["cohorts"]["v1"]
            self.assertEqual(stats["excluded_insufficient_taps"], 1)
            self.assertIsNone(stats["confirmed"][70])

    def test_no_estimate_is_a_miss_not_an_exclusion(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)/"report.zip"
            self.make_archive(path, abstain=True)
            stats = evaluate(path)["cohorts"]["v1"]
            self.assertEqual(stats["confirmed"][70]["macro_f1"], 0.)
            self.assertEqual(stats["confidence_proxy70"]["missing_score"], 1)

    def test_reject_invalid_report(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)/"report.zip"
            for kwargs in (dict(bad_hash=True), dict(bad_clock=True),
                           dict(partial=True), dict(adaptive_clock=1)):
                with self.subTest(kwargs=kwargs):
                    self.make_archive(path, **kwargs)
                    with self.assertRaises((ValueError, KeyError)):
                        evaluate(path)
