# Windows DJ workspace

The ordinary Windows player retains its original queue/AutoMix workflow.
DJ is a separate, experimental workspace opened using the DJ button next to
AutoMix. Entering pauses and drains the ordinary transport; exiting releases
the DJ output and restores the ordinary player paused, with its queue retained.
There is no automatic transition or automatic queue consumption in DJ mode.

## Layout

The outer two zones of the five-zone shell remain notification/background
operation rails. The three inner zones form one continuous DJ workspace:
A (far left), B (near left), central list, C (near right), D (far right).
Other pages continue to use their normal navigation and contextual panels.
Decks are vertical and mirror their beat/waveform presentation around the list.
The shared list has Queue and Recommendations tabs. Recommendations is a
placeholder only; existing recommendation functionality is unchanged.

## Controls

| Key | Action |
| --- | --- |
| Up / Down | Select the preceding / following queue track |
| Left / Right (short press) | Load selected track into B / C |
| Left / Right (hold at least 550 ms and release) | Load into A / D |
| Shift | Cycle the highlighted deck A, B, C, D |
| Tab | Normal focus navigation |
| Enter | Play/pause the selected deck |
| A / D | Seek to previous/next beat (500 ms fallback) |
| Q / E | Fine seek -/+ 10 ms |
| Z / X | Adjust target BPM -/+ 0.5 (rate -/+ 0.5% if unknown) |
| C / V | Adjust volume -/+ 5 percentage points |
| R | Match tempo to an already playing deck |
| Space | Record a rhythm tap on the selected audible deck |
| Escape | Return to the ordinary player |

Assignments are evaluated only on release, so a held arrow does not first
replace the near deck. Lost window focus cancels pending gestures. Mouse
controls provide equivalent assignment, deck selection, play, cue, rate,
volume and sync. An audible deck must be stopped before replacement; a newer
load supersedes an unfinished load to the same deck. Preparing a track is
silent until explicit Play. There is no headphone preview in this iteration.

## Audio and diagnostic behavior

Four independent slots share a native audio output and the existing PCM cache.
Native tempo uses direct PCM reads; changed tempo uses bounded stereo WSOLA,
with a rate range of 0.8–1.2. If valid reference rhythm is unavailable or the
tempo cannot be safely matched, the track uses native rate. Manual cue
adjustment does not modify the stored beat grid. Space uses the established
local rhythm feedback pipeline. Tempo matching alone is not beat-phase
matching. Each playing deck has independent gain; the master sum is bounded.
DJ events record deck, position, rate, volume and state via existing local
diagnostics. No new recommendation or Android features are included.

## Acceptance

Run the independent Playback checks, fast CI and a native Windows build.
Exercise empty queue; changing list selection while holding arrows; all four
decks; asynchronous replacement; missing BPM; independent stopped cue and
tempo adjustment; playback and gain; multiple simultaneous decks; selection
cycling; keyboard focus within overlays and on another page; repeat and
release behavior; device output cancellation; entering/exiting the mode
while normal playback is active. Verify both columns of the ordinary layout
are reclaimed only for the DJ workspace, and outer notification rails
remain usable. Validate real listening, phase alignment, latency, CPU/GPU
and memory with Windows diagnostic captures before extending to Android.
The synthetic playback checks do not prove perceptual alignment.

## Remote control from LavOSC

Windows DJ mode also exposes the current-user-only
`Laveyana.LavPulse.Dj.v1` local named pipe. It opens on entering DJ and is
cancelled and joined on exit. The separate LavPulse DJ module in
[LavOSC](https://github.com/ivmu5/LavOSC) owns the LAN OSC receiver,
client access policy and feedback delivery. The host validates each command,
rejects stale input and dispatches to the same deck actions used by the
keyboard and mouse. All pipe and JSON I/O stays off the render thread.
The normal player never accepts these commands.

Use the six-page TouchOSC Mk1 layout in the LavOSC module documentation.
Enable the module in LavOSC, open DJ mode, allow the phone in LavOSC and set
its feedback port. A missing or disconnected LavOSC has no effect on local
playback. Titles, BPM, selected/playing flags, gain, rate and position are
returned only for the DJ workspace, at the caller's snapshot cadence.
Remote rhythm taps have unmeasured phone-to-PC transport delay; the host
records observed local processing delay for diagnostics. Do not treat
remote taps as calibrated timing evidence without real device validation.
