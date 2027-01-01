/**
 * The pure half of `scripts/worktree.mjs`: what makes one git worktree independent of the others.
 *
 * Every checkout shares one PostgreSQL and one Redis server. What must differ is what lives in them and
 * the ports the app listens on, so each worktree gets an id, and from it a development and a test
 * database per app, a Redis key prefix and a block of ports.
 */
import { randomBytes } from "node:crypto";

/** The ports of one worktree start this far above the previous one's: room for `pnpm dev` and `pnpm stack` side by side. */
export const PORT_STEP = 10;

/**
 * The longest name a test database may have. PostgreSQL cuts an identifier at 63 bytes, and the tests
 * name their template `<database>_tpl_<12 characters>` (Tests/TestDatabaseTemplate.cs).
 */
export const MAX_TEST_DATABASE = 63 - "_tpl_".length - 12;

const identifier = (value) =>
  String(value ?? "")
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "_")
    .replace(/^_+|_+$/g, "");

/** `<folder>_<6 hex>`: readable, and never the id of an earlier worktree at the same path. */
export function worktreeId(folder, suffix = randomBytes(3).toString("hex")) {
  const slug = identifier(folder).slice(0, 12).replace(/_+$/, "");
  return `${slug || "worktree"}_${suffix}`;
}

export const isWorktreeId = (id) => typeof id === "string" && /^[a-z0-9_]{1,12}_[0-9a-f]{6}$/.test(id);

/**
 * The two databases of each app, from the name its main checkout uses. The test one is always derived
 * from the development one, so the two differ even where the main checkout's are the same.
 *
 * @param {string[]} bases  the main checkout's development database, one per app
 * @returns {{ development: string, testing: string }[]}
 */
export function databaseNames(bases, id) {
  const used = new Set();
  return bases.map((base, i) => {
    const room = MAX_TEST_DATABASE - `_${id}_test`.length;
    let head = (identifier(base) || "app").slice(0, room);
    if (used.has(head)) head = `${head.slice(0, room - 3)}_${i + 1}`;
    used.add(head);
    return { development: `${head}_${id}`, testing: `${head}_${id}_test` };
  });
}

/** The `key=value` segments of a connection string; a `;` inside quotes does not end one. */
const segments = (cs) => String(cs).match(/(?:"[^"]*"|'[^']*'|[^;"'])+/g) ?? [];
const DATABASE_KEYS = new Set(["database", "db", "initialcatalog"]);
const keyOf = (segment) => segment.slice(0, segment.indexOf("=")).toLowerCase().replace(/\s+/g, "");

/** An Npgsql connection string's values, keys lowercased with spaces removed and quotes taken off. */
export function connectionParts(cs) {
  const parts = {};
  for (const segment of segments(cs)) {
    if (!segment.includes("=")) continue;
    const value = segment.slice(segment.indexOf("=") + 1).trim();
    parts[keyOf(segment)] = /^(["']).*\1$/s.test(value) ? value.slice(1, -1) : value;
  }
  return {
    host: parts.host ?? parts.server ?? "localhost",
    port: Number(parts.port) || 5432,
    user: parts.username ?? parts.userid ?? parts.user ?? parts.uid ?? "postgres",
    password: parts.password ?? parts.pwd ?? "",
    database: parts.database ?? parts.db ?? parts.initialcatalog ?? "",
  };
}

/** The same connection string naming another database; everything else is kept as written. */
export function withDatabase(cs, database) {
  const kept = segments(cs).filter((s) => s.trim() && !DATABASE_KEYS.has(keyOf(s)));
  return [...kept, `Database=${database}`].join(";");
}

/**
 * A copy of one environment's settings that shares nothing with another checkout's. Keys the file leaves
 * to `appsettings.json` are written out, or they would fall back to the main checkout's database.
 *
 * @param {object} settings  the parsed `appsettings.<environment>.json`
 * @param {object} defaults  the parsed `appsettings.json`
 * @param {{ database: string, redisPrefix: string }} own
 */
export function isolateSettings(settings, defaults, { database, redisPrefix }) {
  const connection = settings.ConnectionStrings?.DefaultConnection ?? defaults.ConnectionStrings?.DefaultConnection;
  if (!connection) throw new Error("ConnectionStrings:DefaultConnection is not set.");
  const hangfire = settings.Hangfire?.Storage?.ConnectionString ?? connection;
  return {
    ...settings,
    ConnectionStrings: { ...settings.ConnectionStrings, DefaultConnection: withDatabase(connection, database) },
    Hangfire: { ...settings.Hangfire, Storage: { ...settings.Hangfire?.Storage, ConnectionString: withDatabase(hangfire, database) } },
    Redis: { ...settings.Redis, InstanceName: redisPrefix },
  };
}

/** `.env` text with each of `values` set: in place where the file has the key, else at the end. */
export function upsertDotenv(text, values) {
  const written = new Set();
  const out = [];
  for (const line of String(text ?? "").split(/\r?\n/)) {
    const key = /^\s*(?:export\s+)?([A-Za-z_]\w*)\s*=/.exec(line)?.[1];
    if (!key || !Object.hasOwn(values, key)) out.push(line);
    else if (!written.has(key)) out.push(`${key}=${values[key]}`);
    if (key) written.add(key);
  }
  while (out.length && out.at(-1) === "") out.pop();
  for (const [key, value] of Object.entries(values)) if (!written.has(key)) out.push(`${key}=${value}`);
  return `${out.join("\n")}\n`;
}

/**
 * The first block of ports no other checkout has reserved and `isFree` accepts (lib/dev-ports.mjs `isPortFree`).
 *
 * @param {{ proxy: number, web: number, api: number }} main  the main checkout's ports
 * @param {{ proxy: number, web: number, api: number }[]} reserved  the other worktrees' ports
 * @param {(port: number) => Promise<boolean>} isFree
 */
export async function pickPortBlock(main, reserved, isFree) {
  const keys = ["proxy", "web", "api"];
  const taken = new Set([main, ...reserved].flatMap((ports) => keys.map((k) => ports[k])));
  for (let step = PORT_STEP; step <= PORT_STEP * 500; step += PORT_STEP) {
    const ports = Object.fromEntries(keys.map((k) => [k, main[k] + step]));
    const wanted = Object.values(ports);
    if (wanted.some((p) => p > 65535 || taken.has(p))) continue;
    if ((await Promise.all(wanted.map(isFree))).every(Boolean)) return ports;
  }
  throw new Error("no free block of ports was found for this worktree.");
}

/** The Compose project a folder gets by default, so a worktree's `docker compose` finds the main checkout's containers. */
export const composeProjectName = (folder) => folder.toLowerCase().replace(/[^a-z0-9_-]/g, "").replace(/^[_-]+/, "");

/**
 * The databases to drop for a worktree that is gone: the ones recorded, and the templates made from its
 * test ones. A name that does not carry the worktree's id is never returned, whatever the record says.
 *
 * @param {{ id: string, databases: { development: string, testing: string }[] }} record
 * @param {string[]} existing  every database on the server
 */
export function databasesToDrop(record, existing) {
  if (!isWorktreeId(record?.id)) return [];
  const own = (record.databases ?? []).flatMap((d) => [d.development, d.testing]);
  const templates = (record.databases ?? []).map((d) => `${d.testing}_tpl_`);
  return existing.filter(
    (name) => /^[a-z0-9_]+$/.test(name) && name.includes(`_${record.id}`) && (own.includes(name) || templates.some((t) => name.startsWith(t))),
  );
}
