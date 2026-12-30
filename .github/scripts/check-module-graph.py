#!/usr/bin/env python3
"""Fast, conservative audit of checked-in project references and module metadata.

This is not MSBuild evaluation. All local conditional project edges are included,
so a cycle or forbidden dependency on any declared local path is rejected.
The only external project root is the optional MAUI UI source override.
"""
import argparse
import json
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path


CORE_PREFIX = "src/Laveyana.Audio"
PLAYBACK = "src/Laveyana.Audio.Playback/Laveyana.Audio.Playback.csproj"
IGNORED_DIRS = {"bin", "obj", ".git", ".vs"}


def project_files(root):
    return sorted(
        p.relative_to(root).as_posix()
        for folder in ("src", "samples", "tests", "tools")
        for p in (root / folder).rglob("*.csproj")
        if not IGNORED_DIRS.intersection(p.relative_to(root).parts)
    )


def local_path(root, value, project, owner, *, importing=False):
    """Resolve the repository's literal paths and known root overrides."""
    if value.startswith("$(LaveyanaMauiUiSource)/"):
        return None  # optional, external UI source checkout
    value = value.replace("$(LavPulseSourceRoot)", str(root))
    value = value.replace("$(MSBuildProjectDirectory)", str((root / project).parent))
    value = value.replace("$(MSBuildThisFileDirectory)", str((root / owner).parent) + "/")
    if "$(" in value or "*" in value or ";" in value or "%" in value:
        raise ValueError(f"{owner}: unsupported project/import path: {value}")
    base = (root / (owner if importing else project)).parent
    resolved = (base / value.replace("\\", "/")).resolve()
    try:
        return resolved.relative_to(root).as_posix()
    except ValueError as exc:
        raise ValueError(f"{owner}: unrecognized external reference: {value}") from exc


def nearest(root, project, name):
    directory = (root / project).parent
    while directory.is_relative_to(root):
        candidate = directory / name
        if candidate.is_file():
            return candidate.relative_to(root).as_posix()
        if directory == root:
            break
        directory = directory.parent
    return None


def read_edges(root, project):
    refs, external, packages, visited = set(), set(), set(), set()

    def visit(owner):
        if owner in visited:
            return
        visited.add(owner)
        tree = ET.parse(root / owner)
        for node in tree.iter():
            if node.tag.endswith("}ProjectReference") or node.tag == "ProjectReference":
                value = node.get("Include")
                if not value:
                    if node.get("Remove") or node.get("Update"):
                        raise ValueError(f"{owner}: conditional reference mutation needs explicit audit support")
                    continue
                target = local_path(root, value, project, owner)
                if target is None:
                    external.add(value)
                else:
                    if not (root / target).is_file():
                        raise ValueError(f"{owner}: missing project reference {target}")
                    refs.add(target)
            elif node.tag.endswith("}PackageReference") or node.tag == "PackageReference":
                package = node.get("Include") or node.get("Update")
                if package:
                    packages.add(package)
            elif node.tag.endswith("}Import") or node.tag == "Import":
                value = node.get("Project")
                if not value:
                    continue
                target = local_path(root, value, project, owner, importing=True)
                if target is None:
                    external.add(value)
                else:
                    if not (root / target).is_file():
                        raise ValueError(f"{owner}: missing import {target}")
                    visit(target)

    for name in ("Directory.Build.props", "Directory.Build.targets"):
        path = nearest(root, project, name)
        if path:
            visit(path)
    visit(project)
    return refs, external, packages


def closure(project, graph):
    reached, stack = set(), list(graph.get(project, ()))
    while stack:
        item = stack.pop()
        if item not in reached:
            reached.add(item)
            stack.extend(graph.get(item, ()))
    return reached


def under(path, directory):
    return path.startswith(directory.rstrip("/") + "/")


