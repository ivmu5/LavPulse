"""Descriptive score reliability, not a fitted probability calibration."""

from math import isfinite

# These are reporting conventions, not production decision thresholds.
BIN_EDGES = (0., .2, .4, .6, .8, 1.)
GRID_SUCCESS_F1 = .8


def score_value(value):
    if value is None:
        return None
    if type(value) not in (int, float) or not isfinite(value) or not 0 <= value <= 1:
        raise ValueError("confidence must be a finite score in [0, 1]")
    return float(value)


def describe(observations):
    """Each labeled observation is (score or None for abstention, success).

    Empty and missing-score bins remain visible. Successful abstentions are
    counted in the total, but are never treated as confident predictions.
    """
    bins = [[] for _ in BIN_EDGES[1:]]
    missing = outcomes = total = 0
    for value, success in observations:
        total += 1
        outcomes += bool(success)
        value = score_value(value)
        if value is None:
            missing += 1
            continue
        index = next(i for i, upper in enumerate(BIN_EDGES[1:])
                     if value < upper or i == len(bins) - 1)
        bins[index].append((value, bool(success)))
    rows = []
    for lower, upper, items in zip(BIN_EDGES, BIN_EDGES[1:], bins):
        n = len(items)
        correct = sum(success for _, success in items)
        rows.append(dict(lower=lower, upper=upper, count=n, successes=correct,
                         mean_score=sum(score for score, _ in items)/n if n else None,
                         success_rate=correct/n if n else None))
    high = rows[-1]
    return dict(labeled=total, scored=total-missing, missing_score=missing,
                successes=outcomes, high_score_failures=high["count"]-high["successes"],
                bins=rows)
