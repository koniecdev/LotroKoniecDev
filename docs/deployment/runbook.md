# Deployment runbook

> Operator manual for running LotroKoniecDev in a real environment. Two **Hetzner VPS** boxes run
> `docker compose` behind Caddy ([ADR-0034](../adr/0034-hetzner-vps-instead-of-azure-container-apps.md));
> the database is **Neon** (ADR-0014), images live in **GHCR**, and CD deploys **over ssh**.
>
> **Scope:** the topology, the environment-variable matrix, secrets and their rotation, the
> consistency rules that bite, bring-up, continuous deployment, database migrations, the message
> broker, the smoke test, observability and disaster recovery.
>
> The app contract is **provider-neutral** (ADR-0008): every app is an OCI image behind a TLS
> ingress, so only the box sections are Hetzner-specific. Until 2026-07-12 the stack ran on Azure
> Container Apps — see [History — the Azure era](#history--the-azure-era).

## Contents

- [Topology](#topology) — the fleet, the boxes, the filesystem layout
- [Services & the container contract](#services--the-container-contract) — incl. [who the kernel kills first](#memory-pressure-who-the-kernel-kills-first) when a box runs out of memory
- [Environment variable matrix](#environment-variable-matrix) — every setting, per service × environment
- [Secrets](#secrets) — where they live, how to generate them, how to rotate them
- [Consistency rules that bite](#consistency-rules-that-bite) — issuer / redirect / authority / CORS
- [Bringing the stack up](#bringing-the-stack-up) — dev, prod-parity, (re)provisioning a box, and the one-time network cutover
- [Continuous deployment (CD over ssh)](#continuous-deployment-cd-over-ssh) — build once → automatic staging → production on request
- [Releases](#releases) — cutting a version (`scripts/release.sh`: a deploy, a git tag and a GitHub Release), cutting a desktop app release (a workflow run), and a commit whose image failed its checks or cannot be read
- [Database migrations](#database-migrations) — strategy, running them, and recovering from a bad migration (Neon PITR + the MIGR-04 auto-snapshot)
- [Database backups](#database-backups) — the Neon plan, the nightly encrypted dump to R2 and B2, the copy of the repository and the wiki, the paper sheet, and how to get damaged rows back (ADR-0071)
- [Message broker (RabbitMQ)](#message-broker-rabbitmq) — the in-stack broker, the dead-letter parking lots, replay and rotation traps
- [Post-deploy smoke test](#post-deploy-smoke-test) — one command checks a deployed environment end to end
- [Observability & monitoring](#observability--monitoring) — the Grafana stack, its alerts, the daily report, the prod agent, and the desktop app's error reports in Sentry
- [Disaster recovery](#disaster-recovery)
- [Gotchas](#gotchas)
- [History — the Azure era](#history--the-azure-era)
- [See also](#see-also)

## Topology

Two Hetzner boxes, each hosting **both projects** (LotroKoniecDev + TheKittySaver) for **one**
environment. One box = one environment; the box's single `/opt/lotro/.env` is what makes it prod or
staging.

| Fact | Value |
|---|---|
| Fleet | `lotro-prod` **167.233.159.221** (both prods) · `lotro-staging` **91.98.74.228** (both stagings) — ssh aliases of the same names in the owner's `~/.ssh/config` |
| Provider / model | Hetzner Cloud **CX23** × 2 (2 vCPU, 4 GB RAM, amd64). Tight for two app stacks plus Caddy: watch memory before adding services. ADR-0034 §1 argued for one CX32; it was not available at checkout, so the fleet is two CX23 (its 2026-07-12 amendment) |
| Location | Nuremberg (nbg1), Germany |
| OS | Ubuntu 26.04 LTS (resolute); `bootstrap.sh` is verified on 24.04 and 26.04 |
| Backups | Hetzner backups on **lotro-prod only** (~20% surcharge); staging is disposable |
| Memory | 4 GB RAM + a **2 GiB `/swapfile`** at `vm.swappiness = 10`, laid down by `bootstrap.sh` and persisted in `/etc/fstab` (#708). The Hetzner image ships no swap, which turns any spike into an OOM kill instead of a slowdown |
| Users | `root` (key-only) · `deploy` (docker group, key-only, locked password — CD and day-2 ops run as this user) |
| Firewall | ufw: deny incoming except **22/80/443**, allow outgoing · **`DOCKER-USER`**: from the public interface only **80/443** reach a container, everything else published is dropped. ufw cannot filter a published port (Docker's DNAT runs first), this chain can (#808). Rules script `/usr/local/sbin/docker-user-firewall`, re-applied by `docker-user-firewall.service` whenever Docker starts, both laid down by `bootstrap.sh` |
| Intrusion / patching | fail2ban (sshd jail, systemd backend) · unattended-upgrades, plus a reboot on the nights an update needs one: **staging 01:30 UTC, prod 02:30 UTC** (#1327, see [Gotchas](#gotchas)) |
| Logs | in the **system journal**, for at most **14 days** and 1 GB: our containers, ssh, the firewall, fail2ban, the backup (ADR-0084). Not in it: the `obs-*` containers (a size limit in `compose.observability.yaml`) and the guest stack's. Only root can read it. No rsyslog, so no `/var/log/syslog` or `auth.log` ([Gotchas](#gotchas)) |
| Container runtime | Docker Engine + compose plugin (the box's own — bootstrap **adopts** it, never swaps it: see [Gotchas](#gotchas)) |
| Registry | Our four images on **ghcr.io**, Caddy and RabbitMQ on Docker Hub: all **public**, pulled without a login. `bootstrap.sh` stores no registry login, and `deploy.sh` ignores `deploy`'s Docker config (#1330, see [Gotchas](#gotchas)) |
| DB | none on the box — **Neon** is the database for prod AND staging (ADR-0034 §2) |
| Ingress | **Caddy**, one vhost per app, automatic Let's Encrypt certificates |
| Networks | **Two segregated Docker networks per box** (#506): `${project}_default` (`10.60.0.0/24`, our stack) and `${project}_tks` (`10.61.0.0/24`, the guest TheKittySaver stack). **Caddy is the only container on both** (static IPs `10.60.0.100` / `10.61.0.100`). The apps trust `X-Forwarded-*` from Caddy's `10.60.0.100/32` only, so keep that /32 in step with Caddy's `ipv4_address`. A third network, `${project}_obs`, carries the observability project (ADR-0050 §2): Caddy is on it too, with no pinned address, only so the ingest vhost can reach the backend containers (#755) |

Images are `linux/amd64` only (no multi-arch buildx), because the boxes are amd64. Never "fix" a pull
error by enabling emulation.

### Filesystem layout

| Path | Contents | Owner |
|---|---|---|
| `/opt/lotro` | LotroKoniecDev stack: `compose.hetzner.yaml`, `.docker/hetzner/Caddyfile`, `.env` (`chmod 600`, never committed — template: `.env.hetzner.example`), `deploy.sh`, `.previous/` (the config that was live before the last CD deploy), `.incoming/` (the files the last CD run uploaded) | `deploy` |
| `/opt/tks` | TheKittySaver stack (its own epic; joins the same Caddy through its own vhosts) | `deploy` |
| `/opt/actions-runner` · `/home/ci-runner` | **Staging box only — a guest.** TheKittySaver's self-hosted GitHub Actions runner (koniecdev/TheKittySaver#831, its ADR-0047): user `ci-runner` (in `docker` — its integration suite uses Testcontainers), unit `tks-ci-runner.service`, the .NET SDK and NuGet cache under its home. Disk: 4.8 GB after its first job (2026-10-02), about 7–9 GB once a full Release build tree sits in `_work`. One job at a time; registered to the **private** TKS repo only — never register a runner on these boxes to this public repo. To uninstall, delete the runner on the TKS side first, then follow TheKittySaver `docs/deployment/runbook.md` → "CI runner on the staging box" → Uninstall | `ci-runner` (TKS) |
| `/opt/obs` | The observability stack: `compose.observability.yaml`, the Alloy/Loki/Prometheus/Tempo configs, Grafana provisioning, `.env` (`chmod 600` — template: `.env.observability.example`). Its **own** compose project, brought to the deployed commit by the last step of every CD deploy (ADR-0050 §2). `.deploy/` holds the state of that step | `deploy` |
| `/home/lotro-report` | **Staging box only.** The user of [the daily report](#the-daily-report): one `authorized_keys` line for each computer system, and each key can start `/opt/obs/report/day-numbers.sh` and nothing else. In no group, so without Docker | `lotro-report` |

## Services & the container contract

Four OCI images (built by the four multi-stage Dockerfiles, published to GHCR by CD) behind one
TLS-terminating ingress:

| Service | Image (`ghcr.io/koniecdev/…`) | Listens | Health | Persists |
|---|---|---|---|---|
| **auth-api** | `lotrokoniecdev-auth-api` | `:8080` (HTTP) | `/health` (deep: DB + SMTP + broker; needs the health check key, else 404 — ADR-0058), `/health/live`, `/health/ready` (probes — run no checks, ADR-0025) | Data Protection keyring → `/keys` |
| **tms-api** | `lotrokoniecdev-tms-api` | `:8080` (HTTP) | `/health` (deep: DB + whether the account event consumer is attached; needs the health check key, else 404 — ADR-0058), `/health/live`, `/health/ready` (probes — run no checks, ADR-0025) | nothing on the box: the translation file is stored in the database. A throwaway copy of it sits in the container's `/tmp/lotro-translation-files` (about 82 MB at full size, written again when missing — ADR-0064) |
| **frontend** | `lotrokoniecdev-frontend` | `:8080` (HTTP) | `/health/live`, `/health/ready` (no deep check) | Data Protection keyring → `/keys` |
| **migrator** | `lotrokoniecdev-migrator` | one-shot (exits 0) | exit code | — |
| _ingress_ | **Caddy**, pinned by tag and digest in the `x-caddy-image` anchor of `compose.hetzner.yaml` (`compose.prod.yaml` mirrors it; the anchor's comment says how Dependabot moves both; never 2.11.6, it crashes — #988) | `:80`, `:443` | — | ACME certs + config volumes |
| _broker_ | **RabbitMQ** (the management image, pinned by tag and digest in `compose.hetzner.yaml`, the one pin every test broker reads; Dependabot proposes each new build, patch and minor, ADR-0076 amendment of 2026-12-15) | `:5672` in-stack (AMQP; auth-api, and tms-api for the account events of ADR-0065) | `rabbitmq-diagnostics ping` (container healthcheck) + the `rabbitmq` check of auth's deep `/health` + the `account-events` check of tms-api's | broker state (users, quorum queues, parked dead letters) → `rabbitmq-data` volume |

Container contract (ADR-0008 §2): each app serves **plain HTTP on `:8080`** behind a TLS-terminating
ingress, runs **non-root**, logs **structured JSON to stdout**, and takes **all runtime
configuration from environment variables**. Only Caddy publishes internet-facing ports. The apps use
`expose:` and are reachable **only** through the proxy. The one loopback exception is the broker's
management UI on `127.0.0.1:15672`, reached over an ssh tunnel (see
[Message broker](#message-broker-rabbitmq)). The migrator runs to completion *before* the apps are
recreated, so nothing ever serves on a half-migrated schema.

### Memory pressure: who the kernel kills first

When a **box** runs out of memory, the kernel picks its victim by `oom_score`. On these boxes the
whole RSS of a box is worth about **45 points** of it, while one unit of `oom_score_adj` is worth
**0.66** of a point, so the adjustment decides the order. Left at the default `0`, the fattest
container dies first: on the staging box that was `obs-alloy`, which carries every signal of both
stacks on that box (#786).

**The two boxes are ordered in opposite directions on purpose.** The observability backend lives
on the *staging* box, so that a prod outage does not take the evidence with it (ADR-0050 §1). On that
box the observability stack is the production-critical workload, and the applications serve one
developer. On the prod box the applications are the product, and the only
observability component is the agent, whose death costs telemetry, not the service.

| Container | staging | prod | Why |
|---|---|---|---|
| `auth-api`, `tms-api`, `frontend`, `rabbitmq` | **+500** | **0** | `${OOM_SCORE_ADJ_APP}` in `/opt/lotro/.env`. First to go on staging; on prod they sit on the host daemons' own line |
| `tks-adoption-api`, `tks-frontend` | **+500** | **0** | `${OOM_SCORE_ADJ_APP}` in `/opt/tks/.env` — same knob, same values, koniecdev/TheKittySaver#757 |
| `migrator`, `tks-migrator` | 0 | 0 | literal, on both boxes. The deploy gate is not a workload to sacrifice: the app knob would make a rollout the staging box's first victim for nothing |
| `caddy`, `caddy-validate` | −100 | −100 | literal. The only ingress on either box, and on staging it also serves the obs ingest vhost prod pushes through (ADR-0050 §4). −100 and not deeper, because it restarts in seconds and the prod agent retries connection errors and 5xx, so the worst case is a short ingest gap |
| `loki`, `prometheus`, `tempo`, `grafana` | −200 | *(staging only)* | literal — the `backend` profile pins them to one box, so their role never changes |
| `preflight` | −200 | −200 | literal. It has no profile, so unlike the four above it runs in **both** roles; it is a one-shot that exits in milliseconds |
| TheKittySaver CI build tree (`dotnet build`/`test`, Stryker, the test containers' clients) | **+1000** | *(staging only)* | set per job step by the runner from `PIPELINE_JOB_OOMSCOREADJ=1000` in `tks-ci-runner.service` (koniecdev/TheKittySaver#831). The first victim on the box, on purpose: a killed build is a red CI run, nothing else |
| TheKittySaver CI runner (`Runner.Listener` / `Runner.Worker`) | **+500** | *(staging only)* | `OOMScoreAdjust=500` on the unit — the staging apps' line, so after the build the kernel picks between the runner and the apps by size, and never reaches the observability stack first |
| `obs-alloy` | **−300** | **+300** | `${OBS_ALLOY_OOM_SCORE_ADJ}` in `/opt/obs/.env`. The only value in that project that inverts, because `alloy` has no profile and runs on both boxes from one definition |

**The agent.** Prod's telemetry does not go through the staging agent. The prod agent pushes
through the ingest vhost on Caddy straight into `loki` / `prometheus` / `tempo` (ADR-0050 §4), so on
the staging box Caddy, not the agent, is what prod's telemetry depends on. The staging agent still
gets the deepest protection on its box: it is the only OTLP receiver and log tailer for both
application stacks there, the only source of the host and container metrics the fleet rules read,
and the fattest container in its project, so an unguided kernel would pick it first.

**Why the agent has a knob and not a literal.** The host's own daemons (`fail2ban`,
`unattended-upgrades`, `networkd-dispatcher`, …) sit at `0` on both boxes, which puts them at about
672. The agent must be *below* that line on staging and *above* it on prod. A negative literal would
also fail on prod: with `mem_limit: 512m`, an agent at −200 tops out at an `oom_score` of about 590,
so the kernel would kill the host daemons one by one before it reached the agent. `preflight` refuses
to start the stack when the value's sign does not match the box's role, because a wrong sign is
silent everywhere else.

**Read it back from the kernel, never from the compose file.** `oom_score` is what decides, and it
moves with RSS:

```bash
for c in $(docker ps --format '{{.Names}}'); do
  pid=$(docker inspect -f '{{.State.Pid}}' "$c")
  printf '%-32s adj=%-6s score=%s\n' "$c" "$(cat /proc/$pid/oom_score_adj)" "$(cat /proc/$pid/oom_score)"
done | sort -t= -k3 -rn
```

Read back after the first rollout, 2026-09-10. Scores move by a few points as RSS moves, so treat
them as bands; the order is what the policy fixes:

| `lotro-staging` — first victim at the top | score | | `lotro-prod` | score |
|---|---|---|---|---|
| the six application containers, both projects | 1011–1026 | | **`obs-alloy`** | **~910** |
| `lotro-staging-caddy` | ~606 | | the six application containers, both projects | 678–700 |
| `obs-grafana`, `obs-prometheus`, `obs-tempo`, `obs-loki` | 550–566 | | `lotro-prod-caddy` | ~606 |
| **`obs-alloy`** | **~511** | | | |

On prod the agent ranks above even the host's own `user@.service` (734), which only a positive value
can achieve.

**A service added to either compose file gets its `oom_score_adj` in the same commit.** CI cannot see
a missing one: `scripts/ci/check-stack-files.sh` only checks that the compose files render, and a
file without the value still does. On the prod box the default `0` puts the new container in the
**product** tier, better protected than the agent.

A change lands in **two steps of the same CD run**: `/opt/lotro` first, with `deploy.sh`, and then
`/opt/obs`, with its own script (ADR-0050 §2). That covers the compose files. A changed value in a
box's `.env`, such as `OBS_ALLOY_OOM_SCORE_ADJ`, reaches the monitoring only when you restart it by hand
([The observability stack](#the-observability-stack)). Either way the observability half costs a short
telemetry gap.

**Do not restore symmetry between the boxes because it looks tidier.** A "consistent" order means
one of the two boxes is ordered backwards.

**What this does not cover.** `oom_score_adj` decides only the **box-level** OOM. A container that
hits its own `mem_limit` is killed by the cgroup OOM killer, where the adjustment plays no part. That
is what #782 hit, and the fleet rule watches it at 85% of each ceiling. The OOM kill rule mails about
both kinds after the kill ([Observability & monitoring](#observability--monitoring), "The OOM kill
rule"). When the policy was set (2026-09), neither box had had a box-level OOM (#786). On 2026-10-02
the whole staging box ran out of memory (ADR-0051, the #779 amendment), during a memory test on the
box (#988).

## Environment variable matrix

Every deployment-relevant setting, per service, per environment: one table per service.

**`compose.hetzner.yaml` is the authoritative list** of what the deployed stack actually reads. A
variable that does not appear there does nothing, whatever this table says.

**Reading the tables:**

- **Key form.** Keys are shown in the env-var form ASP.NET Core binds (double underscore):
  `Section__Sub__Leaf`, e.g. `OpenIddict__WebClient__RedirectUris__0`. The appsettings form uses `:`
  instead (`OpenIddict:WebClient:RedirectUris:0`), and error messages use the `:` form.
- **Required?** = whether boot **fails fast** without it in that environment. `✅ all` = required in
  every environment; `✅ non-dev` = required outside Development and Testing (so Staging too);
  `optional` = safe default.
- **Source.** **secret** = lives in the box's `chmod 600` `/opt/lotro/.env`, never committed;
  **plain** = not sensitive, fine in plain app config / `appsettings.*`.
- **local-dev** = how the value is set in dev. The dev `compose.yaml` runs only infrastructure, and
  the three apps run on the **host** via `dotnet run` (ADR-0006, amended by #190), so for the apps this
  column is `appsettings.Development.json` + `launchSettings.json`.
- **Staging / Production** are the same in shape: same required set, same sources. They differ only
  in **hostnames** and **secret values**. The column shows **production** values; for staging read
  `staging.lotro-translator.pl`. The local production-parity stack (`compose.prod.yaml`) wires the
  same keys with `*.lotro.test` hostnames.

Optional tuning knobs with safe defaults are left out: `Import:*`, `CatalogImport:*`,
`TranslationFileRebuild:DebounceWindow` = 2 s (ADR-0021), `Email:TimeoutSeconds` = 10 /
`Email:MaxSendAttempts` = 3, `Gdpr:DeletionGracePeriod` = 14 days /
`Gdpr:DeletionFinalizationPollInterval` = 1 day, `RabbitMq:Port` = 5672, `RabbitMq:VirtualHost` = `/`,
`AllowedHosts` = `*`. The token lifetimes are listed below even though they have defaults, because
they are security parameters, not tuning knobs.

The telemetry variables are covered in [Observability & monitoring](#observability--monitoring). The
tables list only the export endpoint. One of the others is not a tuning knob:
`OTEL_DEPLOYMENT_ENVIRONMENT` is the only thing that separates staging from prod in Grafana, because
both boxes run `ASPNETCORE_ENVIRONMENT=Production`.

> ⚠️ **The live prod domain is `lotro-translator.pl`**: auth → `https://auth.lotro-translator.pl`,
> tms → `https://tms.lotro-translator.pl`, frontend → `https://lotro-translator.pl`. The three
> hostnames are Caddy vhosts on the prod box; staging has the same trio under
> `*.staging.lotro-translator.pl`.

### auth-api

| Variable | local-dev | Staging / Production | Required? | Source | Notes |
|---|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` | `Production` | ✅ all | plain | Gates fail-fast validation, throwaway-vs-real keys, the CORS policy. |
| `ASPNETCORE_URLS` | `https://localhost:5003` (launchSettings) | `http://+:8080` | ✅ all | plain | Host dev Kestrel (native dev cert); deployed it serves HTTP only (Caddy owns TLS). |
| `ConnectionStrings__AuthDatabase` | `…;Database=lotro_auth;…;Password=changeme` (appsettings.Development) | Neon: `Host=…;Database=lotro_auth;Username=…;Password=…;Ssl Mode=Require;Timeout=20` | ✅ all | **secret** | Carries the DB password. **Keyword format only**: Npgsql does not parse `postgres://` URIs. `Timeout` is the limit for opening a connection. The auth API caps it at 20 s in code (#923), so an older box's `Timeout=60` still works there; only the migrator reads the value as written. Wake times: Gotchas → *First cold hit*. |
| `OpenIddict__Issuer` | `https://localhost:5003` | `https://auth.lotro-translator.pl` | ✅ non-dev | plain | **The token `iss`.** Absolute http(s), no `localhost`, no user name or password (#1108). Must equal tms `Auth__Issuer`. |
| `OpenIddict__SigningKey__RsaPrivateKeyXml` | — (throwaway) | base64 of RSA XML (≥2048-bit) | ✅ non-dev | **secret** | Generate with `gen-openiddict-keys`. |
| `OpenIddict__AccessTokenLifetimeMinutes` | `5` (appsettings) | `5` (appsettings) | optional | plain | **A security parameter.** The TMS validates JWTs locally with no clock skew, so this is the longest time a revoked session keeps working after a password change, an e-mail-change undo or a scheduled deletion (#933). Raising it lengthens that window everywhere: read ADR-0049 first. The service refuses to start below `2` in every environment, because a client that renews a token a minute before it runs out would renew on every page (#1025, ADR-0049 amendment of 2026-10-07). `compose.hetzner.yaml` does not pass it, so on the boxes it changes only with a code change. |
| `OpenIddict__RefreshTokenLifetimeMinutes` | `540` (appsettings) | `540` (appsettings) | optional | plain | **Tied to the frontend cookie.** The frontend keeps the refresh token in its session cookie, which ends after 8 idle hours, so a longer lifetime only keeps a token valid that the website has already lost. Never lower it below 8 hours plus a margin: a token that dies before its cookie shows "session expired" to a user who was idle for just under 8 hours. Every refresh issues a new token with the full lifetime, so a user who keeps working is never signed out by it (#1014). `compose.hetzner.yaml` does not pass it, so on the boxes it changes only with a code change. |
| `OpenIddict__EncryptionKey__Key` | — (throwaway) | base64 of a ≥32-byte key | ✅ non-dev | **secret** | Generate with `gen-openiddict-keys`. |
| `OpenIddict__ApiClientSecret` | `dev-api-secret-min-32-characters-long` | ≥32-char random secret | ✅ non-dev | **secret** | Generate with `gen-openiddict-keys`. **Seeds a DB row**: rotating it needs the [reseed](#reseed-traps--the-auth-seeder-is-create-if-missing). Must equal that environment's `SMOKE_CLIENT_SECRET`. |
| `OpenIddict__FrontendClientSecret` | `dev-frontend-secret-min-32-characters-long` | from `FRONTEND_CLIENT_SECRET` | ✅ non-dev | **secret** | The website's client secret (ADR-0074). ≥ 32 chars; boot fails without it outside Development/Testing, and a blank value stops the seed in every environment when the `lotrokoniecdev-frontend` row is missing. **Seeds a DB row** (only a hash): changing it needs the [reseed](#reseed-traps--the-auth-seeder-is-create-if-missing). **The same variable feeds the frontend's `AuthSystem__ClientSecret`.** |
| `OpenIddict__WebClient__RedirectUris__0` | `https://localhost:7017/callback` | `https://lotro-translator.pl/callback` | ✅ non-dev | plain | Must equal the Frontend callback (its public origin + `AuthSystem__CallbackPath`). No user name or password (#1108). Written to the DB **only when the client is created**: see the reseed traps. |
| `OpenIddict__WebClient__PostLogoutRedirectUris__0` | `https://localhost:7017` | `https://lotro-translator.pl` | ✅ non-dev | plain | Frontend post-logout return URL. The first entry is also the website root that the account pages and e-mails link to. No user name or password (#1108). |
| `Cors__AllowedOrigins__0` | — (AllowAnyOrigin) | `https://lotro-translator.pl` | ✅ non-dev | plain | Bare origin = Frontend public URL. Lowercase, no default port, no path or slash. |
| `ForwardedHeaders__KnownNetworks__0` | — (dev skips `UseForwardedHeaders`) | `10.60.0.100/32` (Caddy's pinned static IP) | optional | plain | Trusts `X-Forwarded-*` only from Caddy's exact address (#399, narrowed to a /32 by #506). Keep in step with Caddy's `ipv4_address` on the default network in `compose.hetzner.yaml`. A malformed CIDR aborts boot. |
| `FrontendCaller__Key` | — (the limiter is off) | from `FRONTEND_CALLER_KEY` | ✅ non-dev | **secret** | The frontend's caller key (ADR-0054): a frontend call that carries it next to the visitor's address is rate-limited on that visitor, not on the frontend container. ≥ 32 chars, printable ASCII only (no line break, tab or non-ASCII character), no whitespace at either end (write it unquoted); boot fails without it outside Development/Testing. **The same variable feeds tms-api's `FrontendCaller__Key` and the frontend's `AuthSystem__CallerKey` + `TranslationSystem__CallerKey`.** |
| `HealthCheck__Key` | — (the full `/health` is open) | from `HEALTH_CHECK_KEY` | ✅ non-dev | **secret** | Opens the full `/health` (ADR-0058): the database, SMTP and broker checks run only for a request that sends this value in `X-LOTRO-Health-Key`; anyone else gets 404. Same format rules as `FrontendCaller__Key`; boot fails without it outside Development/Testing. **The same variable feeds tms-api's `HealthCheck__Key`.** |
| `DataProtection__KeyRingPath` | — (host default) | `/keys` | ✅ non-dev | plain | Persistent volume (`auth-keys`); without it logins, antiforgery and reset links break on every deploy. |
| `Email__Host` | `localhost` (the compose mailpit, published on `:1025`) | `smtp-relay.brevo.com` | ✅ all | plain | SMTP host. Validated at start in every environment. |
| `Email__Port` | `1025` | `587` | ✅ all | plain | 1–65535. |
| `Email__Mode` | `None` | `StartTls` | ✅ all | plain | One of `None` / `StartTls` / `SslOnConnect`. |
| `Email__SenderEmail` | `noreply@lotro-translator.pl` | `no-reply@lotro-translator.pl` | ✅ all | plain | ⚠️ Not a free-text label: it is right only while `lotro-translator.pl` is authenticated in the Brevo account whose SMTP key the box uses (true since 2026-11-20). Any other address may be refused or dropped while the app sees a successful send. See [E-mail deliverability](#e-mail-deliverability--the-sender-must-be-one-brevo-is-authorised-to-send-as). |
| `Email__Sender` | `lotro-translator.pl` | `lotro-translator.pl` (staging: `lotro-translator.pl (staging)`) | ✅ all | plain | Display name. |
| `Email__ReplyTo` | — (the mails name no reply address) | the Gmail inbox that the privacy policy names | optional | plain | Where a reply to an account e-mail goes. One bare address, with no display name. A value that is not an e-mail address aborts boot. See [Turning on or changing the reply address](#turning-on-or-changing-the-reply-address). |
| `Email__Username` / `Email__Password` | — | Brevo SMTP login + key | optional¹ | **secret** (Password) | ¹If `Username` is set, `Password` is required. The login is shaped `<id>@smtp-brevo.com`, **not** the Brevo account e-mail (that fails with `535`). |
| `RabbitMq__Host` | `localhost` (the compose broker, published on `:5672`) | `rabbitmq` (the in-stack broker service) | ✅ all | plain | Validated at start in every environment, but auth-api **boots and serves with the broker down**: outbox rows wait, the consumer retries. See [Message broker](#message-broker-rabbitmq). |
| `RabbitMq__Username` | `rabbitmq` | `rabbitmq` | ✅ all | plain | Matches the `RABBITMQ_DEFAULT_USER` literal in every compose file. |
| `RabbitMq__Password` | `changeme` (appsettings.Development + the dev compose default) | from `RABBITMQ_PASSWORD` | ✅ all | **secret** | ⚠️ The broker applies `RABBITMQ_DEFAULT_PASS` on **first boot only**: rotation is a lockstep change, see the [secrets table](#secret-material--source-of-truth-and-how-to-rotate). |
| `AdminUser__Username` / `AdminUser__Email` | `appsettings.Local.json` (git-ignored; copy its `.example`) | from `AUTH_ADMIN_USERNAME` / `AUTH_ADMIN_EMAIL` | optional | plain | Seeds one admin **only when missing**, **without a password**; the operator sets it through the reset mail ([Admin account](#admin-account--first-sign-in-and-rotation), ADR-0056). Leave the e-mail blank to skip. Username must match `^[a-zA-Z0-9]+$` (ADR-0022) or auth-api fails at startup; the admin logs in **by e-mail**. |
| `AdminUser__Password` | `appsettings.Local.json` | — (**never set**) | optional | plain (a dev value) | Read **only** in Development and Testing, so the host dev loop and the test suites keep a known admin login. Every other environment ignores it and logs warning `2352`. Neither compose file passes it, on purpose. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `http://localhost:4317` (launchSettings → the compose aspire-dashboard) | `http://10.60.0.1:4317` (the box's Alloy agent) | optional | plain | Empty = no exporter at all. The protocol is fixed to `grpc` in `compose.hetzner.yaml`. See [Observability](#observability--monitoring). |

### tms-api

| Variable | local-dev | Staging / Production | Required? | Source | Notes |
|---|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` | `Production` | ✅ all | plain | Gates fail-fast validation + the CORS policy. |
| `ASPNETCORE_URLS` | `https://localhost:5002` (launchSettings) | `http://+:8080` | ✅ all | plain | Host dev Kestrel (native dev cert); deployed it serves HTTP only (Caddy owns TLS). |
| `ConnectionStrings__TranslationDatabase` | `…;Database=lotro_translation;…;Password=changeme` (appsettings.Development) | Neon: `Host=…;Database=lotro_translation;Username=…;Password=…;Ssl Mode=Require;Timeout=60` | ✅ all | **secret** | TMS write context. Same Neon format rules as the auth string. Here `Timeout=60` is the TMS API's own limit for opening a connection. |
| `Auth__Issuer` | `https://localhost:5003` | `https://auth.lotro-translator.pl` | ✅ all | plain | Must equal auth `OpenIddict__Issuer` (the token `iss`); tokens are rejected otherwise. No user name or password, in every environment (#1156). |
| `Auth__Authority` | — (unset → falls back to `Issuer`) | `https://auth.lotro-translator.pl` | optional | plain | Back-channel for OIDC metadata + JWKS. The dev host run relies on the fallback to `Issuer`. Deployed: must be `https` (OpenIddict rejects plain HTTP in Production) and reachable from the container, i.e. the **public Caddy origin**, never `http://auth-api:8080`. No user name or password, in every environment (#1156). |
| `Auth__Audience` | `lotrokoniecdev-api` | `lotrokoniecdev-api` | ✅ all | plain | Default in base `appsettings.json`. |
| `Cors__AllowedOrigins__0` | — (AllowAnyOrigin) | `https://lotro-translator.pl` | ✅ non-dev | plain | Bare origin = Frontend public URL. |
| `ForwardedHeaders__KnownNetworks__0` | — (dev skips `UseForwardedHeaders`) | `10.60.0.100/32` (Caddy's pinned static IP) | optional | plain | See the auth-api row. |
| `FrontendCaller__Key` | — (the limiter is off) | from `FRONTEND_CALLER_KEY` | ✅ non-dev | **secret** | The same key and rules as auth-api's `FrontendCaller__Key` (ADR-0054, #823). |
| `HealthCheck__Key` | — (the full `/health` is open) | from `HEALTH_CHECK_KEY` | ✅ non-dev | **secret** | The same key and rules as auth-api's `HealthCheck__Key` (ADR-0058); here the full `/health` runs the database check and the account event consumer's check. |
| `RabbitMq__Host` / `RabbitMq__Username` / `RabbitMq__Password` | `localhost` / `rabbitmq` / `changeme` (appsettings.Development) | `rabbitmq` / `rabbitmq` / from `RABBITMQ_PASSWORD` | ✅ all | **secret** (Password) | The broker and the user auth-api uses: tms-api consumes the `AccountErased` events of ADR-0065 from its own queue `tms.account-erased`. Validated at start, but tms-api **boots and serves with the broker down**: the consumer retries its connection, and the AuthSystem's outbox keeps the event until it is delivered. |
| `TranslationFileDiskCache__Directory` | — (unset → a private folder per process in the temp folder) | `/tmp/lotro-translation-files` (set in `compose.hetzner.yaml`) | optional | plain | Where full downloads of the translation file are served from (ADR-0064). Fixed in the containers, so a crash restart reuses and sweeps the one copy (about 82 MB at full size) instead of leaving one behind. It must belong to this one process; an empty value stops the boot. |
| `TranslationSaveBudget__SaveLimit` | — (default `1000`) | from `TMS_SAVE_LIMIT`, default `1000` | optional | plain | Saves one plain translator account (not admin, not reviewer) may make in the window (ADR-0072, #687, #1488). Past it the save is refused with 429. At least 1, or tms-api stops at boot. |
| `TranslationSaveBudget__SaveAlertThreshold` | — (default `500`) | from `TMS_SAVE_ALERT_THRESHOLD`, default `500` | optional | plain | From this save on, every save logs the Warning that the `lotro-translation-save-budget` alert counts. The alert shows in the daily report. Between 1 and `SaveLimit`. |
| `TranslationSaveBudget__OverwriteLimit` | — (default `100`) | from `TMS_OVERWRITE_LIMIT`, default `100` | optional | plain | Saves on a row that already has Polish, counted inside the save budget. Past it only such saves are refused; rows with no Polish still save. A copy into identical rows counts each draft it replaces, and is refused as a whole when they do not fit (#1648). Raise it for the days after a large game update, when translators correct many rows. At least 1. |
| `TranslationSaveBudget__OverwriteAlertThreshold` | — (default `50`) | from `TMS_OVERWRITE_ALERT_THRESHOLD`, default `50` | optional | plain | The overwrite Warning, as for saves. Between 1 and `OverwriteLimit`. |
| `TranslationSaveBudget__WindowHours` | — (default `24`) | from `TMS_SAVE_BUDGET_WINDOW_HOURS`, default `24` | optional | plain | The rolling window both budgets count in. 1 to 720 (30 days, the privacy policy's limit for technical data). The counts are kept in the `TranslationSaves` table, so a deploy or a restart does not reset them. Rows older than the window are deleted on the next save, by any account (#1488). |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `http://localhost:4317` (launchSettings) | `http://10.60.0.1:4317` | optional | plain | See the auth-api row. |

### frontend

Runs on the **host** in dev (`dotnet run`, ADR-0006), so its dev column is
`appsettings.Development.json` + `launchSettings.json`; it is containerized only in Staging and
Production.

| Variable | local-dev | Staging / Production | Required? | Source | Notes |
|---|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` | `Production` | ✅ all | plain | Gates the DP keyring guard. |
| `ASPNETCORE_URLS` | `https://localhost:7017` (launchSettings) | `http://+:8080` | ✅ all | plain | Deployed it serves HTTP only (Caddy owns TLS). |
| `AuthSystem__Authority` | `https://localhost:5003` | `https://auth.lotro-translator.pl` | ✅ all | plain | Drives the `/authorize` redirect (front-channel) **and** discovery/token (back-channel). |
| `AuthSystem__BaseUrl` | `https://localhost:5003/` | `https://auth.lotro-translator.pl/` | ✅ all | plain | Auth origin (trailing slash). Must be the same origin as auth's `OpenIddict__Issuer`: see [consistency rule 2](#consistency-rules-that-bite). |
| `AuthSystem__ClientId` | `lotrokoniecdev-frontend` | `lotrokoniecdev-frontend` | ✅ all | plain | Must match the OpenIddict web-client id. Comes from the image's `appsettings.json`; compose does not pass it, so a rollback image keeps its own id (ADR-0074). |
| `AuthSystem__ClientSecret` | `dev-frontend-secret-min-32-characters-long` | from `FRONTEND_CLIENT_SECRET` | ✅ non-dev | **secret** | Sent on the code exchange, the refresh and the revoke, never to the browser (ADR-0074). Must equal auth-api's `OpenIddict__FrontendClientSecret`; compose reads both from the one variable. ≥ 32 chars; boot fails without it outside Development/Testing. |
| `AuthSystem__CallbackPath` | `/callback` | `/callback` | ✅ all | plain | Origin + this must be registered in auth `RedirectUris`. |
| `AuthSystem__SignedOutCallbackPath` | `/signout-callback-oidc` | `/signout-callback-oidc` | ✅ all | plain | Origin + this must be in auth `PostLogoutRedirectUris`. |
| `AuthSystem__Scopes` | `openid,email,profile,roles,api,offline_access` | same | ✅ all | plain | At least one scope. |
| `TranslationSystem__BaseUrl` | `https://localhost:5002/` | `https://tms.lotro-translator.pl/` | ✅ all | plain | TMS API origin (trailing slash). |
| `DataProtection__KeyRingPath` | — (host default) | `/keys` | ✅ non-dev | plain | Persistent volume (`frontend-keys`, ADR-0005); without it antiforgery and auth cookies break on every deploy. |
| `AuthSystem__CallerKey` | — (the auth limiter is off) | from `FRONTEND_CALLER_KEY` | ✅ non-dev | **secret** | Sent with the visitor's address on every auth API call (ADR-0054). Must equal auth-api's `FrontendCaller__Key`; compose reads both from the one variable. Same format rules as there. |
| `TranslationSystem__CallerKey` | — (the TMS limiter is off) | from `FRONTEND_CALLER_KEY` | ✅ non-dev | **secret** | Sent with the visitor's address on every TMS API call (ADR-0054, #823). Must equal tms-api's `FrontendCaller__Key`: the same one variable again. |
| `ForwardedHeaders__KnownNetworks__0` | — (dev skips `UseForwardedHeaders`) | `10.60.0.100/32` (Caddy's pinned static IP) | optional | plain | See the auth-api row. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `http://localhost:4317` (launchSettings) | `http://10.60.0.1:4317` | optional | plain | See the auth-api row. |

### migrator

A one-shot job that reads only the two connection strings (see
[Database migrations](#database-migrations)):

| Variable | local-dev | Staging / Production | Required? | Source | Notes |
|---|---|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` | `Production` | ✅ all | plain | |
| `ConnectionStrings__TranslationDatabase` | from `POSTGRES_PASSWORD` | the Neon TMS string | ✅ all | **secret** | TMS write context (`lotro_translation`). |
| `ConnectionStrings__AuthDatabase` | from `POSTGRES_PASSWORD` | the Neon Auth string | ✅ all | **secret** | Auth context (`lotro_auth`). |

### Box-identity variables (not secrets)

These decide **which environment a box is**. The full list with placeholders is in
`.env.hetzner.example`:

- `COMPOSE_PROJECT_NAME` (`lotro-prod` | `lotro-staging`), `IMAGE_NAMESPACE`, `IMAGE_TAG`,
  `DOMAIN_APP` / `DOMAIN_AUTH` / `DOMAIN_TMS`, `ACME_EMAIL`.
- `TKS_DOMAIN_*`: the guest TheKittySaver vhosts.
- `DOMAIN_APP_WWW` / `TKS_DOMAIN_APP_WWW`: the www names. Caddy answers them with a 301 to the same
  path and query on `DOMAIN_APP` / `TKS_DOMAIN_APP` (#1417). **Prod only**
  (`www.lotro-translator.pl`, `www.uratujkota.pl`). Staging keeps the inert compose defaults,
  because its www names have no DNS record. Set `TKS_DOMAIN_APP_WWW` only together with
  `TKS_DOMAIN_APP`: `caddy validate` does not check either pair. When you add or change one outside
  a deploy, add the value to `/opt/lotro/.env`, then re-apply the running tag (the `IMAGE_TAG` line
  in that file) with the check in [Deploy or roll back by hand](#deploy-or-roll-back-by-hand):
  `deploy.sh` pulls the tag again, so a tag moved since its deploy would slip in without it. With
  the same tag the apps keep running and Caddy is recreated, so the sites on the box stop for a few
  seconds.

  Never `docker compose up -d caddy` for this: it skips the validate gate in `deploy.sh`, and a
  Caddy that does not start takes every site on the box down.
- `DOMAIN_OBS` / `OBS_ALLOWED_PUSH_IP` / `OBS_PUSH_USER`: the observability ingest vhost, on the
  **backend box only**. The other box keeps the inert compose defaults (#755).
- `XROBOTS`: Caddy stamps it as `X-Robots-Tag` on every LOTRO vhost that serves pages (#531), so
  not on the www redirect. Prod leaves it unset (→ `all`, a no-op); the **staging box sets
  `XROBOTS="noindex, nofollow"`**, so the public staging trio is never indexed as a copy of prod.
  The TKS vhosts are left out, because TKS sets the header in its own app
  (koniecdev/TheKittySaver#390).
- `OOM_SCORE_ADJ_APP`: **opposite on the two boxes**, `500` on staging and `0` on prod (see
  [Memory pressure](#memory-pressure-who-the-kernel-kills-first)). The observability project's
  `/opt/obs/.env` has `OBS_ALLOY_OOM_SCORE_ADJ`, which inverts the same way (`-300` staging, `300` prod).

## Secrets

### Where they live

The live values sit in **`/opt/lotro/.env`** on each box (`chmod 600`, owner `deploy`): **one file
per box**, because one box = one environment. Compose reads it automatically, so no `--env-file`.
The tracked template with every key and placeholder values is **`.env.hetzner.example`**.

**A new required variable lands on a box before the change that needs it.** Put it into the staging
`.env` before the merge, and into the prod `.env` before the promotion. Compose refuses to render
without a required variable (`${VAR:?}`), so `deploy.sh` stops at its first gate and the old release
keeps serving, but the deploy is red until the value is there.

Two pieces of key material live **outside** `.env` and outside the DB: the `auth-keys` and
`frontend-keys` **Data Protection keyring volumes**. Nothing mints them. Losing a volume invalidates
every auth cookie and OIDC correlation state (everyone signs in again), which is why they are named
volumes and not bind mounts.

### Secret material — source of truth and how to rotate

| Variable | Read by | Source of truth | (Re)mint / rotate |
|---|---|---|---|
| `ConnectionStrings__AuthDatabase` | migrator, auth-api | **Neon**: the environment's project (prod: `lotro-translator-prod`; staging has its own, ADR-0018), DB `lotro_auth` | Neon console → Roles → *Reset password* → rebuild the string by hand, in the format the [auth-api matrix](#auth-api) shows (keyword form, `Ssl Mode=Require`, `Timeout=20`). |
| `ConnectionStrings__TranslationDatabase` | migrator, tms-api | same Neon project, DB `lotro_translation` | same, in the format the [tms-api matrix](#tms-api) shows (`Timeout=60`) |
| `OpenIddict__SigningKey__RsaPrivateKeyXml` | auth-api | **regenerate**: no copy exists anywhere else | Take the line from [`gen-openiddict-keys`](#openiddict-production-keys-auth-api) into the box `.env`. Pure config (never stored in the DB), so a rotation invalidates issued tokens and everyone signs in again. auth-api can also read `OpenIddict__SigningKey__PreviousRsaPrivateKeyXml` to keep old tokens valid during a rotation (`OpenIddictSettings`), but `compose.hetzner.yaml` does not pass it. |
| `OpenIddict__EncryptionKey__Key` | auth-api | regenerate | same script, same effect. |
| `OpenIddict__ApiClientSecret` | auth-api (**seeds** the `lotrokoniecdev-api` client row) | regenerate | same script, **but the DB row wins on restart: a rotation needs the [reseed](#reseed-traps--the-auth-seeder-is-create-if-missing).** Must stay equal to the `SMOKE_CLIENT_SECRET` GitHub secret of the same environment. |
| `FRONTEND_CLIENT_SECRET` (→ auth-api `OpenIddict__FrontendClientSecret`, frontend `AuthSystem__ClientSecret`) | auth-api (**seeds** a hash into the `lotrokoniecdev-frontend` client row), frontend | **box-local**: `openssl rand -base64 32`, one per environment (the same script mints it) | The website's client secret (ADR-0074). **Required**: compose refuses to render without it, and both apps refuse to boot outside Development/Testing. **Never change it without the [reseed](#reseed-traps--the-auth-seeder-is-create-if-missing)**: the frontend would send the new value while the row keeps the old hash, so every sign-in and every renewal is refused, and smoke does not see it (its token leg uses `lotrokoniecdev-api`). A leaked value lets its holder redeem the website's codes and refresh tokens from outside our boxes, which PKCE and the rolling refresh tokens still limit: rotate it. |
| `Email__Username` | auth-api | **Brevo** dashboard → SMTP & API → SMTP keys | The SMTP **login**, shaped `<id>@smtp-brevo.com`, **not** the Brevo account e-mail, which fails the handshake with `535`. |
| `Email__Password` | auth-api | **Brevo** (the owner pastes it) | Generate a new SMTP key in Brevo. Brevo shows it **once**, so a lost key is generated again, never recovered. |
| The admin password | the admin `Users` row | **the admin's own password manager**, never a file on the box | Not a `.env` value (ADR-0056): the seeder creates the admin without one. The first password and every rotation go through the reset mail ([Admin account](#admin-account--first-sign-in-and-rotation)). A box `.env` that still has an `AUTH_ADMIN_PASSWORD` line predates #696: follow the migration steps there. |
| `RABBITMQ_PASSWORD` (→ auth-api and tms-api `RabbitMq__Password` **and** the broker's `RABBITMQ_DEFAULT_PASS`) | rabbitmq, auth-api, tms-api | **box-local**: `openssl rand -base64 24` | ⚠️ The broker applies `RABBITMQ_DEFAULT_PASS` on **first boot only** (empty data volume), so editing `.env` later changes what the apps send but **not** what the broker expects. Rotate in lockstep: `docker compose -f compose.hetzner.yaml exec --user rabbitmq rabbitmq rabbitmqctl change_password rabbitmq '<new>'` → update `.env` → `docker compose -f compose.hetzner.yaml up -d auth-api tms-api`. Leave tms-api out and it keeps working until its next reconnect, then is refused for good while erasures wait in its queue (ADR-0065), until the alert `lotro-broker-consumer-detached` mails (#1087). |
| `FRONTEND_CALLER_KEY` (→ auth-api and tms-api `FrontendCaller__Key`, frontend `AuthSystem__CallerKey` **and** `TranslationSystem__CallerKey`) | auth-api, tms-api, frontend | **box-local**: `openssl rand -base64 32`, one per environment (not one per API) | Lets both APIs rate-limit a frontend call on the visitor's forwarded address instead of on the frontend container (ADR-0054). Put a new value into the box `.env` and redeploy: all three services read the same line, so they disagree only during the restart, and a call in that window only counts against the frontend's own bucket. **Required**: compose refuses to render without it, and all three apps refuse to boot outside Development/Testing. Write it **unquoted**. A key with whitespace at either end, a line break or a non-ASCII character (a pasted non-breaking space) stops all three apps at boot, because such a key cannot match the header the APIs compare it with; a tab is refused too, to keep one simple rule (#857, #877). A leaked key lets its holder dodge the three auth back-channel limits and the TMS API's one limit by inventing addresses, and nothing more: rotate it. |
| `HEALTH_CHECK_KEY` (→ auth-api and tms-api `HealthCheck__Key`) | auth-api, tms-api, **and on the prod box the daily health ping** | **box-local**: `openssl rand -base64 32`, one per environment (not one per API) | Opens the full `/health` (ADR-0058); without it both APIs answer 404 there and run no check. **Required**, with the same format rules as `FRONTEND_CALLER_KEY`. **Prod only: the same value is the `PROD_HEALTH_CHECK_KEY` repository secret** the daily health ping sends. Set or rotate it without the value reaching argv or the screen: `ssh deploy@<prod-box> "grep '^HEALTH_CHECK_KEY=' /opt/lotro/.env \| cut -d= -f2-" \| tr -d '"\r\n' \| gh secret set PROD_HEALTH_CHECK_KEY` (gh reads stdin when there is no `--body`; **never `--body -`**). The command copies the raw `.env` line, so write the value **unquoted**: `tr` drops double quotes, but single quotes would reach the secret and turn the ping red. Rotate: new value into the prod `.env` → redeploy → that command. Between the two steps the ping gets 404 and goes red, so rotate outside its 06:40 UTC slot. A leaked key lets its holder run the database, SMTP and broker checks at will, and nothing more: rotate it. |
| `OBS_PUSH_PASSWORD` (prod `/opt/obs/.env`) ↔ `OBS_PUSH_PASSWORD_HASH` (staging `/opt/lotro/.env`) | the prod agent (Alloy, `ship.agent.alloy`) ↔ the staging Caddy's ingest vhost | **box-local**: `openssl rand -base64 24`; hash it with `docker run --rm -it caddy:2-alpine caddy hash-password` (it prompts, never on argv) | One password in two forms; the plaintext exists on the prod box only. Rotate hash first: new hash into the staging `.env` → `deploy.sh` (reloads Caddy) → new password into the prod `.env` → `docker compose -f compose.observability.yaml up -d` in `/opt/obs`. **Telemetry sent in between is lost, not delayed**: all three writers treat a 401 as permanent and drop the batch. So pick a window you accept a hole in, or give the vhost a second `basic_auth` account first so the two credentials overlap. **Single-quote the hash in `.env`**: see [Bringing up the prod agent](#bringing-up-the-prod-agent-the-agent-only-role) step 3, which also has the probe that proves it landed. |
| `BACKUP_ENCRYPTION_KEY` (prod box only) | `backup.sh` | **the owner's password manager** first, then the [paper sheet](#the-paper-sheet), then the prod `.env`: `openssl rand -base64 32` | The one value here that cannot be minted again: without it every dump in both buckets is unreadable ([Database backups](#database-backups)). Rotate: put the new key into the password manager **next to** the old one, print the paper sheet again, then put it into `.env`. Keep the old key for 32 days, until both lifecycle rules have deleted the last dump encrypted with it. |
| `BACKUP_R2_ACCESS_KEY_ID` / `BACKUP_R2_SECRET_ACCESS_KEY` (prod box only; `BACKUP_R2_ACCOUNT_ID` and `BACKUP_R2_BUCKET` beside them are not secret) | `backup.sh` | **Cloudflare** → R2 → Manage API tokens: the Account API token `lotro-prod-backup`, Object Read & Write on `lotro-backups-prod` only | Cloudflare shows the secret **once**. Rotate: create a token with the same settings → replace both lines in `.env` → `bash /opt/lotro/backup.sh; echo $?` must print "every database landed in R2 … and B2 …" and end with 0 → delete the old token. The bucket lock rule stops any token from overwriting or deleting a dump younger than 29 days, so a leaked token can read encrypted dumps and add objects, but cannot wipe the backups. |
| `BACKUP_B2_ACCESS_KEY_ID` / `BACKUP_B2_SECRET_ACCESS_KEY` (prod box only; `BACKUP_B2_REGION` and `BACKUP_B2_BUCKET` beside them are not secret) | `backup.sh` | **Backblaze B2**: the application key `lotro-prod-box`, `listFiles`, `readFiles` and `writeFiles` on `lotro-backups-prod` only, made with `b2_create_key` ([B2 wiring](#b2-wiring-once-prod-owner), step 3) | B2 shows the secret **once**, in the answer of `b2_create_key`. Rotate: a throwaway master key and the `b2_create_key` line for `lotro-prod-box` of [B2 wiring](#b2-wiring-once-prod-owner) step 3 → replace the `BACKUP_B2_ACCESS_KEY_ID` and `BACKUP_B2_SECRET_ACCESS_KEY` lines in `.env` → step 4 → delete the old key and make a new master key (step 6) → `bash /opt/lotro/backup.sh; echo $?` must print "every database landed in R2 … and B2 …" and end with 0. The compliance lock stops every key, the master key included, from deleting or unlocking a dump younger than 29 days, so a leaked box key can read encrypted dumps, add and hide files, and use up the free tier, but cannot wipe the backups. |
| `SMOKE_CLIENT_SECRET` *(GitHub secret, per environment — **not** a box variable)* | `scripts/smoke.sh`, CD | == `OpenIddict__ApiClientSecret` of that environment | `gh secret set SMOKE_CLIENT_SECRET --env <staging\|production> --body "$VALUE"`. **Never `--body -`**: gh takes `-` literally and the smoke then gets 401. |
| `HETZNER_SSH_KEY` *(GitHub secret, per environment — **not** a box variable)* | CD over ssh (`deploy.yml`) | generated for CD, one key per box | The `deploy` user's key, never `root`'s. Mint + install + pin the host key: [One-time setup per environment](#one-time-setup-per-environment). |

### OpenIddict production keys (auth-api)

`scripts/gen-openiddict-keys.sh` (PowerShell: `scripts/gen-openiddict-keys.ps1`) prints a comment
line and six `KEY=VALUE` lines:

```
# Generated by scripts/gen-openiddict-keys.sh — keep secret, never commit.
OpenIddict__EncryptionKey__Key=<base64 of a 32-byte key>
OpenIddict__ApiClientSecret=<48 hex chars>
OpenIddict__SigningKey__RsaPrivateKeyXml=<base64 of RSA.ToXmlString(true), 2048-bit>
FRONTEND_CALLER_KEY=<base64 of 32 random bytes>
HEALTH_CHECK_KEY=<base64 of 32 random bytes>
FRONTEND_CLIENT_SECRET=<base64 of 32 random bytes>
```

`scripts/up-prod.sh` uses it to fill a new `.env.prod`. For a box `.env`, put each value into its
empty line from `.env.hetzner.example`. **For a rotation, copy only the line you rotate.** Never
append the whole output to a live box `.env`: it would also change the API client secret, the caller
key, the health check key and the website's client secret, and each of those has its own rotation
steps in the table above.

Manual equivalents for the two simple ones (if you cannot run the script):

```bash
openssl rand -base64 32        # OpenIddict__EncryptionKey__Key  (256-bit symmetric key)
openssl rand -hex 24           # OpenIddict__ApiClientSecret     (48 chars, ≥ the 32 minimum)
```

`RsaPrivateKeyXml` is base64 of .NET's `RSA.ToXmlString(true)` for a ≥2048-bit key. The script does
the PEM → .NET XML conversion (it needs `openssl` + `python3`); use the script rather than doing it
by hand.

### E-mail deliverability — the sender must be one Brevo is authorised to send as

`Email__SenderEmail` is not a free-text label. It must be an address on a domain **authenticated in
Brevo**, in the Brevo account whose SMTP key the box uses. Since 2026-11-20 both boxes send as
`no-reply@lotro-translator.pl`.

**What the domain has in DNS** (at webio.pl, checked on 2026-11-22):

| Name | Record | Why |
|---|---|---|
| `lotro-translator.pl` | TXT `brevo-code:…` | Brevo's proof that we own the domain |
| `brevo1._domainkey`, `brevo2._domainkey` | CNAME to Brevo's DKIM keys | Brevo signs every mail for our domain |
| `_dmarc` | TXT `v=DMARC1; p=none; rua=mailto:rua@dmarc.brevo.com` | reports only for now; #1505 makes it stricter |

There is no SPF record of ours. Brevo sends from its own return-path domain, so DMARC passes on the
DKIM signature alone. There is no MX record either, so no mail reaches an address on our domain. With
`Email__ReplyTo` set, a reply to an account mail goes to that address. With no value, it goes to the web
server, which takes no mail, and bounces only after the sender's retries (#1487).

**Never use a single sender.** Brevo can also verify one address instead of a domain. Do not use
that: with the old Gmail single sender, Brevo sent our mail from a `…brevosend.com` address with no
signature of ours, and WP Poczta refused it as spam (`554 5.3.0`, #1484).

**Why a wrong sender stays invisible:**

1. Brevo's relay accepts the message, so the app counts it as sent.
2. The deep auth `/health` SMTP check only opens a TCP connection to the relay. `/health/ready` has
   no SMTP check at all.
3. The receiver may refuse the mail or drop it. Brevo's log shows a refusal (as a soft bounce).
   Only a real inbox shows a silent drop or a move to spam.
4. Nothing confirms an account whose mail is lost. A failed outbox send is retried and then parked
   ([the dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq)). A resend goes out
   directly, so a failed one is logged (2282, next to a 3100–3102 line) but never parked. A send
   that "succeeded" leaves only line 3104, which means that Brevo took the mail, and the person stays
   at *"potwierdź adres e-mail"*.

That is how both prods shipped with `no-reply@lotro-translator.pl` before the domain had any records
(#491), and how WP refused the single sender (#1484).

**For any new sender, Brevo account or provider: authenticate first, switch second.** Add the domain
in Brevo (Settings → Senders, domains, IPs → Domains), publish the records it prints, and wait until
Brevo shows the domain as authenticated. Only *then* change `Email__SenderEmail` in `/opt/lotro/.env`
and `GF_SMTP_FROM_ADDRESS` in `/opt/obs/.env` (Grafana runs on the staging box), as `deploy`, never
as root ([Gotchas](#gotchas)). Recreate the
containers, because a plain `restart` keeps the old value:
`cd /opt/lotro && docker compose -f compose.hetzner.yaml up -d --force-recreate --no-deps auth-api`
on each box, and
`ssh lotro-staging 'cd /opt/obs && docker compose -f compose.observability.yaml up -d --force-recreate grafana'`.
Then run the check below for both senders.

**The check after any change of sender, Brevo account or DNS.** `smoke.sh` and the health probes
cannot see this; only delivery proves delivery.

```bash
dig +short TXT lotro-translator.pl @ns1.webio.pl         # the brevo-code line
dig +short TXT _dmarc.lotro-translator.pl @ns1.webio.pl  # v=DMARC1; p=…
dig +short CNAME brevo1._domainkey.lotro-translator.pl @ns1.webio.pl
dig +short CNAME brevo2._domainkey.lotro-translator.pl @ns1.webio.pl
# the same four against @ns2.webio.pl
```

Then ask for a password reset of an account you own, on the changed box, to a Gmail address. Never
make a test sign-up on prod: the test account would sit among real users' data, and deleting it
takes 14 days. In Gmail, "Show original" must show `dkim=pass header.i=@lotro-translator.pl` and
`dmarc=pass (…) header.from=lotro-translator.pl`, as the prod mail of 2026-11-20 did. The `spf=pass`
part names Brevo's own domain (`smtp.mailfrom=…@….sender-sib.com`), and that is expected. Last,
Brevo's log must show the mail as **Delivered**. For a new `GF_SMTP_FROM_ADDRESS`, also get one
alert mail out (a test from Grafana's `owner-email` contact point, or the next real alert) and see
it as **Delivered** in Brevo's log: the password reset does not prove Grafana's sender.

**When someone says an account mail never came:**

1. Find the account id with read-only SQL on `authsystem."Users"`, with
   `"NormalizedEmail" = upper('<address>')`, and note `EmailConfirmed`.
2. Loki (Grafana on the staging box → **Explore** → Loki; 14 days, best effort): search the auth-api
   lines for the account id.

   ```logql
   {project="lotrokoniecdev", box="lotro-prod", container=~".*auth-api.*"} |= `<account id>`
   ```

   (`box="lotro-staging"` for staging.) Line 3100 is one failed attempt ("attempt N of M"); the
   send failed when the last attempt fails, or on 3101 or 3102. 3101 carries the server's refusal
   text. Line 2282 means a resend failed. Line 2624 means the person tried to sign in while
   unconfirmed. Do not search by the full address: the logs mask it (`a***@wp.pl`). Line 3104 means
   Brevo took a mail. It holds only the subject, so match it by its time. With no 3104, look for a
   request over the mail budget (2273, 2283 and 2712: nothing was sent) and for a failed try (2333 and
   2334; 2339 means the mail is parked). In an e-mail change, four lines mean that the new address got
   no confirmation link on purpose: 2521 (the account had already moved), 2525 (that address has an
   account, whose owner got a notice), 2526 (it is reserved for somebody's undo link) and 2527 (the
   account changed after the request, for example its password, or an older version wrote the message:
   the person asks for the change again). With none of these, the mail is still in the outbox. For a mail
   from the outbox, check that no row waits
   (`SELECT count(*) FROM authsystem."OutboxMessages" WHERE "ProcessedOn" IS NULL`), that the
   broker is up ([Message broker](#message-broker-rabbitmq)), and
   [the dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq).
   When step 1 finds no account, or Loki shows nothing for its id, the app may not have sent the
   mail at all: a request over the mail budget of that inbox is logged only with the masked address
   (2273 sign-up, 2283 resend, 2712 password reset). Search for the masked form then.
3. Brevo: **Transactional → Email → Logs**, search for the full address (a part of the address finds
   nothing). A soft bounce means the receiving server refused it this time. A hard bounce or
   **Blocked** means the address is refused for good or blocked by Brevo: go to step 4. **Delivered**
   means the server took it; only the person's inbox can show a move to spam or a drop.
4. Brevo: **Settings → Transactional emails → Blocked or unsubscribed contacts**. Brevo blocks an
   address after a spam report, repeated bounces or an unsubscribe, for one sender or for all (the
   "From sender" column). Brevo adds a `List-Unsubscribe` header to every transactional mail and the
   Free plan cannot turn it off (#1486), so one click on "unsubscribe" in a mail client is enough.
   Brevo's support says an unsubscribed address gets no more transactional mail; we have not tested
   what our logs show then. **Unblock this contact** (the button in the row) sends nothing again:
   the person then asks for a new mail (the resend page, or a password reset).
5. Grafana alerts use the same sender. Never use the unsubscribe link in an alert mail: it can block
   `OBS_ALERT_EMAIL`, and with it that address's own account mail (the admin's password reset).
6. If WP refuses mail from our authenticated domain again: write to WP's postmaster, or move to
   another provider (#1486), with the Brevo log in hand.

**The alert for a sign-in before confirmation (`lotro-unconfirmed-sign-in`, #1510).** It fires when
someone types the right password for an account whose e-mail is not confirmed yet: the person signed
up, the mail did not come (or they have not clicked the link yet), and they try to sign in anyway. It
shows in [the daily report](#the-daily-report) and sends no mail (#1693). The report names only the
rule. The account id and the environment are in the rule's history
([The observability stack](#the-observability-stack) → "Which alerts mail"), never the IP address. Turn
the id into the address with `SELECT "Email", "EmailConfirmed" FROM authsystem."Users" WHERE "Id" = '<the id>';`
on the auth database and go on from step 2 above. If `EmailConfirmed` is true by then, the person
confirmed after the attempt. How the rule works:
[The observability stack](#the-observability-stack) → "The unconfirmed sign-in rule".

The alert sees only people who type the right password. It does not fire for these, and they still
reach us only when they write to us:

- a person who never tries to sign in: no line names the account;
- a person who only asks for a new link on the resend page: a successful resend writes no line that
  names the account;
- a sign-in with a wrong password: it is logged as a wrong password (2622), not as 2624, so step 2
  finds it;
- an account locked after 5 wrong passwords: for 5 minutes even the right password is logged as a
  lockout (2621), which step 2 finds too.

#### Turning on or changing the reply address

`Email__ReplyTo` must be the inbox that the privacy policy names as the one replies reach (section 04,
the Google Ireland item). Some spam filters give a mail extra points when its reply address is at a free
mail service and its sender is not (SpamAssassin: 1.2 to 2.5 points of the 5 that make a mail spam). So
turn it on on staging first, and on prod only after the staging check passes.

1. The box must already run a release whose compose file passes `Email__ReplyTo`. Before that, nothing
   reads the line. As `deploy`, never as root, set it in `/opt/lotro/.env`.
   `cd /opt/lotro && docker compose -f compose.hetzner.yaml config | grep Email__ReplyTo` must print the
   address. Then recreate auth-api:
   `docker compose -f compose.hetzner.yaml up -d --force-recreate --no-deps auth-api`.
2. Check that `GET {auth}/health/ready` answers 200. A value that is not an e-mail address stops
   auth-api at startup, and then nobody can sign in.
3. On staging, ask for a password reset of two accounts you own, one with a WP mailbox and one with a
   Gmail address. Both mails must reach the inbox, not spam, and Brevo's log must show them as
   **Delivered**. In Gmail, "Show original" must show the `Reply-To` line, `dkim=pass` and `dmarc=pass`.
4. On prod, ask for one password reset of an account you own whose mailbox is not the reply address.
   Answer the mail from that mailbox and see the answer arrive at the reply address.

To undo it, empty the value and recreate auth-api. Do that when a provider refuses the mail or files it
as spam: a lost sign-up mail is worse than a bounced reply. Then empty it in `.env.hetzner.example` too,
or a rebuilt box turns it on again, and open a ticket for the privacy policy: without the value, replies
bounce and its text is wrong.

### Reseed traps — the auth seeder is create-if-missing

`SeedAuthDatabaseAsync` (`AuthSystem.API/Extensions/DatabaseSeederExtensions.cs`) creates only what
is missing. The admin user is skipped when its e-mail **or** username already exists (the seeder
never gives the Admin role to an existing account at the admin e-mail), and each OpenIddict client is
skipped when its `client_id` already exists. The Neon DBs outlive any box, so this is the normal
case, and it means **editing `.env` and restarting silently changes nothing**:

| You changed in `.env` | What silently keeps the OLD value | Symptom |
|---|---|---|
| `OpenIddict__ApiClientSecret` | the `lotrokoniecdev-api` client row | `client_credentials` with the new secret → **401**; smoke's token leg fails |
| `FRONTEND_CLIENT_SECRET` | the hash in the `lotrokoniecdev-frontend` client row | every sign-in ends on the error page at the code exchange and every session ends at its next renewal (**401** `invalid_client`); **smoke stays green**, so only a real sign-in shows it |
| `AUTH_ADMIN_EMAIL` / `AUTH_ADMIN_USERNAME` | the admin `Users` row | a new address with the same username is skipped, with warning `2353` in the auth-api log; a new address that already belongs to a non-admin account is skipped, with warning `2354` (that row may be a stranger's account: read "Warning `2354`" under [Admin account](#admin-account--first-sign-in-and-rotation) before you delete anything); a new address that an account left less than 14 days ago, and can still undo back to, is skipped, with warning `2355`; a new address **and** a new username seed a **second** admin, and the first one keeps its role |
| `DOMAIN_APP` | the redirect + post-logout URIs of both website clients, `lotrokoniecdev-frontend` and the old `lotrokoniecdev-web` (written **only at creation**) | login bounces with `invalid_redirect_uri` |

Fix = delete the rows and let the seeder rebuild them from the current `.env`. The schema is
**`authsystem`**, and the Identity tables are **renamed** (`authsystem."Users"`, *not* `AspNetUsers`).
Delete in FK order:

```sql
DELETE FROM authsystem."OpenIddictTokens";
DELETE FROM authsystem."OpenIddictAuthorizations";
DELETE FROM authsystem."OpenIddictApplications";
-- only when replacing the admin account itself, e.g. after a typo in AUTH_ADMIN_EMAIL
-- (UserRoles cascades with the user). A password rotation never needs this: use the reset mail.
-- Never for warning 2354: that row is not the admin (see its section).
DELETE FROM authsystem."Users" WHERE "NormalizedEmail" = upper('<admin e-mail>');
```

```bash
# Recreated, not restarted: `restart` keeps the environment the container was created with, so a value
# you changed in .env would not reach it, and the seeder would write the OLD one. The frontend is
# recreated too, so it sends a new FRONTEND_CLIENT_SECRET at the same moment the row gets it.
docker compose -f compose.hetzner.yaml up -d --force-recreate --no-deps auth-api frontend   # seeder runs at startup, recreates the rows
```

This signs out every user (their tokens are gone): free before launch, a real outage after it.

### Admin account — first sign-in and rotation

The `Admin` role reaches the whole distribution path to players: imports, approvals and game
versions, among others. No page in the product grants that role: the seeder is the only place it
comes from. Set these values in the box `.env` to seed the admin on the next auth-api start; leave
the e-mail blank to skip:

```
AUTH_ADMIN_USERNAME=…        # letters + digits only (^[a-zA-Z0-9]+$) — ADR-0022; blank = "admin"
AUTH_ADMIN_EMAIL=…           # a mailbox the operator reads: the first password arrives there
```

The username is a display-only handle; the admin **logs in by e-mail + password**. A username with
`-`, `.`, `_`, spaces or diacritics fails Identity's `AllowedUserNameCharacters` and stops auth-api
at startup (loud, by design).

**There is no admin password in the `.env` (ADR-0056).** The seeder creates the admin without a
password, so nobody can sign in to it until someone opens the reset mail. auth-api logs event `2351`
("Seeded the admin account … without a password") when it does this. The ADR says what this does and
does not protect: the `.env` still holds the OpenIddict signing key and the Neon connection strings,
and anyone who can read that file is already stronger than any admin password.

**Before the first sign-in, prove that mail works.** The admin gets its password through the same
mail path as every translator's confirmation: outbox → RabbitMQ → Brevo. If registration mail does
not arrive on this box, the admin mail will not arrive either, so fix that first
([E-mail deliverability](#e-mail-deliverability--the-sender-must-be-one-brevo-is-authorised-to-send-as),
[the dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq)). There is no second channel.

**First sign-in, and every rotation after it** (the same four steps):

1. Open `https://auth.<env domain>/Account/ForgotPassword`, or the login page's link
   **"Nie pamiętam hasła →"**.
2. Type the admin e-mail **exactly**, with no trailing space. The page does not trim the address, so
   a pasted space shows the normal "Jeśli konto istnieje…" panel and sends nothing.
3. Open the mail, follow the link and set a long random password from a password manager. Never
   write it into the `.env`, a ticket, the wiki or a public channel. The prod admin must never use
   the same password as staging. Nothing in the code checks that, so it is up to you.
4. Sign in with it. A reset also revokes every session the admin had (ADR-0049), which is the point
   of a rotation. An access token that was already issued keeps working until it expires, which takes
   at most five minutes.

A successful reset also ends a lock that wrong passwords set (#1661), so the new password works at
once. If the sign-in right after it still shows "Nieprawidłowy e-mail lub hasło.", somebody may have
**locked the account again**: five wrong passwords lock it for 5 minutes, and anyone who knows the
admin address can cause that. Wait 5 minutes and try again before you start another rotation. A reset
does not unlock an account that you froze by hand
([Rows vandalised on Tuesday, now it is Friday](#rows-vandalised-on-tuesday-now-it-is-friday)): unlock
that one yourself.

Two limits apply to the reset page, and they look different:

- **per account:** 3 mails per 15 minutes. A fourth request shows the normal panel and sends
  nothing;
- **per address (IP):** 3 form posts per 15 minutes. A fourth post from the same machine gets the
  **"Za dużo prób"** page (HTTP 429), which names the longest wait. The limit may be free again
  sooner.

Wait out that window before you blame delivery.

**Migrating a box seeded before #696.** Its admin row still has the password that was in
`AUTH_ADMIN_PASSWORD`, and the seeder does not remove it, because it skips an admin that already
exists. Rotate first, then remove the line, in this order:

1. Do the four steps above for the box's admin. The old password stops working the moment the reset
   succeeds. Check it: sign in with the old one and get the generic error.
2. Delete the line as the `deploy` user, so the file stays owned by `deploy` and CD can still read it
   (never edit it as root). The second command must print `0`. No restart is needed: neither compose
   file reads the line.

   ```bash
   ssh lotro-<env> "sudo -u deploy sed -i '/^AUTH_ADMIN_PASSWORD=/d' /opt/lotro/.env"
   ssh lotro-<env> "sudo -u deploy grep -c '^AUTH_ADMIN_PASSWORD=' /opt/lotro/.env"
   ```
3. Clean up the other copies of the old value. It is a leaked password now:
   - the `ADMIN_PASSWORD` GitHub secret and the `ADMIN_EMAIL` / `ADMIN_USERNAME` variables are
     leftovers from the Azure era (ADR-0013 calls them unused). Delete them;
   - any backup of the box `.env` still holds it;
   - if the value was ever reused anywhere else, change it there too.
4. Remember that a whole-database restore brings the old password back: after
   [Neon is gone](#neon-is-gone-whole-database-restore) from a dump older than the rotation, rotate
   again. A Neon branch restore ([PITR or a pre-migration snapshot](#procedure)) does not: it puts
   auth back as it was just before the restore, either as a whole or by copying back every account
   whose security stamp moved, and a password change moves the stamp. The exception is a damaged
   export, when its step 4 redoes deletions by hand: then rotate again too.

**Warning `2353`: the admin username belongs to a different address.** The seeder logs it on every
start when `AUTH_ADMIN_EMAIL` matches no account but `AUTH_ADMIN_USERNAME` is taken. There are two
causes, and they need opposite fixes. Look at the row first:

```sql
-- NormalizedUserName, because the seeder's check ignores case: "Admin" blocks "admin" too.
SELECT "UserName", "Email", "PasswordHash" IS NULL AS no_password FROM authsystem."Users" WHERE "NormalizedUserName" = upper('<admin username>');
```

- **The admin changed its own address in the product.** The row has the real address and a
  password. Put the new address into `AUTH_ADMIN_EMAIL`, or ignore the warning. **Never delete this
  row.** It is the live admin.
- **A typo in `AUTH_ADMIN_EMAIL` at the first seed.** The row has the misspelled address and no
  password, because nobody could ever receive its reset mail. A real address with no password is
  **not** this case: a cancelled deletion or an undone e-mail change also clears the password. If
  you receive mail at that address, it is the live admin, so reset it instead. Delete the row only
  when the address is really misspelled (see the
  [reseed traps](#reseed-traps--the-auth-seeder-is-create-if-missing)), fix the `.env` and recreate
  auth-api with the command there.

**Warning `2354`: the admin address belongs to an account without the Admin role.** The seeder logs
it on every start when `AUTH_ADMIN_EMAIL` matches an account that is not an admin, and leaves that
account as it is. It never promotes an account it did not create itself: it cannot tell your own
account from a stranger's registration at a mistyped address (#839). Look at the row first:

```sql
SELECT "Id", "UserName", "EmailConfirmed", "PasswordHash" IS NULL AS no_password, "EmailChangeRevertTo" IS NOT NULL AS undo_armed FROM authsystem."Users" WHERE "NormalizedEmail" = upper('<admin e-mail>');
```

**The address is not one you read** (a typo, or someone else's address): fix `AUTH_ADMIN_EMAIL` and
recreate auth-api (the command under [Reseed traps](#reseed-traps--the-auth-seeder-is-create-if-missing);
a plain `restart` keeps the old value). **Never delete that row.** It is a real person's account, and an admin seeded at
their address would get its first password from their inbox.

**It is your address.** Give the row the role by hand **only** when it is confirmed, has no password
and has no armed undo link. That is what an admin half-made by a crash before #839 looks like: only
the admin inbox can give it a password. `EmailConfirmed` alone is **not** enough. An e-mail change
moves someone else's account onto your address, with their password, as soon as you click the
confirm link it mails you, and its undo link can later take the row back, role included (ADR-0048).
The statements below end any session still open on the row, then grant the role only when all three
conditions hold. Granting a role does not change the security stamp. A refresh token that survived
is refused at its next refresh, because its roles no longer match the account's (#1488), but a
sign-in cookie that survived would get the Admin role at the next sign-in. Changing the stamp
ends both the auth cookie and every refresh token (#848); the deletes are a second layer.

```sql
UPDATE authsystem."Users" SET "SecurityStamp" = gen_random_uuid()::text
WHERE "Id" = '<Id from the SELECT>'
  AND "EmailConfirmed" AND "PasswordHash" IS NULL AND "EmailChangeRevertTo" IS NULL;
DELETE FROM authsystem."OpenIddictTokens" WHERE "Subject" = '<Id from the SELECT>';
DELETE FROM authsystem."OpenIddictAuthorizations" WHERE "Subject" = '<Id from the SELECT>';
-- INSERT 0 1: granted. INSERT 0 0: the row is not safe to promote, so delete it instead (below).
INSERT INTO authsystem."UserRoles" ("UserId", "RoleId")
SELECT u."Id", r."Id" FROM authsystem."Users" u, authsystem."Roles" r
WHERE u."Id" = '<Id from the SELECT>'
  AND u."EmailConfirmed" AND u."PasswordHash" IS NULL AND u."EmailChangeRevertTo" IS NULL
  AND r."NormalizedName" = 'ADMIN';
```

Then set the password through the reset mail, as for any new admin (the four steps above).

When the INSERT refuses a row at your address, what to do depends on whose account it is:

- **`undo_armed` is true.** An e-mail change moved someone else's account onto your address. Its owner
  can take it back with the undo link for 14 days after the change. The row stays `undo_armed` after
  that too, so treat it the same way: do not delete it. Put another address into
  `AUTH_ADMIN_EMAIL` and recreate auth-api (the command under Reseed traps).
- **`EmailConfirmed` is false.** Nobody proved they own the address. Delete the row and restart
  auth-api, so the seeder creates the admin.
- **Your own translator account, with a password.** Delete it and restart, or put another address
  into `AUTH_ADMIN_EMAIL` if you want to keep that account. A confirmed account with a password that
  is not yours is someone else's: treat it like the first case.

Delete by the `Id`, not by the address: the stored address can differ from the `.env` in letter case.

```sql
-- UserRoles cascades with the user.
DELETE FROM authsystem."Users" WHERE "Id" = '<Id from the SELECT>';
```

**Warning `2355`: an account can still undo an e-mail change back to the admin address.** The seeder
logs it on every start when `AUTH_ADMIN_EMAIL` matches no account and `AUTH_ADMIN_USERNAME` is free,
but an account moved off that address less than 14 days ago and its undo link still works (#849). An
admin created at that address would make the undo link fail for good, so the seeder skips it. (When
the admin itself changed its address, you get warning `2353` instead, because its username is
taken.) Look at the account that holds the address:

```sql
-- Only undo links that still work: older ones, or rows from before #684 with no timestamp, reserve nothing.
SELECT "Id", "UserName", "Email", "EmailChangeRevertArmedAt" FROM authsystem."Users" WHERE "NormalizedEmailChangeRevertTo" = upper('<admin e-mail>') AND "EmailChangeRevertArmedAt" > now() - interval '14 days';
```

- **It is an account of yours that moved to a new address.** Put that address (`Email`) into
  `AUTH_ADMIN_EMAIL` if the account is the admin, or ignore the warning until the 14 days are over.
- **It is someone else's account.** Leave it alone, and never clear its `EmailChangeRevertTo` by
  hand: if the change was a hijack, that link is how the owner gets the account back. Put another
  address into `AUTH_ADMIN_EMAIL` and recreate auth-api (the command under Reseed traps), or wait
  until 14 days after `EmailChangeRevertArmedAt` and restart auth-api. If the owner uses the undo link first, the address has an account again and the seeder
  logs `2354` instead.

### TLS certificates

- **Real environment:** **Caddy** obtains and renews Let's Encrypt certificates automatically, one
  per vhost (`ACME_EMAIL` in the box `.env`). The app containers handle no TLS: they speak plain HTTP
  behind the proxy. ACME needs the DNS A record to resolve **before** the first bring-up.
- **Local prod-parity:** `scripts/init-prod-https.sh` mints a local CA + a `*.lotro.test` leaf for
  Caddy; `.docker/trust-ca-entrypoint.sh` installs the CA into the tms-api/frontend OS store so their
  OIDC back-channel to `https://auth.lotro.test` is trusted (.NET ignores `SSL_CERT_FILE`).
- **Local dev (host Kestrels):** the apps serve HTTPS with the **native** ASP.NET Core dev cert. Run
  `dotnet dev-certs https --trust` once. No PFX, no mount.

### Databases

The system uses **two** databases: `lotro_translation` (TMS) and `lotro_auth` (Auth). Both live in
the environment's **Neon** project (one project per environment, ADR-0018) on the same branch.
A managed Postgres usually provisions one database, so create the second:

```sql
CREATE DATABASE "lotro_auth";
```

`scripts/init-postgres.sh` does this automatically for the self-hosted (compose) Postgres on first
boot.

### Hygiene

- The box `.env` is the **only** live copy of the set, so the owner keeps one encrypted off-box copy
  (password manager). Losing it costs a re-mint plus the reseed above, never data.
- `.gitignore` ignores `.env`, `.env.*` and `*.env` and lets through only the placeholder examples,
  so a filled env file cannot be committed by accident; the required **GitGuardian** check on `main`
  is the second net. Values travel to a box over ssh only, never through an issue, PR or commit.

## Consistency rules that bite

The cross-service settings that are each valid on their own but break the system when they disagree.
Most "works locally, 401 or redirect error on staging" failures are one of these.

1. **Issuer must equal the token `iss`.** auth-api stamps `OpenIddict__Issuer` into every token's
   `iss`; tms-api validates it against `Auth__Issuer` (`ValidIssuer`). The two must be byte-identical
   and must be the **public auth origin the browser uses**. A mismatch makes tms-api answer `401` to
   every request. Outside Development and Testing, auth-api refuses an issuer that contains
   `localhost`.

2. **Authority is the back-channel address, not the issuer.** `Auth__Authority` (tms-api) and
   `AuthSystem__Authority` (frontend) are where the app **fetches OIDC metadata + JWKS**; the issuer
   is what it **validates `iss` against**. They may differ, but in this repo they are the same in
   every environment: dev leaves `Auth__Authority` unset so it falls back to `Auth__Issuer`
   (`https://localhost:5003`, the host auth Kestrel), and both containerized stacks (Hetzner and the
   parity stack) set both to the **public proxy origin**. Two traps outside dev: (a) in Production
   **OpenIddict rejects plain HTTP**, so the Authority must be `https`: use the public Caddy origin,
   never `http://auth-api:8080`; (b) that host must be reachable from inside the container, with a
   certificate the container's OS store trusts. On the boxes it is a real Let's Encrypt certificate;
   only the local parity stack needs the CA shim.
   One more coupling: the frontend's `AuthSystem__BaseUrl` must share the origin of
   `AuthSystem__Authority`, and so the issuer's. The frontend reads every sign-in server address it
   calls from the discovery document, which OpenIddict builds from `OpenIddict__Issuer`: the
   `token_endpoint` for the renewal, the `revocation_endpoint` for the revoke (#964, #1027) and the
   `end_session_endpoint` for the sign-out redirect (#1114). It sends the renewal and the revoke only
   to `AuthSystem__BaseUrl`'s origin, so on two origins every renewal would fail and every session
   would end when its first access token runs out. The frontend therefore refuses to start when
   `AuthSystem__BaseUrl` and `AuthSystem__Authority` have different origins (scheme, host and port).
   The end-session redirect is used only when it is on `AuthSystem__Authority`'s origin; otherwise,
   and whenever the frontend cannot read the discovery document, the sign-out ends on the home page
   with a warning in the log.

3. **Frontend redirect URIs must be registered at the auth server.** The frontend sends
   `redirect_uri = <its public origin> + AuthSystem__CallbackPath`, and as the post-logout address
   its bare public origin (no path: the sign-out does not go through the OIDC handler's
   `SignedOutCallbackPath`, #1114). Those exact absolute URLs must appear in auth's
   `OpenIddict__WebClient__RedirectUris` / `…PostLogoutRedirectUris`. Any difference (scheme, host,
   trailing slash) → OIDC `invalid redirect_uri` at login. `AuthSystem__ClientId` must equal the
   registered web-client id (`lotrokoniecdev-frontend`; the old `lotrokoniecdev-web` stays seeded for
   one release, ADR-0074). ⚠️ These URIs are written to the DB **only when the client row is
   created**, so changing `DOMAIN_APP` later needs the
   [reseed](#reseed-traps--the-auth-seeder-is-create-if-missing).

4. **CORS origin = the frontend's public URL, as a bare origin.** auth/tms `Cors__AllowedOrigins__0`
   must be the browser app's exact origin: **lowercase scheme + host, no default port, no userinfo,
   no path, no query, no trailing slash** (the validator rejects anything else at boot). It is the
   same value as a redirect URI's origin part.

5. **Behind the TLS-terminating proxy, forwarded headers carry the scheme.** Caddy sends
   `X-Forwarded-Proto` (and Host); all three apps read them (`UseForwardedHeaders`) to rebuild the
   `https` scheme used for `iss`, `redirect_uri` and `Secure` cookies. Trust is limited to Caddy's
   exact address: `ForwardedHeaders__KnownNetworks__0` = `10.60.0.100/32` for all three apps in
   `compose.hetzner.yaml` (#506; `compose.prod.yaml` keeps the `/24`, because it has no second stack
   to fence off). A malformed CIDR aborts boot. The value must stay in step with Caddy's
   `ipv4_address` on the default network (see [Topology](#topology)): moving Caddy's pinned IP without
   updating all three apps silently drops the trust and breaks the `https` scheme. Leaving it unset
   trusts every upstream (with `ForwardLimit = 1`), which is safe **only** while the container port is
   unreachable except through the proxy, so **never publish `:8080`**.

6. **The Data Protection keyring must be persistent.** auth-api + frontend need
   `DataProtection__KeyRingPath` pointing at a persistent volume (`/keys`). A throwaway keyring logs
   everyone out on every deploy and breaks antiforgery and password-reset / e-mail-confirmation
   links. Boot fails fast when it is unset outside Development.

7. **The frontend caller key is one value read by three services.** `FRONTEND_CALLER_KEY` in the box
   `.env` feeds auth-api's and tms-api's `FrontendCaller__Key` and the frontend's
   `AuthSystem__CallerKey` and `TranslationSystem__CallerKey` (ADR-0054). Every frontend→API call
   arrives from the frontend container, so without the key each API's per-address rate limits are
   one bucket for every user; with it, each API meters the visitor the frontend forwards. If the
   services hold different values, nothing fails: calls just fall back to the shared bucket. So never
   set the key on one side by hand.

8. **The health check key is one value per box, and on prod also a GitHub secret.**
   `HEALTH_CHECK_KEY` in the box `.env` feeds auth-api's and tms-api's `HealthCheck__Key`
   (ADR-0058). Without the key in `X-LOTRO-Health-Key`, the full `/health` answers 404 and runs no
   check; `/health/live` and `/health/ready` stay open. On prod, the `PROD_HEALTH_CHECK_KEY`
   repository secret must hold the same value, or the daily health ping goes red with HTTP 404 (the
   command is in the [secrets table](#secret-material--source-of-truth-and-how-to-rotate)).

9. **The website's client secret is one value, and the database keeps its own copy.**
   `FRONTEND_CLIENT_SECRET` in the box `.env` feeds auth-api's `OpenIddict__FrontendClientSecret` and
   the frontend's `AuthSystem__ClientSecret` (ADR-0074). auth-api stores a hash of it only when it
   creates the `lotrokoniecdev-frontend` row, so after the first deploy the row, not `.env`, decides
   what the sign-in server accepts. A changed value without the reseed refuses every sign-in and
   every renewal, and no automated gate notices: after any change, sign in on the box by hand.

## Bringing the stack up

### Locally, development (infra + host Kestrels)

The day-to-day inner loop (ADR-0006, amended by #190). Boot the infra-only stack, then run the three
apps on the host:

```bash
scripts/up.sh                       # PowerShell: scripts/up.ps1 — boots postgres + rabbitmq + migrator + mailpit + aspire
dotnet dev-certs https --trust      # one-time, so the host Kestrels serve trusted HTTPS
```

Then start the three host Kestrels: all at once via the Rider compound **`TMS dev (all hosts)`**, or
each in its own terminal:

```bash
dotnet run --project src/AuthSystem/LotroKoniecDev.AuthSystem.API                 # → https://localhost:5003
dotnet run --project src/TranslationSystem/LotroKoniecDev.TranslationSystem.API   # → https://localhost:5002
dotnet run --project src/Frontend/LotroKoniecDev.Frontend                         # → https://localhost:7017
```

Verify: open `https://localhost:7017`, log in via OIDC, and confirm an authenticated TMS call works.
An app-code change is picked up by re-running that one project (or hot reload), with no image
rebuild.

### Locally, production-parity (the rehearsal)

The fastest way to exercise the real topology (real keys, forwarded headers, DP volumes, a
containerized frontend, Caddy TLS) on a laptop (ADR-0008 §4). It runs the **same four images and the
same proxy shape** as the box, so prod-only breakage shows up before staging:

```bash
scripts/up-prod.sh --build          # PowerShell: scripts/up-prod.ps1 --build
```

It bootstraps `.env.prod` (with freshly generated OpenIddict secrets, the frontend caller key, the
health check key and the website's client secret), the local CA + certs and the `*.lotro.test` hosts
mapping, then runs `docker compose -f compose.prod.yaml up`. The `.env.prod` bootstrap runs only when
the file is missing. An older `.env.prod` without `FRONTEND_CALLER_KEY`, `HEALTH_CHECK_KEY` or
`FRONTEND_CLIENT_SECRET` needs them appended by hand, or compose refuses to render:
`printf 'FRONTEND_CALLER_KEY=%s\n' "$(openssl rand -base64 32)" >> .env.prod`, and the same for
`HEALTH_CHECK_KEY` and `FRONTEND_CLIENT_SECRET`. Verify (the full `/health` needs the health check key from `.env.prod`; without it
the answer is 404):

```bash
HEALTH_CHECK_KEY="$(grep '^HEALTH_CHECK_KEY=' .env.prod | cut -d= -f2-)"
curl --cacert .docker/prod-https/rootCA.crt -H "X-LOTRO-Health-Key: $HEALTH_CHECK_KEY" https://auth.lotro.test/health
curl --cacert .docker/prod-https/rootCA.crt -H "X-LOTRO-Health-Key: $HEALTH_CHECK_KEY" https://tms.lotro.test/health
# browser OIDC login: https://app.lotro.test
```

For an all-local run (no external SMTP or OTLP), add the profiles, so the SMTP check of the deep auth
`/health` passes and traces are viewable, and set `Email__Host=mailpit` / `Email__Port=1025` /
`Email__Mode=None` + `OTEL_EXPORTER_OTLP_ENDPOINT=http://aspire-dashboard:18889` in `.env.prod`:

```bash
docker compose -f compose.prod.yaml --env-file .env.prod --profile local-smtp --profile local-otel up --build
```

The parity stack runs Production, so its admin is seeded **without a password**, like a box
(ADR-0056). Set `AUTH_ADMIN_USERNAME` / `AUTH_ADMIN_EMAIL` in `.env.prod` and run with
`--profile local-smtp`. Then do the [first sign-in steps](#admin-account--first-sign-in-and-rotation)
against `https://auth.lotro.test` and read the reset mail in Mailpit at `http://localhost:8026`.

### (Re)provisioning a box

1. **Owner:** Hetzner console → create the box (Ubuntu LTS, backups on for prod) with the owner's ssh
   **public key** → note the IP.
2. **DNS first** (ACME needs it to resolve before certificates can issue): registrar panel → A
   records for every public hostname → the new IP, TTL 300. The hostnames are the box's `DOMAIN_*`
   and `TKS_DOMAIN_*` values (see the [env matrix](#environment-variable-matrix)). On prod they
   include the two www names. A variable left blank needs no record.
3. **Bootstrap** (idempotent: a re-run changes nothing). It asks nothing, so it needs no `ssh -t`:

   ```bash
   scp scripts/hetzner/bootstrap.sh root@<ip>:/root/
   ssh root@<ip> REBOOT_TIME=02:30 bash /root/bootstrap.sh    # prod
   ssh root@<ip> REBOOT_TIME=01:30 bash /root/bootstrap.sh    # staging: reboots an hour before prod
   ```

   A box's first run needs `REBOOT_TIME` and stops before any change without it. A later re-run
   without it keeps the time the box has ([Gotchas](#gotchas)).

   **Bootstrap stores no registry login for `deploy`** (#1330). Every image of our stack is public, so
   it pulls without one, and `deploy.sh` ignores `deploy`'s Docker config anyway ([Gotchas](#gotchas)).
   Our images must stay public for that reason. Another stack with private images sets up its own
   login. Bootstrap never touches a login that is already there.

   **Bootstrap overwrites `/etc/ssh/sshd_config.d/00-hardening.conf`, `/etc/fail2ban/jail.local`,
   `/etc/fail2ban/fail2ban.local`, `/etc/systemd/journald.conf.d/50-log-retention.conf`,
   `/usr/local/sbin/docker-user-firewall` and `/etc/systemd/system/docker-user-firewall.service`**
   (it converges them to the repo version), so fold any hand-tuned directive into the script first.
   It also removes rsyslog and its text logs in `/var/log` ([Gotchas](#gotchas)).

   **The Docker leg adopts the box's engine; it does not install one**: see [Gotchas](#gotchas).
   Swap needs no separate step: bootstrap's first leg lays it down.
4. **Stack files:** as `deploy`, copy `compose.hetzner.yaml` + `.docker/hetzner/` to `/opt/lotro/`
   and `scripts/hetzner/deploy.sh` to `/opt/lotro/deploy.sh`. Assemble the box's `.env` from
   `.env.hetzner.example` ([Secrets](#secrets) has every value's source of truth and rotation command)
   and `chmod 600` it.
5. **Bring-up (staging box first, as the rehearsal):** as `deploy`, on each box, through `deploy.sh`
   and not a plain `up -d`. It is the same rollout CD runs, and it is the one step that gives a new
   broker its policy for parked e-mail (ADR-0036 §6). Name a `sha-<short sha>` tag of a green commit
   on `main`. The script refuses every other tag, `latest` too: it pins the tag in `.env`, CD's next
   rollback returns to whatever `.env` names, and `latest` moves with every green CI run on `main`:

   ```bash
   cd /opt/lotro     # .env is picked up automatically; COMPOSE_PROJECT_NAME comes from it
   IMAGE_TAG=sha-<short sha> bash /opt/lotro/deploy.sh          # validate → pull → migrate → flags → up -d → policy → flags → pin
   docker compose -f compose.hetzner.yaml logs -f migrator caddy   # one-shot migration + ACME
   ```

   Then re-check the [consistency rules](#consistency-rules-that-bite), run the
   [smoke test](#post-deploy-smoke-test) against the public origins from an external network
   (`GET / -> 200` proves nothing; smoke's fingerprint leg is the real check), and check that
   `emails.send.dlq` carries the policy
   ([the dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq)).
6. **Re-pin the CD host key** (`ssh-keyscan`): see
   [One-time setup per environment](#one-time-setup-per-environment).

### One-time: cutting a live box over to the two segregated networks (#506)

This moved a box that already ran both stacks on one shared network to the two networks of #506. The
lotro deploy recreates our containers on the new topology and creates `${project}_tks`. The TKS
containers keep running meanwhile, but on the old network and **without** the Caddy aliases they
need, so they must be recreated straight after (compose cannot move a running container between
networks). Do the whole sequence on **staging first**, and on prod only once staging is verified. A
short TKS outage is expected and acceptable before launch.

**Pre-flight**: record what you are changing, as `deploy` (`lotro-prod` shown; staging is
`lotro-staging`):

```bash
docker network ls                                     # before the cutover: ONE shared network, both stacks on it
docker network inspect lotro-prod_default \
  --format '{{range .Containers}}{{.Name}} {{.IPv4Address}}{{"\n"}}{{end}}'
```

Everything in that list that is **not** ours (every `tks-*` container) is what this change fences
off. If Caddy already sits at `10.60.0.100` and a `lotro-prod_tks` network exists, the box has been
cut over already: stop here.

1. **Deploy lotro.** CD does it (staging on merge, prod on request); by hand: `IMAGE_TAG=sha-<short sha> bash /opt/lotro/deploy.sh`.
2. **Verify the boundary before touching TKS**: Caddy must hold both pinned addresses, and nothing
   but our containers may remain on `10.60.0.0/24`:

   ```bash
   docker inspect lotro-prod-caddy-1 \
     --format '{{range $n,$c := .NetworkSettings.Networks}}{{$n}} {{$c.IPAddress}}{{"\n"}}{{end}}'
   docker network inspect lotro-prod_default \
     --format '{{range .Containers}}{{.Name}}{{"\n"}}{{end}}'
   ```

3. **Recreate the TKS stack onto `${project}_tks`** (its compose change is the twin ticket,
   koniecdev/TheKittySaver#295). Ship its new `compose.hetzner.yaml`, point `LOTRO_NETWORK` at THIS
   box's network, then recreate:

   ```bash
   # from a TheKittySaver checkout on main:
   scp compose.hetzner.yaml lotro-prod:/opt/tks/compose.hetzner.yaml

   ssh lotro-prod
   sed -i 's|^LOTRO_NETWORK=.*|LOTRO_NETWORK=lotro-prod_tks|' /opt/tks/.env   # staging: lotro-staging_tks
   cd /opt/tks
   # -f is NOT optional: the file is compose.hetzner.yaml, so a bare `docker compose` dies with
   # "no configuration file provided: not found".
   docker compose -f compose.hetzner.yaml pull    # the new images carry the Caddy-only trust wiring
   docker compose -f compose.hetzner.yaml down    # NEVER -v: that would drop its DB/keyring volumes
   docker compose -f compose.hetzner.yaml up -d
   ```

4. **Verify both sites from outside the box**: ours with the [smoke test](#post-deploy-smoke-test),
   TKS by loading its public origin. A 502 on TKS means its containers did not land on
   `${project}_tks` (or lost their `tks-` service-key prefix). Caddy itself is fine; re-check step 3.

## Continuous deployment (CD over ssh)

Merging to `main` deploys staging. Production is deployed when somebody asks for it (ADR-0091). The chain
(ADR-0012 pipeline, ADR-0018 two-stage promotion, ADR-0034 transport):

```
CI green on main → cd.yml gate (pins the tested commit)
                 → build once, push by digest, Trivy-scan, cosign-sign + attest, then name → GHCR :sha-<short>
                 → deploy-staging   (AUTOMATIC — no gate)                 → lotro-staging box

a request (scripts/release.sh, or Run workflow on cd.yml from main)
                 → the same gate, images and deploy-staging for the requested commit
                 → deploy-prod      (required reviewer — the promotion click) → lotro-prod box
```

| Workflow | Trigger | What it does |
|---|---|---|
| `cd.yml` → `gate` | CI finishing on main (`workflow_run`), dispatch | the **CI-success gate**: CD fires when CI completes, goes on only after a green CI run that a **push in this repository** started, for a commit that **is on `main`** (a fork's branch or a pushed tag can also be called `main`; `scripts/ci/cd-gate.sh`), and pins the exact tested commit (`head_sha`) for build + rollout. Docs-only pushes run no CI, so they trigger no CD. A request for production names a commit, or takes the newest one with a green CI; the gate checks that it is on `main` and that its CI is green, and a refused request is a red run. A dispatch from another branch still builds, but its deploy jobs are refused (below). |
| `cd.yml` → `build-and-push` | after a passing `gate` | **builds each commit once** (ADR-0070): a commit whose `:sha-<short>` this `cd.yml` built from the same ref (`--source-ref $GITHUB_REF`) is reused, not rebuilt, and any other existing `:sha-<short>` stops the job. Otherwise it builds the 4 images, pushes them to GHCR **by digest, with no tag**, **scans each with Trivy** (fails on a fixable HIGH/CRITICAL), **signs (cosign keyless) + attests (SLSA provenance + SBOM)** them, and only then names them `:sha-<short>` (+ `:latest` on the main tip). A build that fails half way leaves only an untagged digest, which nothing deploys. The deploy accepts only images built from the run's own ref, which is `main`: an image built from a branch never deploys (the one exception is a branch's own images during a temporary-rule proof, see [One-time setup per environment](#one-time-setup-per-environment)) |
| `cd.yml` → `deploy-staging` | after `build-and-push`, `STAGING_ENABLED == true`, **automatic** | calls the reusable [`deploy.yml`](../../.github/workflows/deploy.yml) under `environment: staging` |
| `cd.yml` → `deploy-prod` | after `deploy-staging`, **only in a run that somebody asked for**, **behind the `production` approval gate** | the SAME reusable `deploy.yml` under `environment: production` |

**The two-stage promotion model.** Every merge to main with a green CI builds once and
**automatically deploys to staging**. The run ends there. A request for production deploys the
requested commit to staging again, with the images that exist already, and then **waits at the `production`
environment** for a human. Clicking *Approve* (GitHub → the run → *Review deployments*) **is** the
staging→prod promotion: production receives the same image that just passed staging. The one other run
that waits at this gate is a hand-started `Smoke test` against production; approving it deploys
nothing ([Post-deploy smoke test](#post-deploy-smoke-test) → "In CI").

**The switches** (repo Variables): `CD_ENABLED=true` arms the deploy jobs at all; `STAGING_ENABLED=true`
arms the staging leg and makes prod wait on it (ADR-0018).

**Only `main` may deploy (#1336).** Both deploy environments have a deployment branch rule that
allows only `main` ([One-time setup per environment](#one-time-setup-per-environment)). A job on
any other branch or tag that names `staging` or `production` is refused before it starts, so it
never gets the environment's secrets: the deploy key, the Neon key and the smoke secret. The desktop
app's release environment, `desktop-release`, has the same rule. It holds no secret, only the thumbprint
of the owner's certificate ([The signing computer](#the-signing-computer)). The deploy also checks that
every image was built and attested by `cd.yml` from `main` (`scripts/ci/resolve-verified-digests.sh`),
so an image that a branch built cannot be deployed by naming it as `image_tag`, and a tag that a branch
moved fails the check. What this does not cover:

- **It adds no review.** Anyone with write access can still merge their own PR (the `main` ruleset
  asks for no approval), and the merge deploys to staging.
- **`PROD_HEALTH_CHECK_KEY` is still a repository secret** (#1335), so a workflow on any branch can
  read it.
- **Re-runs of older CD runs.** A re-run uses the workflow files of the run it repeats. A CD run that
  started before #1336 merged checks only that the image comes from this repository, so a writer
  could move that run's tag to a branch build and re-run its staging job, which needs no approval.
  GitHub allows a re-run for 30 days after the run, so this ends by itself.

**Asking for production (ADR-0091).** A release does it for you (`scripts/release.sh`,
[Releases](#releases)). To deploy without a release: GitHub → Actions → CD → **Run workflow** → branch
`main`. The inputs say what to deploy:

- **both empty**: the newest commit on `main` whose CI passed. That is not always the tip: the tip can be
  a docs-only commit, which has no images, or one whose CI still runs;
- **`commit`**, a full SHA: a commit on `main` with a green CI. It is for going **forward**;
- **`image_tag`**: for a rollback or an emergency
  ([Deploy or roll back by hand](#deploy-or-roll-back-by-hand)). Its commit gets no CI check and no N-1
  gate.

The run deploys staging first and then waits. Approve it in the browser: the run → *Review
deployments* → tick `production` → *Approve and deploy*. The name of the run and of its deploy jobs says
what it deploys. A red run with the job "CI gate" red was refused: its summary says why. A green run named
"Nothing to deploy" belongs to a merge whose CI was red or cancelled.

- **`commit` never goes back.** The production deploy refuses a commit that is older than the one the server
  runs, and the run page says so. Do not count on it, for two reasons. Staging has taken the older commit
  by then. And the run uses the scripts of the requested commit, so a commit from before this check
  (#1440) does not have it; one from before 46353222c (2026-12-28) ends red anyway, because today's
  workflow calls a script that it lacks.
- **Staging goes to the requested commit too, and stays there** until the next merge. When that is an older
  commit than staging runs, the same limits as for any rollback hold, first of all the ones for an older
  RabbitMQ and for a release without #1421
  ([Deploy or roll back by hand](#deploy-or-roll-back-by-hand)). To bring staging back at once, start an
  empty request and reject its production step.

**A request that waits holds up every later deploy**, a rollback too, because it holds production's lock.
Nothing ends it for you before GitHub does, after 30 days. When you no longer want it, choose *Reject* in
the same dialog. The *Cancel* button and `gh run cancel` do **not** work on a run that waits: the run
stays `waiting` ("requested to cancel") for good (#592). When *Reject* is not possible, this call ends it:
`gh api -X POST repos/koniecdev/LotroKoniecDev/actions/runs/<run-id>/force-cancel`.

### What `deploy.yml` does

**Prod leg only, first: the N-1 promotion gate (#534).** Promotion is batched, so the release the
approval replaces is the last *deployed* one, not the last *merged* one. The job finds the release
that is actually serving: the last successful `production` deployment from the API, cross-checked
against the `IMAGE_TAG` pinned on the box, which also stands in when the API cannot answer. The record alone
is never enough: when the box does not answer, or pins no tag that names a commit, the job stops before it
touches anything, and the run page says `COULD NOT RUN`. When the
span since that release touches `Migrations/`, it re-runs the ADR-0024 proof against it. There are two
different red verdicts, with two different fixes. A third one, `REFUSED`, says that the server already runs a
newer commit than the requested one: a request by commit only goes forward ("Asking for production" above).

- **`RED`: the batch's schema breaks the release prod is running right now. Do not retry.** Ask for the
  last commit before the contract whose CI is green (*Run workflow* on `cd.yml`, input `commit`), let it
  serve, then ask for the contract. Staging goes back to that commit too. When no commit between
  the two has a green CI, re-run the CI of one of them (Actions → its CI run → *Re-run all jobs*) while no
  other CI runs on `main`: a new push cancels the CI that is running. One case is a
  false alarm: the last release of the app went well, but its monitoring step was red
  ([The observability stack](#the-observability-stack) → "A red monitoring step on prod").
- **`COULD NOT RUN`: nothing ran against the schema, so the batch is unjudged, not proven bad.** That
  covers the proof's own setup (script generation, the worktree, the seam), and a serving release
  that no longer restores or builds with today's toolchain: an old tree is not judged again by
  today's rules, so a warning-shaped failure there is infra, never a schema verdict (#679). Fix the
  failure named in the log and re-run the job. Do **not** split the batch, and do not reach for the
  `image_tag` dispatch: it skips the gate, so nothing would be proven at all.

A promotion without migrations skips the proof in seconds. A baseline that cannot be found fails
closed. "Nothing is serving yet" is the one verdict that lets a batch through unproven, so it needs
**two signals that agree**: no `production` deployment on record ever reached `success`, *and* the
box pins no `IMAGE_TAG`. A silent box the API cannot back up therefore blocks instead of skipping.
Check `/opt/lotro/.env` and `docker compose ps`; if it really is the first deploy there, dispatch with
an explicit `image_tag`. A manual `image_tag` dispatch skips the gate with a warning, so verifying
that path is up to you. Note that every production record names the tip of `main` when the run started,
not the commit or the tag that was rolled. The cross-check with the box catches that in the next deploy.

On the runner, the job then resolves the tag to **digests** and checks that each image was built and
attested by this repository's `cd.yml` from the run's own ref, which is always `main`
(`scripts/ci/resolve-verified-digests.sh`; fails closed). Then it cuts the Neon pre-migration snapshot branch (MIGR-04) and publishes the restore
point. Then it ssh-es to **that environment's box** (`vars.HETZNER_HOST`: one box IS one
environment), refuses a box whose logs have no 14-day limit ([Gotchas](#gotchas)), and uploads
`compose.hetzner.yaml`, the Caddyfile and `scripts/hetzner/deploy.sh` to `/opt/lotro/.incoming/`. An
upload that breaks half-way changes no live file. One command on the box then saves the live config to
`/opt/lotro/.previous/`, copies the three new files over the live ones, and runs the script:

1. validates the composed config **and the Caddyfile**: a typo stops here, while the running Caddy
   still serves its current config;
2. `pull`, then checks that the pulled digests are the ones whose provenance CD just verified (GHCR
   tags are mutable, so this closes the gap between the gate and what actually starts);
3. **the migration gate:** runs the migrator as its own one-off container (`compose run --rm --no-deps
   migrator`) and goes on only on exit 0. A bad migration therefore stops the roll with the
   **previous release still serving**: it changes nothing for the live site;
4. turns on every stable feature flag of the broker that is running, before step 5 can start a new
   broker version: see [new broker versions](#new-broker-versions-and-their-feature-flags). With no
   running broker it skips this step;
5. `up -d`: only now are the app containers recreated, onto an already-migrated schema;
6. reloads Caddy (its Caddyfile is a bind mount, and compose does not notice content changes);
7. sets the broker policy that makes a parked e-mail message expire after 7 days (ADR-0036 §6): see
   [the dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq);
8. turns on the broker's stable feature flags once more, for the version that step 5 started. In
   steps 4, 7 and 8 a broker that does not answer only prints a warning; it never fails the deploy;
9. pins `IMAGE_TAG` in the box `.env` **last, and only on success**, so the file always describes
   what is actually running.

When the script stops before step 9, the same command puts the old config back. It needs no second
connection, so this also works when the network fails, when somebody cancels the run, and when the script
stops at its first checks, before it has told CD which release to return to (#1205). After step 9 this
command leaves the new files, and only the rollback below puts the old ones back. One exception: after a
failed deploy of the tag the box already runs, the old config always goes back.

Finally the runner waits for the public origins to answer, then smokes them. A rollout that failed after
the script's first checks, or a red smoke, rolls the box back automatically, **images and config**
(from `.previous/`), and the job fails. The previous
tag gets the same provenance check first, against `main` and tried up to three times, and its
digests go to the box (`scripts/ci/rollback-to-previous-tag.sh`). If the tag cannot be verified (the check refuses it, or
its digests cannot be looked up), or it is `latest` or a version, only the config is restored, the run summary says **Not rolled
back**, and the box keeps the release that just failed: roll back by hand
([Deploy or roll back by hand](#deploy-or-roll-back-by-hand)). When `.env` names no usable tag at all, CD
skips this rollback: after a red smoke the box keeps the new release and its config.

After a green smoke, the last step brings the monitoring in `/opt/obs` to the same commit
(`scripts/hetzner/deploy-observability.sh`, [The observability stack](#the-observability-stack)). It
restarts nothing when the monitoring files did not change. When a part of the monitoring does not
start, the step puts the old monitoring back and the job is red, but the app keeps its new version.

> ⚠️ **Never fold the migration gate back into `up -d`.** `compose.hetzner.yaml` declares
> `depends_on: { migrator: { condition: service_completed_successfully } }`, and it is tempting to let
> that be the gate. It is not: the condition gates the **start** of the apps, not their **creation**.
> `compose up` recreates every changed service first (and every deploy changes the image tag), so the
> old app containers are destroyed *before* the migrator runs. A failed migration then leaves the apps
> created but never started, and the site **down** behind the surviving Caddy (verified on Docker
> 29.6.1, #490). Running the migrator as its own container first is what keeps the old release serving.

**There is no blue/green.** Containers are recreated in place, so the smoke can only run after the new
containers are live. The migration gate and the automatic rollback take its place. Each deploy takes
the website away for about 20 seconds: in three prod deploys of December 2026 it had no container for
16 to 17 seconds, and the first good answer came after 21 to 26. An app that is still busy can add up
to 35 seconds (`stop_grace_period`).

While the website or the sign-in server does not answer, Caddy shows a browser a short page that says
so and asks for a refresh in a moment (#1349; why a page and not blue/green: ADR-0034, amendment of
2026-12-24). It keeps the 502 status, so the health ping and the smoke see what they saw before. The
page also shows when an app is down for another reason. There is no page when:

- Caddy itself is recreated (its image or its part of `compose.hetzner.yaml` changed): every site on the
  box is then unreachable for a while, TheKittySaver too, which it proxies.
- An app accepts the connection and never answers: the browser keeps loading.
- The call is to the translation API, or the client does not ask for HTML: the 502 is empty.

A changed page reaches visitors with the deploy **after** the one that brings it, because `deploy.sh`
reloads Caddy after the apps have restarted. Every call that ends in Caddy's own 502 leaves one line in
Caddy's log: `docker compose -f compose.hetzner.yaml logs caddy | grep http.log.error`. The line's
level is `debug`, and it holds the visitor's address, but no query and no headers (the Caddyfile says
why). A refused telemetry push (401) leaves such a line too. A call that an app accepted and never
answered leaves none.

**A rollback reverts code, never schema** (ADR-0023). Re-deploying the previous tag re-runs the
*older* migrator, which only applies pending migrations and never reverts one, so the old app comes
back up against the **new** schema. That is safe because every migration is N-1 backward-compatible.
It is also why a bad *migration* is not a rollback case at all, but a roll-forward or a restore
([Database migrations](#database-migrations)).

**A rollback to a release without #1497 freezes rows** (spec 0014, "Change of 2026-11-30").
Since #1497 no release moves the proposal stamp, but every release that has #1384 and not #1497
(v0.8.0, v0.9.0) still tests it. There, every row with Polish that a release from #1497 on changed in
any way is out of step: a save, an approve or a bulk approve, a fill, an import that changed its
English, a removal or a restore. A row that was changed but still has no Polish stays in step. The
set grows with every write, so the longer #1497 has run, the more rows a rollback freezes.

- On a frozen row that release answers 409 to a save, an approve and a fill. The editor shows no
  proposals and no buttons, only „Ten wiersz jest tylko do odczytu.”. „Tylko moje” and „Poprawka
  czeka” leave the row out, and bulk approve skips it.
- Its 409 message („Ten wiersz zmieniła poprzednia wersja strony. Do czasu jego uporządkowania jest
  tylko do odczytu.”) is wrong after such a rollback: a newer version changed the row, and nothing
  will put it in order. Tell the translators that the row takes writes again when the newer release
  is back.
- Writes made during the rollback freeze no new rows: that release keeps every row it writes in
  step, an import included, and a row that was already frozen stays frozen.
- Only moving forward makes the rows writable again, and it does not clean them: they stay out of
  step in that release for good. A later rollback to it freezes them again, plus every row changed
  since. The owner accepted this cost (#1497): keep such a rollback short, and use it to rescue a
  broken site, not to work in.
- CD's automatic rollback counts too. The box has no 0%-traffic candidate: the new containers serve
  users before the readiness wait and the smoke, and any failure after `deploy.sh` started rolls the
  box back to the image it ran before. Rows saved in those minutes are frozen in the restored
  release until a deploy with #1497 passes its smoke on that box. This applies to every deploy that
  starts from a box running an image without #1497: on each box on its own (staging at #1497's
  merge, prod at the first promotion that carries it), again after a failed attempt, and again after
  any hand rollback to an older image. So promote the first release with #1497 at a quiet time, and
  do not import or bulk approve shortly before or during that deploy: one import can change
  thousands of rows, and a rollback would freeze every one of them.
- Once #1625 has dropped the two stamp columns, a release without #1497 cannot read translations
  at all, and the first release with #1497 is the oldest one a rollback may go to.

**Never roll back to a release before #1384 (v0.7.0 or older) once #1497 runs.** That release
saves, approves, fills and imports without proposals, and since #1497 nothing catches it. The stamp
no longer moves, so no count of rows out of step can tell its rows from the ones the newer release
wrote. On a row that had an approved text, its save leaves a draft whose text is not the live
proposal. Back on the newer release, the next save of that row marks it approved and keeps that
text, and the next rebuild of the translation file puts a text nobody approved into the game. Roll
forward instead.

**A rollback to a release without #1421 needs one SQL statement once an import or the step of #1822 has
run with #1421.** That import gives rows the status `NothingToTranslate`, and
[the step of #1822](#marking-the-old-rows-with-nothing-to-translate-1822) gives it to the rows that were in
the database before. A release without #1421 does not know the name and cannot read such a row: there the
list, the progress on the home page, the dashboard and an import fail (checked on the release before it,
2026-12-24). So an import cannot repair it; this statement does. On the box, after the
[shell helpers](#shell-helpers-paste-first):

```bash
read -rs PGPASSWORD && export PGPASSWORD    # neondb_owner's password: Neon console → Connect
TRANSLATION='host=<direct host> dbname=lotro_translation user=neondb_owner sslmode=require'
psql_in "$TRANSLATION" -c "UPDATE translation.\"Translations\" SET \"Status\" = 'Untranslated' WHERE \"Status\" = 'NothingToTranslate'"
unset PGPASSWORD
```

- **When.** Right before a rollback by hand to a release without #1421, and right after an automatic one
  to such a release. An automatic rollback goes that far back only on the first deploy with #1421, on
  each box on its own, or on a deploy that starts from such an older image again.
- **Why raw SQL is safe here.** Such a row has no Polish and no proposal, so its text and its proposals
  cannot get out of step.
- **It takes the status away for good.** An import judges only a row that it adds or whose English it
  changes, so no later import gives the status back to the others. After you roll forward, run
  [the step of #1822](#marking-the-old-rows-with-nothing-to-translate-1822) again. Until then about
  59,000 rows (2026-12-24) are back on the translators' list and in the progress numbers. Once #1422 is
  live, the statement also drops the marks the admin set by hand, and nothing brings those back.
- **Run no import** from the start of the first deploy with #1421 on a box until its smoke has passed:
  the new containers already serve then, and a red smoke puts the older release back.

### One-time setup per environment

**Precondition: the box needs a `deploy` user that owns the stack.** CD connects as `deploy` and
copies files over `/opt/lotro`, so a box brought up by hand as root cannot be deployed: there is no
`deploy` to log in as, and even once created it cannot read the root-owned `0600` `.env` nor
overwrite root-owned stack files. `bootstrap.sh` creates the user *and* gives it `/opt/lotro`,
`/opt/tks` and `/opt/obs` recursively. That is the fix, not a `chown` by hand.

CD fails closed with a "not wired for ssh deploys" error until each environment (`staging`,
`production`) has these:

| Kind | Name | Value |
|---|---|---|
| var | `HETZNER_HOST` | the box IP — staging `91.98.74.228`, production `167.233.159.221` |
| var | `HETZNER_SSH_KNOWN_HOSTS` | `ssh-keyscan` output for that IP (host-key pinning — see below) |
| var | `HETZNER_USER` | optional; defaults to `deploy` |
| var | `AUTH_URL` / `TMS_URL` / `FRONTEND_URL` | the environment's public origins (smoke targets) |
| var | `NEON_PROJECT_ID` | that environment's Neon project (MIGR-04 snapshot; unset ⇒ the snapshot step skips) |
| secret | `HETZNER_SSH_KEY` | the CD deploy **private** key for that box (below) |
| secret | `SMOKE_CLIENT_SECRET` | `= OpenIddict__ApiClientSecret` from that box's `.env` |
| secret | `NEON_API_KEY` | project-scoped Neon key (MIGR-04) |

The third environment, `desktop-release`, deploys nothing, holds no secret and has only this
([The signing computer](#the-signing-computer)):

| Kind | Name | Value |
|---|---|---|
| var | `DESKTOP_SIGNER_THUMBPRINT` | the thumbprint of the owner's Certum code signing certificate, 40 hexadecimal digits |

> ⚠️ **A stale `SMOKE_CLIENT_SECRET` looks exactly like a broken deploy.** It is the one value here
> that lives in *two* places, the box `.env` and the GitHub secret, and nothing keeps them in step.
> Rotate the OpenIddict keys on a box without setting the secret again and CD still deploys: images
> pull, the migration gate passes, the containers come up, and then smoke's `client_credentials` leg
> gets **401**, CD judges the rollout red and **rolls it back automatically**. The log blames the
> release; the fault is the secret. Whenever you rotate `OpenIddict__ApiClientSecret`, set this again
> at the same time, **per environment**, and check it with the hand-started smoke
> ([Post-deploy smoke test](#post-deploy-smoke-test) → "In CI") before the next deploy. There is no
> repository-level copy (#1335), so an environment without its own `SMOKE_CLIENT_SECRET` stops CD at
> the "not wired for ssh deploys" check, before anything touches the box. **Never set it without
> `--env`:** a workflow cannot tell a repository copy from an environment one, so a repository copy
> would again fill in, unseen, for an environment that has none.

**Allow only `main` to use the environment (#1336).** GitHub gives an environment's secrets to any
job that names it, from any branch, unless the environment limits the branches. `staging` has no
reviewer, so without this rule a workflow on any pushed branch would get the staging deploy key at
once. Set it on **all three** environments: Settings → Environments → `staging` (then `production`,
then `desktop-release`) → **Deployment branches and tags** → **Selected branches and tags** → **Add
deployment branch or tag rule** → Ref type **Branch**, name pattern `main` → **Add rule**. On
`desktop-release` the rule refuses a job from any other branch that names it; the release workflow
also refuses every ref but `main` itself.

On `production` and `desktop-release`, the owner is the only required reviewer, with "Prevent
self-review" off, so the owner can approve a run the owner started. Untick "Allow administrators to
bypass configured protection rules" on all three (#1637). The owner approves as the reviewer, so the
bypass adds nothing for the owner and is one more way past the gate. **Approve both only in the
browser, and let no stored access token have the right to approve** (owner decisions of 2026-12-02 on
#1440 and 2026-12-13 on #1443). A reviewer's token can approve through the API: a classic token or any
OAuth sign-in with the `repo` scope (`gh` in the browser, an IDE), and a fine-grained token with write
access to **Deployments**. Write access to **Administration** is as bad: it can take the reviewer and the
branch rule off the environment. So give `gh` a fine-grained token with neither. GitHub creates a missing
environment with no rules the first time a job names it, so create `desktop-release` with these
settings before a workflow that names it reaches `main`. Check it:

```bash
gh api repos/koniecdev/LotroKoniecDev/environments \
  --jq '.environments[] | {name, can_admins_bypass, deployment_branch_policy,
        rules: [.protection_rules[] | {type, prevent_self_review, reviewers: [.reviewers[]?.reviewer.login]}]}'
# all three: "can_admins_bypass": false,
#            "deployment_branch_policy": {"custom_branch_policies": true, "protected_branches": false}
# production and desktop-release also have
#   {"type": "required_reviewers", "prevent_self_review": false, "reviewers": ["koniecdev"]}
for e in staging production desktop-release; do
  gh api "repos/koniecdev/LotroKoniecDev/environments/$e/deployment-branch-policies" \
    --jq '[.branch_policies[] | {name, type}]'
done
# all three: [{"name":"main","type":"branch"}]
```

- **No tag rule in the environments' deployment rules.** Nothing deploys from a tag, and no rule
  limits who may push one, so a tag rule there would let anyone with write access deploy any commit by
  tagging it. (The `desktop-v` tag ruleset below is another GitHub feature: it limits who may move or
  delete a tag, and gives no tag the right to deploy.)
- **Not "Protected branches only".** `main` is guarded by a ruleset, not by a classic branch
  protection rule. GitHub documents that option only for branch protection rules, and says that with
  none of them every branch may deploy.

**Proving a change to a job that names an environment** (`deploy.yml`, `smoke.yml`, the deploy jobs in
`cd.yml`). A run from a branch is refused now, so prove such a change after the merge, or with a
temporary rule: add a branch rule for that one branch on `staging` only, never on `production`, run
the proof, and delete the rule straight after. While the rule exists, that branch can read staging's
secrets. During the proof the production job is refused at once. The proof run's own rollback still
works, because the rollback checks its target against `main`. But after a proof deploy, staging runs
the branch's images, and the next `main` deploy cannot roll back to them. So after you delete the
rule, put a `main` build back on staging at once: start `cd.yml` from `main` with both inputs empty and
reject its production step.

The `signed-installer` and release jobs of `desktop-release.yml` are proven only after the merge: start a
run from `main`, sign it on your computer, approve the first gate, see the install test pass, and Reject the
second approval ([Cutting a desktop release](#cutting-a-desktop-release)). A temporary rule does not help
there, because the workflow itself refuses every ref but `main`.

**The `desktop-v` tag rule** (#1709; ADR-0070, amendment of 2026-12-21). Anyone with write access can move
or delete a tag. A moved `desktop-v` tag would hide commits from the list you read before the hardware-key
signing, and a deleted one hides a release from that script's key check (ADR-0080 §5) and frees its version
number. The signing script already passes over a tag that no run you approved built; this rule stops the
move and the delete themselves. Set it once, in the browser, for the same reason as the environments above:
no stored token may have **Administration** write. Settings → Rules → Rulesets → New ruleset → **New tag
ruleset**: name `desktop-v tags`, Enforcement status **Active**, Bypass list **Repository admin** (always),
Target tags → Add target → **Include by pattern** `desktop-v*`, and of the rules tick only **Restrict
updates** and **Restrict deletions**. Creation stays open, because the release job makes the tag with its own
token, and that token is never a bypass: any branch's workflow could get one. Check it:

```bash
id=$(gh api repos/koniecdev/LotroKoniecDev/rulesets --jq '.[] | select(.target == "tag") | .id')
gh api "repos/koniecdev/LotroKoniecDev/rulesets/$id" \
  --jq '{target, enforcement, include: .conditions.ref_name.include, rules: [.rules[].type], bypass: .bypass_actors, current_user_can_bypass}'
# {"bypass":[{"actor_id":5,"actor_type":"RepositoryRole","bypass_mode":"always"}],"current_user_can_bypass":"always",
#  "enforcement":"active","include":["refs/tags/desktop-v*"],"rules":["update","deletion"],"target":"tag"}
```

Then prove that `gh`, as you use it for a take-down, can still delete a tag. Make a tag that matches the
rule but is no version, and delete it. Nothing reads `desktop-vproof`: the app and the website read
releases, not tags, both release scripts skip a tag that is no version, and no workflow starts on a tag.

```bash
gh api -X POST repos/koniecdev/LotroKoniecDev/git/refs -f ref=refs/tags/desktop-vproof \
  -f sha="$(gh api repos/koniecdev/LotroKoniecDev/git/ref/heads/main --jq .object.sha)"
gh api -X DELETE repos/koniecdev/LotroKoniecDev/git/refs/tags/desktop-vproof
```

If the delete is refused, your token does not get the admin bypass. Then every hand delete of a `desktop-v`
tag (step 6 of [Cutting a desktop release](#cutting-a-desktop-release), and a take-down) goes: Settings →
Rules → Rulesets → `desktop-v tags` → Enforcement **Disabled**, the delete, then **Active** again at once.
The release job's own token can no longer delete a tag: after a release job that failed after it made its
tag, you delete that tag by hand (step 6).

**Mint a CD deploy key per box**: one key per environment, so a staging compromise cannot touch prod.
It is the `deploy` user's key, never `root`'s:

```bash
ssh-keygen -t ed25519 -N '' -C 'github-cd-staging' -f ./cd-staging      # no passphrase: CD is non-interactive
ssh-copy-id -i ./cd-staging.pub deploy@91.98.74.228                     # or append the .pub to /home/deploy/.ssh/authorized_keys
gh secret set HETZNER_SSH_KEY --env staging < ./cd-staging              # the PRIVATE key
gh variable set HETZNER_HOST --env staging --body '91.98.74.228'
gh variable set HETZNER_SSH_KNOWN_HOSTS --env staging --body "$(ssh-keyscan -t ed25519 91.98.74.228)"
rm ./cd-staging ./cd-staging.pub                                        # GitHub + the box now hold the only copies
```

Repeat for `production` with the prod IP and `--env production`. Then delete the local private key:
losing it costs one re-mint, and a copy lying around is a spare key to prod.

**Host-key pinning is not optional.** `HETZNER_SSH_KNOWN_HOSTS` is why CD can run with
`StrictHostKeyChecking=yes`; without it the deploy would trust whoever answers on that IP and hand
them the deploy key. Re-provisioning a box changes its host key: run the `ssh-keyscan` line above
again, or every deploy fails at the ssh step (that failure is the pin working, not a bug).

### Deploy or roll back by hand

The same script CD runs, so a hand run and a CD run leave the app in the same state. A hand run does not
touch the monitoring in `/opt/obs`, and CD does: when the commit changes it, for example a log text
together with its alert rule, also run the commands under "By hand" in
[The observability stack](#the-observability-stack). Check the tag first, on your own machine, with the check CD uses (it needs `gh` signed in and `docker buildx`; run
`docker login ghcr.io` first if the packages are private):

```bash
line="$(REGISTRY=ghcr.io IMAGE_NAMESPACE=koniecdev GITHUB_REPOSITORY=koniecdev/LotroKoniecDev \
  GITHUB_REF=refs/heads/main scripts/ci/resolve-verified-digests.sh sha-1a2b3c4)"
# $line is EXPECTED_DIGESTS=<four repo@digest refs>, and empty unless all four were built by cd.yml from main
[ -n "$line" ] && ssh deploy@<box> "IMAGE_TAG=sha-1a2b3c4 EXPECTED_DIGESTS='${line#EXPECTED_DIGESTS=}' bash /opt/lotro/deploy.sh"
```

With `EXPECTED_DIGESTS`, `deploy.sh` refuses any pulled image that is not one of the checked digests,
so a tag moved between the check and the pull cannot slip in.

Name a `sha-<short>` tag. The script refuses every other one, `latest` too: it pins the tag in `.env`, the next
automatic rollback returns to whatever `.env` names, and `latest` moves with every green CI run.
Never skip the check above: `deploy.sh` itself checks no build provenance, so without
`EXPECTED_DIGESTS` it would also run a tag that never passed CD's checks (one pushed by hand, or one
from before ADR-0070 whose build failed after its push).

Rolling back = deploying the previous tag. The tag that is live now is the `IMAGE_TAG` line in
`/opt/lotro/.env` (written only after a successful roll, so it never lies), and every CD run prints the
one it replaced (`PREVIOUS_IMAGE_TAG=…` in the job log, plus the deployed tag in the run summary).
GHCR keeps every `sha-<short>`, so any commit built on `main` can still be deployed (an image built
from a branch or a tag fails the check). Deployable is not the same as safe: since #1497, never roll
back to a commit before #1384, a rollback to one without #1497 freezes rows, and a rollback to one
without #1421 needs one SQL statement first (see [What `deploy.yml` does](#what-deployyml-does)). A
rollback to an older RabbitMQ minor leaves the box with no broker, so no e-mail goes out
([New broker versions](#new-broker-versions-and-their-feature-flags)). The config that was live before
the last deploy sits in `/opt/lotro/.previous/`: restore those three files first if you are undoing a
compose or Caddyfile change, not just an image change.

**CD says that an earlier deploy still runs on this box.** Somebody cancelled a run, or its connection
broke, and the box has not finished it. Until it ends, CD and a hand run of `deploy.sh` are refused, or
the old one would later put its own old files over the new ones (#1205). `ps -fu deploy` on the box shows
what it still does. Wait for it, then start the deploy again. When it hangs, stop its `docker` command
with `kill`: `deploy.sh` then ends, and the box puts the old config back by itself when the new tag is not
pinned yet. A migration is a container of its own and goes on after its command: `docker ps` shows it, and
`docker stop` ends it. The box does not put the old images back, because a cancelled run gets no rollback.
When `docker compose ps` shows the new tag, the new containers run next to the old config, so deploy again
before the next reboot of the box.

Two edges worth knowing. `deploy.sh` prunes unused images older than 14 days
(`PRUNE_UNUSED_OLDER_THAN`), so an older tag may need a fresh pull on the box; GHCR still has it.
`deploy.sh` pulls it for you. A pull by hand needs `DOCKER_CONFIG=/nonexistent` in front, or a stored
login that has expired fails it ([Gotchas](#gotchas)). And rolling back through CD (**Actions → CD
→ Run workflow** with an `image_tag`) works only from `main`, the `image_tag` must
be an image built from `main`, and the run still goes through the staging→prod gate. It builds
nothing when the tip of `main` has its images. But it first builds the commit
it was started on (the tip of `main`) when that commit has no images yet.
That is common: a commit that only changed docs starts no CI, so it starts no CD and gets no images.
A failed build there stops the deploy, a rollback included (#1424).

### Marking the old rows with nothing to translate (#1822)

An import gives the status `NothingToTranslate` only to a row that it adds or whose English it changes. This
step gives it to the rows that were in the database before #1421. No deploy starts it. You start it by hand,
once per box, and it is safe to start again: a second run finds nothing to change. Two things take the status
off those rows again, so start the step again after each of them:

- the rollback statement of [What `deploy.yml` does](#what-deployyml-does);
- a database restore to a time before the last run of the step.

**When.** After the deploy job of that box is green, never during a deploy or an import. Look at the deploy
job, not at the whole CD run: a run that asked for production stays "waiting" until its approval. During a deploy the box's
`.env` still names the old image. An import that meets a row the step just changed fails with a 409, and then
it needs a second upload.

On the box, as `deploy`:

```bash
cd /opt/lotro
DOCKER_CONFIG=/nonexistent docker compose -f compose.hetzner.yaml run --rm --no-deps tms-api mark-nothing-to-translate
echo $?
```

On the local production-parity stack the word alone would replace the whole command, so write it out:

```bash
docker compose -f compose.prod.yaml --env-file .env.prod run --rm --no-deps tms-api \
  dotnet LotroKoniecDev.TranslationSystem.API.dll mark-nothing-to-translate
```

**What it prints.** One line per 5,000 rows, then a last line with the totals. On prod they should be close to
these numbers, counted there on 2026-12-26 (282 of the 59,742 marked rows are removed from the game):

```text
{"@t":"…","@mt":"Done: checked {CheckedRows} untranslated rows and marked {ChangedRows} as nothing to translate","CheckedRows":792386,"ChangedRows":59742,…}
```

- **It worked when `echo $?` prints 0 and the last line starts with `Done: checked`.** A 1 means that the step
  failed, or that the word is mistyped. After anything but 0, start the step again: every 5,000 rows are saved
  on their own, and the next run takes what is left.
- **Lines with `"@l":"Error"` and then more progress are retries.** The step repeats a broken connection, a
  timeout, a deadlock or a locked row up to three times.
- **It stops with an error** when somebody saves a row in the moment the step writes it (that save stays), or
  when rows stay locked for about two minutes, as during a long import. The last 5,000 rows can be saved or
  not, and the next run finds out by itself.
- **Ctrl+C stops it**, and nothing is left half done.
- **`Unknown start argument, nothing started`** means the word is mistyped.
- **`Now listening on`** means that the image is older than #1822 and has started a second web server. Stop it
  with Ctrl+C, and wait for a deploy that contains #1822. The web server also ends with exit code 0, and
  nothing was marked.

The website keeps working while the step runs, and players' files do not change. The numbers at the top of the
translator's panel are new within 30 seconds. The home page, the start page of the catalog, its sums on the panel and
its progress filter keep the old ones until their next count, because the step runs outside the API's process ("The
home page numbers come from memory" and the point after it, in [Gotchas](#gotchas)). On a local database with as many untranslated rows as prod the first run
took 32 seconds and used about 320 MB, and the second run took 12 seconds. The boxes are further from their database,
so expect it to take longer there (not measured).

**It only gives the status.** If the rule ever gets narrower, no run takes the status off a row again. Once
#1422 lets the admin take the status off by hand, a repeat run would undo that choice, so read #1422 before
you start the step after it. The same goes for #1345 and #1385: a row that loses its last Polish there becomes
`Untranslated`, and a run would give it the status although the owner has not ruled on that
([spec 0014](../specs/0014-translation-review-flow.md)).

## Releases

A release is an annotated git tag `vX.Y.Z` plus a GitHub Release with notes (ADR-0070). The wiki
page `Wersje-systemu` says what the number means and what 1.0 needs. No workflow listens to the tag
or the release: cutting one builds nothing and deploys nothing, and the images of a release are the
`:sha-<short>` images of its commit. To roll back to a release, run CD by hand from `main`
with that `image_tag` (mind the build first, in "Two edges worth knowing" above). Such a run puts
the release's images next to the config of the tip of `main` (the compose file, the Caddyfile,
`deploy.sh` and the monitoring files), and it skips the N-1 gate with a warning. Before you approve it, check that neither
the config nor the schema changed in a way the older images cannot run with (#1434).

### Cutting a release

Run it in a terminal, in a clone of the repo, never in a Claude session: almost all of it is waiting.

```bash
scripts/release.sh --list    # what is on main but not released, and the proposed number; changes nothing
scripts/release.sh           # the whole release
```

The script:

1. picks the newest commit on `main` that can be deployed, and waits for its CI;
2. shows the change list and the number. The changed files decide which changes count, and the issue labels
   then say minor or patch (ADR-0070, amendment of 2026-12-29). When nothing raises the number, it asks for
   a version, and Enter stops before any deploy;
3. asks for production, unless production runs that commit already. **You approve it in the browser**; the
   script prints the link. It never approves, rejects, cancels or repeats a run;
4. shows the notes that one headless `claude` call wrote during the deploy, or the raw change list when that
   call failed;
5. publishes after `y`. `e` edits the notes, `v` changes the version, `q` stops with no tag.

Before it publishes, the script checks once more that production still runs the commit and that nobody made a
newer release meanwhile. It never moves production back: when a newer commit went out while it waited, it stops, and
tells you when its own request still waits and must be rejected.

Ctrl-C stops only the script, never the deploy on GitHub. Start it again at any time: it follows a request that
is not finished, and it skips the deploy when production already runs the commit. After a red deploy or a
rejection it makes no tag, and a new start asks for a new deploy. When it stops between the tag and the
release, it prints the commands that finish the release.

**After a deploy or a rollback by hand on the box**, check the box first (step 2 of
[Cutting a release by hand](#cutting-a-release-by-hand)). The script knows only the deploys that GitHub
recorded, so it can think that production already runs the commit. Then ask for the commit with *Run
workflow* before you start the script.

It needs `git` and `gh` 2.87 or newer. With `jq` and the `claude` CLI it can write the notes.

**The rights of the `gh` login.** With a fine-grained token for this repository, give *Actions: write* (it
starts the deploy) and *Contents: write* (the tag and the release), and nothing else: the repository is
public, so everything the script reads needs no right. **Never give *Deployments: write* or
*Administration: write*** to a token on a computer: the first can approve a production deploy, the second
can switch the gate off (owner decision of 2026-12-02, #1440). When the login may not start the deploy, the
script prints the steps for the browser.

### Cutting a release by hand

For a release the script cannot make: a commit that is not the newest one, or a computer without the tools.

1. **Deploy the commit**, when production does not run it yet: *Run workflow* with its full SHA in `commit`,
   then approve it ([Continuous deployment](#continuous-deployment-cd-over-ssh) → "Asking for
   production").
2. **Check which commit prod runs.** The box is the ground truth: its `.env` names the image tag that is
   live, and `deploy.sh` writes it only after a good roll. On the prod box:

   ```bash
   sed -n 's/^IMAGE_TAG=//p' /opt/lotro/.env      # sha-1a2b3c4
   ```

   Then turn the short sha into the full one: `git fetch origin && git rev-parse '1a2b3c4^{commit}'`.
   The deployment record is not enough: it names the tip of `main` when the run started, not the commit
   that was deployed. The name of the run's production job says the commit, but a deploy by hand on the box
   leaves no run at all.
3. **Check that the commit has ADR-0070.** A tag push runs the `cd.yml` of the tagged commit, and an
   older `cd.yml` builds the images again on a tag. This must print `has ADR-0070`:

   ```bash
   git cat-file -e <sha>:docs/adr/0070-a-release-is-a-git-tag-and-cd-builds-each-commit-once.md && echo "has ADR-0070"
   ```

   If it does not print `has ADR-0070`, do not tag that commit: deploy a newer commit to prod
   first, then start again at step 1.
4. **Tag it and push the tag:**

   ```bash
   git tag -a v0.1.0 <sha> -m "v0.1.0"
   git push origin v0.1.0
   ```

5. **Publish the release** with short notes on what changed for translators and players. `--latest`
   keeps GitHub's "Latest" on the server's releases; desktop releases never take it (below):

   ```bash
   gh release create v0.1.0 --verify-tag --latest --title "v0.1.0" --notes-file <notes file>
   ```

### Cutting a desktop release

The desktop app has its own numbers, `desktop-vX.Y.Z`, separate from the server's (ADR-0070,
amendments of 2026-11-16, 2026-12-07, 2026-12-13 and 2026-12-14; spec 0016). A desktop release is made by
a workflow, never by hand. The owner signs its installer on his own computer, approves the run twice, once
to let it take that installer and once for the publishing, and then signs the release with a hardware key
(ADR-0080).

The two signatures do different jobs. The **code signature** (Certum, ADR-0082) tells Windows and the
player who made the file. The **hardware-key signature** (ADR-0080) tells the installed apps that this
update comes from the owner.

1. **Check `main`.** The workflow builds the tip of `main`. Look at the last `CI` run on `main` in the
   Actions tab: when a code change is still red or running, wait. The workflow does not check this
   itself, because `ci.yml` skips docs-only commits. When the app in this release calls a new
   address or sends something new, also check that the privacy policy on prod already says so
   (section 09, `/Account/PrivacyPolicy#desktop-app` on the auth origin). If it does not, promote
   prod first (#1673).
2. **Run it.** Actions → "Desktop release" → "Run workflow", branch `main`, version `X.Y.Z` (for the
   first one, `0.1.0`), and optional release notes. Or from a terminal:

   ```bash
   gh workflow run desktop-release.yml --ref main -f version=0.1.0 -f notes="Pierwsze wydanie aplikacji."
   ```

   Before it builds anything, it refuses a branch other than `main`, a version that is not three
   plain numbers, 0.0.0, a version whose tag exists, a version not above the highest
   `desktop-v` tag, and every re-run (step 7). Note your run's number in the Actions list, where the
   run is titled `Desktop release X.Y.Z`.
3. **What it does**, in four jobs:
   - *Build the app*: the exe stamped with the version, with a .NET 10 SDK.
   - *Take the installer the owner signed*: waits for your **first approval**. Before it, you build and
     sign the Inno Setup installer on your computer (step 4), which signs the exe, the uninstaller and the
     installer, and your script puts it in a draft release made for this run. The job takes it from there
     and refuses it unless it names this run in its stamp and your pinned certificate signed it.
   - *Check the signatures, install and uninstall*: on a clean runner, checks the three signatures,
     installs it silently, installs it again over the running app, makes two installs fail on purpose,
     tries an uninstall while the app runs, uninstalls it, and checks each step.
   - *Tag and publish the release*: waits for your **second approval** (#1637). Only then does it
     create the tag `desktop-vX.Y.Z` on that commit and publish the release with
     `LotroPoPolsku-Setup-X.Y.Z.exe` and its `.sha256`. The release is not marked Latest. Installed
     apps do not offer it until you sign it with your hardware key (step 5).
4. **Sign the installer on your computer, then approve the run, twice.** Approve each time in the browser:
   open your run → *Review deployments* → tick `desktop-release` → *Approve and deploy*. Never approve
   through the API, and let no stored token have the right to
   ([One-time setup per environment](#one-time-setup-per-environment)).
   - **Before you sign**, while the run waits at its first approval, check that it is your run (its
     number), that its title shows the version you meant, and that the run page shows the commit you
     meant. Then read what changed, since the last release, in the files that run on your computer next to
     your open SimplySign session, and in the workflow. Whoever changes them can sign in your name
     (ADR-0082, amendment of 2026-12-14, "Remaining risks"). Start at the commit of the last run that
     **you approved**.
     Do not start at the last green run, because a changed workflow can turn green with no approval, and
     not at a `desktop-v` tag, because anyone with write access can move it:

     ```bash
     git fetch origin main
     for id in $(gh run list --workflow desktop-release.yml --event workflow_dispatch --branch main --limit 20 --json databaseId --jq '.[].databaseId'); do
       if gh api "repos/koniecdev/LotroKoniecDev/actions/runs/$id/approvals" --jq '.[] | select(.state == "approved") | .user.login' | grep -x koniecdev; then
         gh run view "$id" --json displayTitle,headSha,url; break
       fi
     done
     git diff <that headSha> <this run's commit> -- .github/workflows/desktop-release.yml 'scripts/ci/desktop-release-*' scripts/sign-desktop-installer.ps1 installer/
     ```

     A change you do not know means: Reject the run and find out who made it.
   - **Sign it**, on the computer set up in [The signing computer](#the-signing-computer), from a clean
     checkout of the run's commit, with SimplySign Desktop closed:

     ```powershell
     git fetch origin
     git switch --detach <this run's commit>
     pwsh scripts/sign-desktop-installer.ps1 <run id>
     ```

     The run id is the long number at the end of the run's address (`…/actions/runs/<run id>`), not the
     short run number the Actions list shows.

     The script checks the run and your checkout, downloads the run's exe, and asks you to start SimplySign
     Desktop and log in with the code from your phone. It refuses a re-run, and a run in which a job ran on
     a machine that is not one of GitHub's own (#1709). Run nothing else from the repository while you are
     logged in. Then it builds and signs the installer, closes SimplySign Desktop, uploads the installer to
     the draft release `signed-installer-run-<run id>`, and asks for the **first approval**. After it,
     the run takes the file, and the script checks the run again and compares what the run took with its
     own files: it must print `MATCH`. Next to `MATCH` it prints a `Get-FileHash` line with the installer's
     hash: keep it for the test install in step 5.
   - **Before the second approval**, some minutes later, check that the install test is green, that its
     log says "The installer is signed by:" with your name, and that your script printed `MATCH`.
   - Approve only your own run, and Reject every other run that waits for an approval. If your run
     shows as pending, an older run is ahead of it: Reject that run when it reaches an approval, and
     yours goes on. If your run shows as cancelled, a newer dispatch replaced it while it was pending:
     Reject the other runs as they reach an approval, then start a new run with "Run workflow". Approve within 14 days:
     after that the files of the run are gone, so Reject the run, then start a new one.
   - **To drop a waiting run, Reject it** in the same dialog. A rejected run creates no tag and no
     release, and the version number stays free. A run rejected at its first approval after you signed
     leaves the draft `signed-installer-run-<run id>`, with an installer signed in your name. Your script,
     still waiting, deletes it when it sees the rejection; if it no longer runs, delete it on the Releases
     page (the script also deletes the drafts of ended runs at its next start). After a
     rejected second approval the signed installer still stays on the run page for 14 days, where anyone
     signed in to GitHub can download it, so delete the `desktop-installer` artifact there.
     *Cancel* does not end a waiting run: it stays waiting (#592) and blocks the next dispatch, which
     stays pending behind it.
   - Both approvals are checks on this workflow's path, not locks: a write credential can still publish
     without this workflow. The locks are the pinned thumbprint, which refuses an installer your
     certificate did not sign, and your hardware-key signature in step 5: the app refuses a release your
     key did not sign (ADR-0080).
5. **Sign it, after you installed and started it.** Every installed app installs a signed release at
   its next start, with no question, so your signature is the last check before every player gets
   it (owner decision of 2026-12-08 on #1679, ADR-0080 §6). First download `LotroPoPolsku-Setup-X.Y.Z.exe`
   from the release. **Before you start it**, check that it is the file you signed (#1709): anyone with
   write access can swap a file on a release, and the hardware-key script checks the release only later.
   In a PowerShell in the download folder, run the `Get-FileHash` line your signing script printed next to
   `MATCH` in step 4. Install only if it prints `True`. If that output is gone, use one of these two
   instead. Compare `(Get-FileHash -Algorithm SHA256 -LiteralPath .\LotroPoPolsku-Setup-X.Y.Z.exe).Hash`
   with the `SHA-256 …` line in the log of the run's "Take the installer the owner signed" job (the case
   of the letters does not matter). Or run
   `$s = Get-AuthenticodeSignature -LiteralPath .\LotroPoPolsku-Setup-X.Y.Z.exe; $s.Status; $s.SignerCertificate.Thumbprint; (Get-Item -LiteralPath .\LotroPoPolsku-Setup-X.Y.Z.exe).VersionInfo.ProductVersion`:
   it must print `Valid`, the value of `DESKTOP_SIGNER_THUMBPRINT`, and `X.Y.Z+<the first 12 characters
   of the run's commit>.<run id>`. The product version alone proves nothing: anyone can write it into a
   file. Then check the file's Properties → Digital Signatures: it must name the certificate's holder.
   Now install it on your PC over the app you have. It shows no admin prompt (#1707), and
   SmartScreen's warning, when Windows shows one, must name the certificate's holder and not an unknown
   publisher. The first release after #1707 needs one more check, the move of 0.2.2: see the end of this
   section.
   Start the app: it must open its main window, and „Graj” must work. Do not sign a release that fails
   here; take it down instead
   (below). Then sign it on your Linux computer, from a checkout of this repo, with the hardware key plugged
   in, once the release is published and within 14 days of the run's build (its artifact, which the
   script compares with, is gone after that; then cut a new version, and the unsigned release stays
   unsigned: the next signing leaves it out of its lists and still checks that it trusts the key):

   ```bash
   scripts/sign-desktop-release.sh X.Y.Z --key <the key file you made for desktop releases>
   ```

   `gh` must be able to read workflow runs and their artifacts and to upload release files. Before
   the key asks for anything, the script checks that the release, its tag, its run and its files are
   the ones one successful run built from `main`, that every job of that run ran on GitHub's own
   machines, and that every `desktop-v` release trusts this key. It does not check who started or
   approved that run: compare the run it prints under "Built by", with its attempt and start, with the
   one you approved in step 4, and its "Installer SHA-256" with the hash on the `MATCH` line of your
   signing script.
   Then it names the previous desktop release: the newest earlier one that this key signed, whose
   `.sha256` names its own installer, and whose tag points at the commit of a release run you approved
   (#1709). It names every release it passed over, with the reason. Then it prints the keys in this
   release's signers file, by fingerprint, each one the previous release did not trust marked NEW
   (and each one it trusted that this release dropped marked DROPPED), and the commits since that
   release. **Read both lists.** First check that the previous release it names is the last one you
   signed: both lists start there. A release it passed over because no approved run built it means
   that someone moved its tag, or that GitHub no longer keeps that run: find out which before you go
   on. The checks prove the files
   come from `main`, not that `main` holds only your changes. A key marked NEW that you did not add
   yourself, any key whose fingerprint you do not know when it says it compared nothing, or a commit
   that is not yours, means: press Ctrl-C and do not touch the key. A key someone else added would
   let them sign every later update. The lists are a help, not a lock: code from a changed `main`
   that already ran on this computer can change what the script prints (ADR-0080, "Remaining
   risks"). Otherwise enter the key's PIN and touch it. The script checks the new signature
   (SHA-256, touch and PIN) and uploads `LotroPoPolsku-Setup-X.Y.Z.exe.sha256.sig`. From then on,
   every installed app installs the release at its next start, with no question.
   - Use the daily key. The spare signs only when the daily one is lost (ADR-0080 §5); the script
     refuses a key that any `desktop-v` release does not trust.
   - A release you stopped at, or that the script refused, stays published and unsigned. No app's
     update check installs it, but anyone can download it by hand, and every later signing still
     needs it to trust your key. Once you know why it is wrong, take it down with its tag:
     `gh release delete desktop-vX.Y.Z --cleanup-tag --yes`.
   - A message that a job ran on a machine that is not one of GitHub's own means: do not sign, take the
     release down, and find out who added a runner (Settings → Actions → Runners).
   - A message that starts with "Not signed" means the key signed nothing and nothing was uploaded.
     One that starts with "Not uploaded" came after the touch: that signature was thrown away, and
     after a failed upload, check on GitHub whether the release got its `.sig` anyway. A message
     that says someone changed the release, or a tag that is not on `main`, means: stop, do not
     sign, and find out who changed it.
6. **When it fails** before the release, nothing was published and the version number is still free:
   fix, merge, run again. When your script or the `signed-installer` job refused, see
   [The signing computer](#the-signing-computer). A failed
   install test keeps the Inno logs and the app's log as an artifact. The installer is signed by then, so
   delete the run's `desktop-installer` artifact unless you run the failed job again. A
   release job that fails or is cancelled after it made the tag deletes a draft release under that tag
   and tries to delete the tag, unless the release already went public: then the release and its tag
   stay, because apps may already have taken the file, and the fix is the next version. The `desktop-v`
   tag rule lets only the repository admin delete a tag
   ([One-time setup per environment](#one-time-setup-per-environment)), so the job's own delete fails,
   and its error names the tag: delete the tag by hand as below, or release the next version. When the
   job could not ask GitHub about the release, it keeps the tag and says so in a warning. If that
   happened, if the step that makes the tag failed after GitHub had already made it (the clean-up runs
   only for a tag the job knows it made), or a run was killed so hard that it could not clean up (a
   force-cancel does that), check by hand. Only when `gh release view desktop-vX.Y.Z` finds no release
   and `git ls-remote --tags origin desktop-vX.Y.Z` still lists the tag, delete the tag
   before you run the version again:
   `gh api -X DELETE repos/koniecdev/LotroKoniecDev/git/refs/tags/desktop-vX.Y.Z` (if the tag rule
   refuses it, turn the rule off for the delete, as its setup says). A draft
   that a killed run left behind counts as no release: `gh release view` shows it with
   `isDraft: true`. Delete it first with `gh release delete desktop-vX.Y.Z --yes`, then the tag.
7. **To try again, start a new run with "Run workflow"; never "Re-run all jobs".** A re-run builds and
   publishes the commit of its first attempt, so a revived old run could publish old code under a
   version number that is still free (#1709). So the build job and the job that takes your installer
   refuse every re-run, your signing script refuses to sign one, and the release job takes a re-run only while its commit is still the
   head of `main`. Anyone with write access can re-run a run for 30 days, and it comes back with its
   old number and title: approve only the run you started and noted in step 2. The one re-run that
   works is for an install test that failed for a passing reason, while nothing has merged to `main`
   since the run started: "Re-run failed jobs" runs it and the release job again on the same signed
   installer, with no new signing. Once `main` has moved, start a new run instead. A run started
   before #1709 merged runs its own old checks, which let a re-run through: never re-run one.

A published release that turns out broken: once signed, installed apps install it at their next start,
so the fix is the next version. To take a release down (a legal request, LEGAL-09), delete it with its tag:
`gh release delete desktop-vX.Y.Z --cleanup-tag --yes`. The `desktop-v` tag rule lets this delete the tag
only through the admin bypass, which its setup proves once; if it keeps the tag, delete the tag as step 6
says. Releases in this repo are not immutable, so this works. Keep them that way: the signature is uploaded after the release is published (step 5),
and an immutable release would refuse it (ADR-0080). A signature cannot be taken back: anyone with
write access who kept a deleted signed release's files can publish it again.

The first real update, from `desktop-v0.1.0` to `desktop-v0.1.1`, passed on 2026-12-08 (comment on
PR #1666). The update with no question (#1679) needs its own proof: the release that carries it
still reaches players through the old question, and a pull request's build is 0.0.0, which never
checks. So it takes two releases: N with the change, then a test release N+1 with the same app. Do
not announce `desktop-v0.1.0` to players before these steps passed on a real Windows machine, with
the app started from its shortcut. Neither the app nor its installer asks for admin rights (#1707), so
no step shows a Windows prompt:

1. Install N by hand, from its release's installer (0.1.1 offers only a signed release, and you sign N
   only after this check). Start N. The start
   window checks for a new version, and the main window opens.
2. Publish N+1 and check it as step 5 says, which installs N+1 on your PC. Install N again by hand,
   from its release's installer, then sign N+1 and start N. The start window downloads N+1 with its
   progress bar and asks nothing. The app closes, the install shows only its progress, N+1 starts and
   opens its main window, and `%LOCALAPPDATA%\Programs\LotroPoPolsku\updates\update-install.log`
   exists.
3. Start the app again while it runs. A message says that it already runs, and the first window
   stays open.

**The first release after #1707 also moves every installed 0.2.x** out of Program Files, by itself, right
after you sign it (spec 0016, "The move from Program Files"). Installing that release by hand, as step 5 of
"Cutting a desktop release" says, does not run the move: a double click has no admin rights. The install
test moves a 0.2.2 on a clean runner, but nothing starts the move the way a player's app does. So before
you sign the first such release, try it on your PC:

1. Uninstall the new version, and install 0.2.2 from its release's installer. Start it once, so it has
   settings.
2. With 0.2.2 running, start the new installer as administrator with the flags the app uses. In a
   PowerShell started as administrator:

   ```powershell
   Start-Process .\LotroPoPolsku-Setup-X.Y.Z.exe -Wait -ArgumentList '/SILENT /NOCANCEL /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS'
   ```

3. 0.2.2 closes and the new version opens, with your game folder still set.
   `C:\Program Files (x86)\LotroPoPolsku` holds only `data` and `updates`, and the Windows settings list one
   "LOTRO po Polsku".

### The signing computer

The owner signs the app with his Certum certificate on his own Windows computer (ADR-0082, amendment of
2026-12-14). The certificate's key stays at Certum: SimplySign Desktop, Certum's client, offers it to Windows
while the owner is logged in with the account's e-mail and the code from the phone app. Nothing of that login
is stored anywhere, and no workflow logs in to Certum.

**Set it up once:**

1. Install PowerShell 7, the GitHub CLI, Inno Setup 6 **for all users** (the build script looks for it in
   `C:\Program Files (x86)\Inno Setup 6`), the **Signing Tools** of the Windows SDK and SimplySign Desktop.
   With winget, the SDK in a PowerShell started as administrator:

   ```powershell
   winget install --id Microsoft.PowerShell --exact
   winget install --id GitHub.cli --exact
   winget install --id JRSoftware.InnoSetup --exact --scope machine
   winget install --id Microsoft.WindowsSDK.10.0.26100 --exact --override "/features OptionId.SigningTools /quiet /norestart"
   winget install --id Certum.SmartSignSimplySignDesktop --exact
   ```

2. Turn off SimplySign Desktop's start with Windows (in its settings, and in Task Manager → Startup apps).
   A session that opens at sign-in would be open while code from the repository runs, and with no PIN
   window any program of yours can sign through it. The script refuses to start while SimplySign Desktop
   runs.
3. Sign `gh` in with a token that has **Actions** read and **Contents** read and write on this repository,
   and never **Deployments**, **Administration** or **Environments** write: the script reads the run and
   makes the draft, and no token may approve a release
   ([One-time setup per environment](#one-time-setup-per-environment)). The script refuses a classic or
   OAuth token with the `repo` or `public_repo` scope, as `gh`'s sign-in in the browser gives one.
4. Put the thumbprint of the certificate into the `desktop-release` environment as the variable
   `DESKTOP_SIGNER_THUMBPRINT` (Settings → Environments → `desktop-release` → Add environment variable).
   It is public: every signed file shows it. After a login, PowerShell shows it:
   `Get-ChildItem Cert:\CurrentUser\My | Where-Object Issuer -match Certum | Format-List Subject, Thumbprint, NotAfter`.
   Never make it a repository variable: a job reads a repository variable of the same name when the
   environment has none, and everyone who may write to the repository can change those. GitHub's docs
   let only the owner set an environment's variables in a personal account repository; its REST
   reference reads looser, so the `MATCH` line stays your check too.
5. Delete the secrets `CERTUM_EMAIL` and `CERTUM_OTPAUTH_URI` of the old login from the environment, if they
   are still there.

**When it fails:**

| Who says what | What to check |
|---|---|
| your script: SimplySign Desktop already runs | close it (its tray icon, then Exit) and run the script again |
| your script: the run is not waiting, not yours, not of `main`, or its first gate is passed | sign only your own release run of `main`, while it waits at its first approval |
| your script: the checkout is not at the run's commit, or has changes | a clean checkout, `git switch --detach <the run's commit>` |
| your script or the build script: Inno Setup 6 or signtool is missing | the one-time setup above |
| your script: no valid Certum code signing certificate | the login; then the certificate in the Certum panel: ended, revoked or not active yet |
| your script: SimplySign Desktop offers 2 valid Certum code signing certificates | a renewal: run it again with `-Thumbprint` and the one `DESKTOP_SIGNER_THUMBPRINT` names |
| your script: gh is signed in with a token that has the scopes … | sign `gh` in with the token of step 3 above |
| ISCC: `signtool` failed, or gave up after its retries | the SimplySign login (a login or PIN window may wait behind other windows), then Certum's timestamp server; run the script again |
| your script: the run is attempt 2 or later | a re-run is never signed: start a new run with "Run workflow" and sign that one |
| `signed-installer`: this is attempt 2 or later of the run | a re-run never takes a signed installer: start a new run with "Run workflow" and sign that one |
| your script: a job ran on a runner that is not one of GitHub's own machines | do not sign. Reject the run, and find out who added a runner (Settings → Actions → Runners) |
| `signed-installer`: `DESKTOP_SIGNER_THUMBPRINT` is empty or not a thumbprint | set the variable (step 4 above); the run has ended, so start a new run with "Run workflow" and sign it while it waits |
| `signed-installer`: it found 0 or 2 draft releases of the run | the run has ended, so your script refuses it now: start a new run with "Run workflow", sign it while it waits at its first approval, then approve; delete an extra draft of the old run first |
| `signed-installer`: signed with another certificate | the run has ended. After a renewal, update the variable, then start a new run and sign it. Otherwise someone changed the draft: find out who before you sign anything again |
| `signed-installer`: made for another run, or the `.sha256` does not match | the run has ended. Someone changed the draft, or you signed another run: find out which, then start a new run and sign it while it waits |
| your script: `MISMATCH` | the run took a file you did not sign: Reject it at its second approval, which comes after the install test, and find out who changed the draft |
| your script: it could not download the installer that the run took | no `MATCH` yet: compare the SHA-256 that the `signed-installer` job printed in its log with the one your script printed after the upload. Approve the second gate only when they are equal; otherwise Reject it |
| install test: a signature is not `Valid`, or does not hold the certificate of its issuer | Windows on a clean machine does not trust the file. Do not release it. Look at the file's signature on your PC, and for the missing issuer add Certum's intermediate to the sign command (`/ac`) in a pull request |
| install test: a signature has no timestamp | Certum's timestamp server; the run has ended, so start a new run later and sign it |

There is no switch that publishes an unsigned release.

**The certificate ends on 2027-12-13.** Releases signed before that stay valid, because every signature
has a timestamp. Buy the next one some weeks earlier, in the same account: Certum checks the buyer's
identity first, which can take days. While both certificates are valid, the script asks which one to use:
run it with `-Thumbprint` and the one `DESKTOP_SIGNER_THUMBPRINT` names. Change the variable and the
thumbprint you pass together, before the first release you sign with the new certificate, or the
`signed-installer` job refuses that release.

**If your computer or your Certum account may be in someone else's hands:** whoever controls your computer
while you are logged in, or your account together with your phone, can sign any file in your name. At once:

1. Have Certum's helpline reset the access to SimplySign, which also gives the phone app a new code.
2. If a file you did not make carries your signature, have Certum revoke the certificate, and ask for a
   revocation date **before the first misuse**. Windows goes on trusting a file whose timestamp is older
   than that date, so a revocation from today on leaves the files signed yesterday trusted. Our own
   releases signed after that date lose their valid signature too, and new ones wait for a new certificate.
3. Look at the draft releases and the runs of `desktop-release.yml`, and at who can write to the
   repository.

Installed apps are safe meanwhile: they install only an update that the hardware key signed (ADR-0080).

### An image that failed its checks

CD names an image `sha-<short>` only after Trivy, cosign and the attestation passed, so a build that
fails half way leaves only an untagged digest, and re-running the job builds the commit again. There
is nothing to clean up.

A CD run stops at *Look up this commit's existing image* with "gh did not confirm that cd.yml in
… built it from <ref>" only when the tag exists and `gh` does not confirm that this repo's `cd.yml`
built it from the run's own ref. CD never builds over a tag, because a second build is not the
same image. The `gh` output just above that line says which case it is:

- the check could not reach GitHub for a moment;
- the image was built from another ref: a CD run on a branch whose head is this commit named it
  first;
- a tag pushed by hand, or one from before ADR-0070 whose build came before signing began or failed
  after its push.

1. `gh` could not reach GitHub: re-run the failed job once.
2. Built from another ref, on a run from `main`: merge a new commit, which gets its own image, or
   delete that image version (step 4) and re-run. On a run from a branch: run CD from the ref that
   built the image (from `main`, with its `image_tag`, when `main` built it).
3. A tag with no provenance: merge a new commit, or delete that image version (step 4) and re-run.
4. To delete an image version: on GitHub, open the package (`lotrokoniecdev-<image>` under the
   owner's Packages), **View and manage all versions**, then **Delete version** on the one tagged
   `sha-<short>`. Delete only an image that no box runs: check `IMAGE_TAG` in `/opt/lotro/.env` on
   staging and prod first. An image built from a branch may be running on staging.

**Never re-run the build jobs of a CD run that started before ADR-0070 merged** (GitHub allows a
re-run for 30 days). A re-run uses the `cd.yml` of the original run, which builds the commit again
and moves its tag. **Never run CD by hand from a ref whose head is from before ADR-0070** either: a
hand run uses that ref's own `cd.yml`, which builds again too. To deploy such a commit again, run CD
by hand from `main` with its `image_tag`. A new CD run that CI starts for a commit from before
ADR-0070 (after a re-run of its CI run, or when its CI ends after ADR-0070 merged) uses the new
`cd.yml`, which checks out that commit. It has no `commit-image.sh`, so the lookup fails and nothing
deploys from that run. The next CD run from `main` deploys a newer commit that contains it.

### An image the lookup cannot read

CD stops at *Look up this commit's existing image*, or at *Name the checked image*, with "Could not
tell whether … exists" when the registry answers anything but "not found" for the tag itself.
Usually the registry or the token failed for a moment: re-run the job once.

When the error above that line names a manifest by digest (`content at …/manifests/sha256:… not
found`), a child of the image index is gone: its platform image or its attestation. GHCR lists those
children as untagged versions of the package, so deleting untagged versions breaks the tagged image
that uses them. **Never delete untagged versions of the `lotrokoniecdev-*` packages by hand.** To
recover, delete the tagged `sha-<short>` version too (step 4 above, after the same check that no box
runs it), then re-run; or merge a new commit, which gets its own image.

## Database migrations

### Strategy (ADR-0008 §6, ADR-0023)

Schema changes apply as a **pre-deploy step**: a one-shot container that runs to completion *before*
the app containers are recreated, never from inside an application at startup. The rules:

- **Two write contexts, one job.** The Translation Management System (`ApplicationWriteDbContext`,
  schema `translation`, database `lotro_translation`) and the Auth server (`AuthDbContext`, schema
  `authsystem`, database `lotro_auth`) each have their own migration history. The job applies
  Translation first, then Auth.
- **The artifact is the migrator image** `ghcr.io/koniecdev/lotrokoniecdev-migrator`, built from
  `Dockerfile.migrator.prod` and published by CD. It holds two **self-contained**
  `dotnet ef migrations bundle` executables (one per context) on a lean `runtime-deps` base: no SDK,
  no `dotnet-ef` tool, no source.
- **Idempotent.** Each bundle applies only the migrations missing from that context's
  `__EFMigrationsHistory` table, so re-running it is a safe no-op.
- **The bundle RID follows the build platform** (#594). The bundles are self-contained, so their
  architecture must match the `runtime-deps` base, which resolves to whatever is being built for. The
  Dockerfile derives the RID from BuildKit's `TARGETARCH` (`amd64` → `linux-x64`, `arm64` →
  `linux-arm64`): CD's amd64 runners produce the `linux-x64` image the boxes run, and a local
  prod-parity build on Apple Silicon gets arm64 bundles with no build-arg. Override with
  `--build-arg TARGET_RUNTIME=<rid>`; an architecture with no mapping fails the build rather than
  shipping a wrong-arch image.
- **Fail fast = nothing serves half-migrated.** Any failure (unreachable DB, bad migration, missing
  connection string) exits non-zero. On the box, CD runs the migrator as **its own container before
  `up -d`**: see the warning in [What `deploy.yml` does](#what-deployyml-does).
- **Forward-only (ADR-0023).** There is no automated rollback step. EF down-migrations exist but are
  never run in a real environment; a bad migration is rolled forward with a new migration. The
  safety valve for a logically bad migration is a Neon restore: the deploy's pre-migration
  auto-snapshot (MIGR-04) or a point-in-time restore.

### Inputs (environment variables)

The migrator reads only the two Npgsql connection strings in the [migrator table](#migrator). Both
databases must already exist (see [Databases](#databases)).

### Running migrations

**On a box**: CD does this for you (the migration gate). By hand, as `deploy` (with
`DOCKER_CONFIG=/nonexistent`, so a stored login that has expired cannot fail the pull of a missing
image: [Gotchas](#gotchas)):

```bash
cd /opt/lotro
DOCKER_CONFIG=/nonexistent docker compose -f compose.hetzner.yaml run --rm --no-deps migrator
```

**Local production-parity stack (`compose.prod.yaml`)**: automatic. The `migrator` service runs to
completion and `auth-api` / `tms-api` wait for its success:

```bash
scripts/up-prod.sh --build
docker compose -f compose.prod.yaml --env-file .env.prod logs migrator   # watch it apply
```

**Anywhere else**: pull the published image and run it once against the target databases. Use the
**same image tag** you are about to deploy for the APIs, so schema and code move together:

```bash
docker run --rm \
  -e ConnectionStrings__TranslationDatabase="Host=…;Database=lotro_translation;Username=…;Password=…;Ssl Mode=Require;Timeout=60" \
  -e ConnectionStrings__AuthDatabase="Host=…;Database=lotro_auth;Username=…;Password=…;Ssl Mode=Require;Timeout=20" \
  ghcr.io/koniecdev/lotrokoniecdev-migrator:<tag>
```

Expected tail on success:

```
== TRANSLATION MIGRATOR DONE ==
== AUTH MIGRATOR DONE ==
== MIGRATOR COMPLETE ==
```

A non-zero exit means the migrations did **not** fully apply. Do not roll out the APIs; read the log,
fix forward, run it again.

### Authoring a new migration (developer, not operator)

Migrations are generated with the SDK + `dotnet-ef` against the source: see the CLAUDE.md "TMS — EF
Core migrations" command block for the exact `dotnet ef migrations add …` call (TMS resolves through
its Persistence project, Auth through its API project; only those two carry EF Core Design). Once
committed, the next CD build bakes them into the migrator image; operators never generate migrations.

### Verifying

```bash
# applied Translation migrations
psql "$ConnectionStrings__TranslationDatabase" -c 'SELECT "MigrationId" FROM translation."__EFMigrationsHistory" ORDER BY "MigrationId";'
# applied Auth migrations
psql "$ConnectionStrings__AuthDatabase"        -c 'SELECT "MigrationId" FROM authsystem."__EFMigrationsHistory" ORDER BY "MigrationId";'
```

### Recover from a bad migration (Neon PITR)

Forward-only (ADR-0023) means a logically bad or data-corrupting migration is **never** undone by a
down-migration in a real environment: the deploy's migrator gate commits the schema *before* any
traffic moves, and the pipeline's failure path rolls back **app code only**. The real safety valve is
the database's own history. Both real environments run on Neon (prod: ADR-0014; staging: a separate
Neon project, ADR-0018), and Neon keeps page history that allows an instant point-in-time restore of
a branch to any moment inside the retention window.

| Environment | Neon project | Branch (single, default) | History retention |
|---|---|---|---|
| production | `lotro-translator-prod` | `production` | **7 days** (604800 s) on Launch (ADR-0071); 6 h before the switch |
| staging | `lotro-translator-staging` | `production` | **6 h** (21600 s) |

- **Look the ids up live**; they change when a project is re-created. The project id is the
  `NEON_PROJECT_ID` variable of that GitHub environment, and the API lists the branch ids:

  ```bash
  gh variable get NEON_PROJECT_ID --env production        # staging: --env staging
  curl -s -H "Authorization: Bearer $NEON_API_KEY" \
    https://console.neon.tech/api/v2/projects/<project_id>/branches | jq '.branches[] | {id, name, default}'
  ```

- **6 hours is the Free-plan ceiling** (staging); Launch allows 7 days (prod). Check the live value at any time:

  ```bash
  curl -s -H "Authorization: Bearer $NEON_API_KEY" \
    https://console.neon.tech/api/v2/projects/<project_id> | jq .project.history_retention_seconds
  ```

- **A branch restore is branch-wide.** `lotro_translation` and `lotro_auth` live on the same branch,
  so they always rewind **together**. A rewound auth database would undo every account change made
  since the restore point, account deletions and cancellations included, and the privacy policy
  promises that a restore never brings a deleted account back. So the procedure saves auth before
  the restore and puts it back afterwards (#1378): as a whole when no auth migration is to blame, and
  account by account when one is.

#### Risk boundary — what can be undone, and how far back (MIGR-01, revised by #688)

The first outside translator started on prod on 2026-11-11, so the data can no longer be re-created
by hand. Since ADR-0071 the layers are:

| How far back | What | Granularity |
|---|---|---|
| up to 7 days | Neon point-in-time restore (Launch plan, history window 7 days) | to the second |
| the latest deploy | the MIGR-04 auto-snapshot (below) | the moment before that migrator run |
| up to 30 days | the nightly encrypted dump in R2 and in B2 ([Database backups](#database-backups)); the B2 copy survives the loss of every other account (ADR-0071, amendment of 2026-12-07) | one per night, 01:00 UTC |

**Still not covered:** rows written after the last dump that are also outside the history window
when Neon itself is lost (at most one day of work), and damage noticed more than 30 days later.
After such a loss, also a deletion or a cancellation made after the dump that neither Brevo's mail
log nor Loki still shows ([Neon is gone](#neon-is-gone-whole-database-restore), step 3). The e-mail
that step sends by hand covers the deletions. A cancellation with no record left comes back as a
waiting deletion, and the finalizer erases an account its owner chose to keep.

#### Procedure

Scenario: the migrator gate ran a migration that runs fine but is *logically* wrong: it dropped or
corrupted data, or broke the serving release beyond what N-1 compatibility (ADR-0023) guarantees.
Time matters: **the restore point must still be inside the history window** (7 days on prod, 6 h
on staging), unless you have the auto-snapshot, which never expires.

**0. Find the restore point, and pick the path for auth.** The deploy run's step summary prints a
**"DB restore point (pre-migration)"** table: the UTC timestamp captured just *before* the migrator
ran, the target migration per context, and the **auto-snapshot branch**. When it names one, prefer
[Restore from the auto-snapshot](#restore-from-the-auto-snapshot-migr-04): no timestamp math, no window
pressure.

Then check whether the bad release added an auth migration. In a clone of the repo, after
`git fetch origin`, with each image tag minus its `sha-` prefix (`sha-1a2b3c4` → `1a2b3c4`):

```bash
git diff --name-only --diff-filter=A <previous good> <bad> -- src/AuthSystem/LotroKoniecDev.AuthSystem.Persistence/Migrations \
  | grep -v -e '\.Designer\.cs$' -e 'ModelSnapshot\.cs$'
```

Check it against the **"Target migration — auth"** row in the run summaries of both deploys: the
same value in both means no new auth migration. When the two disagree (a mistyped path prints
nothing too), count it as a new one.

- **Keep auth:** no auth migration is to blame, and nothing suggests that the bad release's code
  damaged account rows. Step 4 puts auth back exactly as it was before the restore. The previous
  release runs on the newer auth schema, which N-1 compatibility guarantees (ADR-0023 §2).
- **Rewind auth:** an auth migration is to blame, or you are not sure. Step 4 keeps the rewound auth
  database and copies back the accounts that changed since the restore point.

**1. Put the last good release back first.** After the restore the schema is pre-migration again, and
only the previous release's code is proven against it (N-1 holds one step back; *new* code on the
*old* schema is the combination nothing proves). Check the previous tag and redeploy it on the box,
as in [Deploy or roll back by hand](#deploy-or-roll-back-by-hand):

```bash
line="$(REGISTRY=ghcr.io IMAGE_NAMESPACE=koniecdev GITHUB_REPOSITORY=koniecdev/LotroKoniecDev \
  GITHUB_REF=refs/heads/main scripts/ci/resolve-verified-digests.sh sha-<previous good short sha>)"   # on your machine
[ -n "$line" ] && ssh deploy@<box> "IMAGE_TAG=sha-<previous good short sha> EXPECTED_DIGESTS='${line#EXPECTED_DIGESTS=}' bash /opt/lotro/deploy.sh"
```

(When the rollout failed on its own, CD's automatic rollback already did this, and only steps 2–7
remain.)

**2. Stop the APIs and save auth.** The stop also empties their memory. A running `tms-api` would not
notice the restore: it would go on with the hash of the old players' file and the old home page
numbers (#1941, #1954). From here to the end of step 5, approve no deploy and run no CD
rollback: both run the migrator and then start every service (`deploy.sh`), and a CD deploy also
deletes the MIGR-04 snapshot. On staging there is nothing to approve: CD deploys every green push to
`main` by itself. So for a staging restore or the rehearsal, pause it first with
`gh workflow disable cd.yml` (and check with `gh run list --workflow cd.yml --limit 3` that no run is
in progress), and turn it back on with `gh workflow enable cd.yml` after step 5. A push made in
between deploys with the next one. Keep clear of 01:00–01:30 UTC (the nightly dump) and of 02:25 UTC
(ssh closes before the prod box's reboot). A reboot does not start a stopped container. Close every
other session on `lotro_auth` (a psql shell, an IDE data source): step 4 waits on their locks.

On the box, after the [shell helpers](#shell-helpers-paste-first) (they set `umask 077`: every file
below holds password hashes). Take both the dump and the export, whatever path step 0 picked: the
export is the fallback when the dump cannot go back.

```bash
dc stop auth-api tms-api
read -rs PGPASSWORD && export PGPASSWORD    # neondb_owner's password: Neon console → Connect
AUTH='host=<direct host> dbname=lotro_auth user=neondb_owner sslmode=require'
TRANSLATION='host=<direct host> dbname=lotro_translation user=neondb_owner sslmode=require'

# Grants to other roles. The restore in step 4 drops them, so keep this output: nothing is expected.
psql_in "$AUTH" -At -c "SELECT 'object', relname, relacl::text FROM pg_class WHERE relnamespace = 'authsystem'::regnamespace AND relacl IS NOT NULL UNION ALL SELECT 'column', attrelid::regclass || '.' || attname, attacl::text FROM pg_attribute WHERE attrelid IN (SELECT oid FROM pg_class WHERE relnamespace = 'authsystem'::regnamespace) AND attacl IS NOT NULL UNION ALL SELECT 'schema', nspname, nspacl::text FROM pg_namespace WHERE nspname = 'authsystem' AND nspacl IS NOT NULL UNION ALL SELECT 'default', defaclobjtype::text, defaclacl::text FROM pg_default_acl WHERE defaclnamespace = 'authsystem'::regnamespace"

docker run --rm -i --network host -e PGPASSWORD "$PG_IMAGE" \
  pg_dump --format=custom --schema=authsystem -d "$AUTH" < /dev/null > auth-before.dump
docker run --rm -i "$PG_IMAGE" pg_restore --file=/dev/null < auth-before.dump && echo 'the dump is complete'
psql_in "$AUTH" -At -c 'SELECT count(*), md5(string_agg(u::text, chr(10) ORDER BY "Id")) FROM authsystem."Users" u' \
  -c 'SELECT "MigrationId" FROM authsystem."__EFMigrationsHistory" ORDER BY 1' > auth-before.check
psql_in "$AUTH" -At -c '\copy (SELECT "Id", "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash", "SecurityStamp", "LockoutEnabled", "LockoutEnd", "AccessFailedCount", "DeletionScheduledAt", "EmailChangeRevertStamp", "EmailChangeRevertTo", "NormalizedEmailChangeRevertTo", "EmailChangeRevertArmedAt" FROM authsystem."Users") TO STDOUT' > users-before.tsv
[ "$(wc -l < users-before.tsv)" = "$(head -1 auth-before.check | cut -d'|' -f1)" ] && echo 'the export is complete'
```

Do not start step 3 before the dump check printed `the dump is complete`. When the export check
stays silent, run the export again. When it fails twice (a migration renamed one of its columns),
note it and go on: step 4 then counts the export as damaged.

**3. Restore the Neon branch to just before the migrator ran.** Use the project + branch ids you
looked up above and the step-0 timestamp:

```bash
curl -sf -X POST -H "Authorization: Bearer $NEON_API_KEY" -H "Content-Type: application/json" \
  "https://console.neon.tech/api/v2/projects/<project_id>/branches/<branch_id>/restore" \
  -d '{
    "source_branch_id": "<branch_id>",
    "source_timestamp": "<step-0 restore point, RFC 3339, e.g. 2026-07-05T14:03:00Z>",
    "preserve_under_name": "pre-restore-<yyyymmdd-hhmm>"
  }'
```

- `source_branch_id` is the **same branch** (a restore into its own history). In that mode
  `preserve_under_name` is **mandatory**, and it is also the undo: Neon parks the current
  (post-migration) head as a branch under that name, so the restore can be reversed and any
  post-migration writes can still be salvaged from it.
- Console alternative: project → *Branches* → `production` → **Restore** → *From this branch's
  history* → pick the timestamp.
- The restore is near-instant (copy-on-write). Any connection still open drops once.

**4. Put auth back as it was before the restore.** In the same shell as step 2.

*Keep auth.* Restore the step-2 dump over the rewound schema:

```bash
# The restore can drop only what neondb_owner owns. This must print neondb_owner and nothing else.
psql_in "$AUTH" -At -c "SELECT tableowner FROM pg_tables WHERE schemaname = 'authsystem' UNION SELECT sequenceowner FROM pg_sequences WHERE schemaname = 'authsystem' UNION SELECT nspowner::regrole::text FROM pg_namespace WHERE nspname = 'authsystem'"

docker run --rm --network host -e PGPASSWORD -v "$PWD":/restore:ro "$PG_IMAGE" \
  pg_restore --clean --if-exists --single-transaction --no-owner --no-privileges -d "$AUTH" /restore/auth-before.dump \
  && psql_in "$AUTH" -At -c 'SELECT count(*), md5(string_agg(u::text, chr(10) ORDER BY "Id")) FROM authsystem."Users" u' \
       -c 'SELECT "MigrationId" FROM authsystem."__EFMigrationsHistory" ORDER BY 1' > auth-after.check \
  && cmp auth-before.check auth-after.check && echo 'auth is back as it was'
```

Go on only when it printed `auth is back as it was`.

- When the restore worked but `cmp` prints a difference, something wrote to `lotro_auth` after
  step 2 (an API that was not stopped, a deploy). Do not start the APIs: find the writer first.
- The restore is one transaction: when it fails, nothing changed. An error that ends in
  `because other objects depend on it` names, on its `DETAIL` line, an object that the restored
  branch has and the dump has not (usually a table that a migration of the bad release dropped).
  Check that the dump does not hold it, then drop it and run the restore again:
  `docker run --rm -i "$PG_IMAGE" pg_restore --list < auth-before.dump | grep -F ' authsystem <name> '`
  prints nothing, then `psql_in "$AUTH" -c 'DROP TABLE authsystem."<name>"'` (`DROP SEQUENCE` or
  `DROP VIEW` when the `DETAIL` line names one).
- On any other error, take the rewind-auth path below, with the export from step 2.
- Grant again whatever the grant query of step 2 printed.

Then send every erasure to the translation system again. The translation database went back to the
restore point, so a translator profile erased after it shows its name again, and auth never sends
an erasure twice on its own. Erasing a profile twice is harmless.

```bash
psql_in "$AUTH" -c "UPDATE authsystem.\"OutboxMessages\" SET \"ProcessedOn\" = NULL WHERE \"Type\" = 'AccountErased'"
```

Note the `UPDATE` count for step 5. Keep the step-2 files until step 5 is done: they are the
fallback if auth-api does not come up. Rows of an outbox type that only the bad release knows meet the
previous release now: see [Rolling back past ADR-0065](#rolling-back-past-adr-0065).

*Rewind auth.* Keep the rewound database and copy back every account whose deletion date or
security stamp moved since the restore point. Every write that changes an address, a password, a
deletion or an undo link also changes the stamp, so this catches a deletion asked for after the
restore point, a cancellation made after it (also of a deletion asked for after it), and an
e-mail change undone after it. It also brings back password resets and e-mail changes made after the
restore point: the state before the restore is the truth. An account erased after the restore point
keeps a placeholder address, so the finalizer erases it again, with its message to the translation
system. What the redo does not select stays rewound: an e-mail confirmation and a failed-login
lockout made after the restore point (harmless; a person may be asked to confirm their address
again), and anything outside the `Users` columns it copies, such as a role granted or removed by
hand or on the admin's "Konta i role" page (the Reviewer role, #1488), or a row deleted by hand.
Check such changes against your own notes. A mail that was still
waiting in the outbox at the restore point goes out again, built from today's account state. The one
exception is the confirmation link of an e-mail change: when the account was copied back with a newer
security stamp, the link stays out and the person asks for the change again (#1799).

Do not use the export when it may hold the damage: an auth migration of the bad release writes,
drops or renames one of its columns; the bad release's code wrote one of them wrongly; that
migration dropped or relaxed the unique index `IX_Users_Email` or `EmailIndex`; or the export failed
in step 2. Then redo each deletion and cancellation by hand, from the sources and with the SQL of
[Neon is gone](#neon-is-gone-whole-database-restore) step 3 (match Loki's rows by `"Id"`). Finish
with the last three writes of the block below (the `UPDATE` of `OutboxMessages` and the two
`DELETE`s), then run the due-list block after it.

When the step-2 files are lost, the `pre-restore-*` branch still holds auth as it was at step 2:
give it a compute in the Neon console and take the dump and the export from its direct host. Use a
variable of its own for that host: `AUTH` must still name the restored branch in step 4.

First set the dry run:

```bash
END=ROLLBACK
```

Then run this block. With `END=ROLLBACK` it prints every account it would change and the accounts
the finalizer will erase, and changes nothing. Read the list, then type `END=COMMIT` and run this
block again. **The second run must end with `COMMIT`.** When it ends with `ROLLBACK`, nothing was
copied back: do not go on.

```bash
[ -s users-before.tsv ] && { cat <<'SQL'
BEGIN;
CREATE TEMP TABLE before_restore AS SELECT "Id", "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash", "SecurityStamp", "LockoutEnabled", "LockoutEnd", "AccessFailedCount", "DeletionScheduledAt", "EmailChangeRevertStamp", "EmailChangeRevertTo", "NormalizedEmailChangeRevertTo", "EmailChangeRevertArmedAt" FROM authsystem."Users" WITH NO DATA;
\copy before_restore FROM STDIN
SQL
  cat users-before.tsv; echo '\.'
  cat <<'SQL'
-- "Erased" is the ErasedAccounts rule: the marker address and no password.
CREATE TEMP TABLE redo AS
SELECT b.*, u."DeletionScheduledAt" AS restored_deletion,
       (b."Email" LIKE 'anon-%@anonymized.local' AND b."PasswordHash" IS NULL)
       AND NOT (u."Email" LIKE 'anon-%@anonymized.local' AND u."PasswordHash" IS NULL) AS erase_again
FROM before_restore b JOIN authsystem."Users" u USING ("Id")
WHERE b."DeletionScheduledAt" IS DISTINCT FROM u."DeletionScheduledAt"
   OR b."SecurityStamp" IS DISTINCT FROM u."SecurityStamp";
SELECT "Id", CASE WHEN erase_again THEN 'erase again' ELSE 'copy back' END AS action,
       restored_deletion, "DeletionScheduledAt" AS deletion_before_restore
FROM redo
UNION ALL
SELECT b."Id", 'NOT IN THE RESTORED DATABASE (registered after the restore point): ' || b."Email", NULL, b."DeletionScheduledAt"
FROM before_restore b WHERE NOT EXISTS (SELECT 1 FROM authsystem."Users" u WHERE u."Id" = b."Id")
ORDER BY 2, 1;
-- Placeholders first: two accounts may have swapped addresses, and the unique index checks every row.
UPDATE authsystem."Users" u
SET "Email" = 'redo-' || u."Id" || '@restore.invalid', "NormalizedEmail" = upper('redo-' || u."Id" || '@restore.invalid')
FROM redo r WHERE u."Id" = r."Id";
UPDATE authsystem."Users" u
SET "Email" = CASE WHEN r.erase_again THEN u."Email" ELSE r."Email" END,
    "NormalizedEmail" = CASE WHEN r.erase_again THEN u."NormalizedEmail" ELSE r."NormalizedEmail" END,
    "EmailConfirmed" = r."EmailConfirmed", "PasswordHash" = r."PasswordHash", "SecurityStamp" = r."SecurityStamp",
    "LockoutEnabled" = r."LockoutEnabled", "LockoutEnd" = r."LockoutEnd", "AccessFailedCount" = r."AccessFailedCount",
    "DeletionScheduledAt" = r."DeletionScheduledAt", "EmailChangeRevertStamp" = r."EmailChangeRevertStamp",
    "EmailChangeRevertTo" = r."EmailChangeRevertTo", "NormalizedEmailChangeRevertTo" = r."NormalizedEmailChangeRevertTo",
    "EmailChangeRevertArmedAt" = r."EmailChangeRevertArmedAt"
FROM redo r WHERE u."Id" = r."Id";
UPDATE authsystem."OutboxMessages" SET "ProcessedOn" = NULL WHERE "Type" = 'AccountErased';
DELETE FROM authsystem."SignInSessions";
DELETE FROM authsystem."OpenIddictTokens";
-- The finalizer's rule (14 days of grace, and 14 more while an undo link is live): it erases these at start.
SELECT "Id" AS due_now FROM authsystem."Users"
WHERE "DeletionScheduledAt" <= now() - interval '14 days'
  AND ("EmailChangeRevertArmedAt" IS NULL OR "EmailChangeRevertArmedAt" <= now() - interval '14 days')
  AND "Email" NOT LIKE '%@anonymized.local';
SQL
  echo "$END;"
} | psql_in "$AUTH"
```

- When the block prints nothing at all, `users-before.tsv` is empty or missing: the export failed,
  so treat it as damaged (above). `COPY <n>` must equal the account count in the first line of
  `auth-before.check`.
- The list marks each account `copy back` or `erase again`, with its deletion date in the restored
  database and before the restore. Read it before the `COMMIT` run.
- `NOT IN THE RESTORED DATABASE` marks an account registered after the restore point, with its
  address. It is gone with the rewind; tell its owner to register again. Skip an address of the
  form `anon-…@anonymized.local`: that account was erased.
- Note the third `UPDATE` count of the `COMMIT` run (the outbox reset) for step 5.
- A unique-index error means another account still holds one of the addresses, which only a damaged
  export can cause: treat the export as damaged (above).

After the `COMMIT` run, keep the due list for step 5:

```bash
psql_in "$AUTH" -At -c "SELECT \"Id\" FROM authsystem.\"Users\" WHERE \"DeletionScheduledAt\" <= now() - interval '14 days' AND (\"EmailChangeRevertArmedAt\" IS NULL OR \"EmailChangeRevertArmedAt\" <= now() - interval '14 days') AND \"Email\" NOT LIKE '%@anonymized.local'" > due-ids.txt
```

**5. Start the APIs.** auth-api first:

```bash
STARTED=$(date -u +%FT%TZ); dc start auth-api
```

`start` also runs the exited migrator container of the previous release again, because auth-api
waits for it. It has nothing to apply. When it fails, auth-api stays down: read `dc logs migrator`.

*Rewind auth only:* wait until the finalizer has erased every account on the due list. It runs once
at start, then only once a day.

```bash
if [ ! -f due-ids.txt ]; then echo 'due-ids.txt is not in this folder: do not go on'; else
  DUE="{$(paste -sd, due-ids.txt)}"
  for i in $(seq 1 30); do
    LEFT=$(psql_in "$AUTH" -At -c "SELECT count(*) FROM authsystem.\"Users\" WHERE \"Id\" = ANY('$DUE'::uuid[]) AND \"Email\" NOT LIKE '%@anonymized.local'")
    [ "$LEFT" = 0 ] && break; sleep 10
  done; echo "left: $LEFT"
fi
dc logs --no-log-prefix --since "$STARTED" auth-api | grep -F -e '"@mt":"GDPR deletion finalization failed for user' \
  -e '"@mt":"GDPR deletion finalization could not read user' -e '"@mt":"GDPR deletion finalizer run failed'
```

`left: 0` and no line from `grep`: go on. Otherwise keep tms-api stopped, fix the cause those lines
name, run `STARTED=$(date -u +%FT%TZ); dc stop auth-api && dc start auth-api`, and wait again: the
`grep` reads only the lines since the last start.

Then, on both paths, take the names off the translator profiles of every erased account before
tms-api serves: the translation database went back to the restore point, and the privacy policy
promises that an erased account's data never come back to the site. This is what the translation
system's own erasure does (`Translator.Erase`). The `UPDATE` count is how many names the restore
brought back; the re-sent erasures then find nothing left to do.

```bash
psql_in "$AUTH" -At -c "SELECT \"Id\" FROM authsystem.\"Users\" WHERE \"Email\" LIKE 'anon-%@anonymized.local' AND \"PasswordHash\" IS NULL" > erased-ids.txt
{ echo 'CREATE TEMP TABLE erased (id uuid);'; echo '\copy erased FROM STDIN'; cat erased-ids.txt; echo '\.'
  echo "UPDATE translation.\"Translators\" t SET \"DisplayName\" = 'Usunięte konto', \"Email\" = NULL FROM erased e WHERE t.\"IdentityId\" = e.id AND (t.\"DisplayName\" <> 'Usunięte konto' OR t.\"Email\" IS NOT NULL);"
} | psql_in "$TRANSLATION"
```

Then tms-api:

```bash
TMS_STARTED=$(date -u +%FT%TZ); dc start tms-api
psql_in "$AUTH" -At -c "SELECT count(*) FROM authsystem.\"OutboxMessages\" WHERE \"Type\" = 'AccountErased' AND \"ProcessedOn\" IS NULL"
dc logs --no-log-prefix --since "$TMS_STARTED" tms-api | grep -cF '"@mt":"Erased the translator profile of user'
```

Run the two counts again until they settle. The first reaches 0 within a minute or two. The second
reaches the `UPDATE` count of the outbox reset in step 4, plus every account the finalizer erased at
start (its `GDPR deletion finalized` lines since `$STARTED`: the due list, and any account whose 14
days ended while the APIs were down). Then clean up:

```bash
rm -f due-ids.txt erased-ids.txt auth-before.dump users-before.tsv auth-before.check auth-after.check; unset PGPASSWORD
```

**6. Verify.** Run the [Verifying](#verifying) queries: the bad migration's row must be **gone** from
that context's `__EFMigrationsHistory` (the restore rewinds schema, data and history together). On
the keep-auth path, the auth history still holds every auth migration of the bad release, as step 4
checked. `dc ps` shows every service up. Then [smoke](#post-deploy-smoke-test) the environment.

**7. Roll forward.** Fix the migration in a new commit and let the normal pipeline redeploy; the
migrator gate re-applies from the rewound history. On the keep-auth path, the bad release's auth
migrations stay applied, so the fix must not edit or remove them: EF never runs an applied migration
again, and a `git revert` of the bad release would remove them, so the next auth migration would be
built against a model snapshot that does not know them. Keep those migration files and the snapshot
as they are, and fix forward on top.
When the restore point is older than the last run of [the step of #1822](#marking-the-old-rows-with-nothing-to-translate-1822),
start that step again after this deploy: the restore took the status off the old rows.
Once you are confident, delete the `pre-restore-*` safety branch (the Free plan allows at most 10
branches per project):

```bash
curl -sf -X DELETE -H "Authorization: Bearer $NEON_API_KEY" \
  "https://console.neon.tech/api/v2/projects/<project_id>/branches/<preserved_branch_id>"
```

#### Restore from the auto-snapshot (MIGR-04)

Every deploy with the Neon step configured creates a **pre-migration snapshot branch** in that
environment's Neon project. It runs on the runner after the images are verified and before anything
touches the box, so before the migrator starts:

- **Shape:** `migr04-pre-<short-sha>-<utc-ts>`, branched from the project's default branch head, with
  **no compute endpoint**: it costs no compute, only pinned history and storage.
- **Where it is recorded:** the run summary's "DB restore point (pre-migration)" table, name + id.
- **Why it exists next to PITR:** a branch head never expires. PITR history lasts 7 days on prod
  (Launch) and 6 h on staging (Free); the snapshot stays restorable however late the bad migration is
  noticed.
- **Configuration (per GitHub environment; optional):** the environment secret `NEON_API_KEY`
  (project-scoped) + the variable `NEON_PROJECT_ID`. When either is missing, the deploy logs
  `Neon snapshot skipped (not configured)` and goes on; a Neon API error logs a warning and goes on
  too. **The snapshot is a net, not a gate**: the deploy never fails because of it.

**Retention: at most ONE snapshot branch per project.** Right before it creates the new snapshot, the
deploy deletes every older `migr04-pre-*` branch: every branch pins history (billed on prod, near
the Free plan's storage cap on staging), and by the time deploy N+1 runs, deploy N's migration has proven
itself. So **the snapshot protects the latest deploy only**; an older bad migration falls back to
PITR (inside the history window), the nightly dump, or the risk boundary above.
A re-run of the same commit keeps the branch of its first run and makes no new one: the migration has
already run then, and only that branch is from before it.

**Restore procedure**: the same as the [PITR procedure](#procedure) except step 3. Restore the
default branch **from the snapshot branch's head** instead of from its own history. With
`source_timestamp` left out, the source is restored to its head, which for the snapshot **is** the
pre-migration state. `preserve_under_name` is **required** here because the restored branch has
children:

```bash
curl -sf -X POST -H "Authorization: Bearer $NEON_API_KEY" -H "Content-Type: application/json" \
  "https://console.neon.tech/api/v2/projects/<project_id>/branches/<default_branch_id>/restore" \
  -d '{
    "source_branch_id": "<snapshot branch id from the run summary, br-…>",
    "preserve_under_name": "pre-restore-<yyyymmdd-hhmm>"
  }'
```

- The current (post-migration) head is parked as the `pre-restore-*` branch (the undo), and the
  branch's existing children, the snapshot included, move under it.
- Cleanup order matters: delete the `migr04-pre-*` branch **before** the `pre-restore-*` branch. Neon
  refuses to delete a branch that still has children.

#### Rehearsal (staging drill)

Steps 2–6 on the keep-auth path can be rehearsed on staging at any time, without a deploy: restore
the staging branch to five minutes ago (no data change while staging is idle), check that the
[Verifying](#verifying) output is unchanged, then delete the preserved branch. It is also the only
proof of step 4's `pg_restore` against Neon: #1378 proved it on a local Postgres 18 only. Do **not**
run it while someone is using staging: the APIs are down until step 5, and the restore rewinds
anything written after the restore point.

Proven on 2026-11-16, locally (#1378): Postgres 18.7 (the image `backup.sh` pins), all 9 auth
migrations, a non-superuser `neondb_owner` that owns every object, and the blocks of steps 2, 4
and 5 cut from this page and run as written. *Rewind auth*, 16 accounts: 13 changed after the
restore point (a deletion; two cancellations, one of a deletion asked for after it; three erasures;
a takeover undone by its link; a new request after a cancellation; a password reset; two accounts
that swapped addresses; an address freed by an erasure and then taken by another account; a live
account on the marker domain), one registered after it, two untouched (one of them erased before
the restore point). The dry run changed nothing.
The real run copied the 13 back, kept placeholders for the three erased ones, ended the session and
listed exactly those three as due. A real auth-api on that database erased them at start and left
the cancelled accounts alone, and a real tms-api took four erasures off the translator profiles, the
re-sent old one included. Step 5's SQL took four rewound names off before tms-api started, and
changed nothing on a second run. *Keep auth:* every table and the auth history came back as they were,
including a table the rewound database did not have, and the grants to another role were gone and
had to be granted again. A leftover table, with or without a foreign key into `Users`, made the
restore fail with nothing changed, and it passed once the table was dropped. The rewind block also
worked over such a database. The new SQL of "Neon is gone" step 3 ran too, and its LogQL ran on
Loki 3.7.7 against a line shaped like auth-api's. Not proven here: the
restore against Neon (the rehearsal above), and the `grep` lines against live CLEF output (the
alert rules read the same `"@mt"` field).

## Database backups

ADR-0071 (#688, #1595). Three layers stand between a mistake and lost work: Neon's point-in-time
restore (7 days on the Launch plan), the MIGR-04 snapshot of the latest deploy, and a nightly
encrypted dump of both prod databases, kept 30 days in two places: Cloudflare R2 and a Backblaze B2
bucket under a compliance lock that not even its own account can remove (ADR-0071, amendment of
2026-12-07). Staging has the first two only: it is disposable, and a nightly dump would use up its
free plan's 5 GB of transfer.

`/opt/lotro/backup.sh` (from `scripts/hetzner/backup.sh`; CD copies it to every box, with its image
pins in `/opt/lotro/compose.backup.yaml`, #1739) runs from the `deploy` user's crontab on
**lotro-prod** at 01:00 UTC. A missing pins file, or a pin it cannot trust, stops the night before
any dump, and the alert below fires. First every database, auth first: a table
that is never empty on prod must have rows → `pg_dump` in a `postgres` container pinned by digest
against the direct host → `pg_restore` reads the whole dump → AES-256. Then each encrypted dump goes
to R2 and to B2 under the same name, and each upload is downloaded again and compared byte for byte.
Only when every database landed in both places does it write
`/opt/lotro/backups/metrics/lotro_backup.prom`, which the agent exports and the alert
"LOTRO — the nightly database backup did not land" reads (26 hours). The line
`every database landed in R2 … and B2 …` marks that. Then it releases the database lock and copies
the public repository and wiki to B2 as git bundles, in an `alpine/git` container pinned by digest,
under its own lock, metric (`lotro_repo_backup.prom`) and alert ("the nightly copy of the repository
and the wiki did not land"). Its header comment is the reference; its suite is
`scripts/tests/hetzner-backup.tests.sh`.

**Do not approve a prod deploy between 01:00 and 01:30 UTC.** The dump holds a shared lock on every
table until it ends. A migration that needs an exclusive lock waits for it, and every query on that
table then waits behind the migration, so the site stalls until the dump is done. #1357 gives the
migrator a lock limit, and then this rule goes.

### Neon plan (once, owner)

A nightly dump moves about 0.2 GB out of Neon, about 6 GB a month, and the Free plan stops a
project's database for the rest of the month after 5 GB. So the production projects go to the
Launch plan, and staging stays free. Plans apply to a whole organization, and Neon does not move a
project from a paid organization to a free one, so **the order matters**:

1. Neon console → create a new organization on the Free plan.
2. Move every staging project into it: project → **Settings** → **General** → **Transfer project**.
   The connection string does not change, so nothing goes down. If Neon refuses a second free
   organization, skip steps 1–3 and accept that the staging projects are billed too.
3. The staging environment's MIGR-04 key belonged to the old organization: mint a project-scoped
   key in the new one and set it as the `staging` environment's `NEON_API_KEY` secret
   (`NEON_PROJECT_ID` does not change).
4. The old organization → **Billing** → upgrade to **Launch**.
5. On each production project: **Settings** → **Compute**: autoscaling maximum **0.25 CU**, scale to
   zero on. **Settings** → **Postgres** → **History window**: **7 days** (Launch starts at 1 day).
   Check with the command in [Recover from a bad migration](#recover-from-a-bad-migration-neon-pitr):
   it must print `604800`.
6. **Billing** → **Spending notifications**: $25. It only warns; it stops nothing. At 0.25 CU one
   project's compute costs at most about $19 a month even if something keeps it awake all month;
   a normal month is a few dollars.

### Wiring (once, prod; owner)

Do the Neon plan first: the first dump already counts against the transfer allowance. These are
the R2 steps; the second place has its own, in [B2 wiring](#b2-wiring-once-prod-owner). Since #1595
`backup.sh` refuses to run until both are wired.

1. Cloudflare → **R2** → **Create bucket** `lotro-backups-prod`, jurisdiction **European Union**.
   The bucket holds nothing but dumps.
2. Bucket → **Settings** → **Object lifecycle rules** → add "delete objects **30 days** after upload",
   for **all** objects (no prefix). Read the rule list back: one delete rule, 30 days, no prefix.
   Nothing in the code can see this setting.
   Then **Bucket lock rules** → add a rule for all objects that keeps each one for **29 days**. The
   box's token can then upload but cannot delete a recent dump, so someone who takes over the box
   cannot wipe the backups along with the database. The lifecycle rule still deletes on day 30.
3. R2 → **Manage API tokens** → **Create API token**: **Object Read & Write**, applied to
   `lotro-backups-prod` only. Note the access key id and the secret (shown once).
4. Make the key on your own machine: `openssl rand -base64 32`. Put it in the password manager
   **first**, then on the [paper sheet](#the-paper-sheet). It is the only value in the box `.env`
   that cannot be minted again: without it every dump in both buckets is unreadable.
5. As `deploy` (never as root: a root-owned `.env` locks CD out, #833), add to `/opt/lotro/.env` the
   five keys from `.env.hetzner.example`: `BACKUP_ENCRYPTION_KEY`, `BACKUP_R2_ACCOUNT_ID`,
   `BACKUP_R2_BUCKET=lotro-backups-prod`, `BACKUP_R2_ACCESS_KEY_ID`, `BACKUP_R2_SECRET_ACCESS_KEY`.
6. The first run by hand, then the crontab line. The crontab belongs to the `deploy` user, which the
   guest stack uses too, with a backup line of its own: **append, never replace**, and match on the
   full path.

   ```bash
   ssh deploy@lotro-prod
   bash /opt/lotro/backup.sh            # must print: every database landed in R2 lotro-backups-prod and B2 lotro-backups-prod
   crontab -l 2>/dev/null | grep -F '/opt/lotro/backup.sh' \
     || ( crontab -l 2>/dev/null; echo '0 1 * * * bash /opt/lotro/backup.sh 2>&1 | logger -t lotro-backup' ) | crontab -
   crontab -l
   ```

   01:00 UTC keeps the run clear of the prod box's reboot window (02:30 UTC, ssh closed from 02:25).
7. Check that both boxes run the current monitoring ([The observability stack](#the-observability-stack)):
   the prod box for the agent's `textfile` collector, the staging box for the alert rule. The deploy
   brings it. Then Grafana → **Explore**: `lotro_backup_last_success_timestamp_seconds{box="lotro-prod"}` has a value.
   The rule arms itself on that first value.
8. Run the [restore drill](#restore-drill) once on a real dump.

Day to day: `journalctl -t lotro-backup --since yesterday` on the box, as root, shows the last runs, and
`cat /opt/lotro/backups/metrics/lotro_backup.prom` the last good one with the object sizes. The objects
are compressed and the transfer Neon counts is not, so read the month's transfer from the Neon
project's **Usage** page, not from these sizes.

### B2 wiring (once, prod; owner)

The second place (ADR-0071, amendment of 2026-12-07). Everything here lives in B2's console or in
one-off key commands, and nothing in the code can see it, so each step reads its result back. Do
steps 1–7 **before** the merge of #1595: from the deploy that carries it, `backup.sh` refuses to
run without the B2 keys.

1. **The account, kept apart.** A Backblaze account of its own, created in the **EU Central** region
   (the region is picked at sign-up and cannot change). It signs in with its own password and its
   own second factor (never SMS), never through Google or any other provider's sign-in. Its e-mail
   address and its recovery codes are reachable from none of the accounts the backups protect. Its
   sign-in is used only from a device that is not the main computer, in a private window, and it
   never goes on the paper sheet. Closing this account is the
   one way to delete a locked dump, so this step is what the lock rests on. Accept Backblaze's data
   processing addendum. **No payment card** while the data fits in the free 10 GB: Caps & Alerts
   then shows the free limits as the caps (10 GB stored, 1 GB of download a day, 2,500 Class B and
   2,500 Class C calls a day, alerts to the account's e-mail), and a hostile box can fill at most
   10 GB. A cap on a paid account needs a card, and then a hostile box could run up a bill.
2. **The bucket.** Buckets → **Create a Bucket**: `lotro-backups-prod` (lower case only: the S3 API
   refuses a bucket name with a capital letter, and a bucket cannot be renamed), **Private**,
   **Object Lock: Enable**. Its encryption (SSE-B2) is on and cannot be turned off. Then on the
   bucket: **Object Lock** → default retention **29** days (the console offers compliance mode only),
   and **Lifecycle Settings** → **Use custom lifecycle rules**: file path **empty**, **Days Till Hide
   29**, **Days Till Delete 1**. Lifecycle rules run once a day, so a file goes 30 to 32 days after
   upload. Read the bucket card back: "Object Lock: Default 29 Days", endpoint
   `s3.eu-central-003.backblazeb2.com`.
3. **Two keys, made with `b2_create_key`.** The console's key types do not document their rights,
   and "Read and Write" can delete. The **box key** gets `listFiles`, `readFiles` and `writeFiles` on
   this bucket only; the **paper key** gets `listFiles` and `readFiles` on it. Neither gets
   `deleteFiles`, `writeFileRetentions` or `writeFileLegalHolds`. Console → **Application Keys** →
   **Generate New Master Application Key**: a throwaway, used only in this session (a new master key
   makes every older one invalid). Then on the prod box as `deploy` (`python3` is in the server
   image; nothing below prints a secret except the paper key, which you copy onto paper):

   ```bash
   ssh deploy@lotro-prod
   eval "$(bash /opt/lotro/backup.sh --helpers)"
   read -rs B2_MASTER_ID && read -rs B2_MASTER_KEY        # the throwaway master key's id, then the key
   auth="$(printf 'user = "%s:%s"\n' "$B2_MASTER_ID" "$B2_MASTER_KEY" \
     | curl -fsS -K - https://api.backblazeb2.com/b2api/v4/b2_authorize_account)"
   field() { python3 -c 'import json, sys, functools; print(functools.reduce(lambda d, k: d[k], sys.argv[1].split("."), json.load(sys.stdin)))' "$1"; }
   api="$(field apiInfo.storageApi.apiUrl <<< "$auth")"
   token="$(field authorizationToken <<< "$auth")"
   account="$(field accountId <<< "$auth")"
   b2api() { printf 'header = "Authorization: %s"\n' "$token" \
     | curl -fsS -K - -X POST -H 'Content-Type: application/json' -d "$2" "$api/b2api/v4/$1"; }
   bucket_id="$(b2api b2_list_buckets "{\"accountId\":\"$account\",\"bucketName\":\"lotro-backups-prod\"}" \
     | python3 -c 'import json, sys; print(json.load(sys.stdin)["buckets"][0]["bucketId"])')"
   box="$(b2api b2_create_key "{\"accountId\":\"$account\",\"keyName\":\"lotro-prod-box\",\"bucketIds\":[\"$bucket_id\"],\"capabilities\":[\"listFiles\",\"readFiles\",\"writeFiles\"]}")"
   paper="$(b2api b2_create_key "{\"accountId\":\"$account\",\"keyName\":\"lotro-prod-paper\",\"bucketIds\":[\"$bucket_id\"],\"capabilities\":[\"listFiles\",\"readFiles\"]}")"
   sed -i '/^BACKUP_B2_/d' /opt/lotro/.env               # a second run of this step replaces the lines of the first
   [ -z "$(tail -c1 /opt/lotro/.env)" ] || echo >> /opt/lotro/.env   # end the last line before appending
   printf 'BACKUP_B2_REGION=eu-central-003\nBACKUP_B2_BUCKET=lotro-backups-prod\nBACKUP_B2_ACCESS_KEY_ID=%s\nBACKUP_B2_SECRET_ACCESS_KEY=%s\n' \
     "$(field applicationKeyId <<< "$box")" "$(field applicationKey <<< "$box")" >> /opt/lotro/.env
   grep -c '^BACKUP_B2_[A-Z_]*=.' /opt/lotro/.env          # must print 4: four lines, each with a value
   printf 'paper key id: %s\npaper key:    %s\n' "$(field applicationKeyId <<< "$paper")" "$(field applicationKey <<< "$paper")"
   unset box paper     # copy the paper key onto the sheet first, then empty the terminal and its scrollback:
   clear && printf '\033[3J'                                # the terminal runs on a computer the backups must not trust
   ```

   B2 shows a key's secret only in this answer. When a step fails, `b2api b2_list_keys
   "{\"accountId\":\"$account\"}"` shows what was made: delete a half-made key in the console and run
   the step again.
4. **Prove the box key, in the same shell.** It must upload, download and fail to delete, with
   `backup.sh`'s own curl form. The last block downloads last night's R2 dump with the R2 token, as
   every R2 read-back now does:

   ```bash
   b2s3() { printf 'user = "%s:%s"\n' "$(env_value BACKUP_B2_ACCESS_KEY_ID)" "$(env_value BACKUP_B2_SECRET_ACCESS_KEY)" \
     | curl -fsS -K - --aws-sigv4 'aws:amz:eu-central-003:s3' "$@"; }
   B2=https://s3.eu-central-003.backblazeb2.com/lotro-backups-prod
   cd /opt/lotro/backups && head -c 1024 /dev/urandom > wiring-check.bin
   version="$(b2s3 -H "Content-MD5: $(openssl dgst -md5 -binary wiring-check.bin | openssl base64 -A)" \
     -T wiring-check.bin -D - -o /dev/null "$B2/wiring-check/wiring-check.bin" | tr -d '\r' | sed -n 's/^x-amz-version-id: //Ip')"
   [ -n "$version" ] && echo "version id: $version" || echo 'NO VERSION ID: stop here, the checks below would prove nothing'
   b2s3 -o wiring-check.back "$B2/wiring-check/wiring-check.bin" && cmp wiring-check.bin wiring-check.back \
     && echo 'the box key uploads and downloads'
   b2s3 -o /dev/null -w '%{http_code}\n' -X DELETE "$B2/wiring-check/wiring-check.bin?versionId=$version"
   # must print 401 or 403, never 204
   rm -f wiring-check.bin wiring-check.back
   r2() { printf 'user = "%s:%s"\n' "$(env_value BACKUP_R2_ACCESS_KEY_ID)" "$(env_value BACKUP_R2_SECRET_ACCESS_KEY)" \
     | curl -fsS -K - --aws-sigv4 'aws:amz:auto:s3' "$@"; }
   R2="https://$(env_value BACKUP_R2_ACCOUNT_ID).eu.r2.cloudflarestorage.com/$(env_value BACKUP_R2_BUCKET)"
   last="$(r2 "$R2?list-type=2&prefix=lotro_translation/" | grep -o '<Key>[^<]*</Key>' | sed 's/<[^>]*>//g' | sort | tail -1)"
   r2 -o /dev/null "$R2/$last" && echo "the R2 token downloads $last"
   ```

   When the box key gets 401 or 403 on the PUT or the GET too, B2 wants a bucket-listing right for
   the S3 API: delete both keys in the console and make them again in step 3 with
   `"listAllBucketNames"` added to both capability lists. Then name that right in the secrets table,
   ADR-0071 item 3 and `.env.hetzner.example` too, in a change before the merge.
5. **With the master key, in the same shell: the lock holds even for it.** The dummy's version id is
   its B2 file id:

   ```bash
   b2api b2_get_file_info "{\"fileId\":\"$version\"}" | python3 -c 'import json, sys; print(json.load(sys.stdin)["fileRetention"])'
   # must show mode compliance and a retainUntilTimestamp (in milliseconds) about 29 days ahead
   b2api b2_delete_file_version "{\"fileName\":\"wiring-check/wiring-check.bin\",\"fileId\":\"$version\"}"
   # must fail (curl: (22) … 401 or 403)
   b2api b2_list_keys "{\"accountId\":\"$account\"}" | python3 -c 'import json, sys; [print(k["keyName"], sorted(k["capabilities"]), k.get("bucketIds", k.get("bucketId"))) for k in json.load(sys.stdin)["keys"]]'
   # The lock refuses the delete above whatever the key may do, so the rights are read here. Must
   # print lotro-prod-box with exactly listFiles, readFiles, writeFiles and lotro-prod-paper with
   # listFiles, readFiles, each on this bucket only (plus listAllBucketNames on both when step 4's
   # fallback was needed), and no other key.
   unset B2_MASTER_ID B2_MASTER_KEY auth token
   ```

6. **Throw the master key away.** Console → Application Keys → **Generate New Master Application
   Key** again, and keep nothing of it: that makes the one typed on the box invalid. Then, still in
   the console (the B2 sign-in's own device): the key list holds exactly `lotro-prod-box` and
   `lotro-prod-paper`; delete any other key. The bucket card still reads "Default 29 Days" and the
   lifecycle rule is still hide 29 / delete 1. Back on the box as `deploy` (a new shell is fine:
   the block sets up what it needs), prove that both keys survived the new master key, and that the
   paper restore's listing reads B2's answer:

   ```bash
   eval "$(bash /opt/lotro/backup.sh --helpers)"
   B2=https://s3.eu-central-003.backblazeb2.com/lotro-backups-prod
   b2s3() { printf 'user = "%s:%s"\n' "$(env_value BACKUP_B2_ACCESS_KEY_ID)" "$(env_value BACKUP_B2_SECRET_ACCESS_KEY)" \
     | curl -fsS -K - --aws-sigv4 'aws:amz:eu-central-003:s3' "$@"; }
   cd /opt/lotro/backups && head -c 1024 /dev/urandom > wiring-check.bin
   for upload in 1 2; do                                  # two versions of one name, for the paging below
     b2s3 -H "Content-MD5: $(openssl dgst -md5 -binary wiring-check.bin | openssl base64 -A)" -T wiring-check.bin \
       -o /dev/null "$B2/wiring-check/wiring-check-2.bin"
   done
   b2s3 -o wiring-check.back "$B2/wiring-check/wiring-check-2.bin" && cmp wiring-check.bin wiring-check.back \
     && echo 'the box key still uploads and downloads'
   rm -f wiring-check.bin wiring-check.back
   read -rs PAPER_ID && read -rs PAPER_KEY                  # typed from the paper
   b2() { printf 'user = "%s:%s"\n' "$PAPER_ID" "$PAPER_KEY" | curl -fsS -K - --aws-sigv4 'aws:amz:eu-central-003:s3' "$@"; }
   versions() {    # versions <prefix> [page size]: upload time, version id and name of every version, oldest first; no hide markers
     local query="versions&prefix=$1${2:+&max-keys=$2}" key version before='' stopped=''
     : > list.xml
     while :; do
       b2 "$B2?$query" > page.xml || { echo 'THE LISTING FAILED: read the note on 403 at the top of the paper restore' >&2; return 1; }
       cat page.xml >> list.xml
       grep -q '<IsTruncated>true</IsTruncated>' page.xml || break
       key="$(sed -n 's|.*<NextKeyMarker>\([^<]*\)</NextKeyMarker>.*|\1|p' page.xml)"
       version="$(sed -n 's|.*<NextVersionIdMarker>\([^<]*\)</NextVersionIdMarker>.*|\1|p' page.xml)"
       # Our names hold only these characters. Any other one in a marker is someone else's file, and
       # sending it back could skip a real one.
       if [[ ! "$key$version" =~ ^[A-Za-z0-9._~/-]+$ ]]; then
         stopped="THE LIST STOPPED at a name that is not ours ($key): list again with a longer prefix, step by step along the dump's name"
         break
       fi
       if [ "$key $version" = "$before" ]; then stopped='THE LIST STOPPED: B2 sent the same page twice; read page.xml by hand'; break; fi
       before="$key $version"
       query="versions&prefix=$1${2:+&max-keys=$2}&key-marker=$key&version-id-marker=$version"
     done
     tr -d '\n' < list.xml | sed 's/<Version>/\n&/g; s/<\/Version>/&\n/g' | grep '^<Version>' \
       | awk -F'[<>]' '{ t = v = k = ""; for (i = 2; i < NF; i++) { if ($i == "LastModified") t = $(i + 1); if ($i == "VersionId") v = $(i + 1); if ($i == "Key") k = $(i + 1) } print t, v, k }' | sort
     [ -z "$stopped" ] || { echo "$stopped" >&2; return 1; }
   }
   versions wiring-check/ 1    # one entry a page, so it pages, also within one name: must print three lines
   rm -f list.xml page.xml && unset PAPER_ID PAPER_KEY
   ```

   The dummies stay until the lifecycle rule removes them, about 30 days later.
7. **The [paper sheet](#the-paper-sheet).** Print it again with the B2 lines and the paper key, and
   retype the encryption key from it once to prove the copy (the [restore drill](#restore-drill)
   does that with the password-manager copy).
8. **After the merge**, in this order:
   - Check that the deploy to staging brought the new rule
     ([The observability stack](#the-observability-stack)).
   - Pick a day you can send the users' e-mail (the PR of #1595 holds its text) before 01:00 UTC:
     the first dump goes to B2 that night.
   - CD copies `backup.sh` to the box before the rollout, also when the rollout then fails, and the
     rollback does not take it back. So before you approve the prod deploy, keep the old script on
     the box: `cp -pn /opt/lotro/backup.sh /opt/lotro/backup.sh.before-b2` (`-n`: a second try never
     overwrites the old script with the new one).
   - When the deploy ends red or is rolled back, put the old script back before 01:00 UTC with
     `cp -p /opt/lotro/backup.sh.before-b2 /opt/lotro/backup.sh.new && mv -f /opt/lotro/backup.sh.new
     /opt/lotro/backup.sh` (a copy, so it is still there for the next try, and a rename, as CD does,
     so a run that is going on keeps reading its own file). The old script ignores the B2 keys and keeps the nightly R2 dump. Do not take
     the B2 lines out instead: the new script then refuses to run, R2 included.
   - When the deploy is green, send the e-mail, then `rm /opt/lotro/backup.sh.before-b2`.
   - The next morning, as root: `journalctl -t lotro-backup --since yesterday` shows "every database landed
     in R2 … and B2 …" and "the repository and the wiki landed in B2 …", and Grafana → **Explore**
     shows `lotro_repo_backup_last_success_timestamp_seconds{box="lotro-prod"}`. That rule arms
     itself on its first value.
   - On GitHub, the repository's **Settings** → **General** → **Features** → **Wikis**: "Restrict
     editing to collaborators only" stays ticked. Without it anyone could grow the wiki bundle that
     B2 locks for 29 days, and nothing in the code can see that setting.
9. **Later.** Run the [paper restore](#restore-with-nothing-but-the-paper-sheet) once, from a clean
   computer. About 33 days after the first B2 upload, check once in the console (Browse Files) that
   nothing older than 32 days is left. From then on, the [two-weekly check](#the-two-weekly-check-owner).

A hung repository copy holds only its own lock (`/opt/lotro/backups/.repo.lock`), never the
database one: `docker stop` its container (`docker ps | grep alpine/git`), or, when there is none
yet because the image pull hangs, kill the `docker run` that `pgrep -af alpine/git` shows. The run
then fails, frees the lock and the alert pages until the next good night.

### The paper sheet

One printed sheet, kept where nothing that reaches the main computer can reach it. It holds the
encryption key, the B2 endpoint `https://s3.eu-central-003.backblazeb2.com` with the bucket
`lotro-backups-prod` and the region `eu-central-003`, the paper key (id and key, read-only), and
the commands of [Restore with nothing but the paper sheet](#restore-with-nothing-but-the-paper-sheet).
It never holds the B2 sign-in. Whoever holds the sheet can read every dump, so treat it as the key
itself. Print it again after every change of the key or the paper key, and keep the old sheet
for 32 days after a change of the key: the dumps made before it still need the old one.

### The two-weekly check (owner)

The box writes its own success metric, so whoever holds the box can stop or replace the uploads and
keep the alert quiet (ADR-0071, amendment of 2026-12-07). Every two weeks, from the device the B2
sign-in lives on and in a private window: **Browse Files** → `lotro-backups-prod` →
`lotro_auth/` and `lotro_translation/`. The newest file of each is from the last night (its name
carries the UTC time) and about its usual size (the sizes before it). `repo/` and `wiki/` have a file
from the last night too. With this check, the owner learns that uploads stopped or were hidden at
least about two weeks (29 − 14 − 1 days) before the last good copy is gone. It does not catch a
forged dump of the usual size.

When the check fails:

1. With the paper key, fetch the newest good version of each database now
   ([Restore with nothing but the paper sheet](#restore-with-nothing-but-the-paper-sheet), steps 1–3),
   and keep the encrypted files until the cause is found or a restore is done.
2. If the box may be in someone else's hands, delete `lotro-prod-box` in the console: nothing can
   then add files or use up the day's free download. If the main computer may be too, delete
   `lotro-prod-paper` as well. Make a new one on a clean computer, as for the paper restore, never on
   the box or the main computer: a throwaway master key, then the `b2_authorize_account`,
   `b2_list_buckets` and paper-key `b2_create_key` lines of
   [B2 wiring](#b2-wiring-once-prod-owner) step 3, then a new master key. Print a new sheet.
3. Then find the cause: `journalctl -t lotro-backup` on the box (as root), the alert history, the box itself.

### Shell helpers (paste first)

Every procedure below runs on the prod box as `deploy` and starts with these lines. The `eval` line
takes `env_value` and `PG_IMAGE` from `backup.sh` itself: the same reader of `.env` values, so a key
read here is the key the dumps were encrypted with, and the same digest-pinned image, which
`backup.sh` reads from `compose.backup.yaml` next to it. `psql_in` hands
the password to the container as `PGPASSWORD`, never in argv, where `ps` on the box would show it.
`DOCKER_CONFIG` keeps a registry login stored for `deploy` out of the image pulls, as in `deploy.sh`.
Every connection string below is the keyword form without a password.

```bash
umask 077    # a decrypted dump holds personal data: readable by deploy only
export DOCKER_CONFIG=/nonexistent
mkdir -p /opt/lotro/backups/restore && cd /opt/lotro/backups/restore
eval "$(bash /opt/lotro/backup.sh --helpers)"; echo "$PG_IMAGE"
psql_in() { docker run --rm -i --network host -e PGPASSWORD "$PG_IMAGE" psql -v ON_ERROR_STOP=1 -X "$@"; }
dc() { (cd /opt/lotro && docker compose -f compose.hetzner.yaml --env-file .env "$@"); }
```

### Fetch and decrypt a dump

After the [shell helpers](#shell-helpers-paste-first), in the folder they made (on disk: `/tmp` is
RAM there). Nothing below prints a secret: every value goes from `.env` into a variable or a pipe.
B2 holds the same objects under the same names; when R2 or the box is gone, use
[Restore with nothing but the paper sheet](#restore-with-nothing-but-the-paper-sheet).

```bash
s3() { printf 'user = "%s:%s"\n' "$(env_value BACKUP_R2_ACCESS_KEY_ID)" "$(env_value BACKUP_R2_SECRET_ACCESS_KEY)" \
         | curl -fsS -K - --aws-sigv4 'aws:amz:auto:s3' "$@"; }
R2="https://$(env_value BACKUP_R2_ACCOUNT_ID).eu.r2.cloudflarestorage.com/$(env_value BACKUP_R2_BUCKET)"

# Upload time and name of every object of one database, oldest first. Whoever held the box could
# upload a validly encrypted fake under a new name, so pick by the upload time, never by the name alone.
s3 "$R2?list-type=2&prefix=lotro_translation/" > list.xml
grep -q '<IsTruncated>true</IsTruncated>' list.xml && echo 'MORE THAN 1000 OBJECTS: list a longer prefix, such as lotro_translation/lotro_translation-202612' >&2
tr -d '\n' < list.xml | sed 's/<Contents>/\n&/g; s/<\/Contents>/&\n/g' | grep '^<Contents>' \
  | awk -F'[<>]' '{ t = k = ""; for (i = 2; i < NF; i++) { if ($i == "LastModified") t = $(i + 1); if ($i == "Key") k = $(i + 1) } print t, k }' | sort

# Take the newest one from BEFORE the damage whose upload time is the night its name gives (a name
# lotro_translation-20261207T010312Z belongs to an upload on 2026-12-07 around 01:0x UTC):
s3 -o translation.dump.enc "$R2/<name as listed>"
BACKUP_ENCRYPTION_KEY="$(env_value BACKUP_ENCRYPTION_KEY)" openssl enc -d -aes-256-cbc -md sha256 \
  -pbkdf2 -iter 600000 -pass env:BACKUP_ENCRYPTION_KEY -in translation.dump.enc -out translation.dump
```

### Restore into a scratch database

On the prod box, after the [shell helpers](#shell-helpers-paste-first), so the data stays with the
providers the privacy policy names; never on a laptop.

```bash
# The data files go into a named volume, so the clean-up below can remove them by name. The limit
# and the OOM score make the kernel stop this restore, not the product, when the box runs short.
docker run -d --name restore-scratch -p 127.0.0.1:5433:5432 -e POSTGRES_PASSWORD=scratch \
  --memory 1g --oom-score-adj 500 -v restore-scratch-data:/var/lib/postgresql \
  -v /opt/lotro/backups/restore:/restore:ro "$PG_IMAGE"
# pg_isready does not wait, so loop. Over TCP, not the socket: the image's first-start server
# listens on the socket only, then restarts.
until docker exec restore-scratch pg_isready -q -h 127.0.0.1 -U postgres; do sleep 1; done
docker exec restore-scratch createdb -U postgres scratch
docker exec restore-scratch pg_restore -U postgres --no-owner --no-privileges --exit-on-error \
  -d scratch /restore/translation.dump
SCRATCH='host=127.0.0.1 port=5433 dbname=scratch user=postgres password=scratch'
```

`--no-owner --no-privileges` belong here, on `pg_restore`: `pg_dump` ignores them for an archive.
The scratch database holds the names and e-mail addresses of translators, so neither it nor its
data files outlive the job. `docker rm -f` alone keeps the volume, and with it a plain copy of the
database on the box. When you are done:

```bash
docker rm -f restore-scratch && docker volume rm restore-scratch-data && rm -rf /opt/lotro/backups/restore
docker volume ls -q -f name=restore-scratch-data    # must print nothing
```

### Restore drill

Proven on 2026-11-12, locally: Postgres 18 with the schema of every EF migration, an S3 stand-in
(versitygw) instead of R2, the real `backup.sh`, and the copy-back block as it was then. Eight
rows. After the backup: two honest edits (one of a row that stays undamaged, one of a draft), an
import that changed one row's English and one that added a row, and one account that put rubbish
into five rows (two of them as approvals, one over a row waiting for review and one over the added
row) and approved the edited draft. The dry run changed nothing. The real run restored four rows
(the approved-over one back to NeedsReview with its old English; the approved draft back to the
draft of the night before, where the block now keeps the newer text), skipped the one whose English had
changed, listed the added row as `NOT IN THE COPY`, and left the undamaged row's edit alone. The auth
dump restored with all 9 migrations. On 2026-11-13 the shell helpers, the scratch restore, the
copy-back and the clean-up as they stand now ran again as written, locally against the migrated
schema, on eight rows. The account's own rubbish went back to the copy. A row whose import changed
only its arguments was listed `SKIP: source changed` and kept, and the row an import added was
listed `NOT IN THE COPY`. A row the account approved after an import changed its English was listed
`SKIP: source changed, still approved by the account` and kept. Three rows the account only approved kept their author's text
(`undo approval, keep text`): a new translation and a rework went back to Draft, and an unchanged
NeedsReview row went back to NeedsReview with its old English. (Since #1384 that block only prints
the list; the rows go back through the editor.) The dry run changed nothing, the
scratch container ran with its memory limit, and the clean-up left no container and no volume. On 2026-11-29 the step-4 block as it stands now ran
locally against a schema with proposals, on five damaged rows: it printed today's and the copy's
status, told apart a draft, an empty row, a changed English, an added row and an approval, listed
the account's waiting proposals on rows with a text in the game (also on a row whose live text the
account wrote) and an honest text that a save replaced, and changed nothing.

On the real bucket, after the wiring and then every few months: [fetch and decrypt](#fetch-and-decrypt-a-dump)
last night's dumps, [restore them into a scratch database](#restore-into-a-scratch-database) (the
auth dump into a second scratch database), compare
`SELECT count(*) FROM translation."Translations"` with prod. Before you clean up, prove that the key
in the **password manager** works too, since it is the copy you would need after losing the box. In
the same folder:

```bash
read -rs PM_KEY    # paste the key from the password manager
BACKUP_ENCRYPTION_KEY="$PM_KEY" openssl enc -d -aes-256-cbc -md sha256 -pbkdf2 -iter 600000 \
  -pass env:BACKUP_ENCRYPTION_KEY -in translation.dump.enc | cmp - translation.dump \
  && echo 'the password-manager key decrypts the dump'
unset PM_KEY
```

Then [clean up](#restore-into-a-scratch-database): no plain copy stays behind.

The paper sheet needs its own drill: [Restore with nothing but the paper sheet](#restore-with-nothing-but-the-paper-sheet),
after the B2 wiring and then every few months.

### Restore with nothing but the paper sheet

For the day everything else is gone: the box, the R2 account, GitHub, the password manager. It runs
on a **clean computer**, one that has none of the maintainer's accounts signed in, with bash, GNU
`sed`, curl 8.5 or newer, OpenSSL 1.1.1 or newer, git, and Docker for `pg_restore` from the
`postgres:18-alpine` image as below (with a PostgreSQL 18 client package, call `pg_restore` itself
instead of `docker run … postgres:18-alpine pg_restore`). Older curl signs the listing below wrongly, and B2 answers
403; on such a system, define `b2` with `docker run --rm -i --user "$(id -u):$(id -g)" -v "$PWD":/w
-w /w curlimages/curl` in the place of `curl`. A 403 on every call with a key typed right can also
mean that the day's free download (1 GB) or calls (2,500) are used up, for example by a box key
still in someone else's hands: delete `lotro-prod-box` in the console and go on the next day. The
dump is decrypted into a pipe, so no plain copy is written to disk. One night's dumps are about
40 MB and the repository bundle about 50 MB.

```bash
umask 077 && mkdir restore && cd restore
read -rs PAPER_ID && read -rs PAPER_KEY                  # from the paper: the paper key's id, then the key
B2=https://s3.eu-central-003.backblazeb2.com/lotro-backups-prod
b2() { printf 'user = "%s:%s"\n' "$PAPER_ID" "$PAPER_KEY" | curl -fsS -K - --aws-sigv4 'aws:amz:eu-central-003:s3' "$@"; }
versions() {    # versions <prefix> [page size]: upload time, version id and name of every version, oldest first; no hide markers
  local query="versions&prefix=$1${2:+&max-keys=$2}" key version before='' stopped=''
  : > list.xml
  while :; do
    b2 "$B2?$query" > page.xml || { echo 'THE LISTING FAILED: read the note on 403 at the top of the paper restore' >&2; return 1; }
    cat page.xml >> list.xml
    grep -q '<IsTruncated>true</IsTruncated>' page.xml || break
    key="$(sed -n 's|.*<NextKeyMarker>\([^<]*\)</NextKeyMarker>.*|\1|p' page.xml)"
    version="$(sed -n 's|.*<NextVersionIdMarker>\([^<]*\)</NextVersionIdMarker>.*|\1|p' page.xml)"
    # Our names hold only these characters. Any other one in a marker is someone else's file, and
    # sending it back could skip a real one.
    if [[ ! "$key$version" =~ ^[A-Za-z0-9._~/-]+$ ]]; then
      stopped="THE LIST STOPPED at a name that is not ours ($key): list again with a longer prefix, step by step along the dump's name"
      break
    fi
    if [ "$key $version" = "$before" ]; then stopped='THE LIST STOPPED: B2 sent the same page twice; read page.xml by hand'; break; fi
    before="$key $version"
    query="versions&prefix=$1${2:+&max-keys=$2}&key-marker=$key&version-id-marker=$version"
  done
  tr -d '\n' < list.xml | sed 's/<Version>/\n&/g; s/<\/Version>/&\n/g' | grep '^<Version>' \
    | awk -F'[<>]' '{ t = v = k = ""; for (i = 2; i < NF; i++) { if ($i == "LastModified") t = $(i + 1); if ($i == "VersionId") v = $(i + 1); if ($i == "Key") k = $(i + 1) } print t, v, k }' | sort
  [ -z "$stopped" ] || { echo "$stopped" >&2; return 1; }
}

# 1. Every version of one database's dumps:
versions lotro_translation/
```

2. **Pick a version by its upload time, never "the newest".** Whoever held the box could upload
   files of their own: a new version under an old name, an old dump uploaded again, or a hidden
   file. Take the version whose upload time is the **same night as the UTC time in its name** (a
   name `lotro_translation-20261207T010312Z` belongs to an upload on 2026-12-07 around 01:0x), and
   the newest such version from **before** the damage or the takeover. When one name has several
   versions, take its oldest. Do the same for `lotro_auth/`. When `versions` stops at a name that is
   not ours, someone added files under odd names: list again with a longer prefix, step by step along
   the dump's own name (`lotro_translation/lotro_translation-20261206`, then `…-20261206T`, and so
   on). Each step leaves out more of the odd names, and never the dump's own versions.
3. Fetch it by its version id, decrypt it into a pipe and let `pg_restore` read all of it:

   ```bash
   b2 -o translation.dump.enc "$B2/<name>?versionId=<version id>"   # <name> as versions prints it, folder included
   read -rs KEY                                           # from the paper: the encryption key
   BACKUP_ENCRYPTION_KEY="$KEY" openssl enc -d -aes-256-cbc -md sha256 -pbkdf2 -iter 600000 \
     -pass env:BACKUP_ENCRYPTION_KEY -in translation.dump.enc \
     | docker run --rm -i --network none postgres:18-alpine pg_restore --file=/dev/null \
     && echo 'the dump decrypts and is a complete archive'
   ```

   For a real restore, first bring up a new box ([Disaster recovery](#disaster-recovery)), then
   follow [Neon is gone](#neon-is-gone-whole-database-restore) there: the versions picked here take
   the place of its "newest dump of both databases".
4. The repository and the wiki, by the same version rule (`versions repo/`, `versions wiki/`).
   `bundle verify` needs a repository, so it runs inside the clone, and `fsck` is the real proof:

   ```bash
   b2 -o repo.bundle "$B2/<name>?versionId=<version id>"
   git clone --mirror repo.bundle check.git && git -C check.git fsck --full \
     && git -C check.git bundle verify ../repo.bundle
   git clone check.git LotroKoniecDev                     # a working copy, with the full history of main
   ```

   The copy holds branches and tags. GitHub deletes the branch of a merged pull request, so the
   separate commits of such a pull request are not in it, only its squash commit on `main`.

5. Clean up: `unset PAPER_ID PAPER_KEY KEY && cd .. && rm -rf restore`. The encrypted files and the
   bundles hold nothing plain, but a drill keeps nothing.

### Rows vandalised on Tuesday, now it is Friday

**Since #1384 (spec 0014), nothing here writes `Translations` with raw SQL.** Such a write leaves
the row's text out of step with its proposals, and since #1497 nothing catches it: the row keeps
taking saves and approves, its text and its proposals can disagree with no sign of it, and on a
draft row with an approved proposal the next save publishes the written text without an approval.
So step 4 only prints a list, and you put each listed row back in the editor. When the right text is in
the row's history as an approved version, one click puts it back („Przywróć tę wersję”, #50). Otherwise save
the right text and approve it. Every proposal stays in the history, so nothing the account wrote over is
lost.

What an account can break: a **translator** cannot approve, so it cannot put text into the game
file. Its damage is rubbish in waiting proposals: since #1384 a save on an approved row waits for
approval and leaves the live text in the file. An **admin** account can approve, so its damage can
reach the file. A **reviewer** account, and an admin's too, can also change and remove glossary terms at once,
with no approval. That puts nothing into the game file, but the editor then asks every translator for the
wrong word (step 5). A whole-database
restore is never the answer: it would also undo every honest change since, account deletions
included (wiki: Import do TMS). Put back only the damaged rows.

What this procedure covers: rows the account wrote, rows it approved, other people's drafts
included (one by one or in bulk), and its proposals that still wait. A row the account wrote gets the
copy's text back. A row it only approved keeps its author's text until you decide in the editor. It
does not cover an admin account's imports or game-version changes; those need their
own look. On the dump path the copy holds the state of the night before, so when the account wrote
over another person's honest edit made between that night and the damage, the copy does not hold
that edit. Since #1384 it stays as a replaced proposal, and step 4's third list shows it, also when
the account later approved its own text. A Neon branch
taken one minute before the damage keeps such edits, so prefer it while the history window reaches.
`UpdatedAt` also moves when an import changes a row, so check step 2's answer against the import
times.

1. **Stop the damage.** Lock the account and end its sessions. `LockoutEnd` alone does nothing on
   a row whose `LockoutEnabled` is false, and a new security stamp ends the auth cookie and every
   refresh token (#848); the deletes are a second layer, as in
   [Admin account — first sign-in and rotation](#admin-account--first-sign-in-and-rotation). Then wait out
   the five-minute access-token lifetime (ADR-0049) before you put anything back.

   ```sql
   UPDATE authsystem."Users"
   SET "LockoutEnabled" = true, "LockoutEnd" = 'infinity', "SecurityStamp" = gen_random_uuid()::text,
       "ConcurrencyStamp" = gen_random_uuid()::text
   WHERE "Id" = '<the user id>';
   DELETE FROM authsystem."OpenIddictTokens" WHERE "Subject" = '<the user id>';
   DELETE FROM authsystem."OpenIddictAuthorizations" WHERE "Subject" = '<the user id>';
   ```

   The new concurrency stamp makes a save that read the account before this UPDATE fail, so it cannot
   write the old row back over the freeze. A password reset does not lift this freeze (#1661).

2. **Find the account's translator profile and the start of the damage:**

   ```sql
   SELECT "Id" FROM translation."Translators" WHERE "IdentityId" = '<the user id>';
   SELECT min("UpdatedAt") FROM translation."Translations"
   WHERE ("SubmittedById" = '<profile id>' OR ("ApprovedById" = '<profile id>' AND "Status" = 'Approved'))
     AND "UpdatedAt" > '<a time you trust>';
   -- The account's own acts, with their exact times (a save on a row with a live text keeps the row's author):
   SELECT min("CreatedAt") FROM translation."TranslationProposals"
   WHERE "AuthorId" = '<profile id>' AND "CreatedAt" > '<a time you trust>'
     -- A restore and an approval again name the author of the old text, but somebody else made them.
     AND "Origin" NOT IN ('Backfill', 'OlderVersionPutBack', 'ApprovedAgain');
   SELECT min("DecidedAt") FROM translation."TranslationProposals"
   WHERE "DecidedById" = '<profile id>' AND "Outcome" = 'Approved' AND "DecidedAt" > '<a time you trust>';
   ```

   Take the earliest of the three as `SINCE`.

3. **Get the state before the damage into a scratch database.**
   - Inside the 7-day history window: Neon console → prod project → **Branches** → **Create branch**,
     from **a point in time** one minute before the damage, with a compute. `SCRATCH` is
     `host=<the branch's direct host> dbname=lotro_translation user=neondb_owner sslmode=require`
     (the branch has prod's password). Delete the branch when you are done.
   - Older: [fetch the last dump from before the damage](#fetch-and-decrypt-a-dump) and
     [restore it into a scratch database](#restore-into-a-scratch-database).
4. **List the rows.** After the [shell helpers](#shell-helpers-paste-first). `PROD` names the prod
   translation database's direct host (Neon console → **Connect**, not pooled), and `PGPASSWORD`
   holds `neondb_owner`'s password from the same page. The block changes nothing: it ends with
   `ROLLBACK`. It lists every row the account wrote or approved since `SINCE`, with today's text and
   status, the copy's text and status, and what to do. An approval does not change `SubmittedById`, so the filter names
   `ApprovedById` too: an admin account that approved other people's drafts is covered. When every row
   says `NOT IN THE COPY` and the copy step printed `COPY 0`, the export from the scratch database
   failed: check `SCRATCH`.

   ```bash
   read -rs PGPASSWORD && export PGPASSWORD    # paste it: not echoed, not in the shell history
   PROD='host=<direct host> dbname=lotro_translation user=neondb_owner sslmode=require'
   ACCOUNT='<profile id>'; SINCE='<start of the damage, UTC>'

   psql_in "$PROD" -At -c "\copy (SELECT \"Id\" FROM translation.\"Translations\" WHERE (\"SubmittedById\" = '$ACCOUNT' OR (\"ApprovedById\" = '$ACCOUNT' AND \"Status\" = 'Approved')) AND \"UpdatedAt\" >= '$SINCE') TO STDOUT" > damaged-ids.tsv

   { echo 'CREATE TEMP TABLE damaged (id uuid);'; echo '\copy damaged FROM STDIN'; cat damaged-ids.tsv; echo '\.'
     echo '\copy (SELECT t."Id", t."SourceText", t."ArgsOrder", t."ArgsId", t."TranslatedText", t."Status" FROM translation."Translations" t JOIN damaged d ON d.id = t."Id") TO STDOUT'
   } | psql_in "$SCRATCH" -q -At > before.tsv

   { echo 'BEGIN;'
     echo 'CREATE TEMP TABLE damaged (id uuid PRIMARY KEY);'
     echo '\copy damaged FROM STDIN'; cat damaged-ids.tsv; echo '\.'
     echo 'CREATE TEMP TABLE copy_rows ("Id" uuid PRIMARY KEY, "SourceText" text, "ArgsOrder" text, "ArgsId" text, "TranslatedText" text, "Status" varchar(100));'
     echo '\copy copy_rows FROM STDIN'; cat before.tsv; echo '\.'
     echo "SELECT t.\"FileId\", t.\"GossipId\", t.\"TranslatedText\" AS now, t.\"Status\" AS status_now,
             r.\"TranslatedText\" AS in_the_copy, r.\"Status\" AS status_in_the_copy,
             CASE WHEN r.\"Id\" IS NULL THEN 'NOT IN THE COPY'
                  WHEN t.\"SourceText\" = r.\"SourceText\" AND t.\"ArgsOrder\" IS NOT DISTINCT FROM r.\"ArgsOrder\"
                       AND t.\"ArgsId\" IS NOT DISTINCT FROM r.\"ArgsId\"
                  THEN CASE WHEN t.\"SubmittedById\" = '$ACCOUNT' THEN 'restore' ELSE 'approved by the account' END
                  WHEN t.\"SubmittedById\" = '$ACCOUNT' THEN 'source changed'
                  ELSE 'source changed, approved by the account' END AS action
           FROM damaged d JOIN translation.\"Translations\" t ON t.\"Id\" = d.id
           LEFT JOIN copy_rows r ON r.\"Id\" = t.\"Id\" ORDER BY 1, 2;"
     echo "SELECT t.\"FileId\", t.\"GossipId\", t.\"TranslatedText\" AS in_the_game, p.\"Text\" AS waiting_text
           FROM translation.\"TranslationProposals\" p JOIN translation.\"Translations\" t ON t.\"WaitingProposalId\" = p.\"Id\"
           WHERE p.\"AuthorId\" = '$ACCOUNT' AND p.\"CreatedAt\" >= '$SINCE'
             AND t.\"LiveProposalId\" IS NOT NULL ORDER BY 1, 2;"
     echo "SELECT t.\"FileId\", t.\"GossipId\", o.\"Text\" AS replaced_text, o.\"CreatedAt\" AS written_at
           FROM translation.\"TranslationProposals\" o JOIN translation.\"Translations\" t ON t.\"Id\" = o.\"TranslationId\"
           JOIN translation.\"TranslationProposals\" a ON a.\"TranslationId\" = o.\"TranslationId\" AND a.\"CreatedAt\" = o.\"DecidedAt\"
           WHERE o.\"Outcome\" = 'Replaced' AND o.\"AuthorId\" <> '$ACCOUNT' AND o.\"DecidedAt\" >= '$SINCE'
             AND a.\"AuthorId\" = '$ACCOUNT' ORDER BY 1, 2, 4;"
     echo 'ROLLBACK;'
   } | psql_in "$PROD"
   ```

   Put every row back in the editor. A save on an approved row only adds a waiting proposal and
   leaves the text in the game file until you approve the new one, and nothing takes a text out of the
   game. So a bad text in the game is always fixed by a right one:
   - **The right text is in the panel „Historia tłumaczenia” with „Przywróć tę wersję”:** press it. The text
     is in the game again, and a waiting text of the account stays waiting (the second list).
   - **It is not there, or the restore is refused** (its number of `<--DO_NOT_TOUCH!-->` differs from
     today's English): save the right text, then approve it. The history starts with the text each row had
     on 2026-11-29 (#1384), so a text that was replaced before that day is only in the copy.

   What each action in the list means:
   - `restore`: the account wrote today's text. What to do depends on the copy:
     - `status_in_the_copy` is `Approved`: put `in_the_copy` back from the history, or save it and approve
       it.
     - `Draft` or `NeedsReview`: save `in_the_copy`. Approve it only when `status_now` is `Approved`,
       because then the account's text is in the game; otherwise the old text was never approved and
       stays a draft.
     - `in_the_copy` is empty (the row had no Polish): there is nothing to put back. When
       `status_now` is not `Approved`, the account's text is a draft outside the game: leave it, or write
       a real translation over it, never approve it, and leave it out of a bulk approve (a reject comes
       with #1345). When it is `Approved`, write a real translation, save it and approve it.
   - `approved by the account`: the text is its author's, and the account approved it. Read it; if it
     is wrong, put the version before it back from the history, or save the right text and approve it.
   - `source changed` and `source changed, approved by the account`: an import changed the English or
     its arguments after the copy was made, so the copy's Polish may no longer fit. Write Polish for
     the new English, save it and approve it.
   - `NOT IN THE COPY`: an import added the row after the copy was made, so there is no earlier text.
     Fix it in the editor.
   - The second list holds the account's proposals that still wait on rows that have a text in the
     game (`in_the_game`); the first list shows only that text, so such a row can also stand there as
     `restore` with equal texts. The waiting text is not in the game. Save the right text over each
     one, or leave them out of a bulk approve (a reject comes with #1345).
   - The third list holds other people's texts that a save of the account replaced after `SINCE`,
     whatever happened to the account's text later (a save gives the replaced proposal and the new one
     the same time). When such a text was right, save it again: it was an honest change that still
     waited for approval. Nobody approved it, so the history shows it as „Zastąpiona” with no button: copy it
     from there.

   The account's own honest edits after `SINCE` are in the list too; read before you replace them.
   The editor's save removes trailing line breaks itself (#1476), so a text from an older copy needs no
   cleaning.
5. **The glossary.** List what the account changed there, on the prod translation database:

   ```sql
   SELECT "ChangedAt", "Kind", "BeforeEnglishTerm", "BeforePolishTerm", "AfterEnglishTerm", "AfterPolishTerm"
   FROM translation."GlossaryChanges"
   WHERE "AuthorId" = '<profile id>' AND "ChangedAt" > '<a time you trust>' ORDER BY "ChangedAt";
   ```

   Put each term back by hand on the page „Glosariusz”: change it to the text before, add a removed one again,
   remove an added one. „Historia glosariusza” shows every text before and after, the notes and the other forms
   too. No scratch database is needed.
6. **The translation file** rebuilds by itself a few seconds after each approve in the editor.
7. **Clean up:** `unset PGPASSWORD`, `rm -f damaged-ids.tsv before.tsv`, then delete the branch or
   [remove the scratch container and its volume](#restore-into-a-scratch-database). Unlock the
   account only once its owner has a new password.

### Neon is gone (whole-database restore)

The one case for a whole-database restore from a dump: the Neon project itself is lost. A bad
migration rewinds the Neon branch instead ([Recover from a bad migration](#recover-from-a-bad-migration-neon-pitr)),
and that procedure puts auth back as it was just before the restore.

1. Create a new project in the Launch organization (same region, Postgres 18) with the databases
   `lotro_translation` and `lotro_auth`, and set the history window to 7 days.
2. Stop both APIs first, so that neither serves nor takes a message before step 5. It also empties their memory:
   a running `tms-api` would go on with the hash of the old players' file (#1941):

   ```bash
   cd /opt/lotro && export DOCKER_CONFIG=/nonexistent
   docker compose -f compose.hetzner.yaml --env-file .env stop auth-api tms-api
   ```

   [Fetch and decrypt](#fetch-and-decrypt-a-dump) the newest dump of **both** databases (the same
   night, before the damage, each picked by its upload time as that section says), then restore each
   into the new project, auth first. With the new project's password in
   `PGPASSWORD` (`read -rs PGPASSWORD && export PGPASSWORD`):

   ```bash
   docker run --rm --network host -e PGPASSWORD -v "$PWD":/restore:ro "$PG_IMAGE" \
     pg_restore --no-owner --no-privileges --exit-on-error \
     -d 'host=<new direct host> dbname=lotro_auth user=neondb_owner sslmode=require' /restore/auth.dump
   ```

   and the same for `lotro_translation` with `translation.dump`.

   Then, as `deploy`, put the new host and password into both `ConnectionStrings__*` lines of
   `/opt/lotro/.env` and run the migrator, before the SQL of steps 3 and 4: when a migration was
   deployed after the dump, the restored schema is older than the running code, and the migrator
   brings it up to date (with nothing pending it does nothing). The migrator starts no app, so the
   finalizer stays off until step 5; do not deploy before then.

   ```bash
   cd /opt/lotro && export DOCKER_CONFIG=/nonexistent
   docker compose -f compose.hetzner.yaml --env-file .env run --rm --no-deps migrator
   ```
3. **Do every erasure again, and undo every later cancellation.** Do it before step 5: the finalizer
   runs as soon as auth-api starts on the new database. The dump is older than the loss. An account whose deletion was asked
   for before the dump comes back still waiting, and the finalizer erases it again on its next run.
   What happened after the dump is gone with the old database. Three sources name it, in this
   order:

   - **Brevo's mail log:** Transactional → Email → Logs, filtered by subject and by time, with a CSV export.
     Brevo's help (read on 2026-11-16) says the logs are kept **indefinitely by default**. It names
     no limit per plan, so we take it to hold on the Free plan this account is on too; the help does
     not say so for Free in words (unconfirmed). Only a retention rule (1 to 24 months) shortens it:
     check **Settings → Transactional emails → Retention rules**, and check that the log really
     reaches back to the dump time. The plan shows under the account name (bottom left) → **My plan**. Sources:
     [Manage your transactional logs](https://help.brevo.com/hc/en-us/articles/360021533839),
     [Configure a custom retention period](https://help.brevo.com/hc/en-us/articles/4415743225746),
     [Upgrade to a higher plan](https://help.brevo.com/hc/en-us/articles/209296725).
   - **Loki,** when Brevo's log does not reach back to the dump time: Grafana on the staging box →
     **Explore** → Loki. It keeps 14 days, best effort: its rate limits can drop lines, and nothing
     ships while the staging box is down, so a missing line does not prove that nothing happened.
     auth-api logs each request with the account's id (`UserId`) and the time (`At`):

     ```logql
     {project="lotrokoniecdev", box="lotro-prod", container=~".*auth-api.*"} |= `"@mt":"GDPR deletion scheduled for user` | json UserId="UserId", At="[\"@t\"]"
     ```

     The same with `GDPR deletion cancelled for user` and `E-mail change reverted for user`. In the
     SQL below, match such an account by `"Id" = '<UserId>'` instead of its address.
   - **An e-mail by hand,** when neither source reaches back to the dump time. Before step 5, send
     one e-mail, every address in BCC, to every account in the restored database that is not
     erased:

     ```sql
     SELECT "Email" FROM authsystem."Users" WHERE NOT ("Email" LIKE 'anon-%@anonymized.local' AND "PasswordHash" IS NULL);
     ```

     The subject, then the text, with the dump time in Polish time:

     ```text
     Przywróciliśmy serwis z kopii zapasowej — lotro-translator.pl

     Serwis lotro-translator.pl przywróciliśmy z kopii zapasowej z <data i godzina dumpa> czasu polskiego. Jeśli po tym czasie zleciłeś(-aś) usunięcie konta, zleć je ponownie: Moje konto → Usuń konto.
     ```

     The gap this leaves is listed under "Still not covered" in the
     [risk boundary](#risk-boundary--what-can-be-undone-and-how-far-back-migr-01-revised-by-688).

   A deletion asked for after the dump: Brevo's deletion mails (the ones with the link that cancels
   the deletion) or Loki's `deletion scheduled` lines name the account and the time of the request.
   Schedule each one again the way the request does, then the finalizer erases it once 14 days from
   the original request are over (on its next run, when they already are):

   ```sql
   UPDATE authsystem."Users"
   SET "DeletionScheduledAt" = '<time of the original request, UTC>', "LockoutEnabled" = true, "LockoutEnd" = 'infinity'
   WHERE "NormalizedEmail" = upper('<address from the mail>');
   ```

   The erasure then reaches the translation system as usual
   ([The account events parking lot](#the-account-events-parking-lot-tmsaccount-eraseddlq)).
   `UPDATE 0` means one of two things. The account was created after the dump: nothing of it came
   back, so there is nothing to erase. Or its address changed after the dump: Brevo's log has a mail
   to the earlier address from the same days (the e-mail change mails); use that address. The old
   cancel link in that person's mailbox no longer works, because the restored row holds an older
   security stamp. If they still want to cancel, clear what the link clears: set
   `"DeletionScheduledAt"`, `"LockoutEnd"` and `"PasswordHash"` to `NULL` and `"AccessFailedCount"`
   to `0`. Then tell them to set a new password with "forgot password": whoever asked for the
   deletion may know the old one.

   The other way round: a deletion asked for before the dump and cancelled after it comes back
   still waiting, and the finalizer would erase an account its owner chose to keep. Brevo's log of
   the mails that confirm a cancelled deletion (subject "Anulowano usunięcie konta"), sent since
   the dump time, or Loki's `deletion cancelled` lines name those accounts.
   When one account has both a request and a cancellation since the dump, the later one decides.
   For each cancellation, clear what the cancel clears, even when the restored row has no deletion
   waiting: a deletion asked for and cancelled after the dump still cleared the password, and
   whoever asked for it may know the old one.

   ```sql
   UPDATE authsystem."Users"
   SET "DeletionScheduledAt" = NULL, "LockoutEnd" = NULL, "PasswordHash" = NULL, "AccessFailedCount" = 0,
       "SecurityStamp" = gen_random_uuid()::text
   WHERE "NormalizedEmail" = upper('<address from the mail>');
   ```

   A cancel clears the password and sends its owner to set a new one. A password set after the
   dump is lost with the rest of that day, so tell them to set it again with "forgot password".

   An e-mail change undone by its link cancels a deletion too, and sends the same mail (in Loki: an
   `E-mail change reverted` line for an account that had a deletion waiting). The undo also moved
   the address back, so the restored row may still hold the other address, and the cancel above
   gives `UPDATE 0`. Then redo the undo itself, matched by the address it went back to (or by
   `"Id"`). The last condition lets it use only an undo that still worked when the link was clicked:

   ```sql
   UPDATE authsystem."Users"
   SET "Email" = "EmailChangeRevertTo", "NormalizedEmail" = "NormalizedEmailChangeRevertTo", "EmailConfirmed" = true,
       "PasswordHash" = NULL, "SecurityStamp" = gen_random_uuid()::text, "EmailChangeRevertStamp" = gen_random_uuid(),
       "EmailChangeRevertTo" = NULL, "NormalizedEmailChangeRevertTo" = NULL, "EmailChangeRevertArmedAt" = NULL,
       "DeletionScheduledAt" = NULL, "LockoutEnd" = NULL, "AccessFailedCount" = 0
   WHERE "NormalizedEmailChangeRevertTo" = upper('<address from the mail>') AND "EmailChangeRevertTo" IS NOT NULL
     AND "EmailChangeRevertArmedAt" > timestamptz '<time of the undo, UTC>' - interval '14 days';
   ```

   Never drop that condition when you match by `"Id"`. An ended undo stays on the row until the next
   change replaces it (#1789), so the row can name an address its owner left long ago. When the row
   matches and only this condition fails, the link belonged to a change made after the dump, and the
   restored row is normally already on the address the undo went back to. Then run the cancel statement
   above for that row, by `"Id"`: it clears what the undo cleared.
4. **Sign everyone out, and send every erasure again.** The auth dump brings back sign-in sessions
   and refresh tokens that were ended after the dump. Delete every row of
   `authsystem."SignInSessions"` and `authsystem."OpenIddictTokens"`; everyone signs in again. The
   translation dump may also hold the name of a translator whose erasure the translation system took
   after that dump, and auth never sends an erasure twice on its own. Erasing a profile twice is
   harmless:

   ```sql
   UPDATE authsystem."OutboxMessages" SET "ProcessedOn" = NULL WHERE "Type" = 'AccountErased';
   ```

   Then, in the shell helpers' folder (`cd /opt/lotro/backups/restore`), save the due list as
   [PITR step 4](#procedure) does after its `COMMIT` run (`due-ids.txt`), with `AUTH` naming the new
   project's `lotro_auth` and `TRANSLATION` its `lotro_translation`.
5. Start auth-api on the new database (`--force-recreate`: step 2 changed `.env`, and a plain
   `start` would keep the old connection strings), wait for the finalizer as
   [PITR step 5](#procedure) does (on a failure, set `STARTED` again and run the same `up`), then
   start tms-api and run the [smoke test](#post-deploy-smoke-test):

   ```bash
   cd /opt/lotro && export DOCKER_CONFIG=/nonexistent
   STARTED=$(date -u +%FT%TZ)
   docker compose -f compose.hetzner.yaml --env-file .env up -d --no-deps --force-recreate auth-api
   ```

   Back in the shell helpers' folder, wait for the due list and take the names off the translator
   profiles, as [PITR step 5](#procedure) does. Only then:

   ```bash
   docker compose -f compose.hetzner.yaml --env-file .env up -d --no-deps --force-recreate tms-api
   ```
6. Point the `production` environment's `NEON_PROJECT_ID` variable and `NEON_API_KEY` secret at the
   new project (MIGR-04).
7. When the dump is older than the last run of
   [the step of #1822](#marking-the-old-rows-with-nothing-to-translate-1822), start that step again: its
   rows lost their status.

Everything written after that dump is lost: at most one day of work.

## Message broker (RabbitMQ)

Each box runs a **single-node RabbitMQ container** in the stack (`rabbitmq` in
`compose.hetzner.yaml`: pinned image, pinned `hostname`, named `rabbitmq-data` volume; ADRs
0035–0037). **auth-api** publishes committed outbox rows: e-mail work to the `lotro.emails`
exchange, which its own e-mail consumer reads from `emails.send`, and the `AccountErased` event to the
`lotro.accounts` exchange (ADR-0065). **tms-api** reads that event from its own queue
`tms.account-erased` and takes the person's name and address off the translator profile. Both use the
one broker user `rabbitmq`; #1086 tracks a least-privilege user for tms-api.

Each app **declares what it needs when it opens a channel** (exchanges, quorum queues, bindings, the
dead-letter wiring), so a fresh broker needs no manual setup. auth-api declares `lotro.accounts`;
tms-api only checks that it exists, so the tms-api consumer keeps retrying until auth-api has started
once. The one thing no app declares, the 7-day expiry of parked e-mail messages, is a broker policy
that `deploy.sh` sets on every deploy (ADR-0036 §6).

The broker is a **soft dependency** on purpose:

- **auth-api boots and serves with the broker down**: there is no `depends_on` edge. The publisher
  connects lazily, the consumer retries with growing backoff, and committed outbox rows wait
  (ADR-0035's safety sweep is the ceiling). An outage delays confirmation e-mails; it never blocks
  login or token issuance.
- It shows up as the **`rabbitmq` check on auth's deep `/health`** and as the **`account-events` check
  on tms-api's**, which says whether its consumer is attached to `tms.account-erased` (neither is on
  `/health/ready`, for the same reason as SMTP). The daily health ping reads both. Between two pings the
  alert `lotro-broker-consumer-detached` tells you, about 12 minutes after a consumer lost its queue
  ([The observability stack](#the-observability-stack) → "The broker and account deletion rules").

### Management UI — over an ssh tunnel only

The UI is published on the **box loopback** only, never on the internet:

```bash
ssh -L 15672:localhost:15672 deploy@<box-ip>
# then http://localhost:15672 — user `rabbitmq`, password = RABBITMQ_PASSWORD from the box .env
```

### The dead-letter parking lot (`emails.send.dlq`)

The alert `lotro-parked-message` mails within a few minutes when a message lands here (#1087).

Messages land there in two ways only (ADR-0036): **poison** (unreadable payload or unusable message
id, rejected on first sight) and **exhausted** (`x-delivery-limit` = 5 redeliveries spent, e.g. an
SMTP outage the backoff could not outlast). Nothing consumes the queue; it waits for a human. A parked
message usually means a user never got a confirmation e-mail, so diagnose from the payload's
`IdentityUserId` plus the matching outbox row's error.

**Replay = ack-and-republish, NEVER reject-requeue** (ADR-0036 §5). The parking lot is a quorum queue
with the *default* delivery limit (20) and no DLX of its own, so a reject-requeue loop **silently
drops** the parked message. In the management UI:

1. **Inspect** without consuming: `emails.send.dlq` → *Get messages* with ack mode *Nack message
   requeue true* (a nack is an "explicit return" and does not count a delivery; a reject does).
2. **Replay**: *Publish message* on the **`lotro.emails`** exchange with the message's preserved
   routing key (e.g. `email.confirmation`), its original **`message_id` and `type` properties** and
   body. The consumer picks its processor by `type` (ADR-0038), so a replay without it is parked
   again at once. The inbox deduplicates on the message id (ADR-0037), so replaying an id that was
   already processed is a safe no-op. A replayed `EmailChangeRequested` sends the warning but no link
   when the account changed after the request (a new password, for example) or the message has no
   `SecurityStampDigest` because an older version wrote it. That is correct: the user asks for the change
   again (#1799). It sends nothing at all when the account has already moved to another address. Then the
   request is settled, and nobody has to do anything.
3. Only after the replay has visibly worked (e-mail sent / inbox row present): remove the parked
   copy with *Get messages*, ack mode *Automatic ack*.

**A parked message expires 7 days after it parks** (ADR-0036 §6, #1085), so replay it within that
week or it is gone for good. The limit exists because an e-mail change message holds the person's old
and new address, and an account erasure cannot reach a queue. It is the RabbitMQ **operator** policy
`emails-send-dlq-ttl` (pattern `^emails\.send\.dlq$`, `message-ttl` 604800000 ms; in the management UI
under *Admin → Policies → Operator policies*). `deploy.sh` sets it on every deploy, on both boxes, so
nobody sets it by hand. Check that it is on:

```bash
docker compose -f compose.hetzner.yaml exec -T --user rabbitmq rabbitmq rabbitmqctl list_queues name operator_policy messages
# emails.send.dlq  emails-send-dlq-ttl  0   <- the operator_policy column must name it
```

Run `rabbitmqctl` as the `rabbitmq` user, as above. On a broker whose volume is new, a root CLI can
write the Erlang cookie before the server does, and the server then stops at boot.

- **A broker you start by hand has no policy.** `deploy.sh` is the only thing that sets it, so a
  broker whose volume is new (a rebuilt box, a `down -v`, a deleted `rabbitmq-data`) gets it only when
  `deploy.sh` runs. Bring such a broker up with `deploy.sh`, never with a plain `docker compose up -d`
  ([bring-up](#reprovisioning-a-box), [disaster recovery](#disaster-recovery)), and check it with the
  command above before anything can park.
- **The deploy warned that the policy did not land.** The broker did not answer in time. A broker that
  had the policy keeps it, so this matters only for a new broker. Deploy again once the broker is
  healthy, then check `emails.send.dlq`: a message that parked while the policy was missing never
  expires.
- **A message with no expiry blocks the others.** A quorum queue gives a message its expiry when the
  message parks, and it drops expired messages only from its head. So a message that parked before
  the policy existed stays for good, and so does every message behind it. Replay or remove such a
  message by hand.
- **A user policy cannot switch it off.** An operator policy applies next to whatever user policy
  matches the queue, and the lower `message-ttl` wins, so a policy added in the management UI can
  shorten the limit but never lengthen or remove it. Change or remove the operator policy only through
  `deploy.sh` and ADR-0036.

### The account events parking lot (`tms.account-erased.dlq`)

The alert `lotro-parked-message` mails within a few minutes when a message lands here (#1087).

Only a message tms-api can never handle lands here: an unknown type, an unreadable payload or a
command the handler refuses (parked on first sight), or one that failed five times in a row for a
reason other than the database, which means a bug. A database error never parks a message, whatever
its cause (an outage, a rotated password, a lost grant): the consumer returns it with a nack, which
does not count against the delivery limit, and tries again at most every 15 minutes until the
database answers (ADR-0065). A parked message means a person's name may still be on a translator
profile, so look at it the same day.

Replay works as for `emails.send.dlq`, on the **`lotro.accounts`** exchange with the routing key
`account.erased` and the `type` property `AccountErased`. Erasing a profile twice is harmless, so a
replay never needs a duplicate check. This parking lot has **no time limit, on purpose**: a parked
message is erasure work that must wait for a person. Never give it a policy (user or operator) with
a `message-ttl`, and never widen the e-mail expiry pattern to reach it (ADR-0036 §6).

Changing the arguments of `tms.account-erased` follows the same rules as `emails.send` (see
[Traps](#traps)), with tms-api in auth-api's place. A message lost there is worse than a lost e-mail:
the AuthSystem never sends an erasure again once it was sent, so the person's name stays on the
profile for good. The one exception is a database restore: its procedure sends every erasure again
([Recover from a bad migration](#recover-from-a-bad-migration-neon-pitr) step 4,
[Neon is gone](#neon-is-gone-whole-database-restore) step 4).

### New broker versions and their feature flags

RabbitMQ keeps the new features of an update switched off, each behind a *feature flag*. It asks for
every stable flag to be on before the next minor or major version: without that, the new broker may
refuse to start (RabbitMQ docs, "Feature Flags"). `deploy.sh` turns them on in every deploy, so
nobody does it by hand (#1742, ADR-0076). It does it twice: **before the roll**, because the roll may
bring a new version, and **after the roll**, for the flags of the version it brought.

Each time the deploy log says "The broker's stable feature flags are on.", or warns that the broker
did not confirm it. A warning never fails the deploy, and the next deploy tries again. When no broker
is running before the roll, the log says so and the first call is skipped. To check a box:

```bash
docker compose -f compose.hetzner.yaml exec -T --user rabbitmq rabbitmq rabbitmqctl list_feature_flags name state stability
# every line with `stable` must say `enabled`
```

**Merge a RabbitMQ minor, or our own pull request for a major, only when both boxes are ready for it:**

- Both boxes run the last minor before it.
- The last deploy log of each box says that the flags are on, in the step *Turning on the broker's
  stable feature flags after the roll*. The line in the step before the roll is about the old version.
  The same log ends with the list of containers, which shows the broker's version.
- When the pull request skips a minor, keep `on-hold` and move to the skipped minor first, in a pull
  request of our own. No deploy would ever turn on the flags of a version that no box ran.

**A rollback past a minor leaves the box with no broker.** The new version changes the data on the
volume at its first start, and the older broker does not start on that data, with the flags on or off
(tested: from 4.4.2 back to 4.3.4 and 4.3.8). CD's automatic rollback does exactly this when the smoke
of such a deploy is red. The apps are fine and the rollback looks green: the container says `healthy`,
because its check only pings the runtime, and the smoke does not look at the broker. What shows it:

- the rollback's own log: a warning for the policy and one for the feature flags;
- the crash-loop alert mail, from both boxes: the broker stops about five minutes after each start,
  and Docker starts it again (worked out from the alert's rule, not tested);
- the `rabbitmq` check of auth's deep `/health`, which answers 503. The daily health ping reads only
  prod.

E-mail waits in the outbox until the broker is back. **Fix it forward, through CD:** deploy a release
with the newer broker again. It starts on its own data, with the queued messages still there (tested).
A hand run of `deploy.sh` with the newer tag is not enough: the broker's version is in
`compose.hetzner.yaml` on the box, and the rollback put the old file back.

**A rollback past a patch** is not supported by RabbitMQ either once the patch turned on a flag of its
own, and patches do bring them. When we tried it, 4.3.0 started on data from 4.3.4 and 4.3.8 and still
routed messages.

The dev and parity stacks never run `deploy.sh`, so nothing turns the flags on there. When a local
broker does not start after an update, delete its volume.

### Rolling back past ADR-0065

A release from before ADR-0065 cannot route `AccountErased`. Its relay marks such a row failed
("No routing key is mapped…", an Error line), moves on to the other rows and keeps the row for later.
Nothing is lost: the row goes out once a release that routes it runs again. Two things to know: the
first run of the deletion finalizer after ADR-0065 writes one such row for every account erased before
it, and a run of 100 or more failing rows at the head of the outbox holds newer e-mail back on the old
release. So roll forward rather than back once those rows exist, or roll back only long enough to fix
forward. Each such try also fires the alert `lotro-account-event-stuck` (#1087), and a release that old
sends no broker metrics, so `lotro-broker-consumer-detached` fires too.

### Rolling back past #860

The same holds for `RegistrationAttemptedOnExistingAccount`, the notice to the owner of an address
someone tried to register with. A release from before #860 cannot route it: its relay marks the row
failed with an Error line and keeps it, and its consumer sends a message already on the queue to the
dead-letter queue as an unknown type. Nothing else breaks. The notices go out late, or from the
dead-letter queue by hand, once a release that routes them runs again. Each try of such a row fires the
alert `lotro-account-event-stuck` (#1087). A release that old sends no broker metrics, so
`lotro-broker-consumer-detached` fires too, and a parked message sends no mail while it runs.

### Traps

- **`RABBITMQ_PASSWORD` is required.** Compose interpolation fails without it
  (`${RABBITMQ_PASSWORD:?…}`) in `deploy.sh`'s first step, which stops the deploy while the old release
  keeps serving.
- **`RABBITMQ_DEFAULT_PASS` applies on first boot only** (empty data volume). Rotate it in lockstep
  with `rabbitmqctl change_password`, then restart **both** apps (commands: the
  [secrets table](#secret-material--source-of-truth-and-how-to-rotate)).
- **Queue arguments cannot change.** Declaring `emails.send` again with different `x-*` arguments
  fails the channel with `PRECONDITION_FAILED` (ADR-0036). Changing them on a live box means draining
  and deleting the queue: treat it as a small migration, not a config tweak.
  - Delete it only while the release with the new arguments is running, or while auth-api is
    stopped. The running auth-api declares the queue again with **its own** arguments and attaches,
    usually within a minute and with no restart (#1088), so a delete under the old release brings the
    old arguments straight back.
  - The release with the new arguments cannot read the old queue, so check in the management UI that
    it holds no messages right before the delete: anything still in it is lost.
  - A message that is waiting out an outage at that moment (SMTP for e-mail, the database for an
    erasure) holds the attach back until its pause ends, about 15 minutes at most.
- **Never remove the `hostname:` pin** on the service. RabbitMQ keys its on-disk state by node name
  (`rabbit@<hostname>`); a recreation without the pin boots a fresh node beside the old data and
  orphans the volume's quorum queues, parked dead letters included.

## Post-deploy smoke test

One command that gives a green/red signal that a deployed environment came up correctly, without
manual clicking. Run it as the final [bring-up](#bringing-the-stack-up) step and after every later
deploy (CD runs it for you). `scripts/smoke.sh` (with a `scripts/smoke.ps1` twin) takes the three
base URLs + the OpenIddict API client secret and runs the seven legs that actually break on a deploy:

| # | Check | Pass condition |
|---|---|---|
| 1 | **Health** | `GET {auth}/health/ready` = 200, `GET {tms}/health/ready` = 200, `GET {frontend}/` = 2xx/3xx |
| 2 | **Frontend assets + CSP** | `GET {frontend}/` references a fingerprinted `_framework/blazor.web.<hash>.js` that serves 200, and the page has no inline `<script>` its own `script-src` would block (#414, #670) |
| 3 | **OIDC token** | `POST {auth}/connect/token` (client_credentials) = 200 + an `access_token` |
| 4 | **Token accepted by tms** | anonymous `GET {tms}/api/v1/game-versions` = **401**; the same call **with** the bearer token is **200 or 403** (401 = token rejected) |
| 5 | **File distribution** | `GET {tms}/api/v1/translation-files/{lang}` = 200 + `ETag`, then a re-GET with `If-None-Match` = 304. These are two of the 5 download calls an address may make in a minute (#697), so a third run inside one minute fails this check on a 429. It proves the translation database only right after a start of the API, such as a deploy: later the API answers from its memory and its disk (#1941). For production at any other time, run the daily health ping: `gh workflow run health-ping.yml` |
| 6 | **Auth pages: headers + CSP** | `GET {auth}/Account/Login` (a form) and `/Account/ConfirmEmail` (no form) each send `X-Frame-Options: DENY` with `frame-ancestors 'none'`, `nosniff` and a `Referrer-Policy` of `no-referrer`, `same-origin`, `strict-origin` or `strict-origin-when-cross-origin`; `style-src` admits `'self'`, no inline `<style>` (the styles live in `/account.css`), no inline `<script>`, no `'unsafe-inline'`; `GET {auth}/account.css` and `/error-page.css` = 200 `text/css` (#693, #833) |
| 7 | **Discovery links** | `GET {tms}/` and `GET {auth}/` with the HATEOAS `Accept` header (`application/vnd.dev-lotrokoniecdev.hateoas.json`) = 200 with at least one link, and every `href` has the scheme, host and port of the configured URL (#898) |

It prints a `✓`/`✗`/`⚠` per check and **exits 1 on any failure** (a usage or config problem exits 2).
Two behaviours are worth knowing before you read a result:

- **Leg 4 passes on 403.** The only non-interactive OIDC grant in a deployed environment is
  **client credentials**. Such a token carries **no user role**, and every TMS endpoint is role-gated,
  so a *validated* token gets **403 Forbidden** (200 also passes). The check proves the token was
  **accepted** (it got past authentication), and the anonymous 401 proves the endpoint is protected.
  **A 401 with a valid token is the real red flag**: tms rejected it, almost always because of an
  issuer / audience / JWKS mismatch (see [Consistency rules that bite](#consistency-rules-that-bite),
  rules 1–2) or a **stale `SMOKE_CLIENT_SECRET`**.
- **Leg 5 warns (does not fail) on 404.** A freshly deployed environment with nothing imported yet has
  no translation file, so the endpoint returns 404: it is up, there is just nothing to distribute yet.

### Running it

```bash
# A real environment (publicly trusted Let's Encrypt cert — no --insecure needed):
SMOKE_CLIENT_SECRET="$OPENIDDICT_API_CLIENT_SECRET" scripts/smoke.sh \
  --auth-url     https://auth.lotro-translator.pl \
  --tms-url      https://tms.lotro-translator.pl \
  --frontend-url https://lotro-translator.pl
# PowerShell twin: $env:SMOKE_CLIENT_SECRET='…'; scripts/smoke.ps1 -AuthUrl … -TmsUrl … -FrontendUrl …

# The local prod-parity stack (compose.prod.yaml): certs are the local CA, so add --insecure:
scripts/smoke.sh --insecure \
  --auth-url https://auth.lotro.test --tms-url https://tms.lotro.test --frontend-url https://app.lotro.test \
  --client-secret "$(grep '^OpenIddict__ApiClientSecret=' .env.prod | cut -d= -f2-)"

# The local dev stack (host Kestrels + untrusted dev cert):
scripts/smoke.sh --insecure \
  --auth-url https://localhost:5003 --tms-url https://localhost:5002 --frontend-url https://localhost:7017 \
  --client-secret dev-api-secret-min-32-characters-long
```

Each flag has a `SMOKE_*` environment fallback (`--auth-url`/`SMOKE_AUTH_URL`, `--tms-url`/`SMOKE_TMS_URL`,
`--frontend-url`/`SMOKE_FRONTEND_URL`, `--client-secret`/`SMOKE_CLIENT_SECRET`,
`--client-id`/`SMOKE_CLIENT_ID` (default `lotrokoniecdev-api`), `--scope`/`SMOKE_SCOPE` (default
`service`), `--lang`/`SMOKE_LANG` (default `pl`), `--timeout`/`SMOKE_TIMEOUT` (default 15),
`--insecure`/`SMOKE_INSECURE=1`, `--require-csp`/`SMOKE_REQUIRE_CSP=1`). `bash scripts/smoke.sh --help`
prints the full reference.

`--require-csp` makes a frontend or auth page with **no** `Content-Security-Policy` header a failure
instead of a warning. Pass it against any deployed environment; CD and the `Smoke test` workflow
both do. Leave it off only for a local Development stack, which skips the security-headers middleware
on purpose and would otherwise always report red.

The flag also means an image from before the CSP legs cannot pass: an auth image older than #693
fails leg 6, a frontend image older than #670 fails leg 2. So a deliberate CD deploy of such an old
`image_tag` goes red, and the rollback step puts the newer tag back. Pick a rollback target from #693
on.

**In CI:** `deploy.yml` runs it against the environment's public origins after `up -d`; a red smoke
triggers the automatic rollback. The [`Smoke test`](../../.github/workflows/smoke.yml) workflow runs
the same check **on demand** against one environment, with that environment's own URLs and
`SMOKE_CLIENT_SECRET`, the values CD uses:

```bash
gh workflow run smoke.yml -f environment=staging       # or production
```

It creates **no deployment record** (`deployment: false`), so `image-scan.yml` and the N-1 promotion
gate still see the last real deploy. Do not start it while a deploy runs on that box: `up -d`
recreates the containers, and a red result in those seconds says nothing about the release.

A `production` run waits at the same reviewer gate as a promotion: approving it (*Review
deployments*) runs only the smoke and deploys nothing. A run started from any branch but `main` is
refused before it starts, on both environments, because each one allows only `main` (#1336). So a
change to `smoke.yml` is proven after the merge, or with a temporary rule on `staging`
([One-time setup per environment](#one-time-setup-per-environment) → "Proving a change to a job that
names an environment"). To drop a waiting run, choose *Reject* in the same dialog. A run nobody approves or rejects stays `waiting`;
*Cancel* does not work on a gated run (see
[Continuous deployment](#continuous-deployment-cd-over-ssh)), so end it with
`gh api -X POST repos/koniecdev/LotroKoniecDev/actions/runs/<run-id>/force-cancel`.

> **`GET / -> 200` never proves the frontend works.** A `[StreamRendering]` page returns 200 with its
> spinner frame before it fetches anything. Leg 2's **fingerprint** check is the signature of a
> healthy image: `@Assets[]` renders `_framework/blazor.web.<hash>.js` only when `MapStaticAssets`
> resolved its manifest. Leg 2 also catches an inline `<script>` the page's own CSP blocks, which
> shows up nowhere but the browser console (#670). Leg 6 does the same for the auth pages, which take
> their styles from `/account.css` and must serve no inline `<style>` or `<script>` (#693, #833).
>
> **A green API health check does not prove its links work either.** The APIs build each link from
> the address the request came in on, which Caddy passes on in the forwarded headers. A change to
> Caddy, to the forwarded-headers setup or to a domain variable can turn those links into `http://`,
> an internal host name or another port. The website and the CLI refuse to follow a link off the
> configured origin and follow no redirect (#611, #830), so every page that follows a link would
> break while the health checks stay green. Leg 7 reads both discovery roots and catches that (#898).
> ADR-0041 allows one link off the origin: after a service split, the root links to the root of the
> service that left. The change that adds such a link must also allow it in leg 7, or every deploy
> fails there and rolls back.

## Observability & monitoring

**What exists:**

- **Structured logs**: every app logs JSON to stdout (Serilog). Read them on the box:
  `docker compose -f compose.hetzner.yaml logs -f <service>`.
- **Health endpoints**: deep `/health` (DB, plus SMTP and the broker on auth, plus the account event
  consumer on tms-api; only with the health check key, else 404 — ADR-0058), `/health/live`,
  `/health/ready`. The probes run no DB check (ADR-0025), so container probes cannot keep the
  scale-to-zero Neon compute awake: **Neon still suspends**. The deep answer names each check and its
  status only; the reason a check failed is in the app's log at Error level.
- **The daily health ping**: [`.github/workflows/health-ping.yml`](../../.github/workflows/health-ping.yml)
  probes the prod origins once a day (06:40 UTC) on the **deep** `/health`, so it is the one check
  that proves the database is reachable. It runs on GitHub, so it is also the off-box backstop for
  this stack's own failure: a dead staging box means no dashboards, no alert evaluation and no alert
  delivery, alerts about prod included. Keep both. It sends the key from the `PROD_HEALTH_CHECK_KEY`
  repository secret; a red run with **HTTP 404** means that secret and the prod box's
  `HEALTH_CHECK_KEY` differ, not that the site is down. A failed run e-mails the last committer of
  that file. Trigger it on demand: `gh workflow run health-ping.yml`.
- **The daily image scan**: [`.github/workflows/image-scan.yml`](../../.github/workflows/image-scan.yml)
  scans every image the servers run, once a day (05:10 UTC), with the same Trivy gate as `cd.yml`. A
  vulnerability published after an image was built shows up here, not at the next build. A failed
  run e-mails the user who last changed its cron line, once per run, so a red leg left standing hides
  the next one. Trigger it on demand: `gh workflow run image-scan.yml`. It has two halves:
  - **Our four images** (#1326), found from each environment's newest successful deployment record.
    After a deploy or rollback by hand on the box it scans the recorded image, not the running one.
    A red leg usually means the base image pins need to move (#1324). Dependabot's `docker` entry
    proposes the newest .NET 10.0 builds every morning (#1763), so look for its pull request first.
    When the newest base image still
    has no fix and Ubuntu does, add the package to the `apt-get install` line of the image's final or
    `base` stage, and take it out again when the base image has the fix (#1699). If the package is
    already on that line, change the line: the build cache keeps the old package until the line or the
    base digest changes. When only prod is red, the fix may already be on staging and need a
    production deploy.
  - **The ten third-party images** (ADR-0076): Caddy and RabbitMQ from `compose.hetzner.yaml` at
    each environment's deployed commit, the backup's `postgres` and `alpine/git` from
    `compose.backup.yaml` at prod's (only prod's crontab runs it; `scripts/hetzner/backup.sh` at a
    commit from before that file), and the observability stack from
    `compose.observability.yaml` on `main`. The job summary of
    *List the third-party images* names every leg. A leg named `<environment>: …` could not read
    that environment's files, and its first step says why.

  **Dependabot pull requests for the server images** (#1739, ADR-0076 amendment of 2026-12-15).
  Dependabot checks every day at 06:00 UTC and opens one pull request per new build or version of
  Caddy, RabbitMQ, the backup's `postgres` and `alpine/git`, and one for the observability group.
  Each carries `on-hold`. The same pull request runs the image scan on the refs it adds: its legs
  are named `Scan third-party / <ref> (proposed)`. A RabbitMQ one also runs the integration suites
  and the browser E2E suite on the new broker. A Caddy one runs the integration suites too, and
  `UnavailablePageTests` starts the new Caddy with the servers' Caddyfile (#1349). `/merge-train` skips a pull request with a failed
  check, required or not, so a red leg stops the merge. Read it, then:
  - every check green → remove `on-hold` and run `/merge-train` (no self-assign for Dependabot).
    CD deploys staging; prod gets it with the next production deploy, and the daily scan turns green the
    day after that deploy. The scan reads an observability pin on `main`, so that leg turns green the
    day after the merge, also while prod still runs the older image;
  - a red `(proposed)` leg → keep `on-hold` and wait: Dependabot replaces the pull request when the
    next build is out. A finding that no build will fix gets its exception (step 3 below) in a pull
    request of its own to `main`; then comment `@dependabot rebase` on the Dependabot pull request,
    so its scan runs again with that file. Never push a commit into a Dependabot pull request: it
    stops rebasing it, and a re-run of the old run reads the old files;
  - a RabbitMQ minor version → look at both boxes before you merge it: the list is in
    [New broker versions and their feature flags](#new-broker-versions-and-their-feature-flags).

  **A red third-party leg.** Read the finding in the leg's log, then take the first answer that fits:
  1. A newer build or release of that image fixes it: its Dependabot pull request carries it, or
     will after the next daily check (above). A new Grafana minor never comes that way: that move is
     our own pull request, and a clean scan alone is not enough for it. The condition, and what to do
     when no minor meets it, is in ADR-0076, amendment of 2026-12-24. A RabbitMQ or `postgres` major
     is our own pull request too. A fixed build on Docker Hub with no
     Dependabot pull request a day later: read the log of that morning's Dependabot job (ADR-0076,
     amendment of 2026-12-15, "What this rests on"). `created` with no pull request means a branch
     with the same name is still there: see the Dependabot branch sweep (below). No create call at
     all means Dependabot stopped proposing same-tag builds: file a ticket for an automatic
     replacement. Either way, do not move the pin by hand. After the merge, CD deploys
     `compose.hetzner.yaml`, `compose.backup.yaml` and the observability stack.
  2. Only prod is red: the fix may already be on staging and need a production deploy.
  3. No release fixes it yet: add an entry to that image's exception file,
     `.github/trivy/<repository, / written as ->.trivyignore.yaml` (create it when missing; it is
     JSON). One entry per finding and package:

     ```json
     {
       "id": "CVE-2026-78661",
       "purls": ["pkg:golang/golang.org/x/net"],
       "paths": ["usr/bin/caddy"],
       "expired_at": "2026-12-24T00:00:00Z",
       "statement": "Waiting for a vendor fix: Caddy 2.11.9 is the newest release (checked 2026-11-24) and still ships x/net v0.60.0. The fix is in v0.62.0."
     }
     ```

     The leg's table prints no purl. Read it from a local JSON scan of the same ref:
     `docker run --rm aquasec/trivy:0.70.0 image --scanners vuln --severity HIGH,CRITICAL --ignore-unfixed --format json <ref> | jq -r '.Results[] | .Target as $t | .Vulnerabilities[]? | [$t, .VulnerabilityID, .PkgIdentifier.PURL] | @tsv'`.
     Write `purls` as that purl without its `?qualifiers` (`pkg:apk/alpine/libxml2`). Drop the
     `@version` too for a `Waiting for a vendor fix: ` entry, so the next pin with the same bug
     stays covered; keep it for a `False positive: ` entry (`pkg:golang/stdlib@v1.24.6`), whose
     proof holds for that version only. Write `paths` as the target when the target is a binary
     inside the image (leave `paths` out for an operating system package, whose target is the image
     itself).
     The class decides the longest expiry: `Waiting for a vendor fix: ` up to 30 days,
     `False positive: ` up to 180 days, counted from today
     (`date -u -d '+30 days' +%FT00:00:00Z`). Check the file before the pull request:
     `scripts/ci/list-third-party-images.sh --check-exceptions .github/trivy/*.trivyignore.yaml`.
  4. An entry expired: Trivy reports its finding again. Renew it with a new date and a fresh reason,
     or remove it when the finding is gone. For a Grafana entry, also look on Docker Hub for a
     `<version>-security-NN` tag of the pinned version, with any ending after it: Grafana ships some
     security fixes first under that tag form, and Dependabot never proposes it. By 2026-12-24 none
     had come out with `-distroless-slim`, so taking one may mean another variant for a time, with its
     own scan result.

  **A Go finding in `gosu`** (the backup's `postgres` image). `gosu` does not rebuild for Go fixes in
  code it never calls, so expect one about once a month. It is a `False positive: ` only when
  `govulncheck`, run on the `gosu` version and Go version the image ships, lists the finding and
  shows it as not called. Build the tool once, then run it (the folder is any scratch folder on disk):

  ```bash
  mkdir -p bin
  docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e CGO_ENABLED=0 -e GOBIN=/out -v "$PWD/bin:/out" \
    golang:1.26 go install golang.org/x/vuln/cmd/govulncheck@v1.10.0
  docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e GOTOOLCHAIN=local -v "$PWD/bin:/tools:ro" \
    golang:1.24.6-trixie sh -ec 'git clone -q --depth 1 --branch 1.20 https://github.com/tianon/gosu /tmp/gosu \
    && cd /tmp/gosu && /tools/govulncheck -format json ./...' > gosu.json
  ```

  The `config` line must say `"go_version":"go1.24.6"`. The CVE must be in the `aliases` of an `osv`
  line, and no `finding` for that `osv` id may have a `function` in its first `trace` entry. Take the
  `gosu` version from `GOSU_VERSION` in the image's Dockerfile and the Go version from the Trivy
  finding (`stdlib v1.24.6`). Any other result: `Waiting for a vendor fix: ` with 30 days.

  **A new pin can be scanned before the merge.** For the `observability` group's pull request,
  `gh workflow run image-scan.yml --ref <its branch>`: the observability half reads the branch's own
  `compose.observability.yaml` and exception files. Caddy, RabbitMQ and `postgres` are read at the
  deployed commits, so scan a new pin of theirs locally with the exception file from the branch:
  `docker run --rm -v "$PWD/.github/trivy:/ign:ro" aquasec/trivy:0.70.0 image --scanners vuln --severity HIGH,CRITICAL --ignore-unfixed --ignorefile /ign/caddy.trivyignore.yaml <image>:<tag>@<digest>`.
- **The Dependabot branch sweep**: [`.github/workflows/delete-merged-dependabot-branches.yml`](../../.github/workflows/delete-merged-dependabot-branches.yml)
  (#1763, ADR-0060 amendments of 2026-12-19 and 2027-01-02). While the branch of a merged Dependabot
  pull request exists, Dependabot's next pull request with the same branch name is lost with no
  error. The repository setting "Automatically delete head branches" deletes the branch of every
  merged pull request, ours too, within seconds
  (`gh api repos/{owner}/{repo} --jq .delete_branch_on_merge` must print `true`). This workflow is
  the safety net for a Dependabot branch the setting missed. It runs about a minute after a
  Dependabot merge, every day (cron 05:17 UTC), and on demand:
  `gh workflow run delete-merged-dependabot-branches.yml`. GitHub can start the daily run many hours
  late, after that morning's Dependabot runs, so of these runs only the one after the merge normally
  comes before Dependabot's next pull request. Every run checks every branch under `dependabot/` and
  deletes one only when no pull request is open on it, its newest pull request is a merged Dependabot
  one, and the branch still points at that pull request's head commit. Its job summary has one line
  per branch: `DELETED`, `GONE` (deleted before this run reached it), `KEPT` with the reason, or
  `FAIL`.
  - A `KEPT` line with a warning (no pull request, closed without a merge, opened by someone else)
    leaves the run green, because the owner's ruling covers merged branches only. Such a branch still
    makes Dependabot lose its next pull request with that name. When one blocks a pull request you
    need, look at the branch's pull requests (`gh pr list --state all --head <branch>`). If only
    Dependabot opened them and none is open, delete the branch by hand
    (`gh api -X DELETE repos/{owner}/{repo}/git/refs/heads/<branch>`); otherwise leave it and ask.
  - A `FAIL` line turns the run red. A failed scheduled run e-mails the user who last changed its cron
    line; a run after a merge or by hand notifies the person who started it.
  - `FAIL … but the branch now points at …`: a merged Dependabot branch got a commit after its merge,
    and it blocks Dependabot like the others. See who made that commit
    (`gh api repos/{owner}/{repo}/commits/<branch> --jq '.author.login, .commit.message'`). When
    Dependabot made it and no pull request is open on the branch, delete the branch by hand (as
    above); otherwise leave it and ask.
  - `FAIL … the name has a character this script does not accept`: a branch under `dependabot/` with a
    character such as `(` or a space. Look at it and delete it by hand only if Dependabot made it.
  - Any other `FAIL` (`could not read …`, `the delete …`, `… is not a JSON array`, `… has no number,
    author or head commit …`): a GitHub error or an answer the script cannot read. The job log (not
    the summary) shows GitHub's answer under the FAIL line, when there was one. The next run tries
    again; start it by hand when a Dependabot pull request is due.
- **Post-deploy smoke**: every CD rollout, with automatic rollback on red.
- **[The daily report](#the-daily-report)**: every morning, on the owner's computer. It compares
  yesterday's numbers with the week before and pings the phone only when one is off (ADR-0088).
- **Grafana**: logs, metrics and traces for **both projects** from both boxes, on the stack described
  below (epic #707).

### The observability stack

Grafana, Loki, Prometheus, Tempo and Alloy, deployed from `compose.observability.yaml` as its **own
compose project** in `/opt/obs`. It is not part of `compose.hetzner.yaml`, because CD recreates every
service in that file on each rollout, and monitoring must not share the lifetime of the thing it
monitors. CD deploys it in a step of its own, only when its files changed (ADR-0050 §2).

**Every command against this project carries `-f compose.observability.yaml`.** The file is not one
of the names compose looks for on its own, so a bare `docker compose …` in `/opt/obs` exits with
*"no configuration file provided: not found"* and does nothing. In a chain (`down && up -d`) the rest
then never runs. Do not drop the flag, and do not add a `compose.yaml` symlink either: the project
name comes from the `name: obs` key in this file, and a second entry point is one more thing to keep
in step.

| | |
|---|---|
| Backend box | **`lotro-staging`**, on purpose. A backend on the same box as the workload it observes dies in the same outage and takes the evidence with it; on staging, a *prod* outage leaves the dashboards up and prod's last minutes readable (ADR-0050 §1) |
| Agent | Alloy, on every box. Tails the Docker socket, accepts OTLP, scrapes the host and containers |
| Retention | Loki 14 d · Prometheus 15 d **and** 4 GB (whichever comes first, size enforced by the store) · Tempo 14 d |
| Memory | a hard `mem_limit` on every component, **1856 MiB** of ceilings against ~810 MiB measured (ADR-0051 and its #782 amendment: Tempo 384 MiB and Grafana 512 MiB, because a measurement with nobody querying got Tempo OOM-killed by one person browsing traces) |
| Reaching it | **no public hostname.** `ssh -L 3000:127.0.0.1:3000 lotro-staging` → `http://localhost:3000`. Password: `ssh lotro-staging 'grep GF_SECURITY_ADMIN_PASSWORD /opt/obs/.env'` |
| The other box | pushes over **`obs.lotro-translator.pl`**: a Caddy vhost on the backend box with three ingest paths (the Loki push, the Prometheus remote-write, the OTLP trace gRPC method), each admitted only from the prod box's public `/32` **and** with one basic-auth credential. Everything else answers 404, and Grafana is not behind it (ADR-0050 §4, #755). Agent side: `alloy/ship.agent.alloy` (TLS + the credential) versus `alloy/ship.backend.alloy` (the containers next door), picked by `COMPOSE_PROFILES` |
| Dashboards & alerts | provisioned as code: ours from `.docker/observability/`, TheKittySaver's from its own repo into `/opt/obs/grafana/dashboards/tks/` |

**Deploying a change.** Merge it. The last step of every deploy, "Deploy the monitoring", compares
the monitoring files on the box with the files of the deployed commit (#1910). Staging gets a change
right after the merge, and prod gets it with the next release, under the approval you give for that
release.

- **No difference:** nothing restarts.
- **A difference:** `scripts/hetzner/deploy-observability.sh` checks the new files with the box's own
  `.env`, stops the stack, copies Grafana's data, puts the files in, starts the stack and asks every
  part whether it is ready. All parts together have 5 minutes. A good deploy costs about a minute of
  telemetry.
- **A part does not get ready:** the old files and Grafana's old data go back, and the job is red with
  the name of the part. The app keeps its new version.
- **A setting is missing in `/opt/obs/.env`, or something else is wrong before the start:** the step
  stops before it changes anything, and names the setting.

The run's summary lists the changed files for each box. The full errors are on the box, in
`/opt/obs/.deploy/errors.log`, until the next run that has a change to make. They can hold a value of
`.env`, so never paste that file into a ticket.

What the deploy cannot do for you:

- **A new required setting** goes into `/opt/obs/.env` on **both** boxes before the merge. If you
  forgot it, add it and use **Re-run failed jobs** (on prod this asks for the approval again).
- **A setting that the change no longer needs** stays in `/opt/obs/.env` until the deploy is green on
  both boxes, because a rollback still needs it. The deploy refuses to start without it.
- **A changed value in `/opt/obs/.env`** reaches no container, because the deploy compares only files.
  Restart the stack with the last line under "By hand" below.
- **A removed alert rule stays in Grafana's database** and keeps firing. In the same change, name it
  in one of the alert files, and drop the entry later:

  ```yaml
  deleteRules:
    - orgId: 1
      uid: <the uid of the rule>
  ```

- **A change by hand lasts only until the next deploy**, which puts the files of its commit back.

**A red monitoring step on staging blocks releases.** A release needs a green staging run (ADR-0018),
so a broken monitoring change holds back every release, and also a rollback of the app through CD.
Fix or revert the change. When the app cannot wait, ask for the last commit before the broken change, when
that is newer than what prod runs (*Run workflow* on `cd.yml`, input `commit`), or
[deploy or roll back by hand](#deploy-or-roll-back-by-hand).

**A red monitoring step on prod** leaves the release without a successful deployment record, although
the app runs it. Two things follow until the next green release: the daily image scan reads the older
record, and the N-1 gate compares the next release with the older commit. So the gate can block a
contract migration whose expand prod already runs. Only when it does: wait until the monitoring fix is
on `main`, then dispatch `cd.yml` with the `image_tag` that prod already runs (`IMAGE_TAG` in
`/opt/lotro/.env`). The next release is then compared with the right commit. That run puts these older
images on staging first, and on both boxes it puts them next to the config of the tip of `main`, so
check first that they can run with it (#1434, [Releases](#releases)). It also replaces the database
snapshot from before that release
([Restore from the auto-snapshot](#restore-from-the-auto-snapshot-migr-04)).

**"It is DOWN"** means that the old files do not start either, so the change is probably not the
reason. Look at the errors on the box, at the box itself (memory, disk), and at the other project's
files in the same folders. The next deploy tries the whole change again. If you repair the stack by
hand first, also delete `/opt/obs/.deploy/changing.tar`: with that file there, the next deploy puts
Grafana's data from before the failed change back, and newer silences are lost.

**By hand**, when CD cannot run. This is the script that CD runs, so a run by hand has the same checks
and the same way back. Run both commands from a checkout of the commit, once for each box. The box needs
an earlier CD deploy. The ssh alias logs in as root here, and `runuser` runs the script as `deploy`:

```bash
rsync -az --chown=deploy:deploy scripts/hetzner/deploy-observability.sh lotro-staging:/opt/obs/.deploy/
tar -cf - -C "$PWD/.docker/observability" . -C "$PWD" compose.observability.yaml \
  | ssh lotro-staging 'runuser -u deploy -- bash /opt/obs/.deploy/deploy-observability.sh'
```

When that script itself is the problem, or on a box that has no monitoring yet, copy the files and
start the stack yourself. `--chown=deploy:deploy` gives every copied file to `deploy`, also when the
ssh alias logs in as root. Without it, a root login leaves files that `deploy` cannot use
([Gotchas](#gotchas)):

```bash
rsync -az --chown=deploy:deploy .docker/observability/ lotro-staging:/opt/obs/
rsync -az --chown=deploy:deploy compose.observability.yaml lotro-staging:/opt/obs/
ssh lotro-staging 'cd /opt/obs && docker compose -f compose.observability.yaml up -d --force-recreate && docker compose -f compose.observability.yaml ps'
```

`--force-recreate` is needed: each config file is a bind mount, `rsync` replaces the file, and
compose does not look inside a mounted file, so a plain `up -d` leaves every container on its old
config (the same reason `deploy.sh` reloads Caddy).

**New image versions arrive the same way.** Every image in `compose.observability.yaml` is pinned by
tag and digest, and Dependabot proposes new versions in one `observability` pull request with the
`on-hold` label. Majors are left out, because they change config formats, and so are Grafana
minors (the reason is next to the rule in `.github/dependabot.yml`). Before removing `on-hold`,
read the pull request's own `Scan third-party / … (proposed)` legs: they scan only the images it
brings (#1739). A minor can break config too: Alloy lists breaking changes in its minor releases. So also
read each changelog against the files under `.docker/observability/`, and boot the new images with
them on your machine: copy that folder and `compose.observability.yaml` into a scratch folder,
write a `.env` from `.env.observability.example` with placeholders and `OBS_NETWORK` set to a
network you create, and run `docker compose -f compose.observability.yaml up -d` once with
`COMPOSE_PROFILES=backend` and once with it empty. No CI job boots this stack. The second run matters
most: only prod loads `alloy/ship.agent.alloy`, so a green staging does not prove that file. The
deploy runs `alloy validate` on it on both boxes, but some errors show up only at the start.

For a new Grafana minor, also check two log lines while it runs on your machine. The daily report reads
them, and with other words its alert rows would be empty with no error (ADR-0088 §3). Set
`GF_SMTP_HOST=127.0.0.1:1`, so that no mail can be sent, and wait until an alert fires (the one about a
silent box does, when the agent is stopped):

```bash
docker logs obs-grafana 2>&1 | grep -c 'rule_uid=.* msg="Sending alerts to local notifier"'
docker logs obs-grafana 2>&1 | grep -c 'msg="Notify for alerts failed"'
```

Both must be above 0.

A muted alert must still write the first line (#1693), or the daily report loses every alert that sends no
mail. So also look for a rule with `severity: warning`. `fleet-cpu-saturation` fires when the agent is
stopped, because it has no data then. That takes about 25 minutes: its query looks back 10 minutes, and
then the rule waits 15:

```bash
docker logs obs-grafana 2>&1 | grep -c 'rule_uid=fleet-cpu-saturation .*msg="Sending alerts to local notifier"'
```

This must be above 0 too. The mute itself needs no check here: if it stopped working, the mails would show it.

After the merge, staging runs the new images at once and prod after the next release. The daily image
scan reads the pins on `main`, not what a box runs, so it is green while prod still runs an older
Alloy (ADR-0076). Check what a box runs:
`ssh lotro-prod 'docker ps --filter label=com.docker.compose.project=obs --format "{{.Names}} {{.Image}}"'`.

**Before you merge a new Grafana minor, copy Grafana's volume.** The new version changes the database
in it at its first start. The deploy makes a copy too, but it deletes that copy as soon as the new
version is ready:

```bash
ssh lotro-staging 'cd /opt/obs && docker compose -f compose.observability.yaml stop grafana && docker run --rm -v obs_grafana-data:/from:ro -v obs_grafana-data-before:/to alpine cp -a /from/. /to/; rc=$?; docker start obs-grafana; exit $rc'
```

When it ends with an error, there is no good copy: do not merge yet.

To go back, revert the pin on `main`. If the old version does not start on the changed volume, the
deploy puts the new one back. Then stop Grafana, empty `obs_grafana-data`, copy the other way, and
re-run the failed deploy. When the new version works, run
`ssh lotro-staging docker volume rm obs_grafana-data-before`.

The deploy carries our half only, and it never touches the other one. TheKittySaver's dashboards and
alert rules live in its own repo and land in the same tree. When they change, run its two lines from a
TheKittySaver checkout (`docs/observability/README.md` there):

```bash
rsync -az --chown=deploy:deploy docs/observability/dashboards/ lotro-staging:/opt/obs/grafana/dashboards/tks/
rsync -az --chown=deploy:deploy docs/observability/alerting/  lotro-staging:/opt/obs/grafana/provisioning/alerting/
```

Run `docker restart obs-grafana` after them, so Grafana reads its new provisioning. A broken file there
stops Grafana at its next start, and that can be our next deploy.

**The Grafana container has no shell and no `wget`** (ADR-0076, amendment of 2026-12-24), so
`docker exec obs-grafana sh …` and `docker exec obs-grafana wget …` fail
(`docker exec obs-grafana grafana cli …` still works). Query Grafana, Loki and Prometheus (port 9090)
from the box itself, on the loopback address (Loki and Prometheus from the first staging
deploy with #1692 on). Tempo publishes no port, so ask it by its container address. (`wget` in `obs-prometheus` does not find the other containers by name: "bad address".)

```bash
ssh lotro-staging 'curl -s http://127.0.0.1:3000/metrics'
ssh lotro-staging 'curl -s http://127.0.0.1:3100/loki/api/v1/labels'
ssh lotro-staging 'curl -s http://$(docker inspect -f "{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}" obs-tempo):3200/api/search/tags'
```

Grafana's other pages (`/api/…`) need a sign-in. Call them through the ssh tunnel ("Reaching it",
above) with `curl -u admin http://localhost:3000/api/…`, which asks for the password.

**Nothing is published to the internet by the observability project itself.** Grafana binds to
loopback. Alloy's OTLP receiver binds the two docker **bridge gateways** (`10.60.0.1` ours,
`10.61.0.1` the guest stack's), never `0.0.0.0`, because a port published on `0.0.0.0` bypasses ufw
(see [Gotchas](#gotchas)). The `DOCKER-USER` leg would still drop it, but binding the gateways stays
the rule: that chain is a second wall, not the first. Loki and Prometheus bind to loopback too, for
[the daily report](#the-daily-report), and Tempo publishes nothing. No observability container joins
`default` or `tks`: the agent reads the Docker socket, containerd and `/proc`, so it never needs a route
to an app container and does not have one (ADR-0050 §3).

**Which alerts mail (#713, #1693).** Ten rules are project-scoped (crash loop, 5xx rate, error-log
spike, the translation save rule of #687, the nightly backup, the nightly copy of the repository and the
wiki, the unconfirmed sign-in of #1510, and the three broker and account deletion rules of #1087;
TheKittySaver ships its own set) and nine are fleet-scoped, because box saturation belongs to neither
project. This repo ships nineteen; TheKittySaver's rules live in its own repo. The `severity` label of a
rule decides who hears about it:

- **`page`** means that someone must act now. It mails at once to the one contact point, `owner-email`,
  over the Brevo relay the apps already use, and again every 6 hours while it lasts.
- **`warning`** sends no mail. It shows only in [the daily report](#the-daily-report) of the next morning,
  and nothing pings for it.

A rule of ours with no level, or with a misspelt one, mails. Alert mail uses the same sender as account
mail, so never unsubscribe from it: Brevo can block `OBS_ALERT_EMAIL`
([E-mail deliverability](#e-mail-deliverability--the-sender-must-be-one-brevo-is-authorised-to-send-as)).

| Folder | Mail at once | Only in the daily report |
|---|---|---|
| LotroKoniecDev | crash loop · 5xx above 5% · error-level log spike · the nightly database backup did not land · the nightly copy of the repository and the wiki did not land ([Database backups](#database-backups)) · a message is parked and waits for a person · nothing reads a broker queue · an account deletion or an account message is stuck (these three: "The broker and account deletion rules" below) | a translator account reached its save budget · an account that has not confirmed its e-mail tried to sign in ([E-mail deliverability](#e-mail-deliverability--the-sender-must-be-one-brevo-is-authorised-to-send-as)) |
| Fleet | memory > 85% on the live box · disk < 10% · a box has gone silent · the kernel killed a process because memory ran out | memory > 85% on the staging box · a container above 85% of its own `mem_limit` · swapping hard or waiting for memory · swap > 70% full · CPU > 85% · disk < 20% |
| TheKittySaver | all of its own set (that repo's #511 and later additions). Our routing never mutes it, because our daily report does not show it | — |

**When the daily report names an alert**, it gives only the id of the rule, because the log line it reads
holds nothing else. What it was about (the box, the container, the account) is in the rule's history.
Open it through the ssh tunnel ("Reaching it", above):
`http://localhost:3000/alerting/grafana/<id of the rule>/view?tab=history`. The line above each group of
rows holds the labels of one alert.

The history also shows what the report cannot: the query of a rule can fail or find no data, and the
report then names the rule as if it had fired. The state is `Error` or `NoData` there, not `Alerting`. A
broken `warning` rule sends no mail, so when a row stays in the report for days, look at its history first.

**A rule that matches a log text or a metric name watches both environments.** It changes on the
staging box at the merge, while prod runs the old code until its next release. So when such a text
changes, the rule file changes in the same commit, and it matches the old text too until prod runs the
new one.

**The translation save rule (#687, ADR-0072).** `lotro-translation-save-budget` (warning) fires when a
translator account passes the alert threshold of its save budget, and when a save is refused because the
budget is spent. It reads tms-api's log lines, so it works only while the box ships its logs to Loki. It
matches the template text in the JSON line (`"@mt":"Translation save budget:`), never the bare text,
because a caller's header or request path also lands in tms-api's log lines. A unit test
(`TranslationSaveBudgetLogRuleTests`) ties the rule file to the C# text.

There is one alert per account, budget (`Saves` or `Overwrites`) and outcome (`AlertThreshold` or
`Refused`). It ends about an hour after the account's last budget line. That does not mean the account is
under its limit again: the budget window is 24 hours by default. The thresholds and limits are the
`TranslationSaveBudget__*` settings in the tms-api table above. The history names the account by its
translator id; its name is
`SELECT "DisplayName", "Email" FROM translation."Translators" WHERE "Id" = '<the id>';` on the TMS
database.

It is best effort: tms-api logs every request before its rate limiter, so a flood of requests can
delay or drop lines on the way to Loki. The block itself is in the database and does not depend on the
log.

How many translations each account saved and overwrote on the live site is in the daily report itself,
admins and Reviewers included. No alert adds them up, and the report does not count staging.

**The unconfirmed sign-in rule (#1510).** `lotro-unconfirmed-sign-in` (warning) reads auth-api's log
line 2624, which the sign-in page writes when the right password meets an account whose e-mail is not
confirmed. Like the save rule, it works only while the box ships its logs to Loki. It matches the
template text in the JSON line
(`"@mt":"Failed login: email not confirmed.`), never the bare text and never the log level, so moving
the line to Information under the Warning rule (#977) does not break it. A unit test
(`UnconfirmedSignInLogRuleTests`) ties the rule file to the C# text in `LoginLogText`. There is no threshold (the owner's
decision on #1510): one alert per account and environment, from the first attempt on. It fires within
about 90 seconds and ends about an hour after the account's last attempt; that does not mean the
confirmation mail arrived. What to do about it, and who the alert cannot see:
[E-mail deliverability](#e-mail-deliverability--the-sender-must-be-one-brevo-is-authorised-to-send-as).

Anyone can fire this alert on purpose: sign up with any address, skip the link, and sign in with the
password they chose. The alert costs no mail. Past 500 accounts in one hour the rule's query asks Loki for
more series than it allows (Loki's default limit; `loki.yaml` sets none), so the rule stops working for
prod and staging together, because one query covers both. The report then still shows the rule, its
history says `Error`, and no account is named until the last hour holds 500 or fewer. Sign-ups to
made-up addresses are the bigger risk: they can spend Brevo's daily sending limit, which account mail and
alert mail share (300 mails a day on the Free plan, as
`docs/deployment/azure-supabase-bring-up-plan.md` noted it; check Brevo's plan page), with no alert at
all (#1526).

**The broker and account deletion rules (#1087).** A parked message and a stuck account deletion or
message mail at once (owner decision of 2026-12-23). A queue nobody reads mails after 10 minutes, so
that a deploy does not mail. The first two rules below read metrics that the two broker consumers send
themselves: every 30 seconds each one reports whether it is attached to its queue
(`lotro_broker_consumer_attached`) and how many messages wait in its parking queue
(`lotro_broker_parked_messages`). In the same look it declares its queues, exchanges and bindings again,
so one that somebody deleted by hand comes back on its own. The third rule reads log lines. All three
work only while the box sends its telemetry. Unit tests tie the names and the log texts in the rule file
to the code (`AccountConsumerAlertRuleTests`, `EmailConsumerAlertRuleTests`).

- **A message is parked and waits for a person** (`lotro-parked-message`): `emails.send.dlq` or
  `tms.account-erased.dlq` holds a message. The mail comes within about 3 minutes and says how many
  messages there are. A new mail comes when the number changes, within about 8 minutes when it goes up
  and about 12 when it goes down. It lists the new number as firing and the old one as resolved. So taking
  messages out one by one mails too. A repeat comes every 6 hours while a message is there.
  1. Open the management UI and look at the message without removing it.
     [The dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq) says how, and how to send
     it again. For a deleted account read
     [The account events parking lot](#the-account-events-parking-lot-tmsaccount-eraseddlq) first, and do
     it the same day.
  2. Look for the API's Error lines from the time it was parked: they say why. A message that was parked
     because the connection was lost again and again has no such line. Fix the cause before you send the
     message again, or it is parked again.
  - "Resolved" comes about 6 to 12 minutes after the queue is empty. For `emails.send.dlq` it can also mean
    that the message expired after 7 days and the e-mail was never sent.
  - The alert ends within about 10 minutes when the API that reads the queue stops, although the message
    still waits. The next rule takes over then.
  - The number stands still when the look itself fails. The API then logs a Warning every 30 seconds:
    "Checking queue … and its parking queue failed" (1710 in tms-api, 2751 in auth-api), with the broker's
    reason. A `PRECONDITION_FAILED` means that a queue exists with other arguments ([Traps](#traps)).
- **Nothing reads a broker queue** (`lotro-broker-consumer-detached`): a consumer has not been attached
  for 10 minutes. `tms.account-erased` belongs to tms-api, `emails.send` to auth-api. The mail comes
  about 12 minutes after a consumer lost its queue, and about 17 minutes after an API stopped, because
  Prometheus shows its last number for 5 more minutes. After an attach the metric says "attached" only
  from the first look on, 30 seconds later. No message is lost meanwhile: it waits in the queue or in the
  outbox.
  1. `docker compose -f compose.hetzner.yaml ps` on the box the mail names. An API that is down is the
     cause, and its own log says why. When the whole prod box is silent, "a box has gone silent" fires too.
  2. The broker is down or refuses the consumer: `docker compose -f compose.hetzner.yaml logs rabbitmq`,
     and the Warnings of the API ("Connecting the … consumer to the broker failed"), which carry the
     broker's reason, such as a wrong password or changed queue arguments ([Traps](#traps)).
  3. The consumer attaches again on its own, at most a minute after the cause is gone. "Resolved" does
     not mean that every waiting message went out: auth-api's outbox can wait up to 6 hours more. A
     restart of auth-api sends it at once.
  - It also fires when nothing is broken: for up to 7 days after a rollback to a release without the
    metric, or after a queue or the metric was renamed. For a planned one add a silence in Grafana
    (**Alerting → Silences**) with the matcher `__alert_rule_uid__=lotro-broker-consumer-detached` and
    an end time.
  - While #1104 is open, a channel lost during a retry pause of up to 15 minutes can fire it early. The
    real problem is then what the consumer is waiting for: the translation database for
    `tms.account-erased`, the mail server for `emails.send`.
- **An account deletion or an account message is stuck** (`lotro-account-event-stuck`): an Error line of
  the last hour in tms-api or auth-api. Each event and each account has an alert of its own, so a second
  stuck account mails too, within about 6 minutes. The summary names the event number and the container,
  and the labels name the account (`UserId`). Read the lines in Grafana with both levels, because the
  cause of a failed deletion is in a `Fatal` line (**Explore → Loki**,
  `{container="<the name>"} |~ "\"@l\":\"(Error|Fatal)\""`). What each one means:

  | Line (event id) | What happened | What to do |
  |---|---|---|
  | tms-api "Erasing the translator profile of user … failed because the database is unavailable" (1705) | The translation database has not answered for about 17 to 40 minutes, so a deleted person's name is still on their translations. tms-api tries again every 15 minutes | Bring the database back, or fix its password or rights (the exception in the line says which). Nothing to send again |
  | auth-api "GDPR deletion finalization failed for user …" (2239) | The daily job could not delete this account. It tries again at the next run and at each start | This line does not say why. The `Fatal` line just before it does: "Failed to anonymize user …" (2223) or "Auth-side GDPR erasure failed for user …" (2225). Fix that cause, then restart auth-api to run the job at once |
  | the same, with a `Fatal` line "Failed to apply emergency lockout for user …" (2230) before it | The account is not deleted, and it is not locked either | Do it now, not later: fix the cause and restart auth-api, so the job deletes or locks the account |
  | auth-api "GDPR deletion finalization could not read user …" (2222) | The daily job could not read this account from the database | Fix the cause in the line, then restart auth-api |
  | auth-api "GDPR deletion finalizer run failed" (2238) | The whole run failed, most often because the database did not answer. It can come on a day with no deletion due | The same. When the next run logs no error, no work is left |
  | auth-api "GDPR erasure: cutting the sent outbox messages … failed" (2737) or "telling the TMS about erased accounts failed" (2739) | The account is deleted, but its old address is still in the outbox, or tms-api has not heard about it | The same |
  | auth-api "Outbox message … with no mapped routing key" (2322) | A release that does not know this message type runs, most often after a rollback | Roll forward ([Rolling back past ADR-0065](#rolling-back-past-adr-0065)) |

  "Resolved" comes an hour after the last line. For tms-api it means that the erasure went through, or
  that tms-api stopped trying. For auth-api it does **not** mean that the work is done: the deletion job
  runs once a day, and the outbox tries such a message again after a growing pause of up to 6 hours, so
  a new pair of mails can follow each try.

These failures have no alert of their own:

- An outbox pass that failed (2320) and a message the broker refused (2321). Both are tried again
  without anybody's help. A broker that is down fires the second rule, and a binding somebody deleted
  comes back with the next look of the API that owns it.
- Two Warnings about a deleted account whose clean-up failed (2228 and 2731). No later run repairs it.
  What can stay behind are the roles, tokens and sign-in permissions of an account that no longer has a
  name or an address.

Alert mail goes through the same Brevo relay as account mail. When that relay is down, which is the most
likely reason for a parked e-mail, the mail about it is late too. The `smtp` check of auth's deep
`/health` in the daily ping does not depend on it.

**The OOM kill rule (#1393).** `fleet-oom-kill` (page) reads the host counter
`node_vmstat_oom_kill`. The kernel raises it for every OOM kill on the box, both when a container
reaches its own limit and when the whole box runs out of memory. Like every alert rule, it
works from the staging deploy that brings it to `/opt/obs` (above). The mail comes about 3 to 4 minutes
after the kill, or up to 5 minutes later than that when the other box's alert is already on. A
"resolved" mail follows 30 to 35 minutes after the last kill, and it does not mean the cause is gone. Another kill on the same box before that sends no
new mail. When Prometheus does not answer for some minutes, "resolved" can come early, and the same
kill then sends a second mail: compare the time in the kernel log.

The counter does not name the process, so the mail says how to find it. As root on that box (`deploy`
cannot read the kernel log):

```bash
journalctl _TRANSPORT=kernel --since "14 days ago" | grep -iE "oom-kill:|killed process"
```

The journal keeps at most 14 days (ADR-0084), so look soon. Read every kill it prints, because later
ones on the same box may have sent no mail. In the `oom-kill:` line:

- `global_oom` means the whole box ran out of memory. `oom_memcg=` means one container or service
  reached its own limit.
- `task_memcg=` is where the killed process ran. Ignore `cpuset=`: it belongs to the process that
  asked for memory, and in a whole-box kill that is often another container.
- A path that ends in `docker-<id>.scope` is a container:
  `docker ps -a --filter id=<first 12 characters of the id>`. No row under the header means that the
  container is gone: one that removes itself after its run (a CI test, a nightly backup, a database
  migration), or one that a deploy replaced. When it logged to the journal (ADR-0084: the containers
  of the LotroKoniecDev stack), `journalctl CONTAINER_ID=<first 12 characters> -n 1 -o json` still
  shows its `CONTAINER_NAME`.
- A path that ends in `.service` is a service of the box or a CI job. On staging a killed CI build is
  the planned first victim ("Memory pressure: who the kernel kills first") and needs no action.
- Any other `.scope` comes from a login: a command that someone ran, a step of a deploy over ssh, or
  the login's own systemd (`init.scope`).

A container that reached its own limit needs a higher `mem_limit` or a fix for what grew. After a
whole-box kill, look for what filled the box, which may not be the process that was killed.

What the rule misses:

- A kill just before a reboot, because the counter starts at 0 again. A kill right after one, before
  the agent's first reading, can be missed too.
- A kill while the agent container is being replaced.
- A kill during a silence of about 27 minutes or longer. After such a silence, run the command above
  by hand on that box. After a staging outage that long, run it on both boxes, because Prometheus and
  Grafana run on staging.
- Every kill on a box whose counter is missing while the other box still sends it. No alert shows
  that.

A mail titled `DatasourceNoData` or `DatasourceError` that names this rule is not a kill, although it
carries the same text: the counter is missing on both boxes, or Prometheus did not answer.

**What the two swap rules measure (#1084).** How full swap is says little on its own. Linux moves
memory that nothing has used for a while into swap and leaves it there until something reads it
again, so on a calm box swap fills slowly over weeks and almost never empties. A rule on swap use
alone mailed every 6 hours about a healthy staging box.

- **Swapping hard or waiting for memory** (`fleet-swap-in-use`, warning) fires when either holds
  for 5 minutes: more than 350 pages a second (about 1.4 MiB/s) moved in and out of swap on average
  over the last 30 minutes (`node_vmstat_pswpin` + `node_vmstat_pswpout`), or at least one program
  waiting for memory during more than 10% of the last 5 minutes
  (`node_pressure_memory_waiting_seconds_total`, the kernel's "some" memory pressure). The window is
  30 minutes because real squeezes come as bursts of 5 to 15 minutes, so a long `for:` on a 5-minute
  rate never fires. Replayed against two weeks of both boxes' history, it fired only on the one real
  squeeze, the night of 2026-10-02. The 10% stall line is there for memory waits that do not show up
  as swap traffic.
- **Swap nearly full** (`fleet-swap-nearly-full`, warning) is the late guard: more than 70% for
  15 minutes. That leaves about 600 MiB of swap, and one ordinary CI job pushed 650 MiB into swap in
  five minutes on 2026-10-09. Above the line, the next such burst can fill swap, and then the kernel
  kills a container.

To find what holds the swap, list `VmSwap` per process (`grep VmSwap /proc/*/status`) and map a pid
to its container with `/proc/<pid>/cgroup`. A host service outside Docker, such as a CI runner, does
not show up in the container memory panels. If the processes together hold much less than the swap in
use, the rest is shared memory, most often files in `/tmp`.

**`/tmp` is memory on these boxes.** On Ubuntu 26.04 it is a tmpfs (1.9 GiB), so a file left there
counts as memory and can end up in swap. `systemd-tmpfiles` deletes old files only after 10 days
(`Q /tmp 1777 root root 10d`); on 2026-10-08 staging held 168 MiB of stale files there. Check
`du -sh /tmp` before you blame the apps.

To check a threshold against history, query the staging Prometheus over read-only ssh. It holds both
boxes, with labels `box="lotro-staging"` and `box="lotro-prod"`, for 15 days. URL-encode the query on
your machine first: a raw `+` arrives as a space, and a `"` breaks the ssh quoting. Prometheus returns
at most 11,000 points per series, so 7 days fit at `step=60` and 15 days need `step=120`:

```bash
q='max by (box) (rate(node_vmstat_pswpin[30m]) + rate(node_vmstat_pswpout[30m]))'
enc=$(python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1], safe=""))' "$q")
end=$(date +%s); start=$((end - 7 * 86400))
ssh lotro-staging "docker exec obs-prometheus wget -qO- 'http://localhost:9090/api/v1/query_range?query=$enc&start=$start&end=$end&step=60'"
```

**Turning telemetry on for a box** is an `.env` edit and a restart, never an image rebuild:

```bash
# /opt/lotro/.env
OTEL_EXPORTER_OTLP_ENDPOINT=http://10.60.0.1:4317
OTEL_LOGS_EXPORTER=                  # keep EMPTY
OTEL_DEPLOYMENT_ENVIRONMENT=staging  # or production
docker compose -f compose.hetzner.yaml up -d
```

The protocol is fixed to `grpc` in `compose.hetzner.yaml`, so the box `.env` does not set it.

`OTEL_LOGS_EXPORTER` stays empty because **logs have one path only**: Alloy tailing stdout, which is
the larger set (it catches a crash before the logging pipeline is up, and it covers Caddy, RabbitMQ
and the migrator, which speak no OTLP). Alloy drops OTLP log records, so a box that sets it by mistake
still cannot produce duplicates (ADR-0051).

`OTEL_DEPLOYMENT_ENVIRONMENT` is the **only** thing that separates the two environments in Grafana,
because both boxes run `ASPNETCORE_ENVIRONMENT=Production`. Set it wrong and every metric and trace
that box emits is filed under the other environment.

### The daily report

Every morning a script on the owner's computer asks the staging server for yesterday's numbers,
compares each one with the 7 days before, and writes a report. When a number is off, it sends one
message to a private Discord channel. On a normal day nothing pings. It uses fixed rules and no AI
(ADR-0088).

It is also the only place for the alerts that send no mail. It names only the rule, and
[The observability stack](#the-observability-stack) → "Which alerts mail" says where to find the rest.

| | |
|---|---|
| On the server | `/opt/obs/report/day-numbers.sh`, started by the key of `lotro-report` |
| On the computer | the installed copy of `scripts/watch/daily-report.sh`, started every hour from 07:10 until late in the evening. A run with nothing to do ends at once |
| Reports | `~/lotro-daily-report/reports/<day>.md`, kept 14 days |
| Numbers of each day | `~/lotro-daily-report/days/<day>.tsv`, kept 14 days |
| What the last runs did | `~/lotro-daily-report/last-run.log` |
| The program and its rules | `~/lotro-daily-report/program/`, a copy of `scripts/watch/` that `install` makes. The timer never runs a file of the checkout, because a checkout can stand on any branch |
| Secrets | `~/.config/lotro-daily-report/webhook.env` (`DISCORD_WEBHOOK_URL=…`) and the key `~/.ssh/lotro-daily-report` |

On Windows `~` is the user's folder (`C:\Users\<name>`). **A report holds account ids, so never paste one
into an issue, a pull request or a chat.**

**Install on the server (once, as root on `lotro-staging`).** Before the change merges,
check that nothing else uses the two ports: `ss -ltn | grep -E ':(3100|9090) '` prints nothing. The
staging deploy after the merge brings the script and the ports
([The observability stack](#the-observability-stack)). Then:

```bash
apt-get install -y jq
id lotro-report || useradd --create-home --shell /bin/bash lotro-report
install -d -m 0700 -o lotro-report -g lotro-report /home/lotro-report/.ssh
# one line for each computer system; the text in quotes is the .pub file from the next step
printf 'restrict,command="bash /opt/obs/report/day-numbers.sh" %s\n' '<public key>' >> /home/lotro-report/.ssh/authorized_keys
chown lotro-report:lotro-report /home/lotro-report/.ssh/authorized_keys
chmod 600 /home/lotro-report/.ssh/authorized_keys
```

The user needs bash, because sshd starts the command through the user's shell. Never add it to the
`docker` group.

**Install on a computer (once for Linux and once for Windows, in Git Bash).** The computer needs the
ssh alias `lotro-staging` and a checkout of `main`.

1. Make a key and put its public half on the server (above):
   `ssh-keygen -t ed25519 -N '' -C lotro-daily-report -f ~/.ssh/lotro-daily-report`
2. In Discord: a private channel → Edit Channel → Integrations → Webhooks → New Webhook → Copy Webhook
   URL. Write it into `~/.config/lotro-daily-report/webhook.env` as `DISCORD_WEBHOOK_URL=<address>`.
   Whoever has this address can post to the channel, so treat it as a secret.
3. `scripts/watch/daily-report.sh install`. The phone gets "The LOTRO daily report is installed on this
   computer."
4. Start the first run by hand. It reads 8 days with a minute between them, so it takes about 10 minutes:
   `systemctl --user start lotro-daily-report` on Linux, `Start-ScheduledTask lotro-daily-report` in
   PowerShell on Windows. Always start it this way and not the script itself: two runs at once would
   read the same days twice.

Until the live site runs a version with the log lines 1805 and 3104, "Saved translations" shows only the
copies into identical rows, and "Account mails sent" is empty. For a week after that their usual values
are too low.

**Check the key** after each change on the server. The first command prints lines, and each of the
others must be refused:

```bash
report() { ssh -o IdentitiesOnly=yes -i ~/.ssh/lotro-daily-report -l lotro-report lotro-staging "$@"; }
report "$(date -d yesterday +%F)" | wc -l
report; report id; report "$(date -d yesterday +%F); id"
scp -o IdentitiesOnly=yes -i ~/.ssh/lotro-daily-report /etc/hostname lotro-report@lotro-staging:/tmp/x
```

**Tuning.** When a number pings on a normal day, or a real problem did not ping, change its line in
`scripts/watch/daily-report.conf`. The format is at the top of the file. The change goes through a pull
request like any other. It works on a computer after `git pull` and `scripts/watch/daily-report.sh
install` there, and so does every other change to the script. A report that is
already written does not change. To write it again with the new rules, delete its file and start a run.
To ask the server for the numbers again too, also delete `~/lotro-daily-report/days/<day>.tsv`.

**What the messages mean**

| Message | What to do |
|---|---|
| `<day>: <number>, <name>: <value>, usually <mean>` | open the report of that day |
| `and <n> more in the reports of <days>` | the message is full; open the reports of those days too |
| `…, more than <n>` or `…, less than <n>` | a fixed line was crossed; open the report |
| `…: no data`, `… and <n> more with no data` | Prometheus had nothing for that server or app on that day, or the log of an app or of Grafana had breaks all day. Look at the agent on that server |
| `Two-hour slices with a break in the logs, …` | logs were missing for most of two hours, or for longer. The other numbers of that app are too low for that day, or `?` when its log had breaks all day |
| `Two-hour slices with too many request lines to read them all: <n>, …` | a flood of refused, failed or slow requests, on one app or on all. The error, path and slow numbers of all three apps are too low for that day |
| `Account mails given up: <n>, …` | the mails wait in [the dead-letter parking lot](#the-dead-letter-parking-lot-emailssenddlq) and can be sent again for 7 days. Only a failed resend (line 2282) is gone |
| `Minutes without metrics of a server, …` | Prometheus had a hole. The lowest memory, the peaks and the disk numbers come from the rest of the day |
| `no report of <day> yet, because there was no connection to the staging server` | the server, the network of the computer, or the key. `~/lotro-daily-report/last-run.log` has the text of ssh. It tries again every hour |
| `… because the monitoring on the staging server gave no usable answer` | Loki or Prometheus is down or refused a query: `docker ps` and `docker logs obs-loki` on the server |
| `… because the report command on the staging server failed with exit code <n>` | `~/lotro-daily-report/last-run.log` has the server's text |
| `… because the numbers of the staging server did not arrive whole, or this computer could not save them` | look at the free disk space of the computer first |
| `… because this computer could not write the report` or `… could not save the numbers` | the same: the disk is full, or the folder cannot be written |
| `… because daily-report.conf has a bad line <n>`, `… cannot be read` or `… holds no rule` | fix the file and install again |
| `… because its folder has no start day (run the install again)` | `~/lotro-daily-report/since` is gone |

**Remove it.** On Linux `systemctl --user disable --now lotro-daily-report.timer`, on Windows
`Unregister-ScheduledTask lotro-daily-report` in PowerShell. Then delete `~/lotro-daily-report`,
`~/.config/lotro-daily-report`, the key pair `~/.ssh/lotro-daily-report` and, on Linux, the two
`lotro-daily-report` files in `~/.config/systemd/user/`: the old reports hold account ids, and nothing
deletes them any more. On the server, `userdel -r lotro-report`.

### Bringing up the prod agent (the agent-only role)

The route and the role came with #755 (the TKS half is koniecdev/TheKittySaver#599), and prod has
shipped telemetry since 2026-09-09. These are the steps to repeat when the prod box is rebuilt or the
credential is rotated. Every step is idempotent, none touches a running app container, and only
step 4 interrupts anything (telemetry, for about a minute).

1. **DNS**: registrar panel → `A obs.lotro-translator.pl → 91.98.74.228` (the **staging** box,
   where the backend runs), TTL 300. ACME needs it to resolve before the vhost's first request, and
   `remote_ip` needs the prod box's egress to still be `167.233.159.221`
   (`ssh lotro-prod curl -4s https://ifconfig.me`). **An `A` record and no `AAAA`**: the gate is an
   IPv4 `/32`, and with an `AAAA` the agent's resolver may prefer IPv6, whose source address Caddy
   sees as a bridge gateway, so every push would get a 404 for a reason the diagnosis below does not
   name. No vhost on this fleet has an `AAAA` today.

   **Do this step FIRST, and do not let anything look the name up before it exists.** A failed lookup
   is cached too, for the zone's negative TTL (`min(SOA TTL, SOA minimum)`, three hours here), and
   Hetzner's recursive resolvers (`185.12.64.1/2` and their v6 twins, all the boxes use) hold it, so
   `resolvectl flush-caches` on the box does nothing. On 2026-09-09 that kept the prod box from
   resolving the name for 35 minutes after the record went in. `dig @185.12.64.1 obs.<domain>` shows
   the time left as the TTL on the SOA in the authority section. Waiting is the only clean fix; the
   agent retries on its own.
2. **Mint the push credential.** One password in two forms, and the two never travel together:
   ```bash
   openssl rand -base64 24                                  # the password → prod /opt/obs/.env (step 5)
   docker run --rm -it caddy:2-alpine caddy hash-password   # prompts for it; the hash → staging /opt/lotro/.env
   ```
3. **Staging box, `/opt/lotro/.env`** (as `deploy`; the block is in `.env.hetzner.example`):
   ```
   DOMAIN_OBS=obs.lotro-translator.pl
   OBS_ALLOWED_PUSH_IP=167.233.159.221/32
   OBS_PUSH_USER=prod-agent
   OBS_PUSH_PASSWORD_HASH='$2a$14$…'      # SINGLE quotes. Bare or "double" both corrupt it:
                                          # compose expands the salt after the third $ to nothing,
                                          # and caddy validate accepts the result — see the probe below
   ```
   Then a rollout to staging: any merge, or re-apply the current tag by hand:
   `sudo -u deploy env IMAGE_TAG=$(sed -n 's/^IMAGE_TAG=//p' /opt/lotro/.env) bash /opt/lotro/deploy.sh`.
   It creates `lotro-staging_obs`, attaches Caddy, validates and reloads the Caddyfile, and ACME
   issues the certificate. Check from anywhere: `curl -sI https://obs.lotro-translator.pl/` → `404`
   with `x-robots-tag: noindex, nofollow`, and `curl -sI https://obs.lotro-translator.pl/loki/api/v1/push`
   → **also 404**: from a source the vhost does not admit, the push paths do not exist.

   Then prove the credential landed, **from the prod box** (the only source the vhost admits), before
   any agent exists there. This is the check that catches a hash broken by the wrong quoting, which
   nothing in the rollout catches:

   ```bash
   # -u with no password makes curl prompt for it: it never reaches argv or shell history.
   ssh -t lotro-prod 'curl -s -o /dev/null -w "%{http_code}\n" -u prod-agent \
     -X POST -H "Content-Type: application/json" --data-binary "{}" \
     https://obs.lotro-translator.pl/loki/api/v1/push'
   ```

   **422** = route and credential both good (Loki rejecting an empty push means it received it).
   **401** = the credential does not match, most likely because quoting corrupted the hash. **404** =
   this source address is not the one `OBS_ALLOWED_PUSH_IP` admits.

   That probe needs the route, so it needs step 1's DNS and the certificate ACME issues from it.
   **When the record is not there yet** (step 1 is the one you may be waiting on someone else for),
   the credential can still be proven on its own: against the hash the running Caddy actually holds,
   with the same bcrypt check, on loopback:

   ```bash
   # On the prod box, with the plaintext in a 600 file there and the DEPLOYED hash read back out
   # of the staging Caddy (never out of the .env — the point is to test what compose rendered).
   # The throwaway Caddy runs the live proxy's own image, so it never pulls a floating tag (#988).
   ssh lotro-staging 'docker exec lotro-staging-caddy-1 printenv OBS_PUSH_PASSWORD_HASH' \
     | ssh lotro-prod 'umask 077; tr -d "\n" > /root/.obs-push-hash.deployed'

   ssh lotro-prod 'd=$(mktemp -d) || exit 1; printf ":8899 {\n\tbasic_auth {\n\t\tprod-agent %s\n\t}\n\trespond \"ok\" 200\n}\n" \
       "$(cat /root/.obs-push-hash.deployed)" > "$d/Caddyfile"; chmod 644 "$d/Caddyfile"
     docker run -d --rm --name obs-cred-probe -p 127.0.0.1:8899:8899 \
       -v "$d/Caddyfile:/etc/caddy/Caddyfile:ro" "$(docker inspect -f "{{.Config.Image}}" lotro-prod-caddy-1)" >/dev/null; sleep 2
     printf "machine 127.0.0.1 login prod-agent password %s\n" "$(cat /root/.obs-push-password)" > "$d/netrc"
     chmod 600 "$d/netrc"
     curl -s -o /dev/null -w "%{http_code}\n" --netrc-file "$d/netrc" http://127.0.0.1:8899/
     docker rm -f obs-cred-probe >/dev/null; rm -rf "$d"'
   ```

   **200** = the pair matches. **401** = it does not, and the hash is the usual reason. Once this
   passes, only the route itself can still be wrong. The netrc file keeps the password off argv, where `ps` and the shell history would both see
   it. Publishing on `127.0.0.1` keeps the throwaway Caddy off the box's public interface, where a
   bare `-p 8899:8899` would get past ufw and be held back only by the `DOCKER-USER` leg (see
   [Gotchas](#gotchas)).

4. **Staging box, `/opt/obs` on the `lotro-staging_obs` network**, by hand for this first set-up; CD
   carries every later change. About a minute without telemetry; the volumes, and the history in them, survive a `down` without `-v`. **Check that the
   network exists before you take the stack down**: step 3's rollout creates it, and a `down` followed
   by an `up -d` that cannot find it leaves the whole backend, and all alerting for both environments,
   off until someone notices.
   ```bash
   rsync -az --chown=deploy:deploy .docker/observability/ lotro-staging:/opt/obs/
   rsync -az --chown=deploy:deploy compose.observability.yaml lotro-staging:/opt/obs/
   ssh lotro-staging 'docker network inspect lotro-staging_obs >/dev/null'   # step 3 landed? if not, STOP
   ssh lotro-staging 'cd /opt/obs && grep -q "^OBS_NETWORK=" .env || printf "OBS_NETWORK=lotro-staging_obs\n" >> .env'
   ssh lotro-staging 'cd /opt/obs && docker compose -f compose.observability.yaml down && docker compose -f compose.observability.yaml up -d && docker compose -f compose.observability.yaml ps'
   ```
   The network check is a separate command on purpose: on one `&&` chain, a failure anywhere after
   the `down` would leave the backend stopped and the rest not run. Run TheKittySaver's two `rsync`
   lines from [The observability stack](#the-observability-stack) in the same sitting.
5. **Prod box, `/opt/obs`** (`bootstrap.sh` created it and gave it to `deploy`; on a box
   bootstrapped before #1623, run its stack-folder leg first, as [Gotchas](#gotchas) shows): the
   same two `rsync` lines as above pointed at `lotro-prod`, and, **as `deploy`** (a new file that
   root creates belongs to root), a `/opt/obs/.env` in the agent-only form of
   `.env.observability.example`: `COMPOSE_PROFILES=` empty, `OBS_BOX=lotro-prod`,
   `OBS_ENVIRONMENT=production`, `OBS_NETWORK=lotro-prod_obs`, `OBS_ALLOY_OOM_SCORE_ADJ=300`,
   `OBS_BACKEND_HOST=obs.lotro-translator.pl`, `OBS_PUSH_USER=prod-agent`,
   `OBS_PUSH_PASSWORD=<step 2>`, both `OBS_OTLP_BIND_*` gateways, `chmod 600`. Keep the `GF_*` and
   `OBS_ALERT_EMAIL` placeholders the template has for this role: compose interpolates every service
   before it applies profiles, so their guards are checked even though Grafana never starts here.
   The network exists once a prod rollout has run with the current `compose.hetzner.yaml`:
   `docker network ls | grep lotro-prod_obs`. Then `docker compose -f compose.observability.yaml up -d`
   (never `--profile` anything; the env file is the only switch) and `docker logs -f obs-alloy`. A
   wrong credential shows up within seconds as a 401 on every push, a source address the vhost does
   not admit as a 404; a correct pair is silent.

   **If the agent was ever up while the name did not resolve, restart it once it does**:
   `docker restart obs-alloy`. The three writers do not recover equally. `prometheus.remote_write`
   resolves the name again and catches up on its own; `otelcol.exporter.otlp` does not: its gRPC
   client keeps the empty address list it built at startup, and every trace after that dies with
   `Unavailable desc = no children to pick from`, which reads like a dead backend rather than a stale
   resolver (seen on 2026-09-09: metrics arrived while traces had been dropping for four minutes).
   One restart fixes all three and costs nothing.
6. **Prod box, the apps**: in `/opt/lotro/.env` the same `OTEL_*` lines as staging with
   `OTEL_DEPLOYMENT_ENVIRONMENT=production`, then `docker compose -f compose.hetzner.yaml up -d`.
   TheKittySaver's half is the same edit in `/opt/tks/.env` (its runbook, #599).
7. **Prove it in Grafana** (tunnel): Explore → Loki `{box="lotro-prod"}` lists the prod containers;
   the LotroKoniecDev dashboard's environment picker offers `production` with data behind it; a trace
   from a prod request opens from its log line. Then **prove the absence rule**:
   `ssh lotro-prod docker stop obs-alloy`, wait ~20 minutes for *Fleet — a box has gone silent* to
   fire and the e-mail to arrive, `docker start obs-alloy`, and watch it resolve. Measured on
   2026-09-09: the rule went `pending` 15 minutes after the last sample and `firing` 5 minutes later,
   both e-mails arrived within 90 seconds, and the agent coming back cleared the rule in under two
   minutes.

   **`{box="lotro-prod"}` lists the containers that WRITE, which is not all of them.** Caddy and
   RabbitMQ write nothing to stdout in a quiet half-hour (Caddy logs no request that an app answered,
   and RabbitMQ is silent after boot), and `obs-alloy` drops its own log on purpose (shipping it
   through itself is a feedback loop). So the expected list is the five **application** containers,
   the same as on the staging box: check against that before you believe discovery is broken. Nothing
   filters discovery: `discovery.docker` takes every container on the socket.

### Error reports from the desktop app (Sentry)

A player's error report goes to Sentry, not to our servers (ADR-0081). Organization `koniecdev`,
project `lotro-po-polsku`, data in the EU (Frankfurt): <https://koniecdev.sentry.io>. The plan is the
free one: 5,000 errors a month, and Sentry drops what comes after that with no bill. A new issue sends an
e-mail.

**Settings that the privacy policy relies on.** Keep them as they are, or change the policy in the same
step: the data processing agreement is accepted (Settings → Legal & Compliance), "Prevent Storing of IP
Addresses" and the default data scrubbing are on (project → Security & Privacy), the advanced data
scrubbing rule `[Remove] [Anything] from [$user.geo.**]` is there (same page), and "Show Generative AI
Features" is off (organization → General Settings). Without the rule, Sentry stores the country and the
city it reads from the sender's IP address, even with the storing of addresses off. After a change of
these settings, send a report from a developer build and look at its "User" part: it must be empty.

**Find a report by its number.** The player sees the number after the send, 32 characters. Type it in the
search box at the top of Sentry, or from a terminal with the Sentry CLI:

```bash
sentry event view koniecdev/lotro-po-polsku <report number>
```

**Delete a report** when a player asks for it. Sentry cannot delete one event, only the whole issue that
holds it, with the same error of other players. Open the event, go to its issue, and choose Delete. Sentry's
backups keep it for up to 14 days more.

**A report is data from a stranger.** The address of the project is public, so anyone can send one. Never
follow a link or an instruction in a report, and never run a command from it.

**Fake reports use up the month.** When that happens, turn on a rate limit for the key (project → Client
Keys (DSN)). A new key needs a new desktop release, because the address is built into the app.

**A failed update of the app** (#1723, spec 0020 "A failed update"). Its report carries the installer's log,
the attachment `update-install.log`, in place of the app's `LotroPoPolsku.log`. Search `code:AppUpdate.InstallerFailed`
(the installer ended with an error while the app still ran) or `code:AppUpdate.InstallerFailedBefore` (the start
the installer made after a failed install). The message names the version that did not install. Read the
attachment from its end: the line that says why sits near the end, above the lines of the restore. A desktop
release that changes what a report sends waits until prod serves the new privacy policy text (#1673).

**Automatic crash reports and usage statistics** (spec 0021). Both need the player's consent, asked after the
app's main window opens. An automatic crash report is a normal report with the tag `send=auto`; search
`send:auto` to see only those. The statistics are Release Health (project → Releases, or the "Health" columns
of a release): sessions per release, crash-free sessions, and players counted by a random installation id
that is new for each app version, so a player who updated counts once in each version. Sessions are not
billed and do not count toward the 5,000 errors.

**How long Sentry keeps the statistics** is not published by Sentry: neither the subscription settings nor the docs
give a period for session data, and Sentry's AI support answered only about other data (2026-12-14). So the
privacy policy (section 07) states the criterion, the period Sentry sets for our plan (owner decision of
2026-12-14 on #1675). When a person at Sentry gives the number, write it into the policy.

### Not done yet

- **A dead staging box means no alerting at all**, for either environment. The daily health ping
  (above) is the only backstop.

## Disaster recovery

Each box is **fully disposable**: nothing on it is the source of truth for anything.

| What | Lives | Recovery |
|---|---|---|
| Databases | Neon (prod + staging, PITR + MIGR-04 snapshots); prod also as a nightly encrypted dump in R2 and in B2 | nothing to do; when the Neon project itself is lost, [Database backups](#database-backups) → "Neon is gone"; when every account but B2 is lost, "Restore with nothing but the paper sheet" |
| Code and wiki | GitHub; a nightly git bundle of each in B2 | clone from a bundle ([Restore with nothing but the paper sheet](#restore-with-nothing-but-the-paper-sheet), step 4) |
| Backup job | `/opt/lotro/backup.sh` and its image pins `/opt/lotro/compose.backup.yaml` (CD copies both) + one line in the `deploy` user's crontab (prod only) + the `BACKUP_*` keys in the box `.env` | add the crontab line again ([Database backups](#database-backups) → Wiring, step 6) |
| Images | GHCR (built by `cd.yml`) | nothing to do |
| Config | this repo (`compose.hetzner.yaml`, Caddyfile, `deploy.sh`, `compose.observability.yaml` + `.docker/observability/`) | copy again |
| Secrets | `/opt/lotro/.env` and `/opt/obs/.env` per box: the owner's backup, and every value can be minted again ([Secrets](#secrets)) **except `BACKUP_ENCRYPTION_KEY`**: without it every dump in R2 and B2 is unreadable, so its other copies are the password manager and the [paper sheet](#the-paper-sheet) | restore or re-mint; restore the backup key, never mint a new one over it |
| TLS certs | Caddy volume; Let's Encrypt issues them again | automatic on first bring-up |
| DP keyrings | `auth-keys` / `frontend-keys` volumes | losing them logs everyone out; nothing to restore |
| Telemetry history | the `obs_*` volumes on **lotro-staging** only | **nothing to restore, on purpose**: telemetry is not a source of truth. A rebuilt box gets the dashboards, datasources and alert rules back from this repo; the history is gone, and that is accepted (ADR-0050) |

Recovery = **new VPS → `bootstrap.sh` → copy the stack files → restore or re-mint the box's `.env` →
`IMAGE_TAG=<the tag the box ran> bash /opt/lotro/deploy.sh` as `deploy` → on the prod box, the
backup's crontab line ([Database backups](#database-backups) → Wiring, step 6) → re-point the DNS A records →
re-pin `HETZNER_SSH_KNOWN_HOSTS` → bring `/opt/obs` back**: as `deploy`, restore its `.env`, then
copy the files and start the stack with the `rsync` commands under "By hand" in
[The observability stack](#the-observability-stack). Until then every CD deploy to this box ends red at
the monitoring step, after the app is deployed. On a rebuilt staging box also make
the user of [the daily report](#the-daily-report) and its key lines again. On a rebuilt prod box follow
[the prod agent](#bringing-up-the-prod-agent-the-agent-only-role) steps 5–6, plus steps 1 and 3 when
its public IP changed (the staging Caddy admits pushes only from `OBS_ALLOWED_PUSH_IP`). Use
`deploy.sh`, not a plain `up -d`: the broker volume is new, and `deploy.sh` is what sets its policy for
parked e-mail (ADR-0036 §6). Hetzner backups (prod box) are a shortcut to the same result, not a
dependency.

Neither stack file is named `compose.yaml`, so the `-f` is not optional in any hand-run compose
command. `docker compose ps` in `/opt/lotro` happens to work (it finds the project by the
`COMPOSE_PROJECT_NAME` in `.env` and never reads a file), which makes it easy to believe the bare form
works for `up` too. It does not.

## Gotchas

- **`/opt/lotro` belongs to `deploy`: never write into it as `root`.** CD connects as `deploy` and
  **overwrites** `compose.hetzner.yaml`, `.docker/hetzner/Caddyfile` and `deploy.sh` on every
  rollout. A file that a hand-run `scp` left **root-owned** is not writable by `deploy` (a
  deploy-owned directory does not help: the copy writes into the existing file, because Caddy mounts its
  Caddyfile as one file), so the next CD run that changes the file stops in *"Deploy"*, names the file,
  puts the others back and starts no rollout. That failed the #507 production rollout on 2026-07-13. If
  you must stage files by hand, `scp` as `deploy`, or run `chown -R deploy:deploy /opt/lotro`
  afterwards. Run `deploy.sh` itself **as `deploy`** too
  (`sudo -u deploy env IMAGE_TAG=… bash /opt/lotro/deploy.sh`), so a hand run does what CD does.
  - A root run does not lock CD out: the last step rewrites `.env` and gives the new file the owner of
    the old one (#1206). Any other user who does not own `.env` (`deploy` aside) is refused before
    anything runs.
  - A root run does not repair an `.env` that is already root-owned. `deploy.sh` refuses an `.env` or
    compose file it cannot read, and a `/opt/lotro` it cannot write to (#806): it exits 2 before it
    pulls anything and prints the owner, the mode and the fix (for `.env`:
    `chown deploy:deploy /opt/lotro/.env && chmod 600 /opt/lotro/.env`).
  - `bootstrap.sh` gives `/opt/tks` and `/opt/obs` to `deploy` as well.
  - The monitoring step checks `/opt/obs` before it changes anything: it stops when `deploy` cannot
    write to one of its folders or cannot read its `.env`, and names the leg below (#1910). Any new file
    that a root login creates belongs to root: an `scp`, a `cp`, a shell redirect, or a `mv` of an
    edited copy over the old file. An `rsync -a` to a root login without `--chown` keeps the owner
    and group of the source files: by name when the box has that name, by number when it does not.
    Docker also creates a missing short-syntax bind source as a
    root-owned folder. To repair it, copy the current script and run its stack-folder leg
    alone, which gives all three stack folders back to `deploy` (#1623). The last command prints
    nothing once every file belongs to `deploy`:

    ```bash
    scp scripts/hetzner/bootstrap.sh root@<ip>:/root/
    ssh root@<ip> "bash -c 'BOOTSTRAP_SOURCE_ONLY=1 . /root/bootstrap.sh && ensure_stack_directories'"
    ssh root@<ip> 'find /opt/lotro /opt/tks /opt/obs ! -user deploy -o ! -group deploy'
    ```

    Copy the script first: the copy that step 3 of
    [(Re)provisioning a box](#reprovisioning-a-box) left in `/root/` may be older than this leg.
    `scripts/tests/hetzner-bootstrap-stack-dirs.tests.sh` drives the real function against a
    throwaway root, in `pr-verify` and `ci`.
- **The bootstrap Docker leg adopts the box's engine; it does not install one.** The live pair runs
  **Ubuntu's** `docker.io` + `containerd` + `docker-compose-v2`, not Docker's `docker-ce` stack, and
  the two CONFLICT. An unguarded `apt-get install docker-ce containerd.io` on such a box swaps the
  engine: apt removes the running engine, dockerd restarts, and every container on the host goes with
  it, every stack (`/opt/lotro`, `/opt/tks` **and** `/opt/obs`). So `bootstrap.sh` checks for
  `docker` + `docker compose` and installs `docker-ce` only when the box has no engine at all
  (#502). Do not "simplify" that guard away: the engine's vendor does not matter to us, its
  presence does.
- **`denied` on a pull of a public image means a stored login was refused (#1330).** Docker sends
  the login it has stored for a registry even when the image is public. When the registry refuses
  that login (an expired token), Docker does not try again without it. On 2026-11-11 an expired token
  in `deploy`'s Docker config failed the staging rollout with `migrator Error error from registry:
  denied`, and the automatic rollback failed the same way.
  - `deploy.sh` runs every docker call with `DOCKER_CONFIG=/nonexistent` and without
    `DOCKER_AUTH_CONFIG`, so it ignores the logins in the Docker config of the user that runs it. A
    folder that does not exist gives Docker an empty config, and only root can create `/nonexistent`.
  - So every image the stack pulls must be public, ours on ghcr.io included. A private image fails
    every deploy at the pull. After the first push of a new image, check that its package is public.
  - The rest of that Docker config is ignored too: a compose plugin under `~/.docker/cli-plugins`, a
    docker context and proxy settings. Compose must be installed for the whole system (Ubuntu's
    `docker-compose-v2` or Docker's `docker-compose-plugin`, both in
    `/usr/libexec/docker/cli-plugins`). Bootstrap and CD check `docker compose version` the same way,
    with `DOCKER_CONFIG=/nonexistent`, so a box that breaks this fails there first.
  - A credential helper installed on the box is still used, even with no config folder. When `pass`
    is installed, Docker uses `docker-credential-pass` if it is there. When `pass` is not installed,
    Docker uses `docker-credential-secretservice` if it is there. Both come with the
    `golang-docker-credential-helpers` package. A helper that cannot run (a desktop keyring on a
    server) fails every pull with `error getting credentials`. Bootstrap installs none. To check, as
    `deploy`: `command -v pass docker-credential-pass docker-credential-secretservice` must print
    nothing.
  - A docker command you type by hand still reads the stored logins. Put `DOCKER_CONFIG=/nonexistent`
    in front of any hand command that may pull one of our images, for example
    `DOCKER_CONFIG=/nonexistent docker pull ghcr.io/koniecdev/lotrokoniecdev-migrator:<tag>`.
  - Never run `docker logout` as `deploy` to fix this: the other stack on the box may need the login
    stored there.
- **Two segregated networks per box; Caddy is the only shared component (#506).** Our stack lives
  alone on `${project}_default` (`10.60.0.0/24`); the guest TheKittySaver stack lives alone on
  `${project}_tks` (`10.61.0.0/24`), which our `compose.hetzner.yaml` defines and TKS joins as
  `external` (koniecdev/TheKittySaver#295). Caddy sits on both at pinned static IPs (`10.60.0.100` /
  `10.61.0.100`) and is the only container that crosses. This fences off the cross-stack pivot and the
  header spoofing that one shared network allowed (ADR-0034 amendment). Because TKS joins a network
  our stack creates, our stack must deploy first on a new box; the
  [cutover section](#one-time-cutting-a-live-box-over-to-the-two-segregated-networks-506) shows how
  TKS points `LOTRO_NETWORK` at it.
- **Compose service KEYS must still be unique per network.** Compose registers the service key itself
  as a Docker DNS alias on top of `container_name`. When both stacks shared one network, a guest
  service also named `frontend:` collided with ours, and Caddy's `reverse_proxy frontend:8080`
  round-robined into the WRONG stack (2026-07-12 prod incident: lotro-translator.pl served
  uratujkota.pl). Separate networks remove that collision, but the `tks-` prefix on every TKS service
  key stays the rule: Caddy resolves `reverse_proxy tks-frontend:8080` on the `tks` network, and the
  public-hostname aliases must stay unique there. Detection:
  `docker inspect -f '{{range $k,$v := .NetworkSettings.Networks}}{{$v.Aliases}}{{end}}' <ctr>`: no
  alias may appear on two containers of the same network.
- **Docker bypasses ufw for published ports** (it programs iptables directly). Our stacks publish only
  Caddy's 80/443, which ufw allows anyway. The `DOCKER-USER` leg of `bootstrap.sh` drops every other
  published port that arrives on the public interface (#808), so a port published on `0.0.0.0`
  answers on the box and on the bridges but **not from the internet**. A service that really needs a
  new public port needs that leg changed, not just a `ports:` line. The staging box needs the rule
  most: TheKittySaver's CI runner starts Testcontainers there, which publish Postgres, MinIO and Ryuk
  (it deletes containers on a plain TCP command) on `0.0.0.0` at random ports. On a box that predates
  the leg: `scp scripts/hetzner/bootstrap.sh root@<ip>:/root/ && ssh root@<ip>
  'BOOTSTRAP_SOURCE_ONLY=1 bash -c ". /root/bootstrap.sh; ensure_docker_user_firewall"'`, then read it
  back with `iptables -S DOCKER-USER` (four rules: replies, 80, 443, drop) and the same for
  `ip6tables`. Re-running the leg also repairs a chain someone edited by hand, because every pass
  re-applies it. Never publish another service's port "just to debug"; exec into the network instead
  (`docker compose exec caddy wget -qO- http://tms-api:8080/health/live`; the full `/health` also
  needs the `X-LOTRO-Health-Key` header, ADR-0058).
- **sshd config precedence:** sshd honours the *first* occurrence of a keyword, and
  `/etc/ssh/sshd_config.d/` is included at the top in lexical order. Bootstrap's hardening lives in
  `00-hardening.conf` so it wins over cloud-init's `50-cloud-init.conf`: don't rename it to a higher
  number.
- **ACME fails until DNS propagates.** Caddy keeps retrying on its own, so it is not an error to fix.
  Set up DNS before the bring-up.
- **First cold hit after Neon scale-to-zero** wakes the database in a few seconds. Measured on Hetzner
  from 2026-09-26 to 2026-10-11: the auth database in 0.7 s typically and 4.7 s at worst, the
  translation database in 7.7 s at worst. The auth API caps each connection open at 20 s in code. The
  website's login renewal and its OIDC back-channel give up after 30 s per call, and its account
  client after 10 s per attempt (#923). EF's own retries can still keep the auth API working past
  30 s (#1121).
- **The home page's progress count is fast only while the database cleans up `Translations` often**
  (#1924). The count can use a small index alone only after a clean-up (autovacuum). By default PostgreSQL
  starts one after 20% of a table changed. For this table that is about 165,000 rows, and until then the
  count reads more and more of the table. `TranslationConfiguration` therefore sets 0.5%: about 4,200
  changed or deleted rows, or at most about 5,100 new ones, start the next clean-up while the database is
  awake.

  On the box, after the [shell helpers](#shell-helpers-paste-first), the first query shows the last clean-up,
  the last one by hand, and what waits for the next one. The second runs the count: `Buffers` on its first
  line of the plan, hit plus read, is the number of pages (the one under `Planning` does not count).

  ```bash
  read -rs PGPASSWORD && export PGPASSWORD    # neondb_owner's password: Neon console → Connect
  TRANSLATION='host=<direct host> dbname=lotro_translation user=neondb_owner sslmode=require'
  psql_in "$TRANSLATION" -c "SELECT last_autovacuum, autovacuum_count, last_vacuum, n_dead_tup, n_ins_since_vacuum FROM pg_stat_user_tables WHERE schemaname = 'translation' AND relname = 'Translations'"
  psql_in "$TRANSLATION" -c "EXPLAIN (ANALYZE, BUFFERS) SELECT \"Status\", count(*) FROM translation.\"Translations\" WHERE \"RemovedInVersion\" IS NULL GROUP BY \"Status\""
  ```

  Neon's docs say that these counters are lost at every sleep. Ours survive it (checked on staging and
  production on 2026-12-29, where `neon.pgstat_file_size_limit` is 16 MB). A crash or a restore can still
  reset them: then `autovacuum_count` is 0, `last_autovacuum` is empty, and the next clean-up waits until as
  many rows changed again. To run one at once, in the same shell:

  ```bash
  psql_in "$TRANSLATION" -c 'VACUUM (ANALYZE) translation."Translations"'
  ```

  It shows in `last_vacuum`, and `autovacuum_count` stays 0. At the end, `unset PGPASSWORD`.

  Right after a clean-up the count should read fewer than 2,000 pages (measured on a local test table of the
  same size). Changes spread over the whole table, or an import that ends while a clean-up runs, can bring the
  slow read back until the next one.
- **The hash of the players' file comes from memory** (#1941, ADR-0064). Only a rebuild by the API itself changes
  it. So after a change of the stored file from outside, such as a restore of the database, restart the API with
  `docker compose -f compose.hetzner.yaml --env-file .env restart tms-api`. At its start it builds the file again.
  Until then players can get the old file, or the answer that nothing changed.
- **The home page numbers come from memory** (#1954, ADR-0021). The API counts them again in the background
  after every write of its own that changes one: a save, a copy into identical rows, an approval, an import and
  a corrected version number. It also counts after a start, when a players' file is already stored. A write
  from outside the API's process, such as SQL by hand or the step of #1822, does not count again. To count
  after one, open „Wersje gry” as the admin, click „Popraw numer” on any version and then „Zapisz numer”, with
  the number left as it is.

  `Could not count the home page numbers` (a Warning, event 1405) means that the home page shows the last good
  count for now. The API tries again by itself every few seconds, so the Warning repeats until the database
  answers. When it repeats and the database is fine, the count itself is broken.
- **The progress on the catalog's start page, its sums on „Panel” (#372), and the progress filter and sort of the list
  come from memory too** (#1968, #1974, ADR-0021). The API counts it again after an approval, a text import, a catalog import and a start with a stored
  players' file. SQL by hand and the step of #1822 do not count again, and here „Popraw numer” does **not** help: it
  counts only the home page numbers. To count after one, restart `tms-api`, or wait for the next approval or import.

  `Progress of … catalog entries counted in … ms` (Information, event 1407) shows how long each count takes. It took 3
  to 6 seconds on a local database held to a quarter of a CPU. When it takes much longer on production, read "Not
  chosen" in the ADR's amendment of 2026-12-31 first. `Could not count the progress of the catalog entries` (a
  Warning, event 1406) means that these pages use the last good count for now. When no count was good since the start,
  each such page view counts by itself, waits for it and can fail. The API tries again by itself: after a few seconds,
  then after 30 seconds, and then after twice as long each time, up to an hour. An approval or an import counts at
  once. While it fails, a new players' file can wait about 2 minutes for each try.
- **4 GB box + ~9 containers → swap is mandatory, and `bootstrap.sh` provisions it** (#708).
  Hetzner images ship with none, and a box with no swap does not slow down under a memory spike: the
  kernel OOM-kills a container and picks the victim by score, not by importance. The bootstrap's first
  leg lays down a **2 GiB `/swapfile`**, persists it in `/etc/fstab` and sets **`vm.swappiness = 10`**
  (`/etc/sysctl.d/99-swappiness.conf`): an emergency buffer, not a working tier. It is safe on a
  running box: no restart, and every step is guarded, so a re-run changes nothing.
  `scripts/tests/hetzner-bootstrap-swap.tests.sh` drives the real `ensure_swap` against a throwaway
  root with stubbed swap tools, in `pr-verify` and `ci`.

  To apply the leg alone to a box that is already bootstrapped (no full re-bootstrap, no restart):

  ```bash
  scp scripts/hetzner/bootstrap.sh root@<ip>:/root/
  ssh root@<ip> "bash -c 'BOOTSTRAP_SOURCE_ONLY=1 . /root/bootstrap.sh && ensure_swap'"
  ```

  `BOOTSTRAP_SOURCE_ONLY=1` is the script's source seam: it defines the helpers and stops before the
  script touches anything, so you run one function instead of the whole bootstrap. `bash -c` because
  the script needs bash: `. file` alone would run it in whatever login shell root has.

  Verify without a reboot. `swapon -a` reads `/etc/fstab` again, which is what boot does, and
  `findmnt --verify` catches fstab damage that otherwise only shows up at the next boot:

  ```bash
  ssh root@<ip> 'swapon --show; findmnt --verify --fstab; swapoff /swapfile && swapon -a && swapon --show; cat /proc/sys/vm/swappiness'
  ```

  Only run that `swapoff` right after creation, while nothing is paged out (`swapon --show` USED = 0B):
  on a box that is actually using swap, it forces every page back into RAM at once.
- **A new kernel runs only after a reboot, and the boxes reboot themselves at night** (#1327).
  `unattended-upgrades` installs security updates every day around 06:00 UTC, but a kernel, libc or
  Docker update stays on disk until the next boot, so a box nobody reboots runs an old kernel for
  months. `bootstrap.sh` writes `/etc/apt/apt.conf.d/52unattended-reboot`: on a night after an update
  that needs it, **staging reboots at 01:30 UTC and prod at 02:30 UTC** (02:30 and 03:30 Polish time
  in winter, an hour later in summer). Most nights nothing happens. Staging goes first, as an early
  warning, and an hour apart, so the monitoring stack on staging is up while prod reboots. There is
  no default time for that reason: a box without one refuses the bootstrap until `REBOOT_TIME` is
  set, and a re-run keeps the time the box already has.

  Every stack on the box, the guest stack included, is down for about a minute. The containers come
  back on their own (`docker` starts at boot and every container is `unless-stopped`; the migrator is
  not, so a reboot never runs a migration). The morning health ping is the check that prod came back.
  From 5 minutes before the reboot, ssh logins are refused, so a CD run to that box at 01:25-01:30 or
  02:25-02:30 UTC fails at ssh, and one in progress is cut off: do not approve a prod promotion near
  02:30 UTC, nor from 01:00 to 01:30 UTC while the nightly dump runs
  ([Database backups](#database-backups)), and re-run a staging deploy that hit the window. A job of the guest project's CI runner
  on the staging box dies too and needs a re-run. If prod's Hetzner backup window covers 02:30 UTC,
  give prod another time.

  **Bringing a box onto this leg** (both boxes predate it). Reboot by hand first, while you watch: a
  box that already has `/var/run/reboot-required` reboots unattended the night after the leg lands,
  onto a kernel many builds newer. Staging first, then prod after staging checks out:

  ```bash
  ssh root@<ip> 'cat /var/run/reboot-required.pkgs; reboot'
  # a minute later: new kernel, firewall chain, containers, and the smoke test against the box's origins
  ssh root@<ip> 'uname -r; iptables -S DOCKER-USER; systemctl --failed --no-legend; docker ps --format "{{.Names}} {{.Status}}"'
  ```

  Then apply the leg alone (it only writes the file):

  ```bash
  scp scripts/hetzner/bootstrap.sh root@<ip>:/root/
  ssh root@<ip> "bash -c 'BOOTSTRAP_SOURCE_ONLY=1 . /root/bootstrap.sh && REBOOT_TIME=01:30 ensure_unattended_reboot'"   # staging; 02:30 for prod
  ssh root@<ip> 'apt-config dump | grep Automatic-Reboot'
  ```

  `scripts/tests/hetzner-bootstrap-reboot.tests.sh` drives the real `ensure_unattended_reboot` against
  a throwaway file, in `pr-verify` and `ci`.
- **Every log on a box is deleted after 14 days** (#1072, ADR-0084). The logs hold visitors' addresses,
  and the privacy policy promises at most 30 days. So every log goes to the system journal, which
  deletes by age: 14 days, at most 1 GB. The `ensure_log_retention` leg of `bootstrap.sh` moves
  fail2ban's log there, removes rsyslog with its text files, and sets the limit last. The services of
  `compose.hetzner.yaml` log there through `logging: *journald-logging`. A size limit on Docker's
  default driver is not a replacement: it limits size, not age. Three logs stay outside: the `obs-*`
  containers (they hold no visitor's address), the guest stack's containers and the list of
  administrator logins (ADR-0084 §4).

  **CD refuses a box where the leg did not finish**, before it copies any file. Run the leg alone on
  such a box. It restarts journald and fail2ban, no container, and a second run changes nothing:

  ```bash
  scp scripts/hetzner/bootstrap.sh root@<ip>:/root/
  ssh root@<ip> "bash -c 'BOOTSTRAP_SOURCE_ONLY=1 . /root/bootstrap.sh && ensure_log_retention'"
  ```

  journald deletes whole files, and the files from before the leg hold up to a week each. So right
  after the first run, only 8 to 14 days may be left. The files of `deploy` hold up to a month, so all
  lines of the earlier backup runs may be gone.

  Check it, as root:

  ```bash
  journalctl -n +1 -o short-iso                                # the oldest line: 14 days old, at most 15
  journalctl --disk-usage
  fail2ban-client get logtarget; fail2ban-client status         # SYSTEMD-JOURNAL, and the sshd jail
  ls /var/log/syslog*                                          # nothing: rsyslog is gone
  # After the next deploy: `lotro-*` say journald, and Docker keeps no copy of its own.
  docker inspect --format '{{.Name}} {{.HostConfig.LogConfig.Type}}' $(docker ps -q)
  find /var/lib/docker/containers -name 'container-cached.log*'   # nothing
  ```

  Read a log: `docker logs` and `docker compose logs` work as before, also for `deploy`. Everything
  else needs root: `journalctl -u ssh`, `journalctl -k` (the firewall), `journalctl -u fail2ban`,
  `journalctl CONTAINER_NAME=<name>` (it also finds a container that was replaced since). All of Caddy's
  lines have the priority "error", because Caddy writes to stderr.

  journald drops lines above its limit: about 10,000 to 35,000 per 30 seconds for all containers
  together. Dropped lines reach neither `docker logs` nor Loki. `journalctl -t systemd-journald`
  then says `Suppressed … messages from docker.service`.

  **To undo the leg**, first move the services back to another log driver and deploy. Then, as root:
  `rm /etc/systemd/journald.conf.d/50-log-retention.conf /etc/fail2ban/fail2ban.local`,
  `systemctl restart systemd-journald fail2ban` and `apt-get install rsyslog`. Deleted logs do not come
  back, and CD refuses the box while `deploy.yml` checks for the file.

  `scripts/tests/hetzner-bootstrap-log-retention.tests.sh` drives the real leg against a throwaway root
  with stubbed tools, in `pr-verify` and `ci`.
- `.github/workflows/*` pushes need the koniecdev token.
- **auth-api calls Have I Been Pwned when a password is set** (registration, password change, reset;
  ADR-0066). It needs outbound HTTPS to `api.pwnedpasswords.com`. When that call fails, the password is
  accepted unchecked and auth-api logs warning `3300`, `3301`, `3302` or `3303`. A run of those
  warnings means the breach check is off in practice: look at the box's outbound network first.
  Information `2740` means the check works: it refused a password found in a breach.

## History — the Azure era

From M6 (2026-06) until **2026-07-12** the stack ran on **Azure Container Apps** (Terraform, Key
Vault secrets, Log Analytics + Application Insights, scale-to-zero with a scheduled warm window). The
Azure for Students subscription was disabled that day (credits used up, renewal refused) and both
prods went dark. [ADR-0034](../adr/0034-hetzner-vps-instead-of-azure-container-apps.md) records the
move; [`hetzner-migration-plan.md`](hetzner-migration-plan.md) is the executed playbook; epic #486
tracked it. The Terraform root and the Key Vault seeders are kept as a read-only record in
[`azure-graveyard/`](azure-graveyard/README.md), because the ADRs of that era discuss those files
line by line. Nothing in there can run: the subscription is disabled and the Terraform state died with
it.

**Recorded so nobody tries again:** with the subscription disabled, Key Vault serves secret
*metadata* but refuses every *value* read (`az keyvault secret list` works and returns the 8 names;
`az keyvault secret show` → **Forbidden — the subscription associated with this vault has been
disabled**). **No secret value could be recovered.** Every secret on the Hetzner boxes was minted from
scratch (see [Secrets](#secrets)), which is also why the auth DBs needed the
[reseed](#reseed-traps--the-auth-seeder-is-create-if-missing).

Two ADR rulings died with the platform and are marked obsolete by platform: ADR-0027 (the scheduled
warm window; the boxes are always on) and ADR-0029 (the single-active-revision sweep; there are no
revisions). ADR-0025 (DB-free readiness probes) **still applies**: Neon still scales to zero.

## See also

- [`compose.hetzner.yaml`](../../compose.hetzner.yaml) — the deployed stack; the authoritative list of
  what each container reads.
- [`.env.hetzner.example`](../../.env.hetzner.example) — the box env template (every key, placeholder values).
- [`compose.observability.yaml`](../../compose.observability.yaml) / [`.env.observability.example`](../../.env.observability.example)
  — the observability project, which CD deploys in a step of its own, and its env template.
- [`.env.example`](../../.env.example) / [`.env.prod.example`](../../.env.prod.example) — the dev-compose
  and production-parity env templates.
- [`compose.yaml`](../../compose.yaml) / [`compose.prod.yaml`](../../compose.prod.yaml) — the dev and
  production-parity stacks.
- [`scripts/hetzner/`](../../scripts/hetzner/) — `bootstrap.sh` (provision a box) + `deploy.sh` (the
  rollout script CD runs) + `deploy-observability.sh` (the same for the monitoring).
- [ADR-0034](../adr/0034-hetzner-vps-instead-of-azure-container-apps.md) — the Hetzner decision.
- [ADR-0008](../adr/0008-cloud-agnostic-deployment-and-environment-strategy.md) — the provider-neutral
  container contract this runbook puts into practice.
- [ADR-0023](../adr/0023-forward-only-n-1-backward-compatible-migrations.md) / [ADR-0024](../adr/0024-n1-backward-compat-ci-proof.md) — forward-only, N-1 compatible migrations.
