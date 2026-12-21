---
description: Split a spec into ordered task files under .tasks/doing — no code written
argument-hint: "<specs/name.md>"
allowed-tools: Bash, PowerShell, Read, Write, Edit, Grep, Glob, AskUserQuestion
---

Plan this spec: **$ARGUMENTS**

Write **no implementation code**. Your entire output is one file per task under
`.tasks/doing/<spec>/` (`<spec>` is the spec's file name without `.md`), the spec's `Status:`
line set to `planned`, and a short report. `.tasks/` is git-ignored: it is local progress, not
part of any commit (`specs/README.md` → Tasks).

## 1. Read it and the code

Read the spec, `specs/README.md`, and the places in the code it names. If it still has
`## Open questions`, or its scope leaves two readings that lead to different work, ask the
user in **one** round of questions and fold the answers into the spec before planning.

If the spec already has tasks: leave every file in `.tasks/done/<spec>/` exactly as it is (it
is built), rewrite or delete the files in `.tasks/doing/<spec>/` and `.tasks/failed/<spec>/`,
and number new tasks on past the highest number used in any of the three folders. A task whose
`Task: <spec>/<NN>` commit exists (`git log --grep "Task: <spec>/"`) is built even when no
`done/` file records it (a fresh clone has no `.tasks/`): never reuse its number. If the spec
still carries a legacy `## Tasks` checklist, say so and ask before planning beside it.

## 2. Find the seams

The unit is the smallest thing worth reviewing and committing on its own — not the smallest
thing that could be written separately.

- Keep together anything that would leave the build or the product broken if only half
  shipped: a schema column and the query that reads it, a helper and its test, an endpoint
  and the integration tests that cover it.
- **A task is a vertical slice.** The entity, endpoint, tests, RTK Query slice, screen and
  translations for one capability go in **one** task. Never split a feature into "the API"
  and "the UI" by layer alone.
- Split backend from frontend only for a concrete reason, and name it in the task's Scope:
  - the backend part is big enough to review on its own (a new slice, a schema redesign, a
    migration that moves data) and the screen is substantial too;
  - the backend is useful with no screen at all (a job, an API that several later screens
    build on);
  - several later tasks each build a screen on the same API.
- Split between capabilities instead, when they could ship in either order: "archive
  messages" (its API and admin screen), then "the public archive page" (its API and page).
- If the spec is genuinely one feature, write one task. Do not manufacture splits.

Tasks are built in order, each committed before the next starts, so a task sees the code of
every task before it. Declare each real dependency with `Depends-on:`. Two tasks that need
each other both ways are one task. Two tasks that edit the same file depend on each other.

## 3. Write the task files

One file per task, `.tasks/doing/<spec>/<NN>-<slug>.md` (`NN` two digits, `<slug>` a few
kebab-case words from the subject):

```markdown
# 01 <one line: what this task does — it becomes the commit subject>

Spec: specs/<spec>.md
Depends-on: <NN, NN — omit the line when nothing blocks the task>

## Scope
<concrete, checkable bullets, or one sentence when that is enough>

## Out of scope
<neighbouring areas, including files a later task owns>

## Done when
<the tests and hand checks beyond `pnpm verify`>
```

Keep each task to what a builder needs; do not repeat the spec's whole scope in every task,
and do not repeat `CLAUDE.md`.

Then change the spec's `Status:` line to `Status: planned` (add it as the second line if it is
missing). Do not add a `## Tasks` section to the spec.

## 4. Report, then stop

List the tasks in order with their dependencies and file paths, and anything in the spec you
deliberately left out of the tasks and why. Do not commit. Tell the user to review the task
files — editing them by hand is fine — and then run `/spec-build specs/<name>.md`.
