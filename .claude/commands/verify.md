---
description: Verify the current change — the static gate plus whatever live checks the diff demands
argument-hint: "[--scope working] [--autostart] [--full]"
allowed-tools: Bash, Read, Grep, Glob
---

Run `pnpm verify --autostart $ARGUMENTS` from the repo root (pnpm hands the flags
straight to the script; `--autostart` brings the app up when a live check needs it).

It reads the diff and decides what this change actually needs: the gate steps the diff's
paths can break (all of them when a path is watched by none, none for a documentation-only
diff), plus every check in `verify.checks` whose watched paths the diff touched. `agentic.config.json`
is where that mapping lives — read it if you want to know why a check did or did not run.

Useful flags: `--scope working`
judges only uncommitted changes instead of the whole branch, `--full` runs every gate step.

## Reading the result

**A required check that could not run is a failure, not a footnote.** If it reports that
nothing was serving, the change is *unverified* — do not describe it as passing. Either
start the app and re-run, or say plainly which check did not happen.

Report which checks ran and which were skipped; the script prints both. Then stop — this
command only verifies. Commit only when the command that called it (`/ship`, `/feature`,
`/spec-build`) says to; pushing to a protected branch and merging a pull request are the owner's alone.
