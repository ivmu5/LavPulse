"""Derive an RWC Summary or Standard ZIP from a saved run without rerunning analysis."""
import argparse
import json
from pathlib import Path
from zipfile import BadZipFile, ZipFile, ZIP_DEFLATED

from rwc_report import open_report
from rwc_summary import analysis_mode, describe, observations

STANDARD_FIELDS = ("reference", "downbeats", "candidates", "Rhythm", "MusicalKey", "MusicProfile", "Timing")


def convert(inputs, output, mode):
    if mode not in ("summary", "standard"):
        raise ValueError(f"Unknown output mode: {mode!r}.")
    with open_report(inputs, require_details=mode == "standard") as report:
        if mode == "standard" and len(report.declared) != len(report.manifest["tracks"]):
            raise ValueError("Standard conversion requires detail files for every track.")
        write_report(report, output, mode)


def write_report(report, output, mode):
    base = report.manifest
    originals = base["tracks"]
    records = originals if mode == "standard" else [{**row, "details": None} for row in originals]
    node = {**base, "tracks": records, "reportMode":mode, "detailed":False,
            "analysisMode":analysis_mode(base), "derivedFromReportMode":base.get("reportMode"),
            "annotationDomain":base.get("annotationDomain","strict")}
    if "aggregate" not in base:
        paths = sorted({name for track in originals for name in (track.get("scores") or {})})
        aggregate = {}
        for name in paths:
            observations_for_path, counts = observations(base,name,include_missing=True)
            description = describe(base, observations_for_path, counts)
            aggregate[name] = {"overall": description["overall"], "by_archive": description["by_archive"]}
        node["derivedAggregate"] = aggregate
    # Open exclusively to avoid replacing a report or an input part.
    with output.open("xb") as destination:
        try:
            with ZipFile(destination, "w", compression=ZIP_DEFLATED, compresslevel=5) as writer:
                if mode=="standard":
                    for name, summary in report.declared.items():
                        detail = report.detail(name)
                        row = {"summary": summary, **{field: detail[field] for field in STANDARD_FIELDS if field in detail},
                               "trace": None}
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
