---
doc_type: how-to
---

# Music

`MusicPlayer` crossfades between contexts. A context is a name such as `title`, `level-1` or `town`.

## Set up

1. Choose **Create > Wallstop Studios > DxAudio > Music Track**. Set **Context**, assign the clip, and set **Loop**, **Volume Scale** (the
   track's trim) and **Start Time Seconds**.
2. Choose **Create > Wallstop Studios > DxAudio > Music Library**, add the tracks, and set **Fade In Seconds** and **Fade Out Seconds**
   with their ease curves.
3. Add a **Music Player** component and assign the library.

## Clip load type

Set **Clip Load Type** on the track, then press **Apply \<type\> to the clip** in the track inspector.
See [how Unity stores clip data](music-concepts.md#clip-load-type) to choose a load type.

## Play

<!-- snippet: unity statements MusicPlayer _music, MusicTrack track -->

```csharp
_music.PlayContext("level-1");     // crossfades; the same music asked for again keeps playing
_music.Play(track);                // by reference
_music.Stop();                     // fades out
```

See [context switches](music-concepts.md#context-switches) for when playback restarts.

## Drive the selected track from a game mix

Call `TryUseExternalMix()` before the first play. It returns `false` once the player starts preparing voices.
This choice lasts for the life of the player. For example, let a puzzle control the level of its music.

<!-- snippet: unity statements MusicPlayer _music, MusicTrack track, float progress -->

```csharp
if (_music.TryUseExternalMix())
{
    _music.Play(track);
    _music.CurrentVoiceGain = progress * _music.TargetAttenuation.volumeScale;
}
```

A new track starts silent. Set `CurrentVoiceGain` when `TrackChanged` fires and update it as the mix changes.
It takes effect at once, before track trim, player volume, mute and editor audition. Finite values clamp to
the range from zero to one. Other values do nothing. Without an externally mixed current voice it reads
zero and ignores writes.

Ducks still compose, and the player still clears abandoned holds. Use `TargetAttenuation` for the gain and
mixer filters. Check it after the player updates, including when a holder disappears. The player applies
no duck gain or filter of its own, so `Attenuation` stays neutral. The caller controls the effect of each
hold on playback.

An override with a clip that failed to load leaves the selection alone. With no fade time a track stops
immediately, and a new request starts it at its configured offset.

Reuse the same track instance to keep its playhead. Different track instances can have different game
curves even when they share a clip. A departing track fades from its last gain. Reclaiming it during that
fade keeps the gain and playback position. Read the gain before starting the next curve. A different
track that interrupts a stop starts a full outgoing fade from the level reached so far.

Each simultaneous fade keeps its own voice. Beyond the initial three, the first play at a new peak can
allocate a voice and warm its effects. The player releases the clip after the fade and reuses the voice.
Limit the number of distinct tracks started within one fade interval to bound the size of the pool.

## Overrides

An override plays other music over the context until its lease is released, then hands the context back:

<!-- snippet: unity async MusicPlayer _music, MusicTrack bossTrack, Func<Task> BossFight -->

```csharp
using (_music.Override(bossTrack))
{
    await BossFight();
}
```

`IsOverridden` reports whether an override is live. `ReleaseOverride` releases a lease that outlives the `using` scope.
The newest override wins, even if you take it inside `TrackChanged`. Each successful call returns its own lease.
Releasing an older lease leaves the new track playing. A failed call gives up its claim.
If the context's effects throw as the override ends, the override still fades out. Call `Play` again
after fixing the effect to return to the context.

## Events and state

[Look up music events and state](reference.md#events-and-state).

## Fades and low-pass filters

[Learn how fades and filters work](music-concepts.md#fades-and-low-pass-filters).

## Mixer groups

To route music through your mix, assign the Music group to the music library.
Assign the SFX group to the SFX library. Set a cue's **Mixer Group Override** to route it to another group.

## Volume, mute, and pause

<!-- snippet: unity statements SfxPlayer _sfx, MusicPlayer _music, (float SoundLevel, float MusicLevel, bool SoundOn, bool MusicOn) settings, bool paused -->

```csharp
_sfx.Volume = settings.SoundLevel;
_music.Volume = settings.MusicLevel;
_sfx.Muted = !settings.SoundOn;
_music.Muted = !settings.MusicOn;
_sfx.Paused = paused;
_music.Paused = paused;
```

See [output levels, mute, and pause](music-concepts.md#volume-mute-and-pause) for how these settings affect active voices.

## Next

[Ducks](ducks.md) and [Music playback](music-concepts.md).

_Snippet compiled in CI._
