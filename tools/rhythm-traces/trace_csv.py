"""Lossless binary transport for the selected float32 LavPulse diagnostic tables."""
import argparse
import csv
import hashlib
import struct
from array import array
from pathlib import Path

import numpy as np

CSV_NAMES = {
    "energy.csv", "spectral-flux.csv", "audit-flux.csv", "waveform.csv",
    "tempo-scores.csv", "raw-tempo-scores.csv", "periodicity-scores.csv",
    "phase-scores.csv", "confidence-scores.csv",
}
FIXED = struct.Struct("<4sHHIIqqI")
MAX_CELLS = 16 * 1024 * 1024
MAX_ROWS = 1_000_000
MAX_COLS = 512
MAX_HEADER = 8192


def validate(rows, cols, first, step, header):
    fields = header.split(",")
    if (not 0 <= rows <= MAX_ROWS or not 1 <= cols <= MAX_COLS or
            rows * cols > MAX_CELLS or len(fields) != cols + 1 or
            fields[0] not in ("frame", "window") or "\n" in header or "\r" in header or
            not 0 <= first < 2**63 or not 0 <= step < 2**63 or
            (rows < 2 and step != 0) or
            (rows >= 2 and (step <= 0 or first + step * (rows - 1) >= 2**63))):
        raise ValueError("Invalid trace dimensions, header or coordinates.")


def pack(csv_stream):
    header = csv_stream.readline(MAX_HEADER + 2).rstrip("\r\n")
    encoded = header.encode("utf-8")
    cols = len(header.split(",")) - 1
    if not 1 <= len(encoded) <= MAX_HEADER:
        raise ValueError("Invalid CSV header length.")
    validate(0, cols, 0, 0, header)
    data = array("f")
    rows = first = step = 0
    for row in csv.reader(csv_stream):
        if len(row) != cols + 1 or rows >= MAX_ROWS or (rows + 1) * cols > MAX_CELLS:
            raise ValueError("Unexpected CSV row width or table size.")
        coord = int(row[0])
        if rows == 0:
            first = coord
        if rows == 1:
            step = coord - first
            if step <= 0:
                raise ValueError("Expected a positive coordinate step.")
        if coord != first + rows * step or not 0 <= coord < 2**63:
            raise ValueError("Expected a uniform coordinate clock.")
        data.extend(float(cell) for cell in row[1:])
        rows += 1

    validate(rows, cols, first, step, header)
    columns = np.ascontiguousarray(np.frombuffer(data, dtype=np.float32).reshape(rows, cols).T, dtype="<f4")
    if not np.isfinite(columns).all():
        raise ValueError("Nonfinite float32 trace value.")
    planes = np.ascontiguousarray(columns.view(np.uint8).reshape(-1, 4).T).tobytes()
    prefix = FIXED.pack(b"LPTR", 1, 1, rows, cols, first, step, len(encoded)) + encoded
    digest = hashlib.sha256(prefix)
    digest.update(planes)
    return prefix, planes, digest.digest()


def read_exact(stream, length):
    data = stream.read(length)
    if len(data) != length:
        raise ValueError("Truncated binary trace.")
    return data


def unpack(binary_stream):
    fixed = read_exact(binary_stream, FIXED.size)
    magic, version, flags, rows, cols, first, step, header_length = FIXED.unpack(fixed)
    if magic != b"LPTR" or version != 1 or flags != 1 or not 1 <= header_length <= MAX_HEADER:
        raise ValueError("Unsupported LPTR header.")
    header_bytes = read_exact(binary_stream, header_length)
    header = header_bytes.decode("utf-8")
    validate(rows, cols, first, step, header)
    cells = rows * cols
    planes = read_exact(binary_stream, cells * 4)
    checksum = read_exact(binary_stream, 32)
    digest = hashlib.sha256(fixed + header_bytes)
    digest.update(planes)
    if checksum != digest.digest() or binary_stream.read(1):
        raise ValueError("Invalid trace checksum or trailing bytes.")
    data = np.frombuffer(planes, dtype=np.uint8).reshape(4, cells).T.copy()
    values = data.view("<f4").reshape(cols, rows).T
    if not np.isfinite(values).all():
        raise ValueError("Nonfinite float32 trace value.")
    return header, first, step, values


def to_csv(dest, header, first, step, values):
    dest.write(header + "\n")
    for index, row in enumerate(values):
        data = ",".join(format(float(cell), ".9g") for cell in row)
        dest.write(f"{first + step * index},{data}\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("pack", "unpack"))
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    try:
        if args.mode == "pack":
            if args.source.name not in CSV_NAMES:
                raise ValueError("Pack a supported float32 CSV filename from a LavPulse report.")
            if args.source.stat().st_size > 256 * 1024 * 1024:
                raise ValueError("CSV exceeds the input size limit.")
            with args.source.open(encoding="utf-8-sig", newline="") as source:
                parts = pack(source)
            with args.destination.open("xb") as dest:
                dest.writelines(parts)
        else:
            with args.source.open("rb") as source:
                trace = unpack(source)
            with args.destination.open("x", encoding="utf-8", newline="") as dest:
                to_csv(dest, *trace)
    except (ValueError, OverflowError, OSError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
