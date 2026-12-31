---
doc_type: explanation
---

# Music playback

## Context switches

By default, asking for the music that already plays does nothing, so a door trigger or a reload does not restart the track. Two
tracks with the same clip, intro clip, loop flag, trim, start offset, chain and graph count as the same music, so switching between
their contexts keeps the playhead. A different intro clip, chain or graph changes what is heard and restarts the track.

Returning to a track during its fade brings the same voice back up, even during a pause. The player uses a free
voice before cutting the quietest outgoing track short. A completed one-shot starts again on the next request.
You can start a new track from `Stopped`. A later `Stop` reaches that track.

[An external mix](music.md#drive-the-selected-track-from-a-game-mix) uses track instances for identity
and keeps every overlapping fade. The caller sets the incoming gain.

### Intro-to-loop hand-offs

When a track sets `IntroClip`, `MusicPlayer` plays the intro once on a companion source and schedules `Clip` on the
main source at the exact DSP sample where the intro ends. Both sources share fades, ducks, mute, mixer routing, pitch
ramps, and DSP chains. Pausing during the intro stops the scheduled main source so advancing DSP time never triggers
overlap; unpausing reschedules both from the saved intro playhead. A library without intro clips skips companion
prewarming, and playing an intro track directly creates companion sources on demand. When a library includes any track
with an intro, companion sources are prewarmed across its decks so switches that reuse prewarmed voices allocate
nothing; external-mix mode may still allocate if all three decks are busy and another voice is added.

### Changing effects during playback

Set `MusicPlayer.BusChain` to change the effects on every voice. The player prepares the new chain on
each voice before switching any of them. Destroying the requested chain during setup clears that bus
on every voice.

If a bus factory throws, the player rejects that bus and reports the error. The previous bus stays active
unless the factory requested a replacement. That request can take effect before the error reaches the caller
or wait for the next play or bus assignment.

A factory can request another track or bus. The player finishes the factory call before handling the change.
If factories keep making new requests, the player limits the work in one call. The context can keep
playing while a change waits. An override that no longer belongs to the selection or context fades out.
Reassign the latest `BusChain` after the factories settle to finish a pending bus change without changing the
current selection or clearing an override. Call `Play` only when you intend to set the context track and clear any
active override.

## Clip load type

Unity stores the load type on the clip. Every cue and track that uses the clip shares that setting.

- **Auto** (default) streams clips of 30 seconds or more and decompresses shorter clips.
- **Decompress On Load** keeps the whole decoded clip in memory, so playback never touches storage.
- **Compressed In Memory** keeps the compressed clip and decodes it as it plays.
- **Streaming** reads from disk as it plays, and reads again at every loop.

Measured in the host editor on Unity 6000.6.7f1 with 44.1 kHz stereo clips:

| Load type            | 20 s clip | 240 s clip | Load call   |
| -------------------- | --------- | ---------- | ----------- |
| Decompress On Load   | 3.4 MiB   | 40.4 MiB   | 31 / 367 ms |
| Compressed In Memory | 0.4 MiB   | 4.3 MiB    | 1 ms        |
| Streaming            | 0.2 MiB   | 0.2 MiB    | 1–2 ms      |

A decompressed clip holds about 170 KiB for each second of music, so a long track's memory grows with its length. A
streaming clip keeps a small buffer and pays a disk read at each loop. The editor renders no audio, so the table covers
memory and the main-thread load call. A mismatched clip still plays, because the import setting
wins; **Tools > Wallstop Studios > DxAudio > Validate Libraries** reports the mismatch, and the track inspector applies the track's choice.

## Fades and low-pass filters

The player fades with its own ramp on the voice's `AudioSource.volume`. It writes the low-pass and high-pass cutoffs to
`AudioLowPassFilter` and `AudioHighPassFilter` components on the voice. A duck's filter settings take effect through
those components. A duck that changes only volume leaves the filters as they are.

Fades use unscaled time and continue while paused. A voice stops on the update that finishes its fade,
even after hours of playback.

## Mixer groups

A music library, an SFX library, and a cue can each name an `AudioMixerGroup`. A game keeps its own Master, Music and
SFX groups and their sliders. Ducking does not need snapshots, because the player composes attenuation itself and writes
the result to each music voice. `Attenuation` reports the value applied this frame.

## Volume, mute, and pause

The player volume levels for SFX and music default to 1 and clamp to the range from 0 to 1. They scale new and active voices and survive library
changes. Music level changes ramp over 10 ms of update time and multiply the track level, fade, and duck gain.
`MusicPlayer.Pitch` and `SetPitch` scale playback rate for all active and outgoing music voices, clamped to `[0.125, 3]`.

Muting detaches output and keeps state, so loops and music resume in time. Pause holds each voice at its playhead
and keeps loops, leases and mute state. A cue or track started during the pause waits at its start.
A non-looping track also stays alive when the game pauses its `AudioSource` directly after playback starts, and resumes
when unpaused without firing `Stopped`.
See [voice selection](cue-concepts.md#how-a-voice-is-chosen) for how paused cues share the pool.
The player pause settings work independently of `AudioListener.pause`. Asking for the same music preserves
a voice the player paused or queued. If the listener or a load hides whether a track already ended,
the player checks on the first update after both pauses lift and the clip loads. A track that has ended
by then starts again. A second request during the pause can therefore play a short track twice if it
finishes between resume and that update.

For a cue or music track whose clip you load or unload yourself, see [Clip lifetime](cue-concepts.md#clip-lifetime).

See [Music](music.md) to set up a player.
