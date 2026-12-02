#!/usr/bin/env python3
"""Summarize a local x64 Windows stowed exception dump without exporting its memory."""

import json
import mmap
from pathlib import Path
import struct
import sys


def extract(dump):
    def fields(fmt, offset):
        return struct.unpack_from("<" + fmt, dump, offset)

    magic, _, count, table = fields("4sIII", 0)
    if magic != b"MDMP" or not 1 <= count <= 256:
        raise ValueError("Invalid minidump header")
    streams = {}
    for i in range(count):
        kind, size, offset = fields("III", table + 12 * i)
        if offset + size > len(dump):
            raise ValueError("Truncated minidump stream")
        streams[kind] = (offset, size)
    architecture, = fields("H", streams[7][0])
    if architecture != 9:
        raise ValueError("Expected an x64 minidump")

    memory = []
    if 9 in streams:
        offset, size = streams[9]
        count, data = fields("QQ", offset)
        if 16 + 16 * count > size:
            raise ValueError("Truncated Memory64List")
        for i in range(count):
            start, length = fields("QQ", offset + 16 + 16 * i)
            if data + length > len(dump):
                raise ValueError("Truncated memory range")
            memory.append((start, start + length, data))
            data += length
    elif 5 in streams:
        offset, size = streams[5]
        count, = fields("I", offset)
        if 4 + 16 * count > size:
            raise ValueError("Truncated MemoryList")
        for i in range(count):
            start, length, data = fields("QII", offset + 4 + 16 * i)
            if data + length > len(dump):
                raise ValueError("Truncated memory range")
            memory.append((start, start + length, data))
    else:
        raise ValueError("No captured process memory")

    def at(fmt, address):
        size = struct.calcsize("<" + fmt)
        for start, end, data in memory:
            if start <= address and address + size <= end:
                return fields(fmt, data + address - start)
        raise ValueError("A required stowed record or stack was not captured")

    modules = []
    offset, size = streams[4]
    count, = fields("I", offset)
    if 4 + 108 * count > size:
        raise ValueError("Truncated module list")
    for i in range(count):
        item = offset + 4 + 108 * i
        base, length, _, _, name_at, signature, _, high, low = fields("QIIIIIIII", item)
        name_bytes, = fields("I", name_at)
        if name_bytes > 32768 or name_at + 4 + name_bytes > len(dump):
            raise ValueError("Invalid module name")
        name = bytes(dump[name_at + 4:name_at + 4 + name_bytes]).decode("utf-16-le", errors="replace")
        version = f"{high >> 16}.{high & 0xFFFF}.{low >> 16}.{low & 0xFFFF}" if signature == 0xFEEF04BD else None
        modules.append((base, base + length, name.replace("\\", "/").rsplit("/", 1)[-1], version))

    def frame(address):
        for base, end, name, version in modules:
            if base <= address < end:
                return {"module": name, "version": version, "rva": f"0x{address - base:X}"}
        return {"module": None}

    def stowed(address):
        size, signature, result, form = at("I4sII", address)
        if signature not in (b"SE01", b"SE02", b"10ES", b"20ES") or not 16 <= size <= 128:
            raise ValueError("Invalid stowed exception record")
        output = {"hresult": f"0x{result:08X}", "form": form & 3, "stack": []}
        if output["form"] == 1:
            origin, word_size, length, stack = at("QIIQ", address + 16)
            if word_size not in (4, 8) or length > 1024:
                raise ValueError("Invalid stowed stack length")
            output["origin"] = frame(origin)
            output["stack"] = [frame(pointer) for pointer in at(f"{length}{'Q' if word_size == 8 else 'I'}", stack)]
        if signature in (b"SE02", b"20ES") and size >= 48:
            nested, = at("I", address + 40)
            output["nestedType"] = f"0x{nested:08X}"
        return output

    offset, size = streams[6]
    if size < 56:
        raise ValueError("Truncated exception stream")
    code, _, _, address, parameters, _, array, count = fields("IIQQIIQQ", offset + 8)
    result = {"exceptionCode": f"0x{code:08X}", "fault": frame(address), "stowed": []}
    if code == 0xC000027B:
        if not (parameters >= 2 and 1 <= count <= 64):
            raise ValueError("Invalid stowed exception array")
        result["stowed"] = [stowed(pointer) for pointer in at(f"{count}Q", array)]
    return result


def main(path):
    with Path(path).open("rb") as file, mmap.mmap(file.fileno(), 0, access=mmap.ACCESS_READ) as dump:
        print(json.dumps(extract(dump)))


if __name__ == "__main__":
    try:
        main(sys.argv[1])
    except (OSError, ValueError, IndexError, KeyError, struct.error) as error:
        sys.exit(f"Could not summarize the dump: {error}")
