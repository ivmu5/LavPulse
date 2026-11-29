"""Experimental LPTR v2. Streams ordered, typed blocks without materializing a table."""
import argparse
import csv
import hashlib
import json
import math
import os
import struct
import tempfile
import zlib
from dataclasses import dataclass
from pathlib import Path

MAGIC = b"LPTR\x02\x00\x00\x00"
HEADER = struct.Struct("<8sI")
BLOCK = struct.Struct("<III32s")
END = struct.Struct("<QQ32s")
TYPES = {kind: struct.Struct(fmt) for kind, fmt in (
    ("f32", "<f"), ("f64", "<d"), ("i32", "<i"), ("i64", "<q"), ("bool", "<?"))}
MAX_SCHEMA = 65536
MAX_BLOCK = 4 * 1024 * 1024
MAX_ROWS = 2**31 - 1
MAX_TOTAL = 16 * 1024**3


@dataclass(frozen=True)
class Schema:
    names: tuple[str, ...]
    kinds: tuple[str, ...]
    clock: tuple[int, int, int] | None = None  # column, first coordinate, step

    def __post_init__(self):
        if not 1 <= len(self.names) <= 512 or len(self.names) != len(self.kinds):
            raise ValueError("Invalid column count")
        if any(not isinstance(name, str) or not name or len(name) > 256 for name in self.names):
            raise ValueError("Invalid column name")
        if len(set(self.names)) != len(self.names) or any(kind not in TYPES for kind in self.kinds):
            raise ValueError("Invalid column type or duplicate name")
        if self.clock is not None:
            index, first, step = self.clock
            if (any(type(x) is not int for x in self.clock) or not 0 <= index < len(self.names)
                    or self.kinds[index] not in ("i32", "i64") or step <= 0):
                raise ValueError("Invalid regular clock")
            TYPES[self.kinds[index]].pack(first)
            if step > 2**63 - 1:
                raise ValueError("Clock step exceeds int64")

    def layout(self):
        return tuple(None if self.clock is not None and self.clock[0] == i else TYPES[kind]
                     for i, kind in enumerate(self.kinds))

    def clock_range(self, rows):
        if self.clock is not None and rows:
            index, first, step = self.clock
            TYPES[self.kinds[index]].pack(first + (rows - 1) * step)


@dataclass(frozen=True)
class TraceBlock:
    first_row: int
    rows: int
    columns: tuple[bytearray | None, ...]

    def iter_rows(self, schema):
        columns = [iter(fmt.iter_unpack(data)) if data is not None else None
                   for fmt, data in zip(schema.layout(), self.columns, strict=True)]
        for row in range(self.first_row, self.first_row + self.rows):
            yield tuple(next(values)[0] if values is not None else schema.clock[1] + row * schema.clock[2]
                        for values in columns)


def _exact(stream, size):
    data = stream.read(size)
    if len(data) != size:
        raise ValueError("Truncated LPTR stream")
    return data


def _total(ok, rows, width):
    if not ok or rows > MAX_ROWS or rows * width > MAX_TOTAL:
        raise ValueError("Trace exceeds row or byte limit")


def _digest(rows, raw, stored_size):
    digest = hashlib.sha256(struct.pack("<III", rows, len(raw), stored_size))
    digest.update(raw)
    return digest.digest()


def _parse_value(token, kind):
    if kind in ("f32", "f64"):
        number = float(token)
        if not math.isfinite(number):
            raise ValueError("Non-finite trace value")
        return number
    if kind != "bool":
        return int(token)
    token = token.lower()
    if token == "true" or token == "1":
        return True
    if token == "false" or token == "0":
        return False
    raise ValueError("Expected a boolean")


def _shuffle(column, width):
    if width == 1:
        return column
    return b"".join(column[i::width] for i in range(width))


def _unshuffle(raw, rows, width):
    if width == 1:
        return bytearray(raw)
    values = bytearray(rows * width)
    for i in range(width):
        values[i::width] = raw[i * rows:(i + 1) * rows]
    return values


def write_csv(source, target, kinds, clock=None, block_bytes=256 * 1024, level=1):
    """Write a typed table from CSV. The caller owns both streams."""
    reader = csv.reader(source, strict=True)
    schema = Schema(tuple(next(reader, ())), tuple(kinds), clock)
    metadata = json.dumps(dict(names=schema.names, kinds=schema.kinds, clock=clock),
                          ensure_ascii=True, separators=(",", ":")).encode("ascii")
    if len(metadata) > MAX_SCHEMA or not 1 <= block_bytes <= MAX_BLOCK:
        raise ValueError("Invalid schema or block size")

    layout = schema.layout()
    width = sum(fmt.size for fmt in layout if fmt is not None)
    if not 0 < width <= block_bytes:
        raise ValueError("A block must hold at least one stored row")
    per_block = block_bytes // width
    digest = hashlib.sha256(metadata)
    blocks = rows = pending = 0
    columns = [bytearray() for _ in layout]
    target.write(HEADER.pack(MAGIC, len(metadata)))
    target.write(metadata)

    def flush(count):
        raw = b"".join(_shuffle(column, fmt.size)
                       for column, fmt in zip(columns, layout, strict=True) if fmt is not None)
        compressed = zlib.compress(raw, level)
        block_digest = _digest(count, raw, len(compressed))
        target.write(BLOCK.pack(count, len(raw), len(compressed), block_digest))
        target.write(compressed)
        digest.update(block_digest)
        for column in columns:
            column.clear()

    for row in reader:
        _total(len(row) == len(layout), rows + 1, width)
        for i, (fmt, token, kind) in enumerate(zip(layout, row, schema.kinds, strict=True)):
            value = _parse_value(token, kind)
            if fmt is None:
                if value != clock[1] + rows * clock[2]:
                    raise ValueError("CSV value disagrees with regular clock")
                schema.clock_range(rows + 1)
            else:
                columns[i].extend(fmt.pack(value))
                if kind == "f32" and not math.isfinite(fmt.unpack_from(columns[i], len(columns[i]) - 4)[0]):
                    raise ValueError("A trace value overflows float32")
        pending += 1
        rows += 1
        if pending == per_block:
            flush(pending)
            blocks += 1
            pending = 0
    if pending:
        flush(pending)
        blocks += 1
    target.write(BLOCK.pack(0, 0, 0, bytes(32)))
    target.write(END.pack(blocks, rows, digest.digest()))
    return schema


