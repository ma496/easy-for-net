/**
 * What a line of `dotnet watch` output (or of the API it runs) says happened.
 *
 * `serve-api.mjs --watch` reads the output of the `dotnet watch` it started for two reasons:
 *
 * - **A restart hot reload cannot ask for.** An edit to code that runs only while the host
 *   starts — a feature's `AddServices`, an endpoint's `Configure`, a validator, an EF
 *   configuration — is one hot reload can apply, and does ("Hot reload succeeded"), yet it
 *   changes nothing until the API starts again. The API's own hot-reload handler
 *   (`StartupCodeReloadHandler`) recognises those types and prints `EFN_HOT_RELOAD_RESTART:`;
 *   the launcher then restarts `dotnet watch` itself. A rude edit needs nothing from here:
 *   `--non-interactive` makes `dotnet watch` restart on one by itself.
 * - **Keeping the API's record current.** `.agent-runs/api-<port>.json` names the source the
 *   running API serves (lib/api-freshness.mjs). After `dotnet watch` has applied an edit or
 *   rebuilt and restarted, the API serves the source as it was when that began, so the
 *   fingerprint taken then becomes the record's. Should a future SDK word its lines
 *   differently, nothing here matches and the record simply stays at its start — read as
 *   stale, which errs safe.
 */

/** The line the API prints when a hot-applied edit needs a restart to take effect. */
export const RESTART_SENTINEL = "EFN_HOT_RELOAD_RESTART:";

const ANSI = /\u001b\[[0-9;]*[A-Za-z]/g;

/**
 * @param {string} line  one line of output, without its line ending
 * @returns {"restart-required" | "build-started" | "build-succeeded" | "files-changed" | "hot-reload-succeeded" | null}
 */
export function watchLineEvent(line) {
  const text = String(line ?? "").replace(ANSI, "").trim();
  if (!text) return null;
  // Only at the start of a line, where the API's handler writes it: a log line that merely quotes
  // the sentinel (a request path, a user name) must not restart the API.
  if (text.startsWith(RESTART_SENTINEL)) return "restart-required";
  // Everything else is dotnet watch's own voice: `dotnet watch : …`, or with emojis `dotnet watch 🔥 …`.
  if (!/^dotnet watch\b/i.test(text)) return null;
  if (/\bBuild succeeded\b/i.test(text)) return "build-succeeded";
  if (/\bBuilding\b/i.test(text)) return "build-started";
  if (/\bFiles? updated\b|\bFiles? changed\b/i.test(text)) return "files-changed";
  // A save that changes no code (a comment, whitespace) leaves the running API as current as an applied one.
  // .NET 10 says "Hot reload succeeded" (or "No C# changes to apply"); .NET 11 says
  // "C# and Razor changes applied in <n>ms" (or "No managed code changes to apply").
  if (/\bHot reload (?:of changes )?succeeded\b|\bNo (?:C#|managed code) changes to apply\b|\bC# (?:and Razor )?changes applied\b/i.test(text)) return "hot-reload-succeeded";
  return null;
}

/** The reason the API gave with its restart sentinel, for the launcher's own log line. */
export function restartReason(line) {
  const text = String(line ?? "").replace(ANSI, "");
  const line_ = text.trimStart();
  return line_.startsWith(RESTART_SENTINEL) ? line_.slice(RESTART_SENTINEL.length).trim() : "";
}