def audit(root):
    root = root.resolve()
    catalog = json.loads((root / "modules.json").read_text(encoding="utf-8"))
    if catalog.get("schemaVersion") != 1:
        raise ValueError("Unsupported module catalog schema")
    modules = catalog["modules"]
    errors = []
    ids, assemblies, registered = set(), set(), {}
    graph, externals, packages = {}, {}, {}
    for project in project_files(root):
        graph[project], externals[project], packages[project] = read_edges(root, project)
    solution = {node.get("Path") for node in ET.parse(root / "LavPulse.slnx").iter("Project")}
    workflow = (root / ".github/workflows/build.yml").read_text(encoding="utf-8")

    for project, refs in graph.items():
        missing = refs.difference(graph)
        if missing:
            errors.append(f"{project}: project references outside discovered roots: {sorted(missing)}")
        if project in closure(project, graph):
            errors.append(f"{project}: circular reference")

    for module in modules:
        key, assembly = module["id"], module["assembly"]
        if key in ids or assembly in assemblies:
            errors.append(f"{key}: duplicate id or assembly {assembly}")
        ids.add(key)
        assemblies.add(assembly)
        roots = module["roots"]
        for path in roots + [module["contract"]] + module.get("relatedFiles", []) + module["consumers"]:
            if not (root / path).exists():
                errors.append(f"{key}: missing catalog path {path}")
        matches = [f"{folder}/{assembly}.csproj" for folder in roots
                   if f"{folder}/{assembly}.csproj" in graph]
        if len(matches) != 1:
            errors.append(f"{key}: expected one primary project, found {matches}")
            continue
        project = matches[0]
        if project in registered:
            errors.append(f"{key}: duplicate primary project {project}")
        registered[project] = key
        for owned in (p for p in graph if any(under(p, folder) for folder in roots)):
            if owned not in solution:
                errors.append(f"{key}: owned project missing from solution: {owned}")
        for field in ("check", "consumerCheck"):
            if not module.get(field) or module[field] not in workflow:
                errors.append(f"{key}: {field} not registered in fast CI")

        declared = set(module["dependencies"])
        actual = graph[project]
        if len(declared) != len(module["dependencies"]) or declared != actual:
            errors.append(f"{key}: dependency mismatch; undeclared {sorted(actual - declared)}, "
                          f"stale {sorted(declared - actual)}")

        required = {p for p, refs in graph.items() if project in refs and
                    not any(under(p, folder) for folder in roots)}
        consumers = set(module["consumers"])
        if len(consumers) != len(module["consumers"]):
            errors.append(f"{key}: duplicate consumers")
        if required - consumers:
            errors.append(f"{key}: missing direct consumers {sorted(required - consumers)}")
        for consumer in consumers:
            if project not in closure(consumer, graph):
                errors.append(f"{key}: consumer has no reference path to module: {consumer}")

    audio_projects = {p for p in graph if p.startswith(CORE_PREFIX)
                      and (p.split("/")[1] == "Laveyana.Audio" or
                           p.split("/")[1].startswith("Laveyana.Audio."))}
    unregistered = audio_projects.difference(registered)
    if unregistered:
        errors.append(f"Audio projects missing from catalog: {sorted(unregistered)}")

    # Exact dependency lists track intended edges; these policies also reject
    # a forbidden transitive edge even if someone updates the catalog to match.
    for project in audio_projects:
        reached = closure(project, graph)
        if any(under(p, "samples") or under(p, "tests") or under(p, "tools") or
               under(p, "src/LavPulse.Controls") for p in reached):
            errors.append(f"{project}: product, test, tool or UI dependency")
        if any(externals.get(p) for p in reached | {project}):
            errors.append(f"{project}: external UI source dependency")
        for owner in reached | {project}:
            for package in packages.get(owner, ()):
                name = package.casefold()
                if name.startswith(("microsoft.maui", "laveyana.maui", "laveyana.audio", "laveyana.lavpulse")):
                    errors.append(f"{project}: hidden audio or UI package dependency {package} in {owner}")
        if project != PLAYBACK and PLAYBACK in reached:
            errors.append(f"{project}: independent module depends on Playback")
        assembly = Path(project).stem
        forbidden_suffixes = {
            "Laveyana.Audio": ("*",),
            "Laveyana.Audio.Analysis.Pipeline": (
                ".Decoding", ".Caching", ".Catalog", ".Metadata",
                ".Storage", ".Analysis.Scheduling", ".Analysis.Encoded"),
            "Laveyana.Audio.Analysis.Encoded": (".Storage", ".Analysis.Scheduling"),
            "Laveyana.Audio.Storage": (".Analysis.Encoded", ".Analysis.Pipeline", ".Analysis.Scheduling"),
            "Laveyana.Audio.Playback": (".Storage", ".Analysis.Scheduling"),
        }.get(assembly, ())
        for target in reached:
            name = Path(target).stem
            if "*" in forbidden_suffixes or any(name == "Laveyana.Audio" + suffix for suffix in forbidden_suffixes):
                errors.append(f"{project}: forbidden dependency {target}")

    return errors, len(graph), len(audio_projects), sum(map(len, graph.values()))


