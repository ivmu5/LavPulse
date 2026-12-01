import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

from rwc_convert import convert
from rwc_report import open_report
from rwc_study.cache import read_cache, track_arrays
from rwc_study.prepare import prepare


class RwcReportTests(unittest.TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = Path(folder.name)
        self.a, self.b = self.path / "audio.zip", self.path / "manifest.zip"
        self.row = {"id": "RWC_C001", "details": "RWC_C001.json", "duration": .02, "annotationStatus": "ok"}

    def manifest(self, tracks):
        with ZipFile(self.b, "w") as archive:
            archive.writestr("split-a/manifest.json", json.dumps({"tracks": tracks, "reportMode": "full"}))

    def detail(self, summary=None):
        return {"summary": summary or self.row, "reference": [.005], "downbeats": [.005],
                "candidates": {"joint": [240]}, "Timing": {}}

    def test_named_details_resolve_independently_of_part_and_directory(self):
        self.manifest([self.row])
        with ZipFile(self.a, "w") as archive:
            archive.writestr("split-b/folder/RWC_C001.json", json.dumps(self.detail()))
            archive.writestr("unrelated.json", "not part of this manifest")
        output = self.path / "standard.zip"
        convert([self.b, self.a], output, "standard")
        prepare([output], self.path / "cache")
        index, arrays = read_cache(self.path / "cache")
        with track_arrays(arrays, index["tracks"][0]["summary"]) as trace:
            self.assertEqual(trace["grid__joint"].tolist(), [240])
            self.assertEqual(trace["audit"].shape, (0, 5))

    def test_summary_retains_rows_without_inventing_numeric_arrays(self):
        self.manifest([self.row])
        output = self.path / "summary.zip"
        convert([self.b], output, "summary")
        prepare([output], self.path / "cache")
        index, root = read_cache(self.path / "cache")
        self.assertIsNone(index["tracks"][0]["summary"]["details"])
        self.assertFalse(list(root.glob("*.npz")))
        with self.assertRaisesRegex(ValueError, "Summary reports have no"):
            track_arrays(root, index["tracks"][0]["summary"])

    def test_ambiguous_details_are_rejected_across_parts_or_case(self):
        self.manifest([self.row])
        with ZipFile(self.a, "w") as archive:
            archive.writestr("first/RWC_C001.json", "{}")
            archive.writestr("second/rwc_c001.json", "{}")
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            with open_report([self.a, self.b], require_details=True):
                pass

    def test_duplicate_recording_ids_and_details_are_rejected(self):
        for other, expected in (({**self.row, "id": "rwc_c001", "details": "0001.json"}, "track identifier"),
                                ({**self.row, "id": "RWC_C002", "details": "rwc_c001.json"}, "detail declaration")):
            self.manifest([self.row, other])
            with self.assertRaisesRegex(ValueError, expected):
                with open_report([self.b]):
                    pass

    def test_paths_in_manifest_and_zip_are_rejected(self):
        for name in ("../RWC_C001.json", "/RWC_C001.json", "x\\RWC_C001.json", "CON.json"):
            self.manifest([{**self.row, "details": name}])
            with self.assertRaisesRegex(ValueError, "Invalid detail filename"):
                with open_report([self.b]):
                    pass
        self.manifest([self.row])
        with ZipFile(self.a, "w") as archive:
            archive.writestr("first/../RWC_C001.json", "{}")
        with self.assertRaisesRegex(ValueError, "Invalid ZIP member path"):
            with open_report([self.b, self.a]):
                pass

    def test_summary_mismatch_blocks_cache_and_standard_output(self):
        self.manifest([self.row])
        with ZipFile(self.a, "w") as archive:
            archive.writestr("RWC_C001.json", json.dumps(self.detail({**self.row, "id": "RWC_C002"})))
        with self.assertRaisesRegex(ValueError, "Manifest mismatch"):
            prepare([self.b, self.a], self.path / "cache")
        self.assertFalse((self.path / "cache" / "index.json").exists())
        with self.assertRaisesRegex(ValueError, "Manifest mismatch"):
            convert([self.a, self.b], self.path / "standard.zip", "standard")
        self.assertFalse((self.path / "standard.zip").exists())
