#!/usr/bin/env python3
"""Read LavPulse diagnostic archives locally. Large entries are read as streams."""
import argparse
from collections import Counter
from contextlib import contextmanager
import hashlib
import json
import math
from pathlib import Path, PurePosixPath
import re
import shutil
import sys
import tempfile
import zipfile


CHUNK = 128 * 1024
MAX_LINE = 64 * 1024
GROUP_LIMIT = 512
TRACK_LIMIT = 4096
REPORT_FORMAT = "LavPulse.Diagnostics"
EVIDENCE = "analyzer/track-report.zip"
TRACK_ID = re.compile(r"(?:[a-fA-F0-9]{32}|[a-fA-F0-9]{64})\Z")
CODE = re.compile(r"[A-Za-z0-9_.+-]{1,100}\Z")
PERFORMANCE = {
    "frames.update": ("managedUpdatesFps", "p95Ms", "p99Ms", "p999Ms", "spectrumMeanDrawMs"),
    "render.timing": ("p95Ms", "p99Ms", "p999Ms", "lateBlocks", "pcmStarvedReads"),
    "analysis.timing": ("totalMs", "audioSecondsPerSecond"),
    "system.memory": ("workingSetBytes", "heapBytes"),
}


def read_bytes(archive, name, limit):
    with archive.open(name) as stream:
        data = stream.read(limit + 1)
    if len(data) > limit:
        raise ValueError(f"{name} exceeds {limit} bytes")
    return data


def safe_code(value):
    return value if isinstance(value, str) and CODE.fullmatch(value) else "unknown"


def number(value):
    try:
        return float(value) if type(value) in (float, int) and math.isfinite(value) else None
    except OverflowError:
        return None


def normalize_track(value):
    return value.lower() if isinstance(value, str) and TRACK_ID.fullmatch(value) else None


def parse_record(data, name):
    if len(data) > MAX_LINE:
        raise ValueError(f"oversized JSONL record: {name}")
    value = json.loads(data)
    if not isinstance(value, dict) or not isinstance(value.get("event"), str):
        raise ValueError(f"invalid JSONL record: {name}")
    return value


@contextmanager
def new_output(destination, newline=None):
    path = Path(destination)
    output = path.open("x", encoding="utf-8", newline=newline)
    try:
        with output:
            yield output
    except BaseException:
        path.unlink(missing_ok=True)
        raise


