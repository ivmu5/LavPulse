import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from baseline_corpus import digest
from score_baseline import score
from test_baseline_corpus import document, row


class FreshBaselineTests(unittest.TestCase):
    def fixture(self, path, *, silent=False):
        root = Path(path)
        beats = [] if silent else list(range(5*48000, 11*48000, 24000))
        downbeats = beats[::4]
        rec = row("fixture", "fixture", "regression", genre="synthetic",
                  annotation_origin="synthetic", labels=["beats", "downbeats", "key"])
        ann = dict(schema=1, sample_rate=48000, total_frames=20*48000,
                   audio_sha256=rec["audio_sha256"], coverage="whole-track",
                   beat_frames=beats, downbeat_frames=downbeats, key={"tonic":9,"mode":"major"})
        annotation = root / rec["annotation_path"]
        annotation.write_text(json.dumps(ann), encoding="utf-8")
        rec["annotation_sha256"] = digest(annotation)
        manifest = root / "manifest.json"
        m = document(rec)
        manifest.write_text(json.dumps(m), encoding="utf-8")
        output = {"schema":1,"split":"regression","manifestSha256":digest(manifest),
                  "declaredSourceRevision":m["source_revision"],"corpusVersion":m["corpus_version"],"sampleRate":48000,
                  "recordings":[dict(id=rec["id"],totalFrames=20*48000,
                    audioSha256=rec["audio_sha256"],annotationSha256=rec["annotation_sha256"],
                    rhythm={"HasBeatGrid":not silent,"Bpm":120,"Confidence":.85,"BeatFrames":beats,
                            "PredictedBeatFrames":[1000,2000]+beats,
                            "BeatEstimates":[dict(Frame=x, Confirmed=x in beats, Confidence=.8)
                                             for x in [1000,2000]+beats]},
                    musicalKey={"Tonic":9,"Mode":0,"Confidence":.6},
                    musicProfile={"Meter":[{"Downbeats":downbeats,"Confidence":.7}]})]}
        return manifest, annotation, output

    def test_exact_grid_uses_confirmed_only(self):
        with TemporaryDirectory() as directory:
            manifest, _, output = self.fixture(directory)
            stats = score(manifest, output)
            self.assertEqual(stats["beats"]["scores"][70]["macro_f1"], 1.)
            self.assertEqual(stats["beats20"]["micro_f1"], 1.)
            self.assertEqual(stats["beats"]["tempo_acc_octave"], 1.)
            self.assertEqual(stats["downbeats70"]["macro_f1"], 1.)
            self.assertEqual(stats["key"]["accuracy"], 1.)
            self.assertEqual(stats["beats"]["phase_matched"]["p99_abs"], 0.)
            confidence = stats["confidence_audit"]["by_annotation_origin"]["synthetic"]
            self.assertEqual(confidence["confirmed_grid_f1_70"]["bins"][-1]["successes"], 1)
            self.assertEqual(confidence["stable_global_tempo_shared_rhythm_score"]["successes"], 1)
            self.assertEqual(confidence["key_exact"]["scored"], 1)
            self.assertEqual(confidence["downbeat_f1_70"]["missing_score"], 1)
            events = stats["event_confidence_audit"]["by_annotation_origin"]["synthetic"]
            self.assertEqual(events["confirmed_beats70"]["event_micro_score_bins"]["successes"], 12)
            self.assertEqual(events["all_predicted_beats70"]["false_predictions"], 2)
            self.assertEqual(events["meter_section_score_on_downbeats70"]["event_micro_score_bins"]["scored"], 3)
            json.dumps(stats, allow_nan=False)

    def test_silence_and_changed_annotations(self):
        with TemporaryDirectory() as directory:
            manifest, annotation, output = self.fixture(directory, silent=True)
            stats = score(manifest, output)
            self.assertIsNone(stats["beats"])
            self.assertEqual(stats["negative_controls"][0]["false_confirmed_beats"], 0)
            annotation.write_text("{}", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                score(manifest, output)

    def test_nonempty_reference_missing_estimate_counts_as_miss(self):
        with TemporaryDirectory() as directory:
            manifest, _, output = self.fixture(directory)
            output["recordings"][0]["rhythm"]["HasBeatGrid"] = False
            output["recordings"][0]["musicProfile"] = None
            stats = score(manifest, output)
            self.assertEqual(stats["beats"]["scores"][70]["macro_f1"], 0.)
            self.assertEqual(stats["beats"]["tempo_acc_octave"], 0.)
            self.assertEqual(stats["downbeats70"]["macro_f1"], 0.)
            self.assertIsNone(stats["beats"]["phase_matched"])
            confidence = stats["confidence_audit"]["by_annotation_origin"]["synthetic"]
            self.assertEqual(confidence["confirmed_grid_f1_70"]["missing_score"], 1)
            self.assertEqual(confidence["confirmed_grid_f1_70"]["successes"], 0)

    def test_key_only_annotation_does_not_require_beats(self):
        with TemporaryDirectory() as directory:
            manifest, annotation, output = self.fixture(directory)
            m = json.loads(manifest.read_text())
            m["recordings"][0]["labels"] = ["key"]
            a = json.loads(annotation.read_text())
            del a["beat_frames"], a["downbeat_frames"]
            annotation.write_text(json.dumps(a), encoding="utf-8")
            m["recordings"][0]["annotation_sha256"] = digest(annotation)
            manifest.write_text(json.dumps(m), encoding="utf-8")
            output["manifestSha256"] = digest(manifest)
            output["recordings"][0]["annotationSha256"] = digest(annotation)
            stats = score(manifest, output)
            self.assertIsNone(stats["beats"])
            self.assertEqual(stats["key"]["accuracy"], 1.)
            self.assertFalse(stats["excluded_no_full_reference"])

    def test_structure_only_annotation_does_not_require_rhythm_labels(self):
        with TemporaryDirectory() as directory:
            manifest, annotation, output = self.fixture(directory)
            m = json.loads(manifest.read_text())
            m["recordings"][0]["labels"] = ["structure"]
            a = json.loads(annotation.read_text())
            del a["beat_frames"], a["downbeat_frames"], a["key"]
            a["structure_sections"] = [dict(start_frame=0,end_frame=480000,label="intro"),
                                       dict(start_frame=480000,end_frame=960000,label=None)]
            annotation.write_text(json.dumps(a), encoding="utf-8")
            m["recordings"][0]["annotation_sha256"] = digest(annotation)
            manifest.write_text(json.dumps(m), encoding="utf-8")
            output["manifestSha256"] = digest(manifest)
            output["recordings"][0]["annotationSha256"] = digest(annotation)
            del output["recordings"][0]["rhythm"]
            output["recordings"][0]["musicProfile"]["Structure"] = [
                dict(StartFrame=0,EndFrame=480000,Kind=7),
                dict(StartFrame=480000,EndFrame=960000,Kind=7)]
            stats = score(manifest, output)
            structure = stats["structure_by_annotation_origin"]["synthetic"]
            self.assertEqual(structure["boundary_tolerances_ms"][500]["micro_f1"],1.)
            self.assertEqual(structure["semantic"]["coverage"],0.)
            self.assertIsNone(stats["beats"])
            self.assertFalse(stats["excluded_no_full_reference"])

    def test_mismatched_results_rejected(self):
        with TemporaryDirectory() as directory:
            manifest, _, output = self.fixture(directory)
            output["recordings"].append(output["recordings"][0])
            with self.assertRaisesRegex(ValueError, "duplicate"):
                score(manifest, output)


if __name__ == "__main__":
    unittest.main()
