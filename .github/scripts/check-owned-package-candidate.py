"""Consume the exact locally packed library candidate, not project references or a cached public package."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / ".shared-ui-source"
CORE = "Laveyana.Maui.UI"
PLATFORM = {"windows": CORE + ".Windows", "android": CORE + ".Android"}
PROJECTS = {
    "portable": [ROOT / "tests/Laveyana.Audio.Playback.Checks/Laveyana.Audio.Playback.Checks.csproj"],
    "windows": [ROOT / "src/LavPulse.Controls/LavPulse.Controls.csproj",
                ROOT / "samples/LavPulse/LavPulse.csproj"],
    "android": [ROOT / "src/LavPulse.Controls/LavPulse.Controls.Android.csproj",
                ROOT / "samples/LavPulse/LavPulse.Android.csproj"],
}
FLAGS = ("EnableSharedUi126124", "EnableSharedAdaptiveOverlays",
         "EnableSharedCapturedPointerOverlays", "EnableSharedOverlayExit",
         "EnableSharedGuardDismissal")
CANDIDATE_NOTIFICATION_FEATURE = "EnableSharedNotificationBatches"


def version() -> str:
    value = ET.parse(SOURCE / "Directory.Build.props").findtext("./PropertyGroup/LaveyanaVersion")
    if not value or not re.fullmatch(r"[1-9][0-9]*\.[0-9]{2}\.(0[1-9]|1[0-2])\.[1-9][0-9]*", value):
        raise SystemExit(f"Unexpected candidate version: {value!r}")
    return value


def package_ids(target: str) -> list[str]:
    return [CORE] + ([PLATFORM[target]] if target in PLATFORM else [])


def prepare(target: str, temp: Path) -> None:
    candidate = version()
    feed = temp / "owned-ui-feed"
    cache = temp / "owned-ui-package-cache"
    feed.mkdir()
    cache.mkdir()
    # Do not silently use a different pinned source than the source matrix.
    workflow = (ROOT / ".github/workflows/five-zone-source.yml").read_text(encoding="utf-8")
    sha = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=SOURCE, text=True).strip()
    if not re.search(r"^\s*ref:\s*" + re.escape(sha) + r"\s*$", workflow, re.M):
        raise SystemExit("Package candidate and source integration pins differ.")
    clean = dict(os.environ)
    for key in ("LaveyanaMauiUiSource", "LaveyanaMauiUiVersion", "EnableOwnedWorkspace",
                "UseSharedLaveyanaUi", "RestoreConfigFile", "RestoreSources", "NUGET_PACKAGES",
                CANDIDATE_NOTIFICATION_FEATURE, *FLAGS):
        clean.pop(key, None)
    for name in package_ids(target):
        subprocess.run(["dotnet", "pack", str(SOURCE / "src" / name / (name + ".csproj")),
                        "-c", "Release", "-o", str(feed)], cwd=SOURCE, env=clean, check=True)
    expected = {name + "." + candidate + ".nupkg" for name in package_ids(target)}
    if {path.name for path in feed.glob("*.nupkg")} != expected:
        raise SystemExit("Unexpected candidate package set.")

    # Exact mapping takes precedence over the public wildcard. The isolated
    # package cache ensures a matching version cannot come from an old restore.
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="candidate", value=str(feed))
    ET.SubElement(sources, "add", key="nuget.org", value="https://api.nuget.org/v3/index.json")
    mapping = ET.SubElement(config, "packageSourceMapping")
    local = ET.SubElement(mapping, "packageSource", key="candidate")
    for name in (CORE, *PLATFORM.values()):
        ET.SubElement(local, "package", pattern=name)
    public = ET.SubElement(mapping, "packageSource", key="nuget.org")
    ET.SubElement(public, "package", pattern="*")
    config_path = temp / "owned-ui.NuGet.Config"
    ET.ElementTree(config).write(config_path, encoding="utf-8", xml_declaration=True)

    # Use automatic flags for released APIs and explicitly opt in to work
    # from the pinned candidate even when its version matches the public one.
    # GITHUB_ENV changes apply only to subsequent steps, not the library pack.
    with Path(os.environ["GITHUB_ENV"]).open("a", encoding="utf-8") as output:
        for key, value in {
            "LaveyanaMauiUiVersion": candidate,
            "LaveyanaMauiUiSource": "",
            "UseSharedLaveyanaUi": "true",
            "EnableOwnedWorkspace": "true",
            "RestoreConfigFile": str(config_path),
            "NUGET_PACKAGES": str(cache),
            **{flag: "" for flag in FLAGS},
            CANDIDATE_NOTIFICATION_FEATURE: "true",
        }.items():
            print(f"{key}={value}", file=output)
    print(f"Prepared {candidate} from {sha} for {target}.")


def verify(target: str, temp: Path) -> None:
    candidate = version()
    feed = temp / "owned-ui-feed"
    cache = (temp / "owned-ui-package-cache").resolve()
    for project in PROJECTS[target]:
        # Resolve by exact project path; adjacent platform projects deliberately
        # use separate intermediate directories.
        matches = []
        for assets in (project.parent / "obj").rglob("project.assets.json"):
            data = json.loads(assets.read_text(encoding="utf-8-sig"))
            actual = data.get("project", {}).get("restore", {}).get("projectPath")
            if actual and Path(actual).resolve() == project.resolve():
                matches.append(data)
        if not matches:
            raise SystemExit(f"No restored assets for {project}.")
        for data in matches:
            folders = [Path(path).resolve() for path in data.get("packageFolders", {})]
            if cache not in folders:
                raise SystemExit(f"{project}: isolated package cache not used.")
            libs = data.get("libraries", {})
            # No shared library project reference, even if a package also exists.
            for key, value in libs.items():
                if key.split("/")[0].lower() in {name.lower() for name in (CORE, *PLATFORM.values())}:
                    if value.get("type") != "package":
                        raise SystemExit(f"{project}: {key} resolved as {value.get('type')}.")
            for name in package_ids(target):
                entry = next((value for key, value in libs.items()
                              if key.lower() == f"{name}/{candidate}".lower()), None)
                if entry is None or entry.get("type") != "package":
                    raise SystemExit(f"{project}: missing exact package {name}/{candidate}.")
                blob = feed / f"{name}.{candidate}.nupkg"
                digest = base64.b64encode(hashlib.sha512(blob.read_bytes()).digest()).decode("ascii")
                if entry.get("sha512", "").removeprefix("sha512-") != digest:
                    raise SystemExit(f"{project}: restored {name} does not match local candidate hash.")
        print(f"OK: {project.name} used exact candidate packages.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("prepare", "verify"))
    parser.add_argument("target", choices=tuple(PROJECTS))
    args = parser.parse_args()
    (prepare if args.action == "prepare" else verify)(args.target, Path(os.environ["RUNNER_TEMP"]))
