"""Exercise the actual SharedUi.props validation without restoring packages or MAUI."""
import os
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
# Explicitly set properties in every case so CI source/acceptance environment
# variables cannot accidentally mask a failing package-mode test.
cases = [
    ("default published pin", "", "", "", "true", True),
    ("current audited package", "1.26.12.3", "true", "", "true", True),
    ("explicit legacy", "1.26.12.1", "false", "", "true", True),
    ("reject older package", "1.26.12.1", "true", "", "true", False),
    ("compatible candidate", "1.26.12.2", "true", "", "true", True),
    ("later stable package", "1.27.1.1", "true", "", "true", True),
    ("pinned source", "1.26.12.1", "true", "candidate-source", "true", True),
    ("reject disabled shared UI", "1.26.12.2", "true", "", "false", False),
    ("reject disabled shared UI with source", "1.26.12.1", "true", "candidate-source", "false", False),
]
with tempfile.TemporaryDirectory() as directory:
    project = Path(directory) / "WorkspaceMode.proj"
    tree = ET.Element("Project")
    ET.SubElement(tree, "Import", Project=str(ROOT / "SharedUi.props"))
    ET.ElementTree(tree).write(project, encoding="utf-8")
    clean_env = dict(os.environ)
    for key in ("LaveyanaMauiUiVersion", "EnableOwnedWorkspace", "LaveyanaMauiUiSource", "UseSharedLaveyanaUi",
                "EnableFiveZoneWorkspace", "EnableSharedListQueries"):
        clean_env.pop(key, None)
    for name, version, enabled, source, shared, expected in cases:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                "-t:ValidateOwnedWorkspaceDependencies",
                f"-p:LaveyanaMauiUiSource={source}", f"-p:UseSharedLaveyanaUi={shared}"]
        if version:
            args.append(f"-p:LaveyanaMauiUiVersion={version}")
        if enabled:
            args.append(f"-p:EnableOwnedWorkspace={enabled}")
        result = subprocess.run(args, cwd=ROOT, env=clean_env, text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected result {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableOwnedWorkspace requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: failure was not the intended dependency validation\n{result.stdout}\n{result.stderr}")
        print(f"OK: {name}")
