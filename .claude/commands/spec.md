---
description: Draft a spec with the user — ask what matters, write it to specs/, never build it
argument-hint: "<what you want built> | <specs/name.md> <what to change>"
allowed-tools: Bash, PowerShell, Read, Write, Edit, Grep, Glob, AskUserQuestion
---

Draft a spec: **$ARGUMENTS**

Write **no implementation code**. Your only output is one file, `specs/<name>.md`, with
`Status: draft`. Nothing builds a spec on its own: it is split into tasks by `/spec-plan` and
built by `/spec-build`, both run by the user.

If the arguments name an existing `specs/*.md`, revise that spec as asked rather than
starting a new one. If its status is `building` or `done`, say that its tasks in
`.tasks/done/<spec>/` (and its `Task: <spec>/<NN>` commits) are already built and ask whether this is a change to them or new work.

## 1. Read before asking

Read `specs/README.md` and `specs/TEMPLATE.md`: the template is the shape, the README what
makes a spec work. Then find where the feature belongs (the slice, its entities, permissions
and screens, a similar feature to follow) so the spec names real places. Anything the code
answers is not a question for the user.

Check `specs/` for a spec that already covers this. If one does, say so and
ask whether this is a change to it or new work.

## 2. Ask only what changes the work

Resolve the ambiguities that matter now, in **one** `AskUserQuestion` call of at most four
questions, each giving concrete options and recommending one. Ask only when two answers would
lead to different work, for example:

- who may do it (which permission; whether an ordinary signed-up visitor may)
- whether it is public (indexed, anonymous) or behind sign-in
- what is out of scope
- what a person would check by hand to call it done

When the request is already clear, ask nothing and say so. Do not ask a second round unless an
answer opened something you could not have foreseen.

## 3. Write the spec

Write `specs/<name>.md`, named for what it is (`product-archiving.md`), in `TEMPLATE.md`'s
shape:

- **First line**: a sentence that still reads well in a change log a year from now.
- **Second line**: `Status: draft`.
- A short paragraph: what and why.
- `## Scope`: concrete, checkable bullets naming the real entities, endpoints, permissions
  and screens.
- `## Out of scope — do not touch`: the neighbouring areas this must leave alone.
- `## Done when`: `pnpm verify` passes, plus the tests and hand checks that prove it.
- `## Open questions`: only if something is still undecided, with the assumption the spec
  makes for each. Leave it out when there is nothing open.

One file per feature. Do not write tasks; `/spec-plan` writes them to `.tasks/`. Do not repeat
conventions `CLAUDE.md` already states. Do not commit it.

## 4. Hand it over, then stop

Report the spec's path, the assumptions you made, and the open questions. Then tell the user
the next steps: edit it themselves or run `/spec specs/<name>.md <what to change>`; when it
is right, resolve `## Open questions` and run `/spec-plan specs/<name>.md`.
