#!/bin/sh
# The server half of `pnpm deploy:vps`. scripts/deploy-vps.mjs uploads this file over SSH and runs
# it as root, one phase per connection:
#
#   sh remote.sh check   [KEY=value ...]   # report the prerequisites, change nothing
#   sh remote.sh prepare [KEY=value ...]   # prerequisites, swap, firewall, Coolify, API token,
#                                          # and a deploy key when the repository is private
#   sh remote.sh deploy  [KEY=value ...]   # project, application, domains (the platform host and
#                                          # *.<domain>, or with SITE_MODE=single the domain alone),
#                                          # env vars, DNS-01, deployment
#
# POSIX sh on purpose: it runs on whatever the VPS ships (dash, bash, busybox ash). Every
# step looks before it acts, so running a phase again changes only what is missing.
#
# Coolify's API is called from here, on http://localhost:8000. The token never leaves the
# server, and the dashboard's ports are dropped for everything outside this server (see
# close_dashboard): it is reached through an SSH tunnel. No password is ever printed; each is kept
# in a root-only file under STATE_DIR.
# Lines starting with EFN_RESULT are JSON for deploy-vps.mjs; everything else is for the person
# watching.
set -eu

# The Coolify release installed on a server that has none, and the SHA-256 of that release's
# installer. Bump both together: download COOLIFY_INSTALL_URL for the new version and run
# sha256sum on it.
COOLIFY_VERSION=4.7.13
COOLIFY_INSTALL_SHA256=e882a112d2273794fc25672737ccc1ee8a52079e6a864b503593ca7214324b3a
COOLIFY_INSTALL_URL=https://raw.githubusercontent.com/coollabsio/coolify/v$COOLIFY_VERSION/scripts/install.sh

STATE_DIR=/root/.efn-deploy
COOLIFY=http://localhost:8000
TOKEN_FILE=$STATE_DIR/coolify-token
ADMIN_FILE=$STATE_DIR/coolify-admin
DASHBOARD_SCRIPT=/usr/local/sbin/efn-close-dashboard
DASHBOARD_UNIT=/etc/systemd/system/efn-close-dashboard.service
OPENRC_SERVICE=/etc/init.d/efn-close-dashboard

say() { printf '%s\n' "$*"; }
step() { printf '\n==> %s\n' "$*"; }
warn() { printf 'warning: %s\n' "$*"; }
die() { printf 'error: %s\n' "$*"; exit 1; }
result() { printf 'EFN_RESULT %s\n' "$1"; }
has() { command -v "$1" >/dev/null 2>&1; }
arg() { eval "printf '%s' \"\${ARG_$1:-}\""; }

# Random letters and digits only: safe in a connection string, a Redis password= option and
# an env file without any quoting.
rand_alnum() { LC_ALL=C tr -dc 'A-Za-z0-9' </dev/urandom | head -c "$1"; }

# write_secret FILE: stdin into FILE, readable by its owner alone (root: the script runs as root).
# Written beside it and renamed, so a file an earlier run left with wider permissions is replaced.
write_secret() {
  rm -f "$1.tmp"
  (umask 077 && cat >"$1.tmp") && chmod 600 "$1.tmp" && mv "$1.tmp" "$1"
}

# --- the operating system ------------------------------------------------------------------

# Which package manager this distribution uses, from /etc/os-release. ID_LIKE lets a derivative
# (Pop!_OS, Linux Mint, Rocky, …) resolve to its parent. Anything unlisted is refused rather
# than guessed at: Coolify's own installer supports the same families.
detect_os() {
  [ -r /etc/os-release ] || die "/etc/os-release not found: cannot tell which Linux distribution this is"
  # shellcheck disable=SC1091
  . /etc/os-release
  OS_NAME=${PRETTY_NAME:-${ID:-unknown}}
  PKG=""
  for id in ${ID:-} ${ID_LIKE:-}; do
    case $id in
      ubuntu | debian | raspbian | pop | linuxmint) PKG=apt ;;
      fedora | rhel | centos | rocky | almalinux | ol | amzn) if has dnf; then PKG=dnf; else PKG=yum; fi ;;
      sles | suse | opensuse | opensuse-leap | opensuse-tumbleweed) PKG=zypper ;;
      arch | manjaro | endeavouros) PKG=pacman ;;
      alpine) PKG=apk ;;
    esac
    if [ -n "$PKG" ]; then break; fi
  done
}

# The package that provides a command, per package manager.
package_for() {
  case "$1:$PKG" in
    ssh-keygen:apt) echo openssh-client ;;
    ssh-keygen:dnf | ssh-keygen:yum) echo openssh-clients ;;
    ssh-keygen:apk) echo openssh-keygen ;;
    ssh-keygen:*) echo openssh ;;
    ca-certificates:*) echo ca-certificates ;;
    *) echo "$1" ;;
  esac
}

pkg_install() {
  case $PKG in
    apt) DEBIAN_FRONTEND=noninteractive apt-get update -y -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends "$@" ;;
    dnf) dnf install -y -q "$@" ;;
    yum) yum install -y -q "$@" ;;
    zypper) zypper --non-interactive --quiet install "$@" ;;
    pacman) pacman -Sy --noconfirm --needed "$@" ;;
    apk) apk add --no-cache "$@" ;;
  esac
}

has_ca_bundle() {
  for f in /etc/ssl/certs/ca-certificates.crt /etc/pki/tls/certs/ca-bundle.crt /etc/ssl/ca-bundle.pem /etc/ssl/cert.pem; do
    if [ -s "$f" ]; then return 0; fi
  done
  return 1
}

# Commands the phases need. Coolify's installer needs bash and curl; the API calls need jq;
# a private repository needs git (to tell) and ssh-keygen (to make its deploy key); iptables
# closes the dashboard's ports.
TOOLS="curl bash git jq ssh-keygen iptables"

missing_packages() {
  missing=""
  for tool in $TOOLS; do has "$tool" || missing="$missing $(package_for "$tool")"; done
  has_ca_bundle || missing="$missing ca-certificates"
  printf '%s' "$missing"
}

# Whether something listens on a TCP port, read from /proc so it needs no ss or netstat.
port_in_use() {
  hex=$(printf ':%04X' "$1")
  awk -v p="$hex" 'NR > 1 && $4 == "0A" && substr($2, length($2) - 4) == p { found = 1 } END { exit !found }' \
    /proc/net/tcp /proc/net/tcp6 2>/dev/null
}

container_running() {
  has docker && [ "$(docker inspect -f '{{.State.Running}}' "$1" 2>/dev/null || true)" = "true" ]
}

# --- preflight -----------------------------------------------------------------------------

FAILS=0
WARNS=0
ok() { printf '  ok    %s\n' "$*"; }
note() { printf '  warn  %s\n' "$*"; WARNS=$((WARNS + 1)); }
fail() { printf '  FAIL  %s\n' "$*"; FAILS=$((FAILS + 1)); }

