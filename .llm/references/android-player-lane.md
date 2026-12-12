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
  reaches that type and the scene holds no `MusicPlayer`, so the name proves that the whole runtime was converted. It
  prints each build error the builder recorded, Unity's build-report time, the editor's launch-to-exit time, and the
  APK, `libil2cpp.so` and metadata sizes.
- The lane runs only on a manual dispatch of `unity-tests.yml` with `android_player`. A missing Android module, SDK,
  NDK or JDK on a runner is runner maintenance: the org's `ensure-unity-editor` gate uses the `EditorOnly` profile, so
  it does not check them.

Dispatch it on a branch or on `main`:

```sh
gh workflow run unity-tests.yml --ref <branch> -f android_player=true
```

## Cost and schedule

Measured on the 6000.5.2f1 licensed job. The project is new for each run, so each build is cold.

| Item                   | First build (2026-12-12, run 48998403681, `ELI-MACHINE`) |
| ---------------------- | -------------------------------------------------------- |
| Unity build report     | 91.4 s                                                   |
| Editor, launch to exit | 106 s                                                    |
| Step                   | 108 s                                                    |
| `DxAudioSmoke.apk`     | 14,329,748 bytes, native code for `armeabi-v7a` only     |
| `libil2cpp.so`         | 11,212,008 bytes                                         |

The limits are 1,500 s for the editor and 30 minutes for the step.

`ELI-MACHINE` has the Android module, SDK, NDK and JDK for 6000.5.2f1. `DAD-MACHINE` has not built this player yet,
and a dispatch cannot choose its runner. The lane stays dispatch-only: on a nightly schedule, a runner without the
module would turn the scheduled run red. Add it to the schedule once both runners have built it, if a 108 s step each
night is worth catching an Android-only compile break before a release.
