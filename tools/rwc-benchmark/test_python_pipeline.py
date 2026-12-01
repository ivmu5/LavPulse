"""Round-trip native resumed Full output with the declarative Python readers."""

import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from time import monotonic, sleep
from zipfile import ZipFile, ZIP_DEFLATED

import numpy as np

from test_report_modes import make_dataset

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "rhythm"))
from rwc_convert import convert
from rwc_study.cache import read_cache, track_arrays
from rwc_study.prepare import prepare
from rwc_study.replay import verify
from rwc_summary import compare, load_manifest, observations


def split_archive(path, first, last):
    with ZipFile(path) as original, ZipFile(first, "w", ZIP_DEFLATED) as a, ZipFile(last, "w", ZIP_DEFLATED) as b:
        for i, member in enumerate(original.namelist()):
            part = b if i % 2 == 0 or member == "manifest.json" else a
            part.writestr("split/" + member, original.read(member))


def run(benchmark, root):
    audio, refs, output, metadata = make_dataset(root, pulse_tracks={"RWC_C001", "RWC_G004", "RWC_P010"})
    common = [*benchmark, str(audio), str(refs), str(output), "--metadata", str(metadata),
              "--report", "full", "--clip-reference-tail"]
    resumed = [*common, "--resume", "named_rwc"]
    report = output / "named_rwc.zip"
    directory = output / "named_rwc" / ".checkpoint"
    with subprocess.Popen(resumed, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as command:
        deadline = monotonic() + 30
        try:
            while not (directory / "RWC_C003.json").exists():
                assert monotonic() < deadline and command.poll() is None, "Missing committed control points"
                sleep(.005)
        finally:
            if command.poll() is None:
                command.kill()
    committed = len(list(directory.glob("RWC_*.json")))
    assert 3 <= committed < 328 and not report.exists()

    for args in (resumed, common):
        run = subprocess.run(args, capture_output=True, text=True, timeout=120)
        assert run.returncode == 0, (run.stdout[-1600:], run.stderr[-1600:])
    fresh = next(output.glob("RWC_*.zip"))
    named, numbered = load_manifest(report), load_manifest(fresh)
    assert named["resumedRecordings"] == committed and named["successful"] == 328
    assert named["aggregate"] == numbered["aggregate"]
    assert named["tracks"][0]["details"] == "RWC_C001.json" and numbered["tracks"][0]["details"] == "0000.json"
    assert named["aggregate"]["all"]["joint"]["at70ms"]["hits"] > 0

    first, last = root / "named_1.zip", root / "named_2.zip"
    split_archive(report, first, last)
    assert load_manifest([first, last]) == named
    standard, summary = root / "standard.zip", root / "summary.zip"
    convert([first, last], standard, "standard")
    convert([last], summary, "summary")
    assert load_manifest(summary)["aggregate"] == named["aggregate"]
    left, _ = observations(numbered, "joint")
    right, _ = observations(load_manifest(standard), "joint")
    pairing = compare(numbered, named, left, right)
    assert pairing["paired_tracks"] == 328 and pairing["timing_pairs"] == 0
    assert all(value["macro_delta_f1"] == 0 for value in pairing["quality_deltas"].values())

    numbered_data, named_data, standard_data, summary_data = (root / label for label in ("old", "new", "thin", "meta"))
    prepare([fresh], numbered_data)
    prepare([last, first], named_data, resume=True, compressed=True)
    prepare([first, last], named_data, resume=True, compressed=True)
    prepare([standard], standard_data)
    prepare([summary], summary_data)
    assert verify(numbered_data) == verify(named_data) == verify(standard_data)
    old, source = read_cache(numbered_data)
    new, target = read_cache(named_data)
    meta, no_arrays = read_cache(summary_data)
    assert len(meta["tracks"]) == 328 and not list(no_arrays.glob("*.npz"))
    for a, b in zip(old["tracks"], new["tracks"], strict=True):
        assert a["summary"]["sha256"] == b["summary"]["sha256"] and a["summary"]["id"] == b["summary"]["id"]
        with track_arrays(source, a["summary"]) as clean, track_arrays(target, b["summary"]) as recovered:
            assert clean.files == recovered.files
            for key in clean.files:
                assert clean[key].dtype == recovered[key].dtype
                np.testing.assert_array_equal(clean[key], recovered[key], err_msg=key)
    replay = verify(named_data)
    print(json.dumps({"committed_before_kill": committed, "full_report_replays": replay["comparisons"],
                      "paired_scores": pairing["paired_tracks"], "identical_numeric_records": 328}, indent=2))


if __name__ == "__main__":
    with TemporaryDirectory(prefix="rwc-pipeline-") as temporary:
        run(sys.argv[1:], Path(temporary))