preflight() {
  step "Checking prerequisites"
  detect_os
  if [ -n "$PKG" ]; then ok "OS: $OS_NAME ($PKG)"; else fail "OS: $OS_NAME is not a distribution this script (or Coolify) supports"; fi

  case $(uname -m) in
    x86_64 | amd64 | aarch64 | arm64) ok "CPU architecture: $(uname -m)" ;;
    *) fail "CPU architecture: $(uname -m) (Coolify needs x86_64 or arm64)" ;;
  esac

  cpus=$(getconf _NPROCESSORS_ONLN 2>/dev/null || nproc 2>/dev/null || echo 1)
  if [ "$cpus" -ge 2 ]; then ok "CPU cores: $cpus"; else fail "CPU cores: $cpus (Coolify needs at least 2)"; fi

  # MemTotal reads a little under the installed amount, hence 1.8 GB for a 2 GB machine.
  mem_kb=$(awk '/^MemTotal:/ { print $2 }' /proc/meminfo)
  swap_kb=$(awk '/^SwapTotal:/ { print $2 }' /proc/meminfo)
  mem_mb=$((mem_kb / 1024))
  if [ "$mem_kb" -lt 1800000 ]; then
    fail "memory: ${mem_mb} MB (Coolify needs at least 2 GB)"
  elif [ "$mem_kb" -lt 3800000 ] && [ "$swap_kb" -eq 0 ]; then
    note "memory: ${mem_mb} MB and no swap; a 4 GB swap file will be added, because the API and web builds run on this server"
    NEED_SWAP=1
  else
    ok "memory: ${mem_mb} MB, swap $((swap_kb / 1024)) MB"
  fi

  free_gb=$(df -Pk / | awk 'NR == 2 { print int($4 / 1048576) }')
  if [ "$free_gb" -lt 20 ]; then
    fail "disk: ${free_gb} GB free on / (at least 20 GB needed; Coolify recommends 30)"
  elif [ "$free_gb" -lt 30 ]; then
    note "disk: ${free_gb} GB free on / (Coolify recommends 30 GB; images and builds add up)"
  else
    ok "disk: ${free_gb} GB free on /"
  fi

  if has docker; then
    if has snap && snap list docker >/dev/null 2>&1; then
      fail "Docker is the snap package, which Coolify does not support (snap remove docker, then run again)"
    else
      docker_version=$(docker version --format '{{.Server.Version}}' 2>/dev/null || echo 0)
      if [ "${docker_version%%.*}" -ge 24 ] 2>/dev/null; then ok "Docker: $docker_version"; else fail "Docker: '$docker_version' is too old or not running (Coolify needs 24 or newer)"; fi
    fi
  else
    ok "Docker: not installed (Coolify's installer will install it)"
  fi

  if container_running coolify; then
    COOLIFY_INSTALLED=1
    ok "Coolify: already installed and running"
  else
    COOLIFY_INSTALLED=0
    ok "Coolify: not installed yet"
  fi

  # 80/443 belong to Coolify's proxy and 8000 to its dashboard; anything else there would
  # stop it from starting.
  for port in 80 443 8000; do
    owner=coolify
    [ "$port" = 8000 ] || owner=coolify-proxy
    if ! port_in_use "$port"; then
      ok "port $port: free"
    elif container_running "$owner"; then
      ok "port $port: held by $owner"
    else
      fail "port $port: already in use by another program (stop it, then run again)"
    fi
  done

  packages=$(missing_packages)
  if [ -z "$packages" ]; then ok "tools: $TOOLS"; else ok "tools to install:$packages"; fi

  if has ufw && ufw status 2>/dev/null | grep -q "Status: active"; then
    ok "firewall: ufw is active; the needed ports will be opened"
  elif has firewall-cmd && firewall-cmd --state >/dev/null 2>&1; then
    ok "firewall: firewalld is running; the needed ports will be opened"
  else
    ok "firewall: none active on this server (check your provider's firewall allows 80 and 443)"
  fi

  say ""
  say "  $FAILS failed, $WARNS warning(s)"
  [ "$FAILS" -eq 0 ] || die "fix the failed checks above, then run the deploy again"
}

# --- prepare -------------------------------------------------------------------------------

install_packages() {
  packages=$(missing_packages)
  if [ -z "$packages" ]; then return 0; fi
  step "Installing:$packages"
  # shellcheck disable=SC2086
  pkg_install $packages
}

add_swap() {
  [ "${NEED_SWAP:-0}" = 1 ] || return 0
  if [ -e /swapfile ]; then
    warn "/swapfile exists but is not active; leaving it alone"
    return 0
  fi
  step "Adding a 4 GB swap file"
  fallocate -l 4G /swapfile 2>/dev/null || dd if=/dev/zero of=/swapfile bs=1M count=4096 status=none
  chmod 600 /swapfile
  mkswap /swapfile >/dev/null
  swapon /swapfile
  grep -q '^/swapfile ' /etc/fstab || echo '/swapfile none swap sw 0 0' >>/etc/fstab
}

# SSH and 80/443 only. Coolify's dashboard (8000) and its live updates and terminal (6001/6002)
# are reached through an SSH tunnel; the rules an earlier version of this script added for them
# are removed. Docker publishes ports past ufw and firewalld, so close_dashboard does the
# closing.
open_firewall() {
  ssh_port=$(arg SSH_PORT)
  ssh_port=${ssh_port:-22}
  if has ufw && ufw status 2>/dev/null | grep -q "Status: active"; then
    step "Opening ports in ufw"
    for rule in "$ssh_port/tcp" 80/tcp 443/tcp 443/udp; do ufw allow "$rule" >/dev/null; done
    for rule in 8000/tcp 6001/tcp 6002/tcp; do
      [ "$rule" = "$ssh_port/tcp" ] || ufw delete allow "$rule" >/dev/null 2>&1 || true
    done
  elif has firewall-cmd && firewall-cmd --state >/dev/null 2>&1; then
    step "Opening ports in firewalld"
    for rule in "$ssh_port/tcp" 80/tcp 443/tcp 443/udp; do firewall-cmd --quiet --permanent --add-port="$rule"; done
    for rule in 8000/tcp 6001/tcp 6002/tcp; do
      [ "$rule" = "$ssh_port/tcp" ] || firewall-cmd --quiet --permanent --remove-port="$rule" >/dev/null 2>&1 || true
    done
    firewall-cmd --quiet --reload
  fi
}

