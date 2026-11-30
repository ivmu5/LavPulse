"""Track checkpoints bound to a single immutable source export and feature schema."""
from contextlib import contextmanager
from hashlib import file_digest, sha256
import json
from pathlib import Path
import tempfile
import sys

import numpy as np

SCHEMA = "lavpulse-rwc-numeric-v1"


def digest(path):
    with path.open("rb") as source:
        return file_digest(source, "sha256").hexdigest()


def replace_file(destination, write):
    with tempfile.NamedTemporaryFile(dir=destination.parent, delete=False) as tmp:
        path = Path(tmp.name)
        try:
            write(tmp)
            tmp.close()
            path.replace(destination)
        finally:
            tmp.close()
            path.unlink(missing_ok=True)


def write_json(path, value):
    payload = json.dumps(value, separators=(",",":"), allow_nan=False).encode("utf-8")
    replace_file(path, lambda destination: destination.write(payload))


@contextmanager
def cache_lock(output):
    with (output/"prepare.lock").open("a+b") as stream:
        if sys.platform == "win32":
            import msvcrt
            if stream.tell() == 0:
                stream.write(b"\0")
                stream.flush()
            stream.seek(0)
            msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
        yield


class FeatureCache:
    def __init__(self, output, archives, resume, compressed):
        self.output = output
        self.compressed = compressed
        self.fingerprint = None
        contract_path = output/"cache-contract.json"
        if not resume:
            if contract_path.exists():
                raise ValueError("This directory belongs to a resumable cache. Use --resume or a new directory.")
            return
        contract = {"schema":SCHEMA, "archive_sha256":sorted(digest(path) for path in archives),
                    "compressed":compressed}
        if contract_path.exists():
            if json.loads(contract_path.read_text(encoding="utf-8")) != contract:
                raise ValueError("Cache inputs or encoding differ. Use a new output directory.")
        elif (output/"index.json").exists() or any(output.glob("*.npz")):
            raise ValueError("Use a new directory for a resumable cache of this export.")
        else:
            write_json(contract_path, contract)
        self.fingerprint = sha256(json.dumps(contract,sort_keys=True).encode("utf-8")).hexdigest()

    def restore(self, stem, expected):
        if self.fingerprint is None:
            return None
        try:
            sidecar = json.loads((self.output/(stem+".checkpoint.json")).read_text(encoding="utf-8"))
            if sidecar["fingerprint"] != self.fingerprint or sidecar["row"]["summary"] != expected:
                return None
            if sidecar["npz_sha256"] != digest(self.output/(stem+".npz")):
                return None
            counts = sidecar["trace_counts"]
            if set(counts) != {"audit_frames", "energy_frames", "spectral_frames"} or any(
                    type(count) is not int or count < 0 for count in counts.values()):
                return None
            return sidecar["row"], counts
        except (OSError, ValueError, KeyError, TypeError):
            return None

    def save(self, stem, arrays, row, trace_counts):
        destination = self.output/(stem+".npz")
        writer = np.savez_compressed if self.compressed else np.savez
        replace_file(destination, lambda stream: writer(stream, **arrays))
        if self.fingerprint is not None:
            write_json(self.output/(stem+".checkpoint.json"),
                       {"fingerprint":self.fingerprint, "npz_sha256":digest(destination),
                        "row":row, "trace_counts":trace_counts})
