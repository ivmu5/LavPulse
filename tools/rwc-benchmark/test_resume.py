"""Exercise the durable collector with an interrupted process and changed inputs."""

import json
from pathlib import Path
import signal
import subprocess
import sys
from tempfile import TemporaryDirectory
from time import monotonic, sleep
from zipfile import ZipFile

from test_report_modes import make_dataset


def load_report(path):
    with ZipFile(path) as report:
        all_names = report.namelist()
        manifest = json.loads(report.read("manifest.json"))
        details = [row["details"] for row in manifest["tracks"] if row["details"]]
        assert sorted(all_names) == sorted(details + ["manifest.json"])
    return manifest


def run(benchmark, root):
    audio, reference, reports, metadata = make_dataset(root)
    common = [*benchmark, str(audio), str(reference), str(reports), "--metadata", str(metadata),
              "--clip-reference-tail", "--report", "standard"]
    resume = [*common, "--resume", "RWC_resume"]
    checkpoint = reports / "RWC_resume" / ".checkpoint"
    marker = lambda name: checkpoint / (name + ".json")
    zip_path = reports / "RWC_resume.zip"
    measured = {}

    def invoke(args, expected_code=0):
        started = monotonic()
        result = subprocess.run(args, capture_output=True, text=True, timeout=120)
        assert result.returncode == expected_code, (result.returncode, result.stdout[-1600:], result.stderr[-1600:])
        return monotonic() - started, result.stderr

    # Kill the process once committed markers exist and before the run ZIP
    # has been written. Finish the same run with no manifest to recover from.
    with subprocess.Popen(resume, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL) as command:
        deadline = monotonic() + 30
        try:
            while not marker("RWC_C010").is_file():
                assert monotonic() < deadline and command.poll() is None, "Missing committed checkpoint"
                sleep(.005)
        finally:
            if command.poll() is None:
                command.kill()
    completed = set(checkpoint.glob("RWC_*.json"))
    assert 10 <= len(completed) < 328 and not zip_path.exists()
    old_marker_bytes = {p: p.read_bytes() for p in completed}
    measured["interrupted_warm_wall_seconds"], _ = invoke(resume)
    restored = load_report(zip_path)
    assert restored["successful"] == 328 and restored["resumedRecordings"] == len(completed)
    assert restored["analyzedRecordings"] == 328 - len(completed)
    assert all(p.read_bytes() == data for p, data in old_marker_bytes.items())
    assert not (checkpoint / "active.wav").exists()

    for i in range(3):
        # Alternate order to compare manifest/ZIP publication with all 328
        # analyses versus all 328 hash-verified checkpoint hits.
        def all_restored():
            elapsed, _ = invoke(resume)
            hit = load_report(zip_path)
            assert hit["resumedRecordings"] == 328 and hit["analyzedRecordings"] == 0
            assert hit["tracks"] == restored["tracks"]
            measured.setdefault("warm_wall_seconds", []).append(elapsed)

        def all_analyzed():
            elapsed, _ = invoke(common)
            clean_zip = max((p for p in reports.glob("RWC_*.zip") if p != zip_path), key=lambda p: p.stat().st_mtime_ns)
            fresh = load_report(clean_zip)
            measured.setdefault("fresh_wall_seconds", []).append(elapsed)
            assert fresh["aggregate"] == restored["aggregate"]
            assert fresh["matched"] == restored["matched"] == 328
            assert fresh["clippedReferences"] == restored["clippedReferences"] == 6
            assert all(a["id"] == b["id"] and a["sha256"] == b["sha256"] and a["scores"] == b["scores"]
                       for a, b in zip(restored["tracks"], fresh["tracks"], strict=True))

        for callback in ((all_analyzed, all_restored) if i % 2 == 0 else (all_restored, all_analyzed)):
            callback()

    (reports / "RWC_resume" / "RWC_C003.json").write_text("{}", encoding="utf-8")
    invalid = json.loads(marker("RWC_C004").read_text())
    invalid["Summary"] += " "
    marker("RWC_C004").write_text(json.dumps(invalid), encoding="utf-8")
    (reference / "RWC-G" / "RWC_G004.csv").write_text("t;beat\n.04;1\n.29;2\n.44;3\n", encoding="utf-8")
    with ZipFile(audio / "RWC-R.zip", "a") as changed:
        changed.comment = b"New archive identity; WAV bytes are unchanged"
    invoke(resume)
    repaired = load_report(zip_path)
    assert repaired["analyzedRecordings"] == 18 and repaired["resumedRecordings"] == 310
    changed_row = next(row for row in repaired["tracks"] if row["id"] == "RWC_G004")
    assert changed_row["annotationOriginalCount"] == 3
    assert repaired["aggregate"]["all"]["joint"]["at70ms"]["referenceCount"] == 657

    previous_zip = zip_path.read_bytes()
    _, error = invoke([*resume, "--report", "summary"], 2)
    assert "Checkpoint settings" in error and zip_path.read_bytes() == previous_zip
    _, error = invoke([*resume, "--resume", "other"], 2)
    assert "--resume" in error
    measured["cold_checkpoint_wall_seconds"], _ = invoke([*common, "--resume", "RWC_cold"])
    cold = load_report(reports / "RWC_cold.zip")
    assert cold["resumedRecordings"] == 0 and cold["analyzedRecordings"] == 328
    assert cold["aggregate"] == repaired["aggregate"]

    if sys.platform != "win32":
        cancel_args = [*common, "--resume", "RWC_cancel"]
        ready = reports / "RWC_cancel" / ".checkpoint" / "RWC_C010.json"
        with subprocess.Popen(cancel_args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                              stderr=subprocess.DEVNULL) as command:
            deadline = monotonic() + 30
            while not ready.is_file() and monotonic() < deadline and command.poll() is None:
                sleep(.005)
            if not ready.is_file():
                command.kill()
                raise AssertionError("Missing checkpoint before SIGINT")
            command.send_signal(signal.SIGINT)
            assert command.wait(timeout=30) == 130
        cancelled = load_report(reports / "RWC_cancel.zip")
        assert cancelled["cancelled"] and 10 <= cancelled["successful"] < 328
        invoke(cancel_args)
        recovered = load_report(reports / "RWC_cancel.zip")
        assert recovered["aggregate"] == repaired["aggregate"]
        assert recovered["resumedRecordings"] >= cancelled["successful"]
        measured["gracefully_cancelled_after"] = cancelled["successful"]
    print(json.dumps({"committed_before_kill": len(completed), "archive_or_report_invalidations": 18, **measured}, indent=2))


if __name__ == "__main__":
    with TemporaryDirectory(prefix="rwc-resume-test-") as temporary:
        run(sys.argv[1:], Path(temporary))