# Drop Coolify's three published ports for everything that does not come from this server. Docker
# DNATs a published port before filtering, so its packets are forwarded, never reaching ufw's or
# firewalld's INPUT rules; DOCKER-USER is the chain Docker leaves to its host. There the packet
# already carries the container's port (8000 is the container's 8080), so the rule matches the port
# the client asked for (conntrack --ctorigdstport), only on DNATed connections in their original
# direction, which leaves containers' own traffic to those port numbers alone. INPUT gets the same
# ports for docker-proxy, which takes the connections Docker does not DNAT (IPv6 without
# ip6tables). Loopback (the SSH tunnel) and Docker's bridges return before the drop. The rules are
# written as a script that a service runs again at every boot, before Docker starts, and on a
# Docker restart; it adds only what is missing and removes nothing. So in the rare case that the SSH
# port later moves to 6001 or 6002, the rules an earlier run added for it stay until removed by hand.
close_dashboard() {
  ssh_port=$(arg SSH_PORT)
  ssh_port=${ssh_port:-22}
  ports=""
  for port in 8000 6001 6002; do
    [ "$port" = "$ssh_port" ] || ports="$ports $port"
  done
  step "Closing Coolify's dashboard ports:$ports"
  mkdir -p "$(dirname "$DASHBOARD_SCRIPT")"
  cat >"$DASHBOARD_SCRIPT" <<EOF_RULES
#!/bin/sh
# Written by the deploy-vps script: Coolify's dashboard ports are reachable from this server only.
set -eu
PORTS="${ports# }"
EOF_RULES
  cat >>"$DASHBOARD_SCRIPT" <<'EOF_RULES'

# add TABLES_COMMAND -I|-A CHAIN RULE...: unless the chain already holds the rule.
add() {
  t=$1 how=$2
  shift 2
  "$t" -w -C "$@" 2>/dev/null || "$t" -w "$how" "$@"
}

for t in iptables ip6tables; do
  # A server without IPv6 has no ip6tables to fill.
  command -v "$t" >/dev/null 2>&1 && "$t" -w -n -L INPUT >/dev/null 2>&1 || continue
  "$t" -w -N EFN-DASHBOARD 2>/dev/null || true
  for from in lo docker0 br-+; do add "$t" -A EFN-DASHBOARD -i "$from" -j RETURN; done
  add "$t" -A EFN-DASHBOARD -j DROP
  # Docker keeps a DOCKER-USER chain it finds, so this holds before Docker is installed too.
  "$t" -w -N DOCKER-USER 2>/dev/null || true
  for port in $PORTS; do
    add "$t" -I DOCKER-USER -p tcp -m conntrack --ctstate DNAT --ctdir ORIGINAL --ctorigdstport "$port" -j EFN-DASHBOARD
    add "$t" -I INPUT -p tcp --dport "$port" -j EFN-DASHBOARD
  done
done
EOF_RULES
  chmod 755 "$DASHBOARD_SCRIPT"
  "$DASHBOARD_SCRIPT" || die "could not add the firewall rules that close Coolify's dashboard ($DASHBOARD_SCRIPT)"
  persist_dashboard_rules
  ok "Coolify's dashboard is closed to everything outside this server"
}

# Run DASHBOARD_SCRIPT again at every boot, before Docker publishes a port, and on a Docker restart:
# a systemd unit, or an OpenRC service (Alpine). Docker keeps a DOCKER-USER chain it finds.
persist_dashboard_rules() {
  if has systemctl; then
    cat >"$DASHBOARD_UNIT" <<EOF_UNIT
# Written by the deploy-vps script.
[Unit]
Description=Close Coolify's dashboard ports to the outside
After=firewalld.service ufw.service
Before=docker.service
PartOf=docker.service
ReloadPropagatedFrom=firewalld.service

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=$DASHBOARD_SCRIPT
ExecReload=$DASHBOARD_SCRIPT

[Install]
WantedBy=multi-user.target docker.service
EOF_UNIT
    chmod 644 "$DASHBOARD_UNIT"
    systemctl daemon-reload
    systemctl enable --quiet efn-close-dashboard.service
    systemctl restart efn-close-dashboard.service
  elif has rc-update; then
    mkdir -p "$(dirname "$OPENRC_SERVICE")"
    cat >"$OPENRC_SERVICE" <<EOF_OPENRC
#!/sbin/openrc-run
# Written by the deploy-vps script.
description="Close Coolify's dashboard ports to the outside"

depend() {
  before docker
  after firewall iptables ip6tables
}

start() {
  ebegin "Closing Coolify's dashboard ports"
  $DASHBOARD_SCRIPT
  eend \$?
}
EOF_OPENRC
    chmod 755 "$OPENRC_SERVICE"
    rc-update add efn-close-dashboard default >/dev/null
  else
    die "neither systemd nor OpenRC here: nothing would close Coolify's dashboard again after a reboot"
  fi
}

wait_for_coolify() {
  say "Waiting for Coolify to answer..."
  i=0
  until curl -fsS "$COOLIFY/api/health" >/dev/null 2>&1; do
    i=$((i + 1))
    [ "$i" -le 90 ] || die "Coolify did not come up within 7 minutes (docker logs coolify)"
    sleep 5
  done
}

# Whether Coolify has its root account (id 0), which the API token belongs to.
root_user_exists() {
  docker exec coolify php artisan tinker --execute='echo App\Models\User::where("id", 0)->exists() ? "EFN_YES" : "EFN_NO";' 2>/dev/null | grep -q EFN_YES
}

# verify_installer FILE: stops unless FILE is the installer pinned above, before it can run.
verify_installer() {
  actual=$(sha256sum "$1" | awk '{ print $1 }')
  [ "$actual" = "$COOLIFY_INSTALL_SHA256" ] || die "Coolify's installer from $COOLIFY_INSTALL_URL does not match its pinned checksum (expected $COOLIFY_INSTALL_SHA256, got ${actual:-nothing}): it was not run. Check the release, then bump COOLIFY_VERSION and COOLIFY_INSTALL_SHA256 together in this script"
}

install_coolify() {
  if [ "$COOLIFY_INSTALLED" = 1 ]; then
    wait_for_coolify
  else
    step "Installing Coolify $COOLIFY_VERSION"
    say "Its installer ends by printing http://<ip>:8000 addresses: they are closed to the outside."
    say "The SSH tunnel to the dashboard is printed at the end of the deploy."
    curl -fsSL "$COOLIFY_INSTALL_URL" -o "$WORK/coolify-install.sh" || die "could not download $COOLIFY_INSTALL_URL"
    verify_installer "$WORK/coolify-install.sh"
    # The installer names the SSH user Coolify reaches this host as after $USER, which a
    # non-login root shell may not set.
    # AUTOUPDATE=false, which the installer keeps in Coolify's .env, holds the pinned version.
    env USER=root HOME=/root AUTOUPDATE=false bash "$WORK/coolify-install.sh" "$COOLIFY_VERSION"
    wait_for_coolify
  fi
  # Someone may already have registered in the dashboard: that account is the root one.
  if root_user_exists; then return 0; fi
  create_root_user
}