class Report:
    def __init__(self, archive):
        self.archive = archive
        self.names = set(archive.namelist())
        if len(self.names) != len(archive.infolist()):
            raise ValueError("archive contains duplicate entry names")
        for name in self.names:
            path = PurePosixPath(name)
            if path.is_absolute() or ".." in path.parts or "\\" in name:
                raise ValueError("archive contains an invalid entry path")
        self.manifest = None
        if "manifest.json" in self.names:
            manifest = json.loads(read_bytes(archive, "manifest.json", 1024 * 1024))
            if not isinstance(manifest, dict) or manifest.get("format") != REPORT_FORMAT or manifest.get("schemaVersion") != 2:
                raise ValueError("unsupported diagnostic archive manifest")
            self.manifest = manifest
            self.kind = "diagnostics-v2"
            self.events = sorted(name for name in self.names if name.startswith("events/") and name.endswith(".jsonl"))
            if not {"environment.json", "configuration.json", "summary.md"} <= self.names:
                raise ValueError("archive metadata entries are missing")
        elif "manifest.txt" in self.names:
            if not read_bytes(archive, "manifest.txt", 64 * 1024).startswith(b"LavPulse diagnostic events v1"):
                raise ValueError("unsupported legacy manifest")
            self.kind = "diagnostics-v1"
            self.events = sorted(name for name in self.names if "/" not in name and name.endswith(".jsonl"))
        elif any(name.startswith("tracks/") for name in self.names) or "full-report.txt" in self.names:
            self.kind = "track-report"
            self.events = []
        else:
            raise ValueError("unrecognized LavPulse report")

    def verify(self):
        if self.manifest is None:
            bad = self.archive.testzip()
            if bad is not None:
                raise ValueError(f"ZIP CRC mismatch: {bad}")
            return

        entries = self.manifest.get("entries")
        if not isinstance(entries, list):
            raise ValueError("missing manifest entry list")
        declared = set()
        total_records = 0
        for entry in entries:
            if not isinstance(entry, dict):
                raise ValueError("invalid manifest entry")
            name = entry.get("path")
            if not isinstance(name, str) or name in declared or name == "manifest.json" or name not in self.names:
                raise ValueError("manifest entry is duplicated or missing")
            declared.add(name)
            info = self.archive.getinfo(name)
            if entry.get("bytes") != info.file_size:
                raise ValueError(f"entry length mismatch: {name}")
            check = hashlib.sha256()
            lines = 0
            with self.archive.open(info) as stream:
                if name in self.events:
                    while row := stream.readline(MAX_LINE + 1):
                        parse_record(row, name)
                        if not row.endswith(b"\n"):
                            raise ValueError(f"unterminated JSONL record: {name}")
                        check.update(row)
                        lines += 1
                else:
                    for block in iter(lambda: stream.read(CHUNK), b""):
                        check.update(block)
            if check.hexdigest() != entry.get("sha256"):
                raise ValueError(f"SHA-256 mismatch: {name}")
            if name in self.events and lines != entry.get("records"):
                raise ValueError(f"event count mismatch: {name}")
            total_records += lines

        if declared != self.names - {"manifest.json"} or total_records != self.manifest.get("records"):
            raise ValueError("manifest inventory or total event count mismatch")

    def records(self):
        for name in self.events:
            with self.archive.open(name) as stream:
                while data := stream.readline(MAX_LINE + 1):
                    yield parse_record(data, name)


def bounded_count(counts, key):
    if key in counts or len(counts) < GROUP_LIMIT:
        counts[key] += 1
    else:
        counts["other"] += 1


def summarize(report):
    counts, issues = Counter(), Counter()
    measures = {}
    tracks = {}
    for entry in report.records():
        category = safe_code(entry.get("category"))
        code = safe_code(entry.get("event"))
        bounded_count(counts, category)
        severity = entry.get("severity") or ("Error" if category == "Error" else "Information")
        if severity in ("Error", "Critical", "Warning", "Anomaly"):
            failure = entry.get("failure")
            failure = failure if isinstance(failure, list) else []
            kind = safe_code(failure[0].get("type")) if failure and isinstance(failure[0], dict) else ""
            bounded_count(issues, (severity, code, kind))
        metrics = entry.get("metrics")
        metrics = metrics if isinstance(metrics, dict) else {}
        for key in PERFORMANCE.get(code, ()):
            if (value := number(metrics.get(key))) is None:
                continue
            count, mean = measures.get((code, key), (0, 0.0))
            measures[code, key] = count + 1, mean + (value - mean) / (count + 1)
        if code != "analysis.rhythm" or (track := normalize_track(entry.get("track"))) is None:
            continue
        key = (track, "journal")
        if key in tracks or len(tracks) < TRACK_LIMIT:
            previous = tracks.get(key)
            utc = str(entry.get("utc", ""))
            if previous is None or utc > previous[0]:
                tracks[key] = utc, safe_code(entry.get("detail")), number(entry.get("value")), number(entry.get("secondary"))
    for row in research_summaries(report):
        key = (row["track"], "research")
        if key in tracks or len(tracks) < TRACK_LIMIT:
            tracks[key] = "", row["analyzerVersion"], row["bpm"], row["confidence"]
    return counts, issues, measures, tracks


