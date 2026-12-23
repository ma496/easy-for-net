# {{Name}}

An **ASP.NET 11 (FastEndpoints)** API in `src/backend` and a **Next.js 16** web app in
`src/frontend/web`, generated with [EasyForNet](https://easyfornet.com):
a public, server-rendered site at `/` whose SEO (titles, descriptions, social images, sitemap, robots)
is edited from the admin area at `/admin`, with visitor accounts, users, roles and permissions.
`AGENTS.md` describes the architecture and `.claude/skills` holds a step-by-step guide for each recurring task.
The full documentation is at [easyfornet.com/docs](https://easyfornet.com/docs).

## Quick Start

You need the .NET SDK pinned in `global.json`, **Node.js 24+** with **pnpm 10** (`npm install -g pnpm`, or `corepack enable`), **Git** and **Docker** (or your own
PostgreSQL and Redis). The project's MCP servers for Claude Code (PostgreSQL, Redis, Playwright, in
`.mcp.json`) also need **[uv](https://docs.astral.sh/uv/)**; check them with `/mcp`.

```sh
# 1. Once: restore, build and add the initial migration
dotnet tool restore
dotnet build {{Name}}.slnx
dotnet ef migrations add Initial --project src/backend/Source
git add src/backend/Source/Migrations && git commit -m "Add the initial migration"

# 2. Run everything: PostgreSQL, Redis, the API and the web app
pnpm dev
```

Commit the migration: `/spec-build` builds only from a clean tree, so an uncommitted one stops it.

Open **http://localhost:3000** for the public site, and **http://localhost:3000/admin** to sign in as
`admin` with the password `Admin#123`. It is applied only when the account is first created, so change it
in the app afterwards. The API refuses to start on `Admin#123` outside Development and Testing.

Visitors sign up at `/signup` into the `User` role, which has no administration permissions. Turn sign-up
off, or choose another role for new accounts, under **Admin → Settings → General**.

## SEO without code changes

Every public page builds its metadata from the API. Under **Admin → SEO** an administrator edits, per page
and optionally per language, the title, description, keywords, canonical URL, Open Graph / Twitter image
and text, `noindex`/`nofollow`, sitemap frequency and priority, and JSON-LD structured data. **Admin →
Settings → SEO** holds the site-wide defaults: site name, title template, default description and image,
the site's public URL, robots.txt extras, and a switch that keeps the whole site out of search engines (for
a staging copy). `/sitemap.xml` and `/robots.txt` are generated from the same data, with hreflang
alternates for every enabled language. Changes show at once: saving revalidates the cached pages.

A new public page is a server component under `app/[lang]/(site)/` whose `generateMetadata` calls
`buildMetadata(lang, '/the-path')`; add a row for its path under **Admin → SEO** (or to the seeder) to give
it its own title and put it in the sitemap. The `seo` skill walks through it.

## Development

`pnpm dev` starts PostgreSQL and Redis with Docker (`docker-compose.yml`) when they are not already
answering, installs the web app's packages when they are missing, and runs the API on :5000 (Swagger at
`/swagger`) and the web app on :3001 behind a dev proxy on :3000. The proxy sends `/api`, `/hubs`,
`/hangfire` and `/health` to the API and everything else to Next, as Caddy does in production. The web
app starts once the API answers on `/health`. The API runs under `dotnet watch`, so a backend edit reaches it without a restart by hand, and a saved translation file is served at once. **Ctrl+C stops everything**. The containers keep running
until `docker compose down`, which keeps the data.

```sh
pnpm dev --no-docker            # use the PostgreSQL and Redis you already run
pnpm dev --api-only             # services + API, no web app and no proxy
pnpm dev --web-only             # the web app and the proxy, against an API started elsewhere on :5000
pnpm dev --no-watch             # the API as a plain `dotnet run`; by default it runs under `dotnet watch`, which applies an edit or restarts the API itself
pnpm stop:api                   # stop an API left running from this checkout, and its `dotnet watch` host (it locks bin/ on Windows)
pnpm stop                       # stop this checkout's whole running app (API, web app, dev proxy)
```

The containers publish on `DEV_POSTGRES_PORT` and `DEV_REDIS_PORT` from the root `.env`: 5432 and 6379,
or the next free ports if those were taken when the project was created. The connection strings in
`src/backend/Source/appsettings.Development.json` and `appsettings.Testing.json` (both git-ignored)
use the same ports, so change a port in both places. The development passwords are `postgres/postgres`
and `redis`. To use other ones, set `DEV_POSTGRES_PASSWORD` / `DEV_REDIS_PASSWORD` in the root `.env`
and update the connection strings to match. Development and Testing apply migrations on startup.