# The dashboard's administrator account, made by Coolify's own RootUserSeeder: the same
# validation (a real email domain, a strong password) and the same team membership as the
# installer's ROOT_USER_* variables give, and it closes public registration. Run directly rather
# than through the installer, which never replaces a ROOT_USER_* value it saved before.
create_root_user() {
  email=$(arg EMAIL)
  [ -n "$email" ] || die "EMAIL is required to create Coolify's administrator account"
  step "Creating Coolify's administrator account"
  # Coolify's password rules want an upper- and lower-case letter, a digit and a symbol.
  password="$(rand_alnum 20)_Aa1"
  # The password goes by name, through the environment, so it is on no command line.
  seeded=$(ROOT_USER_PASSWORD="$password" docker exec -e ROOT_USERNAME=admin -e ROOT_USER_EMAIL="$email" -e ROOT_USER_PASSWORD \
    coolify php artisan db:seed --class=RootUserSeeder --force 2>&1 || true)
  if ! root_user_exists; then
    printf '%s\n' "$seeded" | grep -E 'ERROR|→' | SECRET="$password" awk 'index($0, ENVIRON["SECRET"]) == 0' || true
    die "Coolify refused the administrator account for $email (it checks that the email's domain exists): pass a real address with --email and run again"
  fi
  printf 'Coolify dashboard: email %s\npassword: %s\n' "$email" "$password" | write_secret "$ADMIN_FILE"
  say ""
  say "Coolify's dashboard account: email $email"
  say "  its password is in $ADMIN_FILE (on the server: sudo cat $ADMIN_FILE)"
}

# --- the Coolify API -----------------------------------------------------------------------

# api METHOD PATH [JSON]: sets API_STATUS and API_BODY. Never exits by itself. The token and the
# body reach curl through files in the root-only WORK, never its arguments, which any user of the
# server can list.
api() {
  printf 'Authorization: Bearer %s\n' "$TOKEN" >"$WORK/auth"
  if [ $# -ge 3 ]; then
    printf '%s' "$3" >"$WORK/request"
    API_STATUS=$(curl -sS -o "$WORK/body" -w '%{http_code}' -X "$1" \
      -H @"$WORK/auth" -H 'Accept: application/json' -H 'Content-Type: application/json' \
      --data-binary @"$WORK/request" "$COOLIFY/api/v1$2") || true
  else
    API_STATUS=$(curl -sS -o "$WORK/body" -w '%{http_code}' -X "$1" \
      -H @"$WORK/auth" -H 'Accept: application/json' \
      "$COOLIFY/api/v1$2") || true
  fi
  API_STATUS=${API_STATUS:-000}
  API_BODY=$(cat "$WORK/body" 2>/dev/null || true)
}

api_ok() { case $API_STATUS in 2??) return 0 ;; *) return 1 ;; esac; }

# api_must METHOD PATH [JSON]: as api, and stops with Coolify's own answer when it fails, except
# where that answer could repeat a secret that was sent (environment variables, a private key).
api_must() {
  api "$@"
  if api_ok; then return 0; fi
  case $2 in
    */envs* | /security/keys) die "Coolify API $1 $2 answered $API_STATUS" ;;
  esac
  die "Coolify API $1 $2 answered $API_STATUS: $API_BODY"
}

token_works() {
  [ -n "${TOKEN:-}" ] || return 1
  api GET /version
  api_ok
}

# A token for the root user (id 0) on the root team (id 0), made inside the Coolify container.
# Coolify's own createToken() reads the team from the web session, which tinker does not have,
# so the row is created directly in the shape Sanctum checks: "<id>|<plain>", sha256(plain).
create_token() {
  php='
    $plain = Illuminate\Support\Str::random(40);
    $user = App\Models\User::find(0);
    $token = $user->tokens()->create(["name" => "efn-deploy", "token" => hash("sha256", $plain), "abilities" => ["root"], "team_id" => "0"]);
    instanceSettings()->update(["is_api_enabled" => true]);
    echo "EFN_TOKEN=" . $token->id . "|" . $plain . PHP_EOL;
  '
  docker exec coolify php artisan tinker --execute="$php" 2>/dev/null | sed -n 's/^EFN_TOKEN=//p' | tr -d '\r' | head -n 1
}

ensure_token() {
  step "Connecting to Coolify's API"
  TOKEN=$(cat "$TOKEN_FILE" 2>/dev/null || true)
  if token_works; then
    ok "reusing the saved API token"
    return 0
  fi
  TOKEN=$(create_token || true)
  if ! token_works; then
    # The tinker route depends on Coolify's internals; this is the route its documentation gives.
    tunnel=$(arg TUNNEL)
    say "Could not create an API token automatically. Create one by hand:"
    say "  1. In another terminal on your machine run: ${tunnel:-ssh -L 8000:localhost:8000 <user>@<server>}"
    say "     then open http://localhost:8000 and sign in (credentials in $ADMIN_FILE if this script installed Coolify)"
    say "  2. Settings > Advanced: turn on 'API Access'"
    say "  3. Keys & Tokens > API tokens: create a token with the 'root' permission"
    printf 'Paste the token here: '
    read -r TOKEN </dev/tty
    token_works || die "Coolify refused that token ($API_STATUS)"
  fi
  printf '%s' "$TOKEN" | write_secret "$TOKEN_FILE"
  ok "API token saved in $TOKEN_FILE"
}

load_token() {
  TOKEN=$(cat "$TOKEN_FILE" 2>/dev/null || true)
  token_works || die "no working Coolify API token on this server; run the deploy without skipping prepare"
}

# Public repositories are cloned over HTTPS. A private one gets an SSH deploy key, registered
# in Coolify; deploy-vps.mjs adds its public half to the repository.
probe_source() {
  step "Checking the repository"
  repo_https=$(arg REPO_HTTPS)
  app=$(arg APP_NAME)
  if GIT_TERMINAL_PROMPT=0 git ls-remote "$repo_https" HEAD >/dev/null 2>&1; then
    ok "$repo_https is public"
    result '{"visibility":"public"}'
    return 0
  fi
  ok "$repo_https is private (or does not exist yet): using a deploy key"
  key_name="efn-$app"
  key_file="$STATE_DIR/$key_name"
  [ -f "$key_file" ] || ssh-keygen -q -t ed25519 -N '' -C "$key_name" -f "$key_file"
  api_must GET /security/keys
  key_uuid=$(printf '%s' "$API_BODY" | jq -r --arg n "$key_name" '[.[] | select(.name == $n)][0].uuid // empty')
  if [ -z "$key_uuid" ]; then
    body=$(jq -n --arg n "$key_name" --rawfile k "$key_file" '{name: $n, description: "Deploy key for \($n)", private_key: $k}')
    api_must POST /security/keys "$body"
    key_uuid=$(printf '%s' "$API_BODY" | jq -r '.uuid')
  fi
  result "$(jq -cn --arg k "$(cat "$key_file.pub")" --arg u "$key_uuid" --arg n "$key_name" '{visibility: "private", publicKey: $k, keyUuid: $u, keyName: $n}')"
}

# --- tenant subdomains ---------------------------------------------------------------------

