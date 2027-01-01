/**
 * Process helpers that behave the same on Windows, macOS and Linux.
 *
 * The engine shells out constantly — the gate, the live service, the dependency probes —
 * and the POSIX idioms it would otherwise reach for (`which`, `sleep`, `kill -- -pid`,
 * `mkdir -p`) either do not exist on Windows or resolve to something else entirely. Every
 * script goes through here instead, so a platform difference is fixed in one place.
 */
import { spawn, spawnSync } from "node:child_process";

export const IS_WINDOWS = process.platform === "win32";

/**
 * Split a configured command string into an executable and its arguments. Double-quoted
 * segments stay together, so `node "scripts/a b.mjs"` is two parts, not three.
 */
export function commandParts(command) {
  const parts = [];
  const re = /"([^"]*)"|(\S+)/g;
  let m;
  while ((m = re.exec(String(command ?? "").trim())) !== null) parts.push(m[1] ?? m[2]);
  return { cmd: parts[0], args: parts.slice(1) };
}

/**
 * A script's own arguments, with the `--` a caller may put in front of them removed.
 *
 * `pnpm verify --full` hands the script `--full`, but `pnpm verify -- --full` (the npm habit)
 * hands it `--`, `--full`: pnpm passes the separator through. Left in, it reads as an unknown
 * flag.
 */
export function scriptArgs(argv = process.argv) {
  const args = argv.slice(2);
  return args[0] === "--" ? args.slice(1) : args;
}

/**
 * Options that make a configured command resolve the way a terminal would.
 *
 * On Windows `pnpm`, `npx` and most tool shims are `.cmd` files, which `spawn` cannot start
 * without a shell — the call fails with ENOENT and a gate reads as failed when it never ran.
 * A shell is used there and only there; elsewhere the argv is passed straight through.
 */
export function shellOptions(options = {}) {
  return IS_WINDOWS ? { windowsHide: true, ...options, shell: true } : options;
}

