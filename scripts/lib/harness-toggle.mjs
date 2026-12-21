/**
 * What `pnpm agents:enable` and `pnpm agents:disable` do to `agentic.config.json`: add or remove
 * harnesses in `harnesses.enabled`, editing only that array's text so every other byte of the
 * hand-formatted file stays as it was. Pure, so it is tested with no file on disk
 * (scripts/tests/harness-toggle.test.mjs); `scripts/agents-enable.mjs` reads, writes and syncs.
 */
import { HARNESSES } from "./project-config.mjs";

/**
 * The harnesses asked for, checked: Claude Code is always on, and an unknown name is refused.
 *
 * @param {string[]} names
 * @returns {{ names: string[] } | { error: string }}
 */
export function checkHarnessNames(names) {
  if (names.length === 0) return { error: `Name a harness: ${HARNESSES.join(" or ")}.` };
  for (const name of names) {
    if (name === "claude") return { error: "Claude Code is always on: .claude/ is the source every other harness is copied from." };
    if (!HARNESSES.includes(name)) return { error: `Unknown harness ${JSON.stringify(name)}. Known: ${HARNESSES.join(", ")}.` };
  }
  return { names: [...new Set(names)] };
}

/**
 * The end of the JSON value that starts at `start` (an object or an array): the index just past
 * its closing bracket. Strings are skipped, so a brace inside one (a regex pattern) is not counted.
 */
function valueEnd(text, start) {
  let depth = 0;
  for (let i = start; i < text.length; i++) {
    const c = text[i];
    if (c === '"') {
      for (i++; i < text.length && text[i] !== '"'; i++) if (text[i] === "\\") i++;
    } else if (c === "{" || c === "[") depth++;
    else if (c === "}" || c === "]") {
      depth--;
      if (depth === 0) return i + 1;
    }
  }
  return -1;
}

/**
 * Where `"key": <value>` starts among the direct members of the object spanning `[open, close)`:
 * the index of the key's opening quote and of its value, or null.
 */
function memberOf(text, open, close, key) {
  let depth = 0;
  for (let i = open; i < close; i++) {
    const c = text[i];
    if (c === '"') {
      const begin = i;
      for (i++; i < close && text[i] !== '"'; i++) if (text[i] === "\\") i++;
      if (depth !== 1) continue;
      const name = JSON.parse(text.slice(begin, i + 1));
      const colon = text.slice(i + 1).match(/^\s*:\s*/);
      if (colon && name === key) return { key: begin, value: i + 1 + colon[0].length };
    } else if (c === "{" || c === "[") depth++;
    else if (c === "}" || c === "]") depth--;
  }
  return null;
}

/** The indentation of the line `index` sits on. */
const indentAt = (text, index) => text.slice(text.lastIndexOf("\n", index - 1) + 1, index).match(/^[ \t]*/)[0];

/**
 * `agentic.config.json`'s text with `harnesses.enabled` changed.
 *
 * @param {string} text           the file as it is
 * @param {"enable"|"disable"} action
 * @param {string[]} names        checked names (see `checkHarnessNames`)
 * @returns {{ text: string, enabled: string[], changed: string[], unchanged: string[] } | { error: string }}
 *   changed: the names whose state this turned; unchanged: those already as asked
 */
export function toggleHarnesses(text, action, names) {
  let cfg;
  try {
    cfg = JSON.parse(text);
  } catch (err) {
    return { error: `agentic.config.json does not parse (${err.message}); fix it by hand first.` };
  }
  if (cfg === null || typeof cfg !== "object" || Array.isArray(cfg)) return { error: "agentic.config.json is not a JSON object." };
  const harnesses = cfg.harnesses === undefined ? {} : cfg.harnesses;
  if (harnesses === null || typeof harnesses !== "object" || Array.isArray(harnesses)) return { error: "harnesses in agentic.config.json is not an object; fix it by hand first." };
  const current = harnesses.enabled ?? [];
  if (!Array.isArray(current)) return { error: "harnesses.enabled in agentic.config.json is not an array; fix it by hand first." };

  const on = action === "enable";
  const changed = names.filter((n) => current.includes(n) !== on);
  const unchanged = names.filter((n) => !changed.includes(n));
  // Known names in a fixed order; anything else already listed is kept for the validator to report.
  const wanted = new Set(on ? [...current, ...names] : current.filter((n) => !names.includes(n)));
  const enabled = [...HARNESSES.filter((h) => wanted.has(h)), ...[...wanted].filter((h) => !HARNESSES.includes(h))];
  if (changed.length === 0) return { text, enabled: current, changed, unchanged };

  const literal = `[${enabled.map((n) => JSON.stringify(n)).join(", ")}]`;
  const root = text.indexOf("{");
  const rootEnd = valueEnd(text, root);
  const block = memberOf(text, root, rootEnd, "harnesses");
  let out;
  if (block) {
    const blockEnd = valueEnd(text, block.value);
    const member = memberOf(text, block.value, blockEnd, "enabled");
    if (member) {
      // replace the array's text alone
      out = text.slice(0, member.value) + literal + text.slice(valueEnd(text, member.value));
    } else {
      // a new first member, on a line of its own where the object's members sit on lines of their own
      const after = text.slice(block.value + 1);
      const lead = after.match(/^\s*/)[0];
      const empty = text.slice(block.value + 1, blockEnd - 1).trim() === "";
      const entry = `"enabled": ${literal}${empty ? "" : ","}`;
      if (lead.includes("\n")) {
        const memberIndent = empty ? `${indentAt(text, block.key)}  ` : lead.slice(lead.lastIndexOf("\n") + 1);
        out = `${text.slice(0, block.value + 1)}\n${memberIndent}${entry}${after}`;
      } else {
        out = `${text.slice(0, block.value + 1)} ${entry}${empty ? " " : ""}${after}`;
      }
    }
  } else {
    // no harnesses key at all: a new last member of the root object
    const before = text.slice(0, rootEnd - 1).replace(/\s*$/, "");
    const indent = indentAt(text, text.indexOf('"', root)) || "  ";
    const comma = before.endsWith("{") ? "" : ",";
    out = `${before}${comma}\n${indent}"harnesses": { "enabled": ${literal} }\n${text.slice(rootEnd - 1)}`;
  }

  // The edit must have changed this one value and nothing else.
  const expected = { ...cfg, harnesses: { ...harnesses, enabled } };
  let after;
  try {
    after = JSON.parse(out);
  } catch {
    after = null;
  }
  if (JSON.stringify(sortKeys(after)) !== JSON.stringify(sortKeys(expected))) {
    return { error: "could not edit harnesses.enabled in agentic.config.json safely; change it by hand, then run pnpm agents:sync." };
  }
  return { text: out, enabled, changed, unchanged };
}

/** A value with every object's keys sorted, so two parses compare by content. */
function sortKeys(value) {
  if (Array.isArray(value)) return value.map(sortKeys);
  if (value === null || typeof value !== "object") return value;
  return Object.fromEntries(Object.keys(value).sort().map((k) => [k, sortKeys(value[k])]));
}