PROXY_DIR=/data/coolify/proxy

# tenants_service APP: the Traefik service the application's proxy container defines by a label
# (docker-compose.coolify.yml, from the TENANTS_SERVICE variable). Coolify names the container anew
# on each deployment (proxy-<uuid>-<timestamp>), and every application's proxy answers to the alias
# 'proxy', so the router reaches it through the Docker provider rather than by a host name.
tenants_service() { printf 'efn-%s-tenants' "$1"; }

# tenant_router APP DOMAIN [DNS_PROVIDER]: a router in Traefik's file provider sending every
# <label>.<domain> to the application's proxy service, at the lowest priority, so the platform
# host's own router and every other application's hosts win. It serves the tenants whatever Coolify
# makes of a wildcard domain. With a DNS provider it also asks for the *.<domain> wildcard
# certificate (DNS-01); without one Traefik has no certificate for a tenant host it was not told
# about in advance, and serves its default one there.
tenant_router() {
  if [ ! -d "$PROXY_DIR/dynamic" ]; then
    warn "$PROXY_DIR/dynamic not found (is Coolify's proxy Traefik?): tenant subdomains are not routed"
    return 0
  fi
  case $1 in
    "" | *[!a-z0-9-]*) die "APP_NAME '$1' may hold only lower-case letters, digits and hyphens" ;;
  esac
  name="efn-$1"
  service="$(tenants_service "$1")@docker"
  bt='`'
  escaped=$(printf '%s' "$2" | sed 's/\./\\./g')
  # Traefik v3 takes a regular expression, v2 a {name:regexp} template.
  image=$(docker inspect -f '{{.Config.Image}}' coolify-proxy 2>/dev/null || true)
  case $image in
    *:v2* | *:2.*) rule="HostRegexp(${bt}{tenant:[a-z0-9-]+}.$2${bt})" ;;
    *) rule="HostRegexp(${bt}^[a-z0-9-]+\\.${escaped}\$${bt})" ;;
  esac
  if [ -n "${3:-}" ]; then
    tls="      tls:
        certResolver: letsencrypt
        domains:
          - main: '*.$2'"
  else
    tls="      tls: {}"
  fi
  file="$PROXY_DIR/dynamic/$name.yaml"
  cat >"$file.tmp" <<EOF_ROUTER
# Written by the deploy-vps script: every tenant subdomain of $2 to $1's proxy service.
http:
  routers:
    $name-tenants-http:
      rule: '$rule'
      entryPoints: [http]
      priority: 1
      middlewares: [$name-https]
      service: $service
    $name-tenants:
      rule: '$rule'
      entryPoints: [https]
      priority: 1
      service: $service
$tls
  middlewares:
    $name-https:
      redirectScheme:
        scheme: https
EOF_ROUTER
  chmod 644 "$file.tmp"
  mv "$file.tmp" "$file"
  ok "tenant subdomains *.$2 -> $service ($file)"
}

# dns_challenge PROVIDER ENV_NAMES ENV_LINES DOMAIN: let Coolify's Traefik answer DNS-01 challenges through
# the DNS provider's API, so that it can hold the *.<domain> wildcard certificate. The token goes
# into a root-only env file the proxy service reads; the proxy's compose file gains only that file's
# name and the provider's, on lines marked "# efn-dns" so that a later run replaces them. The HTTP-01
# challenge stays configured beside it, for the certificates this server already obtains that way;
# a wildcard can only be validated over DNS-01. One DNS provider serves the whole server: the last
# deploy given one sets it.
dns_challenge() {
  step "DNS-01 challenge through $1"
  compose_file="$PROXY_DIR/docker-compose.yml"
  [ -f "$compose_file" ] || die "$compose_file not found: Coolify's proxy is not the Traefik this script configures"
  grep -q 'acme\.storage' "$compose_file" || die "$compose_file has no letsencrypt resolver (acme.storage) to add the DNS challenge to"
  if grep -v '# efn-dns' "$compose_file" | grep -q '^ *env_file:'; then
    die "$compose_file already has an env_file: add $2 to it, and '--certificatesresolvers.letsencrypt.acme.dnschallenge.provider=$1' to the proxy's command, by hand"
  fi
  env_file="$PROXY_DIR/efn-dns.env"
  # $3 is the env file's lines, NAME=value for each of the variables $2 names.
  printf '%s\n' "$3" >"$env_file"
  chmod 600 "$env_file"
  grep -v '# efn-dns' "$compose_file" | awk -v p="$1" -v f="$env_file" -v q="'" '
    # The env file, as a key of the service that has the command, just before its "command:".
    !env_done && match($0, /^ +command:/) {
      indent = substr($0, 1, RLENGTH - 8)
      print indent "env_file: # efn-dns"
      print indent "  - " f " # efn-dns"
      env_done = 1
    }
    { print }
    # The provider, as two more items of the command list, after the resolver storage item.
    !cmd_done && /acme\.storage/ && match($0, /^ +- /) {
      item = substr($0, 1, RLENGTH)
      print item q "--certificatesresolvers.letsencrypt.acme.dnschallenge.provider=" p q " # efn-dns"
      print item q "--certificatesresolvers.letsencrypt.acme.dnschallenge.resolvers=1.1.1.1:53,8.8.8.8:53" q " # efn-dns"
      cmd_done = 1
    }
  ' >"$WORK/proxy-compose.yml"
  if [ "$(grep -c '# efn-dns' "$WORK/proxy-compose.yml")" -ne 4 ]; then
    die "could not add the DNS challenge to $compose_file (left unchanged); see https://coolify.io/docs/core/networking/proxy/traefik/dns-challenge"
  fi
  cp "$compose_file" "$WORK/proxy-compose.before"
  if ! cmp -s "$WORK/proxy-compose.yml" "$compose_file"; then
    cp "$compose_file" "$compose_file.efn-backup"
    cat "$WORK/proxy-compose.yml" >"$compose_file"
  fi
  # Recreated only when its configuration or the env file changed, a no-op otherwise. Every
  # application on this server goes through this proxy, so a change interrupts them for seconds.
  # Coolify connects the proxy to each application's own network, which its compose file does not
  # list: a recreated container is connected to them again, or the other applications answer 502.
  networks=$(docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}} {{end}}' coolify-proxy 2>/dev/null || true)
  reconnect() { for net in $networks; do docker network connect "$net" coolify-proxy >/dev/null 2>&1 || true; done; }
  if ! (cd "$PROXY_DIR" && docker compose up -d --remove-orphans >/dev/null 2>&1); then
    cat "$WORK/proxy-compose.before" >"$compose_file"
    (cd "$PROXY_DIR" && docker compose up -d --remove-orphans >/dev/null 2>&1) || true
    reconnect
    die "Coolify's proxy did not start with the DNS challenge, so its previous configuration is back (docker logs coolify-proxy)"
  fi
  reconnect
  ok "Traefik answers DNS-01 through $1 (token in $env_file); the *.$4 certificate follows within minutes"
}