def read_blocks(source):
    """Return (schema, block iterator). Exhaust the iterator to validate the footer."""
    magic, schema_bytes = HEADER.unpack(_exact(source, HEADER.size))
    if magic != MAGIC or not 0 < schema_bytes <= MAX_SCHEMA:
        raise ValueError("Unknown LPTR version or schema size")
    metadata = _exact(source, schema_bytes)
    try:
        fields = json.loads(metadata)
        if set(fields) != {"names", "kinds", "clock"}:
            raise ValueError("Invalid schema fields")
        names, kinds, clock = fields["names"], fields["kinds"], fields["clock"]
        if not isinstance(names, list) or not isinstance(kinds, list) or (
                clock is not None and (not isinstance(clock, list) or len(clock) != 3)):
            raise ValueError("Invalid schema layout")
        schema = Schema(tuple(names), tuple(kinds), tuple(clock) if clock is not None else None)
    except (TypeError, struct.error) as exc:
        raise ValueError("Invalid schema") from exc

    def blocks():
        layout = schema.layout()
        width = sum(fmt.size for fmt in layout if fmt is not None)
        if not width:
            raise ValueError("Trace has no stored columns")
        total_rows = seen = 0
        digest = hashlib.sha256(metadata)
        sentinel = (0, 0, 0, bytes(32))
        while True:
            header = BLOCK.unpack(_exact(source, BLOCK.size))
            count, raw_size, stored_size, expected = header
            if header == sentinel:
                footer = END.unpack(_exact(source, END.size))
                if footer != (seen, total_rows, digest.digest()) or source.read(1):
                    raise ValueError("Invalid LPTR footer")
                return
            _total(count > 0 and raw_size == count * width and
                   0 < raw_size <= MAX_BLOCK and 0 < stored_size <= MAX_BLOCK + 65536,
                   total_rows + count, width)
            schema.clock_range(total_rows + count)
            compressed = _exact(source, stored_size)
            decoder = zlib.decompressobj()
            raw = decoder.decompress(compressed, raw_size + 1)
            if (len(raw) != raw_size or not decoder.eof or decoder.unused_data or decoder.unconsumed_tail
                    or _digest(count, raw, stored_size) != expected):
                raise ValueError("Invalid LPTR block payload")
            digest.update(expected)
            offset = 0
            values = []
            for kind, fmt in zip(schema.kinds, layout, strict=True):
                if fmt is None:
                    values.append(None)
                    continue
                size = fmt.size * count
                data = _unshuffle(memoryview(raw)[offset:offset + size], count, fmt.size)
                if kind == "bool" and any(value > 1 for value in data):
                    raise ValueError("Invalid boolean encoding")
                if kind in ("f32", "f64") and any(not math.isfinite(number) for (number,) in fmt.iter_unpack(data)):
                    raise ValueError("Non-finite trace value")
                values.append(data)
                offset += size
            yield TraceBlock(total_rows, count, tuple(values))
            total_rows += count
            seen += 1

    return schema, blocks()


def restore_csv(source, target):
    schema, blocks = read_blocks(source)
    writer = csv.writer(target, lineterminator="\n")
    writer.writerow(schema.names)
    for block in blocks:
        for row in block.iter_rows(schema):
            writer.writerow(tuple(int(value) if type(value) is bool else value for value in row))


def convert(source, destination, kinds=None, clock=None, block_bytes=256 * 1024):
    source, destination = Path(source), Path(destination)
    if source.resolve() == destination.resolve():
        raise ValueError("Source and destination must differ")
    temporary = None
    try:
        mode = "wb" if kinds is not None else "w"
        options = {} if kinds is not None else {"encoding": "utf-8", "newline": ""}
        with tempfile.NamedTemporaryFile(mode, dir=destination.parent, delete=False, **options) as target:
            temporary = target.name
            if kinds is None:
                with source.open("rb") as trace:
                    restore_csv(trace, target)
            else:
                with source.open(encoding="utf-8", newline="") as table:
                    write_csv(table, target, kinds, clock, block_bytes)
        os.replace(temporary, destination)
        temporary = None
    finally:
        if temporary is not None:
            os.unlink(temporary)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for action in ("pack", "unpack"):
        command = commands.add_parser(action)
        command.add_argument("source")
        command.add_argument("destination")
        if action == "pack":
            command.add_argument("--types", required=True, help="Comma-separated i32,i64,f32,f64,bool")
            command.add_argument("--clock", help="Zero-based column, first coordinate, step")
            command.add_argument("--block-bytes", type=int, default=256 * 1024)
    args = parser.parse_args()
    try:
        if args.command == "pack":
            clock = tuple(map(int, args.clock.split(","))) if args.clock else None
            if clock is not None and len(clock) != 3:
                raise ValueError("Expected three clock values")
            convert(args.source, args.destination, args.types.split(","), clock, args.block_bytes)
        else:
            convert(args.source, args.destination)
    except (ValueError, OSError, OverflowError, struct.error, zlib.error, csv.Error) as exc:
        parser.exit(2, f"{exc}\n")


if __name__ == "__main__":
    main()
