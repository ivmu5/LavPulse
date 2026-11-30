"""Annotation-free phase decoding and audio features for the offline RWC experiment."""
import numpy as np
from scipy.ndimage import gaussian_filter1d, uniform_filter1d
from scipy.signal import find_peaks
from sklearn.linear_model import LogisticRegression, Ridge
from sklearn.preprocessing import StandardScaler

RATE = 48000
HOP = 480
BASES = ("baseline", "joint", "hybrid")
CONTEXT = np.array([-8, -4, -2, 0, 2, 4, 8])


def normalize(x):
    mean = uniform_filter1d(x, size=201, axis=0, mode="nearest")
    return x / (x + np.maximum(0, mean) + 1e-6)


def evidence(audit, energy):
    if not len(audit) or len(audit) != len(energy):
        raise ValueError("The experiment requires complete, aligned audit and energy traces.")
    flux = normalize(np.asarray(audit, dtype=np.float64))
    energy = normalize(np.asarray(energy, dtype=np.float64))
    before = energy[np.maximum(0, np.arange(len(energy))-3)]
    rise = normalize(np.maximum(0, energy - before))
    return np.concatenate((flux, rise), axis=1).astype(np.float32)


def contextual(x, ticks):
    index = np.clip(ticks[:, None] + CONTEXT, 0, len(x)-1)
    return x[index].reshape(len(ticks), -1)


def label_samples(x, reference, rng):
    clock = np.arange(len(x)) * HOP
    dist, _ = nearest(reference, clock)
    # Exclude lead-in, tail and long gaps where negative labels are unreliable.
    lower = np.clip(np.searchsorted(reference, clock, side="right")-1, 0, len(reference)-2)
    normal = np.diff(reference)[lower] <= 2.5 * np.median(np.diff(reference))
    allowed = ((clock >= reference[0]) & (clock <= reference[-1])) & normal
    classes = ((dist <= 2*HOP) & allowed, (dist >= 9*HOP) & allowed)
    n = min(640, *(np.count_nonzero(c) for c in classes))
    i = np.concatenate([rng.choice(np.flatnonzero(c), size=n, replace=False) for c in classes])
    return contextual(x, i), np.repeat([1, 0], n)


def fit_events(blocks):
    x, y = (np.concatenate(items) for items in zip(*blocks, strict=True))
    scaler = StandardScaler().fit(x)
    event = LogisticRegression(C=.05, solver="lbfgs", max_iter=200).fit(scaler.transform(x), y)
    return scaler, event


def event_evidence(x, model):
    scaler, event = model
    phase = event.predict_proba(scaler.transform(contextual(x, np.arange(len(x)))))[:, 1]
    return gaussian_filter1d(phase, 0.8, mode="nearest")


def onset_signals(x):
    # Fixed controls. There are no music IDs, annotations or genre fields here.
    broadband = gaussian_filter1d(x[:, :5].mean(axis=1), 1.2, mode="nearest")
    bass = gaussian_filter1d(.55*x[:, 0]+.45*x[:, 1], 1.2, mode="nearest")
    envelope = gaussian_filter1d(.45*x[:, 5]+.35*x[:, 6]+.20*x[:, 7], 1.2, mode="nearest")
    return {"broad": broadband, "bass": bass, "rise": envelope}


def phase_refine(grid, signal, total, radius, smoothness, anchor):
    """Solve the anchored offset path exactly, preserving every beat index.

    Adjacent movement caps are disjoint, so no dynamic state can reorder beats.
    Shift candidates are relative to the original timestamps, keeping 48 kHz
    precision even though the displacement basis and signal use a 100 Hz clock.
    """
    if len(grid) <= 2 or not len(signal):
        return grid.copy()
    gaps = np.diff(grid)
    limits = np.r_[gaps[0], np.minimum(gaps[:-1], gaps[1:]), gaps[-1]] // 3
    shifts = np.arange(-radius, radius+1)
    times = grid[:, None] + HOP*shifts
    valid = (times>=0)&(times<total)&(np.abs(HOP*shifts)<=limits[:, None])
    emissions = np.interp(times/HOP, np.arange(len(signal)), signal)
    emissions -= anchor * (shifts / radius)**2
    emissions[~valid] = -np.inf
    if not smoothness:
        return times[np.arange(len(grid)), emissions.argmax(axis=1)]
    transition = smoothness * np.abs(shifts[:, None] - shifts[None, :])
    values = emissions[0].copy()
    history = np.empty_like(emissions, dtype=np.int8)
    indices = np.arange(len(shifts))
    for i in range(1, len(grid)):
        scores = values[None, :] - transition
        history[i] = choices = scores.argmax(axis=1)
        values = emissions[i] + scores[indices, choices]
        values -= values.max()
    solution = np.empty(len(grid), dtype=np.int8)
    solution[-1] = choices = values.argmax()
    for i in range(len(grid)-1, 0, -1):
        solution[i-1] = choices = history[i, choices]
    return times[np.arange(len(grid)), solution]


