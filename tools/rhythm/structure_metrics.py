"""Measure full-reference phrase boundaries separately from semantic labels.

The two diagnostic tolerances are fixed and not deployment acceptance gates.
Reference labels may be null; an unknown reference is not a negative label.
"""
from rhythm_metrics import RATE, matching_pairs

TOLERANCES_MS = (500, 3000)
# Existing enum numeric values; intensity descriptors deliberately have no
# semantic equivalent. Drop is accepted in the reference, not emitted today.
KINDS = {1: "intro", 2: "outro", 3: "build_up", 4: "breakdown"}
LABELS = frozenset(KINDS.values()) | {"drop"}


def reference_sections(rows, total):
    """Validate an explicit full-track partition on the shared PCM clock."""
    if not isinstance(rows, list) or not rows:
        raise ValueError("missing structure reference")
    result, end = [], 0
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("invalid structure reference section")
        start, stop, label = row.get("start_frame"), row.get("end_frame"), row.get("label")
        if (type(start) is not int or type(stop) is not int or
                start != end or not start < stop <= total or "label" not in row or
                (label is not None and (not isinstance(label, str) or label not in LABELS))):
            raise ValueError("invalid structure reference partition or label")
        result.append((start, stop, label))
        end = stop
    if end != total:
        raise ValueError("incomplete structure reference")
    return result


def estimate_sections(rows, total):
    """Gaps in prediction coverage are allowed and have no semantic label."""
    if not isinstance(rows, list):
        raise ValueError("invalid estimated structure")
    result, end = [], 0
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("invalid estimated structure section")
        start, stop, kind = row.get("StartFrame"), row.get("EndFrame"), row.get("Kind")
        if (type(start) is not int or type(stop) is not int or type(kind) is not int or
                not end <= start < stop <= total or kind not in range(8)):
            raise ValueError("invalid estimated structure interval or kind")
        result.append((start, stop, KINDS.get(kind)))
        end = stop
    return result


def measure_structure(reference, estimate, total):
    # Exclude track endpoints. A contiguous boundary is counted once even
    # when adjacent estimates are both Unknown. Gap edges remain observable.
    def boundaries(sections):
        return sorted({frame for start, stop, _ in sections for frame in (start, stop)
                       if 0 < frame < total})

    refs, preds = boundaries(reference), boundaries(estimate)
    boundary = {ms: (len(matching_pairs(preds, refs, ms*RATE//1000)), len(refs), len(preds))
                for ms in TOLERANCES_MS}
    labeled = sum(stop-start for start, stop, label in reference if label is not None)
    predicted = sum(stop-start for start, stop, label in estimate if label is not None)
    predicted_on_labeled = correct = 0
    i = j = 0
    while i < len(reference) and j < len(estimate):
        a, b, label = reference[i]
        c, d, guess = estimate[j]
        overlap = max(0, min(b, d)-max(a, c))
        if label is not None and guess is not None:
            predicted_on_labeled += overlap
            if label == guess:
                correct += overlap
        if b <= d:
            i += 1
        if d <= b:
            j += 1
    return {"boundaries": boundary, "labeled_frames": labeled, "correct_frames": correct,
            "predicted_on_labeled_frames": predicted_on_labeled,
            "predicted_on_unlabeled_frames": predicted-predicted_on_labeled}


def aggregate_structure(rows):
    if not rows:
        return None

    def ratio(a, b):
        return a/b if b else None

    boundaries = {}
    for ms in TOLERANCES_MS:
        counts = [row["boundaries"][ms] for row in rows]
        positive = [(h,r,p) for h,r,p in counts if r]
        hits, refs, preds = (sum(x[i] for x in positive) for i in range(3))
        boundaries[ms] = dict(tracks_with_boundaries=len(positive), hits=hits,
                              references=refs, predictions=preds,
                              micro_precision=ratio(hits,preds), micro_recall=ratio(hits,refs),
                              micro_f1=ratio(2*hits,refs+preds),
                              negative_controls=len(counts)-len(positive),
                              false_boundaries_on_controls=sum(p for h,r,p in counts if not r))
    semantic = {field: sum(row[field] for row in rows) for field in
                ("labeled_frames", "correct_frames", "predicted_on_labeled_frames",
                 "predicted_on_unlabeled_frames")}
    known = semantic["labeled_frames"]
    guessed = semantic["predicted_on_labeled_frames"]
    correct = semantic["correct_frames"]
    semantic.update(coverage=ratio(guessed,known), accuracy=ratio(correct,known),
                    conditional_accuracy=ratio(correct,guessed))
    return dict(tracks=len(rows), boundary_tolerances_ms=boundaries, semantic=semantic)
