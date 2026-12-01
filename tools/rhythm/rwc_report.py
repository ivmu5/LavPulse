"""Read one RWC run across its ZIP parts using the manifest as its inventory."""

from contextlib import ExitStack, contextmanager
import json
from pathlib import Path
import re
from zipfile import ZipFile

MAX_MANIFEST = 32 * 1024 * 1024
MAX_DETAIL = 256 * 1024 * 1024
DETAIL_NAME = re.compile(r"[a-zA-Z0-9][a-zA-Z0-9_.+#-]{0,122}\.json\Z")
RESERVED = {"manifest", "con", "prn", "aux", "nul", *(f"{p}{i}" for p in ("com", "lpt") for i in range(1, 10))}


def detail_stem(name):
    if (not isinstance(name, str) or not DETAIL_NAME.fullmatch(name)
            or name.split(".", 1)[0].casefold() in RESERVED):
        raise ValueError(f"Invalid detail filename: {name!r}.")
    return name[:-5]


def inventory(manifest):
    if not isinstance(manifest, dict) or not isinstance(manifest.get("tracks"), list):
        raise ValueError("Expected an RWC benchmark manifest with tracks.")
    declared, identifiers, names = {}, set(), set()
    for row in manifest["tracks"]:
        ident = row.get("id") if isinstance(row, dict) else None
        if not isinstance(ident, str) or not ident.strip():
            raise ValueError("Expected a track identifier in the manifest.")
        if ident.casefold() in identifiers:
            raise ValueError(f"Duplicate track identifier: {ident!r}.")
        identifiers.add(ident.casefold())
        name = row.get("details")
        if name is None:
            continue
        detail_stem(name)
        if name.casefold() in names:
            raise ValueError(f"Duplicate detail declaration: {name!r}.")
        names.add(name.casefold())
        declared[name] = row
    return declared


def member_name(entry):
    # ZipInfo.filename is truncated at a NUL and can normalize separators.
    name = entry.orig_filename
    parts = name.rstrip("/").split("/")
    if (any(part in ("", ".", "..") for part in parts) or "\\" in name or ":" in name
            or any(ord(char) < 32 or ord(char) == 127 for char in name)):
        raise ValueError(f"Invalid ZIP member path: {name!r}.")
    return parts[-1]


def unique_fields(pairs):
    node = dict(pairs)
    if len(node) != len(pairs):
        raise ValueError("Duplicate JSON field in RWC report.")
    return node


def read_json(stream, limit):
    data = stream.read(limit + 1)
    if len(data) > limit:
        raise ValueError(f"RWC report member exceeds {limit // 2**20} MiB.")
    return json.loads(data, object_pairs_hook=unique_fields)


def read_member(archive, entry, limit):
    if entry.file_size > limit:
        raise ValueError(f"Oversized RWC report member: {entry.filename!r}.")
    with archive.open(entry) as stream:
        return read_json(stream, limit)


@contextmanager
def open_report(paths, *, require_details=False):
    paths = [paths] if isinstance(paths, Path) else list(paths)
    if not paths:
        raise ValueError("Expected an RWC run path.")
    if all(path.suffix.lower() == ".zip" and not path.is_dir() for path in paths):
        with ExitStack() as stack:
            archives = [stack.enter_context(ZipFile(path)) for path in paths]
            members = [(member_name(entry), archive, entry) for archive in archives
                       for entry in archive.infolist() if not entry.is_dir()]
            manifests = [(archive, entry) for name, archive, entry in members if name.casefold() == "manifest.json"]
            if len(manifests) != 1:
                raise ValueError("Expected one manifest.json across the ZIP parts of one RWC run.")
            manifest = read_member(*manifests[0], MAX_MANIFEST)
            declared = inventory(manifest)
            wanted = {name.casefold(): name for name in declared}
            selected = {}
            for name, archive, entry in members:
                canonical = wanted.get(name.casefold())
                if canonical is None:
                    continue
                if name != canonical or name in selected:
                    raise ValueError(f"Ambiguous detail file: {name!r}.")
                selected[name] = archive, entry
            if require_details and (missing := declared.keys() - selected.keys()):
                raise ValueError(f"Declared detail files missing from the supplied parts: {', '.join(sorted(missing)[:5])}.")
            yield Report(manifest, declared, selected, archives)
        return

    if len(paths) != 1 or require_details:
        raise ValueError("Use ZIP parts to supply track details for an RWC run.")
    path = paths[0] / "manifest.json" if paths[0].is_dir() else paths[0]
    with path.open("rb") as stream:
        manifest = read_json(stream, MAX_MANIFEST)
    yield Report(manifest, inventory(manifest), {}, [])


class Report:
    def __init__(self, manifest, declared, selected, archives):
        self.manifest = manifest
        self.declared = declared
        self.selected = selected
        self.archives = archives

    def detail(self, name):
        data = read_member(*self.selected[name], MAX_DETAIL)
        if not isinstance(data, dict) or data.get("summary") != self.declared[name]:
            raise ValueError(f"Manifest mismatch in {name!r}.")
        return data
