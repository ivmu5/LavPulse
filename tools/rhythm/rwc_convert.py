"""Derive an RWC Summary or Standard ZIP from a saved run without rerunning analysis."""
import argparse
import json
from pathlib import Path
from zipfile import BadZipFile, ZipFile, ZIP_DEFLATED

from rwc_summary import analysis_mode, describe, load_manifest, observations

MAX_DETAIL = 256 * 1024 * 1024


def standard_members(archives, declared):
    visited = set()
    fields = ("reference", "downbeats", "candidates", "Rhythm", "MusicalKey", "MusicProfile", "Timing")
    for source in archives:
        with ZipFile(source) as zip_source:
            for entry in zip_source.infolist():
                name = entry.filename.rsplit("/",1)[-1]
                if name not in declared:
                    continue
                old, reduced = declared[name]
                if name in visited or entry.file_size>MAX_DETAIL:
                    raise ValueError(f"Duplicate or oversized RWC details: {name}.")
                data = json.loads(zip_source.read(entry))
                if data["summary"]!=old:
                    raise ValueError(f"Manifest does not match {name}.")
                yield name, {"summary":reduced, **{field:data[field] for field in fields if field in data}, "trace":None}
                visited.add(name)
    if visited!=declared.keys():
        raise ValueError("Some track detail files are missing from the supplied parts.")


def convert(inputs, output, mode):
    base = load_manifest(inputs)
    originals, records = base["tracks"], []
    declared = {}
    for row in originals:
        name = row.get("details")
        new = {**row, "details":(name if mode=="standard" else None)}
        records.append(new)
        if mode=="standard":
            if not isinstance(name,str) or not name[:-5].isdigit() or not name.endswith(".json") or name in declared:
                raise ValueError("Standard conversion requires unique numbered detail files.")
            declared[name] = row, new
    node = {**base, "tracks": records, "reportMode":mode, "detailed":False,
            "analysisMode":analysis_mode(base), "derivedFromReportMode":base.get("reportMode"),
            "annotationDomain":base.get("annotationDomain","strict")}
    if "aggregate" not in base:
        paths = sorted({name for track in originals for name in (track.get("scores") or {})})
        aggregate = {}
        for name in paths:
            observations_for_path, counts = observations(base,name,include_missing=True)
            report = describe(base,observations_for_path,counts)
            aggregate[name] = {"overall":report["overall"], "by_archive":report["by_archive"]}
        node["derivedAggregate"] = aggregate
    # Open exclusively to avoid replacing a report or an input part.
    with output.open("xb") as destination:
        try:
            with ZipFile(destination, "w", compression=ZIP_DEFLATED, compresslevel=5) as writer:
                if mode=="standard":
                    for name, row in standard_members(inputs,declared):
                        writer.writestr(name,json.dumps(row,allow_nan=False,separators=(",",":")))
                writer.writestr("manifest.json",json.dumps(node,allow_nan=False,separators=(",",":")))
        except (Exception, KeyboardInterrupt):
            destination.close()
            output.unlink()
            raise


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("archives",type=Path,nargs="+")
    p.add_argument("--mode",choices=("summary","standard"),required=True)
    p.add_argument("--output",type=Path,required=True)
    a=p.parse_args()
    try:
        convert(a.archives,a.output,a.mode)
    except (OSError,ValueError,BadZipFile,KeyError,TypeError) as error:
        p.exit(2,f"{error}\n")


if __name__=="__main__":
    main()
