import { strict as assert } from "node:assert";
import { test } from "node:test";
import { judge, parseDotnetVulnerable, parsePnpmAudit, PNPM_AUDIT_ARGS } from "../lib/audit.mjs";
import { config, validateConfig } from "../lib/project-config.mjs";

// Recorded from pnpm 10.33 and the .NET 11 SDK, trimmed to the fields the parsers read.
const PNPM = {
  advisories: {
    1244623: { id: 1244623, severity: "moderate", module_name: "minimatch", github_advisory_id: "GHSA-g3hv-75wg-m249", patched_versions: ">=11.0.1", findings: [{ version: "10.2.6", paths: [".>eslint-config-next>minimatch"] }] },
    1250823: { id: 1250823, severity: "critical", module_name: "cross-spawn", github_advisory_id: "GHSA-ghv9-86vm-4v8m", patched_versions: ">=7.1.0", findings: [{ version: "7.0.6", paths: [".>eslint>cross-spawn"] }] },
    1251031: { id: 1251031, severity: "high", module_name: "ws", github_advisory_id: "GHSA-37g9-w4hg-h9qr", patched_versions: ">=7.5.14", findings: [{ version: "7.5.13", paths: [".>@microsoft/signalr>ws"] }] },
  },
  metadata: { vulnerabilities: { info: 0, low: 0, moderate: 1, high: 1, critical: 1 } },
};
const PNPM_CLEAN = { advisories: {}, metadata: { vulnerabilities: { info: 0, low: 0, moderate: 0, high: 0, critical: 0 } } };
const PNPM_OFFLINE = { error: { code: "ECONNREFUSED", message: "request to http://127.0.0.1:9/-/npm/v1/security/audits/quick failed" } };

const DOTNET = {
  version: 1,
  parameters: "--vulnerable --include-transitive",
  projects: [{
    path: "/repo/src/backend/Source/Backend.csproj",
    frameworks: [{
      framework: "net11.0",
      transitivePackages: [{ id: "YamlDotNet", resolvedVersion: "16.3.0", vulnerabilities: [{ severity: "High", advisoryurl: "https://github.com/advisories/GHSA-r5w3-c3gf-w53h" }] }],
    }],
  }],
};
const DOTNET_CLEAN = { version: 1, projects: [{ path: "/repo/src/backend/Source/Backend.csproj" }] };
const DOTNET_UNRESTORED = { version: 1, problems: [{ text: "Restore failed. Run `dotnet restore` for more details on the issue.", level: "error" }] };
const DOTNET_NO_DATA = { ...DOTNET_CLEAN, problems: [{ text: "Audit source 'l' did not provide any vulnerability data.", level: "warning" }] };
const DOTNET_OFFLINE = "error: Unable to load the service index for source https://127.0.0.1:9/v3/index.json.\nerror:   Connection refused (127.0.0.1:9)\n";

const pnpm = (data) => parsePnpmAudit(JSON.stringify(data));
const dotnet = (data) => parseDotnetVulnerable(JSON.stringify(data));
const ids = (findings) => findings.map((f) => f.id);
const accept = (expires) => [{ id: "GHSA-r5w3-c3gf-w53h", reason: "no fixed version", expires }];

test("high and critical npm advisories fail, a moderate one is only printed", () => {
  const verdict = judge(pnpm(PNPM));
  assert.deepEqual(ids(verdict.failing).sort(), ["GHSA-37g9-w4hg-h9qr", "GHSA-ghv9-86vm-4v8m"]);
  assert.deepEqual(ids(verdict.minor), ["GHSA-g3hv-75wg-m249"]);
});

test("a vulnerable NuGet package fails, direct or transitive", () => {
  assert.deepEqual(ids(judge(dotnet(DOTNET)).failing), ["GHSA-r5w3-c3gf-w53h"]);
  const direct = structuredClone(DOTNET);
  const framework = direct.projects[0].frameworks[0];
  framework.topLevelPackages = framework.transitivePackages;
  delete framework.transitivePackages;
  assert.deepEqual(ids(judge(dotnet(direct)).failing), ["GHSA-r5w3-c3gf-w53h"]);
});

test("a clean audit finds nothing", () => {
  assert.deepEqual(pnpm(PNPM_CLEAN), []);
  assert.deepEqual(dotnet(DOTNET_CLEAN), []);
});

