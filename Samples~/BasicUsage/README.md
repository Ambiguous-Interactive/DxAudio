# Basic usage sample

Play a short cue, start and stop a loop, and listen to how a duck lowers the music.
The scene generates its own sounds.

## Open it

1. In **Window > Package Manager**, select **DxAudio**. Open **Samples** and import **Basic usage**.
2. Under `Assets/Samples`, open the imported `BasicUsage.unity` scene.
3. Press **Play**. The music fades in. Try **Play cue**, then **Duck music** and **Release duck**.

If you already imported the sample, start at step 2. For a missing sample, check
[what your install includes](https://ambiguous-interactive.github.io/DxAudio/reference/#what-the-package-contains).

## Controls

| Button       | Calls                                       |
| ------------ | ------------------------------------------- |
| Play cue     | `SfxPlayer.Play(cue)`                       |
| Start loop   | `SfxPlayer.TryPlayLooping(cue, out handle)` |
| Stop loop    | `SfxPlayer.StopLoop(handle)`                |
| Duck music   | `MusicPlayer.Duck(duck, holder)`            |
| Release duck | `MusicPlayer.Release(lease)`                |

The scene holds a camera with an `AudioListener`, an `Audio` GameObject with the **Sfx Player**, **Music Player** and
**Audio Diagnostics** components, and a `Demo` GameObject with `BasicUsageDemo`.

## How the sample stays small

`BasicUsageDemo` builds its clips, cues and libraries in code. To use your own sounds, follow the
[quickstart](https://ambiguous-interactive.github.io/DxAudio/quickstart/) to create assets and assign them to a player.

## Next

- [Cues](https://ambiguous-interactive.github.io/DxAudio/cues/)
- [Music](https://ambiguous-interactive.github.io/DxAudio/music/)
- [Ducks](https://ambiguous-interactive.github.io/DxAudio/ducks/)
- [Troubleshooting](https://ambiguous-interactive.github.io/DxAudio/troubleshooting/)
