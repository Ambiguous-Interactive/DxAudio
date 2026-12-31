---
doc_type: how-to
---

# Music

`MusicPlayer` crossfades between contexts. A context is a name such as `title`, `level-1` or `town`.

## Set up

1. Choose **Create > Wallstop Studios > DxAudio > Music Track**. Set **Context**, assign **Clip** (and an optional
   **Intro Clip** that plays once before **Clip**), and set **Loop**, **Volume Scale** (the track's trim) and **Start
   Time Seconds**.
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
_music.Stop();                     // fades out with the library's duration and ease

MusicPlayOptions cut = MusicPlayOptions.Default
    .WithFadeInSeconds(0f)
    .WithFadeOutSeconds(0.25f)
    .WithFadeOutEase(MusicEase.OutQuad)
    .WithStartTimeSeconds(8f);
_music.PlayContext("boss", cut);   // per-call transition options
_music.Play(track, cut);           // by reference with options
_music.Stop(0.5f, MusicEase.OutSine);
```

`MusicPlayOptions.Default` leaves every setting unset so the player uses the library's fade settings and the track's
authored start offset. Pass `0f` for a hard cut. `Stop(float, MusicEase)` fades out with that duration and ease and
shortens any longer outgoing fade.

See [context switches](music-concepts.md#context-switches) for when playback restarts.

## Intro into a loop

Assign **Intro Clip** on a `MusicTrack` (or pass `WithIntroClip` when creating one in code) to play a non-looping
intro that hands off seamlessly into the looping main clip:

<!-- snippet: unity statements MusicPlayer _music, AudioClip introClip, AudioClip loopClip -->

```csharp
MusicTrack boss = MusicTrack.Create(
    new MusicTrackOptions(loopClip)
        .WithIntroClip(introClip)
        .WithContext("boss")
);
_music.Play(boss);
```

`MusicPlayer` schedules both clips on the DSP clock with `PlayScheduled` so the hand-off has no gap or overlap.
Crossfades, ducks, mute, pause, pitch ramps, DSP chains, and `Stop` apply continuously across the hand-off.
A `StartTimeSeconds` value past the intro's length skips the intro and begins at the remaining offset inside `Clip`.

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

An override plays other music over the context until its lease is released, then hands back. Overrides stack in
last-in, first-out order, so releasing a nested override returns to the previous live override before the context:

<!-- snippet: unity async MusicPlayer _music, MusicTrack bossTrack, MusicTrack victoryTrack, Func<Task> BossFight, Func<Task> VictoryFanfare -->

```csharp
using (_music.Override(bossTrack))
{
    await BossFight();
    using (_music.Override(victoryTrack, MusicPlayOptions.Default.WithFadeInSeconds(0f)))
    {
        await VictoryFanfare();
    }
}
```

`IsOverridden` reports whether an override is live. `ReleaseOverride` releases any lease (top or buried) that outlives
a `using` scope. Releasing a buried lease leaves the top track playing and skips the released entry when the top ends.
The newest override wins, even if you take it inside `TrackChanged`. Each successful call returns its own lease.
A failed call gives up its claim and leaves the previous override or context playing. Setting a new context clears
every stacked override. If the context's or lower override's effects throw as an override ends, the released override
still fades out. Call `Play` again after fixing the effect to return to the context.

## Events and state

[Look up music events and state](reference.md#events-and-state).

## Fades and low-pass filters

[Learn how fades and filters work](music-concepts.md#fades-and-low-pass-filters).

## Mixer groups

To route music through your mix, assign the Music group to the music library.
Assign the SFX group to the SFX library. Set a cue's **Mixer Group Override** to route it to another group.

## Pitch

<!-- snippet: unity statements MusicPlayer _music -->

```csharp
_music.Pitch = 1f;                                   // immediate scale, clamped to [0.125, 3]
_music.SetPitch(0.75f, 0.4f, MusicEase.OutSine);     // ramp every music voice smoothly
```

`Pitch` sets the target pitch and playback speed immediately and cancels any active pitch ramp. `SetPitch` ramps
active, outgoing, and new music voices over unscaled time.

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