The web app runs on `DEV_PROXY_PORT` (3000, the address you open), with `next dev` behind it on
`DEV_WEB_PORT` (3001) and the API on `DEV_API_PORT` (5000), all in the root `.env` — or the next
free ports, if those were taken when the project was created. `pnpm dev` refuses a port that
something else already holds, says what holds it and suggests a free one; change the value in `.env`
and run it again. The API's `Web` origins follow `DEV_PROXY_PORT` without any other edit.

## GitHub account

Optional, for anyone with more than one GitHub account signed in to `gh` (gh 2.40 or later). You
can pick the account `gh` uses inside your clone (`pnpm pr`, `gh pr …`), whatever
account `gh auth switch` made active globally, so you never have to switch. If you have one account,
or are happy with the active one, skip this section: nothing changes until you choose an account.
This only affects `gh`. git authenticates through whatever URL or SSH key you cloned with.

Every developer picks their own account in **git config**, which git never commits:

```sh
gh auth login                                  # once per machine, for each account (it doesn't need to be the active one)
gh auth status                                 # lists every signed-in account
git config agentic.githubAccount <your-login>  # in this clone only
```

A global default works too, as does one for every clone in a folder:

```sh
git config --global agentic.githubAccount <login>          # every clone of a repo using this mechanism
# ~/.gitconfig: clones under ~/work/ use your work account
[includeIf "gitdir:~/work/"]
    path = ~/.gitconfig-work                               # holding: [agentic] githubAccount = <work-login>
```

`project.githubAccount` in `agentic.config.json` is a shared default for every clone (a team bot
account, say). It is `null` here, and your git config always wins over it. `scripts/gh-token.mjs`
reads the chosen account's token from the OS keyring (`gh auth token --user`), and each shell exports
it as `GH_TOKEN`, which `gh` uses ahead of the active account. No token is ever stored in the
repository. If the chosen account isn't signed in on your machine, nothing is exported, `gh` keeps the
global account, and Claude Code says so when a session starts.

Then set up the shells you use:

- **Claude Code**: nothing to do. The SessionStart hook `.claude/hooks/gh-account.mjs` sets it for
  every session, `claude -p` runs included. It does so the only way a hook can give the session an
  environment variable: by appending `export GH_TOKEN=…` to `$CLAUDE_ENV_FILE`, a file in Claude
  Code's own session folder under your home directory (never in the repository). So while that file
  lives, the token sits there in plain text, readable by your user account, as well as in the
  keyring. If that is not acceptable on a machine, don't choose an account there
  (`git config --unset agentic.githubAccount`): the hook then writes nothing.
<!-- efn:harness:codex:start -->
- **Codex**: start it with `pnpm agent codex [its arguments]`, which puts the token in Codex's
  environment only, never on its command line.
<!-- efn:harness:codex:end -->
<!-- efn:harness:opencode:start -->
- **OpenCode**: its project plugin gives the token to every shell it starts, so a plain `opencode`
  works; `pnpm agent opencode` also puts it in OpenCode's own environment, never on its command line.