def print_summary(label, report):
    counts, issues, measures, tracks = summarize(report)
    print(f"{label} [{report.kind}]: {sum(counts.values())} journal records")
    if report.manifest:
        print(f"  Discarded by exporting process: {report.manifest.get('droppedRecords', '?')}")
    if counts:
        print("  Categories:", ", ".join(f"{key}={value}" for key, value in counts.most_common(12)))
    for key, count in issues.most_common(12):
        if isinstance(key, tuple):
            severity, code, kind = key
            print(f"  {count:5d}  {severity:<8} {code} {kind}".rstrip())
    for (event, name), (count, mean) in sorted(measures.items()):
        print(f"  {event}.{name}: mean {mean:.3f} over {count} reported samples")
    print(f"  Tracks with an exported rhythm identifier: {len(tracks)}")
    if EVIDENCE in report.names or report.kind == "track-report":
        print("  Track research archive available (use traces or trace-csv)")


def compare(baseline, candidate):
    _, before, base_perf, base_tracks = summarize(baseline)
    _, after, new_perf, new_tracks = summarize(candidate)
    print("Issue count changes")
    changes = [(after[key] - before[key], key) for key in before.keys() | after.keys() if before[key] != after[key]]
    for delta, key in sorted(changes, key=lambda val: (-abs(val[0]), str(val[1])))[:20]:
        print(f"  {delta:+d}  {key}")
    print("Reported performance means")
    for event, name in sorted(base_perf.keys() & new_perf.keys()):
        count_a, a = base_perf[event, name]
        count_b, b = new_perf[event, name]
        lower_is_better = name.endswith(("Ms", "Bytes"))
        warning = min(count_a, count_b) >= 8 and (
            lower_is_better and a > 0 and b >= 1.2 * a or
            not lower_is_better and name in ("managedUpdatesFps", "audioSecondsPerSecond") and b <= .8 * a and a > 0
        )
        print(f"  {event}.{name}: {a:.3f} -> {b:.3f} (n={count_a}/{count_b})" + (" [review delta]" if warning else ""))
    common = base_tracks.keys() & new_tracks.keys()
    print(f"Matched tracks: {len({key[0] for key in common})}. These are exported identifiers.")
    changes = []
    for key in common:
        _, version_a, bpm_a, confidence_a = base_tracks[key]
        _, version_b, bpm_b, confidence_b = new_tracks[key]
        if (version_a, bpm_a, confidence_a) != (version_b, bpm_b, confidence_b):
            changes.append((*key, version_a, version_b, bpm_a, bpm_b, confidence_a, confidence_b))
    for track, origin, v1, v2, bpm_a, bpm_b, confidence_a, confidence_b in sorted(changes)[:30]:
        print(f"  {track[:12]} [{origin}] {v1} -> {v2}  BPM {bpm_a} -> {bpm_b}; confidence {confidence_a} -> {confidence_b}")


def print_context(report, name):
    anchor = None
    for entry in report.records():
        if entry.get("event") == name and (anchor is None or str(entry["utc"]) > str(anchor["utc"])):
            anchor = entry
    if anchor is None:
        raise ValueError("requested event not present")
    ticks, frequency = number(anchor.get("elapsedTicks")), number(anchor.get("clockFrequency"))
    if ticks is None or frequency is None or frequency <= 0:
        raise ValueError("event contains no monotonic time scale")
    context = []
    for entry in report.records():
        if entry.get("session") != anchor.get("session"):
            continue
        if (stamp := number(entry.get("elapsedTicks"))) is None:
            continue
        seconds = (stamp - ticks) / frequency
        if abs(seconds) > 30:
            continue
        context.append((seconds, safe_code(entry.get("category")), safe_code(entry.get("event"))))
        if len(context) > 60:
            context.pop(max(range(len(context)), key=lambda index: abs(context[index][0])))
    for seconds, category, event in sorted(context):
        print(f"{seconds:+8.3f}s  {category:<10} {event}")


