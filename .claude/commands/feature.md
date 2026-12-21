---
description: Build a new feature end to end — plan, implement, verify, review, commit, then stop for approval
argument-hint: "<what you want built>"
allowed-tools: Bash, PowerShell, Read, Edit, Write, Grep, Glob, Agent, Skill
---

Build this feature: **$ARGUMENTS**

Work through the stages below in order. Do not skip a stage silently — if you skip one, say
why in your final report.

Under `project.workflow: "team"` (agentic.config.json) nothing commits on the base branch: if
it is checked out, `git switch -c feat/<slug>` before writing anything. Under `"solo"` build
on the branch that is checked out.

## 1. Scope

Restate the feature in one or two sentences, including what is explicitly *out* of scope. If
two readings of the request would lead to materially different work, ask now — before
writing code. Otherwise state your assumption and continue.

## 2. Locate

Find where this belongs before writing anything. Report the files you expect to touch and
which layer each belongs to. The pattern you need usually already exists — reuse beats
invention.

## 3. Design, if a person will look at it

If this feature has a screen, delegate to `ui-ux-reviewer` **first** and build from the
brief it returns. A design decided after the build is a rebuild.

## 4. Implement

Delegate to the specialist that owns each area — the `departments` map in
`agentic.config.json` says which. Use several in parallel only when the pieces are genuinely
independent; a schema change and the queries reading it are not.

Honour the rules in `AGENTS.md` and `project.conventions`.

## 5. Verify

```bash
pnpm verify --autostart
```

If the change alters behaviour a person would notice, exercise it for real and quote the
actual output. A passing typecheck alone does not prove behaviour.

## 6. Review

`pnpm owes` lists the reviewers the diff owes, by the `departments` map in `agentic.config.json`.
Delegate to every reviewer of a tier at once, in parallel. Fix CHANGES NEEDED, and send the fix back to
the reviewer that asked for it, before committing.

When it owes `ui-ux-reviewer` (something on screen changed), run `pnpm stack up` just before
that tier. Send `ui-ux-reviewer` first, on its own, with the addresses it prints, the screenshot
folder and the local sign-in: the browser is shared, so only one agent drives it at a time.
Send the rest of the tier once it has reported, and run `pnpm stack down` as soon as they have.
Screenshots land in `.playwright-mcp/<branch>/manual/`.

## 7. Commit, then stop

Commit through the `commit` skill — staging only the paths this feature touched, never
`git add -A`, as the configured git user with no co-author or attribution trailer.

Then **stop**. Pushing is the owner's: the guard refuses an agent's push to a protected
branch, so give them the command (`! git push`). Never merge a pull request.

## Final report

State: what you built, which gates passed and which were skipped, what you verified by hand,
what you did **not** verify, and the commit.
