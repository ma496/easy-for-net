# .claude/memory — what earlier work learned

Everything else the agents read is *static*: `AGENTS.md` states the conventions, a skill
states a procedure, a spec states one feature. None of it changes because a change went badly.
This directory is the part that does.

```
.claude/memory/
├── README.md        this file
└── lessons/
    └── <slug>.md    one lesson, one topic
```

## The contract

**Written** by the session that hit the trap — it is the only party that knows what the trap
was — and committed with the change that found it. One file per lesson:

```markdown
---
scope: <keywords or paths it applies to, e.g. "restyle" or "src/frontend/web/proxy.ts">
learned: <YYYY-MM-DD>
---

# <the lesson as an instruction>

<what to do instead, and why — a few sentences>
```

**A lesson names no task**, in its frontmatter, title or body. It is read by future
*unrelated* changes, where the name of the task that taught it means nothing.

**Read** before a change in an unfamiliar area: the session-start banner counts the lessons,
and `/spec-build` reads the ones whose scope matches the spec. `scope: always` applies to
every change.

## Rules

- **The bar is a future *unrelated* change.** Record something only if a change with a
  different subject would trip on it too. "The build failed because I had a typo" is not a
  lesson.
- **Never duplicate an `AGENTS.md`.** Conventions belong in the guides. Memory is for what
  the guides do not say and somebody had to find out the hard way. When a lesson turns out to
  be a convention, move it into the guide and delete the lesson.
- **One title, one file.** Refine an existing lesson rather than adding a near-duplicate.
