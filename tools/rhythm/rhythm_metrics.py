"""Matching and local-tempo metrics on the LavPulse PCM clock."""
import numpy as np

RATE = 48000


def series_counts(beats, taps, tolerance, rate, *, observation_padding=None):
    """Return match, prediction and tap counts within tap series.

    Inputs must be sorted. The chronological greedy match maximizes cardinality
    at fixed tolerance. Pass the same observation_padding (in frames) at
    every tolerance to compare F1 on a fixed set of predictions. The default
    uses the historical tolerance-dependent padding. Use timing_errors for
    minimum-error residuals.
    """
    if not len(taps):
        return 0, 0, 0
    matches = predicted = 0
    prediction_end = 0
    padding = tolerance if observation_padding is None else observation_padding
    for run in np.split(taps, np.flatnonzero(np.diff(taps) > 2 * rate) + 1):
        first = max(prediction_end, np.searchsorted(beats, run[0] - padding, side="left"))
        prediction_end = np.searchsorted(beats, run[-1] + padding, side="right")
        predicted += prediction_end - first
        i = first
        j = 0
        while i < prediction_end and j < len(run):
            delta = run[j] - beats[i]
            if delta > tolerance:
                i += 1
            elif delta < -tolerance:
                j += 1
            else:
                matches += 1
                i += 1
                j += 1
    return matches, predicted, len(taps)


def matching_pairs(beats, taps, tolerance):
    """Return (prediction index, reference index) for minimum-error maximum matching.

    Process each legal (beat, tap) edge once. The Fenwick tree stores the
    best chain ending in a prefix of taps. Decreasing tap order within
    a beat prevents an edge from reusing that same beat.
    """
    tree = [0] * (len(taps) + 1)
    counts, costs, previous, pairs = [0], [0], [0], [None]

    def better(a, b):
        return (counts[a], -costs[a]) > (counts[b], -costs[b])

    def query(index):
        best = 0
        while index:
            if better(tree[index], best):
                best = tree[index]
            index &= index - 1
        return best

    lower = upper = 0
    for i, beat in enumerate(beats):
        while lower < len(taps) and taps[lower] < beat - tolerance:
            lower += 1
        upper = max(lower, upper)
        while upper < len(taps) and taps[upper] <= beat + tolerance:
            upper += 1
        for j in range(upper - 1, lower - 1, -1):
            parent = query(j)
            delta = int(taps[j] - beat)
            node = len(pairs)
            counts.append(counts[parent] + 1)
            costs.append(costs[parent] + abs(delta))
            previous.append(parent)
            pairs.append((i, j))
            k = j + 1
            while k < len(tree):
                if better(node, tree[k]):
                    tree[k] = node
                k += k & -k

    result = []
    node = query(len(taps))
    while node:
        result.append(pairs[node])
        node = previous[node]
    return result[::-1]


def timing_errors(beats, taps, tolerance):
    """Signed tap-minus-beat residuals, using the same one-to-one assignment."""
    return np.asarray([int(taps[j])-int(beats[i])
                       for i, j in matching_pairs(beats, taps, tolerance)], dtype=np.int64)


def local_tempos(x, centers):
    steps = np.diff(x)
    middle = (x[1:] + x[:-1]) * .5
    left, right = np.searchsorted(middle, centers-4), np.searchsorted(middle, centers+4)
    return np.array([60/np.median(steps[a:b]) if b-a>=4 else np.nan for a,b in zip(left,right,strict=True)])
