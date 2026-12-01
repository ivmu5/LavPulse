import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

from rwc_convert import convert
from rwc_summary import compare, load_manifest, observations
from test_rwc_summary import row


class RwcConversionTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.a, self.b = self.root/"a.zip", self.root/"b.zip"
        self.record = {**row(1,3), "details":"0000.json"}
        self.manifest = {"annotationCommit":"a", "detailed":True, "tracks":[self.record]}
        with ZipFile(self.a,"w") as ar:
            ar.writestr("run/0000.json",json.dumps({"summary":self.record,"reference":[.1,.2,.3,.4],
                                                   "candidates":{"confirmed":[400,800,1200,1600]},
                                                   "trace":{"example":"large features"}}))
        with ZipFile(self.b,"w") as ar:
            ar.writestr("run/manifest.json",json.dumps(self.manifest))

    def test_split_standard_preserves_timing_and_reference(self):
        out = self.root/"reduced.zip"
        convert([self.a,self.b],out,"standard")
        actual = load_manifest(out)
        self.assertEqual(actual["analysisMode"],"audit")
        self.assertEqual(actual["tracks"],[self.record])
        with ZipFile(out) as ar:
            data = json.loads(ar.read("0000.json"))
            self.assertEqual(data["reference"],[.1,.2,.3,.4])
            self.assertIsNone(data["trace"])
        old, _ = observations(self.manifest,"confirmed")
        new, _ = observations(actual,"confirmed")
        self.assertEqual(compare(self.manifest,actual,old,new)["median_time_ratio"],1)

    def test_summary_requires_no_feature_parts_and_retains_scores(self):
        out = self.root/"summary.zip"
        convert([self.b],out,"summary")
        with ZipFile(out) as ar:
            self.assertEqual(ar.namelist(),["manifest.json"])
        actual = load_manifest(out)
        self.assertIsNone(actual["tracks"][0]["details"])
        self.assertEqual(actual["tracks"][0]["scores"],self.record["scores"])
        self.assertEqual(actual["derivedAggregate"]["confirmed"]["overall"]["at70ms"]["macro_f1"],.75)

    def test_incomplete_standard_rolls_back_and_never_overwrites(self):
        out = self.root/"partial.zip"
        with self.assertRaisesRegex(ValueError,"missing"):
            convert([self.b],out,"standard")
        self.assertFalse(out.exists())
        with self.assertRaises(FileExistsError):
            convert([self.b],self.b,"summary")
        self.assertEqual(load_manifest(self.b),self.manifest)

    def test_reference_domain_mismatch_and_missing_prediction_accounting(self):
        other = row(2,4)
        other["scores"]["alternative"] = other["scores"]["confirmed"]
        old = {**self.manifest,"tracks":[self.record,other]}
        metrics, counts = observations(old,"alternative",include_missing=True)
        self.assertEqual(counts["no_selected_path"],1)
        self.assertEqual(metrics[("RWC-P.zip","1")][2]["at70ms"],(0,4,0))
        with self.assertRaisesRegex(ValueError,"Reference domains"):
            compare(old,{**old,"annotationDomain":"clip-tail"},metrics,metrics)


if __name__=="__main__":
    unittest.main()
