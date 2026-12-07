# IL2CPP allocation lane

IL2CPP turns IL into C++, so a path can allocate in a shipping player and not under Mono or CoreCLR. This lane builds
the allocation tests into a Windows IL2CPP development player on the licensed runner, runs the player, and judges its
NUnit result (#272).

## What runs

- `scripts/unity/unity_validation.py run --il2cpp-allocations` stages the package and keeps only the test sources in
  `ALLOCATION_SUITE`. The Unity Test Framework builds them into a player: `-testPlatform StandaloneWindows64`, with
  IL2CPP set by a test settings file.
- `.net-tests/UnityValidation/AllocationPlayerBuild.cs` stops the framework from launching the player.
  `AllocationPlayerResults.cs` writes the player's result and quits. The validator runs the player headless
  (`-batchmode -nographics`) and gives it no license credentials.
- The lane fails on any failed or skipped case, on a suite fixture that passed no case, on a positive control in
  `POSITIVE_CONTROLS` that did not pass, and on a nonzero player exit. A counter that reads 0 in the player therefore
  fails the lane.
- A suite source must not use the editor assembly, or a Runtime member declared only under `#if UNITY_EDITOR`.
  `.net-tests/UnityValidation/test_runner.py` checks both. Put an editor-only case in `EditorAllocationTests`.

## Cost and schedule

Measured on the 6000.5.2f1 licensed job, 2026-12-07. The project is new for each run, so each build is cold.

| Item                   | Clean tree, run 47885290864 | Planted allocation, run 47887538525 |
| ---------------------- | --------------------------- | ----------------------------------- |
| Unity build report     | 29.5 s                      | 26.7 s                              |
| Editor, launch to exit | 43 s                        | 40 s                                |
| Player run             | 6 s                         | 6 s                                 |
| Step                   | 50 s                        | 47 s                                |
| Result                 | 76 cases passed, 5 fixtures | 21 cases failed                     |

The limits are 900 s for the editor, 600 s for the player, and 30 minutes for the step.

The lane runs on the nightly schedule, and on a manual dispatch with `il2cpp_player`. It does not run for a pull
request: each PR run would take about 50 s (about 12%) more licensed time (#259). The 31 s standalone player-script
check also skips pull requests. Run the lane for each pull request if a nightly run finds an IL2CPP-only allocation that a pull
request added.

## Evidence

- In the clean run, the positive controls passed, so the `GC.Alloc` counter reads above 0 in the player. All 76 cases
  that the five fixtures compile for Unity ran: 72 `[Test]` and `[TestCase]` cases and 4 `CallbackBlockSizes` cases.
- The plant added `GC.KeepAlive(new object())`, under `#if !UNITY_EDITOR`, to `SfxThrottle.IsReady` on the double
  clock. EditMode passed 1312 and 1338 tests, the same as the clean run. The lane failed 21 cases, and each one
  reaches that overload. For example, "A struct key does not allocate in SfxThrottle.IsReady on a double clock" had
  1,000 calls and 1,000 `GC.Alloc` samples. The float-clock cases, which do not reach it, passed.
