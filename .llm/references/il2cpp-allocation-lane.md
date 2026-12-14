# IL2CPP allocation and tier lane

IL2CPP turns IL into C++, so a path can allocate or compute different floating-point bits in a shipping player and not
under Mono or CoreCLR. This lane builds the allocation tests (#272) and the cross-platform tier tests (#191, A13) into a
Windows IL2CPP development player on the licensed runner, runs the player, and judges its NUnit result.
The Android ARMv7 IL2CPP build is described in [android-player-lane](./android-player-lane.md).

## What runs

- `scripts/unity/unity_validation.py run --il2cpp-allocations` stages the package and keeps only the test sources in
  `ALLOCATION_SUITE` (the six allocation fixtures plus `CrossPlatformFixtureCatalog`, `CrossPlatformFixtureReferences`,
  and `CrossPlatformTierTests`). The Unity Test Framework builds them into a player: `-testPlatform StandaloneWindows64`,
  with IL2CPP set by a test settings file.
- `.net-tests/UnityValidation/AllocationPlayerBuild.cs` stops the framework from launching the player.
  `AllocationPlayerResults.cs` writes the player's result and quits. The validator runs the player headless
  (`-batchmode -nographics`) and gives it no license credentials.
- The lane fails on any failed or skipped case, on a suite fixture that passed no case, on a positive control in
  `POSITIVE_CONTROLS` that did not pass, on a missing `CrossPlatformTier2:` non-bit-exact report, and on a nonzero
  player exit. It prints the `CrossPlatformTier2:` non-bit-exact fixture list on both passing and failing runs.
- A suite source must not use the editor assembly, a Runtime member declared only under `#if UNITY_EDITOR`, or an
  editor-only test/unbranched `#if UNITY_EDITOR` block. `.net-tests/UnityValidation/test_runner.py` checks all three.
  Put an editor-only case in `EditorAllocationTests`.

The music duck tests measure release by reason, holder and lease. They also change the release order at the same
peak and clear two simultaneous reasons. A separate case destroys a holder and checks that the first sweep and
retakes leave the other holders active without allocating.

## Paired EditMode runs

Only the concurrent EditMode command splits 29 integration-independent cases across its two projects.
The eight chain cases alone took [37 seconds on the slower runner](https://github.com/Ambiguous-Interactive/DxAudio/actions/runs/49097437274/job/151027625823).
Balance the groups by time when changing the assignments.

- The base project runs the eight chain cases and the noise gate that opens and closes.
- The integration project runs six graph cases, two full-pool cases, four listener allocation cases and four
  listener deadline cases. It also runs the mix bus render, impact source, monitored play and full-capacity graph meter.

Both projects run the remaining cases and report the Mix Monitor timings. Each pooled play case keeps its 100,000
measured calls. Each listener allocation case checks 4,096 audio blocks.
Single EditMode runs and the IL2CPP player keep their full suites.

If you add cases to these methods, update the expected counts in `PAIRED_PROBES` in `scripts/unity/unity_validation.py`.
Each project checks its NUnit report for distinct passing cases and rejects cases assigned to the other project.

## Cost and schedule

Measured on the 6000.5.2f1 licensed job. The project is new for each run, so each build is cold.

| Item                   | Allocation baseline (2026-12-07, run 47885290864) | Clean + A13 tier suite (2026-12-09, run 48396454265) | Planted Tier 2 drift (2026-12-09, run 48399141129) |
| ---------------------- | ------------------------------------------------- | ---------------------------------------------------- | -------------------------------------------------- |
| Unity build report     | 29.5 s                                            | 35.7 s                                               | 30.3 s                                             |
| Editor, launch to exit | 43 s                                              | 49 s                                                 | 46 s                                               |
| Player run             | 6 s                                               | 7 s                                                  | 8 s                                                |
| Step                   | 50 s                                              | 58 s                                                 | 54 s                                               |
| Result                 | 76 cases passed, 5 fixtures                       | 135 cases passed, 6 fixtures, 39/39 Tier 2 bit-exact | 10 Tier 2 cases failed, 9 non-bit-exact listed     |

The limits are 900 s for the editor, 600 s for the player, and 30 minutes for the step.

The lane runs on the nightly schedule, and on a manual dispatch with `il2cpp_player`. It does not run for a pull
request: each PR run would take about 58 s (about 14%) more licensed time (#259). The 31 s standalone player-script
check also skips pull requests. Run the lane for each pull request if a nightly run finds an IL2CPP-only allocation or
precision regression that a pull request added.

## Evidence

- **Allocation positive controls (#272):** In run 47885290864, the positive controls passed, so the `GC.Alloc` counter
  reads above 0 in the player. All 76 cases compiled for Unity ran. A planted `GC.KeepAlive(new object())` under
  `#if !UNITY_EDITOR` in `SfxThrottle.IsReady` (double clock, run 47887538525) passed EditMode (1312 and 1338 tests) and
  failed 21 IL2CPP cases (1,000 `GC.Alloc` samples per 1,000 calls).
- **Cross-platform tier tests (#191, A13):** Run 48391719021 immediately caught a real cross-platform NaN bit-pattern
  bug: `DspBakeHash` and `SfxRandomStream.Fork` hashed raw `float.NaN`/`double.NaN` bits (`0xFFC00000` /
  `0xFFF8000000000000` on x86 CoreCLR/Mono vs `0x7FC00000` / `0x7FF8000000000000` in IL2CPP C++). After canonicalizing
  to `AudioMath.CanonicalSingleBits` and `AudioMath.CanonicalDoubleBits`, clean run 48396454265 passed all 135 cases
  (76 allocation + 59 `CrossPlatformTierTests`) across 6 fixtures with 4 positive controls and reported
  `CrossPlatformTier2: 39/39 bit-exact, 0 non-bit-exact. Non-bit-exact fixtures: none.`, showing all 39 measured Tier 2
  DSP and `AudioMath` fixture outputs matched the Linux x64 CoreCLR references bit for bit on Windows x64 IL2CPP (no
  observable `a * b + c` fusion or libm drift across the suite).
- **Planted Tier 2 bound regression (#191, A13):** Planting `+1.5e-6f` (above `2^-20 ≈ 9.537e-7`) under
  `#if UNITY_5_3_OR_NEWER && !UNITY_EDITOR` in `DspFilter.Process` (run 48399141129) passed EditMode and failed 10
  IL2CPP cases (`Tier2_effect.filter`, all 8 control-source fixtures modulating `DspFilter`, and
  `NonBitExactTierTwoFixturesAreReported`, `maxDiff=1.505e-006`), printing all 9 non-bit-exact fixtures.
