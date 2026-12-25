---
doc_type: how-to
---

# Ducks

A duck lowers and filters the music while something holds it. Use one for dialogue, a menu or a cutscene.
Several systems can hold and release ducks without knowing about each other.

<a id="make-a-duck"></a>

## Hold and release

Choose **Create > Wallstop Studios > DxAudio > Music Duck**. Set the [gain, filters and times](reference.md#duck-fields)
in the Inspector. Assign the asset to `_dialogueDuck` and the music player to `_music`.

<a id="hold-it"></a>

<!-- snippet: unity statements MusicPlayer _music, MusicDuck _dialogueDuck -->

```csharp
MusicDuckLease lease = _music.Duck(_dialogueDuck, holder: this);
// ...
_music.Release(lease);
```

`Duck` returns a lease. `Release` releases that lease. `Unduck` releases a duck by asset and holder. A lease that was
already released, or whose duck is gone, releases nothing.

> [!TIP]
> If a **Many** holder is destroyed without releasing its duck, the player releases that hold on the next frame.

## One or Many

Choose **One** for an on or off state such as a menu. Choose **Many** to count each holder, such as two
characters speaking at the same time. See [holder policies](duck-concepts.md#one-or-many).

> [!WARNING]
> Releasing a **One** duck ends it for every holder.

## Composing

See [duck composition](duck-concepts.md#composing) for how simultaneous ducks affect the mix.

To check the result, read `MusicPlayer.TargetAttenuation` for the composed level and `Attenuation` for the level applied
this frame. Both report volume, low-pass and high-pass.

<!-- snippet: unity statements MusicPlayer _music -->

```csharp
MusicAttenuation target = _music.TargetAttenuation;
Debug.Log($"music at {target.volumeScale:0.00}, low-pass {target.lowPassCutoffHz:0} Hz");
```

`DescribeDucks()` returns a readable list of every live duck and its holder. The **Music Duck** inspector also shows the
attenuation a chosen set of ducks composes to.

## Reasons for code

Make a duck in code from its options. A duck must say its holders, and every other option has a default:

<!-- snippet: unity statements -->

```csharp
MusicDuck dialogue = MusicDuck.Create(new(MusicDuckHolders.Many) { VolumeScale = 0.3f, LowPassCutoffHz = 1_200f });
```

Destroy the duck when you no longer need it.

A duck asset is a reason a designer can see. Code that holds the music for its own reason can use a plain object:
`MusicDuckReasonTable<TKey>` hands one reason per key, and its constructor takes a `Func<TKey, MusicDuckHolders>` that
says which holders each key allows. An enum value or a string works as a key. The stack keys a hold by the reason's
reference, so use the table instead of creating a new reason on every call.

## Trouble

If the music stays quiet, call `DescribeDucks()`. A `Many` duck still lists its holders until the last one releases. See
[troubleshooting](troubleshooting.md).

## Next

See [Duck composition](duck-concepts.md) for how several holds affect the music.

_Snippet compiled in CI._