<!-- efn:harness:opencode:end -->
- **Git Bash (Windows) or zsh/bash (macOS)**: the committed `.envrc`, through
  [direnv](https://direnv.net). Once per machine:

  ```sh
  # Windows, in Git Bash
  winget install direnv.direnv
  echo 'eval "$(direnv hook bash)"' >> ~/.bashrc
  echo '[ -f ~/.bashrc ] && . ~/.bashrc' >> ~/.bash_profile

  # macOS
  brew install direnv
  echo 'eval "$(direnv hook zsh)"' >> ~/.zshrc
  ```

  Open a new terminal, then run `direnv allow` once in each clone.

- **PowerShell (Windows PowerShell or `pwsh`)**: direnv has no PowerShell hook, so add this to your
  profile once per machine (`notepad $PROFILE`; create the file first with
  `New-Item -ItemType File -Force $PROFILE` if it doesn't exist). It works for every clone of a repo
  that has `scripts/gh-token.mjs`:

  ```powershell
  # gh: act as the account a repo names (its scripts/gh-token.mjs); the PowerShell counterpart of .envrc
  $global:GhAccountRoot = $null
  $global:GhOuterToken = $env:GH_TOKEN               # a GH_TOKEN you set yourself, put back outside a repo
  function Update-GhAccount {
    $dir = (Get-Location).ProviderPath
    $root = $null
    while ($dir) {
      if (Test-Path (Join-Path $dir 'scripts/gh-token.mjs')) { $root = $dir; break }
      $parent = Split-Path $dir -Parent
      if ($parent -eq $dir) { break }
      $dir = $parent
    }
    if ($root -eq $global:GhAccountRoot) { return }   # only re-check when you enter or leave a repo
    $global:GhAccountRoot = $root
    $token = if ($root) { node (Join-Path $root 'scripts/gh-token.mjs') }
    if ($token) { $env:GH_TOKEN = $token }
    elseif ($global:GhOuterToken) { $env:GH_TOKEN = $global:GhOuterToken }
    else { Remove-Item Env:GH_TOKEN -ErrorAction SilentlyContinue }
  }
  $global:GhOriginalPrompt = $function:prompt
  function prompt { Update-GhAccount; & $global:GhOriginalPrompt }
  ```

  If PowerShell refuses to load the profile because running scripts is disabled, run
  `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned` once.

Check it in a new terminal: `gh api user --jq .login` prints your chosen account inside the
repository and your global account outside it.

## Tests

```sh
dotnet test --project src/backend/Tests   # needs PostgreSQL (not Redis); uses its own `<database>_test` database
pnpm gate                                 # build, backend tests, web lint/typecheck/tests, next build
pnpm gate --fast                          # the same without the production web build
pnpm verify --autostart                   # only the gate steps your change reaches, plus a live API check
pnpm audit:deps                           # known vulnerabilities in the npm and NuGet packages
```

On GitHub, `.github/workflows/ci.yml` runs the gate and builds every Docker image on every pull
request and on `main`, and `audit.yml` runs the dependency audit, weekly as well. Neither needs a
secret. Commit the initial migration before the first push: the backend tests build their database
from it, so CI fails without it.

Dependabot (`.github/dependabot.yml`) opens weekly pull requests for npm, NuGet, Docker and Actions
updates. Nothing merges by itself. It does not propose a major PostgreSQL or Node image: move those
yourself before the version you run stops getting fixes, PostgreSQL with a data migration and the
service image in `ci.yml`, Node with `node-version` in the workflows. A PostgreSQL or Caddy update
comes as two pull requests, one for the Dockerfiles in `docker/` and one for the compose files. Each
fails CI alone, so put both on one branch and merge that.

## Build With AI Agents

Describe a feature and the agents in `.claude/agents` build it the way the codebase expects:

```text
/feature add a blog with posts, tags and an RSS feed
```

The lead loads the matching skills, hands design, data, backend and frontend work to specialists, runs
the gate, has QA, security and code reviewers sign off, and commits. Then it stops for your review.

For bigger work, describe it as a spec and build it task by task, in the same session:

```text
/spec add invoices with line items and PDF export   # asks what matters, writes specs/<name>.md
/spec-plan specs/invoices.md                        # splits it into ordered task files in .tasks/doing/
/spec-build specs/invoices.md                       # builds every task: design, build, verify, review, commit
```

Each task is verified, reviewed and committed on its own, and its file moves from `.tasks/doing/` to
`.tasks/done/`. `.tasks/` is git-ignored, local progress. `/spec-build` stops when a task fails or needs
a decision, moving it to `.tasks/failed/` with the reason, and picks up where it stopped when you run it
again. Nothing is pushed or merged. `specs/README.md` explains the format (`specs/TEMPLATE.md` is a
worked example), and `agentic.config.json` says which agent owns which paths.

<!-- efn:harness:any:start -->
### Other agent harnesses

The same agents, commands, skills and guards work in every other harness this project has on. Each
reads copies that `pnpm agents:sync` writes from `.claude/`, which are committed, and finds
`AGENTS.md` (the guide every harness reads), the MCP servers and the guards when started from the
project root.

<!-- efn:harness:any:end -->
<!-- efn:harness:codex:start -->
- **Codex CLI** reads `.agents/skills/` and `.codex/`, whose `config.toml` carries the MCP servers and
  the permissions. Install it with `npm install -g @openai/codex` (0.179 or later, for the hooks); it
  signs in on first start. Trust the project when it asks, then review and turn on its hooks in
  `/hooks`: until then the guards in `.codex/hooks.json` do not run. Commands become skills for Codex
  alone, so you run `$spec-build specs/invoices.md` rather than `/spec-build specs/invoices.md`.
<!-- efn:harness:codex:end -->
<!-- efn:harness:opencode:start -->
- **OpenCode** (its 2.x line) reads `.opencode/` and the skills in `.claude/skills/`, with
  `opencode.json` carrying the MCP servers and the permissions. Install it with
  `npm install -g opencode-ai` (2.x, for the project plugin); it signs in on first start. The guards
  run through the project plugin `.opencode/plugins/efn-guards.js`, with nothing to set up, and the
  commands keep their `/name`.
<!-- efn:harness:opencode:end -->
<!-- efn:harness:any:start -->
- **GitHub account:** `pnpm agent <name> [its arguments]` starts the harness as the account this
  clone chose (see "GitHub account" above).
- **Claude Code only:** the status line, and the `opus` model each agent names. Another harness's
  subagents run on its own default model.
- **Edit `.claude/`, never a copy.** After changing a skill, an agent or a command, run
  `pnpm agents:sync` and commit both. `pnpm agents:sync --check`, part of the gate, fails when a copy
  no longer matches, and the guards refuse a hand edit of one.

<!-- efn:harness:any:end -->
### Turning Codex or OpenCode on or off

Claude Code is always on, since `.claude/` is the source every other harness's copy is written from.
Codex CLI and OpenCode are each turned on or off for the whole project, and `harnesses.enabled` in
`agentic.config.json` lists the ones that are on:

```sh
pnpm agents:enable codex        # or opencode, or both (codex opencode): writes their copies from .claude/
pnpm agents:disable codex       # removes the copies the sync wrote for it again
```

Each one prints what it wrote or removed. Commit that with `agentic.config.json`, so the whole team gets
the same harnesses. (A new project can start with them on: `dotnet efn cp -n <Name> --harness all`.)

This `README.md` and `AGENTS.md` were written for the harnesses chosen when the project was generated,
so their other passages do not describe one turned on later. This is the setup for one:

- **Codex CLI**: install it with `npm install -g @openai/codex` (0.179 or later, for the hooks) and
  start it from the project root; it signs in on first start. Trust the project when it asks, then
  review and turn on its hooks in `/hooks`: until then the guards in `.codex/hooks.json` do not run.
  Commands become skills for Codex alone, so you run `$spec-build specs/invoices.md` rather than
  `/spec-build specs/invoices.md`. Start it with `pnpm agent codex [its arguments]` to act as the
  GitHub account this clone chose (see "GitHub account" above).
- **OpenCode**: install it with `npm install -g opencode-ai` (2.x, for the project plugin) and start it
  from the project root; it signs in on first start. The guards run through the project plugin
  `.opencode/plugins/efn-guards.js`, which loads by itself, and the commands keep their `/name`. The
  plugin gives the chosen GitHub account's token to every shell it starts, so a plain `opencode` works,
  as does `pnpm agent opencode`.

## Production (Docker)

`docker-compose.prod.yml` runs the API, the web app, PostgreSQL, Redis and Caddy (HTTPS), serving the site
at `<DOMAIN>` and redirecting `www.<DOMAIN>` to it. Its values come from the root `.env`, which was
generated with random passwords, a JWT signing key, a random `SEED_ADMIN_PASSWORD` for the administrator,
`DOMAIN=localhost` and the public URL as the JWT issuer and audience (`JWT_ISSUER`, `JWT_AUDIENCE`). It is
git-ignored, so back it up. `.env.docker.example` documents every value.

```sh
docker compose -f docker-compose.prod.yml --env-file .env up -d --build
```

Before deploying for real:

- point a DNS A record for `<DOMAIN>` (and `www.<DOMAIN>`, if you want the redirect) at the server;
- set `DOMAIN` and `PUBLIC_URL` (`https://<DOMAIN>`);
- set `JWT_ISSUER` and `JWT_AUDIENCE` to the new `PUBLIC_URL`, or empty them to follow it (the API refuses
  to start on the `appsettings.json` placeholders);
- fill in the SMTP values;
- set the site's public URL under **Admin → Settings → SEO**, so canonical and sitemap addresses use it.

### Backups and restore

The `backup` service of both production stacks runs every night at `BACKUP_SCHEDULE` (HH:MM, UTC; 02:00
unless set) and writes `backups/<YYYYMMDDTHHMMSSZ>/` in the `backups` volume: `database.dump` (`pg_dump`,
custom format), `uploads.tar.gz` (the uploaded files) and `keys.tar.gz` (the Data Protection keys, without
which the saved secret settings cannot be decrypted). It keeps `BACKUP_RETENTION_DAYS` days (14), and
never removes the newest backup. Sessions (Redis) and `.env` are not in it: after a restore people sign in
again, and you keep your own copy of `.env`.

A backup on the same server does not survive losing the server. Set `BACKUP_S3_ENDPOINT`,
`BACKUP_S3_BUCKET`, `BACKUP_S3_ACCESS_KEY` and `BACKUP_S3_SECRET_KEY` (`BACKUP_S3_REGION` where the
provider needs one) in `.env`, or in Coolify's environment variables, and each backup is also uploaded to
that S3-compatible bucket, over https only. With only some of the four set, each run writes its local backup
and then fails. Old copies there are not deleted: set a lifecycle rule on the bucket, and give
the keys write access to that bucket only. A backup holds the database and the keys that decrypt it, and
is not encrypted beyond what the storage provider does, so keep the bucket private.

A failed run (the dump, an archive or the upload) is logged, and the service shows as unhealthy until a run
succeeds. Run one now, and see what there is:

```sh
docker compose -f docker-compose.prod.yml --env-file .env exec backup backup-now
docker compose -f docker-compose.prod.yml --env-file .env exec backup restore-backup --list
docker compose -f docker-compose.prod.yml --env-file .env logs backup
```

Under Coolify the container has a generated name: find it with `docker ps --filter name=backup`, then
`docker exec <container> backup-now`.

#### Restore drill

Do this after the first deployment, and again from time to time: a backup is only known to work once it has
been restored. It needs Docker and this repository, on your own machine.

1. Before the backup, add something you will recognise: a user and an uploaded file (an avatar will do) and save a secret setting (the SMTP password under the email settings).
2. Take a backup (`backup-now`, as above) and copy it off the server: with `docker-compose.prod.yml`,
   `docker compose -f docker-compose.prod.yml --env-file .env cp backup:/backups/<name> .`; under Coolify,
   `docker cp <container>:/backups/<name> .`. A backup is a folder, so fetch it with
   `scp -r <user>@<server>:<path>/<name> <folder>/`. From a bucket, download the folder `<name>` with its
   three files. Keep it outside the repository: it holds your database and its keys.
3. Make a fresh stack beside any other: copy `.env` to `../drill.env`, outside the repository since it holds secrets, and in it set `PROD_PROJECT_NAME=drill`,
   `DOMAIN=localhost`, `PUBLIC_URL` and the other addresses to their `localhost` values
   (`.env.docker.example` shows them), and leave `BACKUP_S3_*` empty so the drill uploads nothing. Ports 80
   and 443 must be free.
4. Restore, before anything else starts. This starts PostgreSQL alone, and mounts the two volumes
   read-write for this run (the service itself has them read-only):

   ```sh
   docker compose -f docker-compose.prod.yml --env-file ../drill.env run --rm --build \
     -v api-uploads:/restore/uploads -v api-keys:/restore/keys -v "<folder>/<name>:/restore/from:ro" \
     backup restore-backup /restore/from
   ```

5. The restored app runs the background jobs that were waiting, with the saved email settings: if that could
   mail real people, disconnect the machine or do the drill with a backup of test data. Start the rest:
   `docker compose -f docker-compose.prod.yml --env-file ../drill.env up -d --build`.
6. Check the backup is usable: sign in at `https://localhost` with the password you had when the backup was taken; the records
   are there; the uploaded file opens; the SMTP password shows as set, and the API's log has no
   `could not be decrypted` line (`... logs api`).
7. Remove the drill: `docker compose -f docker-compose.prod.yml --env-file ../drill.env down`, then delete its
   volumes (`docker volume ls --filter name=drill_`), `../drill.env` and the copied backup.

To restore over a stack that already has data (a real recovery), stop the app first, and pass `--replace`:
it replaces the database, the uploaded files and the keys with the backup's. The dump is restored into a
new database first and swapped in only when that succeeds, so a failed restore leaves what was there (and
the server needs room for both). Without it, a database that has tables is left as it is. A backup still in the `backups` volume is named instead
of mounted (the newest when no name is given):

```sh
docker compose -f docker-compose.prod.yml --env-file .env stop proxy web api
docker compose -f docker-compose.prod.yml --env-file .env run --rm \
  -v api-uploads:/restore/uploads -v api-keys:/restore/keys backup restore-backup --replace <name>
docker compose -f docker-compose.prod.yml --env-file .env exec redis redis-cli flushall   # signs everyone out
docker compose -f docker-compose.prod.yml --env-file .env up -d
```

#### Recovering in place under Coolify

On the server (as root, in bash), find the names Coolify generated for the containers and the two volumes,
stop the app, and restore with a one-off container that joins the running backup container: its network and
backups volume, its `PG*` values (the ones in Coolify's environment variables), and the two volumes
read-write. `--env-file <(...)` keeps the password off the command line.

```sh
docker ps --format '{{.Names}}'                                # <backup>, <api>, <web>, <proxy>, <redis>
docker volume ls --format '{{.Name}}' | grep -E 'api-(uploads|keys)$'
docker stop <proxy> <web> <api>
docker exec <backup> restore-backup --list
docker run --rm --network container:<backup> --volumes-from <backup> \
  --env-file <(docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' <backup> | grep -E '^PG(HOST|DATABASE|USER|PASSWORD)=') \
  -v <uploads volume>:/restore/uploads -v <keys volume>:/restore/keys \
  "$(docker inspect -f '{{.Config.Image}}' <backup>)" restore-backup --replace <name>
docker exec <redis> redis-cli flushall                         # signs everyone out
docker start <api> <web> <proxy>
```

To restore a backup that is no longer in the volume, add `-v <folder>/<name>:/restore/from:ro` and name
`/restore/from` instead of `<name>`.

## Deploy to a VPS (Coolify)

`pnpm deploy:vps` puts the application on a Linux VPS behind [Coolify](https://coolify.io)
from Windows, macOS or Linux. It needs Node and an OpenSSH client on your machine. On the server it needs
SSH access as root (or a sudo user) and the DNS A record above.

```sh
pnpm deploy:vps --host 203.0.113.10 --domain example.com --email you@example.com
pnpm deploy:vps --domain example.com --www                  # also redirect www.example.com
pnpm deploy:vps --domain example.com                        # later deploys remember the other answers
pnpm deploy:vps --host 203.0.113.10 --check                 # only report the server's prerequisites
pnpm deploy:vps --help                                      # every option
```

It checks the server and stops if anything would fail, then installs only what is missing (Coolify
included), creates a Coolify application for the domain, fills in its environment and deploys.
Running it again only redeploys: the passwords and JWT key are generated once on the server and never
overwritten. Coolify builds from the Git repository with `docker-compose.coolify.yml`, so it deploys
what is **pushed** to the branch.

The script opens only SSH, 80 and 443 in ufw or firewalld, and closes Coolify's
dashboard (8000, 6001 and 6002) to everything outside the server with iptables rules in Docker's
`DOCKER-USER` chain. They are added before Coolify's installer runs, and a systemd unit
(`efn-close-dashboard`; an OpenRC service on Alpine) adds them again at every boot before Docker
starts, and on a Docker restart. The deploy ends by printing the SSH tunnel:
`ssh -L 8000:localhost:8000 <user>@<server>` (`-p <port>` for another SSH port), then open
`http://localhost:8000`; add `-L 6001:localhost:6001 -L 6002:localhost:6002` for its live logs and
terminal. Blocking those ports in your provider's firewall too is extra defence. No password is
printed: the Coolify login and the app's administrator password are in root-only files under
`/root/.efn-deploy/` on the server (`sudo cat`).

The deploy leaves the off-site backup off, and ends by saying where the backups go. To turn it on, set the
four `BACKUP_S3_*` variables in your shell's environment for one deploy (they reach the server over SSH's
input, never a command line), or add them to the application in Coolify's dashboard.

A new server gets the Coolify release pinned in `scripts/deploy/vps/remote.sh`. Its installer script
is checked against a checksum there before it runs; what the installer downloads afterwards (compose
files, settings and upgrade scripts) comes from Coolify's CDN over TLS, unchecked. Auto-update is
turned off. To upgrade deliberately, use the dashboard's upgrade on an existing server, and bump
`COOLIFY_VERSION` and `COOLIFY_INSTALL_SHA256` together for the next new one. A Coolify that was
already installed is left as it is.
