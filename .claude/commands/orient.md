---
description: Orient at the start of a session — tree, open specs, in-flight work, and what to do next
allowed-tools: Bash, Read, Grep, Glob
---

Work out the current state of this project and report it, then propose the next step.

1. **Working tree.** `git status --porcelain` and `git log --oneline -5`. Work happens on
   the project's working branch, so being on it is normal. Flag a dirty tree explicitly:
   `/spec-build` will not start on uncommitted changes that are not its own.
2. **In-flight work.** If files are modified, read the diff and describe in one or two
   sentences what the change in progress appears to be, and whether it looks finished.
3. **Divergence.** How many commits is the working branch ahead of `origin`? Those are
   verified and waiting for the owner to push.
4. **Specs.** For each top-level `specs/*.md` whose `Status:` is not `done`, name its
   status and how many of its task files sit in `.tasks/doing/<spec>/`, `done/<spec>/` and
   `failed/<spec>/` (`<spec>` is the file name without `.md`). A `draft` wants `/spec-plan`.
   A `planned` or `building` spec wants `/spec-build`. When a task is in `failed/`, name it and
   the one-line reason from its `## Failure` first, since that has to be resolved before a rerun.

Then give a short recommendation: the single most useful next action.

Keep the whole report under twenty lines. This is orientation, not an audit.
