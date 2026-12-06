---
name: plan-hygiene
description: Keep PLAN.md lean - ordered open tasks, blockers, and acceptance criteria only. Move standing rules to context/skills and completed work to progress/ logs. Use when editing PLAN.md, ending a session, or removing plan bloat.
metadata:
  category: Core
---

# Plan Hygiene

`PLAN.md` answers: what remains, what blocks it, and how will we know it is done?

## Content ownership

| Content                                                       | Home                              |
| ------------------------------------------------------------- | --------------------------------- |
| Ordered open tasks, blockers, dependencies, acceptance        | `PLAN.md`                         |
| Tracks, session loop, done check, work style                  | `GOAL.md`                         |
| Standing repository rules                                     | `.llm/context.md`                 |
| Durable constraints, roadmap, decisions                       | `.llm/references/`                |
| Reusable procedures                                           | `.llm/skills/*/SKILL.md`          |
| Completed work, gate results, measurements, audit trail       | `progress/session-NNN-slug.md`    |
| Raw captures and benchmark output                             | `.artifacts/`                     |

`PLAN.md`, `GOAL.md`, `progress/`, and their Unity metas are local-only and gitignored. Never force-add, package, or publish
them. The one copy is the tracker issue: it carries `PLAN.md` from `## Queue` to the end, which includes the owner list.

## Plan contract

- An ordered queue of checkbox lines. A session takes the first unchecked line that is not blocked, and at most one
  line is marked `in progress (PR #N)`.
- Each line states the remaining action, its issue, and its gate. Include a blocker only when it changes execution.
- Blocked lines move to a "Waiting on the owner" list that names the decision or action each needs. Each session
  checks that list first; a line whose block the owner resolved returns to the queue at its earlier position.
- Tick a line after its pull request merges and its gate passes. Delete ticked lines at the next re-triage. Do not
  keep landed PRs or session summaries.
- Re-triage when no line is unblocked or new issues pile up: inventory open issues and their last comments, then
  reorder.
- A tracker issue mirrors the queue. `PLAN.md` stays the source. After each change, replace the issue body with the
  `DISCLOSURE: LLM-GENERATED TEXT` line followed by `PLAN.md` from `## Queue` to the end.
- Omit standing constraints, command catalogs, and repeated status sections.
- Do not copy an issue or skill into the plan. Link the authoritative source.
- Target 60 lines; review before exceeding 80.

## Session close

1. Read the whole plan and the session evidence.
2. Map each old requirement to an open task, durable reference, or completed-work record.
3. Move history into the session log; route durable facts to their owner.
4. Rewrite the plan; confirm every unresolved requirement and blocker survives.
5. Regenerate the skills index if skills changed, then run `npm run lint:llm`.
