from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Event, Thread
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import numpy as np

from rwc_study.cache import read_cache, track_arrays
from rwc_study.prepare import numeric_record, prepare


def fixture(path, version, *, named=False, energy=.1):
    tracks = [{"id":f"RWC_C{i:03d}", "details": (f"RWC_C{i:03d}" if named else f"{i:04d}") + ".json", "duration":.02,
               "annotationStatus":"ok"} for i in range(2)]
    with ZipFile(path,"w") as ar:
        ar.writestr("run/manifest.json",json.dumps({"version":version,"tracks":tracks}))
        for row in tracks:
            detail = {"summary":row,"reference":[.005],"downbeats":[],
                      "candidates":{"joint":[240]}, "Timing":{},
                      "trace":{"energy":[{"Low":energy,"Mid":0,"High":0}]*2}}
            ar.writestr("run/"+row["details"],json.dumps(detail))


class RwcCacheTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.zip = self.root/"run.zip"
        self.output = self.root/"traces"
        fixture(self.zip,"a")

    def prepare(self):
        capture = StringIO()
        with redirect_stdout(capture):
            prepare([self.zip],self.output,resume=True,compressed=True)
        return capture.getvalue()

    def test_same_export_resumes_and_corrupted_track_is_recomputed(self):
        self.assertIn("reused: 0",self.prepare())
        self.assertIn("reused: 2",self.prepare())
        published, location = read_cache(self.output)
        damaged = location / "0001.npz"
        damaged.write_bytes(b"corrupted")
        self.assertIn("reused: 1",self.prepare())
        index, new_location = read_cache(self.output)
        self.assertNotEqual(location, new_location)
        self.assertEqual(damaged.read_bytes(), b"corrupted")
        with track_arrays(new_location, index["tracks"][1]["summary"]) as arrays:
            self.assertEqual(arrays["energy"].dtype,np.float32)
            np.testing.assert_array_equal(arrays["energy"][:,0],np.full(2,.1,dtype=np.float32))
        self.assertEqual(index["trace_counts"]["energy_frames"],4)
        self.assertEqual(index["tracks"], published["tracks"])

    def test_interrupted_first_generation_resumes_before_index_exists(self):
        def stop_after_first(source, name, domain):
            if name == "0001.json":
                raise KeyboardInterrupt
            return numeric_record(source, name, domain)

        with patch("rwc_study.prepare.numeric_record", side_effect=stop_after_first):
            with self.assertRaises(KeyboardInterrupt):
                self.prepare()
        self.assertFalse((self.output / "index.json").exists())
        self.assertIn("reused: 1", self.prepare())
        self.assertIn("reused: 2", self.prepare())

    def test_pinned_index_reads_original_arrays_after_rebuild(self):
        prepare([self.zip], self.output)
        old, first_arrays = read_cache(self.output)
        fixture(self.zip,"b", named=True, energy=.2)
        started, publish = Event(), Event()
        errors = []

        def wait_before_publish(source, name, domain):
            if name == "RWC_C001.json":
                started.set()
                if not publish.wait(5):
                    raise TimeoutError("Reader did not release the pending publication")
            return numeric_record(source, name, domain)

        def writer():
            try:
                prepare([self.zip], self.output)
            except BaseException as error:
                errors.append(error)

        with patch("rwc_study.prepare.numeric_record", side_effect=wait_before_publish):
            task = Thread(target=writer)
            task.start()
            try:
                self.assertTrue(started.wait(5))
                self.assertEqual(read_cache(self.output), (old, first_arrays))
            finally:
                publish.set()
                task.join(5)
            self.assertFalse(task.is_alive())
            self.assertFalse(errors)
        new, second_arrays = read_cache(self.output)
        self.assertNotEqual(first_arrays, second_arrays)
        with track_arrays(first_arrays, old["tracks"][0]["summary"]) as before, \
                track_arrays(second_arrays, new["tracks"][0]["summary"]) as after:
            self.assertAlmostEqual(float(before["energy"][0,0]), .1)
            self.assertAlmostEqual(float(after["energy"][0,0]), .2)

    def test_legacy_flat_cache_remains_readable(self):
        self.prepare()
        index, arrays = read_cache(self.output)
        for path in arrays.iterdir():
            path.replace(self.output / path.name)
        del index["npz_generation"]
        (self.output / "index.json").write_text(json.dumps(index))
        self.assertIn("reused: 2", self.prepare())
        snapshot, root = read_cache(self.output)
        self.assertEqual(root, self.output)
        with track_arrays(root, snapshot["tracks"][0]["summary"]) as arrays:
            self.assertEqual(arrays["reference"].tolist(), [.005])

    def test_archive_version_change_does_not_serve_or_overwrite_stale_traces(self):
        self.prepare()
        previous = (self.output/"index.json").read_bytes()
        fixture(self.zip,"b")
        with self.assertRaisesRegex(ValueError,"inputs or encoding differ"):
            self.prepare()
        self.assertEqual((self.output/"index.json").read_bytes(),previous)


if __name__=="__main__":
    unittest.main()
