#!/usr/bin/env node
/**
 * The `playwright` MCP server of `.mcp.json`: Microsoft's Playwright MCP.
 *
 * Headless always (`--headless`), so no window opens on the desktop, and a clean browser profile
 * per session (`--isolated`), so nothing signed in carries between sessions. Screenshots and
 * snapshots go under the git-ignored `.playwright-mcp/<branch>/interactive/` (`screenshotDir`),
 * so a person finds a branch's screenshots in one place. The browser lives until an
 * agent calls `browser_close`, which every check ends with; the next browser call starts a fresh
 * one. Extra arguments are passed through (`--browser chrome`). Started through `lib/proc.mjs`, so
 * `pnpm` resolves on Windows as elsewhere.
 */
import { launchMcpServer, screenshotDir } from "../lib/mcp-connections.mjs";
import { runSync } from "../lib/proc.mjs";

const VERSION = "0.0.85";

const branch = String(runSync("git", ["rev-parse", "--abbrev-ref", "HEAD"], { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).stdout ?? "").trim();
const outputDir = screenshotDir({ branch });

launchMcpServer("playwright", "pnpm", ["dlx", `@playwright/mcp@${VERSION}`, "--headless", "--isolated", "--output-dir", outputDir, ...process.argv.slice(2)]);
