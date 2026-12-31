"""Descriptive event-level reliability on complete beat/downbeat references.

Each emitted position is one observation. Match once per track and tolerance,
before binning; independently matching each bin would reuse reference events.
Unmatched reference events are counted separately from prediction confidence.
"""
from confidence_audit import describe, score_value
from rhythm_metrics import matching_pairs


def beat_scores(estimates, predicted, raw_confirmed):
    """Validate the optional evidence list against the exported C# grid contract."""
    if not estimates:
        return {}
    if ([row["Frame"] for row in estimates] != list(predicted) or
            any(type(row["Confirmed"]) is not bool for row in estimates) or
            [row["Frame"] for row in estimates if row["Confirmed"]] != list(raw_confirmed)):
        raise ValueError("beat evidence disagrees with exported grid")
    return {row["Frame"]: score_value(row.get("Confidence")) for row in estimates}


def event_row(reference, predicted, scores, tolerance):
    """Return private intermediate counts and labeled prediction observations."""
    matched = {i for i, _ in matching_pairs(predicted, reference, tolerance)}
    return (len(reference), len(predicted), len(matched),
            [(scores.get(frame), i in matched) for i, frame in enumerate(predicted)])


def summarize_events(rows):
    if not rows:
        return None
    references = sum(row[0] for row in rows)
    predictions = sum(row[1] for row in rows)
    matches = sum(row[2] for row in rows)
    return dict(tracks=len(rows), references=references, predictions=predictions,
                matches=matches, missed_references=references-matches,
                false_predictions=predictions-matches,
                precision=matches/predictions if predictions else None,
                recall=matches/references if references else None,
                event_micro_score_bins=describe(observation for row in rows for observation in row[3]))
