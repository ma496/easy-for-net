/**
 * The pure half of `pnpm audit:deps`: what `pnpm audit` and `dotnet list package --vulnerable`
 * printed, as one list of findings, and whether those findings fail the audit.
 *
 * Both parsers throw on output they do not recognise. An audit that could not run must fail: read
 * as "nothing found", an unreachable registry would look like a clean bill of health.
 */

/** The severities that fail the audit; anything else is printed only. */
const FAILING = new Set(["high", "critical"]);

/** `YYYY-MM-DD`, naming a day that exists. */
export function isDate(value) {
  if (typeof value !== "string" || !/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const date = new Date(`${value}T00:00:00Z`);
  return !Number.isNaN(date.getTime()) && date.toISOString().startsWith(value);
}

function parseJson(stdout, command) {
  let data;
  try {
    data = JSON.parse(stdout);
  } catch {
    const said = String(stdout ?? "").trim().split("\n").slice(0, 3).join(" ");
    throw new Error(`${command} did not print JSON${said ? `: ${said}` : " (no output)"}`);
  }
  if (data === null || typeof data !== "object") throw new Error(`${command} printed unexpected JSON`);
  return data;
}

/**
 * What `pnpm audit` is run with. The flags undo an `audit-level` or `production` setting in an
 * .npmrc or the environment, which would leave advisories or dev dependencies out unsaid.
 */
export const PNPM_AUDIT_ARGS = Object.freeze(["audit", "--json", "--audit-level", "low", "--config.production=false"]);

/**
 * The findings in `pnpm audit --json`. Its exit code is 1 for any severity, so it is not used. An
 * advisory pnpm's own `auditConfig` ignores is missing from the list but still counted in the
 * metadata: that is an error, because `audit.accepted` is the one place an advisory is excused.
 */
export function parsePnpmAudit(stdout) {
  const data = parseJson(stdout, "pnpm audit");
  if (data.error) throw new Error(`pnpm audit failed: ${data.error.message ?? data.error.code ?? "unknown error"}`);
  if (!data.advisories || typeof data.advisories !== "object" || !data.metadata?.vulnerabilities) {
    throw new Error("pnpm audit printed no advisories or metadata");
  }
  for (const severity of FAILING) {
    // The metadata counts one per vulnerable version, which is one per entry of `findings`.
    const listed = Object.values(data.advisories)
      .filter((a) => a.severity === severity)
      .reduce((sum, a) => sum + (a.findings?.length ?? 0), 0);
    const counted = data.metadata.vulnerabilities[severity] ?? 0;
    if (counted > listed) {
      throw new Error(`pnpm audit counted ${counted} ${severity} but listed ${listed}: its configuration (auditConfig) hides some; accept an advisory in audit.accepted of agentic.config.json instead`);
    }
  }
  return Object.values(data.advisories).map((a) => ({
    id: a.github_advisory_id ?? String(a.id),
    package: a.module_name,
    version: a.findings?.[0]?.version ?? "?",
    severity: String(a.severity).toLowerCase(),
    detail: [a.findings?.[0]?.paths?.[0], a.patched_versions && `fixed in ${a.patched_versions}`].filter(Boolean).join(", "),
  }));
}

/**
 * The findings in `dotnet list package --vulnerable --include-transitive --format json`. It exits 0
 * with findings, and names a project with none by its path alone. A warning is an error here too:
 * the one it prints says an audit source gave no vulnerability data, so nothing was audited.
 */
export function parseDotnetVulnerable(stdout) {
  const data = parseJson(stdout, "dotnet list package");
  const problems = Array.isArray(data.problems) ? data.problems : [];
  if (problems.length > 0) throw new Error(`dotnet list package reported: ${problems.map((p) => p?.text).join(" ")}`);
  if (!Array.isArray(data.projects) || data.projects.length === 0) throw new Error("dotnet list package named no project");
  const findings = [];
  for (const project of data.projects) {
    for (const framework of project.frameworks ?? []) {
      for (const [kind, packages] of [["direct", framework.topLevelPackages], ["transitive", framework.transitivePackages]]) {
        for (const pkg of packages ?? []) {
          for (const v of pkg.vulnerabilities ?? []) {
            findings.push({
              id: String(v.advisoryurl ?? "").split("/").pop() || "unknown",
              package: pkg.id,
              version: pkg.resolvedVersion ?? "?",
              severity: String(v.severity).toLowerCase(),
              detail: kind,
            });
          }
        }
      }
    }
  }
  return findings;
}

/**
 * Sorts findings into the ones that fail the audit, the ones an accepted advisory excuses and the
 * ones printed only. `accepted` is `audit.accepted` of agentic.config.json; an entry holds through
 * its `expires` day (UTC) and excuses nothing after it.
 */
export function judge(findings, accepted = [], today = new Date().toISOString().slice(0, 10)) {
  const verdict = { failing: [], accepted: [], minor: [], unused: accepted.filter((a) => !findings.some((f) => f.id === a.id)) };
  for (const finding of findings) {
    const entry = accepted.find((a) => a.id === finding.id);
    if (entry && entry.expires >= today) verdict.accepted.push({ ...finding, reason: entry.reason, expires: entry.expires });
    // A severity neither tool documents is treated as failing rather than waved through.
    else if (FAILING.has(finding.severity) || !["info", "low", "moderate"].includes(finding.severity)) {
      verdict.failing.push(entry ? { ...finding, expired: entry.expires } : finding);
    } else verdict.minor.push(finding);
  }
  return verdict;
}
