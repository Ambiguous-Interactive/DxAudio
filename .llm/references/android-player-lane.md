# Android ARMv7 player lane

Android ARMv7 (`armeabi-v7a`) is the supported 32-bit player target (#191, rule 17). This lane builds an IL2CPP player
for it on the licensed runner, so the whole runtime is compiled to ARMv7 C++ by the NDK. It does not run the player: a
device test run is a later queue line.

## What runs

- `scripts/unity/unity_validation.py run --android-build` stages the package and the smoke scene's scripts, and runs
  `SmokePlayerBuild.AndroidArmv7` with `-buildTarget Android`.
- `.net-tests/UnityValidation/SmokePlayerBuild.cs` sets IL2CPP, `Minimal` managed stripping (every DxAudio assembly is
  kept whole, so all of the runtime is compiled, not only the part the scene reaches), ARMv7 alone, and an APK rather
  than an app bundle. It builds `DxAudioSmoke.apk`, a release build with no development flag.
- The validator fails when the editor fails or exceeds `ANDROID_BUILD.seconds`, and when the APK is missing, is not an
  archive, holds native code for any ABI but `armeabi-v7a`, or has no `lib/armeabi-v7a/libil2cpp.so`. It also fails
  when IL2CPP's `global-metadata.dat` does not name `ANDROID_RUNTIME_MARKER` (`MusicDuckStack`). Only `MusicPlayer`
  reaches that type and the scene holds no `MusicPlayer`, so the name shows that IL2CPP converted DxAudio code past the
  scene's own components. It does not tell the stripping level: a `High` build kept it too (see Evidence). It prints
  each build error the builder recorded, Unity's build-report time, the editor's launch-to-exit time, and the APK,
  `libil2cpp.so` and metadata sizes.
- The lane runs only on a manual dispatch of `unity-tests.yml` with `android_player`. A missing Android module, SDK,
  NDK or JDK on a runner is runner maintenance: the org's `ensure-unity-editor` gate uses the `EditorOnly` profile, so
  it does not check them.

Dispatch it on a branch or on `main`:

```sh
gh workflow run unity-tests.yml --ref <branch> -f android_player=true
```

## Cost and schedule

Measured on the 6000.5.2f1 licensed job, all on `ELI-MACHINE`. The project is new for each run, but the first build
took 41 s longer than the later ones, so the runner keeps some build cache between runs.

| Item                   | First build (`3d77f33`, run 48998403681) | With the metadata check (`7b1a7d7`, run 49002070413) |
| ---------------------- | ---------------------------------------- | ---------------------------------------------------- |
| Unity build report     | 91.4 s                                   | 50.4 s                                               |
| Editor, launch to exit | 106 s                                    | 64 s                                                 |
| Step                   | 108 s                                    | 65 s                                                 |
| `DxAudioSmoke.apk`     | 14,329,748 bytes, `armeabi-v7a` only     | 14,329,756 bytes, `armeabi-v7a` only                 |
| `libil2cpp.so`         | 11,212,008 bytes                         | 11,212,008 bytes                                     |
| `global-metadata.dat`  | not read                                 | 2,049,816 bytes, names `MusicDuckStack`              |

The limits are 1,500 s for the editor and 30 minutes for the step.

`ELI-MACHINE` has the Android module, SDK, NDK and JDK for 6000.5.2f1. `DAD-MACHINE` has not built this player yet,
and a dispatch cannot choose its runner. The lane stays dispatch-only: on a nightly schedule, a runner without the
module would turn the scheduled run red. Add it to the schedule once both runners have built it, if a step of about
65 s to 108 s each night is worth catching an Android-only compile break before a release.

## Evidence

- **Stripping plant (run 49002079846, `1467ce2` on the deleted `probe/a15-plant`):** `ManagedStrippingLevel.High` in
  place of `Minimal` built in 51.5 s. It shrank `libil2cpp.so` to 8,994,696 bytes (-19.8%) and the metadata to 1,462,064
  bytes (-28.7%), and the APK to 13,375,208 bytes. The metadata still named `MusicDuckStack`, so the marker proves that
  IL2CPP converted DxAudio code past the scene's components, not that `Minimal` kept the whole assembly. That rests on
  Unity's definition of `Minimal`, which copies every assembly but the class libraries, UnityEngine and Windows Runtime
  ([ManagedStrippingLevel.Minimal](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityeditor/managedstrippinglevel/minimal)).
- The fake-editor controls in `.net-tests/UnityValidation/test_runner.py` fail the lane for a build error, a missing
  receipt, time line or APK, an APK that is not an archive, an `arm64-v8a` APK, a Mono APK, missing metadata, and
  metadata without the marker.