# --- deploy --------------------------------------------------------------------------------

# save_app_password APP URL ACCOUNTS PASSWORD: the seeded administrators' password, root-only.
save_app_password() {
  printf 'App %s (%s)\n%s password: %s\n' "$1" "$2" "$3" "$4" | write_secret "$STATE_DIR/$1.txt"
}

# backup_s3 FILE: the off-site backup settings deploy-vps.mjs uploaded (NAME=value lines) into
# ARG_NAME variables, and the file deleted. Nothing else in the file is taken.
backup_s3() {
  [ -n "$1" ] && [ -f "$1" ] || return 0
  while IFS= read -r line; do
    case $line in
      BACKUP_S3_ENDPOINT=* | BACKUP_S3_BUCKET=* | BACKUP_S3_ACCESS_KEY=* | BACKUP_S3_SECRET_KEY=* | BACKUP_S3_REGION=*)
        eval "ARG_${line%%=*}=\${line#*=}"
        ;;
    esac
  done <"$1"
  rm -f "$1"
}

# final_message APP URL SITE_MODE [BUCKET]: what was deployed, which files hold the passwords,
# never a password itself, and where the backups go: BUCKET is the S3 bucket they are copied to,
# empty when they stay on the server. deploy-vps.mjs, which knows the SSH target, prints the
# dashboard's tunnel.
final_message() {
  say ""
  say "Deployed: $2"
  if [ -f "$STATE_DIR/$1.txt" ]; then
    who="admin (platform) or tenantadmin"
    if [ "$3" = single ]; then who=admin; fi
    say "Sign in as $who; the password is in $STATE_DIR/$1.txt (on the server: sudo cat $STATE_DIR/$1.txt)"
  fi
  if [ -f "$ADMIN_FILE" ]; then
    say "Coolify's dashboard account is in $ADMIN_FILE (on the server: sudo cat $ADMIN_FILE)"
  fi
  say "Backups: every night the database, the uploaded files and the keys go into the application's 'backups' volume on this server"
  if [ -n "${4:-}" ]; then
    say "  and each is copied to the S3 bucket $4"
  else
    say "  and nowhere else: for an off-site copy set BACKUP_S3_ENDPOINT, BACKUP_S3_BUCKET, BACKUP_S3_ACCESS_KEY and BACKUP_S3_SECRET_KEY (in the dashboard, or in your environment for the next deploy)"
  fi
}

