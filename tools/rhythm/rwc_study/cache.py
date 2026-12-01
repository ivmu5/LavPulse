"""Track checkpoints bound to a single immutable source export and feature schema."""
from contextlib import contextmanager
from hashlib import file_digest, sha256
import json
from pathlib import Path
import re
from shutil import copyfileobj
import tempfile
import sys
from uuid import uuid4

import numpy as np

from rwc_report import detail_stem, inventory

SCHEMA = "lavpulse-rwc-numeric-v1"


def digest(path):
    with path.open("rb") as source:
        return file_digest(source, "sha256").hexdigest()


def archive_digest(archive):
    archive.fp.seek(0)
    return file_digest(archive.fp, "sha256").hexdigest()


def generation_directory(output, generation):
    if generation is None:
        return output
    if not isinstance(generation, str) or re.fullmatch(r"[0-9a-f]{32}", generation) is None:
        raise ValueError("Invalid NPZ cache generation.")
    return output / "generations" / generation


def read_cache(output):
    """Resolve arrays once against the same immutable index held by the reader."""
    index = json.loads((output / "index.json").read_text(encoding="utf-8"))
    inventory({"tracks": [row["summary"] for row in index["tracks"]]})
    return index, generation_directory(output, index.get("npz_generation"))


def track_arrays(directory, summary):
    name = summary.get("details")
    if name is None:
        raise ValueError("Summary reports have no per-track arrays. Supply Standard or Full details.")
    return np.load(directory / (detail_stem(name) + ".npz"), allow_pickle=False)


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
        self.pending = output / ".pending.json"
        self.generation = None
        self.previous = None
        self.published = None
        if (output / "index.json").exists():
            self.published, self.previous = read_cache(output)
        contract_path = output / "cache-contract.json"
        if not resume:
            if contract_path.exists():
                raise ValueError("This directory belongs to a resumable cache. Use --resume or a new directory.")
            return
        contract = {"schema": SCHEMA, "archive_sha256": sorted(archive_digest(archive) for archive in archives),
                    "compressed": compressed}
        if contract_path.exists():
            if json.loads(contract_path.read_text(encoding="utf-8")) != contract:
                raise ValueError("Cache inputs or encoding differ. Use a new output directory.")
        elif (output/"index.json").exists() or any(output.glob("*.npz")):
            raise ValueError("Use a new directory for a resumable cache of this export.")
        else:
            write_json(contract_path, contract)
        self.fingerprint = sha256(json.dumps(contract, sort_keys=True).encode("utf-8")).hexdigest()
        try:
            pending = json.loads(self.pending.read_text(encoding="utf-8"))
            generation = pending["generation"]
            if (pending["fingerprint"] == self.fingerprint and generation is not None
                    and generation_directory(output, generation).is_dir()
                    and (self.published is None or generation != self.published.get("npz_generation"))):
                self.generation = generation
        except (OSError, ValueError, KeyError, TypeError):
            pass

    def building(self):
        if self.generation is None:
            generation = uuid4().hex
            directory = generation_directory(self.output, generation)
            directory.mkdir(parents=True)
            if self.fingerprint is not None:
                write_json(self.pending, {"generation": generation, "fingerprint": self.fingerprint})
            self.generation = generation
        return generation_directory(self.output, self.generation)

    def restore(self, stem, expected):
        if self.fingerprint is None:
            return None
        if self.generation is not None:
            building = self.building()
            if (saved := self.restore_from(building, stem, expected)) is not None:
                return saved
        if self.previous is not None:
            return self.restore_from(self.previous, stem, expected)
        return None

    def restore_from(self, directory, stem, expected):
        try:
            sidecar = json.loads((directory / (stem + ".checkpoint.json")).read_text(encoding="utf-8"))
            if sidecar["fingerprint"] != self.fingerprint or sidecar["row"]["summary"] != expected:
                return None
            if sidecar["npz_sha256"] != digest(directory / (stem + ".npz")):
                return None
            counts = sidecar["trace_counts"]
            if set(counts) != {"audit_frames", "energy_frames", "spectral_frames"} or any(
                    type(count) is not int or count < 0 for count in counts.values()):
                return None
            return sidecar["row"], counts, directory
        except (OSError, ValueError, KeyError, TypeError):
            return None

    def save(self, stem, arrays, row, trace_counts):
        directory = self.building()
        destination = directory / (stem + ".npz")
        writer = np.savez_compressed if self.compressed else np.savez
        replace_file(destination, lambda stream: writer(stream, **arrays))
        if self.fingerprint is not None:
            write_json(directory / (stem + ".checkpoint.json"),
                       {"fingerprint":self.fingerprint, "npz_sha256":digest(destination),
                        "row":row, "trace_counts":trace_counts})

    def publish(self, index, restored):
        if self.fingerprint is not None:
            index["feature_cache"] = {"schema": SCHEMA, "fingerprint": self.fingerprint}
        if self.generation is not None:
            directory = self.building()
            for stem, source in restored:
                if source == directory:
                    continue
                for suffix in (".npz", ".checkpoint.json"):
                    name = stem + suffix
                    with (source / name).open("rb") as stream:
                        replace_file(directory / name, lambda output: copyfileobj(stream, output))
            index["npz_generation"] = self.generation
        elif restored and self.published is not None and "npz_generation" in self.published:
            index["npz_generation"] = self.published["npz_generation"]
        write_json(self.output / "index.json", index)
        self.pending.unlink(missing_ok=True)
