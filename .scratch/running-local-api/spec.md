# One module for this checkout's local API

Status: ready-for-agent

Terms are those of `GLOSSARY.md`: **app**, **local API**, **adopt**, **stack**.

## Problem Statement

`pnpm verify --autostart` is what this repository calls done, and it can pass without exercising the change.
Verify, the stack and `pnpm dev` each start a local API and wait for it in their own way. The verdicts they
share are tested; how each script combines them is not. The faults found:

1. **Verify can check the wrong app.** When only the user-facing backend changed, verify starts the
   multi-tenant API, smoke-checks it and prints "Verified." It also adopts a running API of the other app as
   fresh, because freshness is judged against the app that API's own record names. Only a checkout with more
   than one app is affected, so generated projects are not.
2. **`stack down` kills by process id alone.** An id that now belongs to an unrelated program is killed. This
   applies to the recorded API, proxy and web processes.
3. **Verify waits out its whole timeout after its API process has died.**
4. **Verify judges a dependency by what its probe prints, not by its exit code.** A failing probe that prints
   something counts as healthy, and a passing silent one as down. Today's two probes happen to satisfy both
   rules, so this is latent.
5. **`--api <url>` judges freshness on the wrong port.** The record looked up is the default port's, not the
   URL's.
6. **`stack down` does not wait for processes to exit**, so a stack being replaced may find its own ports still
   held and move to others.

Faults 1 to 4 were reproduced in throwaway checkouts, with a stub API or a stub command in place of the real
one. Faults 5 and 6 come from reading the code.

## Solution

One module finds or starts the local API of a named app on current source, waits for it with identity and
liveness checks, records it, and stops it safely. Verify reaches it through two configured commands and so
stays generic. The stack uses the module directly. `pnpm dev` uses only its wait. Verify checks every app a
change touches, one after the other, and reports each.

Fault 1 is fixed first, in the existing scripts, as its own ticket.

## User Stories

1. As a maintainer, I want a user-facing backend change checked against the user-facing API, so that "Verified" is true.
2. As a maintainer, I want a change to both backends to check both APIs, so that neither app is assumed to work.
3. As a maintainer, I want one result per app, so that I can see which one failed.
4. As a maintainer, I want the run to fail when either app's check fails, so that one pass cannot hide the other.
5. As a maintainer, I want a running API of the other app refused, so that it is never mistaken for the one under test.
6. As a developer, I want a running API of the other app left alone, so that verify does not end my session.
7. As a developer, I want a running API of the right app on current source adopted, so that verify is quick.
8. As a developer, I want a recorded API of the right app on old source replaced on the same port under `--autostart`, so that the check sees my latest code.
9. As a developer, I want an API with no record refused, so that nothing unproven is checked.
10. As a developer, I want verify to fail at once when its API process dies, so that I do not wait minutes for a known failure.
11. As a developer, I want the end of the API's log in that failure, so that I can see why it died.
12. As a developer without `--autostart`, I want verify only to adopt, so that it starts nothing I did not ask for.
13. As a developer, I want `--api <url>` judged by that URL's own record, so that the verdict is about the server I named.
14. As a developer, I want `--api` to fail for an app that server does not serve, so that a required check is never silently skipped.
15. As a developer, I want verify to stop only an API it started, so that my own keeps running.
16. As a developer, I want `--keep-stack` to leave the API up and print the command that stops it, so that I can inspect it.
17. As a developer, I want a file outside every app to demand the service check for every app, so that a shared change is fully covered.
18. As a developer, I want checks that need no service to run once, so that they are not repeated per app.
19. As a developer, I want `stack down` to leave alone a process it cannot prove is ours, so that my other programs are safe.
20. As a developer, I want any process left running to be named, so that I can stop it myself.
21. As a developer, I want `stack down` to fail when processes cannot be listed, so that I know nothing was proven stopped.
22. As a developer, I want a stop to return only once the process has gone, so that its port and build output are free.
23. As a browser-check agent, I want a replaced stack to come back on the same ports, so that an address already given out still works.
24. As a browser-check agent, I want `stack up` to keep its reuse, lock, log and failure-file behaviour, so that my workflow does not change.
25. As a Windows developer, I want verify to build into a separate folder when a running API holds the build output, so that the build is not blocked.
26. As a maintainer, I want that folder to be per app, so that the two apps' builds never mix.
27. As a `pnpm dev` user, I want the command to stop and say so when another API answers on its port, so that I do not develop against the wrong one.
28. As a `pnpm dev` user, I want a slow first build still tolerated, so that my first run works.
29. As a maintainer, I want a dependency's health to have one rule, so that verify and the stack cannot disagree.
30. As a maintainer, I want dependencies probed with the chosen app's settings, so that the right database and cache are checked.
31. As a maintainer, I want verify to know nothing about .NET or this API, so that it stays generic.
32. As an owner of a generated project, I want the same commands and flags to work with my single app, so that the refactor is invisible to me.
33. As a maintainer, I want the combined behaviour tested through the real commands, so that these faults cannot return unnoticed.
34. As an agent, I want exit codes to remain the interface, so that I can rely on them without reading output.

