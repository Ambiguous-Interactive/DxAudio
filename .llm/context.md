# LLM Agent Instructions

Procedural skills live in the [skills/](./skills/) directory. See the generated [Skills Index](./skills/index.md) for
the full catalog with trigger conditions.

Every skill is a `SKILL.md` folder following the [Agent Skills](https://agentskills.io) format (`name` + `description`
frontmatter, metadata for grouping). Front-end pointer files (`AGENTS.md`, `CLAUDE.md`, `.cursorrules`,
`.windsurfrules`, `.github/copilot-instructions.md`) are thin wrappers that delegate here; this file is the single
source of truth.

## Repository Overview

- **Package**: `com.wallstop-studios.dxaudio`
- **Version**: 0.9.0
- **Repository**: <https://github.com/Ambiguous-Interactive/DxAudio>
- **Root namespace**: `WallstopStudios.DxAudio`
- **Minimum Unity**: `2021.3` (development host: `6000.6.7f1`)
- **License**: MIT No Attribution

DxAudio is a data-driven sound-effects and music package: cue and track assets, a pooled voice player with priority and
rate limits, a music player with crossfades, overrides and composing ducks. It has no package dependencies. An
editor-only assembly holds authoring tools and is never referenced by the runtime. This folder is the git repo root,
nested under a Unity project's `Packages/`; open agent frontends with this folder as the workspace root.

## Project Structure

```text
Runtime/                              # The shipped assembly (WallstopStudios.DxAudio.asmdef)
  Core/                               # Engine-free logic: no UnityEngine types
    AudioMath.cs                      # Decibel/linear conversion, one-pole smoothing, positive modulo
    AudioLoudness.cs                  # Loudness helpers
    Dsp/                              # DSP chain: the contract, the ordered chain and the effects
    MusicAttenuation.cs               # Fades, ramps and low/high-pass math
    MusicDuckStack.cs                 # Duck composition and holder bookkeeping
    MusicDuckLease.cs                 # Copy-safe lease structs
    MusicDuckHolders.cs               # Holder identity and release policy
    MusicEase.cs                      # Ease curves
    MusicHandOff.cs                   # Crossfade hand-off state
    MusicOverride.cs                  # Override stack
    MusicRamp.cs                      # Ramp state
    SfxPriority.cs                    # Priority ordering
    SfxSelection.cs                   # Round-robin, no-repeat take selection
    SfxThrottle.cs                    # Per-cue rate limiting
    SfxVoiceArbiter.cs                # Idle-first, priority, then oldest voice policy
    SfxVoiceState.cs                  # One pooled voice's observable state
    UnityObjects.cs                   # The only Unity-aware shim in Core
  Assets/                             # ScriptableObject data: SfxCue, SfxVariant, SfxLibrary,
                                      # MusicTrack, MusicLibrary, MusicDuck
  Players/                            # MonoBehaviours SfxPlayer and MusicPlayer, plus the VoiceClip helper
  Integrations/DxMessaging/           # Optional assembly: message-driven control for SfxPlayer. Guarded by a
                                      # version define, compiled only when com.wallstop-studios.dxmessaging is present
Editor/                               # Editor-only assembly: cue and duck inspectors, library validation
Tests/Editor/                          # EditMode tests, mirroring Core/ and Unity/
  Core/                               # Engine-free tests, shared with .net-tests
  Unity/                              # Tests that need Unity objects
  Integrations/DxMessaging/           # Tests that also need the optional package
.net-tests/                            # Plain .NET NUnit run of Runtime/Core + Tests/Editor/Core
scripts/                               # Typed Python harness: gates, lints, MCP sync, Unity bridge
.llm/                                  # This harness (context, skills, references, MCP config)
.devcontainer/                         # VS Code devcontainer: agent CLIs, MCP, Z.ai/OpenRouter
.github/                               # CI, release, meta and npm payload checks
```

## Audio Invariants

1. **`Runtime/Core` never references UnityEngine**, except `UnityObjects.cs`, the single Unity-aware shim. Core must
   compile and test on plain .NET through `.net-tests`.
