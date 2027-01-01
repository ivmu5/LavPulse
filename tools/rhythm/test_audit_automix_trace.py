import contextlib
import csv
import hashlib
import io
import json
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

from audit_automix_trace import COLUMNS, COLUMNS_V2, COLUMNS_V5, PREFIX, REASONS, TRACE, audit, main


def fixture(row=None, counts_only=False, bad_count=False, bad_hash=False, rows=None, untraced_aligned=0, schema="1"):
    row = row or [1, 1, 10.25, "Aligned", 120000, 114000, 384000, 270000, 0, 1,
                  "False", 114000, 5, 0, 0, 120, 120, .985, "False", "False"]
    output = io.StringIO(newline="")
    writer = csv.writer(output)
    writer.writerow(COLUMNS_V5 if schema == "5" else COLUMNS_V2 if schema == "2" else COLUMNS)
    rows = rows if rows is not None else [row]
    writer.writerows(rows)
    aligned = sum(item[3] == "Aligned" for item in rows)
    configuration = {
        "sampleRateHz": "48000",
        PREFIX + "TraceSchema": schema,
        "maxBlockFrames": "1024",
        PREFIX + "CountsScope": "exporting-playback-session-lifetime",
        PREFIX + "AlignedStarted": str(aligned + untraced_aligned),
        PREFIX + "FallbackStarted": str(len(rows) - aligned),
        PREFIX + "TraceCount": str(len(rows)),
        PREFIX + "TraceClearedThrough": "0",
        PREFIX + "TraceRetained": str(len(rows)),
        **{PREFIX + "Reason." + reason: str(
            sum(reason == item[3] for item in rows) + (untraced_aligned if reason == "Aligned" else 0))
           for reason in REASONS},
    }
    if bad_count:
        configuration[PREFIX + "AlignedStarted"] = "2"
    entries = {"configuration.json": json.dumps(configuration).encode()}
    if not counts_only:
        entries[TRACE] = output.getvalue().encode()
    manifest = {"entries": [{"path": path, "bytes": len(data),
                            "sha256": hashlib.sha256(data).hexdigest() if not bad_hash else "bad"}
                           for path, data in entries.items()]}
    memory = io.BytesIO()
    with zipfile.ZipFile(memory, "w") as archive:
        for path, data in entries.items():
            archive.writestr(path, data)
        archive.writestr("manifest.json", json.dumps(manifest))
    return zipfile.ZipFile(memory)


