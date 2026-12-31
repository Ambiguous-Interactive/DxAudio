---
doc_type: how-to
---

# Scene triggers

The optional `WallstopStudios.DxAudio.Components` assembly adds zero-code scene components while keeping the core
`WallstopStudios.DxAudio` assembly free of collider and scene-trigger dependencies.

Add them from **Component > Wallstop Studios > DxAudio**:

- **Sfx Emitter** plays a cue on `OnEnable`, `Start`, `OnTriggerEnter`, `OnCollisionEnter`, or an explicit `Trigger()`
  call, with optional transform following and fade-out on disable or destroy.
- **Music Trigger Zone** switches `MusicPlayer` context on entry or holds a `MusicOverrideLease` while matching
  colliders stay inside.
- **Music Duck Zone** holds a `MusicDuckLease` while matching colliders stay inside.

All three components support both 3D (`com.unity.modules.physics`) and 2D (`com.unity.modules.physics2d`) colliders
when those Unity modules are enabled, and compile cleanly when neither module is installed.

## Play cues from scene events

Assign **Player** and either **Cue** or **Cue Key** on `SfxEmitter`. Set **Trigger Event** to choose when playback
starts, enable **Follow Transform** to track a moving GameObject, and set **Fade Out Seconds** to fade the active
voice on disable or destroy. `Trigger()` and `Stop()` return `void` so UnityEvents can bind them directly; call
`TryTrigger()` or `TryStop()` from code when you need the boolean result. Held loops always release on destroy so no
voice leaks.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;
using WallstopStudios.DxAudio.Components;

public sealed class CampfireEmitterSetup : MonoBehaviour
{
    public SfxPlayer sfxPlayer;
    public SfxCue fireLoop;

    public SfxEmitter AttachLoop(GameObject target)
    {
        SfxEmitter emitter = target.AddComponent<SfxEmitter>();
        emitter.Player = sfxPlayer;
        emitter.Cue = fireLoop;
        emitter.TriggerEvent = SfxEmitterTrigger.OnEnable;
        emitter.FollowTransform = true;
        emitter.FadeInSeconds = 0.25f;
        emitter.FadeOutSeconds = 0.4f;
        emitter.Trigger();
        return emitter;
    }
}
```

## Switch or override music in a trigger zone

Add `MusicTriggerZone` to a GameObject with a trigger collider (`isTrigger = true`). Unity requires a `Rigidbody`
(3D) or `Rigidbody2D` (2D) on at least one of the two overlapping objects — typically the player or moving actor —
for trigger callbacks to fire. Use `MusicTriggerZoneMode.SwitchContext` to switch contexts on entry, or
`MusicTriggerZoneMode.HoldOverride` to hold a `MusicOverrideLease` until the last matching collider exits, disables,
or is destroyed. Filter entering objects by **Layer Mask** and **Required Tag**.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;
using WallstopStudios.DxAudio.Components;

public sealed class BossRoomMusicSetup : MonoBehaviour
{
    public MusicPlayer musicPlayer;
    public MusicTrack bossTrack;

    // Pair with a Rigidbody (3D) or Rigidbody2D (2D) on the entering actor so Unity delivers trigger events.
    public MusicTriggerZone ConfigureOverride(GameObject zoneObject)
    {
        MusicTriggerZone zone = zoneObject.AddComponent<MusicTriggerZone>();
        zone.Player = musicPlayer;
        zone.Mode = MusicTriggerZoneMode.HoldOverride;
        zone.OverrideTrack = bossTrack;
        zone.RequiredTag = "Player";
        zone.FadeInSeconds = 0.5f;
        zone.FadeOutSeconds = 1f;
        return zone;
    }
}
```

## Duck music inside a trigger zone

Add `MusicDuckZone` to a trigger collider and assign **Player** and **Duck**. Multiple colliders inside the same zone
hold one lease until the last one leaves. Separate zones with a `MusicDuckHolders.Many` duck compose and release
independently.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;
using WallstopStudios.DxAudio.Components;

public sealed class DialogueZoneSetup : MonoBehaviour
{
    public MusicPlayer musicPlayer;
    public MusicDuck dialogueDuck;

    public MusicDuckZone ConfigureDuckZone(GameObject zoneObject)
    {
        MusicDuckZone zone = zoneObject.AddComponent<MusicDuckZone>();
        zone.Player = musicPlayer;
        zone.Duck = dialogueDuck;
        zone.RequiredTag = "Player";
        return zone;
    }
}
```

_Snippet compiled in CI._