deploy() {
  # The backup keys and the DNS token are read and their files deleted before anything can fail.
  backup_s3 "$(arg BACKUP_S3_FILE)"
  dns_provider=$(arg DNS_PROVIDER)
  dns_env=$(arg DNS_ENV)
  dns_token=""
  token_file=$(arg DNS_TOKEN_FILE)
  if [ -n "$token_file" ]; then
    dns_token=$(cat "$token_file" 2>/dev/null || true)
    rm -f "$token_file"
  fi
  app=$(arg APP_NAME)
  domain=$(arg DOMAIN)
  platform_subdomain=$(arg PLATFORM_SUBDOMAIN)
  platform_subdomain=${platform_subdomain:-app}
  case $platform_subdomain in
    *[!a-z0-9-]* | -* | *-) die "PLATFORM_SUBDOMAIN '$platform_subdomain' is not one lower-case DNS label" ;;
  esac
  repo=$(arg REPO)
  branch=$(arg BRANCH)
  key_uuid=$(arg KEY_UUID)
  compose=$(arg COMPOSE)
  compose=${compose:-/docker-compose.coolify.yml}
  [ -n "$app" ] && [ -n "$domain" ] && [ -n "$repo" ] && [ -n "$branch" ] || die "APP_NAME, DOMAIN, REPO and BRANCH are required"
  if [ -n "$dns_provider" ] && { [ -z "$dns_env" ] || [ -z "$dns_token" ]; }; then
    die "DNS_PROVIDER needs DNS_ENV and the uploaded token file"
  fi
  # SITE_MODE=single (a project whose stack hands the API no tenant template) serves one site at the
  # domain itself, www.<domain> redirecting to it with WWW=1: no tenant router, wildcard or DNS-01.
  site_mode=$(arg SITE_MODE)
  case $site_mode in
    "" | tenants | single) ;;
    *) die "SITE_MODE '$site_mode' is neither tenants nor single" ;;
  esac
  www=$(arg WWW)
  if [ "$site_mode" = single ] && [ -n "$dns_provider" ]; then
    die "DNS_PROVIDER applies only to a multi-tenant deployment; a single site's certificates are HTTP-01"
  fi
  # The platform at <platform subdomain>.<domain> (app.<domain> by default), every tenant at
  # <identifier>.<domain>.
  platform_host="$platform_subdomain.$domain"
  url="https://$platform_host"
  # A single site is the domain itself.
  if [ "$site_mode" = single ]; then
    platform_host=$domain
    url="https://$domain"
  fi
  tenant_template="https://{tenant}.$domain"
  load_token

  step "Coolify project and application '$app'"
  api_must GET /servers
  server_uuid=$(printf '%s' "$API_BODY" | jq -r '[.[] | select(.name == "localhost" or .ip == "host.docker.internal")][0].uuid // .[0].uuid // empty')
  [ -n "$server_uuid" ] || die "Coolify has no server registered"
  # A fresh Coolify checks its own host on a timer; ask now rather than fail the deployment.
  server_usable() {
    api GET "/servers/$server_uuid"
    api_ok && [ "$(printf '%s' "$API_BODY" | jq -r '(.settings.is_reachable and .settings.is_usable) // false')" = true ]
  }
  if ! server_usable; then
    say "Asking Coolify to validate this server..."
    # POST in current Coolify releases, GET in older ones.
    api POST "/servers/$server_uuid/validate" '{}'
    case $API_STATUS in 404 | 405) api GET "/servers/$server_uuid/validate" ;; esac
    i=0
    until server_usable; do
      i=$((i + 1))
      [ "$i" -le 24 ] || die "Coolify cannot use this server yet (Servers > localhost > Validate in the dashboard shows why)"
      sleep 5
    done
  fi
  ok "server localhost is usable"

  api_must GET /projects
  project_uuid=$(printf '%s' "$API_BODY" | jq -r --arg n "$app" '[.[] | select(.name == $n)][0].uuid // empty')
  if [ -z "$project_uuid" ]; then
    api_must POST /projects "$(jq -cn --arg n "$app" '{name: $n, description: "Deployed by the deploy-vps script"}')"
    project_uuid=$(printf '%s' "$API_BODY" | jq -r '.uuid')
    ok "created project $app"
  else
    ok "project $app exists"
  fi

  # Coolify routes the platform host and the tenants' wildcard to the proxy service's port 80; its
  # Traefik terminates TLS. The application is created with the platform host alone, which every
  # Coolify accepts; the wildcard is added below, once it exists.
  domains=$(jq -cn --arg d "$url:80" '[{name: "proxy", domain: $d}]')
  all_domains=$(jq -cn --arg d "$url:80,https://*.$domain:80" '[{name: "proxy", domain: $d}]')
  if [ "$site_mode" = single ]; then
    # One site: the domain, and www.<domain> (which Caddy redirects to it) when asked for.
    site_domains="$url:80"
    if [ "$www" = 1 ]; then site_domains="$url:80,https://www.$domain:80"; fi
    domains=$(jq -cn --arg d "$site_domains" '[{name: "proxy", domain: $d}]')
    all_domains=$domains
  fi

  api_must GET /applications
  app_uuid=$(printf '%s' "$API_BODY" | jq -r --arg n "$app" '[.[] | select(.name == $n)][0].uuid // empty')
  if [ -z "$app_uuid" ]; then
    body=$(jq -cn --arg p "$project_uuid" --arg s "$server_uuid" --arg r "$repo" --arg b "$branch" \
      --arg c "$compose" --arg n "$app" --arg k "$key_uuid" --argjson d "$domains" \
      '{project_uuid: $p, server_uuid: $s, environment_name: "production", git_repository: $r, git_branch: $b,
        build_pack: "dockercompose", ports_exposes: "80", docker_compose_location: $c, name: $n,
        docker_compose_domains: $d, instant_deploy: false}
       + (if $k == "" then {} else {private_key_uuid: $k} end)')
    endpoint=/applications/public
    if [ -n "$key_uuid" ]; then endpoint=/applications/private-deploy-key; fi
    api POST "$endpoint" "$body"
    if ! api_ok && printf '%s' "$API_BODY" | grep -q docker_compose_domains; then
      # Some Coolify versions take the domains only once the application exists.
      api_must POST "$endpoint" "$(printf '%s' "$body" | jq -c 'del(.docker_compose_domains)')"
    fi
    api_ok || die "Coolify API POST $endpoint answered $API_STATUS: $API_BODY"
    app_uuid=$(printf '%s' "$API_BODY" | jq -r '.uuid')
    ok "created application $app"
  else
    ok "application $app exists"
  fi

  # Only the branch: Coolify splits the repository URL into a source and a path when the
  # application is created, and a full URL sent again would be stored inside that path.
  api_must PATCH "/applications/$app_uuid" "$(jq -cn --arg b "$branch" '{git_branch: $b}')"
  if [ "$site_mode" = single ]; then
    # The domain is set when the application is created. Coolify accepts a change to it only once
    # it has read the compose file, at the first deployment; until then the creation's value stands.
    api PATCH "/applications/$app_uuid" "$(jq -cn --argjson d "$domains" '{docker_compose_domains: $d}')"
    if api_ok; then
      ok "domains $site_domains -> proxy:80"
    elif printf '%s' "$API_BODY" | grep -q docker_compose_raw; then
      ok "domains $site_domains -> proxy:80 (set when the application was created)"
    else
      die "could not attach $url ($API_STATUS: $API_BODY). In the dashboard, open the application and set the 'proxy' service's domains to $site_domains"
    fi
  else
    # Coolify escapes every $ in a compose file's labels by default, which would keep Compose from
    # filling in the tenants' service name (docker-compose.coolify.yml).
    api PATCH "/applications/$app_uuid" '{"is_container_label_escape_enabled": false}'
    api_ok || die "could not turn off label escaping ($API_STATUS: $API_BODY). In the dashboard, open the application and untick 'Escape special characters in labels', then run again"
    # The domain is set when the application is created. Coolify accepts a change to it only once
    # it has read the compose file, at the first deployment; until then the creation's value stands.
    api PATCH "/applications/$app_uuid" "$(jq -cn --argjson d "$all_domains" '{docker_compose_domains: $d}')"
    if api_ok; then
      ok "domains $url and https://*.$domain -> proxy:80"
    elif printf '%s' "$API_BODY" | grep -q docker_compose_raw; then
      ok "domain $url -> proxy:80 (set when the application was created; *.$domain is added on the next deploy)"
    else
      # A Coolify that refuses a wildcard domain still serves the tenants, through tenant_router.
      api PATCH "/applications/$app_uuid" "$(jq -cn --argjson d "$domains" '{docker_compose_domains: $d}')"
      if api_ok; then
        ok "domain $url -> proxy:80 (Coolify refused https://*.$domain; the tenants' router serves it)"
      else
        die "could not attach $url ($API_STATUS: $API_BODY). In the dashboard, open the application and set the 'proxy' service's domains to $url:80,https://*.$domain:80"
      fi
    fi

    # A DNS challenge an earlier deploy configured stays in force when this one names no provider.
    wildcard_via=$dns_provider
    if [ -z "$wildcard_via" ] && grep -q 'dnschallenge.provider=.*# efn-dns' "$PROXY_DIR/docker-compose.yml" 2>/dev/null; then
      wildcard_via=configured
    fi
    # The challenge first: a router asking for the wildcard is written only once it can be answered.
    if [ -n "$dns_provider" ]; then dns_challenge "$dns_provider" "$dns_env" "$dns_token" "$domain"; fi
    dns_token=""
    tenant_router "$app" "$domain" "$wildcard_via"
  fi

  step "Environment variables"
  api_must GET "/applications/$app_uuid/envs"
  printf '%s' "$API_BODY" | jq -r '.[] | select(.is_preview != true) | "\(.key)=\(.value // "")"' >"$WORK/envs"
  env_value() { sed -n "s/^$1=//p" "$WORK/envs" | head -n 1; }
  changes='[]'
  # The values, secrets among them, go to jq through its environment, not its arguments.
  set_env() { changes=$(printf '%s' "$changes" | ENV_KEY="$1" ENV_VALUE="$2" jq -c '. + [{key: env.ENV_KEY, value: env.ENV_VALUE, is_preview: false}]'); }
  # Replaced every run: what the domain decides. The tokens' issuer and audience are the public URL,
  # never appsettings.json's placeholders, which the API refuses to start with.
  set_env PUBLIC_URL "$url"
  set_env JWT_ISSUER "$url"
  set_env JWT_AUDIENCE "$url"
  if [ "$site_mode" != single ]; then
    set_env TENANT_URL_TEMPLATE "$tenant_template"
    set_env TENANTS_SERVICE "$(tenants_service "$app")"
  fi
  # Filled once and never overwritten: changing a password here would lock the app out of its own
  # database, and a new JWT key would sign every user out.
  [ -n "$(env_value POSTGRES_DB)" ] || set_env POSTGRES_DB app
  [ -n "$(env_value POSTGRES_USER)" ] || set_env POSTGRES_USER app
  [ -n "$(env_value REDIS_INSTANCE_NAME)" ] || set_env REDIS_INSTANCE_NAME "$app:"
  for key in POSTGRES_PASSWORD REDIS_PASSWORD; do
    [ -n "$(env_value "$key")" ] || set_env "$key" "$(rand_alnum 32)"
  done
  [ -n "$(env_value JWT_KEY)" ] || set_env JWT_KEY "$(rand_alnum 64)"
  # The off-site backup settings: set only when this run was given them, so a run without them
  # leaves what is there (nothing, or what was typed into the dashboard) alone.
  for key in BACKUP_S3_ENDPOINT BACKUP_S3_BUCKET BACKUP_S3_ACCESS_KEY BACKUP_S3_SECRET_KEY BACKUP_S3_REGION; do
    [ -z "$(arg "$key")" ] || set_env "$key" "$(arg "$key")"
  done
  # Where backups are copied, for the final message: the bucket once all four have a value.
  backup_bucket=""
  if [ -n "$(arg BACKUP_S3_BUCKET)$(env_value BACKUP_S3_BUCKET)" ] &&
    [ -n "$(arg BACKUP_S3_ENDPOINT)$(env_value BACKUP_S3_ENDPOINT)" ] &&
    [ -n "$(arg BACKUP_S3_ACCESS_KEY)$(env_value BACKUP_S3_ACCESS_KEY)" ] &&
    [ -n "$(arg BACKUP_S3_SECRET_KEY)$(env_value BACKUP_S3_SECRET_KEY)" ]; then
    backup_bucket=$(arg BACKUP_S3_BUCKET)
    [ -n "$backup_bucket" ] || backup_bucket=$(env_value BACKUP_S3_BUCKET)
  fi
  seed_password=""
  if [ -z "$(env_value SEED_ADMIN_PASSWORD)" ]; then
    seed_password="$(rand_alnum 16)_Aa1"
    set_env SEED_ADMIN_PASSWORD "$seed_password"
  fi
  api_must PATCH "/applications/$app_uuid/envs/bulk" "$(printf '%s' "$changes" | jq -c '{data: .}')"
  ok "$(printf '%s' "$changes" | jq -r 'map(.key) | join(", ")') set"
  # The seeded accounts: one admin on a single site, the platform's and the tenant's otherwise.
  accounts="admin and tenantadmin"
  if [ "$site_mode" = single ]; then accounts=admin; fi
  if [ -n "$seed_password" ]; then
    save_app_password "$app" "$url" "$accounts" "$seed_password"
  fi

  step "Deploying (the first build takes several minutes)"
  # POST in current Coolify releases, GET in older ones.
  api POST "/deploy?uuid=$app_uuid&force=false" '{}'
  case $API_STATUS in 404 | 405) api_must GET "/deploy?uuid=$app_uuid&force=false" ;; esac
  api_ok || die "Coolify API POST /deploy answered $API_STATUS: $API_BODY"
  deployment=$(printf '%s' "$API_BODY" | jq -r '.deployments[0].deployment_uuid // empty')
  [ -n "$deployment" ] || die "Coolify did not start a deployment: $API_BODY"
  last=""
  i=0
  while :; do
    api GET "/deployments/$deployment"
    status=$(printf '%s' "$API_BODY" | jq -r '.status // "unknown"' 2>/dev/null || echo unknown)
    [ "$status" = "$last" ] || say "  $status"
    last=$status
    case $status in
      finished) break ;;
      failed | cancelled*)
        say "Last lines of the deployment log:"
        printf '%s' "$API_BODY" | jq -r '.logs | fromjson | map(select(.hidden != true)) | .[-40:][] | .output' 2>/dev/null || true
        die "deployment $status (full log in the dashboard)"
        ;;
    esac
    i=$((i + 1))
    [ "$i" -le 360 ] || die "deployment still '$status' after an hour"
    sleep 10
  done

  step "Waiting for $url"
  # Through this server's own proxy, so a DNS record that has not spread yet does not matter.
  i=0
  until curl -fsS --max-time 10 --resolve "$platform_host:443:127.0.0.1" "$url/health" >/dev/null 2>&1; do
    i=$((i + 1))
    if [ "$i" -gt 30 ]; then
      if curl -fsSk --max-time 10 --resolve "$platform_host:443:127.0.0.1" "$url/health" >/dev/null 2>&1; then
        warn "the app answers, but its certificate is not valid yet: check that $platform_host points at this server"
        break
      fi
      die "$url/health does not answer; check the application's logs in the dashboard"
    fi
    sleep 10
  done

  # A host no tenant holds still reaches the app through the tenants' router; -k because without a
  # DNS provider Traefik serves its default certificate there.
  if [ "$site_mode" != single ] && [ -f "$PROXY_DIR/dynamic/efn-$app.yaml" ]; then
    probe="efn-check-$(rand_alnum 8 | tr 'A-Z' 'a-z').$domain"
    i=0
    until curl -fsSk --max-time 10 --resolve "$probe:443:127.0.0.1" "https://$probe/health" >/dev/null 2>&1; do
      i=$((i + 1))
      if [ "$i" -gt 6 ]; then
        warn "tenant subdomains do not reach the app: https://$probe/health does not answer through Traefik (docker logs coolify-proxy)"
        break
      fi
      sleep 5
    done
    [ "$i" -gt 6 ] || ok "tenant subdomains reach the app"
  fi

  final_message "$app" "$url" "$site_mode" "$backup_bucket"
  result "$(jq -cn --arg u "$url" '{url: $u}')"
}

