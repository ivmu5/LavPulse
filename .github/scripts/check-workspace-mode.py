"""Check both validation and the evaluated Workspace mode/compile symbol, without restore."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
# name, package override, mode override, source, shared, five-zone, success, owned
cases = [
    ("default pin uses owned", "", "", "", "true", "", True, True),
    ("prior audited package", "1.26.12.3", "true", "", "true", "", True, True),
    ("prior package explicit legacy", "1.26.12.3", "false", "", "true", "", True, False),
    ("older package defaults legacy", "1.26.12.1", "", "", "true", "", True, False),
    ("reject older package", "1.26.12.1", "true", "", "true", "", False, True),
    ("compatible candidate default", "1.26.12.2", "", "", "true", "", True, True),
    ("later stable package", "1.27.1.1", "", "", "true", "", True, True),
    ("pinned compatible source", "1.26.12.1", "true", "candidate-source", "true", "", True, True),
    ("shared UI disabled defaults legacy", "1.26.12.3", "", "", "false", "", True, False),
    ("reject disabled shared UI", "1.26.12.3", "true", "", "false", "", False, False),
    ("reject disabled shared UI with source", "1.26.12.1", "true", "candidate-source", "false", "", False, False),
    ("five-zone disabled defaults legacy", "1.26.12.3", "", "", "true", "false", True, False),
]
with tempfile.TemporaryDirectory() as directory:
    project = Path(directory) / "WorkspaceMode.proj"
    tree = ET.Element("Project")
    ET.SubElement(tree, "Import", Project=str(ROOT / "SharedUi.props"))
    ET.ElementTree(tree).write(project, encoding="utf-8")
    clean_env = dict(os.environ)
    for key in ("LaveyanaMauiUiVersion", "EnableOwnedWorkspace", "LaveyanaMauiUiSource", "UseSharedLaveyanaUi",
                "EnableFiveZoneWorkspace", "EnableSharedListQueries", "EnableSharedUi126124", "EnableSharedAdaptiveOverlays", "EnableSharedCapturedPointerOverlays", "EnableSharedOverlayExit", "EnableSharedGuardDismissal",
                "EnableSharedNotificationBatches", "EnableSharedAdaptiveSettings"):
        clean_env.pop(key, None)
    for name, version, enabled, source, shared, five_zone, expected, owned in cases:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                f"-p:LaveyanaMauiUiSource={source}", f"-p:UseSharedLaveyanaUi={shared}"]
        for key, value in (("LaveyanaMauiUiVersion", version), ("EnableOwnedWorkspace", enabled),
                           ("EnableFiveZoneWorkspace", five_zone)):
            if value:
                args.append(f"-p:{key}={value}")
        result = subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected result {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableOwnedWorkspace requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: failure was not the intended dependency validation\n{result.stdout}\n{result.stderr}")
        if expected:
            evaluation = subprocess.run(args + ["-getProperty:EnableOwnedWorkspace,DefineConstants"],
                                        cwd=ROOT, env=clean_env, text=True, capture_output=True, check=True)
            values = json.loads(evaluation.stdout)["Properties"]
            symbol = "LAVPULSE_OWNED_WORKSPACE" in values["DefineConstants"].split(";")
            if (values["EnableOwnedWorkspace"] == "true") != owned or symbol != owned:
                raise SystemExit(f"{name}: wrong mode or compile symbol: {values}")
        print(f"OK: {name}")

    # Exercise the new API independently from the existing workspace switch.
    for name, version, mode, source, opt_in, expected, symbol in [
        ("published old package stays compatible", "1.26.12.3", "true", "", "", True, False),
        ("new package enables candidate APIs", "1.26.12.4", "true", "", "", True, True),
        ("legacy mode excludes candidate APIs", "1.26.12.4", "false", "", "", True, False),
        ("older package rejects explicit new API opt-in", "1.26.12.3", "true", "", "true", False, False),
        ("compatible source explicit opt-in", "1.26.12.3", "true", "candidate-source", "true", True, True),
        ("source without opt-in stays compatible", "1.26.12.4", "true", "candidate-source", "", True, False),
        ("new package explicit opt-out", "1.26.12.4", "true", "", "false", True, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                f"-p:LaveyanaMauiUiVersion={version}", f"-p:EnableOwnedWorkspace={mode}",
                f"-p:LaveyanaMauiUiSource={source}", "-p:UseSharedLaveyanaUi=true"]
        if opt_in:
            args.append(f"-p:EnableSharedUi126124={opt_in}")
        result = subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected validation {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableSharedUi126124 requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: wrong validation error\n{result.stdout}\n{result.stderr}")
        if expected:
            evaluation = subprocess.run(args + ["-getProperty:EnableSharedUi126124,DefineConstants"],
                                        cwd=ROOT, env=clean_env, text=True, capture_output=True, check=True)
            values = json.loads(evaluation.stdout)["Properties"]
            if ("LAVPULSE_SHARED_UI_126124" in values["DefineConstants"].split(";")) != symbol:
                raise SystemExit(f"{name}: wrong candidate API symbol: {values}")
        print(f"OK: {name}")

    for name, source, prior, mode, expected, symbol in [
        ("adaptive compatible source", "candidate-source", "true", "true", True, True),
        ("adaptive old package rejected", "", "true", "true", False, False),
        ("adaptive requires earlier API flag", "candidate-source", "false", "true", False, False),
        ("adaptive excluded from legacy mode", "candidate-source", "true", "false", True, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                "-p:LaveyanaMauiUiVersion=1.26.12.4", f"-p:LaveyanaMauiUiSource={source}",
                "-p:UseSharedLaveyanaUi=true", f"-p:EnableOwnedWorkspace={mode}",
                f"-p:EnableSharedUi126124={prior}", "-p:EnableSharedAdaptiveOverlays=true"]
        result = subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected validation {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableSharedAdaptiveOverlays requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: wrong validation error")
        if expected:
            evaluation = subprocess.run(args + ["-getProperty:DefineConstants"],
                                        cwd=ROOT, env=clean_env, text=True, capture_output=True, check=True)
            if ("LAVPULSE_ADAPTIVE_OVERLAYS" in evaluation.stdout.strip().split(";")) != symbol:
                raise SystemExit(f"{name}: wrong adaptive symbol: {evaluation.stdout}")
        print(f"OK: {name}")

    for name, source, adaptive, mode, opt_in, expected, symbol in [
        ("captured pointer compatible source", "candidate-source", "true", "true", "true", True, True),
        ("captured pointer package rejected", "", "false", "true", "true", False, False),
        ("captured pointer requires adaptive contract", "candidate-source", "false", "true", "true", False, False),
        ("captured pointer excluded from legacy mode", "candidate-source", "true", "false", "true", True, False),
        ("captured pointer source defaults off", "candidate-source", "true", "true", "", True, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                "-p:LaveyanaMauiUiVersion=1.26.12.4", f"-p:LaveyanaMauiUiSource={source}",
                "-p:UseSharedLaveyanaUi=true", f"-p:EnableOwnedWorkspace={mode}",
                "-p:EnableSharedUi126124=true", f"-p:EnableSharedAdaptiveOverlays={adaptive}"]
        if opt_in:
            args.append(f"-p:EnableSharedCapturedPointerOverlays={opt_in}")
        result = subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected validation {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableSharedCapturedPointerOverlays requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: wrong validation error")
        if expected:
            evaluation = subprocess.run(args + ["-getProperty:DefineConstants"],
                                        cwd=ROOT, env=clean_env, text=True, capture_output=True, check=True)
            if ("LAVPULSE_CAPTURED_POINTER_OVERLAYS" in evaluation.stdout.strip().split(";")) != symbol:
                raise SystemExit(f"{name}: wrong captured pointer symbol: {evaluation.stdout}")
        print(f"OK: {name}")

    # A package update must activate both contracts without source-only overrides.
    for name, version, mode, overrides, expected in [
        ("1.26.12.4 retains compatibility", "1.26.12.4", "true", {}, (True, False, False)),
        ("1.26.12.5 activates overlay contracts", "1.26.12.5", "true", {}, (True, True, True)),
        ("later package retains contracts", "1.27.1.1", "true", {}, (True, True, True)),
        ("new package with legacy mode", "1.26.12.5", "false", {}, (False, False, False)),
        ("adaptive opt-out also disables captured pointer", "1.26.12.5", "true",
         {"EnableSharedAdaptiveOverlays": "false"}, (True, False, False)),
        ("captured pointer opt-out keeps adaptive", "1.26.12.5", "true",
         {"EnableSharedCapturedPointerOverlays": "false"}, (True, True, False)),
        ("earlier API opt-out disables both", "1.26.12.5", "true",
         {"EnableSharedUi126124": "false"}, (False, False, False)),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                f"-p:LaveyanaMauiUiVersion={version}", f"-p:EnableOwnedWorkspace={mode}",
                "-p:UseSharedLaveyanaUi=true", "-p:LaveyanaMauiUiSource="]
        args.extend(f"-p:{key}={value}" for key, value in overrides.items())
        subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                       text=True, capture_output=True, check=True)
        evaluation = subprocess.run(args + ["-getProperty:DefineConstants"], cwd=ROOT, env=clean_env,
                                    text=True, capture_output=True, check=True)
        symbols = evaluation.stdout.strip().split(";")
        actual = tuple(symbol in symbols for symbol in
                       ("LAVPULSE_SHARED_UI_126124", "LAVPULSE_ADAPTIVE_OVERLAYS", "LAVPULSE_CAPTURED_POINTER_OVERLAYS"))
        if actual != expected:
            raise SystemExit(f"{name}: wrong package mode {actual}, expected {expected}")
        print(f"OK: {name}")

    for name, source, prior, mode, opt_in, expected, symbol in [
        ("exit compatible source", "candidate-source", "true", "true", "true", True, True),
        ("exit older package rejected", "", "true", "true", "true", False, False),
        ("exit requires point-era API", "candidate-source", "false", "true", "true", False, False),
        ("exit excluded from legacy mode", "candidate-source", "true", "false", "true", True, False),
        ("exit source defaults off", "candidate-source", "true", "true", "", True, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                "-p:LaveyanaMauiUiVersion=1.26.12.5", f"-p:LaveyanaMauiUiSource={source}",
                "-p:UseSharedLaveyanaUi=true", f"-p:EnableOwnedWorkspace={mode}",
                f"-p:EnableSharedUi126124={prior}"]
        if opt_in:
            args.append(f"-p:EnableSharedOverlayExit={opt_in}")
        result = subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected validation {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableSharedOverlayExit requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: wrong exit validation error")
        if expected:
            evaluation = subprocess.run(args + ["-getProperty:DefineConstants"],
                                        cwd=ROOT, env=clean_env, text=True, capture_output=True, check=True)
            if ("LAVPULSE_SHARED_OVERLAY_EXIT" in evaluation.stdout.strip().split(";")) != symbol:
                raise SystemExit(f"{name}: wrong exit symbol: {evaluation.stdout}")
        print(f"OK: {name}")

    for name, source, mode, opt_in, expected, symbol in [
        ("guard dismissal compatible source", "candidate-source", "true", "true", True, True),
        ("guard dismissal older package rejected", "", "true", "true", False, False),
        ("guard dismissal excluded from legacy mode", "candidate-source", "false", "true", True, False),
        ("guard dismissal source defaults off", "candidate-source", "true", "", True, False),
        ("guard dismissal explicit opt-out", "candidate-source", "true", "false", True, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                "-p:LaveyanaMauiUiVersion=1.26.12.5", f"-p:LaveyanaMauiUiSource={source}",
                "-p:UseSharedLaveyanaUi=true", f"-p:EnableOwnedWorkspace={mode}"]
        if opt_in:
            args.append(f"-p:EnableSharedGuardDismissal={opt_in}")
        result = subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != expected:
            raise SystemExit(f"{name}: unexpected validation {result.returncode}\n{result.stdout}\n{result.stderr}")
        if not expected and "EnableSharedGuardDismissal requires" not in result.stdout + result.stderr:
            raise SystemExit(f"{name}: wrong guard dismissal validation error")
        if expected:
            evaluation = subprocess.run(args + ["-getProperty:DefineConstants"],
                                        cwd=ROOT, env=clean_env, text=True, capture_output=True, check=True)
            if ("LAVPULSE_SHARED_GUARD_DISMISSAL" in evaluation.stdout.strip().split(";")) != symbol:
                raise SystemExit(f"{name}: wrong guard dismissal symbol: {evaluation.stdout}")
        print(f"OK: {name}")

    # The unified package enables both independent features without source flags.
    for name, version, mode, source, overrides, expected in [
        ("published default enables lifecycle APIs", "", "", "", {}, (True, True)),
        ("1.26.12.3 package compatibility", "1.26.12.3", "true", "", {}, (False, False)),
        ("1.26.12.5 excludes new lifecycle APIs", "1.26.12.5", "true", "", {}, (False, False)),
        ("1.26.12.6 activates lifecycle APIs", "1.26.12.6", "true", "", {}, (True, True)),
        ("later version activates lifecycle APIs", "1.27.1.1", "true", "", {}, (True, True)),
        ("1.26.12.6 legacy workspace", "1.26.12.6", "false", "", {}, (False, False)),
        ("source still requires opt-in", "1.26.12.6", "true", "candidate-source", {}, (False, False)),
        ("exit explicit opt-out", "1.26.12.6", "true", "", {"EnableSharedOverlayExit": "false"}, (False, True)),
        ("guard explicit opt-out", "1.26.12.6", "true", "", {"EnableSharedGuardDismissal": "false"}, (True, False)),
        ("point-era opt-out disables exit only", "1.26.12.6", "true", "", {"EnableSharedUi126124": "false"}, (False, True)),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                "-p:UseSharedLaveyanaUi=true", f"-p:LaveyanaMauiUiSource={source}"]
        for key, value in (("LaveyanaMauiUiVersion", version), ("EnableOwnedWorkspace", mode)):
            if value:
                args.append(f"-p:{key}={value}")
        args.extend(f"-p:{key}={value}" for key, value in overrides.items())
        subprocess.run(args + ["-t:ValidateOwnedWorkspaceDependencies"], cwd=ROOT, env=clean_env,
                       text=True, capture_output=True, check=True)
        evaluation = subprocess.run(args + ["-getProperty:DefineConstants"], cwd=ROOT, env=clean_env,
                                    text=True, capture_output=True, check=True)
        symbols = evaluation.stdout.strip().split(";")
        actual = tuple(symbol in symbols for symbol in
                       ("LAVPULSE_SHARED_OVERLAY_EXIT", "LAVPULSE_SHARED_GUARD_DISMISSAL"))
        if actual != expected:
            raise SystemExit(f"{name}: wrong lifecycle package mode {actual}, expected {expected}")
        print(f"OK: {name}")

    for name, version, shared, source, opt_in, valid, expected in [
        ("published default enables notification batches", "", "true", "", "", True, True),
        ("1.26.12.6 keeps the legacy notification path", "1.26.12.6", "true", "", "", True, False),
        ("1.26.12.6 rejects the batch API override", "1.26.12.6", "true", "", "true", False, False),
        ("1.26.12.7 packages enable the batch API", "1.26.12.7", "true", "", "", True, True),
        ("later packages enable the batch API", "1.27.1.1", "true", "", "", True, True),
        ("a compatible package can opt out", "1.26.12.7", "true", "", "false", True, False),
        ("source does not infer a batch API from the version", "1.26.12.7", "true", "candidate-source", "", True, False),
        ("source explicitly enables the batch API", "", "true", "candidate-source", "true", True, True),
        ("disabled shared UI excludes the batch API", "1.26.12.7", "false", "", "true", True, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                f"-p:UseSharedLaveyanaUi={shared}", f"-p:LaveyanaMauiUiSource={source}"]
        if version:
            args.append(f"-p:LaveyanaMauiUiVersion={version}")
        if opt_in:
            args.append(f"-p:EnableSharedNotificationBatches={opt_in}")
        validation = subprocess.run(args + ["-t:ValidateSharedNotificationBatchDependency"], cwd=ROOT,
                                    env=clean_env, text=True, capture_output=True)
        if (validation.returncode == 0) != valid:
            raise SystemExit(f"{name}: wrong validation result\n{validation.stdout}\n{validation.stderr}")
        if not valid:
            if "EnableSharedNotificationBatches requires" not in validation.stdout + validation.stderr:
                raise SystemExit(f"{name}: wrong validation failure")
            print(f"OK: {name}")
            continue
        evaluation = subprocess.run(args + ["-getProperty:DefineConstants"], cwd=ROOT,
                                    env=clean_env, text=True, capture_output=True, check=True)
        enabled = "LAVPULSE_SHARED_NOTIFICATION_BATCHES" in evaluation.stdout.strip().split(";")
        if enabled != expected:
            raise SystemExit(f"{name}: wrong notification API symbol")
        print(f"OK: {name}")

    for version, shared, source, requested, valid, enabled in [
        ("1.26.12.7", "true", "", "", True, False),
        ("1.26.12.7", "true", "", "true", False, False),
        ("1.26.12.8", "true", "", "", True, True),
        ("1.26.12.11", "true", "", "", True, True),
        ("1.26.12.11", "true", "", "false", True, False),
        ("1.26.12.11", "true", "", "true", True, True),
        ("1.26.12.11", "false", "", "", True, False),
        ("1.26.12.11", "false", "", "true", False, False),
        ("1.26.12.11", "true", "candidate-source", "", True, False),
        ("1.26.12.11", "true", "candidate-source", "false", True, False),
        ("1.26.12.11", "true", "candidate-source", "true", True, True),
        ("1.26.12.11", "false", "candidate-source", "true", False, False),
    ]:
        args = ["dotnet", "msbuild", str(project), "-nologo", "-v:quiet",
                f"-p:LaveyanaMauiUiVersion={version}",
                f"-p:UseSharedLaveyanaUi={shared}", f"-p:LaveyanaMauiUiSource={source}"]
        if requested:
            args.append(f"-p:EnableSharedAdaptiveSettings={requested}")
        result = subprocess.run(args + ["-t:ValidateSharedAdaptiveSettingsDependency"], cwd=ROOT, env=clean_env,
                                text=True, capture_output=True)
        if (result.returncode == 0) != valid:
            raise SystemExit(f"Adaptive settings validation failed\n{result.stdout}\n{result.stderr}")
        if valid:
            evaluation = subprocess.run(args + ["-getProperty:DefineConstants"], cwd=ROOT, env=clean_env,
                                        text=True, capture_output=True, check=True)
            if ("LAVPULSE_ADAPTIVE_SETTINGS" in evaluation.stdout.strip().split(";")) != enabled:
                raise SystemExit("Adaptive settings resolved the wrong source compatibility mode.")
        elif "EnableSharedAdaptiveSettings requires" not in result.stdout + result.stderr:
            raise SystemExit("Adaptive settings failed for an unrelated reason.")
        print(f"OK: adaptive settings shared={shared}, source={bool(source)}, requested={requested}")