2. **`SfxPlayer.Play` never allocates.** Voices, takes and selected variants are resolved from pre-sized storage. A new
   per-play allocation is a regression, not a style issue.
3. **A voice that holds a loop is never stolen.** Priorities order stealing only between non-looping voices; equal or
   higher priority drops the incoming cue.
4. **Ducks compose, they do not overwrite.** Every live `Many` duck contributes; the result is the most restrictive
   volume and filter set. A `One` duck asserts and releases as a single state. Released holders must never leave a stale
   contribution behind.
5. **Muted players keep state.** Muting detaches output, not voice or timer state, so loops and music resume in time.
6. **Serialized asset fields are a public contract.** Renaming one needs `[FormerlySerializedAs]` and a changelog entry.
   Published `0.2.x` assets must keep loading.
7. **Optional integrations are guarded, not declared.** An assembly under `Runtime/Integrations/` pairs a
   `versionDefines` entry for the other package with a `defineConstraints` entry naming that symbol, and `package.json`
   does not list the package. Anything else fails `package_check.py`.

## Skills Reference

See the generated [Skills Index](./skills/index.md). Regenerate it after adding or editing any skill:
`uv run --no-project scripts/uv_environment.py --repair && uv run scripts/generate_skills_index.py` (validated by
`scripts/lint_llm_instructions.py`).

### SKILL.md Contract

Each skill is a directory `.llm/skills/<skill-name>/SKILL.md` with frontmatter `name` (lowercase, hyphenated, matching
the directory), `description` (single-line ASCII, up to 1024 characters), and `metadata.category` in `Core`, `Workflow`,
or `Feature`. Bodies stay under 300 lines; bulk material moves to `.llm/references/`. See
[manage-skills](./skills/manage-skills/SKILL.md).

## Critical Rules

### C# and Unity

1. Target C# 9 (`LangVersion 9.0` in `.net-tests`); the package supports Unity 2021.3 and newer. Block-scoped
   namespaces; `using` directives go inside the namespace. Never use an `init` accessor or a `record`: Unity's
   profile has no `System.Runtime.CompilerServices.IsExternalInit`, so the assembly fails to compile there while
   `.net-tests` passes (a real CI failure, session 018).
2. Format with CSharpier (`dotnet tool run csharpier format`). Tools are pinned in `.config/dotnet-tools.json`; never hand-format.
3. Explicit types and explicit access modifiers. Braces on every body. Prefer `sealed` and `readonly` where behavior allows.
4. Comparison operators read ascending: only `<`, `<=`, and `==` against the left operand. Write `0 < count`, not
   `count > 0`. Enforced by source review and the lint suite.
5. No LINQ in `Runtime/` or `Tests/`. Plain loops over concrete collection types keep audio paths allocation-free.
6. No `foreach` over a `string` in production: its enumerator is a class. Use a counting loop.
7. Unity object null checks use the Unity `==`/`!=` operators. Never use `?.`, `??`, `is null`, or an implicit bool on a
   `UnityEngine.Object`; those bypass the destroyed-object check. Tests assert `Assert.That(value == null)` /
   `Assert.That(value != null)`.
8. Public APIs validate inputs and prefer `TryXxx` plus `out` over exceptions for expected failure. Assign every `out` immediately before its return.
9. One top-level type per file. Unity object types match their file name.
10. `Runtime/Core` stays Unity-free. Engine types belong in `Runtime/Assets`, `Runtime/Players`, or the
    `UnityObjects.cs` shim.
11. Commit a `.meta` for each visible file and folder. Unity skips dot paths and folders ending in `~`.
    Keep generated `csc.rsp` and `WarningsAsErrors.ruleset` files and their companions untracked. For sample references,
    see [create-unity-meta](./skills/create-unity-meta/SKILL.md).
12. The npm archive includes `Runtime`, `Editor`, `Tests`, the `Samples~` entries in `package.json` and package metadata.
    Keep `Documentation~` and development tools out of the archive. Verify with `npm run package:check`.
