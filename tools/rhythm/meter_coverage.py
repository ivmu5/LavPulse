"""Decompose missed downbeats without treating abstention as incorrect meter.

The complete reference must be on the same PCM clock as both emitted series.
A matched downbeat is counted once; for each miss, first check whether a
confirmed beat exists, then whether its rhythm region emitted any downbeats.
"""
from bisect import bisect_right

from rhythm_metrics import matching_pairs

KEYS = ("matched", "missing_confirmed_beat", "no_downbeats_in_region",
        "emitted_region_phase_or_timing_miss", "unknown_region")


def checked_regions(rows, total):
    regions = []
    end = 0
    for start, stop in rows:
        if type(start) is not int or type(stop) is not int or not end <= start < stop <= total:
            raise ValueError("invalid or overlapping rhythm region")
        regions.append((start, stop))
        end = stop
    return regions


def decompose(reference_downbeats, confirmed, downbeats, regions, tolerance):
    result = dict.fromkeys(KEYS, 0)
    matched = {j for _, j in matching_pairs(downbeats, reference_downbeats, tolerance)}
    available = {j: i for i, j in matching_pairs(confirmed, reference_downbeats, tolerance)}
    starts = [start for start, _ in regions] if regions is not None else []
    def region_of(frame):
        index = bisect_right(starts, frame)-1
        return index if index >= 0 and frame < regions[index][1] else None
    emitted = {region_of(frame) for frame in downbeats}
    for j in range(len(reference_downbeats)):
        if j in matched:
            key = "matched"
        elif j not in available:
            key = "missing_confirmed_beat"
        elif (region := region_of(confirmed[available[j]])) is None:
            key = "unknown_region"
        elif region in emitted:
            key = "emitted_region_phase_or_timing_miss"
        else:
            key = "no_downbeats_in_region"
        result[key] += 1
    return result
