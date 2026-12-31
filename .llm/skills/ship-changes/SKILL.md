---
name: ship-changes
description: Validate and ship DxAudio changes - CSharpier, the Python lint gate, .meta companions, .NET core tests, Unity EditMode tests, commit subjects, PR handoff, pushes that change workflows, and root-causing a failed, cancelled, timed-out, or flaky CI check instead of re-running it. Use before committing, pushing, or opening a pull request, and whenever a CI check fails.
metadata:
  category: Core
---

# Ship Changes

## Validation ladder

| Layer             | Scope             | Command                                  |
| ----------------- | ----------------- | ---------------------------------------- |
| Fast check        | changed files     | `npm run check:fast`                     |
| Full local gate   | every check       | `npm run check:gate`                     |
| C# analysis      | Runtime/Core      | `npm run check:analysis`                         |
| Unity EditMode    | assets + players  | `npm run unity:tests`                    |
| CI                | ubuntu + windows  | `.github/workflows/llm-lint.yml`         |

Escalate on failure. Never relax a budget, skip a lane, or delete a test to get green.

## Pre-commit checklist

1. Format touched `.cs` files: `dotnet tool run csharpier format <paths>`.
2. Format touched Markdown: `npm run format:md`; verify with `npm run format:md:check`.
3. `.llm` changed: `npm run lint:llm` (use `lint:llm:fix` for index or version drift, then review the diff).
4. Added any visible file or folder: commit its `.meta` companion; `npm run lint:meta-companions` fails otherwise.
5. `scripts/**` or `.devcontainer/**` changed: `uv run scripts/tests/run_all.py`.
6. When the manifest or shipped assets change, run `npm run package:check`. Compare the archive with the
   [package contents](../../context.md#c-and-unity) and verify that each sample path in `package.json` contains its scene.
7. Unity suites: `npm run unity:tests` when runtime, asset, or player behavior changed.
8. `.github/workflows/` changed: `npm run lint:workflows`. It runs the actionlint, shellcheck, and pyflakes versions
   that `scripts/python~/uv.lock` pins, as CI and the gate do.

## Commit shape

- Imperative subject, at most 72 characters, subsystem first. Body explains why, then what, then how it was verified.
- Reference the issue ID in the body. One logical change per commit.
- Never commit generated configs, `.env.local`, `progress/`, `PLAN.md`, or `GOAL.md`.

## CHANGELOG

Keep `CHANGELOG.md` focused on features, fixes, visible behavior and serialized data changes. Leave out tests, CI,
tooling and release mechanics. Follow the [copy rules](../../context.md#user-facing-copy) for each entry and put
the issue reference at the end. Never edit a released section.

Use `Changed`, `Fixed` or `Security` for behavior a release shipped. Fold changes to an unreleased feature into its
`Added` entry. See the [changelog guide](../../references/changelog.md).

## Pull requests

```markdown
DISCLOSURE: LLM-GENERATED TEXT

**Why:** <one sentence>

**What:**

- <one change, one line, up to 12 words>
- <two to five bullets>

|                          | Before          | After          |
| ------------------------ | --------------- | -------------- |
| <noticeable change, 1-5> | <still/clip/words> | <still/clip/words> |

| Case               | Runtime before | Runtime after | Allocated before | Allocated after |
| ------------------ | -------------: | ------------: | ---------------: | --------------: |
| <hot/changed path> | <time>         | <time>        | <bytes>          | <bytes>         |

<Unity/.NET version, editor or player, and runs/calls per measurement.>

Fixes #N
```

Title at most 50 characters, naming the user-visible effect. Use `Refs #N` instead of `Fixes #N` when part of an issue
remains open. Every PR description MUST include both tables:

- **Before/after table (1 to 5 rows):** One row per noticeable change, named after the situation (not a class name).
  Use PNG stills for visual changes, WebP or GIF at 45 fps or more for motion, and a few words for behavioral, doc, or
  tooling changes. If a visual capture is unavailable in the environment, state the specific limitation in the row.
- **Performance table (runtime + allocated bytes):** Compare before and after on the affected paths (common case,
  new path, and any case that got slower) with one setup line underneath. For prose- or config-only changes, state
  `N/A (no runtime code changed)` in the table.

No validation transcripts, file tours, or review narration in the body. Never request a review from a person, team,
bot, or automation that has not reviewed the pull request. Asking an existing reviewer to re-review after its threads are
resolved is allowed, and is the way out of a stale blocking review.

## Tooling

Use the MCP servers first, and the shell only for what they cannot do.

| Task                                    | Use                                       | Shell fallback            |
| --------------------------------------- | ----------------------------------------- | ------------------------- |
| PR state, files, reviews, review threads | GitHub MCP `pull_request_read`            | `gh pr view --json`       |
| Check and job status, job logs           | GitHub MCP `actions_list`, `get_job_logs` | `gh pr checks`, `gh run`  |
| Open, update, or merge a PR              | GitHub MCP `create_pull_request`, `merge_pull_request` | `gh pr merge` |
| Issues and comments                      | GitHub MCP issue and comment tools        | `gh issue`, `gh api`      |
| Status, diff, log, show, branch, stage, commit | git MCP `git_status`, `git_diff`, `git_log`, `git_show`, `git_checkout`, `git_add`, `git_commit` | `git ...` |
| Fetch, push, worktree, conflicting merge | shell                                     | —                         |

A push that changes `.github/workflows/` needs the `workflow` scope. Use the token that the environment already has, as
[credentials](../../context.md#credentials) shows, before you ask the owner for access.

## Landing

An agent with write access lands its own pull requests; it does not wait for a human to merge.

1. Wait until every check on the head commit passes, including `Unity CI Success`. That aggregate treats a skipped
   licensed Unity job as passing, so fork pull requests pass without waiting on jobs that never run. Read the result with
   the GitHub MCP server (`actions_list` for the run and its jobs, `get_job_logs` for a failure).
2. Merge the older pull request first. If a newer branch conflicts, update it from `main`, resolve, and wait for CI on the new head.
3. Merge with the method the repository allows. This repository permits squash merges only, so a session's commits land
   as one; the pull request body and the review threads are the record of how they were built.
4. Delete the branch after the merge, and close the issue the body names when the merged code meets its acceptance.
5. Never force-push a branch under review, and never merge over a failing or queued check.

A stale review that blocks merge after every thread is resolved is a state to fix, not to wait on: ask the reviewer that
already reviewed to re-review, and when it stays stale, record who merged and why in the pull request.

## When a check fails

A failed, cancelled, or timed-out check is a defect, also when it looks like a runner or network flake. Only a
[superseded run](#superseded-runs) is not. Never re-run a check: not with `gh run rerun`, the re-run button, the MCP
`rerun_failed_jobs` method, a workflow dispatch, or an empty commit. A passing re-run proves only that the failure is
intermittent; the cause stays. Find the cause and remove it:

1. Keep the run, and find the step that failed and when. `gh api repos/<owner>/<repo>/actions/runs/<run>/jobs` gives each
   step's start and end time. A job that reached its `timeout-minutes` shows as cancelled, and the step with no end time
   is the one that stalled. `gh run view <run> --job <job> --log` gives the log with a timestamp on each line.
2. Read the last output before the failure, and the gaps between timestamps. Compare the step's duration across recent
   runs (`gh run list --workflow <file> --limit 60`) to see how often the failure, or a near miss, happens.
3. State a hypothesis and reproduce it locally with a control, for example a local server that sends one byte every 2 s.
   Keep the results.
4. File an issue with the timeline, the cause, and the evidence. Land a fix that removes the whole class of failure, with
   a test that fails without it. A slow network, for example, needs a cache and a wall-clock limit, not a longer wait.
5. If the failure is on `main`, it stays red until the fix lands. The fix's own push is the next run.

Use the [failure policy](../../context.md#validation-ladder-run-after-each-change) for the rules this procedure follows.
#242 is a worked example: an Ubuntu mirror stall, its reproduction, and the cache-first installer that removed it.

### Superseded runs

A workflow with `cancel-in-progress: true` cancels its older run when a newer commit starts a run in the same
concurrency group. The cancelled run has the annotation "Canceling since a higher priority waiting request for
`<group>` exists". The jobs that it stopped are not defects. Neither is an aggregate job, such as `Unity CI Success`,
that failed only because a job it needs was stopped. A job that failed before the cancellation is a defect: follow the
steps above for it. A cancellation with no such annotation is a defect. Check the run for the newer commit as well.

## Close the planning record

Move completed work and evidence to `progress/`. Tick the landed item in the `PLAN.md` queue, name the next item, and
mirror the queue to its tracker issue. See [plan-hygiene](../plan-hygiene/SKILL.md).

## Related

- [bump-version-release](../bump-version-release/SKILL.md) - release flow
- [create-editmode-test](../create-editmode-test/SKILL.md) - test conventions
