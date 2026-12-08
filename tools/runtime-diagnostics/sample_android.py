"""Capture local, aggregate LavPulse app frame and memory samples through ADB."""
import argparse
import csv
import math
import re
import subprocess
import sys
import time
from pathlib import Path

PACKAGE = "com.laveyana.lavpulse.mixer"
MEMORY_GROUPS = (
    ("Java Heap", "java_heap_pss_kib"),
    ("Native Heap", "native_heap_pss_kib"),
    ("Graphics", "graphics_pss_kib"),
    ("Private Other", "private_other_pss_kib"),
)


def run_adb(*args):
    return subprocess.run(["adb", *args], check=True, text=True,
                          capture_output=True, timeout=20).stdout


def frame_durations(text, since_ns):
    """Deduplicate the recent gfxinfo windows by IntendedVsync and completion time."""
    columns = None
    frames = {}
    for row in csv.reader(text.splitlines()):
        if not row:
            continue
        if row[0] == "Flags":
            try:
                columns = tuple(row.index(name) for name in ("Flags", "IntendedVsync", "FrameCompleted"))
            except ValueError:
                columns = None
            continue
        if not columns or row[0].startswith("---"):
            columns = None
            continue
        try:
            flags, due, completed = (int(row[index]) for index in columns)
        except (ValueError, IndexError):
            continue
        if flags or not since_ns < due <= completed or completed == 2**63 - 1:
            continue
        frames[due, completed] = (completed - due) / 1e6
    return list(frames.values()), max((due for due, _ in frames), default=since_ns)


def quantile(data, p):
    return data[math.ceil(len(data) * p) - 1] if data else ""


def memory(text):
    match = re.search(r"TOTAL\s+PSS:\s+([0-9]+).*?TOTAL\s+RSS:\s+([0-9]+)", text)
    return match.groups() if match else ("", "")


def memory_groups(text):
    """Read the PSS column of Android's App Summary. Leave unavailable fields blank."""
    _, _, summary = text.partition("App Summary")
    values = []
    for label, _ in MEMORY_GROUPS:
        match = re.search(rf"^[ \t]*{re.escape(label)}:[ \t]+([0-9]+)", summary, re.MULTILINE)
        values.append(match.group(1) if match else "")
    return values


def capture(destination, duration, interval):
    run_adb("get-state")
    # Seed the high-water mark from the existing ring. Leave system counters intact.
    _, since = frame_durations(run_adb("shell", "dumpsys", "gfxinfo", PACKAGE, "framestats"), 0)
    start = time.monotonic()
    with Path(destination).open("x", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(("elapsed_s", "recent_frames", "app_p50_ms", "app_p95_ms", "app_p99_ms",
                         "highest_ms", "pss_kib", "rss_kib", *(column for _, column in MEMORY_GROUPS)))
        for target in range(interval, duration + 1, interval):
            time.sleep(max(0, start + target - time.monotonic()))
            frames, since = frame_durations(run_adb("shell", "dumpsys", "gfxinfo", PACKAGE, "framestats"), since)
            frames.sort()
            snapshot = run_adb("shell", "dumpsys", "meminfo", PACKAGE)
            pss, rss = memory(snapshot)
            writer.writerow((round(time.monotonic() - start, 2), len(frames),
                             *(quantile(frames, p) for p in (.50, .95, .99, 1)), pss, rss, *memory_groups(snapshot)))
            file.flush()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination")
    parser.add_argument("--minutes", type=int, choices=(10, 30, 60, 120), default=10)
    parser.add_argument("--interval-seconds", type=int, default=30)
    args = parser.parse_args()
    if not 10 <= args.interval_seconds <= args.minutes * 60:
        parser.error("Choose a sampling interval between ten seconds and the run duration.")
    try:
        capture(args.destination, args.minutes * 60, args.interval_seconds)
    except KeyboardInterrupt:
        return 130
    except (OSError, subprocess.SubprocessError) as exc:
        print(exc, file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
