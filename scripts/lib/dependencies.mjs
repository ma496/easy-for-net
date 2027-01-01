/**
 * The services the app needs running before it can start, and whether they are.
 *
 * Whatever starts an API (`local-api up`, `pnpm stack up`) asks first, so it fails at once, naming
 * the database or the cache that is down, rather than after a slow build with an unrelated error.
 *
 * The list is what `agentic.config.json` already declares: the verify service's `dependsOn`,
 * merged by name. Nothing new to configure.
 */
import { runCommandSync, sleepSync } from "./proc.mjs";

/**
 * Every dependency the config names, once each. Names compare case-insensitively
 * ("Postgres" and "postgres" are one); the first entry to name one wins, and a later
 * one only lends it a start command it lacked.
 */
export function taskDependencies(cfg) {
  const byName = new Map();
  for (const dep of cfg?.verify?.service?.dependsOn ?? []) {
    if (!dep?.name || !dep?.healthyWhen) continue;
    const key = String(dep.name).toLowerCase();
    const known = byName.get(key);
    if (!known) byName.set(key, { ...dep });
    else if (!known.start && dep.start) byName.set(key, { ...known, start: dep.start, waitSeconds: dep.waitSeconds });
  }
  return [...byName.values()];
}

/**
 * Whether a probe says the dependency is up: it exited 0. A `--filter` listing (docker ps and
 * friends) exits 0 whether or not anything matched, so there the output is the answer.
 */
export function probeHealthy(command, { cwd, env } = {}) {
  const out = runCommandSync(command, { cwd, env, encoding: "utf8", stdio: "pipe" });
  if (out.status !== 0) return false;
  return command.includes("--filter") ? String(out.stdout ?? "").trim() !== "" : true;
}

/** That these dependencies, which `ensureDependencies` reported down, are, and what to do about it. */
export function notAnsweringReason(down) {
  const fixes = down.map((d) => d.whenMissing).filter(Boolean).join("; ");
  return `${down.map((d) => d.name).join(" and ")} ${down.length === 1 ? "is" : "are"} not answering: ${fixes || "start what is down first"}.`;
}

/**
 * Bring up what is down and can be started; report what is still down. The commands run with `env`,
 * whose EFN_APP chooses the app whose settings the probes read.
 *
 * @returns {Array<{ name: string, whenMissing?: string }>} the dependencies still down
 */
export function ensureDependencies(deps, { cwd, env, log = () => {} } = {}) {
  const down = [];
  for (const dep of deps) {
    if (probeHealthy(dep.healthyWhen, { cwd, env })) continue;
    if (dep.start) {
      log(`${dep.name} is down — starting it.`);
      runCommandSync(dep.start, { cwd, env, stdio: "ignore" });
      let up = false;
      for (let i = 0; i < Number(dep.waitSeconds ?? 60) / 2 && !up; i++) {
        up = probeHealthy(dep.healthyWhen, { cwd, env });
        if (!up) sleepSync(2000);
      }
      if (up) continue;
    }
    down.push(dep);
  }
  return down;
}
