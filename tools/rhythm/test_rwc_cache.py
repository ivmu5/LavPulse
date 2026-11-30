from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

import numpy as np

from rwc_study.prepare import prepare


def fixture(path, version):
    tracks = [{"id":str(i), "details":f"{i:04d}.json", "duration":.02,
               "annotationStatus":"ok"} for i in range(2)]
    with ZipFile(path,"w") as ar:
        ar.writestr("run/manifest.json",json.dumps({"version":version,"tracks":tracks}))
        for row in tracks:
            detail = {"summary":row,"reference":[.005],"downbeats":[],
                      "candidates":{"joint":[240]}, "Timing":{},
                      "trace":{"energy":[{"Low":.1,"Mid":0,"High":0}]*2}}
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
        damaged = self.output/"0001.npz"
        damaged.write_bytes(b"corrupted")
        self.assertIn("reused: 1",self.prepare())
        with np.load(damaged) as arrays:
            self.assertEqual(arrays["energy"].dtype,np.float32)
            np.testing.assert_array_equal(arrays["energy"][:,0],np.full(2,.1,dtype=np.float32))
        idx = json.loads((self.output/"index.json").read_text())
        self.assertEqual(idx["trace_counts"]["energy_frames"],4)

    def test_archive_version_change_does_not_serve_or_overwrite_stale_traces(self):
        self.prepare()
        previous = (self.output/"index.json").read_bytes()
        fixture(self.zip,"b")
        with self.assertRaisesRegex(ValueError,"inputs or encoding differ"):
            self.prepare()
        self.assertEqual((self.output/"index.json").read_bytes(),previous)


if __name__=="__main__":
    unittest.main()
