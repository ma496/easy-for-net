import test from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import {
  appNameFor,
  backupS3,
  checkDomainDns,
  composeShape,
  dashboardMessage,
  dashboardTunnel,
  dnsChallenge,
  godaddyCredentials,
  isValidDomain,
  isValidLabel,
  parseDeployArgs,
  parseResults,
  platformHost,
  randomLabel,
  readDotenvValues,
  remoteCommand,
  repoUrls,
  shellQuote,
  SITE_SINGLE,
  SITE_TENANTS,
  siteModeOf,
  wildcardRecordName,
  zoneCandidates,
} from "../lib/deploy-vps.mjs";
import { REPO_ROOT } from "../lib/project-config.mjs";

// --- arguments -----------------------------------------------------------------------------

test("options take a value in either form, and flags take none", () => {
  const { options, flags, errors } = parseDeployArgs(["--host", "203.0.113.10", "--domain=app.example.com", "--check"]);
  assert.deepEqual(options, { host: "203.0.113.10", domain: "app.example.com" });
  assert.deepEqual(flags, { check: true });
  assert.deepEqual(errors, []);
});

test("--www is a flag of its own", () => {
  const { options, flags, errors } = parseDeployArgs(["--domain", "example.com", "--www"]);
  assert.deepEqual(options, { domain: "example.com" });
  assert.deepEqual(flags, { www: true });
  assert.deepEqual(errors, []);
});

test("a misspelt option is an error, never silently ignored", () => {
  assert.deepEqual(parseDeployArgs(["--domian", "x.com"]).errors, ["unknown option: --domian", "unexpected argument: x.com"]);
});

test("an option missing its value does not swallow the next option", () => {
  const { options, flags, errors } = parseDeployArgs(["--host", "--check"]);
  assert.equal(options.host, undefined);
  assert.equal(flags.check, true);
  assert.deepEqual(errors, ["--host needs a value"]);
  assert.deepEqual(parseDeployArgs(["--domain"]).errors, ["--domain needs a value"]);
});

// --- names ---------------------------------------------------------------------------------

test("a domain is a dotted host name a certificate can be issued for", () => {
  assert.equal(isValidDomain("demo.easyfornet.com"), true);
  assert.equal(isValidDomain("easyfornet.com"), true);
  assert.equal(isValidDomain("localhost"), false);
  assert.equal(isValidDomain("203.0.113.10"), false);
  assert.equal(isValidDomain("https://app.example.com"), false);
  assert.equal(isValidDomain("-bad.example.com"), false);
  assert.equal(isValidDomain(undefined), false);
});

test("each domain gets its own application name, so apps on one server never collide", () => {
  assert.equal(appNameFor("demo.easyfornet.com"), "demo-easyfornet-com");
  assert.equal(appNameFor("easyfornet.com"), "easyfornet-com");
  assert.equal(appNameFor("Shop.Example.co.uk"), "shop-example-co-uk");
});

// --- repositories --------------------------------------------------------------------------

test("an SSH alias remote resolves to the real host's HTTPS and SSH URLs", () => {
  const urls = repoUrls("git@github-personal:ma496/easy-for-net.git", (alias) => (alias === "github-personal" ? "github.com" : alias));
  assert.deepEqual(urls, {
    host: "github.com",
    slug: "ma496/easy-for-net",
    https: "https://github.com/ma496/easy-for-net",
    ssh: "git@github.com:ma496/easy-for-net.git",
  });
});

test("HTTPS and ssh:// remotes give the same pair, and a real host is not re-resolved", () => {
  const never = () => assert.fail("a host with a dot is not an alias");
  for (const remote of ["https://github.com/acme/shop.git", "https://github.com/acme/shop", "ssh://git@github.com/acme/shop.git"]) {
    assert.equal(repoUrls(remote, never).https, "https://github.com/acme/shop");
    assert.equal(repoUrls(remote, never).ssh, "git@github.com:acme/shop.git");
  }
  assert.equal(repoUrls("not a url"), null);
});

// --- the remote command line ---------------------------------------------------------------

test("shell quoting survives spaces, quotes and shell syntax", () => {
  assert.equal(shellQuote("plain"), "'plain'");
  assert.equal(shellQuote("it's $(here)"), `'it'\\''s $(here)'`);
});

test("a phase runs as root directly, through sudo otherwise, with empty values left out", () => {
  const command = remoteCommand("deploy", { APP_NAME: "demo-easyfornet-com", KEY_UUID: undefined, BRANCH: "", CLEANUP: 1 });
  assert.equal(
    command,
    `if [ "$(id -u)" -eq 0 ]; then sh .efn-deploy-vps.sh deploy 'APP_NAME=demo-easyfornet-com' 'CLEANUP=1'; ` +
      `else sudo sh .efn-deploy-vps.sh deploy 'APP_NAME=demo-easyfornet-com' 'CLEANUP=1'; fi`,
  );
});

test("results are read from their marker lines, across terminal line endings", () => {
  const output = 'Checking...\r\nEFN_RESULT {"visibility":"public"}\r\nmentions EFN_RESULT in prose\r\nEFN_RESULT {"url":"https://x.com"}\r\n';
  assert.deepEqual(parseResults(output), [{ visibility: "public" }, { url: "https://x.com" }]);
});

// --- the compose files ---------------------------------------------------------------------

// The deployment files come in two shapes: the shared root ones (multi-tenant in the template
// repository, whatever the template's overlay made them in a generated project) and, in the
// template repository, the user-facing template's overlay, which replaces them in its projects
// with a single-domain stack. Each set present is held to the rules of its own shape.
const OVERLAY = join(REPO_ROOT, "src", "user-facing", "overlay");
const readIn = (dir, ...path) => readFileSync(join(dir, ...path), "utf8").replace(/\r\n/g, "\n");
const SHAPES = [
  { name: "the root files", dir: REPO_ROOT },
  ...(existsSync(OVERLAY) ? [{ name: "the user-facing overlay", dir: OVERLAY }] : []),
].map((shape) => ({ ...shape, mode: siteModeOf(readIn(shape.dir, "docker-compose.coolify.yml")) }));

test("the deployment's shape is read from whether its stack hands the API a tenant template", () => {
  assert.equal(siteModeOf("      Web__TenantOriginTemplate: ${TENANT_URL_TEMPLATE:?set TENANT_URL_TEMPLATE}\n"), SITE_TENANTS);
  assert.equal(siteModeOf("      Web__DefaultDomain: ${PUBLIC_URL:?set PUBLIC_URL}\n"), SITE_SINGLE);
  // An escaped dollar is the container's own shell, and a longer name is another variable.
  assert.equal(siteModeOf("test: $${TENANT_URL_TEMPLATE}\n"), SITE_SINGLE);
  assert.equal(siteModeOf("${TENANT_URL_TEMPLATES}\n"), SITE_SINGLE);
  assert.equal(siteModeOf(undefined), SITE_SINGLE);
  if (existsSync(OVERLAY)) assert.equal(SHAPES[1].mode, SITE_SINGLE, "the user-facing overlay serves one domain");
});

