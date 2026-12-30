---
doc_type: how-to
---

# Cues

An `SfxCue` asset describes one sound effect. `SfxPlayer` plays it on a pool of voices.

## Create a cue from clips

Select recordings of the same sound in the Project window. Choose **Assets > Wallstop Studios > DxAudio > Create Cue from Selected Clips**.
DxAudio creates the cue, enables Shuffle for multiple takes, and opens it for audition. Pitch stays at the original
rate. Choose **Subtle** if you want detune and level variation.

DxAudio compares the loudest 50 ms of each readable take and lowers louder takes by up to 6 dB. It also leaves
3 dB of sample peak headroom before effects. Silent takes and clips with unavailable PCM keep their original level.
Analysis uses loaded, decompressed clips up to 10 seconds and 2 million samples. The new cue stores the levels.

## Cue fields

[Look up cue fields](reference.md#cue-fields).

## Author and audition variation

1. Drop AudioClips into the cue's take drop area. For a bell, record strikes at different points on the bell.
2. Audition each take and reduce the level of louder recordings as needed. Enable **Shuffle Takes** to hear every playable take in a cycle.
3. Select **Capture A** to keep the current settings. Try **Subtle** for -50 to +50 cents and -1.5 to 0 dB, or **Pitch Stable** for original pitch and a fixed level.
4. Press **Play A** and **Play B** to hear the captured settings and your current edits from the same seed. Capture A again after changing a recording or trim.
5. Use **Play Cue** for one strike or **Play Series** for eight consecutive strikes. Check the take name, trim, pitch, level, and cutoff.
6. **Replay Last** keeps the same take and trim. **Bypass variation on replay** keeps its authored take level and uses the original pitch and brightness.

Use the Inspector or **Tools > Wallstop Studios > DxAudio > Authoring**. The cue preview uses the cue's chain and graph and an isolated output.
If your editor supplies no Edit Mode audio, enter Play Mode and audition again. Enter a seed and use **Reset Seed** to repeat the
main series. For **Follows Take Of**, play the leader first in the same main preview. A matching follower plays the leader's
take and restarts the fallback shuffle cycle. A/B starts each side with fresh take history.

Select **Set Pitch in Cents** to use the pitch range in place of **Pitch Jitter**. The cents range accepts -1,200 to +1,200,
and the level range accepts -24 to 0 dB. The low-pass cutoff is sampled evenly across octaves. The player draws the values once
at each accepted play, including the start of a held loop. For code-authored cues, set `SfxCueOptions.Variation` and pass the
options to `SfxCue.Create`. Give a take its own level or context like this: `new SfxVariant(new(clip) { AttenuationDecibels = -3f })`.

## Playing

<!-- snippet: unity statements SfxPlayer _sfx, SfxCue cue -->

```csharp
_sfx.Play(cue);                        // flat, by reference
_sfx.Play(cue, transform.position);    // placed
_sfx.Play("door/creak");               // by key, through the library
```

`Play` returns `false` when nothing started. `CueDropped` reports the reason.
If a drop handler tries a fallback on the same player and that also fails, the player counts both
failures in `DropCounts` and sends one event. This keeps the handler from calling itself.

When you destroy a temporary cue, players release its take history, shuffle bags and rate limit.
A voice that already started keeps its clip. Other cues keep their history. The audition panel
drops destroyed cues when it releases its preview clips.

Editor tools that create a temporary player should set `player.Library = null` before destroying its
GameObject. This releases the voices, clears playback history and disconnects the callbacks in Edit
mode. In Play mode, destroying the active player also releases them.

To supply a custom random generator, set `SfxPlayer.RandomFactory` before assigning the library. Return a fresh
`ISfxRandom` for each seed. The player requests independent streams for take and pitch, and for level. To use a
unity-helpers generator, implement `ISfxRandom.NextDouble()` by forwarding to the generator's `IRandom.NextDouble()`.
Low-pass uses its own internal stream. The player prepares shuffle storage for cues in the library. Call `Warm(cue)` before
playing a cue held by reference to move its shuffle and DSP setup out of the first play.

Set the factory outside playback when possible. If a callback changes it, the current draw finishes on
the original streams. The next play prepares the new streams. If that factory replaces itself again,
the play returns `false` with `NoVoice`. Existing voices keep playing.

By default, a cue that follows its leader's take skips the take draw. Set `SfxPlayer.ConsumeTakeDrawOnFollow` to
`true` to keep seeded take and pitch draws in pairs. The player discards one draw before pitch and keeps the
leader's take number. A missing match uses the normal take draw. An explicit `VariantIndex` still skips it.

### Change one play

Pass `SfxPlayOptions` to change one play without another cue asset. A value you do not set plays as
authored.

<!-- snippet: unity statements SfxPlayer _sfx, SfxCue cue -->

```csharp
SfxPlayOptions muffled = SfxPlayOptions.Default.WithLowPassHertz(1_200f).WithVolumeScale(0.6f);
_sfx.Play(cue, muffled);                                                   // behind a wall
_sfx.Play(cue, muffled.WithPitchSemitones(-2f).WithPosition(transform.position));
_sfx.Play("door/creak", new SfxPlayOptions { PitchScale = 0.8f, PanStereo = -0.5f });
_sfx.Play(cue, SfxPlayOptions.Default.WithContext("wood/walk"));           // a take tagged wood/walk
```

| Option               | Effect                                                                                                       |
| -------------------- | ------------------------------------------------------------------------------------------------------------ |
| `VolumeScale`        | Multiplies the take's level, limited to 0 through 1. `TrySetVolume` scales the result, so one returns to it. |
| `PitchScale`         | Multiplies the take's pitch. The scale is limited to 0.125 through 3, and Unity limits the result to 3.      |
| `Position`           | Places a positional cue, as `Play(cue, position)` does. A 2D cue ignores it.                                 |
| `PanStereo`          | Pans from -1 (left) to 1 (right). The next play on the voice starts at the centre.                           |
| `LowPassHertz`       | Replaces the cue's drawn brightness with a cutoff from 500 to 20,000 Hz. Zero keeps it.                      |
| `MixerGroupOverride` | Sends the play to this group in place of the cue's override and the library's group.                         |
| `PriorityOverride`   | Claims and keeps the voice with this priority in place of the cue's.                                         |
| `Context`            | Chooses a take tagged with this gameplay context. Empty chooses an untagged take, null any take.             |
| `FollowTarget`       | Moves a positional cue with this transform on each update, in place of `Position`.                           |
| `DelaySeconds`       | Starts the sound this many seconds later, as `AudioSource.PlayDelayed` does.                                 |
| `StartDspTime`       | Starts the sound at this `AudioSettings.dspTime`, as `AudioSource.PlayScheduled` does.                       |
| `FadeInSeconds`      | Raises the level from silence over this many seconds, from when the sound starts.                            |
| `FadeInEase`         | Shapes the fade-in. The default is `Linear`.                                                                 |
| `VariantIndex`       | Plays the take at this position in `SfxCue.Variants` in place of a drawn one.                                |
| `Chain`, `ChainMode` | Replaces the cue's chain, adds a chain after it, or skips it. The default mode runs the cue's chain.         |
| `Graph`, `GraphMode` | Replaces the cue's graph or skips it. The default mode runs the cue's graph.                                 |

`WithPitchSemitones` and `WithPitchCents` set `PitchScale` through `AudioPitchMath`. Each `With*` method
returns a changed copy, so one template can serve many plays. NaN keeps the authored value. A positional
cue with a position that is not finite, a priority that names no `SfxPriority` value, a delay or start
time that is not finite, a take index that names no playable take, or a DSP mode the stage cannot run,
drops the play as `NotPlayable`.
Building and passing options allocates nothing.

### Time and move one play

<!-- snippet: unity statements SfxPlayer _sfx, SfxCue cue, Transform enemy -->

```csharp
_sfx.Play(cue, SfxPlayOptions.Default.WithFollowTarget(enemy).WithFadeInSeconds(0.5f)); // moves with the enemy
_sfx.Play(cue, new SfxPlayOptions { DelaySeconds = 0.25f });                          // a quarter second late
_sfx.Play(cue, new SfxPlayOptions { StartDspTime = AudioSettings.dspTime + 1.0 });    // on the audio clock
```

A voice stops following when its target is destroyed, you pass `null` to `TrySetFollowTarget`, you set its position, or you clear a loop position.
A delayed or scheduled play takes its voice at once, and the voice counts as busy while it waits.
A fade-in starts with the sound and holds while the sound, the player or the listener is paused. `Volume` and
`TrySetVolume` scale the rising level. `RestartLoop` starts a driven pass at once and keeps the fade where it
is. Follows, fades and live ramps move in `Update`, so they hold while the player is disabled, and `Update` does no work for
a voice that does not follow, fade or ramp.

### Move, level, pitch or shape one play

Use `TryPlay` with a cue or key, with or without `SfxPlayOptions`. Keep the returned `SfxVoiceHandle`. A [loop](#loops) returns the same
kind of handle. A failed play returns `false` and `SfxVoiceHandle.Invalid`. A one-shot can still lose its voice to a higher priority.

<!-- snippet: unity statements SfxPlayer _sfx, SfxCue cue, Vector3 point, Transform target, float elapsedSeconds -->

```csharp
if (_sfx.TryPlay(cue, out SfxVoiceHandle play))
{
    _sfx.TrySetPosition(play, point);
    _sfx.TrySetFollowTarget(play, target);
    _sfx.TrySetVolume(play, 0.5f, rampSeconds: 0.25f);         // ramp to half the starting level
    _sfx.TrySetPitch(play, 1.25f, rampSeconds: 0.25f);         // ramp pitch smoothly
    _sfx.TrySetLowPass(play, 1_200f);                          // per-voice occlusion
    _sfx.TrySetDspParameter(play, "frequencyHz", 900f);        // live chain parameter by key
    _sfx.TrySetDspParameter(play, 0, "quality", 1.5f);         // live chain parameter by effect index
    _sfx.TrySetGraphParameter(play, new DspParameterAddress("branch", "frequencyHz", 0), 900f);
    _sfx.TrySeekFromStart(play, elapsedSeconds);
}
```

`TrySetPosition`, `TrySetFollowTarget`, `TrySetVolume`, `TrySetPitch`, `TrySetLowPass`, `TrySetDspParameter` and `TrySetGraphParameter`
work until the play ends: also during a pause, before a delayed start and between driven passes. They return `false` for an expired,
stolen, stopped or foreign play, and for a NaN or infinite target value.

- **`TrySetPosition` takes world coordinates** and replaces a follow target. It uses the blend, distances and centering chosen at the
  start, also for a spatial cue that started without a position. A 2D cue refuses the move.
- **`TrySetFollowTarget` moves a spatial play with a transform** on each update, or stops it following when passed `null` while leaving
  the voice in place. A 2D cue refuses it.
- **`TrySetVolume` scales the level at the start**, with the chosen take's trim and variation, from 0 to 1, immediately or over
  `rampSeconds` (zero, negative, NaN or infinite durations apply immediately). One restores that level. Zero is silent, and the playhead
  goes on. The player still applies its volume and mute, and a fade goes on.
- **`TrySetPitch` scales the pitch at the start**, limited as in `AudioPitchMath.ClampPitchScale`, immediately or over `rampSeconds`
  (zero, negative, NaN or infinite durations apply immediately). `SfxPlayer.Pitch` still applies. Both volume and pitch ramps hold while the
  play, player or listener is paused, while the player is disabled, and while a delayed start waits.
- **`TrySetLowPass` sets a live low-pass cutoff** from 500 to 20,000 Hz (clamping positive cutoffs) without resetting filter state, or 0 to
  bypass. Negative cutoffs return `false`.
- **`TrySetDspParameter` and `TrySetGraphParameter`** update running chain, appended play chain, and graph parameters across every
  prepared channel shape. The authored values return when the voice is reused.

`IsPlaying` and `TrySeekFromStart` also return `false` before playback starts, between driven passes and while the sound or the player is
paused. Pausing the listener blocks them unless the cue sets `IgnoresListenerPause`. Muting keeps playback active.

Pass finite, nonnegative seconds since the play started. A seek adds that time at the current pitch to the take's start offset.
It rounds to the nearest sample in the clip. It keeps the same take, gain, fade and rate limit.
A seek to or past the end returns `true` and stops a one-shot. On a continuous loop, rounding past the last sample selects sample zero.

A seek to or past the end of a driven pass keeps the loop held. Use `IsLoopHeld` to check the hold.
After `RestartLoop` succeeds, keep the same handle and count time from the restart.

### Stop, pause and time one play

<!-- snippet: unity statements SfxPlayer _sfx, SfxCue cue -->

```csharp
if (_sfx.TryPlay(cue, out SfxVoiceHandle speech))
{
    _sfx.TrySetPaused(speech, true);                           // hold this sound only
    _sfx.TryGetPlaybackTime(speech, out float seconds);        // save the place, then use TrySeekFromStart to return
    _sfx.TrySetPaused(speech, false);
    _sfx.Stop(speech, 0.3f);                                   // fade out, then free the voice
}

_sfx.StopCue(cue);                                             // every play of this cue, at once
_sfx.StopCue("weather/rain", 2f, MusicEase.Linear);            // every play of the cue with this key
_sfx.StopAll(0.5f);                                            // everything, loops included
_sfx.Pitch = 0.5f;                                             // slow motion for new and active sounds
```

Each stop takes an optional fade in seconds and an ease. `Stop` returns `false` for a play that has ended.
`StopCue` returns how many plays it stopped, and zero for an unknown key.

- **A fade starts at the current level**, also in the middle of a fade-in. A second stop can end the fade sooner but not later,
  so you can call it in each frame. A sound that is paused or waits for its start stops at once.
- **The handle stays valid until the sound is silent.** The sound keeps its follow target. A new cue takes its voice before any
  other busy voice.
- **Fades move in `Update`**, so they hold while the player is paused or disabled.
- **`TrySetPaused` and `Paused` are two pauses.** A sound goes on when both have ended. A paused one-shot can still lose its voice
  to a cue of equal or higher priority.
- **`TryGetPlaybackTime` counts from the take's start offset at the current pitch.** It also reads a paused sound. A continuous
  loop counts from zero again in each pass. A seek back finds the same sample for the first 174 seconds of a pass at
  48 kHz. Later it can miss by a few samples.
- **`Pitch` scales the pitch and speed of every voice**, from 0.125 to 3. Unity limits the result to 3.

### Know when a sound ends

`VoiceStopped` reports each play once, with its handle and its cue. It covers a sound that finishes, stops, loses its voice
to another cue or loses its clip.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;

public sealed class SpeechQueue : MonoBehaviour
{
    public SfxPlayer player;
    public SfxCue[] lines;

    private SfxVoiceHandle _current;
    private bool _speaking;
    private int _next;

    private void OnEnable() => player.VoiceStopped += OnVoiceStopped;

    private void OnDisable()
    {
        player.VoiceStopped -= OnVoiceStopped;
        player.Stop(_current, 0.1f);
        _speaking = false;
    }

    private void Update()
    {
        // A line that finds no free voice tries again in the next frame.
        if (!_speaking && _next < lines.Length && player.TryPlay(lines[_next], out _current))
        {
            _speaking = true;
            ++_next;
        }
    }

    private void OnVoiceStopped(SfxVoiceHandle play, SfxCue cue)
    {
        if (play.Equals(_current))
        {
            _speaking = false;
        }
    }
}
```

The player reports an end in its next `Update`, after it moves its fades, so a handler can play and stop sounds. An end that a
handler causes is reported in the update after that. The report does not say why a sound ended, so a stop also starts the next
line here. A line that can never play, such as an empty cue or a looping one, holds up this queue. A driven loop does not end
between its passes.

An error in a handler is logged. It hides that end from the handlers after it, but not the other ends. A sound that ends just as
the listener pauses is reported after the pause.

When the player's GameObject goes inactive, Unity stops its sources. The player reports those sounds in its first `Update` after the
object is active again. A loop from `TryPlayLooping` ends too, so start it again. A driven loop can go on with `RestartLoop`. If
`IsLoopHeld` returns `false`, start it again. A disabled player component leaves its sounds on, and keeps their reports in a list that
grows until its next `Update`. A destroyed player reports nothing more.

### Choose the take and the effects of one play

<!-- snippet: unity statements SfxPlayer _sfx, SfxCue cue, DspChainAsset underwater, DspGraphAsset radio -->

```csharp
_sfx.Warm(underwater);                                         // once, before the first play that uses it
_sfx.Warm(radio);
_sfx.Play(cue, SfxPlayOptions.Default.WithVariantIndex(2));    // the third take in the list
_sfx.Play(cue, SfxPlayOptions.Default.WithChain(underwater).WithChainMode(SfxDspOverrideMode.AppendAfterCue));
_sfx.Play(cue, new SfxPlayOptions { Graph = radio, GraphMode = SfxDspOverrideMode.ReplaceCue });
```

`VariantIndex` counts every take in `SfxCue.Variants`, an empty one included. The take keeps the cue's pitch,
level and brightness draws, and `Context` has no effect on it. It leaves the shuffle bag and the take history
alone, so the next drawn play, and a cue that follows this one's take, see only drawn takes.

| Mode             | `ChainMode`                                      | `GraphMode`                             |
| ---------------- | ------------------------------------------------ | --------------------------------------- |
| `UseCue`         | The cue's chain. The default.                    | The cue's graph. The default.           |
| `ReplaceCue`     | `Chain` in place of the cue's chain.             | `Graph` in place of the cue's graph.    |
| `AppendAfterCue` | The cue's chain, then `Chain`, before the graph. | Drops the play: a voice runs one graph. |
| `BypassCue`      | No chain.                                        | No graph.                               |

A voice runs its stages in this order: the cue's low-pass, the chain, the appended chain, the graph, then the
player's `BusChain`. `ReplaceCue` with no `Chain` or `Graph` runs none. The appended chain fills
`AudioFilterHost.PlayChain` for the play, and clears when the play ends or the voice's next play starts. A chain or graph that
options name comes from the same pool as a cue's, so `Warm(chain)` or `Warm(graph)` prepares it, and a warmed
play allocates nothing. `Warm` prepares one slot for each voice. A play that appends the cue's own chain runs
it twice, so warm that chain with `Warm(chain, 2 * _sfx.VoiceCount)`.

## Loops

Set **Loop** on the cue. Use `TryPlayLooping` for continuous playback from sample zero. Use
`TryPlayDrivenLoop` when each pass starts on a signal. Both return a `SfxVoiceHandle`, and every call for
[one play](#move-level-pitch-or-shape-one-play) takes it. Keep the handle until you call `Stop`, which can fade the loop out, as in
`Stop(loop, 0.5f)`. The hold ends at once, so a loop that fades out does not count toward the limit.
Both take a cue or a library key, and an optional position or `SfxPlayOptions`. A driven loop keeps
its options on each restart.
Both count toward the library's **Looping Voice Limit** even when silent. A request beyond the limit
returns `false` and reports `LoopLimit`.

### Follow a moving object

Save this as `MotorHum.cs` and add it to the moving object. Assign **Player** and **Hum**. Give the cue a
**Spatial blend** above zero. Move the object and change **Throttle** from 0 to 1 while it plays.
Disable the component to stop the loop.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;

public sealed class MotorHum : MonoBehaviour
{
    public SfxPlayer player;
    public SfxCue hum;
    [Range(0f, 1f)] public float throttle = 1f;

    private SfxPlayer _owner;
    private SfxVoiceHandle _loop;

    private void OnEnable()
    {
        _owner = player;
        if (_owner != null && _owner.TryPlayLooping(hum, transform.position, out _loop))
        {
            _owner.TrySetVolume(_loop, throttle);
        }
    }

    private void LateUpdate()
    {
        if (_owner != null && _owner.TrySetVolume(_loop, throttle))
        {
            _owner.TrySetPosition(_loop, transform.position);
        }
    }

    private void OnDisable()
    {
        if (_owner != null)
        {
            _owner.Stop(_loop);
        }
    }
}
```

`RestartLoop`, `IsLoopHeld` and `TryClearLoopPosition` are for loops only, and return `false` for a one-shot.

Use `TryClearLoopPosition` to make a held spatial loop play flat. This removes its follow target and keeps
the level, fade and playhead. `TrySetPosition` can place the loop again, even between driven passes.

`IsLoopHeld` checks ownership through silence and pauses. When the source or clip disappears, the player
releases the hold. A stopped loop's handle cannot update or stop its replacement. `StopAll` ends every
voice and clears rate limits. It takes a fade too.

Keep the complete handle the player returns. Its public `voice` and `lease` fields help you find a play in a log, and
do not make a handle.

### Follow an animation

Turn on **Loop** and give each take its start offset. Save this as `StampSound.cs`. Assign the player
and cue. Add an animation event that calls `Strike` once per cycle. Call `Release` when the machine stops.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;

public sealed class StampSound : MonoBehaviour
{
    public SfxPlayer player;
    public SfxCue strike;

    private SfxPlayer _owner;
    private SfxVoiceHandle _loop;

    public void Strike()
    {
        if (_owner != null && (_owner.RestartLoop(_loop) || _owner.IsLoopHeld(_loop)))
        {
            return;
        }

        _owner = player;
        if (_owner != null && !_owner.Paused && strike != null && (!AudioListener.pause || strike.IgnoresListenerPause))
        {
            _owner.TryPlayDrivenLoop(strike, out _loop);
        }
    }

    public void Release()
    {
        if (_owner != null)
        {
            _owner.Stop(_loop);
            _owner = null;
        }
    }

    private void OnDisable() => Release();
}
```

The first signal plays the chosen take once. Keep the same player until you release it. The next signal
clears the previous pass's effect history and restarts at the same offset with the same pitch, level
and placement. It can cut the first pass short. If the clip ends first, its voice
stays reserved and silent. You can move the loop, change its volume or stop it during that gap.
Use PCM when precise timing matters. Compressed clips can seek to nearby packet boundaries.

`RestartLoop` returns `false` for a stale handle, a continuous loop, or a paused loop or player. It also skips
a signal during listener pause unless the cue ignores listener pause. Skipped signals stay skipped
after playback resumes. For a sound that repeats continuously from sample zero, use `TryPlayLooping`.

## How a voice is chosen

[Learn how the player chooses a voice](cue-concepts.md#how-a-voice-is-chosen).

## Clip lifetime

[Check clip lifetime rules](cue-concepts.md#clip-lifetime).

## Next

[Music](music.md) and [Cue playback](cue-concepts.md).

_Snippet compiled in CI._