13. Break the API of the last release when the new one is simpler or more flexible, with a `**Breaking:**` CHANGELOG entry and its migration. Bump the minor version in 0.x and
    the major version from 1.0.0. Renders must repeat within a version, not match an older one ([decision](./references/product-decisions.md#a-simpler-api-over-old-versions)).
14. Audio callbacks and per-frame code must not allocate, box, or log in the steady state. Measure with the allocation probe before claiming a fix.
15. Never hide a compiler warning. Every assembly compiles with warnings as errors: Unity feeds the generated `csc.rsp` and `WarningsAsErrors.ruleset` beside each assembly
    definition into that compile, and `scripts/sync_compiler_policy.py` writes them for local and CI runs. They are gitignored, so no consumer inherits the policy and
    hand-editing one cannot hide a warning. `Runtime/` and `Editor/` carry no `#pragma warning disable`, no other `.rsp` or `.ruleset` exists, and `.net-tests` keeps
    `TreatWarningsAsErrors`. Fix the warning or version-guard the API; `scripts/lint_assembly_warnings.py` enforces this in the fast check, the gate, and CI. Unity CI also
    loads the pinned WUH and NUnit analyzers under `.net-tests/UnityHelpers.ruleset`; `.net-tests/Catalog/UnityAnalyzers.cs` runs them there over all C# that Unity compiles, on
    Unity 2021.3's compiler (#589). It names an assembly, `#if` branch or Unity type it cannot check. Unity types resolve only as `SourceChecks.UnityTypes` declares them (#476).
16. Every enum starts with an `[Obsolete]` `Unknown = 0` member and gives every other member an explicit value. A
    serializer writes 0 into a field that never carried a value, so a zero that is also a real choice cannot tell
    "unset" from "chosen". Naming `Unknown` in code is a compile error by design: handle it through the default branch
    or a positive list of the real values. `scripts/lint_enum_defaults.py` enforces this in the fast check, the gate,
    and CI.
17. Cross-thread 64-bit state never uses `Volatile.Read`, `Volatile.Write`, `Thread.VolatileRead`,
    `Thread.VolatileWrite`, or a `volatile` 64-bit field. IL2CPP implements `volatile` as a plain access plus a
    memory barrier, so a 32-bit player reads or writes a `long` as two words. Supported 32-bit player targets are
    Android (ARMv7) and Web (wasm32); Windows x86 is not supported. On a 64-bit editor path, guard the code with
    `#if UNITY_EDITOR` (or `#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER` when plain `.net-tests` must compile it) and
    use 64-bit `Interlocked`. On any player path, never use 64-bit `Interlocked` (`long`, `ulong`, or `double`),
    because on 32-bit Android (ARMv7) it takes a process-global lock and the audio callback must not wait; use a
    32-bit seqlock or another lock-free protocol. `scripts/lint_atomic_state.py` enforces the banned `Volatile`
    forms and `.net-tests/Catalog/PlayerInterlocked.cs` enforces the player-path 64-bit `Interlocked` ban in the
    fast check, the gate, and CI.
18. Make a value of a non-primitive, non-enum struct with `new()` or `new Foo(...)`, never `default`: `default` hides
    that a value is made. Primitives take a literal; an enum's unset value stays `default`, because rule 16 makes
    `Unknown` unnameable; nullable value types and reference types take `null`; a type parameter keeps `default`
    unless a `class` or base-class constraint makes it a reference type. `.net-tests/Catalog/StructDefaults.cs`
    enforces this in every `.cs` file that git lists, in the fast check, the gate, and CI. Its control tree,
    `.net-tests/Catalog/Controls/`, is left out of that run: `.net-tests/run_checks.py` checks it against its
    `// flagged:` markers instead.
19. Never convert a `float` or `double` to an integer or enum in `Runtime/` without a NaN and range guard: CoreCLR,
    Mono x64, Mono ARM64, and IL2CPP disagree on NaN and out-of-range casts. Use the shared bounded `AudioMath` helpers
    (`TruncateToInt`, `RoundToInt`, `FloorToInt`, `CeilingToInt`, `TruncateToInt64`, `RoundToInt64`),
    `AudioMath.ClampFinite` with in-range bounds, a finite in-range constant, or a local NaN-rejecting range guard on
    the same local, parameter, or immutable `readonly` field. `.net-tests/Catalog/FloatToIntCasts.cs` enforces this
    across all of `Runtime/` in the fast check, the gate, and CI.
20. Give each asset type one public factory, `Create(in FooOptions)`, which `.net-tests/Catalog/AssetFactories.cs` enforces in `Runtime/` (#548). Pair each option's setter
    with a zero-allocation `readonly` `With*` method; see [product decisions](./references/product-decisions.md#fluent-builders-on-options-structs).
21. Implement `IEquatable<T>` with matching `Equals(object)` and `GetHashCode()` on each public, compared or hashed struct except a `ref struct` (C# 9).
    Build every hash with `DxAudioHashCode`. Add all compared fields, then return `ToHashCode()`. Pair `ReferenceEquals` with `AddReference`. Cast enums to their underlying
    type and add a non-primitive struct's own hash. The builder handles signed zeros, NaNs and destroyed Unity objects without a random seed. WUH023 checks public structs.
    `.net-tests/Catalog/HashCodes.cs` and `StructEquality.cs` check all listed C# files as in rule 18, including uses of `EqualityComparer<T>.Default` (#518).
22. A `cref` in the docs of a member users can reach names only what they can reach: a public or protected member of a public or protected type. Write the rest in
    words, and a Unity message as `<c>OnAudioFilterRead</c>`. `.net-tests/Catalog/PublicDocCrefs.cs` refuses the rest in `Runtime/` and `Editor/` (#509).

### Testing

- EditMode tests live in `Tests/Editor`, grouped by feature. Name methods as behavior sentences
  (`ALoopHoldsItsVoiceUntilItsOwnHandleStopsIt`).
- Engine-free tests run in Unity EditMode and on plain .NET through `.net-tests/run_checks.py`. It runs the classes that
  count allocations again in Debug IL: a JIT runs boxes there that it skips in Release IL, and the Unity editor can
  compile Debug IL (#207). Every new `Core` behavior needs a test in `Tests/Editor/Core`.
- Asset and player behavior belongs in `Tests/Editor/Unity` when it needs Unity objects.
- Data-driven `TestCaseData` cases beat repeated near-identical tests.
- Close every temporary `AudioSource`, `GameObject`, or `ScriptableObject` in a `using` cleanup scope; never leave
  pooled voices playing into the next test.
- A loop-voice test must stop its handle; a leaked loop keeps the pool busy and fails later tests for the wrong reason.

### Validation Ladder (Run After Each Change)

```bash
npm run check:fast     # changed files: format, lints, scoped self-tests
npm run check:gate     # full local gate before push
npm run check:analysis
npm run unity:tests    # EditMode through the host bridge, or batchmode when no bridge runs
```

Escalate on failure; never relax a budget or skip a lane to make a run pass. Record measured outcomes in `progress/`,
durable constraints here or in `.llm/references/`.

Treat every test or CI failure as a defect to investigate. Preserve the failed run, establish its root cause, and
verify a fix before landing. Controlled reproductions must test a stated hypothesis and preserve their results,
including failures.

Never re-run a failed, cancelled, or timed-out CI job to get a green result: not with `gh run rerun`, the re-run
button, a workflow dispatch, or an empty commit. This includes a failure that looks like a runner or network flake:
a flake is a defect with a cause. Follow [When a check fails](./skills/ship-changes/SKILL.md#when-a-check-fails).

Install apt packages in CI only through `.github/scripts/install_apt_packages.py`. apt's timeout ends a silent
connection but not a slow one, and apt does not leave a slow mirror, so a slow Ubuntu mirror once held Core tests until
the job limit (#242). The script installs cached archives and limits each network step. On a cache miss, curl
downloads each archive that apt names, moves to the next mirror when a transfer stays slow, and checks the SHA-256. When
no mirror delivers, the one that sent the most before it was left as too slow gets one more try with no speed limit, in
the time that is left (#247). A list refresh starts with the mirror that worked.

The upstream coverage step fetches the files that it reads from unity-helpers and the build-lock repository in one
call for each step. Each call has 3 attempts and a 30 s limit for each attempt. It then reads the unity-helpers clone
with `GIT_NO_LAZY_FETCH=1`, because a lazy fetch has no retry (#279). A new read needs its path in a prefetch. Without
one, a git that supports `GIT_NO_LAZY_FETCH` (2.44.1 or newer, and fix releases of older lines, such as 2.43.4) fails
the read at once. A git without that support fetches the file with no retry.

### Credentials

Before you ask the owner for access, check what the environment already gives. Every shell loads the gitignored
`.env.local`; list its variable names, never its values. The stored `gh` login can lack the `workflow` scope that a
push to `.github/workflows/` needs. Push that change with `GH_TOKEN="$GITHUB_PERSONAL_ACCESS_TOKEN" git push`, and ask
the owner only when that token also lacks the scope: `GH_TOKEN="$GITHUB_PERSONAL_ACCESS_TOKEN" gh api -i user`
prints its scopes in the `X-OAuth-Scopes` header.

### Planning and session records

- `PLAN.md` holds the ordered work queue, its selection rules, and the items waiting on the owner. A tracker issue
  mirrors it from `## Queue` to the end. Follow [plan-hygiene](./skills/plan-hygiene/SKILL.md).
- `GOAL.md` holds the tracks, the session loop, and the done check that `/goal Achieve GOAL.md` uses: one queue item
  per session, which can take more than one merged pull request.
- Completed work, measurements and validation evidence go to `progress/session-NNN-brief-description.md`.
- `PLAN.md`, `GOAL.md`, `progress/`, and their Unity metas are local-only and gitignored. Never force-add them.

### User-Facing Copy

All human-readable text uses Simplified Technical English: short, direct, active. PR titles are at most 50 characters;
PR bodies carry `**Why:**`, up to five `**What:**` bullets, a before/after changes table, a performance table with
before/after runtime and allocated bytes (plus one setup line), and `Fixes #N` (or `Refs #N` for partial work). Start
each new CHANGELOG entry with a verb.
Use one sentence of at most 300 rendered characters. Prettier joins soft wraps in `CHANGELOG.md`, and
`scripts/lint_changelog_length.py` rejects wrapped entries in every release. Source files use the 180-character line length in
`.editorconfig`, which `.prettierrc.json` and `.csharpierrc` carry. See [simple-writing](./skills/simple-writing/SKILL.md).

`CHANGELOG.md` describes the package since the last release, not since the last commit. An `[Unreleased]` `Changed`,
`Fixed`, or `Security` entry must name behavior a release actually shipped; fold a fix or change to an unreleased
feature into that feature's `Added` entry. Decide with git against the newest release tag, never memory. See
[changelog](./references/changelog.md).

### Before/after and performance evidence

Every pull request description includes both a before/after changes table and a performance table (runtime and allocated
bytes, before and after, plus one line naming the Unity or .NET runtime, editor or player, and sample count). In the
before/after table, use PNGs for visual stills, animated WebP or GIF files at 45 frames per second or higher for
animations, and short phrases for behavioral, doc, or tooling changes. Use the same view and conditions on both sides,
include any case that got slower, and for prose- or config-only changes mark the performance row N/A. If the
environment makes a capture or measurement impossible, state the specific limitation in the row and include every
comparison that is available. See [ship-changes](./skills/ship-changes/SKILL.md#pull-requests).

### Merging

An agent with write access merges its own pull requests once every check passes; it does not leave green work for a
human to merge. Merge the older pull request first, update a conflicting branch from `main` rather than stacking a new
one, and close the issue the work completes. See [ship-changes](./skills/ship-changes/SKILL.md#landing).

### LLM Attribution

Agent-written issues, PR bodies, reviews, and comments start with `DISCLOSURE: LLM-GENERATED TEXT` as the first line.
See [llm-attribution](./skills/llm-attribution/SKILL.md).

## Dev Container, MCP, and Agent Tooling

- Prefer the MCP servers over shell commands. Use the **GitHub MCP server** for every GitHub read or write: pull request
  state and files, checks and job logs, review threads, comments, issues, reviews, and merging. Use the **git MCP
  server** for local repository work: status, diffs, log, show, branches, staging, and commits. Reach for `gh`, `git`,
  or `curl` only for what a server does not expose, such as `git push`, `git fetch`, worktrees, or a merge that
  conflicts.
- Both servers return structured data, paginate predictably, and keep credentials out of the transcript. A shell
  pipeline over `gh api --jq` is the fallback, not the default.
- The devcontainer installs `nanocoder`, OpenCode v2, Codex, Claude Code, and the Antigravity CLI (`agy`) as the
  non-root user. Never use `sudo npm`; rerun `uv run .devcontainer/install_npm_tools.py` for npm tools, `python3 .devcontainer/antigravity_cli.py` for `agy`,
  `python3 .devcontainer/codex_daemon.py` when Codex hides newer models (its [daemon](../.devcontainer/README.md#codex-app-server-daemon) lags the CLI), or rebuild.
- The C# analysis builds with the SDK that `.net-tests/global.json` pins, and the C# tools need that SDK's major
  version or newer with a released runtime (not an x.0.1xx preview), from the first `dotnet` on `PATH`. A devcontainer
  built before the pin has SDK 9 at `/usr/bin/dotnet`. Then `scripts/dotnet_sdk_check.py` fails before the C# tools
  run, in the fast check and the gate, and names both versions. After a pin bump within one major version, the
  analysis fails instead, and dotnet's error names the pinned SDK and `global.json`. For either, rebuild the
  devcontainer, or install the pinned SDK and put its `dotnet` first on `PATH`.
- Secrets live in gitignored `.env.local` (template `.env.local.example`). Generated agent and MCP configs are
  gitignored and reference environment variables, never literals.
- `npm run mcp:sync` writes the seven frontend configs; `npm run mcp:doctor` checks credentials and endpoints.
- Unity runs on the host. Container agents reach it through the host HTTP bridge: host `npm run unity:mcp:host`,
  container `npm run mcp:sync`. See [unity-mcp](./skills/unity-mcp/SKILL.md). The host is ARM64 with an Adreno GPU
  and has crashed its editor repeatedly, so read [host-environment](./references/host-environment.md) before
  blaming a change for a local crash.
- Prefer the Unity bridge for tests (`npm run unity:tests`) over a cold batchmode import.
- Bridge play mode is refused by default, because play mode stops the editor answering and the CLI's `test run`
  defaults to `all`. `test_run` must say `mode` `editor`; run a PlayMode suite as its own batchmode editor with
  `scripts/run_unity_validation.py --suite playmode`. A PlayMode test never imports or writes an asset, because an
  import inside play mode refreshes the asset database in the running player loop. See
  [unity-mcp](./skills/unity-mcp/SKILL.md#play-mode).

## Front-End Pointer Files

| File                              | Consumer                                       | Contract                          |
| --------------------------------- | ---------------------------------------------- | --------------------------------- |
| `AGENTS.md`                       | Codex, OpenCode, nanocoder, Goose, most agents | Delegates to `./.llm/context.md`  |
| `CLAUDE.md`                       | Claude Code                                    | Delegates to `./.llm/context.md`  |
| `.cursorrules`                    | Cursor                                         | Delegates to `./.llm/context.md`  |
| `.windsurfrules`                  | Windsurf                                       | Delegates to `./.llm/context.md`  |
| `.github/copilot-instructions.md` | GitHub Copilot                                 | Delegates to `../.llm/context.md` |
