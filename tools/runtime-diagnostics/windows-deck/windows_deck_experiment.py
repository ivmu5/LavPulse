#!/usr/bin/env python3
"""Build isolated LavPulse deck variants and replay the real WinUI visual transition."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time


BASE = "ce87cd9d3c1febbb69f0d93d35479b9767a2ab43"
CLIP = "71a4a143fdf15edcc0852a5552feee30bc9ea391"
DISPATCH = "98524f38e58005d73c62c8e67c4f5acf9ba73660"
POST_227 = "5f80048faa1dceb51bfeba38d5129e392b9852bb"
REVISIONS = {
    "pre220": "6f8f374d6485f46b2f16d591d4a6767281644b29",
    "introduced": "d3fc90305afef57f472bd464ef0170982d963c9d",
    "pre226": "58803560d98c5c8fcf3a0b87f64f869e5381c754",
    "baseline": BASE,
    "A": CLIP,
    "B": DISPATCH,
    "C": DISPATCH,
    "D": BASE,
    "E": POST_227,
    "master": POST_227,
    "A-overview": BASE,
    "A-exit": BASE,
}
DECK = "src/LavPulse.Controls/Views/Decks/DeckView.cs"
ANIMATION = "src/LavPulse.Controls/Views/Player/PlayerView.Animation.cs"
APP = "samples/LavPulse"
HERE = Path(__file__).resolve().parent


def run(*args, cwd, capture=False, **kwargs):
    return subprocess.run(args, cwd=cwd, check=True, stdout=subprocess.PIPE if capture else None,
                          **kwargs).stdout


def apply_case(repo, checkout, case):
    if case == "D":
        patch = (HERE / "waveform-guards.patch").read_text(encoding="utf-8").encode("utf-8")
        run("git", "apply", "--unidiff-zero", "--check", "-", cwd=checkout, input=patch)
        run("git", "apply", "--unidiff-zero", "-", cwd=checkout, input=patch)
    elif case in ("C", "A-overview", "A-exit"):
        files = {"C": [DECK, ANIMATION], "A-overview": [DECK], "A-exit": [ANIMATION]}[case]
        patch = run("git", "diff", "--binary", BASE, CLIP, "--", *files, cwd=repo, capture=True)
        if not patch:
            raise RuntimeError(f"Missing clip change for {case}")
        run("git", "apply", "--check", "-", cwd=checkout, input=patch)
        run("git", "apply", "-", cwd=checkout, input=patch)


def replace_once(path, old, new):
    text = path.read_text(encoding="utf-8")
    if text.count(old) != 1:
        raise RuntimeError(f"Probe insertion point changed in {path.name}")
    path.write_text(text.replace(old, new), encoding="utf-8", newline="\n")


def install_probe(checkout, case):
    app = checkout / APP
    native = app / "Platforms" / "Windows"
    fixture = native / "WindowsDeckProbe.cs"
    shutil.copyfile(HERE / "WindowsDeckProbe.cs", fixture)
    if case in ("pre220", "introduced"):
        # Compare these revisions with the same playback UI inputs.
        replace_once(fixture, "                view.PrepareNextCover(next.Track);\n", "")
    replace_once(app / "App.cs", "        var page = new MainPage();",
                 "#if WINDOWS\n        if (WinUI.WindowsDeckProbe.Enabled) return WinUI.WindowsDeckProbe.CreateWindow();\n"
                 "#endif\n        var page = new MainPage();")
    replace_once(native / "Program.cs", 'FindOrRegisterForKey("Laveyana.LavPulse.Player")',
                 'FindOrRegisterForKey(WindowsDeckProbe.Enabled ? "Laveyana.LavPulse.DeckProbe" : "Laveyana.LavPulse.Player")')
    identity = "        WindowsMediaIdentity.Initialize(executable);\n        if (executable is not null) WindowsFileAssociation.Initialize(executable);"
    replace_once(native / "App.xaml.cs", identity,
                 "        if (!WindowsDeckProbe.Enabled)\n        {\n" +
                 "\n".join("    " + line for line in identity.splitlines()) + "\n        }")


def save(path, result):
    path.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def run_probe(executable, results, turns, fps):
    env = os.environ | {"LAVPULSE_DECK_PROBE_RESULT": str(results / "probe-state.json"),
                        "LAVPULSE_DECK_PROBE_TURNS": str(turns), "LAVPULSE_DECK_PROBE_FPS": str(fps)}
    started = time.monotonic()
    process = subprocess.Popen([str(executable)], cwd=executable.parent, env=env)
    try:
        code = process.wait(timeout=45 + turns * 3)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait()
        return {"status": "timeout", "processId": process.pid}
    state_path = results / "probe-state.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    exit_code = code & 0xFFFFFFFF
    if exit_code == 0xC000027B:
        status = "stowed_exception"
    elif code == 0 and state.get("stage") == "completed" and state.get("completed") == turns:
        status = "completed"
    elif state.get("stage") == "probe_error":
        status = "probe_error"
    else:
        status = "incomplete"
    return {"status": status, "exitCode": f"0x{exit_code:08X}", "processId": process.pid,
            "elapsedSeconds": round(time.monotonic() - started, 3), "state": state}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--case", choices=REVISIONS, required=True)
    parser.add_argument("--repo", type=Path, default=Path.cwd())
    parser.add_argument("--output", type=Path, required=True, help="New directory for output")
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Debug")
    parser.add_argument("--turns", type=int, default=100, choices=range(1, 501), metavar="1..500")
    parser.add_argument("--fps", type=int, choices=(30, 60, 120), default=60)
    parser.add_argument("--master-revision", help="Pinned master SHA for case master")
    parser.add_argument("--prepare-only", action="store_true", help="Validate patches without building")
    parser.add_argument("--manual-build", action="store_true", help="Publish an executable without synthetic replay")
    args = parser.parse_args()
    if not args.prepare_only and os.name != "nt":
        parser.error("The build and replay require Windows. Patch preparation is cross-platform.")
    if args.master_revision and args.case != "master":
        parser.error("--master-revision applies to case master only.")
    repo = args.repo.resolve()
    revision = args.master_revision or REVISIONS[args.case]
    if len(revision) != 40 or any(c not in "0123456789abcdef" for c in revision):
        parser.error("Supply a full lowercase commit SHA.")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    results = output / "results"
    results.mkdir()
    metadata = {"case": args.case, "revision": revision, "configuration": args.configuration,
                "turns": args.turns, "fps": args.fps, "probeEnabled": not args.manual_build,
                "prepareCover": args.case not in ("pre220", "introduced")}
    save(results / "variant.json", metadata)
    # Keep one private checkout per case. Only the newly allocated worktree is removed.
    with tempfile.TemporaryDirectory(prefix="lp-deck-") as temporary:
        checkout = Path(temporary) / "source"
        if args.case in ("A", "B", "C", "A-overview", "A-exit"):
            # The research branch tips are not ancestors of master.
            for commit in {revision, CLIP}:
                if subprocess.run(["git", "cat-file", "-e", f"{commit}^{{commit}}"], cwd=repo).returncode:
                    run("git", "fetch", "--no-tags", "origin", commit, cwd=repo)
        run("git", "-c", "core.autocrlf=false", "worktree", "add", "--detach", str(checkout), revision, cwd=repo)
        try:
            apply_case(repo, checkout, args.case)
            # This difference excludes identical probe wiring across runnable variants.
            (results / "variant.patch").write_bytes(run("git", "diff", "--binary", cwd=checkout, capture=True))
            if not args.manual_build:
                install_probe(checkout, args.case)
            if args.prepare_only:
                print(f"Prepared {args.case} at {revision}")
                return
            metadata["dotnetSdk"] = run("dotnet", "--version", cwd=checkout, capture=True).decode().strip()
            save(results / "variant.json", metadata)
            published = output / "app"
            run("dotnet", "publish", f"{APP}/LavPulse.csproj", "-c", args.configuration,
                "-p:RuntimeIdentifierOverride=win-x64", "-p:Platform=x64", "-o", str(published), cwd=checkout)
            executable = published / "Laveyana.LavPulse.exe"
            if not executable.is_file() or not (published / "Microsoft.UI.Xaml.dll").is_file():
                raise RuntimeError("The Windows package is incomplete")
            if not args.manual_build:
                outcome = run_probe(executable, results, args.turns, args.fps)
                save(results / "outcome.json", outcome)
                print(json.dumps(outcome, ensure_ascii=False))
        finally:
            run("git", "worktree", "remove", "--force", str(checkout), cwd=repo)


if __name__ == "__main__":
    main()