def write_dataset(report, path):
    with new_output(path) as output:
        for entry in report.records():
            track = normalize_track(entry.get("track"))
            if entry.get("event") != "analysis.rhythm" or track is None:
                continue
            row = {"track": track, "origin": "journal", "analyzerVersion": safe_code(entry.get("detail")),
                   "bpm": number(entry.get("value")), "confidence": number(entry.get("secondary"))}
            output.write(json.dumps(row, ensure_ascii=False) + "\n")
        for row in research_summaries(report):
            output.write(json.dumps(row) + "\n")


def trace_names(archive):
    return sorted(name for name in archive.namelist() if name.startswith("tracks/") and name.endswith(".lptr"))


@contextmanager
def research_archive(report):
    if EVIDENCE not in report.names:
        yield report.archive
        return
    with tempfile.TemporaryFile() as staging, report.archive.open(EVIDENCE) as source:
        shutil.copyfileobj(source, staging, CHUNK)
        with zipfile.ZipFile(staging) as evidence:
            yield evidence


def research_summaries(report):
    with research_archive(report) as archive:
        for name in archive.namelist():
            if not name.startswith("tracks/") or not name.endswith("/diagnostics/rhythm-summary.json"):
                continue
            summary = json.loads(read_bytes(archive, name, MAX_LINE))
            if not isinstance(summary, dict) or summary.get("schemaVersion") != 1:
                raise ValueError(f"unsupported rhythm summary: {name}")
            if (track := normalize_track(summary.get("track"))) is None:
                continue
            yield {"track": track, "origin": "research", "analyzerVersion": safe_code(summary.get("analyzerVersion")),
                   "bpm": number(summary.get("bpm")), "confidence": number(summary.get("confidence")),
                   "audioFrames": number(summary.get("audioFrames")), "analysisMs": number(summary.get("analysisMs")),
                   "outcome": safe_code(summary.get("outcome"))}


def trace_operation(report, entry=None, destination=None):
    with research_archive(report) as archive:
        operate_trace(archive, entry, destination)


def operate_trace(archive, name, destination):
    names = trace_names(archive)
    if name is None:
        print("\n".join(names))
        return
    if name not in names:
        raise ValueError("LPTR entry not present in the track report")
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "rhythm-traces"))
    from trace_blocks import restore_csv
    with archive.open(name) as source:
        header = source.read(5)
        source.seek(0)
        with new_output(destination, newline="") as output:
            if header == b"LPTR\x02":
                restore_csv(source, output)
            elif header == b"LPTR\x01":
                from trace_csv import to_csv, unpack
                to_csv(output, *unpack(source))
            else:
                raise ValueError("unrecognized LPTR format")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    for name in ("inspect", "verify", "traces"):
        command = sub.add_parser(name)
        command.add_argument("archive")
    comparison = sub.add_parser("compare")
    comparison.add_argument("archive")
    comparison.add_argument("candidate")
    context = sub.add_parser("context")
    context.add_argument("archive")
    context.add_argument("event")
    dataset = sub.add_parser("dataset")
    dataset.add_argument("archive")
    dataset.add_argument("output")
    trace = sub.add_parser("trace-csv")
    trace.add_argument("archive")
    trace.add_argument("entry")
    trace.add_argument("output")
    args = parser.parse_args()
    try:
        with zipfile.ZipFile(args.archive) as source:
            report = Report(source)
            if args.command == "inspect":
                print_summary(Path(args.archive).name, report)
            elif args.command == "verify":
                report.verify()
                print(f"OK: {report.kind}")
            elif args.command == "compare":
                with zipfile.ZipFile(args.candidate) as candidate:
                    compare(report, Report(candidate))
            elif args.command == "context":
                print_context(report, args.event)
            elif args.command == "dataset":
                write_dataset(report, args.output)
            else:
                trace_operation(report, getattr(args, "entry", None), getattr(args, "output", None))
    except (OSError, ValueError, KeyError, TypeError, ImportError, zipfile.BadZipFile) as error:
        parser.exit(2, f"{error}\n")


if __name__ == "__main__":
    main()
