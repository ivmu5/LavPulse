import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

import rwc_summary as rwc


def row(key, hits, predicted=4, digest="same"):
    return {"archive": "RWC-P.zip", "id": str(key), "sha256": digest, "annotationStatus": "ok",
            "analysisMs": 10, "scores": {"confirmed": {
                name: {"hits": hits, "referenceCount": 4, "predictedCount": predicted}
                for name in rwc.TOLERANCES}}}


class RwcSummaryTests(unittest.TestCase):
    def test_abstention_stays_in_denominator(self):
        tracks = [row(1, 4), row(2, 0, predicted=0)]
        cards, counts = rwc.observations({"tracks": tracks}, "confirmed")
        result = rwc.aggregate(list(cards.values()))["at70ms"]
        self.assertEqual(result["macro_f1"], .5)
        self.assertEqual(result["micro_f1"], 2 / 3)
        self.assertEqual(result["tracks_with_predictions"], 1)
        self.assertEqual(counts["tracks"], 2)

    def test_pairs_are_same_audio_and_annotation_commit(self):
        a = {"tracks": [row(1, 2), row(2, 3)], "annotationCommit": "abc", "detailed": False}
        b = {**a, "tracks": [row(1, 3), row(2, 3, digest="other"), row(3, 1)]}
        before, _ = rwc.observations(a, "confirmed")
        after, _ = rwc.observations(b, "confirmed")
        report = rwc.compare(a, b, before, after)
        self.assertEqual(report["paired_tracks"], 1)
        self.assertEqual(report["mismatched_input"], 1)
        self.assertEqual(report["candidate_only"], 1)
        self.assertEqual(report["quality_deltas"]["at70ms"]["macro_delta_f1"], .25)
        self.assertEqual(report["median_time_ratio"], 1)
        resumed = rwc.compare(a, {**b, "resumedRecordings": 1}, before, after)
        self.assertEqual(resumed["paired_tracks"], 1)
        self.assertEqual(resumed["timing_pairs"], 0)
        self.assertIsNone(resumed["median_time_ratio"])
        with self.assertRaisesRegex(ValueError, "commits differ"):
            rwc.compare(a, {**b, "annotationCommit": "different"}, before, after)

    def test_partial_zip_uses_only_manifest(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / "test.zip"
            manifest = {"tracks": [row(1, 2)], "cancelled": True}
            with ZipFile(path, "w") as archive:
                archive.writestr("manifest.json", json.dumps(manifest))
                archive.writestr("0000.json", "this trace need not be parsed")
            self.assertEqual(rwc.load_manifest(path), manifest)

    def test_split_run_accepts_manifest_in_a_subdirectory(self):
        with TemporaryDirectory() as directory:
            first, last = (Path(directory) / name for name in ("run_1.zip", "run_2.zip"))
            manifest = {"tracks": [row(1, 2)]}
            with ZipFile(first, "w") as archive:
                archive.writestr("run/tracks/0000.json", "unused")
            with ZipFile(last, "w") as archive:
                archive.writestr("run/manifest.json", json.dumps(manifest))
            self.assertEqual(rwc.load_manifest([first, last]), manifest)
            self.assertEqual(rwc.load_manifest(last), manifest)
            with self.assertRaisesRegex(ValueError, "one manifest.json"):
                rwc.load_manifest(first)

    def test_manifest_from_a_second_run_is_rejected(self):
        with TemporaryDirectory() as directory:
            first, last = (Path(directory) / name for name in ("a.zip", "b.zip"))
            for path in (first, last):
                with ZipFile(path, "w") as archive:
                    archive.writestr("run/manifest.json", '{"tracks": []}')
            with self.assertRaisesRegex(ValueError, "one manifest.json"):
                rwc.load_manifest([first, last])

    def test_duplicate_and_changing_counts_are_rejected(self):
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            rwc.observations({"tracks": [row(1, 2), row(1, 3)]}, "confirmed")
        track = row(1, 2)
        track["scores"]["confirmed"]["at100ms"]["predictedCount"] = 5
        with self.assertRaisesRegex(ValueError, "Observation counts vary"):
            rwc.observations({"tracks": [track]}, "confirmed")


if __name__ == "__main__":
    unittest.main()