# --- phases --------------------------------------------------------------------------------

main() {
  PHASE=${1:-}
  if [ $# -gt 0 ]; then shift; fi
  # KEY=value arguments become ARG_KEY variables. deploy-vps.mjs quotes each one, so values arrive
  # intact; the key is checked before it reaches eval.
  for arg in "$@"; do
    key=${arg%%=*}
    case $key in
      "$arg" | "" | *[!A-Za-z0-9_]*) die "bad argument $key" ;;
    esac
    eval "ARG_$key=\${arg#*=}"
  done

  [ "$(id -u)" -eq 0 ] || die "this script must run as root (deploy-vps.mjs runs it through sudo)"
  umask 077
  mkdir -p "$STATE_DIR"
  WORK=$(mktemp -d)
  trap 'rm -rf "$WORK"' EXIT INT TERM

  case $PHASE in
    check) preflight ;;
    prepare)
      preflight
      install_packages
      add_swap
      open_firewall
      # Before the installer, so the dashboard is never open; again after it, once Docker runs.
      close_dashboard
      install_coolify
      close_dashboard
      ensure_token
      probe_source
      ;;
    deploy) deploy ;;
    *) die "usage: remote.sh check|prepare|deploy [KEY=value ...]" ;;
  esac

  # deploy-vps.mjs uploads this file for one run; the last phase removes it.
  if [ "$(arg CLEANUP)" = 1 ]; then rm -f "$0"; fi
  exit 0
}

# The tests source this file for its functions, with EFN_SOURCE_ONLY=1.
if [ "${EFN_SOURCE_ONLY:-}" != 1 ]; then main "$@"; fi
