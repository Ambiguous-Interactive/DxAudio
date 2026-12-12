---
doc_type: tutorial
---

# Quickstart

Play a door sound when you press Play. You need a Unity scene, DxAudio and one short audio clip.
Drag a WAV file into the Project window to import it. Check that the scene has one active **Audio Listener**.
In a new scene, look on the **Main Camera**.

## 1. Make a cue

1. In the Project window, choose **Create > Wallstop Studios > DxAudio > Sfx Cue** and name it `Door`.
2. Set **Key** to `door` in the Inspector. Leave **Loop** off.
3. Drag the clip onto **Drop AudioClips here to add takes**. Expand **Takes** to check the clip.

## 2. Make a library

1. Choose **Create > Wallstop Studios > DxAudio > Sfx Library** and name it `SoundLibrary`.
2. Set **Voice Count** to `16`. This is how many sounds can play at once.
3. Add one entry to **Cues** and drag `Door` into it.

## 3. Add a player

1. Add an empty GameObject named `Audio`.
2. Add the **Sfx Player** component, then assign `SoundLibrary` to **Library**.

## 4. Play a cue

Save this script as `Assets/PlayDoor.cs`. Unity calls `Start` once when the component starts.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;

public sealed class PlayDoor : MonoBehaviour
{
    [SerializeField]
    private SfxPlayer _sfx;

    private void Start()
    {
        _sfx.Play("door");
    }
}
```

1. Once Unity compiles the script, drag `PlayDoor.cs` onto `Audio` in the Hierarchy.
2. Drag the **Sfx Player** component into the **Sfx** field on **Play Door**.
3. Press **Play**. You should hear the clip once. Stop Play Mode before editing the scene again.

`Play` returns `true` when a voice starts. To place the sound in the scene, set the cue's **Spatial Blend** above
zero and replace the call in `Start` with the following line.

<!-- snippet: unity statements SfxPlayer _sfx -->

```csharp
_sfx.Play("door", transform.position);
```

## 5. Add music

Skip this step if you only need sound effects.

1. Choose **Create > Wallstop Studios > DxAudio > Music Track**. Set **Context** to `level-1` and assign a music clip.
2. Choose **Create > Wallstop Studios > DxAudio > Music Library** and add the track to **Tracks**.
3. Add **Music Player** to `Audio` and assign the music library to **Library**.
4. Save the following script as `Assets/LevelMusic.cs` and attach it to `Audio`.
5. Drag **Music Player** into **Music** on **Level Music**. Press **Play** to hear the music fade in.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;

public sealed class LevelMusic : MonoBehaviour
{
    [SerializeField]
    private MusicPlayer _music;

    private void Start()
    {
        _music.PlayContext("level-1");
    }
}
```

## 6. Check the result

Add **Audio Diagnostics** to `Audio`. Assign **Sfx Player** to **Sfx** and, if present, **Music Player** to **Music**.
Tick **Enabled** on the overlay. Watch the Game view as you press **Play**. Look for `16 voices, 1 busy` during
playback. The busy count returns to zero when the clip ends. If you miss it, stop Play Mode, use a clip that lasts
a few seconds and press **Play** again.

If the sound is missing, check **Dropped**. For `NotPlayable`, confirm that the player's assigned library lists
`Door` under **Cues**, the cue's **Key** is `door` and its take has a clip. The
[list of drop reasons](troubleshooting.md#a-cue-is-dropped) also applies to the `SfxPlayer.CueDropped` event.

## Next

- [Cues](cues.md): takes, priority, rate limits and 3D falloff.
- [Music](music.md): contexts, overrides and mixer groups.
- [Ducks](ducks.md): lower the music for dialogue.
- [Troubleshooting](troubleshooting.md): when nothing plays.

_Snippet compiled in CI._