def self_test():
    with tempfile.TemporaryDirectory() as folder:
        root = Path(folder)
        core = "src/Laveyana.Audio/Laveyana.Audio.csproj"
        module = "src/Laveyana.Audio.Analysis.Pipeline/Laveyana.Audio.Analysis.Pipeline.csproj"
        app = "samples/App/App.csproj"
        props = "samples/App/App.props"

        def write(path, content):
            target = root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(content, encoding="utf-8")

        def model(key, project, dependencies, consumers):
            assembly = Path(project).stem
            directory = str(Path(project).parent.as_posix())
            contract = directory + "/MODULE.md"
            write(contract, "# Contract")
            return dict(id=key, assembly=assembly, roots=[directory], contract=contract,
                        dependencies=dependencies, consumers=consumers, check="dotnet run --project checks",
                        consumerCheck="dotnet run --project checks")

        write("LavPulse.slnx", '<Solution><Project Path="' + core + '"/><Project Path="' + module + '"/></Solution>')
        write(".github/workflows/build.yml", "run: dotnet run --project checks")
        write(core, "<Project />")
        write(module, '<Project><ItemGroup><ProjectReference Include="../Laveyana.Audio/Laveyana.Audio.csproj" /></ItemGroup></Project>')
        write(app, '<Project><Import Project="App.props" /></Project>')
        write(props, '<Project><ItemGroup><ProjectReference Include="../../' + module + '" /></ItemGroup></Project>')
        modules = [model("core", core, [], [module]), model("pipeline", module, [core], [app])]
        def save():
            write("modules.json", json.dumps(dict(schemaVersion=1, modules=modules)))
        save()
        assert audit(root)[0] == [], "valid graph or imported consumer rejected"
        modules[0]["consumers"] = []
        save()
        assert any("missing direct consumers" in e for e in audit(root)[0])
        modules[0]["consumers"] = [module]
        modules[1]["dependencies"] = []
        save()
        assert any("dependency mismatch" in e for e in audit(root)[0])
        modules[1]["dependencies"] = [core]
        write(core, '<Project><ItemGroup><ProjectReference Include="../Laveyana.Audio.Analysis.Pipeline/Laveyana.Audio.Analysis.Pipeline.csproj"/></ItemGroup></Project>')
        save()
        errors = audit(root)[0]
        assert any("circular reference" in e for e in errors)
        assert any("forbidden dependency" in e for e in errors)
        write(core, '<Project><ItemGroup><PackageReference Include="Microsoft.Maui.Controls" Version="1"/></ItemGroup></Project>')
        assert any("hidden audio or UI package" in e for e in audit(root)[0])
        write(core, "<Project />")
        assert audit(root)[0] == [], "graph did not recover"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    args = parser.parse_args()
    try:
        self_test()
        errors, count, audio_count, edges = audit(args.root)
    except (OSError, ValueError, KeyError, ET.ParseError, AssertionError) as exc:
        print(f"Module audit failed: {exc}", file=sys.stderr)
        return 1
    if errors:
        print("\n".join(errors), file=sys.stderr)
        return 1
    print(f"OK: {audio_count} audio modules, {count} local projects, {edges} project references; "
          "catalog, direct consumers, cycles and independent boundaries verified.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
