"""Local spectral winner margins on whole-track annotated references.

Never concatenate independently scored windows into a playback grid. Overlapping
windows within the same recording are correlated; counts are descriptive only.
"""
from collections import defaultdict

from confidence_audit import score_value
from report_regression import coordinates
from synthetic_report_regression import counts, csv_rows

MARGIN_EDGES = (0., .02, .05, .1, 1.)


def read_windows(bundle, prefix, entries, total):
    metadata = prefix + "rhythm-hypotheses.csv"
    beats = prefix + "hypothesis-beats.csv"
    if metadata not in entries and beats not in entries:
        return None
    if metadata not in entries or beats not in entries:
        raise ValueError("incomplete local hypothesis export")
    rows = {}
    groups = defaultdict(list)
    for row in csv_rows(bundle, metadata):
        identity = row["id"]
        start, end = int(row["start_frame"]), int(row["end_frame_exclusive"])
        if identity in rows or not 0 <= start < end <= total:
            raise ValueError("invalid hypothesis identity or interval")
        if row["family_only"] not in ("0", "1") or row["local_preferred"] not in ("0", "1"):
            raise ValueError("invalid hypothesis flag")
        item = dict(start=start, end=end, score=score_value(float(row["score"])),
                    preferred=row["local_preferred"] == "1", family_only=row["family_only"] == "1",
                    frames=[])
        rows[identity] = item
        groups[(start, end)].append(item)
    for row in csv_rows(bundle, beats):
        item = rows[row["id"]]
        frame = int(row["frame"])
        if not item["start"] <= frame < item["end"]:
            raise ValueError("hypothesis beat outside its window")
        item["frames"].append(frame)
    for item in rows.values():
        item["frames"] = coordinates(item["frames"], total)
    return list(groups.items())


def score_windows(windows, reference):
    results = []
    for (start, end), choices in windows:
        ref = reference[(reference >= start) & (reference < end)]
        regular = [item for item in choices if not item["family_only"]]
        winners = [item for item in regular if item["preferred"]]
        if len(ref) < 4 or len(regular) < 2 or len(winners) != 1:
            continue
        winner = winners[0]
        margin = winner["score"] - max(item["score"] for item in regular if item is not winner)
        # Match the local spectral score ranking; global/family path scores
        # are not comparable to this local ranking.
        if margin < -1e-6:
            raise ValueError("local preferred hypothesis is not highest spectral score")
        def f1(item):
            h, p, r = counts(item["frames"], ref, 70)
            return 2*h/(p+r)
        actual = f1(winner)
        oracle = max(map(f1, regular))
        results.append((max(0., margin), actual, oracle))
    return results


def describe_margins(rows, total_windows):
    bins = []
    for i, (lower, upper) in enumerate(zip(MARGIN_EDGES, MARGIN_EDGES[1:])):
        items = [row for row in rows if lower <= row[0] and
                 (row[0] < upper or i == len(MARGIN_EDGES)-2)]
        n = len(items)
        bins.append(dict(lower=lower, upper=upper, windows=n,
                         mean_selected_f1=sum(x[1] for x in items)/n if n else None,
                         mean_oracle_f1=sum(x[2] for x in items)/n if n else None,
                         alternative_gain_at_least_point05=sum(x[2]-x[1] >= .05 for x in items)))
    return dict(total_windows=total_windows, evaluated_windows=len(rows),
                excluded_windows=total_windows-len(rows), bins=bins,
                semantics="local spectral score gap; reference-dependent oracle; overlapping windows are not independent")