def nearest(source, query):
    i = np.searchsorted(source, query)
    a, b = np.clip(i-1, 0, len(source)-1), np.clip(i, 0, len(source)-1)
    left, right = abs(source[a]-query), abs(source[b]-query)
    return np.minimum(left, right), np.where(left <= right, a, b)


def phase_match(a, b):
    if not len(a) or not len(b):
        return 0.0
    return (np.exp(-.5*(nearest(a, b)[0]/(6*HOP))**2).sum()
            + np.exp(-.5*(nearest(b, a)[0]/(6*HOP))**2).sum()) / (len(a)+len(b))


def rank_features(grid, grids, x, signal, peaks, total):
    gaps = np.diff(grid)
    period = np.median(gaps)
    rel = np.log2(period / (np.median(np.diff(grids["joint"])) if len(grids["joint"])>1 else RATE/2))
    plausible = (gaps >= .7*period) & (gaps <= 1.4*period)
    times = grid[:-1][plausible]
    if len(times):
        clock = np.arange(len(x))
        samples = [np.array([np.interp((times+a*gaps[plausible])/HOP, clock, b).mean() for b in x.T])
                   for a in (0, .25, .5, .75)]
        center, division, half = samples[0], (samples[1]+samples[3])/2, samples[2]
        evidence_features = np.r_[center, center-half, center-division]
    else:
        evidence_features = np.zeros(3*x.shape[1])
    if len(peaks):
        towards, _ = nearest(grid, HOP*peaks)
        supported, match = nearest(HOP*peaks, grid)
        near = np.exp(-.5 * (towards / max(3*HOP, .12*period))**2)
        mass = signal[peaks]
        event_features = [
            np.sum(near * mass)/max(1e-8, mass.sum()),
            np.mean(np.exp(-.5*(supported/max(3*HOP, .12*period))**2)*mass[match]),
            len(grid)/len(peaks),
        ]
    else:
        event_features = [0.0, 0.0, 0.0]
    shape = [np.log2(60*RATE/period/120), rel, abs(rel), len(grid)*period/total,
             (grid[-1]-grid[0])/total, np.mean(gaps > 1.5*period), plausible.mean(),
             np.median(abs(gaps-period))/period, np.quantile(abs(np.diff(gaps)), .9)/period]
    return np.r_[shape, event_features, evidence_features, [phase_match(grid, grids[b]) for b in BASES]]


def candidate_features(grids, x, signal, total, limited=False, primary="joint"):
    peaks, _ = find_peaks(signal, distance=8, prominence=.055)
    seen = {}
    names, features = [], []
    for name, grid in grids.items():
        if len(grid)<4 or (limited and name not in ("confirmed", "predicted", "alternative", *BASES) and
                           not name.startswith("envelope_")):
            continue
        key = grid.tobytes()
        if key in seen:
            if name == primary:
                names[seen[key]] = name
            continue
        seen[key] = len(names)
        names.append(name)
        features.append(rank_features(grid, grids, x, signal, peaks, total))
    return names, np.asarray(features)


def fit_ranker(cards, alpha):
    """Ridge on within-track F1 differences, with equal total weight per track."""
    count = [len(x) for x, _ in cards]
    weight = np.repeat(np.reciprocal(count, dtype=float), count)
    xx = np.concatenate([x-x.mean(axis=0) for x, _ in cards])
    yy = np.concatenate([scores-scores.mean() for _, scores in cards])
    scaler = StandardScaler().fit(xx, sample_weight=weight)
    reg = Ridge(alpha=alpha).fit(scaler.transform(xx), yy, sample_weight=weight)
    return scaler, reg


def choose_candidate(names, x, model, primary, margin):
    scaler, reg = model
    strength = reg.predict(scaler.transform(x))
    best = int(strength.argmax())
    if primary in names and strength[best] < strength[names.index(primary)] + margin:
        return primary
    return names[best]