for (const { name, dir, mode } of SHAPES) {
  const tenants = mode === SITE_TENANTS;

  test(`${name}: the Coolify stack runs the same services and reads the same values as the production one`, () => {
    const prod = composeShape(readIn(dir, "docker-compose.prod.yml"));
    const coolify = composeShape(readIn(dir, "docker-compose.coolify.yml"));
    assert.deepEqual(coolify.services, prod.services);
    // Coolify names the stack itself, and its proxy serves whatever host Traefik routes to it.
    const prodOnly = new Set(["PROD_PROJECT_NAME", "DOMAIN", "PLATFORM_SUBDOMAIN"]);
    // The Traefik service the tenants' router sends tenant hosts to (Caddy routes them in production).
    const coolifyOnly = new Set(["TENANTS_SERVICE"]);
    assert.deepEqual(coolify.variables.filter((v) => !coolifyOnly.has(v)), prod.variables.filter((v) => !prodOnly.has(v)));
  });

  test(`${name}: the stacks build the generated layout's API and web app`, () => {
    for (const file of ["docker-compose.prod.yml", "docker-compose.coolify.yml"]) {
      const text = readIn(dir, file);
      assert.match(text, /^ {6}context: \.\/src\/backend$/m, file);
      assert.match(text, /^ {6}context: \.\/src\/frontend\/web$/m, file);
    }
  });

  test(`${name}: both compose files hand the API a JWT issuer and audience, the public URL unless set`, () => {
    for (const file of ["docker-compose.prod.yml", "docker-compose.coolify.yml"]) {
      const text = readIn(dir, file);
      assert.match(text, /^ {6}Auth__Jwt__Issuer: \$\{JWT_ISSUER:-\$\{PUBLIC_URL:\?set PUBLIC_URL\}\}$/m, file);
      assert.match(text, /^ {6}Auth__Jwt__Audience: \$\{JWT_AUDIENCE:-\$\{PUBLIC_URL:\?set PUBLIC_URL\}\}$/m, file);
    }
    const values = Object.fromEntries([...readIn(dir, ".env.docker.example").matchAll(/^([A-Z_][A-Z0-9_]*)=(.*)$/gm)].map((m) => [m[1], m[2].trim()]));
    assert.equal(values.JWT_ISSUER, "");
    assert.equal(values.JWT_AUDIENCE, "");
  });

  test(`${name}: .env.docker.example fills every value the production stack requires`, () => {
    const example = readIn(dir, ".env.docker.example");
    const values = Object.fromEntries([...example.matchAll(/^([A-Z_][A-Z0-9_]*)=(.*)$/gm)].map((m) => [m[1], m[2].trim()]));
    const prod = readIn(dir, "docker-compose.prod.yml");
    for (const [, variable] of prod.matchAll(/\$\{([A-Z_][A-Z0-9_]*):\?/g)) assert.ok(variable in values, `${variable} is missing`);
    assert.equal(values.DOMAIN, "example.com");
    if (tenants) {
      assert.equal(values.PLATFORM_SUBDOMAIN, "app");
      assert.equal(values.PUBLIC_URL, `https://${platformHost(values.DOMAIN, values.PLATFORM_SUBDOMAIN)}`);
      assert.equal(values.TENANT_URL_TEMPLATE, `https://{tenant}.${values.DOMAIN}`);
    } else {
      // The generator tells the shapes apart by this line too (CreateProjectGenerator.WriteDockerEnvAsync).
      assert.equal(values.PUBLIC_URL, `https://${values.DOMAIN}`);
      for (const variable of ["PLATFORM_SUBDOMAIN", "TENANT_URL_TEMPLATE", "TENANTS_SERVICE"]) assert.ok(!(variable in values), `${variable} is set`);
    }
  });

  test(`${name}: the Coolify Caddyfile answers whatever host Traefik forwards, with the one-origin routes`, () => {
    const caddyfile = readIn(dir, "docker", "Caddyfile.coolify");
    assert.match(caddyfile, /^:80 \{/m);
    assert.match(caddyfile, /@api path \/api\/\* \/hubs\/\* \/hangfire \/hangfire\/\* \/health\n\s*handle @api \{\s*reverse_proxy api:8080\s*\}/);
    assert.match(caddyfile, /handle \{\s*reverse_proxy web:3000\s*\}/);
    assertSecurityHeaders(caddyBlocks(caddyfile)[":80"], "the Coolify site");
  });

  if (tenants) {
    test(`${name}: the tenants' router reaches the proxy through the service its label defines, never a container name`, () => {
      const compose = readIn(dir, "docker-compose.coolify.yml");
      assert.match(compose, /^ {6}- traefik\.http\.services\.\$\{TENANTS_SERVICE:\?set TENANTS_SERVICE\}\.loadbalancer\.server\.port=80$/m);
    });

    test(`${name}: both compose files hand the API the tenant template beside the platform origin`, () => {
      for (const file of ["docker-compose.prod.yml", "docker-compose.coolify.yml"]) {
        const text = readIn(dir, file);
        assert.match(text, /^ {6}Web__DefaultDomain: \$\{PUBLIC_URL:\?set PUBLIC_URL\}$/m, file);
        assert.match(text, /^ {6}Web__TenantOriginTemplate: \$\{TENANT_URL_TEMPLATE:\?set TENANT_URL_TEMPLATE\}$/m, file);
      }
    });

    test(`${name}: Caddy serves the platform and every tenant subdomain with the same routes`, () => {
      const blocks = caddyBlocks(readIn(dir, "docker", "Caddyfile"));
      // The platform's site is named by PLATFORM_SUBDOMAIN, app when the environment leaves it unset.
      assert.ok(blocks["{$PLATFORM_SUBDOMAIN:app}.{$DOMAIN}"], "the platform's site block");
      assert.match(blocks[""] ?? "", /on_demand_tls \{\s*ask http:\/\/api:8080\/api\/tenants\/tls-allowed\s*\}/);
      const routes = blocks["(app_routes)"];
      assert.match(routes, /@api path \/api\/\* \/hubs\/\* \/hangfire \/hangfire\/\* \/health\n\s*handle @api \{\s*reverse_proxy api:8080\s*\}/);
      assert.match(routes, /handle \{\s*reverse_proxy web:3000\s*\}/);
      assert.match(blocks["{$PLATFORM_SUBDOMAIN:app}.{$DOMAIN}"], /import app_routes/);
      // Without force_automate Caddy leaves the platform host to the wildcard site, whose certificates
      // are on demand, and never obtains one for it.
      assert.match(blocks["{$PLATFORM_SUBDOMAIN:app}.{$DOMAIN}"], /^\ttls force_automate$/m);
      assert.doesNotMatch(blocks["{$PLATFORM_SUBDOMAIN:app}.{$DOMAIN}"], /on_demand/);
      assert.match(blocks["*.{$DOMAIN}"], /tls \{\s*on_demand\s*\}/);
      assert.match(blocks["*.{$DOMAIN}"], /import app_routes/);
      // Both sites import the routes, so the headers set there reach every response.
      assertSecurityHeaders(routes, "app_routes");
    });
  } else {
    test(`${name}: the single-domain stacks seed one administrator and name no tenant`, () => {
      for (const file of ["docker-compose.prod.yml", "docker-compose.coolify.yml"]) {
        const text = readIn(dir, file);
        assert.match(text, /^ {6}Seed__AdminPassword: \$\{SEED_ADMIN_PASSWORD:\?set SEED_ADMIN_PASSWORD\}$/m, file);
        assert.match(text, /^ {6}Web__DefaultDomain: \$\{PUBLIC_URL:\?set PUBLIC_URL\}$/m, file);
        assert.match(text, /^ {6}Web__Domains__0: \$\{PUBLIC_URL\}$/m, file);
        assert.doesNotMatch(text, /TenantOriginTemplate|TENANT|PLATFORM_SUBDOMAIN|PlatformAdmin|TenantAdmin|traefik\./, file);
      }
    });

    test(`${name}: Caddy serves the site at the domain and redirects www to it, with no on-demand certificates`, () => {
      const caddyfile = readIn(dir, "docker", "Caddyfile");
      const blocks = caddyBlocks(caddyfile);
      assert.deepEqual(Object.keys(blocks).sort(), ["(security_headers)", "www.{$DOMAIN}", "{$DOMAIN}"].sort());
      assertSecurityHeaders(blocks["(security_headers)"], "the security_headers snippet");
      for (const site of ["{$DOMAIN}", "www.{$DOMAIN}"]) assert.match(blocks[site], /^\s*import security_headers$/m, site);
      assert.match(blocks["{$DOMAIN}"], /@api path \/api\/\* \/hubs\/\* \/hangfire \/hangfire\/\* \/health\n\s*handle @api \{\s*reverse_proxy api:8080\s*\}/);
      assert.match(blocks["{$DOMAIN}"], /handle \{\s*reverse_proxy web:3000\s*\}/);
      // www does nothing but redirect, with the same headers.
      assert.deepEqual(
        blocks["www.{$DOMAIN}"].split("\n").map((line) => line.trim()).filter(Boolean),
        ["import security_headers", "redir https://{$DOMAIN}{uri} permanent"],
      );
      assert.doesNotMatch(caddyfile, /on_demand|tls-allowed|\*\./);
      // Behind Coolify, a www host Traefik forwards is redirected the same way.
      assert.match(readIn(dir, "docker", "Caddyfile.coolify"), /@www header_regexp www Host \^www\\\.\(\.\+\)\$\n\s*redir @www https:\/\/\{re\.www\.1\}\{uri\} permanent/);
    });
  }
}

test("the compose shape skips escaped dollars and nested keys", () => {
  const shape = composeShape("services:\n  db:\n    environment:\n      A: ${A:?x}\n    test: $${B}\nvolumes:\n  data:\n");
  assert.deepEqual(shape, { services: ["db"], variables: ["A"] });
});

// --- the Caddyfile -------------------------------------------------------------------------

/**
 * A Caddyfile block sends the security headers on every response and drops Server and X-Powered-By.
 * Deleting a field is what defers the header block to when the response is written, so the values set
 * replace an upstream's and the deletions reach headers the upstream (or Caddy itself) added.
 */
function assertSecurityHeaders(block, where) {
  assert.ok(block, `${where} exists`);
  const header = block.match(/^\s*header \{\n([\s\S]*?)^\s*\}$/m)?.[1];
  assert.ok(header, `${where} has a header block`);
  const lines = header.split("\n").map((line) => line.trim()).filter(Boolean);
  for (const expected of [
    "X-Content-Type-Options nosniff",
    "Referrer-Policy strict-origin-when-cross-origin",
    "X-Frame-Options DENY",
    'Strict-Transport-Security "max-age=31536000; includeSubDomains"',
    "-Server",
    "-X-Powered-By",
  ]) {
    assert.ok(lines.includes(expected), `${where} sends ${expected}`);
  }
  const permissions = lines.find((line) => line.startsWith("Permissions-Policy "));
  assert.ok(permissions, `${where} sends a Permissions-Policy`);
  for (const feature of ["camera", "microphone", "geolocation", "payment", "usb"]) {
    assert.match(permissions, new RegExp(`\\b${feature}=\\(\\)`), `${where} turns off ${feature}`);
  }
}

/**
 * A Caddyfile's top-level blocks: a name (none for the global options; one may open with a
 * `{$VAR}` placeholder) at column 0 and `{`, up to `}` at column 0.
 */
function caddyBlocks(caddyfile) {
  return Object.fromEntries([...caddyfile.matchAll(/^((?:\{\$|[^\s{#])[^\n]*?)?\s*\{\n([\s\S]*?)^\}/gm)].map((m) => [m[1] ?? "", m[2]]));
}

test("the tenants' router is named by the service the proxy's label defines, and the label escaping is off", () => {
  const script = readFileSync(join(REPO_ROOT, "scripts", "deploy", "vps", "remote.sh"), "utf8").replace(/\r\n/g, "\n");
  assert.match(script, /tenants_service\(\) \{ printf 'efn-%s-tenants' "\$1"; \}/);
  assert.match(script, /set_env TENANTS_SERVICE "\$\(tenants_service "\$app"\)"/);
  assert.match(script, /service="\$\(tenants_service "\$1"\)@docker"/);
  // Coolify escapes $ in labels unless told not to, which would leave the variable unfilled.
  assert.match(script, /'\{"is_container_label_escape_enabled": false\}'/);
  // Coolify suffixes the container name with each deployment's timestamp.
  assert.doesNotMatch(script, /http:\/\/proxy-/);
});

test("the server script attaches the platform host and the wildcard, and sets the tenant template", () => {
  const script = readFileSync(join(REPO_ROOT, "scripts", "deploy", "vps", "remote.sh"), "utf8").replace(/\r\n/g, "\n");
  assert.match(script, /platform_subdomain=\$\{platform_subdomain:-app\}/);
  assert.match(script, /platform_host="\$platform_subdomain\.\$domain"\n\s*url="https:\/\/\$platform_host"/);
  assert.match(script, /--resolve "\$platform_host:443:127\.0\.0\.1"/);
  assert.doesNotMatch(script, /app\.\$domain/);
  assert.match(script, /\$url:80,https:\/\/\*\.\$domain:80/);
  assert.match(script, /set_env TENANT_URL_TEMPLATE "\$tenant_template"/);
  assert.match(script, /tenant_template="https:\/\/\{tenant\}\.\$domain"/);
  // The token file is deleted as soon as it is read.
  assert.match(script, /dns_token=\$\(cat "\$token_file"[^\n]*\n\s*rm -f "\$token_file"/);
  // Every line that reads the token sets it, checks it, or hands it to dns_challenge: none prints it.
  for (const line of script.split("\n").filter((l) => /\$\{?dns_token\b/.test(l))) {
    assert.match(line, /^\s*(dns_token=|if \[ -n "\$dns_provider" \] && \{|if \[ -n "\$dns_provider" \]; then dns_challenge )/, line);
  }
  // Inside dns_challenge the token ($3) is only written into the root-only env file.
  const start = script.indexOf("dns_challenge() {");
  const challenge = script.slice(start, script.indexOf("\n}\n", start));
  assert.deepEqual(challenge.split("\n").filter((l) => l.includes('"$3"')), [String.raw`  printf '%s\n' "$3" >"$env_file"`]);
});

test("a single site is the domain itself: no tenant template, router, wildcard or DNS-01", () => {
  const script = readFileSync(join(REPO_ROOT, "scripts", "deploy", "vps", "remote.sh"), "utf8").replace(/\r\n/g, "\n");
  assert.match(script, /if \[ "\$site_mode" = single \]; then\n\s*platform_host=\$domain\n\s*url="https:\/\/\$domain"\n\s*fi/);
  assert.match(script, /site_domains="\$url:80,https:\/\/www\.\$domain:80"/);
  assert.match(script, /if \[ "\$site_mode" = single \] && \[ -n "\$dns_provider" \]; then\n\s*die /);
  // The tenant template and the tenants' service are set only outside single mode.
  assert.match(script, /if \[ "\$site_mode" != single \]; then\n\s*set_env TENANT_URL_TEMPLATE "\$tenant_template"\n\s*set_env TENANTS_SERVICE /);
  // The label escaping, the wildcard domain, the DNS challenge and the tenants' router sit in the
  // branch a single site never takes.
  const start = script.indexOf('  if [ "$site_mode" = single ]; then\n    # The domain is set');
  const end = script.indexOf('    tenant_router "$app" "$domain" "$wildcard_via"\n  fi\n', start);
  assert.ok(start > 0 && end > start, "the single/tenants branch around the domains");
  const branch = script.slice(start, end);
  const split = branch.indexOf("\n  else\n");
  assert.ok(split > 0);
  for (const tenantOnly of ["is_container_label_escape_enabled", "all_domains", "dns_challenge", "wildcard_via"]) {
    assert.ok(!branch.slice(0, split).includes(tenantOnly), tenantOnly);
    assert.ok(branch.slice(split).includes(tenantOnly), tenantOnly);
  }
  assert.match(script, /if \[ "\$site_mode" != single \] && \[ -f "\$PROXY_DIR\/dynamic\/efn-\$app\.yaml" \]; then/);
});

test("the deploy phase is told the single shape only for a single site, so a multi-tenant command line is unchanged", () => {
  const values = (single) => ({ APP_NAME: "a", SITE_MODE: single ? SITE_SINGLE : undefined, WWW: single ? 1 : undefined });
  assert.doesNotMatch(remoteCommand("deploy", values(false)), /SITE_MODE|WWW/);
  assert.match(remoteCommand("deploy", values(true)), /'SITE_MODE=single' 'WWW=1'/);
});

// --- tenant subdomains and DNS -------------------------------------------------------------

test("the DNS flags take values and are known options", () => {
  const { options, errors } = parseDeployArgs(["--dns-provider", "cloudflare", "--dns-token=abc123"]);
  assert.deepEqual(options, { "dns-provider": "cloudflare", "dns-token": "abc123" });
  assert.deepEqual(errors, []);
  assert.deepEqual(parseDeployArgs(["--dns-token"]).errors, ["--dns-token needs a value"]);
});

test("the platform is app.<domain> unless another subdomain is named", () => {
  assert.equal(platformHost("Example.com"), "app.example.com");
  assert.equal(platformHost("easyfornet.com", "Demo"), "demo.easyfornet.com");
  assert.equal(platformHost("example.com", undefined), "app.example.com");
});

test("--platform-subdomain takes a value and must be one DNS label", () => {
  const { options, errors } = parseDeployArgs(["--domain", "easyfornet.com", "--platform-subdomain=demo"]);
  assert.deepEqual(options, { domain: "easyfornet.com", "platform-subdomain": "demo" });
  assert.deepEqual(errors, []);
  assert.deepEqual(parseDeployArgs(["--platform-subdomain"]).errors, ["--platform-subdomain needs a value"]);
  for (const label of ["app", "demo", "Demo", "my-app", "a", "x1"]) assert.ok(isValidLabel(label), label);
  for (const label of ["", "a.b", "-app", "app-", "my_app", "*", "a".repeat(64), undefined]) assert.ok(!isValidLabel(label), String(label));
});

test("no DNS flags means HTTP-01 only, and one without the other is an error", () => {
  assert.deepEqual(dnsChallenge(undefined, undefined), {});
  assert.match(dnsChallenge("cloudflare", undefined).error, /--dns-provider needs a token: EFN_DNS_TOKEN/);
  assert.match(dnsChallenge(undefined, "secret-token").error, /--dns-token needs --dns-provider/);
});

test("a known provider puts the token in its lego variable", () => {
  assert.deepEqual(dnsChallenge("Cloudflare", "abc123"), { provider: "cloudflare", envNames: ["CF_DNS_API_TOKEN"], env: "CF_DNS_API_TOKEN=abc123" });
  assert.deepEqual(dnsChallenge("digitalocean", "dop_v1_x"), { provider: "digitalocean", envNames: ["DO_AUTH_TOKEN"], env: "DO_AUTH_TOKEN=dop_v1_x" });
});

test("a provider reading several variables takes their values joined by colons, in order", () => {
  assert.deepEqual(dnsChallenge("godaddy", "key_1:secret_2"), {
    provider: "godaddy",
    envNames: ["GODADDY_API_KEY", "GODADDY_API_SECRET", "GODADDY_PROPAGATION_TIMEOUT", "GODADDY_POLLING_INTERVAL"],
    env: "GODADDY_API_KEY=key_1\nGODADDY_API_SECRET=secret_2\nGODADDY_PROPAGATION_TIMEOUT=1200\nGODADDY_POLLING_INTERVAL=30",
  });
  // A setting the token names wins over the provider's default.
  assert.equal(
    dnsChallenge("godaddy", "GODADDY_API_KEY=k,GODADDY_API_SECRET=s,GODADDY_PROPAGATION_TIMEOUT=600").env,
    "GODADDY_API_KEY=k\nGODADDY_API_SECRET=s\nGODADDY_PROPAGATION_TIMEOUT=600\nGODADDY_POLLING_INTERVAL=30",
  );
  const short = dnsChallenge("godaddy", "only-the-key");
  assert.match(short.error, /GODADDY_API_KEY, GODADDY_API_SECRET/);
  assert.doesNotMatch(short.error, /only-the-key/);
  assert.match(dnsChallenge("godaddy", "key:").error, /empty value/);
});

test("readDotenvValues returns only the named variables, unquoted and without comments", () => {
  const text = [
    "UNRELATED=nope",
    "export GODADDY_API_KEY=key_1\r",
    'GODADDY_API_SECRET="se cret#1" # trailing',
    "",
  ].join("\n");
  assert.deepEqual(readDotenvValues(text, ["GODADDY_API_KEY", "GODADDY_API_SECRET"]), {
    GODADDY_API_KEY: "key_1",
    GODADDY_API_SECRET: "se cret#1",
  });
  assert.deepEqual(readDotenvValues("GODADDY_API_KEY='k'", ["GODADDY_API_KEY"]), { GODADDY_API_KEY: "k" });
  assert.deepEqual(readDotenvValues("GODADDY_API_KEY=k # note", ["GODADDY_API_KEY"]), { GODADDY_API_KEY: "k" });
  assert.deepEqual(readDotenvValues("", ["GODADDY_API_KEY"]), {});
});

test("the zone of a domain is looked up longest first, and the wildcard is named inside it", () => {
  assert.deepEqual(zoneCandidates("example.com"), ["example.com"]);
  assert.deepEqual(zoneCandidates("biz.Example.co.uk"), ["biz.example.co.uk", "example.co.uk", "co.uk"]);
  assert.equal(wildcardRecordName("example.com", "example.com"), "*");
  assert.equal(wildcardRecordName("biz.example.com", "example.com"), "*.biz");
  assert.equal(wildcardRecordName("a.biz.example.com", "example.com"), "*.a.biz");
  assert.throws(() => wildcardRecordName("example.org", "example.com"));
  assert.throws(() => wildcardRecordName("notexample.com", "example.com"));
});

test("GoDaddy credentials come from the flags, then the environment, then .env, and are one pair", () => {
  const given = { "godaddy-key": "fk", "godaddy-secret": "fs" };
  const env = { GODADDY_API_KEY: "ek", GODADDY_API_SECRET: "es" };
  const dotenv = { GODADDY_API_KEY: "dk", GODADDY_API_SECRET: "ds" };
  assert.deepEqual(godaddyCredentials({ given, env, dotenv }), { key: "fk", secret: "fs" });
  assert.deepEqual(godaddyCredentials({ env, dotenv }), { key: "ek", secret: "es" });
  assert.deepEqual(godaddyCredentials({ dotenv }), { key: "dk", secret: "ds" });
  assert.deepEqual(godaddyCredentials({}), {});
  assert.match(godaddyCredentials({ given: { "godaddy-key": "k" } }).error, /both --godaddy-key and --godaddy-secret/);
  // A KEY:SECRET token for the godaddy provider is the last source; another provider's is not.
  assert.deepEqual(godaddyCredentials({ dnsProvider: "GoDaddy", dnsToken: "k:s" }), { key: "k", secret: "s" });
  assert.deepEqual(godaddyCredentials({ dnsProvider: "cloudflare", dnsToken: "k:s" }), {});
});

test("the GoDaddy flags are known options that take values", () => {
  const { options, errors } = parseDeployArgs(["--godaddy-key", "k", "--godaddy-secret=s"]);
  assert.deepEqual(options, { "godaddy-key": "k", "godaddy-secret": "s" });
  assert.deepEqual(errors, []);
  assert.deepEqual(parseDeployArgs(["--godaddy-key"]).errors, ["--godaddy-key needs a value"]);
});

test("any other provider names its variables in the token, and an error never quotes the token", () => {
  assert.deepEqual(dnsChallenge("ovh", "OVH_APPLICATION_KEY=k=1"), { provider: "ovh", envNames: ["OVH_APPLICATION_KEY"], env: "OVH_APPLICATION_KEY=k=1" });
  assert.deepEqual(dnsChallenge("ovh", "OVH_APPLICATION_KEY=a,b,OVH_APPLICATION_SECRET=c"), {
    provider: "ovh",
    envNames: ["OVH_APPLICATION_KEY", "OVH_APPLICATION_SECRET"],
    env: "OVH_APPLICATION_KEY=a,b\nOVH_APPLICATION_SECRET=c",
  });
  const unknown = dnsChallenge("route53", "super-secret-value");
  assert.match(unknown.error, /VARIABLE=token/);
  assert.doesNotMatch(unknown.error, /super-secret-value/);
  assert.match(dnsChallenge("cloud flare", "x").error, /not a lego provider name/);
  const quoted = dnsChallenge("cloudflare", "abc'; rm -rf /");
  assert.match(quoted.error, /space, a quote/);
  assert.doesNotMatch(quoted.error, /rm -rf/);
});

test("a random label is a valid DNS label that differs between runs", () => {
  assert.match(randomLabel(), /^efn-check-[a-z0-9]{8}$/);
  assert.equal(randomLabel(() => 0), "efn-check-00000000");
  assert.notEqual(randomLabel(() => 0.1), randomLabel(() => 0.2));
});

test("the DNS check probes app.<domain> and the wildcard through a random label", async () => {
  const asked = [];
  const records = { "app.example.com": ["203.0.113.10"], "efn-check-abc.example.com": ["203.0.113.10"] };
  const resolve = async (name) => {
    asked.push(name);
    if (!records[name]) throw Object.assign(new Error("not found"), { code: "ENOTFOUND" });
    return records[name];
  };
  const result = await checkDomainDns({ domain: "example.com", serverAddresses: ["203.0.113.10"], resolve, label: "efn-check-abc" });
  assert.deepEqual(result, { missing: [], elsewhere: [] });
  assert.deepEqual(asked.sort(), ["app.example.com", "efn-check-abc.example.com"]);
});

test("the DNS check probes the platform subdomain it is given", async () => {
  const asked = [];
  const resolve = async (name) => {
    asked.push(name);
    return ["203.0.113.10"];
  };
  const result = await checkDomainDns({ domain: "easyfornet.com", subdomain: "demo", serverAddresses: ["203.0.113.10"], resolve, label: "efn-check-abc" });
  assert.deepEqual(result, { missing: [], elsewhere: [] });
  assert.deepEqual(asked.sort(), ["demo.easyfornet.com", "efn-check-abc.easyfornet.com"]);
});

test("a missing wildcard record is reported as missing, so the deploy refuses", async () => {
  const resolve = async (name) => {
    if (name === "app.example.com") return ["203.0.113.10"];
    throw Object.assign(new Error("not found"), { code: "ENOTFOUND" });
  };
  const { missing, elsewhere } = await checkDomainDns({ domain: "example.com", serverAddresses: ["203.0.113.10"], resolve, label: "efn-check-x" });
  assert.deepEqual(missing, [{ record: "*.example.com", name: "efn-check-x.example.com" }]);
  assert.deepEqual(elsewhere, []);
});

test("records pointing at another address are a warning, not a refusal", async () => {
  const resolve = async () => ["198.51.100.7"];
  const { missing, elsewhere } = await checkDomainDns({ domain: "example.com", serverAddresses: ["203.0.113.10"], resolve, label: "efn-check-x" });
  assert.deepEqual(missing, []);
  assert.deepEqual(elsewhere.map((e) => e.record), ["app.example.com", "*.example.com"]);
  assert.deepEqual(elsewhere[1].addresses, ["198.51.100.7"]);
});

test("a single site's DNS check probes the domain itself, and www only when asked", async () => {
  const asked = [];
  const resolve = async (name) => {
    asked.push(name);
    return ["203.0.113.10"];
  };
  const base = { domain: "Example.com", serverAddresses: ["203.0.113.10"], resolve, label: "efn-check-abc", mode: SITE_SINGLE };
  assert.deepEqual(await checkDomainDns(base), { missing: [], elsewhere: [] });
  assert.deepEqual(asked, ["example.com"]);
  asked.length = 0;
  assert.deepEqual(await checkDomainDns({ ...base, www: true }), { missing: [], elsewhere: [] });
  assert.deepEqual(asked.sort(), ["example.com", "www.example.com"]);
});

test("a single site's missing record is reported, and never a wildcard", async () => {
  const resolve = async (name) => {
    if (name === "example.com") return ["198.51.100.7"];
    throw Object.assign(new Error("not found"), { code: "ENOTFOUND" });
  };
  const { missing, elsewhere } = await checkDomainDns({ domain: "example.com", serverAddresses: ["203.0.113.10"], resolve, mode: SITE_SINGLE, www: true });
  assert.deepEqual(missing, [{ record: "www.example.com", name: "www.example.com" }]);
  assert.deepEqual(elsewhere, [{ record: "example.com", name: "example.com", addresses: ["198.51.100.7"] }]);
});

// --- the dashboard tunnel ------------------------------------------------------------------

test("the tunnel names the SSH target, with the port only when it is not 22", () => {
  assert.equal(dashboardTunnel({ user: "root", host: "203.0.113.10", port: "22" }), "ssh -L 8000:localhost:8000 root@203.0.113.10");
  assert.equal(dashboardTunnel({ user: "deploy", host: "my-vps", port: 2222 }), "ssh -L 8000:localhost:8000 -p 2222 deploy@my-vps");
  assert.equal(
    dashboardTunnel({ user: "root", host: "h", port: "22", identity: "/home/a b/key" }),
    "ssh -L 8000:localhost:8000 -i '/home/a b/key' root@h",
  );
});

test("the final message gives the tunnel and the local URL, and no password", () => {
  const message = dashboardMessage({ user: "root", host: "203.0.113.10", port: "22", password: "not-shown" });
  assert.match(message, /ssh -L 8000:localhost:8000 root@203\.0\.113\.10/);
  assert.match(message, /http:\/\/localhost:8000/);
  assert.match(message, /closed to the outside/);
  assert.doesNotMatch(message, /203\.0\.113\.10:8000|not-shown/);
});

// --- remote.sh, sourced with the server's commands stubbed -----------------------------------

const REMOTE_SH = join(REPO_ROOT, "scripts", "deploy", "vps", "remote.sh");
const posix = { skip: process.platform === "win32" && "needs a POSIX shell" };

/**
 * Source remote.sh and run `body`, its STATE_DIR and WORK in a scratch folder. Each stub is an
 * executable first on PATH that records its arguments in `calls`, then runs the given shell.
 */
function remoteSh(body, stubs = {}) {
  const dir = mkdtempSync(join(tmpdir(), "efn-remote-"));
  try {
    const bin = join(dir, "bin");
    const state = join(dir, "state");
    const calls = join(dir, "calls");
    for (const d of [bin, state, join(dir, "work")]) mkdirSync(d);
    writeFileSync(calls, "");
    for (const [name, script] of Object.entries(stubs)) {
      writeFileSync(join(bin, name), `#!/bin/sh\nprintf '%s %s\\n' ${name} "$*" >>"${calls}"\n${script}\n`);
      chmodSync(join(bin, name), 0o755);
    }
    const setup = `. "${REMOTE_SH}"; STATE_DIR="${state}"; ADMIN_FILE="${state}/coolify-admin"; WORK="${join(dir, "work")}"`;
    const run = spawnSync("sh", ["-c", `${setup}\n${body}`], {
      encoding: "utf8",
      env: { ...process.env, EFN_SOURCE_ONLY: "1", PATH: `${bin}:${process.env.PATH}` },
    });
    const file = (name) => {
      const path = join(state, name);
      return existsSync(path) ? { text: readFileSync(path, "utf8"), mode: statSync(path).mode & 0o777 } : null;
    };
    return {
      status: run.status,
      output: `${run.stdout}${run.stderr}`,
      calls: readFileSync(calls, "utf8").split("\n").filter(Boolean),
      admin: file("coolify-admin"),
      app: file("shop.txt"),
    };
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

const DASHBOARD_PORTS = ["8000/tcp", "6001/tcp", "6002/tcp"];
const ACTIVE_UFW = '[ "$1" != status ] || echo "Status: active"';

test("ufw gets no dashboard port, and loses the ones an earlier run opened", posix, () => {
  const { status, calls } = remoteSh("ARG_SSH_PORT=2222; open_firewall", { ufw: ACTIVE_UFW });
  assert.equal(status, 0);
  assert.deepEqual(
    calls.filter((c) => c.startsWith("ufw allow")),
    ["2222/tcp", "80/tcp", "443/tcp", "443/udp"].map((p) => `ufw allow ${p}`),
  );
  assert.deepEqual(
    calls.filter((c) => c.startsWith("ufw delete")),
    DASHBOARD_PORTS.map((p) => `ufw delete allow ${p}`),
  );
});

test("firewalld gets no dashboard port, loses the earlier ones, then reloads", posix, () => {
  // A removal of a port that is not open must not stop the run.
  const { status, calls } = remoteSh("open_firewall", {
    ufw: "exit 0",
    "firewall-cmd": 'case "$*" in *--remove-port*) exit 1 ;; esac',
  });
  assert.equal(status, 0);
  assert.deepEqual(
    calls.filter((c) => c.includes("--add-port")).map((c) => c.split("=")[1]),
    ["22/tcp", "80/tcp", "443/tcp", "443/udp"],
  );
  assert.deepEqual(calls.filter((c) => c.includes("--remove-port")).map((c) => c.split("=")[1]), DASHBOARD_PORTS);
  assert.equal(calls.at(-1), "firewall-cmd --quiet --reload");
});

test("an SSH port that is one of the dashboard's stays open", posix, () => {
  const { calls } = remoteSh("ARG_SSH_PORT=8000; open_firewall", { ufw: ACTIVE_UFW });
  assert.ok(calls.includes("ufw allow 8000/tcp"));
  assert.ok(!calls.includes("ufw delete allow 8000/tcp"));
});

test("Coolify's password goes to a mode 600 file, never to the output or a command line", posix, () => {
  const { status, output, admin, calls } = remoteSh('ARG_EMAIL=a@example.com; printf old >"$ADMIN_FILE"; chmod 644 "$ADMIN_FILE"; create_root_user', {
    docker: 'case "$*" in *tinker*) echo EFN_YES ;; esac',
  });
  assert.equal(status, 0, output);
  const password = /^password: (\S+)$/m.exec(admin.text)[1];
  assert.equal(admin.mode, 0o600);
  assert.ok(!output.includes(password));
  assert.ok(!calls.join("\n").includes(password));
  assert.match(output, /sudo cat \S+coolify-admin/);
});

test("a refused Coolify account does not echo the password", posix, () => {
  const { status, output } = remoteSh("ARG_EMAIL=a@example.com; create_root_user", {
    docker: 'case "$*" in *db:seed*) echo "ERROR bad $ROOT_USER_PASSWORD"; echo "ERROR bad email" ;; esac',
  });
  assert.equal(status, 1);
  assert.match(output, /ERROR bad email/);
  assert.doesNotMatch(output, /_Aa1/);
});

test("the app's password is kept in a mode 600 file and the message only names the files", posix, () => {
  const { status, output, app, admin } = remoteSh(
    'save_app_password shop https://app.example.com admin Sup3rSecret_Aa1; echo "password: hunter2" | write_secret "$ADMIN_FILE"\n' +
      "final_message shop https://app.example.com tenants",
  );
  assert.equal(status, 0, output);
  assert.equal(app.mode, 0o600);
  assert.equal(admin.mode, 0o600);
  assert.match(app.text, /Sup3rSecret_Aa1/);
  assert.match(output, /shop\.txt/);
  assert.match(output, /coolify-admin/);
  assert.doesNotMatch(output, /Sup3rSecret|hunter2/);
});

test("no line of the server script prints a password variable", () => {
  const printing = readFileSync(REMOTE_SH, "utf8")
    .split("\n")
    .filter((line) => /^\s*(say|warn|die|ok|step|note|fail)\b.*\$\{?(seed_)?password/.test(line));
  assert.deepEqual(printing, []);
});

const found = (command) => process.platform !== "win32" && spawnSync("sh", ["-c", `command -v ${command}`]).status === 0;
// macOS has no sha256sum; a server always does.
const needsSha256 = { skip: !found("sha256sum") && "needs sha256sum" };

const INSTALL_STUBS = {
  // $4 is the -o file: curl -fsSL <url> -o <file>.
  curl: 'echo "installer body" >"$4"',
  bash: 'echo "AUTOUPDATE=$AUTOUPDATE"',
};
const INSTALL = "COOLIFY_INSTALLED=0; wait_for_coolify() { :; }; root_user_exists() { :; }; install_coolify";

test("an installer that does not match the pinned checksum is refused and never run", needsSha256, () => {
  const { status, output, calls } = remoteSh(INSTALL, INSTALL_STUBS);
  assert.equal(status, 1);
  assert.match(output, /does not match its pinned checksum.*it was not run/);
  assert.ok(!calls.some((c) => c.startsWith("bash ")));
});

test("the pinned release's installer runs, told which version to install", needsSha256, () => {
  const sha = createHash("sha256").update("installer body\n").digest("hex");
  const { status, output, calls } = remoteSh(`COOLIFY_INSTALL_SHA256=${sha}; ${INSTALL}`, INSTALL_STUBS);
  assert.equal(status, 0, output);
  const version = /^COOLIFY_VERSION=(\S+)$/m.exec(readFileSync(REMOTE_SH, "utf8"))[1].replaceAll(".", "\\.");
  assert.match(calls.find((c) => c.startsWith("curl ")), new RegExp(`/coolify/v${version}/scripts/install\\.sh`));
  assert.match(calls.find((c) => c.startsWith("bash ")), new RegExp(`coolify-install\\.sh ${version}$`));
  assert.match(output, /^AUTOUPDATE=false$/m);
  assert.match(output, /http:\/\/<ip>:8000 addresses: they are closed/);
});

// --- the closed dashboard ports --------------------------------------------------------------

/** iptables as far as the rules script uses it: a file of chains and rules under $FAKE. */
const fakeTables = (name) => `
f="$FAKE/${name}"; touch "$f"
[ "$1" = -w ] && shift
op=$1; shift
case $op in
  -n) exit 0 ;;
  -N) ! grep -qxF -- "chain $1" "$f" || exit 1; echo "chain $1" >>"$f" ;;
  -C) grep -qxF -- "$*" "$f" ;;
  -A | -I) echo "$*" >>"$f" ;;
  *) exit 2 ;;
esac`;

/** Run close_dashboard with its files under the scratch state folder, then print them. */
function closeDashboard(times, before = "") {
  const run = remoteSh(
    'export FAKE="$STATE_DIR"; DASHBOARD_SCRIPT="$STATE_DIR/rules.sh"; DASHBOARD_UNIT="$STATE_DIR/unit"\n' +
      `${before}\n${"close_dashboard\n".repeat(times)}` +
      'for f in iptables ip6tables unit; do echo "== $f"; cat "$STATE_DIR/$f"; done',
    { iptables: fakeTables("iptables"), ip6tables: fakeTables("ip6tables"), systemctl: "exit 0" },
  );
  assert.equal(run.status, 0, run.output);
  const [, v4, v6, unit] = run.output.split(/^== \w+\n/m);
  return { ...run, v4: v4.split("\n").filter(Boolean), v6: v6.split("\n").filter(Boolean), unit };
}

const dockerUserRule = (port) =>
  `DOCKER-USER -p tcp -m conntrack --ctstate DNAT --ctdir ORIGINAL --ctorigdstport ${port} -j EFN-DASHBOARD`;

test("the three dashboard ports are dropped from outside, with loopback and Docker's bridges exempt", posix, () => {
  const { v4, v6 } = closeDashboard(1);
  for (const rules of [v4, v6]) {
    for (const port of [8000, 6001, 6002]) {
      assert.ok(rules.includes(dockerUserRule(port)), `DOCKER-USER ${port}`);
      assert.ok(rules.includes(`INPUT -p tcp --dport ${port} -j EFN-DASHBOARD`), `INPUT ${port}`);
    }
    // Every exemption comes before the drop.
    assert.deepEqual(rules.filter((r) => r.startsWith("EFN-DASHBOARD ")), [
      "EFN-DASHBOARD -i lo -j RETURN",
      "EFN-DASHBOARD -i docker0 -j RETURN",
      "EFN-DASHBOARD -i br-+ -j RETURN",
      "EFN-DASHBOARD -j DROP",
    ]);
  }
});

test("running it again adds no rule twice and removes none", posix, () => {
  const once = closeDashboard(1);
  const twice = closeDashboard(2);
  assert.deepEqual(twice.v4, once.v4);
  assert.equal(new Set(twice.v4).size, twice.v4.length);
  assert.ok(!twice.calls.some((c) => /^ip6?tables -w -[DFX]/.test(c)));
});

test("a unit is written and enabled to apply the rules after boot and Docker restarts", posix, () => {
  const { unit, calls } = closeDashboard(1);
  assert.match(unit, /^Type=oneshot$/m);
  assert.match(unit, /^Before=docker\.service$/m);
  assert.doesNotMatch(unit, /^After=.*docker/m);
  assert.match(unit, /^PartOf=docker\.service$/m);
  assert.match(unit, /^WantedBy=.*docker\.service/m);
  assert.match(unit, /^ExecStart=\S+rules\.sh$/m);
  assert.ok(calls.includes("systemctl daemon-reload"));
  assert.ok(calls.includes("systemctl enable --quiet efn-close-dashboard.service"));
});

test("an SSH port among the three is never dropped", posix, () => {
  const { v4 } = closeDashboard(1, "ARG_SSH_PORT=6001");
  assert.ok(!v4.some((r) => r.includes("6001")));
  assert.ok(v4.includes(dockerUserRule(8000)));
});

test("the ports are closed before Coolify's installer runs, and again after it", () => {
  assert.match(readFileSync(REMOTE_SH, "utf8"), /^ +close_dashboard\n +install_coolify\n +close_dashboard$/m);
});

// --- secrets stay off command lines ----------------------------------------------------------

/** A tool that records its arguments, then does the real work. */
const passThrough = (name) => `PATH="\${PATH#*:}"; exec ${name} "$@"`;

/** curl as the deploy phase uses it: canned Coolify answers, what was sent kept in $FAKE/sent. */
const FAKE_COOLIFY = `
out=/dev/null method=GET url=
while [ $# -gt 0 ]; do
  case $1 in
    -o) out=$2; shift ;;
    -X) method=$2; shift ;;
    -H | --data-binary) case $2 in @*) cat "\${2#@}" >>"$FAKE/sent"; echo >>"$FAKE/sent" ;; esac; shift ;;
    http*) url=$1 ;;
  esac
  shift
done
status=200 body='{}'
case "$method $url" in
  *"/api/v1/servers") body='[{"name":"localhost","uuid":"s"}]' ;;
  *"/api/v1/servers/s") body='{"settings":{"is_reachable":true,"is_usable":true}}' ;;
  *"/api/v1/projects") body='[{"name":"shop","uuid":"p"}]' ;;
  *"/api/v1/applications") body='[{"name":"shop","uuid":"a"}]' ;;
  "GET "*/envs) body='[]' ;;
  "PATCH "*/envs/bulk) if [ -n "\${REFUSE_ENVS:-}" ]; then status=422 body='{"echo":"RANDSECRET"}'; fi ;;
  *"/api/v1/deploy?"*) body='{"deployments":[{"deployment_uuid":"d"}]}' ;;
  *"/api/v1/deployments/d") body='{"status":"finished"}' ;;
esac
printf '%s' "$body" >"$out"
printf '%s' "$status"`;

const needsJq = { skip: !found("jq") && "needs jq" };

/** The deploy phase of a single site against the fake Coolify. */
function deployPhase(before = "") {
  return remoteSh(
    'export FAKE="$STATE_DIR"; TOKEN_FILE="$STATE_DIR/token"; PROXY_DIR="$STATE_DIR/proxy"; echo "7|TOKENSECRET" >"$TOKEN_FILE"\n' +
      "rand_alnum() { printf 'RANDSECRET%s' \"$1\"; }\n" +
      "ARG_APP_NAME=shop ARG_DOMAIN=example.com ARG_REPO=https://example.com/r.git ARG_BRANCH=main ARG_SITE_MODE=single\n" +
      `${before}\ntrap 'echo "== sent"; cat "$STATE_DIR/sent"' EXIT\ndeploy`,
    { curl: FAKE_COOLIFY, jq: passThrough("jq") },
  );
}

test("the deploy sends the token and the passwords without putting one in curl's or jq's arguments", needsJq, () => {
  const { status, output, calls, app } = deployPhase();
  assert.equal(status, 0, output);
  const [printed, sent] = output.split("== sent\n");
  assert.match(sent, /Bearer 7\|TOKENSECRET/);
  assert.match(sent, /"key":"SEED_ADMIN_PASSWORD","value":"RANDSECRET16_Aa1"/);
  assert.match(sent, /"key":"JWT_KEY","value":"RANDSECRET64"/);
  assert.match(app.text, /RANDSECRET16_Aa1/);
  assert.ok(calls.some((c) => c.startsWith("jq ")) && calls.some((c) => c.startsWith("curl ")));
  assert.doesNotMatch(calls.join("\n"), /RANDSECRET|TOKENSECRET/);
  assert.doesNotMatch(printed, /RANDSECRET|TOKENSECRET/);
});

test("the deploy sets the tokens' issuer and audience to the site's URL", needsJq, () => {
  const { status, output } = deployPhase();
  assert.equal(status, 0, output);
  const [, sent] = output.split("== sent\n");
  assert.match(sent, /"key":"PUBLIC_URL","value":"https:\/\/example\.com"/);
  assert.match(sent, /"key":"JWT_ISSUER","value":"https:\/\/example\.com"/);
  assert.match(sent, /"key":"JWT_AUDIENCE","value":"https:\/\/example\.com"/);
});

test("a refused environment update says the status, not Coolify's answer", needsJq, () => {
  const { status, output } = deployPhase("export REFUSE_ENVS=1");
  assert.equal(status, 1);
  const [printed] = output.split("== sent\n");
  assert.match(printed, /envs\/bulk answered 422\n/);
  assert.doesNotMatch(printed, /RANDSECRET/);
});

test("the seeder's error is filtered without the password on a command line", posix, () => {
  const { output, calls } = remoteSh("ARG_EMAIL=a@example.com; create_root_user", {
    docker: 'case "$*" in *db:seed*) echo "ERROR bad $ROOT_USER_PASSWORD" ;; esac',
    grep: passThrough("grep"),
    awk: passThrough("awk"),
  });
  assert.match(output, /Coolify refused/);
  assert.ok(calls.some((c) => c.startsWith("awk ")));
  assert.doesNotMatch(calls.join("\n"), /_Aa1/);
});

test("on OpenRC the rules are a service ordered before Docker", posix, () => {
  const { status, output, calls } = remoteSh(
    'has() { [ "$1" = rc-update ]; }; DASHBOARD_SCRIPT=/x/rules; OPENRC_SERVICE="$STATE_DIR/svc"\n' +
      'persist_dashboard_rules; cat "$OPENRC_SERVICE"',
    { "rc-update": "exit 0" },
  );
  assert.equal(status, 0, output);
  assert.match(output, /^ +before docker$/m);
  assert.match(output, /^ +\/x\/rules\n +eend \$\?$/m);
  assert.ok(calls.includes("rc-update add efn-close-dashboard default"));
});

// --- the off-site backup settings ------------------------------------------------------------

test("the S3 settings are taken from the environment all together or not at all, never quoted in an error", () => {
  assert.deepEqual(backupS3({}), {});
  assert.deepEqual(backupS3({ BACKUP_S3_ENDPOINT: "" }), {});
  const all = { BACKUP_S3_ENDPOINT: "https://s3.example.com", BACKUP_S3_BUCKET: "b", BACKUP_S3_ACCESS_KEY: "ak", BACKUP_S3_SECRET_KEY: "s$'k" };
  assert.equal(
    backupS3({ ...all, OTHER: "x" }).env,
    "BACKUP_S3_ENDPOINT=https://s3.example.com\nBACKUP_S3_BUCKET=b\nBACKUP_S3_ACCESS_KEY=ak\nBACKUP_S3_SECRET_KEY=s$'k",
  );
  assert.match(backupS3({ ...all, BACKUP_S3_REGION: "eu-west-1" }).env, /^BACKUP_S3_REGION=eu-west-1$/m);
  const partial = backupS3({ BACKUP_S3_SECRET_KEY: "very-secret" });
  assert.match(partial.error, /BACKUP_S3_ENDPOINT, BACKUP_S3_BUCKET, BACKUP_S3_ACCESS_KEY/);
  assert.doesNotMatch(partial.error, /very-secret/);
  assert.match(backupS3({ ...all, BACKUP_S3_SECRET_KEY: "a\nb" }).error, /line break/);
  for (const endpoint of ["http://s3.example.com", "HTTP://s3.example.com", "ftp://s3.example.com"]) {
    assert.match(backupS3({ ...all, BACKUP_S3_ENDPOINT: endpoint }).error, /must start with https/, endpoint);
  }
  for (const endpoint of ["s3.example.com", "s3.example.com:9000", "HTTPS://s3.example.com"]) {
    assert.ok(backupS3({ ...all, BACKUP_S3_ENDPOINT: endpoint }).env, endpoint);
  }
});

test("the server reads the uploaded S3 settings without running them, and deletes the file", posix, () => {
  const { status, output } = remoteSh(
    `printf '%s\\n' 'BACKUP_S3_BUCKET=b' 'BACKUP_S3_SECRET_KEY=a b$(id)\\c' 'PATH=/nowhere' >"$STATE_DIR/s3"
     backup_s3 "$STATE_DIR/s3"
     [ ! -e "$STATE_DIR/s3" ]
     [ "$PATH" != /nowhere ]
     printf '[%s][%s]' "$(arg BACKUP_S3_BUCKET)" "$(arg BACKUP_S3_SECRET_KEY)"`,
  );
  assert.equal(status, 0, output);
  assert.equal(output, "[b][a b$(id)\\c]");
});

test("the final message says where the backups go", posix, () => {
  const local = remoteSh("final_message shop https://app.example.com tenants ''");
  assert.equal(local.status, 0, local.output);
  assert.match(local.output, /'backups' volume on this server\n\s*and nowhere else: .*BACKUP_S3_SECRET_KEY/);
  const offsite = remoteSh("final_message shop https://app.example.com tenants my-bucket");
  assert.match(offsite.output, /copied to the S3 bucket my-bucket/);
});
