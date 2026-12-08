---
description: Build every open task of a planned spec in order — design, build, verify, review and commit each one
argument-hint: "<specs/name.md> [NN — build only this task]"
allowed-tools: Bash, PowerShell, Read, Edit, Write, Grep, Glob, Agent, Skill, AskUserQuestion
---

Build this spec: **$ARGUMENTS**

The plan is the task files `/spec-plan` wrote under `.tasks/` (git-ignored, local progress;
`<spec>` is the spec's file name without `.md`):

- `.tasks/doing/<spec>/<NN>-<slug>.md`: planned, not yet built.
- `.tasks/done/<spec>/`: committed. Each file ends with its `Commit:` line.
- `.tasks/failed/<spec>/`: a build that stopped. Each file ends with its `## Failure`.

The shared, durable record is the commit trailer `Task: <spec>/<NN>`. Build each open task
(in `doing/` or `failed/`) in order, commit it, move its file to `done/`, and go straight on to
the next. Stop only for the reasons under **When to stop**.

## 0. Before the first task

- Read the whole spec and `specs/README.md`. If `.tasks/` holds no task file for it in any of
  the three folders, stop and tell the user to run `/spec-plan` first. If its `Status:` is
  `draft`, it has not been planned: same.
- Reconcile with git: `git log --grep "Task: <spec>/"` lists the tasks already committed (here
  or by someone else). Move any of their files still in `doing/` or `failed/` to `done/` with
  its `Commit:` line, so a task is never built twice.
- `git status --porcelain` must be clean apart from this spec file. The one exception is a
  resume: uncommitted changes confined to what the first open task would touch are that
  task's earlier, stopped attempt. Read them, then verify and carry on from where it stopped.
  Anything else uncommitted: stop and ask, since the commits must not carry someone else's
  half-done change.
- Under `project.workflow: "team"` (`agentic.config.json`) nothing is built on the base
  branch: if it is checked out, `git switch -c feat/<spec>` first. Under `"solo"` build on
  the branch that is checked out.
- Set `Status: building`. Read the lessons in `.claude/memory/lessons/` whose scope matches
  this work.
- Pick the order: open tasks (`doing/` and `failed/` together) by number, skipping any whose
  `Depends-on:` names a task not yet in `done/` and coming back to them. With an `NN`
  argument, build only that task. If its `Depends-on:` names a task not in `done/`, say so and
  stop rather than building it out of order.
- A task taken from `failed/` is a retry. Read its `## Failure` first: if what stopped it is
  still unresolved (an undecided question, a scope change), stop again and say so. Otherwise
  move the file back to `doing/`, keeping the `## Failure` section as context.

## 1. For each task

Read its task file, restate the task in one sentence, then follow `/feature`'s stages for it:

1. **Locate.** Find where it belongs and the existing pattern to follow. Load the skills the
   work needs (`.claude/skills/`, the `skills` map in `agentic.config.json`).
2. **Design first** when it adds or changes a screen: delegate to `ui-ux-reviewer` and build
   from the brief it returns.
3. **Build** through the engineers that own each area (the `departments` map:
   `data-engineer`, `backend-engineer`, `frontend-engineer`). Give each one the task file's
   text, the spec's Out of scope, and the design brief. Run them in parallel only when their
   pieces are genuinely independent. In a task that spans both, the data and backend
   engineers finish first, and the frontend engineer builds against the endpoints and DTOs
   they produced.
4. **Verify**: `pnpm verify --autostart --scope working`. Fix what fails and run it again.
5. **Review**: `pnpm owes` names the reviewers this diff owes, each given the task text and
   its Done when. When a screen changed, run `pnpm stack up` first and give the reviewers the
   URLs it prints. The session has one browser, so `ui-ux-reviewer` goes first and alone: it
   opens the changed page, screenshots it and closes the browser, or says
   `BROWSER: NOT NEEDED — <reason>` in its own words. Then dispatch every other reviewer in
   **one** message. Run `pnpm stack down` once the reviews have reported. Fix every CHANGES
   NEEDED, send the fix back to the reviewer who asked, and verify again. After a backend fix,
   run `pnpm stack up` again before a reviewer looks again, since it replaces a stale API.
6. **Commit.** Commit through the `commit` skill. Stage only this task's paths (plus the spec
   when its `Status:` line changed, which is on the first task and the last). The subject is
   the task's heading without its number. End the message with a `Task: <spec>/<NN>` trailer.
   No co-author, never `git add -A`. The task file is not staged, because `.tasks/` is ignored.
7. **Record it.** Once the commit exists, move the task file from `doing/<spec>/` to
   `done/<spec>/` and append `Commit: <short sha>`.
8. Say in one line which task landed, with its commit, and start the next.

If a task teaches something that a future, unrelated change would trip on too, and the guides
do not say it, write it as a lesson in `.claude/memory/lessons/<slug>.md` (frontmatter
`scope:` and `learned:`, then a title and the lesson) and commit it with that task.

## When to stop

Stop when any of these happens:

- verify still fails after a real attempt to fix it, or a check needed cannot run;
- a reviewer's CHANGES NEEDED cannot be resolved without changing the spec's scope;
- the task turns out to need a decision the spec does not make (ask with `AskUserQuestion`,
  and carry on once it is answered);
- a dependency is not in `done/` and nothing else can be built (the waiting task stays in
  `doing/`, since it did not fail).

When you stop, move the task file to `.tasks/failed/<spec>/` and append a `## Failure`
section. It records:

- the date;
- the stage it stopped in;
- why it stopped;
- what would unblock it: the failing check's output, the reviewer's finding or the open question.

Then report where you stopped and why.

Never weaken a test, a guard or a check to make a task pass. Running `/spec-build` again
resumes at the first open task, `failed/` ones included.

## After the last task

When `doing/<spec>/` and `failed/<spec>/` are both empty, set `Status: done` and commit that
with the last task. Then **stop**. Pushing is the owner's job: the guard refuses an agent's
push to a protected branch, so give them `! git push`. `pnpm pr` prints the pull-request URL.
Never merge.

## Final report

Give:

- a table of the tasks, each with its commit, or its `failed/` file and why it was not built;
- which gates passed and which were skipped;
- what you verified by hand and what you did **not** verify.