/** Quote one argument for the Windows shell when it needs it. */
function quoteForShell(arg) {
  const s = String(arg);
  return IS_WINDOWS && /[\s"&|<>^]/.test(s) ? `"${s.replace(/"/g, '\\"')}"` : s;
}

/**
 * The command line a shell is handed on Windows. Node refuses to join an argv for a shell
 * itself (DEP0190), so it is joined here, quoting each argument that needs it.
 */
export function windowsCommandLine(cmd, args) {
  return [cmd, ...args].map(quoteForShell).join(" ");
}

/** `spawnSync` for an executable and argv, resolving `.cmd` shims on Windows. */
export function runSync(cmd, args = [], options = {}) {
  return IS_WINDOWS
    ? spawnSync(windowsCommandLine(cmd, args), shellOptions(options))
    : spawnSync(cmd, args, options);
}

/** Asynchronous counterpart of `runSync`. */
export function spawnPortable(cmd, args = [], options = {}) {
  return IS_WINDOWS ? spawn(windowsCommandLine(cmd, args), shellOptions(options)) : spawn(cmd, args, options);
}

/** `spawnSync` for a configured command string, resolving `.cmd` shims on Windows. */
export function runCommandSync(command, options = {}) {
  const { cmd, args } = commandParts(command);
  if (!cmd) return { status: 1, stdout: "", stderr: "empty command", error: new Error("empty command") };
  return runSync(cmd, args, options);
}

/** Asynchronous `spawn` for a configured command string, resolving `.cmd` shims on Windows. */
export function spawnCommand(command, options = {}) {
  const { cmd, args } = commandParts(command);
  return spawnPortable(cmd, args, options);
}

/**
 * Asynchronous `spawn` of a node script, by this node and never through a shell, so the pid is that of the
 * process that owns whatever the script starts. A shell's is not, and on Windows the shell can die while
 * the script runs on.
 */
export function spawnNode(args, options = {}) {
  return spawn(process.execPath, args, { windowsHide: true, ...options });
}

/** Whether an executable is on PATH — `where` on Windows, `command -v` elsewhere. */
export function hasExecutable(name) {
  const probe = IS_WINDOWS
    ? spawnSync("where", [name], { stdio: "ignore", windowsHide: true })
    : spawnSync("sh", ["-c", `command -v "${name}"`], { stdio: "ignore" });
  return probe.status === 0;
}

/** Block the thread for `ms` milliseconds without spawning `sleep`, which Windows lacks. */
export function sleepSync(ms) {
  Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, Math.max(0, ms));
}

/**
 * Stop a process and everything it started.
 *
 * A detached service on POSIX leads its own process group, so the negative pid reaches the
 * whole tree. Windows has no process groups in that sense, and `dotnet run` or `pnpm dev`
 * leave their real server as a grandchild — `taskkill /T` is what reaches it.
 */
export function killTree(pid) {
  if (!pid) return false;
  if (IS_WINDOWS) {
    return spawnSync("taskkill", ["/PID", String(pid), "/T", "/F"], { stdio: "ignore", windowsHide: true }).status === 0;
  }
  try {
    process.kill(-pid, "SIGTERM");
    return true;
  } catch {
    try {
      process.kill(pid, "SIGTERM");
      return true;
    } catch {
      return false;
    }
  }
}

/** Whether a process with this pid is alive. */
export function isAlive(pid) {
  if (!pid) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (err) {
    // EPERM means it exists but belongs to someone else — alive, as far as a lock cares.
    return err.code === "EPERM";
  }
}

/**
 * Every pid below `root` in a `[pid, parentPid]` table, nearest first. Pure, so the walk is
 * tested without a process table; a cycle (a reused pid naming its own descendant as parent)
 * is walked once rather than for ever.
 */
export function descendantsOf(pairs, root) {
  const children = new Map();
  for (const [pid, parent] of pairs) {
    if (!children.has(parent)) children.set(parent, []);
    children.get(parent).push(pid);
  }
  const found = [];
  const seen = new Set([root]);
  const queue = [root];
  while (queue.length > 0) {
    for (const child of children.get(queue.shift()) ?? []) {
      if (seen.has(child)) continue;
      seen.add(child);
      found.push(child);
      queue.push(child);
    }
  }
  return found;
}

/** `[pid, parentPid]` for every process, or `[]` when the table cannot be read. */
function processTable() {
  const res = IS_WINDOWS
    ? spawnSync(
        "powershell",
        [
          "-NoProfile",
          "-NonInteractive",
          "-Command",
          "Get-CimInstance Win32_Process | ForEach-Object { \"$($_.ProcessId) $($_.ParentProcessId)\" }",
        ],
        { encoding: "utf8", windowsHide: true, timeout: 30_000 },
      )
    : spawnSync("ps", ["-A", "-o", "pid=,ppid="], { encoding: "utf8", timeout: 30_000 });
  return String(res.stdout ?? "")
    .split("\n")
    .map((line) => line.trim().split(/\s+/).map(Number))
    .filter(([pid, parent]) => Number.isInteger(pid) && Number.isInteger(parent) && pid > 0);
}

/** Force one pid down, ignoring a process that is already gone. */
export function killOne(pid) {
  if (IS_WINDOWS) {
    spawnSync("taskkill", ["/PID", String(pid), "/F"], { stdio: "ignore", windowsHide: true });
    return;
  }
  try {
    process.kill(pid, "SIGKILL");
  } catch {
    /* already gone */
  }
}

/**
 * `killTree`, and then every process that was below `pid` when it was called, one by one.
 *
 * `taskkill /T` follows the tree as it stands while it walks it, and stops where a link is
 * already broken or a process refuses — and background shells, test hosts and servers are
 * exactly the processes that outlive a stopped parent. The table is read first, so what was below the session is known
 * before anything in the middle of the tree dies.
 */
export function killTreeHard(pid) {
  if (!pid) return false;
  const below = descendantsOf(processTable(), pid);
  const stopped = killTree(pid);
  for (const child of below.reverse()) {
    if (isAlive(child)) killOne(child);
  }
  return stopped || below.length > 0;
}

