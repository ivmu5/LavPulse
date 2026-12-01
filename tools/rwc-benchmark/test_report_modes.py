"""Synthetic end-to-end test. Give the already built benchmark command as arguments."""
from io import BytesIO
import json
from math import exp, sin, tau
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import wave
from zipfile import ZipFile
from array import array


def make_dataset(root, *, pulse_tracks=()):
    collections = {"C": 61, "G": 102, "J": 50, "P": 100, "R": 15}
    audio, reference, reports = (root/name for name in ("audio", "refs", "reports"))
    for d in (audio, reference, reports):
        d.mkdir()
    metadata = root/"metadata.csv"
    ids = []
    for group, count in collections.items():
        folder = reference/("RWC-"+group)
        folder.mkdir()
        with ZipFile(audio/("RWC-"+group+".zip"), "w") as z:
            for i in range(1, count+1):
                name = f"RWC_{group}{i:03d}"
                ids.append(name)
                samples = BytesIO()
                with wave.open(samples, "wb") as stream:
                    stream.setparams((2, 2, 44100, 0, "NONE", ""))
                    if name in pulse_tracks:
                        stream.writeframes(click_pcm())
                    else:
                        stream.writeframes(bytes(44100//2 * 4))
                z.writestr("nested/"+name+".wav", samples.getvalue())
                if name in pulse_tracks:
                    annotation = "t;beat\n" + "".join(f"{.125 + beat / 2};{1 + beat % 4}\n" for beat in range(32))
                else:
                    annotation = "t;beat\n.05;1\n.3;2\n"
                    if i == 1 and group in "CGP":
                        annotation += ".5;3\n.8;4\n"
                (folder/(name+".csv")).write_text(annotation, encoding="utf-8")
    metadata.write_text("RWCID;Title\n"+"\n".join(name+";Test" for name in ids)+"\n", encoding="utf-8")
    return audio, reference, reports, metadata


def click_pcm():
    rate = 44100
    click = array("h")
    for i in range(rate // 10):
        value = round(24000 * exp(-i / 990) * sin(tau * i * (65 / rate)))
        click.extend((value, value))
    if sys.byteorder != "little":
        click.byteswap()
    return bytes(round(.125 * rate) * 4) + (click.tobytes() + bytes((rate // 2 - rate // 10) * 4)) * 32


def run(benchmark, root):
    audio, reference, reports, metadata = make_dataset(root)
    case_results = []
    subprocess.run([*benchmark, "--self-test"], check=True)
    for mode, clip in (("summary", False), ("summary", True), ("standard", True), ("full", True)):
        output = reports/(mode+("-clipped" if clip else ""))
        args = [*benchmark, str(audio), str(reference), str(output), "--metadata", str(metadata), "--report", mode]
        if clip:
            args.append("--clip-reference-tail")
        result = subprocess.run(args, capture_output=True, text=True)
        if result.returncode != 0:
            raise AssertionError(result.stdout[-1000:] + "\n" + result.stderr[-1000:])
        with ZipFile(next(output.glob("*.zip"))) as z:
            manifest = json.loads(z.read("manifest.json"))
            assert manifest["expectedWorks"] == 315 and manifest["expectedRecordings"] == 328
            assert manifest["successful"] == 328 and len(manifest["unprocessedRecordings"]) == 0
            assert manifest["annotationDomain"] == ("clip-tail" if clip else "strict")
            assert manifest["matched"] == (328 if clip else 325) and manifest["clippedReferences"] == (6 if clip else 0)
            assert manifest["reportMode"] == mode and manifest["expectedIdsVerified"]
            assert manifest["aggregate"]["all"]["joint"]["at20ms"]["tracks"] == manifest["matched"]
            if mode == "summary":
                assert z.namelist() == ["manifest.json"]
            else:
                item = manifest["tracks"][0]["details"]
                detail = json.loads(z.read(item))
                assert detail["trace"] is not None if mode == "full" else detail["trace"] is None
            case_results.append(manifest["aggregate"])
    assert case_results[1] == case_results[2] == case_results[3]
    print("All 328 recordings exited successfully in four report and reference modes.")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="rwc-mode-test-") as tmp:
        run(sys.argv[1:], Path(tmp))