## Implementation Decisions

### First ticket: fault 1 in the existing scripts

- Verify maps changed paths to apps through the configured `apps` list and runs each service check once per
  touched app, in the order the config lists them.
- Each app's start command, dependency probes, freshness check and stop run for that app.
- The freshness check is told the wanted app. A record naming another app is "unknown": not adopted, not stopped.
- Results are named per app, as in `smoke (user-facing)`, when the checkout has more than one app.
- It comes with the regression tests for both halves of fault 1. The refactor must keep them passing.

### The module and its command

- The module is stack-specific and lives with the other script libraries. A thin `local-api` command exposes it.
- `up --app <name> --port <port>` adopts or starts the app's API. Progress goes to stderr. On success stdout
  carries one JSON line with `url`, `port` and `started` (whether this call started it). It exits 0 when the API
  is usable, and 1 with the reason on stderr otherwise.
- `up` also takes an adopt-only option, and a pinned URL that implies adopt-only. With a pinned URL, the port
  comes from the URL.
- When `up` fails, it first stops anything it started.
- `down --app <name> --port <port>` stops the recorded API of that app under the stop rules below.
- The command absorbs the freshness command, which is removed. Verify's separate service record is removed too,
  leaving one record per port.
- The existing launcher still runs `dotnet` and writes the record. `dotnet watch` handling stays in it.

### Finding and starting

- An API is adopted only when its health response names this checkout, its record names the wanted app, the
  recorded process is alive and recognised as ours, and the recorded source fingerprint is current.
- The record proves the app. `/health` and the C# code of both templates do not change.
- A stale API of the wanted app is stopped and replaced on the same port, unless the call is adopt-only.
- Anything else on the port is left alone, and the next free port is used. If another process wins the race for
  a port, the next is tried, up to three in all.
- Dependencies are checked before starting, with the shared exit-code rule and the chosen app's settings.
- When a running API holds the app's build output, the API is built into a separate folder, one per app, and run
  from there. Recognising our processes must cover those folders.
- The launcher is started directly, not through a shell, so the recorded process id is the one that owns the
  process tree. This matters on Windows.
- Verify still passes on that its gate has just built the solution, so the start does not build again.

### Waiting

- One wait serves all three callers. It ends when the wanted API answers, when something else answers on the
  port, when the process dies, or at the timeout, and it says which.
- Verify and the stack wait up to 300 seconds. `pnpm dev` waits up to 600 and then starts the web app with a
  warning, as now. If another API answers on its port, it stops and says so.

### Stopping

- A process is stopped only when it is alive and recognised as the one recorded. This covers the API, the proxy
  and the web process, however the stack started them.
- A process id that is gone, or now belongs to something else, is left alone and its record dropped. In the
  second case the id is named.