test("an accepted advisory passes through its expiry day and fails after it", () => {
  const findings = dotnet(DOTNET);
  for (const today of ["2027-01-30", "2027-01-31"]) {
    const verdict = judge(findings, accept("2027-01-31"), today);
    assert.deepEqual([ids(verdict.accepted), verdict.failing], [["GHSA-r5w3-c3gf-w53h"], []], today);
  }
  const late = judge(findings, accept("2027-01-31"), "2027-02-01");
  assert.deepEqual([ids(late.failing), late.failing[0].expired, late.accepted], [["GHSA-r5w3-c3gf-w53h"], "2027-01-31", []]);
});

test("accepting one advisory excuses no other, and an entry nothing reports is named", () => {
  const verdict = judge(pnpm(PNPM), accept("2099-01-01"), "2027-01-01");
  assert.equal(verdict.failing.length, 2);
  assert.deepEqual(ids(verdict.unused), ["GHSA-r5w3-c3gf-w53h"]);
});

test("a severity neither tool documents fails", () => {
  assert.equal(judge([{ id: "x", severity: "undefined" }]).failing.length, 1);
});

test("an audit that did not run is an error, never a pass", () => {
  assert.throws(() => pnpm(PNPM_OFFLINE), /pnpm audit failed: request to/);
  assert.throws(() => dotnet(DOTNET_UNRESTORED), /Restore failed/);
  assert.throws(() => parseDotnetVulnerable(DOTNET_OFFLINE), /did not print JSON: error: Unable to load/);
  for (const nothing of ["", "null", "[]", "{}", "{"]) {
    assert.throws(() => parsePnpmAudit(nothing), Error, `pnpm: ${nothing}`);
    assert.throws(() => parseDotnetVulnerable(nothing), Error, `dotnet: ${nothing}`);
  }
});

test("an advisory pnpm's own configuration hides is an error", () => {
  const ignored = structuredClone(PNPM); // what auditConfig.ignoreGhsas prints: gone from the list, still counted
  delete ignored.advisories[1251031];
  assert.throws(() => pnpm(ignored), /counted 1 high but listed 0/);
  assert.ok(PNPM_AUDIT_ARGS.join(" ").includes("--audit-level low"));
  assert.ok(PNPM_AUDIT_ARGS.includes("--config.production=false"));
});

test("one advisory on two installed versions is two in pnpm's count, and hides nothing", () => {
  const two = structuredClone(PNPM_CLEAN);
  two.advisories[1251031] = { ...PNPM.advisories[1251031], findings: [{ version: "7.5.12", paths: [".>a>ws"] }, { version: "7.5.13", paths: [".>b>ws"] }] };
  two.metadata.vulnerabilities.high = 2;
  assert.deepEqual(ids(judge(pnpm(two)).failing), ["GHSA-37g9-w4hg-h9qr"]);
  const accepted = [{ id: "GHSA-37g9-w4hg-h9qr", reason: "x", expires: "2099-01-01" }];
  assert.deepEqual(judge(pnpm(two), accepted, "2027-01-01").failing, []);
});

test("a NuGet audit source with no vulnerability data is an error, not a clean project", () => {
  assert.throws(() => dotnet(DOTNET_NO_DATA), /did not provide any vulnerability data/);
});

test("audit.accepted entries need an advisory id, a reason and a real date", () => {
  const problems = (accepted) => validateConfig({ ...structuredClone(config), audit: { accepted } }).join("\n");
  const [good] = accept("2027-01-31");
  assert.equal(problems([]), "");
  assert.equal(problems([good]), "");
  assert.match(problems([{ ...good, id: "CVE-2026-1" }]), /audit\.accepted\[0\]\.id/);
  assert.match(problems([{ ...good, reason: " " }]), /reason is required/);
  for (const expires of [undefined, "soon", "2027-02-30", "31/01/2027"]) assert.match(problems([{ ...good, expires }]), /expires must be a date/);
  assert.match(problems([good, good]), /listed twice/);
  assert.match(problems(null), /audit\.accepted must be an array/);
  assert.match(validateConfig({ ...structuredClone(config), audit: null }).join("\n"), /audit\.accepted must be an array/);
});
