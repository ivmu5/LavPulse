"""Independent tempo guides and exact beat-time dynamic programming."""
import numpy as np
from numba import njit
from scipy.ndimage import gaussian_filter1d, median_filter, uniform_filter1d
from scipy.signal import find_peaks

TICKS = 100
HOP = 480
STEP = 150
WINDOW = 1100
FFT = 4096
LOG_BPM = np.linspace(np.log2(30), np.log2(300), 181)
BPMS = np.exp2(LOG_BPM)
PERIODS = 60 * TICKS / BPMS
FREQUENCIES = np.fft.rfftfreq(FFT, 1.0/TICKS)
PRIORS = .037 * ((LOG_BPM-np.log2(115))/.85)**2
DISTANCE = abs(LOG_BPM[:, None]-LOG_BPM[None, :])
SMOOTH_COST = np.minimum(6.0*DISTANCE**2, .44 + .10*DISTANCE)
JUMP_COST = np.minimum(12.0*DISTANCE**2, .34 + .11*DISTANCE)


def tempo_likelihood(signal):
    """Time-local normalized autocorrelation and Fourier periodicity."""
    centers = np.arange(0, len(signal), STEP)
    ix = centers[:, None] + np.arange(-WINDOW//2, WINDOW//2)
    is_audio = (ix>=0) & (ix<len(signal))
    clips = np.where(is_audio, signal[np.clip(ix, 0, len(signal)-1)], 0)
    weights = np.hanning(WINDOW) * is_audio
    mean = (clips*weights).sum(1, keepdims=True) / weights.sum(1, keepdims=True).clip(min=1e-8)
    tapered = (clips-mean)*weights
    pcs = np.abs(np.fft.rfft(tapered, n=FFT, axis=1))
    energy = np.c_[np.zeros(len(centers)), np.cumsum(tapered**2, axis=1)]
    scale = np.sqrt(energy[:, WINDOW-np.arange(201)]*(energy[:, -1, None]-energy[:, :201])).clip(min=1e-10)
    corr = np.fft.irfft(pcs**2, n=FFT, axis=1)[:, :201] / scale
    periodic = np.array([np.interp(PERIODS, np.arange(201), row) for row in corr]).clip(0,1)
    fourier = np.array([np.interp(BPMS/60, FREQUENCIES, row) for row in pcs])
    fourier /= fourier.max(axis=1, keepdims=True).clip(min=1e-8)
    # Cap local evidence when the signal carries little temporal contrast.
    activity = np.clip(np.sqrt(np.mean(tapered**2, axis=1))/.026, 0, 1)
    evidence = (.72*periodic + .28*fourier) * activity[:, None]
    return centers, evidence


def decode_tempo(centers, evidence, length, mode="drift", family=None):
    costs = SMOOTH_COST if mode=="drift" else JUMP_COST
    emit = evidence - PRIORS
    if family is not None:
        emit = emit - np.minimum(.95, 1.4*(LOG_BPM-LOG_BPM[family])**2)
    values = emit[0].copy()
    prior = np.empty(emit.shape, dtype=np.int16)
    rows = np.arange(len(BPMS))
    for i in range(1, len(emit)):
        choices = values[None, :] - costs
        prior[i] = best = choices.argmax(axis=1)
        values = emit[i] + choices[rows, best]
        values -= values.max()
    ids = np.empty(len(centers), dtype=np.int16)
    ids[-1] = state = values.argmax()
    for i in range(len(ids)-1, 0, -1):
        ids[i-1] = state = prior[i,state]
    rate = np.interp(np.arange(length), centers, BPMS[ids]/60/TICKS)
    return 1/rate


def tempo_families(evidence, max_count=3):
    """Keep distinct peaks supported by the evidence, without rescaling an existing grid."""
    curve = np.mean(evidence,axis=0)
    peaks = find_peaks(curve, distance=9)[0]
    peaks = np.unique(np.r_[peaks, curve.argmax()])
    return [int(i) for i in sorted(peaks, key=lambda i:-curve[i])[:max_count]
            if curve[i]>=.66*curve.max()]


def grid_guide(grid, length):
    if len(grid)<5:
        return None
    beat = np.asarray(grid)/HOP
    steps = np.diff(beat)
    median = np.median(steps)
    # Long gaps and duplicate/subdivision artifacts do not set the tempo guide.
    keep = (steps>=max(20,.53*median)) & (steps<=min(200,1.65*median))
    if not keep.any():
        return None
    middle = ((beat[:-1]+beat[1:])/2)[keep]
    period = median_filter(steps[keep],size=7,mode="nearest")
    return np.interp(np.arange(length), middle, period)


@njit(cache=True)
def positions(values, phase, penalty, band):
    """Predecessors within a bounded number of integrated cycles."""
    size = len(values)
    scores = np.full(size, -np.inf)
    predecessors = np.full(size, -1, dtype=np.int32)
    first = 0
    stop = 0
    for t in range(size):
        while first<t and phase[t]-phase[first]>1+band:
            first += 1
        if stop<first:
            stop = first
        while stop<t and phase[t]-phase[stop]>=1-band:
            stop += 1
        highest = -np.inf
        best = -1
        if phase[t]-phase[0] <= 1.20:
            highest = 0.0
        for u in range(first, stop):
            drift = phase[t]-phase[u]-1
            score = scores[u] - penalty*drift*drift
            if score>highest:
                highest = score
                best = u
        scores[t] = highest+values[t]
        predecessors[t] = best
    selected = -1
    highest = -np.inf
    for t in range(size-1, -1, -1):
        if phase[-1]-phase[t]>1.20:
            break
        if scores[t]>highest:
            highest = scores[t]
            selected = t
    beats = []
    while selected>=0:
        beats.append(selected)
        selected = predecessors[selected]
    return np.array(beats[::-1], dtype=np.int64)


def generate(signal, period, total, penalty=5.0, band=.40):
    if len(signal) != len(period) or not np.isfinite(period).all() or np.any(period <= 0):
        raise ValueError("One finite positive period is required per feature frame.")
    if len(signal)<30 or np.ptp(signal)<=1e-6:
        return np.empty(0,dtype=np.int64)
    emitted = signal - uniform_filter1d(signal, size=101, mode="nearest")
    drive = np.cumsum(1/period, dtype=np.float64)
    ticks = positions(emitted, drive, penalty, band)
    # Parabolic interpolation is permitted only at a strict local acoustic maximum.
    center = np.clip(ticks,1,len(signal)-2)
    left, middle, right = signal[center-1], signal[center], signal[center+1]
    maxima = (center==ticks) & (middle>left) & (middle>right)
    shift = np.zeros(len(ticks))
    shift[maxima] = .5*(left[maxima]-right[maxima])/(left[maxima]-2*middle[maxima]+right[maxima])
    frames = np.rint(HOP*(ticks+shift)).astype(np.int64)
    return frames[(frames>=0)&(frames<total)]


@njit(cache=True)
def smooth_residuals(observed, weight, coupling):
    """Solve the weighted tridiagonal phase system in linear time."""
    size = len(observed)
    diagonal = weight.copy()
    right = weight*observed
    for i in range(size-1):
        diagonal[i] += coupling[i]
        diagonal[i+1] += coupling[i]
    for i in range(1,size):
        value = coupling[i-1]/diagonal[i-1]
        diagonal[i] -= value*coupling[i-1]
        right[i] += value*right[i-1]
    right[-1] /= diagonal[-1]
    for i in range(size-2,-1,-1):
        right[i] = (right[i]+coupling[i]*right[i+1])/diagonal[i]
    return right


def regularize_phase(grid, period, signal, strength):
    """Smooth the cycle residual instead of the timestamps, retaining the tempo contour."""
    if len(grid)<4:
        return grid
    t = np.arange(len(signal))
    drive = np.cumsum(1/period,dtype=np.float64)
    time = grid/HOP
    offset = np.interp(time,t,drive)-np.arange(len(time))
    confidence = .30 + 3*np.interp(time,t,signal)**2
    # A large residual jump may mark a change of phase. Keep that boundary explicit.
    coupling = np.where(np.abs(np.diff(offset))<=.22,strength,0.0)
    fit = smooth_residuals(offset,confidence,coupling)
    corrected = np.rint(HOP*np.interp(fit+np.arange(len(grid)),drive,t)).astype(np.int64)
    return corrected if np.all(np.diff(corrected)>0) else grid


@njit(cache=True)
def _choose_aligned_beats(base, proposal, benefit, interval_limit, switch_cost):
    n = len(base)
    previous = np.array([0.0, benefit[0]])
    history = np.zeros((n,2), dtype=np.int8)
    for i in range(1,n):
        step = float(base[i]-base[i-1])
        current = np.full(2,-np.inf)
        for state in range(2):
            end = base[i] if state==0 else proposal[i]
            for prior in range(2):
                start = base[i-1] if prior==0 else proposal[i-1]
                interval_error = abs((end-start)/step-1)
                if interval_error>interval_limit:
                    continue
                value = previous[prior] - .24*interval_error
                if state!=prior:
                    value -= switch_cost
                if state==1:
                    value += benefit[i]
                if value>current[state]:
                    current[state] = value
                    history[i,state] = prior
        previous = current
    state = 1 if previous[1]>previous[0] else 0
    output = base.copy()
    for i in range(n-1,-1,-1):
        if state==1:
            output[i] = proposal[i]
        state = history[i,state]
    return output


def guarded_alignment(base, proposal, signal, interval_limit=.14, switch_cost=.035):
    """Switch observations on one beat index only where both grids can be aligned."""
    if len(base)<4 or len(proposal)<4:
        return base
    gaps = np.diff(base)
    local = np.r_[gaps[0],np.minimum(gaps[:-1],gaps[1:]),gaps[-1]]
    index = np.searchsorted(proposal,base)
    left = np.clip(index-1,0,len(proposal)-1)
    right = np.clip(index,0,len(proposal)-1)
    candidate = np.where(base-proposal[left]<proposal[right]-base,proposal[left],proposal[right])
    # The first/last candidate can be the valid nearest point beyond either end.
    candidate = np.where(index==0,proposal[0],candidate)
    candidate = np.where(index==len(proposal),proposal[-1],candidate)
    valid = np.abs(candidate-base)<.21*local
    points = np.arange(len(signal))
    base_mass = np.interp(base/HOP,points,signal)
    proposed_mass = np.interp(candidate/HOP,points,signal)
    gain = np.where(valid,proposed_mass-base_mass-.010,-np.inf)
    return _choose_aligned_beats(base,candidate,gain,interval_limit,switch_cost)


def acoustic_observations(signal, method):
    if method=="bass":
        scalar = .55*signal[:,0]+.45*signal[:,1]
    else:
        scalar = signal[:,:5].mean(1)
    return gaussian_filter1d(scalar, 1.2, mode="nearest")


def downbeat_path(grid, conditional, switch_cost=3.5):
    """Cyclic position in 2, 3, 4, or 6 beat measures, with changes only at the bar line."""
    if len(grid)<4:
        return [], [], []
    states = [(m, k) for m in (2,3,4,6) for k in range(m)]
    meter = np.array([m for m,k in states])
    position = np.array([k for m,k in states])
    same = (meter[:,None]==meter[None,:]) & (position[:,None]==(position[None,:]+1)%meter[None,:])
    crossing = (position[:,None]==0) & (position[None,:]==meter[None,:]-1)
    transition = np.where(same,0.0,np.where(crossing,-switch_cost,-np.inf))
    observed = np.interp(grid/HOP, np.arange(len(conditional)), conditional).clip(1e-5,1-1e-5)
    base = np.where(meter==4, 0.0, -.045)
    likelihood = base[None,:] + np.where(position[None,:]==0,
                                         np.log(observed[:,None]), np.log1p(-observed[:,None]))
    result = [-1]*len(grid)
    value = likelihood[0].copy()
    path = np.zeros(likelihood.shape, dtype=np.int16)
    ix = np.arange(len(states))
    for i in range(1,len(grid)):
        options = transition + value[None,:]
        path[i] = best = options.argmax(axis=1)
        value = likelihood[i]+options[ix,best]
    result[-1] = state = int(value.argmax())
    for i in range(len(grid)-1,0,-1):
        result[i-1] = state = path[i,state]
    selected = position[result]==0
    return grid[selected], meter[result], position[result]
