import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from baseline_corpus import digest, inventory, plan, read_manifest, validate


def row(identifier, group, part="dev", content="a", **overrides):
    record = dict(id=identifier, group=group, split=part, genre="dnb",
                  annotation_origin="independent", dataset="test", source="fixture",
                  rights_basis="synthetic test metadata", audio_path="test.wav",
                  annotation_path="test.json", audio_sha256=hashlib.sha256(content.encode()).hexdigest(),
                  annotation_sha256="b" * 64, labels=["beats"], previously_exposed=False)
    return dict(record, **overrides)


def document(*rows):
    return dict(schema=1, corpus_version="test", source_revision="c" * 40, recordings=list(rows))


class BaselineCorpusTests(unittest.TestCase):
    def test_inventory_and_empty_template_do_not_claim_readiness(self):
        self.assertEqual(inventory(validate(document()))["recordings"], 0)
        rows = validate(document(row("a", "g"), row("b", "h", "holdout", "b")))
        result = inventory(rows)
        self.assertEqual(result["groups"]["holdout"], 1)
        self.assertEqual(result["holdout_labels"], {"beats": 1})
        self.assertIn("jazz", result["missing_genres"])

    def test_related_and_duplicate_audio_cannot_cross_splits(self):
        with self.assertRaisesRegex(ValueError, "group crosses splits"):
            validate(document(row("a", "g"), row("b", "g", "train", "b")))
        with self.assertRaisesRegex(ValueError, "identical audio"):
            validate(document(row("a", "g"), row("b", "h", "train")))
        with self.assertRaisesRegex(ValueError, "duplicate id"):
            validate(document(row("a", "g"), row("a", "g")))
        with self.assertRaisesRegex(ValueError, "identical audio"):
            validate(document(row("a", "g"), row("b", "g")))
        self.assertEqual(len(validate(document(row("a", "g"), row("b", "g", content="b")))), 2)

    def test_holdout_provenance_and_previous_exposure(self):
        for overrides in ({"previously_exposed": True}, {"annotation_origin": "manual-taps"},
                          {"annotation_origin": "unknown"}, {"genre": "synthetic"}):
            with self.subTest(overrides=overrides), self.assertRaisesRegex(ValueError, "holdout"):
                validate(document(row("a", "g", "holdout", **overrides)))
        previous = document(row("other", "previous"))
        with self.assertRaisesRegex(ValueError, "holdout"):
            validate(document(row("a", "g", "holdout")), [previous])
        with self.assertRaisesRegex(ValueError, "holdout"):
            validate(document(row("a", "previous", "holdout", "b")), [previous])

    def test_plan_verifies_selected_artifacts_and_excludes_holdout(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "test.wav").write_bytes(b"fixture")
            (root / "test.json").write_text("{}", encoding="utf-8")
            m = document(row("a", "g", audio_sha256=digest(root / "test.wav"),
                             annotation_sha256=digest(root / "test.json")),
                         row("h", "h", "holdout", "different", audio_path="unopened.wav"))
            path = root / "manifest.json"
            path.write_text(json.dumps(m), encoding="utf-8")
            run = plan(path, m, validate(m), "dev", digest(path))
            self.assertEqual([r["id"] for r in run["recordings"]], ["a"])
            self.assertEqual(run["manifestSha256"], digest(path))
            with self.assertRaisesRegex(ValueError, "holdout"):
                plan(path, m, validate(m), "holdout", digest(path))
            (root / "test.wav").write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                plan(path, m, validate(m), "dev", digest(path))

    def test_invalid_schema_hash_or_labels(self):
        for field, value in (("audio_sha256", "short"), ("labels", ["beats", "beats"]),
                             ("labels", [1]), ("previously_exposed", 0), ("genre", "other")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                validate(document(row("a", "g", **{field: value})))
        with self.assertRaises(ValueError):
            validate(dict(document(), schema=True))
        with TemporaryDirectory() as directory:
            path = Path(directory) / "manifest.json"
            path.write_text('{"schema":1,"schema":2}', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "duplicate JSON key"):
                read_manifest(path)


if __name__ == "__main__":
    unittest.main()
