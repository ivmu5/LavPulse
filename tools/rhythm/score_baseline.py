"""Score fresh portable confirmed-grid exports with the existing RWC metrics.

Only fully annotated development/regression/train records and exact clocks are
supported by this adapter. Sparse taps continue using the report replay.
"""
import argparse
import hashlib
from collections import defaultdict
import json
from pathlib import Path

import numpy as np

from baseline_corpus import read_manifest, unique_object, validate
from confidence_audit import describe, GRID_SUCCESS_F1, score_value
from event_confidence import beat_scores, event_row, summarize_events
from rhythm_metrics import RATE
from structure_metrics import reference_sections, estimate_sections, measure_structure, aggregate_structure


def frames(value, total, name):
    if (not isinstance(value, list) or any(type(x) is not int or not 0 <= x < total for x in value)
            or any(a >= b for a, b in zip(value, value[1:]))):
        raise ValueError(f"invalid {name} frame coordinates")
    return np.asarray(value, dtype=np.int64)


def annotation(path, record, total):
    raw = path.read_bytes()
    if hashlib.sha256(raw).hexdigest() != record["annotation_sha256"]:
        raise ValueError(f"{record['id']}: annotation digest mismatch")
    data = json.loads(raw, object_pairs_hook=unique_object)
    if (data.get("schema") != 1 or data.get("sample_rate") != RATE
            or data.get("total_frames") != total or data.get("audio_sha256") != record["audio_sha256"]
            or data.get("coverage") != "whole-track"):
        raise ValueError(f"{record['id']}: annotation clock, identity or coverage mismatch")
    beats = (frames(data.get("beat_frames"), total, "reference beat")
             if "beats" in record["labels"] else None)
    if beats is not None and len(beats) in (1, 2, 3):
        raise ValueError(f"{record['id']}: incomplete reference series")
    down = (frames(data.get("downbeat_frames"), total, "reference downbeat")
            if "downbeats" in record["labels"] else None)
    if down is not None and (beats is None or not np.isin(down, beats).all()):
        raise ValueError(f"{record['id']}: downbeats must be annotated beats")
    key = data.get("key") if "key" in record["labels"] else None
    if "key" in record["labels"] and (not isinstance(key, dict) or type(key.get("tonic")) is not int
            or not 0 <= key["tonic"] <= 11 or key.get("mode") not in ("major", "minor")):
        raise ValueError(f"{record['id']}: invalid reference key")
    structure = (reference_sections(data.get("structure_sections"), total)
                 if "structure" in record["labels"] else None)
    return beats, down, key, structure


def count_summary(rows):
    if not rows:
        return None
    counts = np.asarray(rows, dtype=np.int64)
    hits, refs, preds = counts.sum(axis=0)
    h, r, p = counts.T
    macro_p = np.divide(h, p, where=p>0, out=np.zeros(len(rows))).mean()
    macro_r = np.divide(h, r, where=r>0, out=np.zeros(len(rows))).mean()
    macro_f = np.divide(2*h, r+p, where=r+p>0, out=np.zeros(len(rows))).mean()
    return dict(tracks=len(rows), hits=int(hits), references=int(refs), predictions=int(preds),
                macro_precision=float(macro_p), macro_recall=float(macro_r), macro_f1=float(macro_f),
                micro_precision=float(hits/preds) if preds else 0.,
                micro_recall=float(hits/refs) if refs else 0.,
                micro_f1=float(2*hits/(refs+preds)) if refs+preds else 0.)


