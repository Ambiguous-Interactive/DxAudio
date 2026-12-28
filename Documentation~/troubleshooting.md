---
doc_type: how-to
---

# Troubleshooting

Start with the **Audio Diagnostics** overlay. Add the component, assign both players, and tick **Enabled** in Play mode.
It lists every busy voice with its priority and loop lease, every live duck and its holder, and every dropped cue by
reason.

## Nothing plays

| Check                     | How                                                                 |
| ------------------------- | ------------------------------------------------------------------- |
| Play mode                 | Unity's edit mode produces no sound. Enter Play mode before testing |
| A listener                | The scene needs one active `AudioListener`, usually on the camera   |
| The library is assigned   | **Sfx Player > Library** must hold the library that lists the cue   |
| The cue has a clip        | A take without an `AudioClip` is not playable                       |
| The key matches           | `Play("door")` needs a cue whose **Key** is exactly `door`          |
| The listener is not muted | Check `AudioListener.volume` and `AudioListener.pause`              |
| A mixer group is not down | A group named by the library or cue can be at `-80 dB`              |

`Play` returns `false` when the cue is missing, has no clip, or the key does not match. The other rows start the cue and
make no sound. Subscribe to `CueDropped` to read the reason for a refusal.

## A cue is dropped

| Reason            | Cause                                                                | Fix                                                                      |
| ----------------- | -------------------------------------------------------------------- | ------------------------------------------------------------------------ |
| `Throttled`       | The cue played inside its **Minimum Interval Seconds**               | Lower the interval. A burst inside the limit is expected.                |
| `NoVoice`         | Every voice plays a cue of equal or higher priority, or holds a loop | Raise **Voice Count**, or give this cue a higher priority.               |
| `LoopLimit`       | The library's looping voice limit is reached                         | End another loop, or raise **Looping Voice Limit**.                      |
| `NotPlayable`     | Missing key, no playable take or invalid 3D coordinates              | Check the key, clip or recipe, and world position.                       |
| `WrongPlayMethod` | A looping cue sent to `Play`, or a one-shot sent to a loop method    | Use `TryPlayLooping` or `TryPlayDrivenLoop` for a cue with **Loop** set. |

A start inside a random factory, `NextDouble` or effect setup returns `NoVoice` on that player.
Replacing the library during a draw cancels the original start and resets take history. If a
factory switches banks while the player is building voices, the player builds the replacement
once. If that bank changes again, the next play builds the latest bank. A factory exception
reaches the caller. Fix the cause and play again to rebuild a failed pool. If recovery changes the
bank, the pending play returns `NoVoice`. Look up the key again in the new bank.

During a bus change, the player prepares every voice before switching any of them. If a factory
replaces that bus, it prepares the replacement once. Further changes wait for the next play.

## A loop stays in one place or goes silent

Use the player and handle from the successful start. Check `IsLoopHeld` after a pool rebuild or clip release.
A 2D cue rejects `TrySetLoopPosition`. Set **Spatial blend** above zero before starting the loop.
For a quiet loop, set its gain to one and check the take level, player volume, mute, audition and mixer route.
See [Follow a moving object](cues.md#follow-a-moving-object). Unity stops the sources of an inactive GameObject, so start a loop from
`TryPlayLooping` again when the player's object is active again.

A [loop driven by an animation](cues.md#follow-an-animation) can wait in silence for its next signal.
Use `RestartLoop` after the pause ends. For a continuous engine loop, take offsets have no effect.

## A sound loses its effects after a pause

Pause one sound with `SfxPlayer.TrySetPaused`, and all of them with `SfxPlayer.Paused` or `AudioListener.pause`. Do not call
`AudioSource.Pause` on the player's sources. Unity gives the same readings for a source that was paused before it played a
sample from its start or from a seek, and for one that has ended. So the player ends that play: its sound goes on after the
pause, but without its effects, its follow target and a valid handle.

## A sound is thin or silent in 3D

Two copies of one wave cancel when one rises while the other falls. What is left sounds thin, or is silent.

| Copies                                      | Fix                                                                                         |
| ------------------------------------------- | ------------------------------------------------------------------------------------------- |
| The left and right channel of a take        | Invert one channel in an audio editor, or keep only one.                                    |
| Two plays of a cue a few milliseconds apart | Raise **Minimum Interval Seconds**. The default of 0.05 seconds is enough for short sounds. |
| Two loops of one clip                       | Give the cue a random pitch range or more takes, so that the loops differ.                  |

Unity mixes the channels of a clip to mono for a cue in 3D, and a phone speaker does the same. So a take can sound
right in the Project window and still cancel in the game. **Force To Mono** in the import settings does not help,
because it mixes the channels too. Neither does a lower **Width** in a Stereo Width effect.

Studio shows how many decibels a stereo take loses in mono when that is 6 dB or more. It measures the take before the
effects of the cue. In code, measure a buffer with `AudioMeasure.TryMeasureMonoLossDecibels`. Equal channels lose
nothing and unrelated ones lose 3 dB, which is normal for a wide sound.

## A loop does not stop

`StopLoop` takes the handle from `TryPlayLooping` or `TryPlayDrivenLoop`. A handle from an earlier loop, or from a voice another cue
reused, matches nothing, so it stops nothing and returns `false`. Store the handle from the call that started the loop
and clear it after a stop. `StopCue` ends every loop of one cue without a handle, and `StopAll` ends everything.

## The music is silent

| Check                         | How                                                          |
| ----------------------------- | ------------------------------------------------------------ |
| `_music.Muted`                | Muting keeps state but detaches output                       |
| `_music.IsPlaying`            | False when no track, no clip, or the clip's data is unloaded |
| `PlayContext` returned false  | The library has no playable track for that context           |
| A duck holds the music        | `DescribeDucks()` lists every live duck and its holder       |
| The composed volume is near 0 | Read `TargetAttenuation.volumeScale`                         |

Asking for the context again returns `true` and starts the track once it has a clip again. A track whose clip was
destroyed stops and can start again once the player has a clip.

If the music stays quiet after dialogue ends, a `Many` duck is still held. Release every holder, or let a destroyed
holder be released for you on the next frame.

## A duck will not release

`Release` releases the lease `Duck` returned. A lease from a different player, or one already released, releases
nothing. `Unduck` releases a duck by asset and holder. A `One` duck ignores the holder and ends on one release; a `Many`
duck ends when the last holder releases.

## Sounds allocate during play

`SfxPlayer.Play` allocates nothing on the steady path. A `CueDropped` handler allocates only when a cue drops, and the
diagnostics overlay samples only while **Enabled** is set. If you see per-frame garbage, turn the overlay off and
retest.

## The sample scene will not open

Open the imported copy under `Assets/Samples`. Unity hides the package's `Samples~` folder.

1. In **Window > Package Manager**, select **DxAudio** and open **Samples**.
2. Choose **Import** next to **Basic usage** or **Drum synthesis**.
3. In the Project window, find `BasicUsage.unity` or `Synthesis.unity` under `Assets/Samples`. Open it and press **Play**.

If a sample is missing, check [what your version includes](reference.md#what-the-package-contains).
The `.unitypackage` archive omits the sample scenes. For samples, install the
[Package Manager tarball](install.md#from-a-tarball) instead.

## More

- [Editor tools](editor-tools.md#play-mode-diagnostics) to inspect voices, drops and duck holders.
- [Cues](cues.md) for pool and priority rules.
- [Ducks](ducks.md) for composition rules.
