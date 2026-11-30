"""Framewise beat and conditional downbeat scores on the retained audit clock."""
import numpy as np
import torch
from torch import nn

TICKS_PER_SECOND = 100
CENTERS = (-8, -4, -2, 0, 2, 4, 8)


class LinearObservations(nn.Module):
    def __init__(self):
        super().__init__()
        self.filter = nn.Conv1d(8, 2, 17, padding=8)
        mask = torch.zeros(1, 1, 17)
        mask[0, 0, [8+i for i in CENTERS]] = 1
        self.register_buffer("tap_mask", mask)

    def forward(self, signal):
        return nn.functional.conv1d(signal, self.filter.weight * self.tap_mask, self.filter.bias, padding=8)


class TemporalBlock(nn.Module):
    def __init__(self, channels, dilation):
        super().__init__()
        self.temporal = nn.Conv1d(channels, channels, 5, padding=2*dilation,
                                  dilation=dilation, groups=channels)
        self.mix = nn.Conv1d(channels, channels, 1)

    def forward(self, signal):
        return signal + torch.relu(self.mix(self.temporal(signal)))


class TemporalObservations(nn.Module):
    def __init__(self, channels=24):
        super().__init__()
        self.network = nn.Sequential(
            nn.Conv1d(8, channels, 1),
            nn.ReLU(),
            *(TemporalBlock(channels, d) for d in (1, 2, 4, 8, 16, 32)),
            nn.Conv1d(channels, 2, 1),
        )

    def forward(self, signal):
        return self.network(signal)


def nearest_seconds(t, beats):
    if not len(beats):
        return np.full(len(t), np.inf)
    right = np.searchsorted(beats, t)
    a = beats[np.maximum(right-1, 0)]
    b = beats[np.minimum(right, len(beats)-1)]
    return np.minimum(abs(t-a), abs(t-b))


def supervision(n, beats, downbeats):
    """Exclude unknown track ends and wide gaps. Bars are supervised near labelled beats."""
    t = np.arange(n) / TICKS_PER_SECOND
    i = np.clip(np.searchsorted(beats, t)-1, 0, len(beats)-2)
    beat_dist = nearest_seconds(t, beats)
    gap_limit = max(1.6, 2.5 * np.median(np.diff(beats)))
    observed = (t>=beats[0]) & (t<=beats[-1]) & ((np.diff(beats)[i]<=gap_limit) | (beat_dist<=.05))
    down_observed = observed & (beat_dist<=.025) & bool(len(downbeats))
    down_dist = nearest_seconds(t, downbeats)
    targets = np.stack([np.exp(-.5*(beat_dist/.014)**2), np.exp(-.5*(down_dist/.017)**2)])
    mask = np.stack([observed, down_observed])
    return targets.astype(np.float32), mask.astype(np.float32)


def masked_loss(logits, target, weight):
    losses = nn.functional.binary_cross_entropy_with_logits(logits, target, reduction="none")
    # Balance the much sparser beat head without interpreting the score as a calibrated posterior.
    scale = 1 + target * logits.new_tensor([7.0, 2.0])[None, :, None]
    costs = (losses * weight * scale).sum((0, 2)) / (weight * scale).sum((0, 2)).clamp(min=1)
    return costs[0] + .25 * costs[1]


def infer(model, signal, chunk=4096, context=126):
    """Bound intermediate activations. The retained overlap covers the entire receptive field."""
    model.eval()
    result = []
    with torch.inference_mode():
        for begin in range(0, len(signal), chunk):
            end = min(begin+chunk, len(signal))
            left, right = max(0, begin-context), min(len(signal), end+context)
            x = torch.from_numpy(np.ascontiguousarray(signal[left:right].T))[None]
            logits = model(x)[0, :, begin-left:end-left]
            result.append(torch.sigmoid(logits).T.numpy())
    return np.concatenate(result)
