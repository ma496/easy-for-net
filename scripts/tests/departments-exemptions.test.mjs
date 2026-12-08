import { strict as assert } from "node:assert";
import { mkdtempSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { test } from "node:test";

/**
 * A universal reviewer excused from documentation-only diffs (`exceptWhenOnly`) — the rule
 * `pnpm owes` applies when `/spec-build`, `/feature` and `/ship` pick their reviewers. A
 * fixture of its own, set before the import, for the same reason departments.test.mjs gives.
 */
const fixture = join(mkdtempSync(join(tmpdir(), "departments-exemptions-")), "agentic.config.json");
writeFileSync(
  fixture,
  JSON.stringify({
    departments: [
      { agent: "ui-ux-reviewer", label: "Design", phase: "design", match: ["^public/"], why: "Designs first." },
      { agent: "data-engineer", label: "Data", phase: "build", match: ["^src/db/"], why: "The schema." },
      { agent: "backend-engineer", label: "Backend", phase: "build", match: ["^src/"], why: "The API." },
      { agent: "qa-engineer", label: "QA", phase: "review", order: 1, always: true, why: "The brief." },
      { agent: "ui-ux-reviewer", label: "UI", phase: "review", order: 1, match: ["^public/"], why: "By eye." },
      {
        agent: "code-reviewer",
        label: "Code review",
        phase: "review",
        order: 1,
        always: true,
        exceptWhenOnly: ["\\.md$"],
        why: "What a green gate cannot see.",
      },
    ],
    unownedPaths: ["^\\.agent-runs/", "^docs/builds/"],
  }),
);
process.env.AGENTIC_CONFIG = fixture;

const { requiredAgents } = await import("../lib/departments.mjs");
const { validateConfig, config } = await import("../lib/project-config.mjs");

test("a universal reviewer excused from markdown is not owed by a markdown-only diff", () => {
  const owed = requiredAgents(["docs/guide.md", ".claude/skills/x/SKILL.md", "docs/builds/01.md"]);
  assert.deepEqual(owed, ["qa-engineer"]);
});

test("the same reviewer is owed again as soon as one path is not markdown", () => {
  assert.ok(requiredAgents(["docs/guide.md", "src/api.ts"]).includes("code-reviewer"));
});

test("a diff owning nothing excuses no one", () => {
  assert.ok(requiredAgents(["docs/builds/01.md"]).includes("code-reviewer"));
});

test("the fixture is a valid config, and exceptWhenOnly on a non-universal department is refused", () => {
  assert.deepEqual(validateConfig(config), []);
  const bad = structuredClone(config);
  bad.departments[1].exceptWhenOnly = ["\\.md$"];
  assert.ok(validateConfig(bad).some((p) => p.includes("exceptWhenOnly")));
});
