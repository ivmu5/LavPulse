"""Read the same audit table from old CSV and compact LavPulse report archives."""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "rhythm-traces"))
from trace_blocks import read_blocks

AUDIT_HEADER = ("frame", "band_30_100", "band_100_220", "band_220_600",
                "band_600_2000", "band_2000_7900")


def has_table(names, prefix, logical_name):
    return (prefix + logical_name + ".csv" in names or
            logical_name == "audit-flux" and prefix + "audit-flux.lptr" in names)


def read_table(archive, names, prefix, logical_name):
    if logical_name != "audit-flux" or prefix + "audit-flux.lptr" not in names:
        with archive.open(prefix + logical_name + ".csv") as stream:
            frame = pd.read_csv(stream)
        if logical_name == "audit-flux":
            # CSV stores the round-trip decimal representations of float32.
            # Normalize both inputs before the training math.
            for column in AUDIT_HEADER[1:]:
                frame[column] = frame[column].astype(np.float32)
        return frame

    info = archive.getinfo(prefix + "tables.json")
    if info.file_size > 16384:
        raise ValueError("Oversized logical table manifest")
    manifest = json.loads(archive.read(info))
    if manifest.get("version") != 1 or manifest.get("tables", {}).get("audit-flux") != {
        "path": "audit-flux.lptr", "encoding": "lptr-v2", "featureVersion": 1, "hopFrames": 480
    }:
        raise ValueError("Unsupported logical audit table")
    columns = [[] for _ in AUDIT_HEADER]
    with archive.open(prefix + "audit-flux.lptr") as stream:
        schema, blocks = read_blocks(stream)
        if schema.names != AUDIT_HEADER or schema.kinds != ("i64",) + ("f32",) * 5 or (
                schema.clock is None or schema.clock[0] != 0 or schema.clock[1] < 0 or schema.clock[2] != 480):
            raise ValueError("Unsupported audit table schema")
        for block in blocks:
            if block.first_row + block.rows > 1_000_000:
                raise ValueError("Too many audit rows")
            columns[0].append(np.arange(block.first_row, block.first_row + block.rows, dtype=np.int64) * 480 + schema.clock[1])
            for target, buffer in zip(columns[1:], block.columns[1:], strict=True):
                data = np.frombuffer(buffer, dtype="<f4")
                if (data < 0).any():
                    raise ValueError("Negative audit band")
                target.append(data)
    fields = {name: np.concatenate(parts) if parts else np.empty(0, dtype=np.int64 if index == 0 else np.float32)
              for index, (name, parts) in enumerate(zip(AUDIT_HEADER, columns, strict=True))}
    return pd.DataFrame(fields)
