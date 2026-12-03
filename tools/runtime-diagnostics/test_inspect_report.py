import contextlib
import hashlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

from inspect_report import Report, compare, print_context, summarize, trace_operation, write_dataset

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "rhythm-traces"))
from trace_blocks import write_csv


TRACK = "a" * 64
TRACE = "tracks/01-test/diagnostics/audit-flux.lptr"


def record(name, ticks, **fields):
    return {"event": name, "category": "Analysis", "session": "same-session",
            "utc": f"2026-01-01T00:00:{ticks:02d}Z", "elapsedTicks": ticks, "clockFrequency": 1, **fields}


def archive(records, evidence=None, damage=False):
    data = b"".join(json.dumps(row).encode() + b"\n" for row in records)
    entries = {"events/Analysis.jsonl": data, "environment.json": b"{}", "configuration.json": b"{}",
               "summary.md": b"# Test"}
    if evidence is not None:
        entries["analyzer/track-report.zip"] = evidence
    manifest = {"format": "LavPulse.Diagnostics", "schemaVersion": 2, "records": len(records), "entries": [
        {"path": name, "records": len(records) if name.endswith(".jsonl") else 0,
         "bytes": len(contents), "sha256": hashlib.sha256(contents).hexdigest()} for name, contents in entries.items()
    ]}
    if damage:
        entries["summary.md"] = b"# Fake"
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w") as package:
        for name, content in entries.items():
            package.writestr(name, content)
        package.writestr("manifest.json", json.dumps(manifest))
    return zipfile.ZipFile(stream)


def evidence():
    table = io.BytesIO()
    write_csv(io.StringIO("frame,flux\n0,1.25\n480,0.5\n"), table, ("i64", "f32"), (0, 0, 480), block_bytes=4)
    nested = io.BytesIO()
    with zipfile.ZipFile(nested, "w") as bundle:
        bundle.writestr(TRACE, table.getvalue())
        bundle.writestr("tracks/01-test/diagnostics/rhythm-summary.json", json.dumps(
            {"schemaVersion": 1, "track": TRACK, "analyzerVersion": "1.2+abcd", "bpm": 120,
             "confidence": .9, "outcome": "grid", "audioFrames": 480000}))
    return nested.getvalue()


class DiagnosticReportTests(unittest.TestCase):
    def test_hash_inventory_and_redacted_summary(self):
        rows = [record("analysis.rhythm", 2, track=TRACK, value=86, secondary=.4, detail="1.1"),
                record("analysis.tempo-disagreement", 3, severity="Anomaly", detail="private-original.mp3")]
        with archive(rows) as package:
            report = Report(package)
            report.verify()
            _, issues, _, tracks = summarize(report)
            self.assertEqual(issues[("Anomaly", "analysis.tempo-disagreement", "")], 1)
            self.assertEqual(tracks[TRACK, "journal"][2], 86)
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                print_context(report, "analysis.tempo-disagreement")
            self.assertIn("analysis.rhythm", output.getvalue())
            self.assertNotIn("private-original", output.getvalue())
        with archive(rows, damage=True) as package:
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                Report(package).verify()

    def test_comparison_and_legacy_crc(self):
        first = io.BytesIO()
        with zipfile.ZipFile(first, "w") as legacy:
            legacy.writestr("manifest.txt", "LavPulse diagnostic events v1\n")
            legacy.writestr("Analysis.jsonl", json.dumps(record("analysis.rhythm", 1, track=TRACK, value=86, detail="1.0")) + "\n")
        with zipfile.ZipFile(first) as legacy, archive(
                [record("analysis.rhythm", 2, track=TRACK, value=172, detail="1.1")]) as updated:
            report = Report(legacy)
            report.verify()
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                compare(report, Report(updated))
            self.assertIn("Matched tracks: 1", output.getvalue())
            self.assertIn("86.0 -> 172.0", output.getvalue())

    def test_nested_trace_and_streamed_dataset(self):
        with tempfile.TemporaryDirectory() as directory, archive([], evidence()) as package:
            path = Path(directory)
            report = Report(package)
            report.verify()
            trace_operation(report, TRACE, path / "decoded.csv")
            self.assertEqual((path / "decoded.csv").read_text(), "frame,flux\n0,1.25\n480,0.5\n")
            write_dataset(report, path / "dataset.jsonl")
            row = json.loads((path / "dataset.jsonl").read_text())
            self.assertEqual((row["origin"], row["track"], row["analyzerVersion"], row["bpm"]),
                             ("research", TRACK, "1.2+abcd", 120.0))
            with self.assertRaises(FileExistsError):
                write_dataset(report, path / "dataset.jsonl")

    def test_oversized_records_are_rejected(self):
        with archive([record("analysis", 1, detail="x" * 70000)]) as package:
            with self.assertRaisesRegex(ValueError, "oversized JSONL"):
                Report(package).verify()
            with self.assertRaisesRegex(ValueError, "oversized JSONL"):
                list(Report(package).records())


if __name__ == "__main__":
    unittest.main()
