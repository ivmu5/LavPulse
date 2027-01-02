# Windows manual DJ workflow

## Objective

Use the Windows player as a research and listening workstation for the
LavPulse beat-grid, tempo and mixing pipeline. Make manual transitions
reproducible before further automix/recommendation tuning or mobile UI work.

## Workflow

1. A current track is loaded from the ordinary queue. Its physical deck owns
   the master audio output.
2. The other physical deck holds the selected queue successor and displays
   its track, waveform, estimated BPM, independently editable cue and rate.
   Preparing a successor must not start its transport or send any audio to
   the master or a separate headphone output.
3. On initial preparation choose the first supported beat as the cue when
   available. Calculate a safe incoming rate against the current tempo,
   including a half-/double-time alternative. If there is no usable rhythm
   or the match is outside the 80–120% stretch range, retain native rate
   rather than claim a successful match.
4. The user can change successor, cue and rate freely while the first track
   continues. A newer queue selection supersedes pending preparation.
5. Enter seals the selected cue and rate, schedules the transition at the
   next usable outgoing beat within the 1.5-second planning horizon, or
   requests an immediate transition when evidence is unavailable. Use the
   existing configurable crossfade. Once requested, reject conflicting
   transport edits. If the user selected a cue away from a beat, retain that
   deliberate choice rather than silently snapping it.
6. On completion the incoming deck becomes current, preserving its actual
   cursor and selected rate. The former current deck is available for the
   next queue successor. A native-rate incoming deck uses the direct PCM path.
7. With no Enter request the active track finishes without starting the
   successor. Existing explicit repeat-one and pause controls are retained.

Windows starts in this manual workflow. The existing AutoMix switch restores
the previously available automatic/recommendation workflow. The new keyboard
bindings do not apply to other platforms or while an editor, dialog or text
input owns focus.

## Controls

| Key | Action |
| --- | --- |
| Up / W | Previous queue candidate, excluding the current track |
| Down / S | Next queue candidate, excluding the current track |
| Left / A | Previous beat of the prepared track (500 ms fallback without BPM) |
| Right / D | Next beat of the prepared track (500 ms fallback without BPM) |
| Q / E | Prepared cue -/+ 10 ms |
| Z / X | Prepared BPM -/+ 0.5 (rate -/+ 0.5% if BPM is unknown) |
| C / V | Current BPM goal -/+ 0.5 and rematch the prepared rate |
| Space | Record a rhythm tap on the currently audible deck using its existing feedback pipeline |
| Enter | Commit the prepared transition |

Waveform seeking remains available on both decks while no transition is
pending. Holding Space or Enter must not repeatedly trigger an operation.

## Architecture and data

- Keep manual preparation, timing and transport ownership in the existing
  Playback module. Do not populate the audible `QueueSnapshot.Incoming`
  with a silent preview. Publish `PreparedDeck` separately.
- Retain the single render owner, existing cache readers, crossfade,
  loudness normalization, equalizer, spectrum and master presentation clock.
- No new storage format or external audio dependency. Reuse bounded WSOLA
  for non-native tempo rates. No recommendation redesign or Android UI
  migration in this iteration.
- Preserve the user's explicit cue and rate until the candidate is replaced
  or a mix starts. No samples from the prepared deck may enter the audible mix before Enter; normal decoding and cache prefetch are permitted.

## Diagnostic acceptance

Existing playback, beat tap, track analysis and queue diagnostics remain.
Manual events record mode, selection, cue position (48 kHz source frames),
rate, target BPM when available and crossfade duration. Existing deck
incoming/current events identify the audible handoff. Respect the existing
diagnostic configuration and local export workflow.

The initial implementation uses nominal frame positions and estimated beats;
it does not assert verified phase or perceptual alignment. Future research
should separately measure requested versus audible crossfade start, local
tempo error, phase error, transient alignment, PCM starvation and audible
quality from a Windows capture. Do not train or persist corrections from
unverified manual edits without an explicit acceptance policy.

## Verification

Run the independent Playback checks, fast repository CI and a Windows build.
Exercise first/last queue entry, rapid candidate changes during decoding,
missing or changing BPM, nonzero cue, seeking at end, rapid Enter presses,
pause/resume mid-fade, promotion at both native and changed tempo, empty queue,
manual/automatic switching and keyboard focus in overlays. Verify actual
listening and measured audio/render performance on Windows before enabling
the same workflow on Android. Automated synthetic PCM checks are not a
substitute for real listening.
