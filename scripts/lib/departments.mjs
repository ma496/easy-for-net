/**
 * Which departments a change belongs to, and therefore which agents must have worked on it.
 *
 * A real team does not put every specialist on every ticket, and neither does this. An
 * agent is required for the work it *owns* — schema work needs the data engineer, a change
 * under the front-end's paths needs the front-end engineer and the designer — and is not
 * invoked for work it has nothing to say about. Requiring all of them on a one-line typo
 * fix would make the rule so expensive that the first person it annoyed would delete it,
 * which leaves the system worse off than a rule that is merely strict.
 *
 * Two departments are universal, because there is no change they have nothing to say about:
 * the reviewer, and the acceptance check that asks whether the brief was actually satisfied.
 *
 * The required set is derived from the paths in the finished diff rather than from the
 * brief's prose. A brief describes intent; the diff is what happened. A task that swore it
 * would not touch the schema and did must still answer to the data engineer.
 *
 * The *map* — which agent owns which paths — is project-specific and lives in
 * `agentic.config.json`. Everything below is the logic that reads it, and is the same in
 * every repository.
 *
 * Pure functions over path strings: no git, no filesystem, no network.
 */
import { compileRules, config } from "./project-config.mjs";

/**
 * Every department, the paths it owns, and why it is the one that must look.
 *
 * Order matters only for display. `always: true` marks the universal set — the reviewer and
 * the acceptance check, the two that have something to say about any change at all.
 * Everyone else is owed by the work they own.
 */
export const DEPARTMENTS = (config.departments ?? []).map((d) => ({
  ...d,
  match: compileRules(d.match, `department match for ${d.agent}`),
  exceptWhenOnly: compileRules(d.exceptWhenOnly, `department exceptWhenOnly for ${d.agent}`),
}));

/** Paths that belong to no department: generated records. */
const UNOWNED = compileRules(config.unownedPaths, "unownedPaths entry");

/**
 * Whether a universal department sits this change out: `exceptWhenOnly` names the paths it
 * has nothing to add to, and every owned path in the diff is one of them. A change that owns
 * no path at all is not excused — there is nothing to be excused *from*.
 */
function excused(dept, owned) {
  return dept.exceptWhenOnly.length > 0 && owned.length > 0 && owned.every((p) => dept.exceptWhenOnly.some((re) => re.test(p)));
}

export function requiredAgents(paths) {
  const owned = (paths ?? []).filter((p) => p && !UNOWNED.some((re) => re.test(p)));
  const required = [];

  for (const dept of DEPARTMENTS) {
    if (dept.always) {
      if (!excused(dept, owned)) required.push(dept.agent);
      continue;
    }
    if (owned.some((p) => dept.match.some((re) => re.test(p)))) required.push(dept.agent);
  }
  return [...new Set(required)];
}

/** The departments a change belongs to, with their reasons — for explaining a refusal. */
export function departmentsFor(paths) {
  const agents = new Set(requiredAgents(paths));
  return DEPARTMENTS.filter((d) => agents.has(d.agent));
}

/**
 * The order the required agents must run in.
 *
 * Not an arbitrary preference. Everything that *writes* finishes before anything that
 * *judges*, because a reviewer reading a half-finished diff reports findings the next edit
 * would have removed anyway. Then the reviewers run cheapest-question-first:
 *
 *   1  qa-engineer        did it do what the brief asked? if not, nothing else matters
 *   2  security-reviewer  is it dangerous? that blocks regardless of anything else
 *   3  designer           does it look right? blocking for a page, silent elsewhere
 *   4  code-reviewer      the holistic sign-off, last so it can see what the others said
 */
export function expectedSequence(paths) {
  const required = new Set(requiredAgents(paths));
  const design = DEPARTMENTS.filter((d) => required.has(d.agent) && d.phase === "design");
  const build = DEPARTMENTS.filter((d) => required.has(d.agent) && d.phase === "build");
  const review = DEPARTMENTS.filter((d) => required.has(d.agent) && d.phase === "review")
    .sort((a, b) => a.order - b.order);
  return [...design, ...build, ...review].map((d) => ({
    agent: d.agent,
    label: d.label,
    phase: d.phase,
    tier: d.order ?? 0,
  }));
}

/**
 * Which written procedures a change owes, and why.
 *
 * A skill is not an agent — it is a procedure the session reads instead of reasoning from
 * scratch. Leaving that to judgement means the one run that most needs a procedure — the
 * one about to blame a prompt for what is really a cache hit — is exactly the run that will
 * not think to load it.
 *
 * Required only where the trigger is unambiguous. A skill demanded when it does not apply
 * is noise, and noise is how a rule gets deleted by the first person it annoys — the same
 * argument that keeps the department set narrow.
 *
 * A skill entry keys off the diff (`match`), in `agentic.config.json`.
 */
export const SKILLS = (config.skills ?? []).map((s) => ({
  ...s,
  match: s.match ? compileRules(s.match, `skill match for ${s.skill}`) : null,
}));

/** The skills this change owes, given its paths. */
export function requiredSkills(paths) {
  const owned = (paths ?? []).filter((p) => p && !UNOWNED.some((re) => re.test(p)));
  return SKILLS.filter((s) => s.match && owned.some((p) => s.match.some((re) => re.test(p)))).map((s) => s.skill);
}