- When processes cannot be listed, nothing is stopped, the record is kept, and the command exits 1.
- A stop waits for the process to exit. One that survives is named, its record is kept, and the command exits 1.
- `stack down` reports "stopped" only for a process it stopped. `pnpm stop` reads that line, so its form stays
  the same, and `pnpm stop` must also fail when `stack down` does.

### Verify

- The service configuration becomes the `up` command, the `down` command, `port` and `prebuiltBy`. Commands take
  `{{app}}` and `{{port}}`. Health path, identity field, freshness and start timeout leave the configuration.
  Dependencies stay in it, and the module reads them.
- Verify passes the adopt-only option without `--autostart`, and the pinned URL with `--api`.
- It reads the JSON line, runs the check against `url`, then calls `down` if `started` is true, before moving to
  the next app. `--keep-stack` skips `down` and prints it.
- If the first app fails, the next is still checked, so that one run reports everything.
- A changed file outside every app counts for every app. Checks that need no service run once.
- A required check that could not run is still a failure.

### The stack and `pnpm dev`

- The stack uses the module to start, wait for and stop its API. It keeps its own ports, lock, age limit, logs,
  failure file and web origins. It still starts its own API and never adopts a developer's.
- `pnpm dev` uses only the shared wait. Its services, port refusal and foreground output stay its own;
  what it started is stopped by the module's rule (ticket 06).

### Shipping

- All of this ships to every generated project, so nothing may name a template or assume two apps.
- The scripts guide, both templates' development documents, and comments that describe the old probe rule are
  updated in the same change as the behaviour they describe.

## Testing Decisions

- Tests exercise commands as a caller does and assert exit codes, output, and which processes are left running.
  They do not assert on internals.
- **One new test seam: the command line.** Each test copies the scripts into a temporary git checkout with its
  own configuration, replaces the API launcher with a small stub server, and runs the real verify, `local-api`
  and `stack down` commands. The code under test needs no injection point.
- Cases to cover:
  - one app changed, either one; both changed; one of two failing; a file outside every app
  - a running API that is the other app's, stale, unrecorded, or from another checkout
  - a process that dies while starting; a port lost to another process
  - a probe that fails while printing, and one that passes silently
  - `--api` on a port other than the default; `--keep-stack`; no `--autostart`
  - a recorded id that belongs to an unrelated process, for each of the three stack processes
  - a second `up` on the same port after a `down`
  - a checkout with a single app
- Tests use free ports and short waits, clean up every process they start, and can run in parallel.
- They must pass in a default generated project, so they use their own configuration and never assume this
  repository's template paths exist.
- The pure tests for freshness, identity, process matching, dependencies and the stack's verdicts stay. They and
  the worktree-setup tests are the prior art.
- Starting the real API is not part of the unit suite. Before the work is called done, run
  `pnpm verify --autostart` with each backend changed and with both changed, and bring a stack up and down for
  each app. The Windows-specific rules need a check on Windows, or a statement that none was made.

## Out of Scope

- Reporting the app in `/health`. Two APIs of one checkout racing for the same port remain a small gap.
- Checking two apps at the same time.
- What the smoke check asks of an API.
- `pnpm dev`'s handling of Docker, ports and output. Its shutdown was added later, as ticket 06.
- `pnpm stack up` beside a whole `pnpm dev` of the same app: Next.js allows one `next dev` per web folder.
- How `pnpm stop` and `pnpm stop:api` find processes.
- Stopping an API that verify started when verify itself is interrupted.

## Further Notes

- Until the first ticket lands, do not rely on `pnpm verify --autostart` for a user-facing backend change.
  `pnpm stack up --app user-facing` names the app when it starts the API.
- The stack can fall back to starting the web app through `pnpm`, and that process's command line does not name
  the checkout. Recognition must handle this case, for example through the `next dev` process below it.
  Otherwise `stack down` would stop working there.
- No ADR: the seam between verify and the module is easy to move later.