def score(manifest_path, result):
    raw = manifest_path.read_bytes()
    manifest = json.loads(raw, object_pairs_hook=unique_object)
    rows = validate(manifest)
    part = result["split"]
    if (result.get("schema") != 1 or part not in ("train", "dev", "regression")
            or result["manifestSha256"] != hashlib.sha256(raw).hexdigest()
            or result["declaredSourceRevision"] != manifest["source_revision"]
            or result["corpusVersion"] != manifest["corpus_version"]
            or result["sampleRate"] != RATE):
        raise ValueError("baseline identity, split or clock mismatch")
    selected = {r["id"]: r for r in rows if r["split"] == part}
    output_rows = result["recordings"]
    if (not selected or len(output_rows) != len(selected)
            or {r["id"] for r in output_rows} != set(selected)):
        raise ValueError("missing, duplicate or unexpected result rows")
    measured, residuals = [], []
    by_genre = defaultdict(list)
    by_genre_residuals = defaultdict(list)
    beat20_counts, downbeat_counts, key_results, skipped, negatives, downbeat_negatives = [], [], [], [], [], []
    confidence = defaultdict(lambda: defaultdict(list))
    local_confidence = defaultdict(lambda: defaultdict(list))
    structure_results = defaultdict(list)
    for output in output_rows:
        record = selected[output["id"]]
        total = output["totalFrames"]
        if (type(total) is not int or total <= 0 or output["audioSha256"] != record["audio_sha256"]
                or output["annotationSha256"] != record["annotation_sha256"]):
            raise ValueError(f"{record['id']}: result identity or duration mismatch")
        if (record["annotation_origin"] not in ("independent", "synthetic")
                or not {"beats", "key", "structure"}.intersection(record["labels"])):
            skipped.append(record["id"])
            continue
        ref, down, key, structure = annotation(manifest_path.parent / record["annotation_path"], record, total)
        if structure is not None:
            predicted_structure = estimate_sections((output.get("musicProfile") or {}).get("Structure", []), total)
            structure_results[record["annotation_origin"]].append(
                measure_structure(structure, predicted_structure, total))
        signals = confidence[record["annotation_origin"]]
        if key is not None:
            estimated = output.get("musicalKey")
            correct = estimated is not None and estimated["Tonic"] == key["tonic"] and estimated["Mode"] == (
                0 if key["mode"] == "major" else 1)
            key_results.append((estimated is not None, correct))
            signals["key_exact"].append((score_value(estimated.get("Confidence")) if estimated else None, correct))
        if ref is None:
            continue
        # Key-only and structure-only annotations do not require the RWC
        # research stack. Keep the existing beat metrics on the same path.
        from rwc_study.study import TOLS, aggregate, f1_counts, local_tempos, measure

        rhythm = output["rhythm"]
        event_signals = local_confidence[record["annotation_origin"]]
        rhythm_score = score_value(rhythm.get("Confidence")) if rhythm["HasBeatGrid"] else None
        raw_confirmed = frames(rhythm["BeatFrames"], total, "confirmed beat")
        confirmed = raw_confirmed
        if not rhythm["HasBeatGrid"]:
            confirmed = np.empty(0, dtype=np.int64)
        if down is not None:
            meter = (output.get("musicProfile") or {}).get("Meter", [])
            starts = sorted({x for section in meter for x in section["Downbeats"]})
            predicted_down = frames(starts, total, "estimated downbeat")
            # This is the meter section's shared score, not a local probability.
            down_scores = {}
            for section in meter:
                value = score_value(section.get("Confidence"))
                for frame in section["Downbeats"]:
                    if frame in down_scores and down_scores[frame] != value:
                        down_scores[frame] = None
                    else:
                        down_scores[frame] = value
            event_signals["meter_section_score_on_downbeats70"].append(
                event_row(down, predicted_down, down_scores, 70*RATE//1000))
            if len(down):
                down_count = f1_counts(down/RATE, predicted_down, 70, reference_frames=down)
                downbeat_counts.append(down_count)
                # No distinct downbeat confidence currently exported. Report outcome
                # and missing score rather than substituting the rhythm score.
                hits, refs, preds = down_count
                signals["downbeat_f1_70"].append((None, 2*hits/(refs+preds) >= GRID_SUCCESS_F1))
            else:
                downbeat_negatives.append({"id": record["id"], "false_downbeats": int(len(predicted_down))})
        predicted = frames(rhythm["PredictedBeatFrames"], total, "predicted beat")
        scores = beat_scores(rhythm.get("BeatEstimates"), predicted, raw_confirmed)
        for ms in (20, 70):
            event_signals[f"confirmed_beats{ms}"].append(
                event_row(ref, confirmed, scores, ms*RATE//1000))
            event_signals[f"all_predicted_beats{ms}"].append(
                event_row(ref, predicted, scores, ms*RATE//1000))
        if not len(ref):
            negatives.append({"id": record["id"], "false_confirmed_beats": int(len(confirmed))})
            continue
        beat20_counts.append(f1_counts(ref/RATE, confirmed, 20, reference_frames=ref))
        duration = total / RATE
        centers = np.arange(4, duration-4, 4)
        seconds = ref/RATE
        stats, errors = measure({"reference": seconds, "row": {"duration": duration}},
                                confirmed, local_tempos(seconds, centers), centers, reference_frames=ref)
        stats["grid_median_bpm"] = stats["bpm"]
        stats["bpm"] = rhythm["Bpm"] if rhythm["HasBeatGrid"] and rhythm["Bpm"] > 0 else None
        stats["reference_bpm"] = 60/float(np.median(np.diff(seconds)))
        hits, refs, preds = stats["counts"][TOLS.index(70)]
        signals["confirmed_grid_f1_70"].append((rhythm_score, 2*hits/(refs+preds) >= GRID_SUCCESS_F1))
        # A global BPM success event is only meaningful for approximately
        # constant reference tempo. The 90%/4% criterion is descriptive and
        # is deliberately not applied to the variable-tempo recordings.
        intervals = np.diff(ref)
        median = np.median(intervals)
        if np.mean(abs(intervals/median-1) <= .04) >= .9:
            bpm = stats["bpm"]
            correct = bpm is not None and abs(bpm/stats["reference_bpm"]-1) <= .04
            signals["stable_global_tempo_shared_rhythm_score"].append((rhythm_score, correct))
        stats.update(id=record["id"], group=record["group"], genre=record["genre"])
        measured.append(stats)
        residuals.append(errors)
        by_genre[record["genre"]].append(stats)
        by_genre_residuals[record["genre"]].append(errors)
    return {
        "schema": 1, "sourceRevision": result["declaredSourceRevision"], "split": part,
        "manifestSha256": result["manifestSha256"],
        "beats": aggregate(measured, residuals) if measured else None,
        "by_genre": {genre: aggregate(items, by_genre_residuals[genre])
                     for genre, items in sorted(by_genre.items())},
        "tracks": measured, "beats20": count_summary(beat20_counts),
        "downbeats70": count_summary(downbeat_counts),
        "key": {"labeled": len(key_results), "available": sum(x[0] for x in key_results),
                "correct": sum(x[1] for x in key_results),
                "accuracy": sum(x[1] for x in key_results)/len(key_results)} if key_results else None,
        "structure_by_annotation_origin": {origin: aggregate_structure(items)
                                           for origin, items in sorted(structure_results.items())},
        "confidence_audit": {
            "semantics": "descriptive heuristic scores, not calibrated probabilities",
            "whole_track_grid_success_f1": GRID_SUCCESS_F1,
            "stable_global_tempo_tolerance": .04,
            "reference_stable_interval_fraction": .9,
            "by_annotation_origin": {origin: {name: describe(items) for name, items in sorted(signals.items())}
                                     for origin, signals in sorted(confidence.items())},
        },
        "event_confidence_audit": {
            "semantics": "micro reliability of emitted events, not calibrated probabilities; predictions are diagnostic only",
            "by_annotation_origin": {origin: {name: summarize_events(items) for name, items in sorted(signals.items())}
                                     for origin, signals in sorted(local_confidence.items())},
        },
        "negative_controls": negatives, "downbeat_negative_controls": downbeat_negatives,
        "excluded_no_full_reference": skipped
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("result", type=Path)
    args = parser.parse_args()
    print(json.dumps(score(args.manifest, read_manifest(args.result)), indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
