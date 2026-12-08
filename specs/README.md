# specs — where work is described

A spec is one markdown file per feature, built interactively in a Claude Code session with
three commands:

| Step | Command | What it does | `Status:` after |
|------|---------|--------------|-----------------|
| 1 | `/spec <what you want built>` | Reads the code, asks what changes the work, writes `specs/<name>.md` | `draft` |
| 2 | `/spec-plan specs/<name>.md` | Splits it into ordered task files under `.tasks/doing/<name>/` | `planned` |
| 3 | `/spec-build specs/<name>.md` | Builds every open task in order (design, build, `pnpm verify`, review, commit) and moves each file to `.tasks/done/` | `building` → `done` |

Nothing runs on its own: saving a file here builds nothing. Review the spec after step 1 and
the task files after step 2. Editing either by hand is fine. `/spec-build` stops when a task
fails, a reviewer's finding needs a scope change, or a decision is missing. It then moves that
task to `.tasks/failed/` with the reason. Running it again resumes at the first open task.
Only top-level `specs/*.md` are specs. This README and `TEMPLATE.md` are not.

`TEMPLATE.md` is a worked example of a spec. Copy it, or run `/spec`.

## The shape of a spec

```markdown
<first line: what this delivers — a sentence for a change log>
Status: draft | planned | building | done

<a short paragraph: what and why>

## Scope
## Out of scope — do not touch
## Done when
## Open questions        (only while something is undecided)
```

The spec holds the design and its status, never the task list.

## Tasks

`/spec-plan` writes one file per task in a git-ignored `.tasks/` folder at the repository root.
The folder a file sits in is its state:

```text
.tasks/
  doing/<spec>/<NN>-<slug>.md    planned, not built yet
  done/<spec>/<NN>-<slug>.md     committed; the file ends with "Commit: <sha>"
  failed/<spec>/<NN>-<slug>.md   a build that stopped; the file ends with "## Failure"
```

A task file, using `TEMPLATE.md` as the example spec:

```markdown
# 01 Archive, restore and filter products

Spec: specs/TEMPLATE.md

## Scope
The entity column and migration, the permission (Allow.cs, provider, allow.ts), the two
endpoints, the list filter and their integration tests; the RTK Query endpoints and DTO
field, the row actions gated on `Allow.ProductsArchive`, the "Archived" filter, and
translation keys in every locale.

## Out of scope
Deleting products, and orders.

## Done when
The integration tests in the spec's Done when pass, and the screen is checked in the browser
as a tenant administrator and as a limited account, in light and dark, at a narrow width.
```

A task is a vertical slice: the API and the screen that uses it are one task. They are
split into separate tasks only when `/spec-plan`'s seams rule gives a reason, which the
task's Scope names.

`.tasks/` is local progress and is never committed. Each task is committed on its own with a
`Task: <spec>/<NN>` trailer, so `git log --grep "Task: <spec>/"` is the shared record of what
a spec produced. Before it builds anything, `/spec-build` treats every task with such a commit
as done. That is how another clone, or a teammate under `team`, resumes without your `.tasks/`.
A `failed/` task is retried on the next run once what stopped it is resolved.

## What makes a spec work

Whoever builds it can ask, but every ambiguity left in it is a guess or an interruption.
Three things matter more than length:

1. **The first line is the change-log sentence**, and each task's heading is its commit
   subject. Make them read well in a list of changes a year from now.
2. **Say what is out of scope.** "Do not touch the sign-in flow" prevents more wasted work
   than any amount of detail about what to build.
3. **Say how you will know it is done.** `pnpm verify` is assumed. Add the specific tests and
   the things you would check by hand.

Conventions are already in `CLAUDE.md`. Do not repeat them here.

## Order

Tasks are built one at a time, each committed before the next starts, so a task can see
everything built before it and nothing after. A task with `Depends-on:` waits until the tasks
it names are in `done/`. Two tasks that edit the same file are not independent: give one a
`Depends-on:` on the other.

## Done specs are history, not backlog

A spec marked `Status: done` is a record of what was asked for. If it describes behaviour the
code no longer has, believe the code, not the stale sentence, and do not re-implement it.

After a spec is built, its commits are local: review them (`git log --oneline @{u}..HEAD`) and
push when you are ready. Pushing is yours, and so is merging.