class AuditAutomixTraceTests(unittest.TestCase):
    def test_master_tempo_nonunit_source_and_late_entry(self):
        row = [1, 1, 1.0, "Aligned", 192000, 169091, 384000, 198001, 96000, 1.1,
               "False", 169091, 7, 0, 0, 120, 120, .98, "False", "False",
               0, 0, "False", "True", 198000, 1.1, 1, 1, 1.1, "True",
               96000, "True", 1.1]
        with fixture(row, schema="5") as archive:
            self.assertEqual(audit(archive)["auditedTraceRows"], 1)
        wrong = row.copy()
        wrong[9] = 1.0
        with fixture(wrong, schema="5") as archive, self.assertRaisesRegex(ValueError, "planned geometry"):
            audit(archive)
        wrong = row.copy()
        wrong[8] = 0
        with fixture(wrong, schema="5") as archive, self.assertRaisesRegex(ValueError, "planned geometry"):
            audit(archive)

    def test_exact_aligned_tail(self):
        with fixture() as archive:
            result = audit(archive)
        self.assertEqual(result["auditedTraceRows"], 1)
        self.assertEqual(result["alignedStarted"], 1)
        self.assertFalse(result["completionEvidenceAvailable"])
        self.assertIsNone(result["windowSummaries"][0]["observedCompletions"])
        self.assertIsNone(result["windowSummaries"][0]["completedReplacedFrames"])

    def test_fallback_without_plan(self):
        row = [1, 1, 1.5, "MissingOrInvalidGrid", 120000, 120000, 384000, 264000, 0, 1, "False"] + [""] * 9
        with fixture(row) as archive:
            self.assertEqual(audit(archive)["fallbackStarted"], 1)

    def test_scoped_counts_without_trace(self):
        with fixture(counts_only=True) as archive:
            result = audit(archive)
        self.assertFalse(result["tracePresent"])
        self.assertEqual(result["retainedTraceRows"], 1)
        self.assertEqual(result["auditedTraceRows"], 0)
        self.assertEqual(result["windowSummaries"], [])

    def test_retained_window_statistics_exclude_rejected_plan_geometry(self):
        rows = [
            [1, 1, 12, "Aligned", 120000, 114000, 384000, 270000, 0, 1,
             "False", 114000, 5, 96, 240, 120, 120, .985, "False", "False"],
            [2, 2, 6, "MissingOrInvalidGrid", 192000, 192000, 384000, 192000, 0, 1,
             "False"] + [""] * 9,
            [3, 3, 3, "SuccessorNotReadyAtBoundary", 120000, 110000, 384000, 274000, 0, 1,
             "True", 114000, 5, 480, 960, 120, 120, .8, "False", "False"],
            [4, 4, 1, "UnsupportedOverlap", 0, 0, 384000, 384000, 0, 1,
             "False"] + [""] * 9,
        ]
        with fixture(rows=rows) as archive:
            result = audit(archive)
        zero, short, long = result["windowSummaries"]
        self.assertEqual(result["auditedTraceRows"], 4)
        self.assertEqual(zero["zeroOverlapStarts"], 1)
        self.assertEqual(short["configuredFadeMs"], 2500)
        self.assertEqual(short["auditedStarts"], 2)
        self.assertEqual(short["alignedStarted"], 1)
        self.assertEqual(short["fallbackStarted"], 1)
        self.assertEqual(short["waitedForAlignedSuccessorStarts"], 1)
        self.assertAlmostEqual(short["meanActualFadeMs"], 112000 / 48)
        self.assertAlmostEqual(short["alignedMeanOfPlanMeanPhaseErrorMs"], 2)
        self.assertAlmostEqual(short["alignedMaximumPlanPhaseErrorMs"], 5)
        self.assertEqual(long["configuredFadeMs"], 4000)
        self.assertEqual(long["fallbackStarted"], 1)
        self.assertIsNone(long["alignedMeanOfPlanMeanPhaseErrorMs"])
        self.assertIsNone(long["alignedMaximumPlanPhaseErrorMs"])

    def test_window_counts_do_not_include_untraced_lifetime_starts(self):
        row = [1, 6, 2, "Aligned", 120000, 114000, 384000, 270000, 0, 1,
               "False", 114000, 5, 0, 0, 120, 120, .985, "False", "False"]
        with fixture(row, untraced_aligned=5) as archive:
            result = audit(archive)
        self.assertEqual(result["alignedStarted"], 6)
        self.assertEqual(result["auditedTraceRows"], 1)
        self.assertEqual(result["windowSummaries"][0]["alignedStarted"], 1)

    def test_v2_distinguishes_clean_starved_and_pending_completions(self):
        rows = [
            [1, 1, 12, "Aligned", 120000, 114000, 384000, 270000, 0, 1,
             "False", 114000, 5, 96, 240, 120, 120, .985, "False", "False", 0, 0],
            [2, 2, 6, "MissingOrInvalidGrid", 120000, 120000, 384000, 264000, 0, 1,
             "False"] + [""] * 9 + [1536, 2],
            [3, 3, 1, "Aligned", 120000, 114000, 384000, 270000, 0, 1,
             "False", 114000, 5, 0, 0, 120, 120, .985, "False", "False", "", ""],
        ]
        with fixture(rows=rows, schema="2") as archive:
            result = audit(archive)
        summary = result["windowSummaries"][0]
        self.assertEqual(result["traceSchema"], "2")
        self.assertTrue(result["completionEvidenceAvailable"])
        self.assertEqual(summary["auditedStarts"], 3)
        self.assertEqual(summary["observedCompletions"], 2)
        self.assertEqual(summary["completionNotObservedStarts"], 1)
        self.assertEqual(summary["completedWithSubstitutedPcm"], 1)
        self.assertEqual(summary["completedReplacedFrames"], 1536)
        self.assertEqual(summary["completedStarvedReads"], 2)
        self.assertAlmostEqual(summary["completedReplacedMs"], 32)

    def test_v2_unobserved_completion_does_not_invent_zero_gaps(self):
        row = [1, 1, 1, "MissingOrInvalidGrid", 120000, 120000, 384000, 264000, 0, 1,
               "False"] + [""] * 11
        with fixture(row, schema="2") as archive:
            summary = audit(archive)["windowSummaries"][0]
        self.assertEqual(summary["observedCompletions"], 0)
        self.assertEqual(summary["completionNotObservedStarts"], 1)
        self.assertIsNone(summary["completedReplacedFrames"])
        self.assertIsNone(summary["completedWithSubstitutedPcm"])
        with fixture(row, counts_only=True, schema="2") as archive:
            result = audit(archive)
        self.assertFalse(result["completionEvidenceAvailable"])
        self.assertEqual(result["windowSummaries"], [])

    def test_v2_rejects_partial_or_impossible_completion(self):
        row = [1, 1, 1, "MissingOrInvalidGrid", 120000, 120000, 384000, 264000, 0, 1,
               "False"] + [""] * 9
        for fields, error in (([0, ""], "partial completion"), (["", 1], "partial completion"),
                              ([0, 1], "inconsistent completed"), ([1025, 1], "inconsistent completed"),
                              ([4, 5], "inconsistent completed"), ([-1, 0], "negative count")):
            with self.subTest(fields=fields):
                with fixture(row + fields, schema="2") as archive, self.assertRaisesRegex(ValueError, error):
                    audit(archive)

    def test_v2_zero_overlap_cannot_contain_fade_gaps(self):
        row = [1, 1, 1, "UnsupportedOverlap", 0, 0, 384000, 384000, 0, 1,
               "False"] + [""] * 9
        with fixture(row + [0, 0], schema="2") as archive:
            self.assertEqual(audit(archive)["windowSummaries"][0]["observedCompletions"], 1)
        with fixture(row + [1024, 1], schema="2") as archive, self.assertRaisesRegex(ValueError, "zero-overlap"):
            audit(archive)

    def test_detect_fallback_beyond_outgoing_tail(self):
        row = [1, 1, 2, "MissingOrInvalidGrid", 120000, 120000, 384000, 264001, 0, 1,
               "False"] + [""] * 9
        with fixture(row) as archive, self.assertRaisesRegex(ValueError, "exceeds outgoing tail"):
            audit(archive)

    def test_detect_phase_gate_violation(self):
        row = [1, 1, 2, "Aligned", 120000, 114000, 384000, 270000, 0, 1,
               "False", 114000, 5, 1, 5000, 120, 120, .985, "False", "False"]
        with fixture(row) as archive, self.assertRaisesRegex(ValueError, "phase evidence"):
            audit(archive)

    def test_detect_aligned_geometry_mismatch(self):
        row = [1, 1, 2, "Aligned", 120000, 113999, 384000, 270000, 0, 1,
               "False", 114000, 5, 0, 0, 120, 120, .985, "False", "False"]
        with fixture(row) as archive, self.assertRaisesRegex(ValueError, "exact planned tail"):
            audit(archive)

    def test_detect_tampered_inventory(self):
        with fixture(bad_hash=True) as archive, self.assertRaisesRegex(ValueError, "manifest mismatch"):
            audit(archive)

    def test_detect_inconsistent_counts(self):
        with fixture(bad_count=True) as archive, self.assertRaisesRegex(ValueError, "inconsistent outcome"):
            audit(archive)

    def test_cli_reports_missing_schema_without_traceback(self):
        with tempfile.TemporaryDirectory() as directory:
            path = directory + "/historical.zip"
            config = b"{}"
            manifest = {"entries": [{"path": "configuration.json", "bytes": len(config),
                                     "sha256": hashlib.sha256(config).hexdigest()}]}
            with zipfile.ZipFile(path, "w") as archive:
                archive.writestr("configuration.json", config)
                archive.writestr("manifest.json", json.dumps(manifest))
            error = io.StringIO()
            with patch.object(sys, "argv", ["audit_automix_trace.py", path]), contextlib.redirect_stderr(error):
                with self.assertRaises(SystemExit) as result:
                    main()
            self.assertEqual(result.exception.code, 2)
            self.assertIn("unsupported or absent automix trace schema", error.getvalue())
            self.assertNotIn("Traceback", error.getvalue())


if __name__ == "__main__":
    unittest.main()
