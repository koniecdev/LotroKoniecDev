# ADR-0034: Single Hetzner VPS instead of Azure Container Apps

**Status:** Accepted (amended 2026-07-13 — see "Amendment: two segregated networks per box"; and
2026-12-24 — see "Amendment: a page while a deploy restarts the apps")
**Date:** 2026-07-12
**Decision-makers:** Solo maintainer
**Related:** deployment (all of `iac/`, `compose.prod.yaml`, CD workflows), epic #486 (HETZ-01..06:
#487–#492), ADR-0008 (cloud deployment), ADR-0018 (staging), ADR-0023/0024 (migrations), ADR-0027
(warm window — made obsolete), ADR-0029 (revision sweep — made obsolete)

## Context

On 2026-07-12 the Azure for Students subscription hosting BOTH projects (LotroKoniecDev and
TheKittySaver, prod + staging each) was disabled: `ReadOnlyDisabledSubscription` on every CD
write, both prods serving ACA's "Container App is stopped" 404. Cost Management shows EUR 51.36
burned 1–12 July (~EUR 6/day until the ADR-0027 FinOps fixes landed 9 July, ~EUR 1.8/day after —
a week too late). The portal refuses renewal ("You are not eligible to renew Azure for Students")
and offers only Students Starter, which has no credit and no Container Apps. Even if a retry
succeeds, the platform re-dies every year the verification fails.

Code facts that constrain the choice:

- **Nothing stateful lives on Azure.** DBs are Neon (ADR-0023/0024 discipline, PITR, MIGR-04
  snapshots), images are GHCR (built by `cd.yml`), secrets are reproducible
  (`scripts/gen-openiddict-keys.sh`, Neon console, Brevo), DNS is at an external registrar.
  Azure held only compute, Key Vault copies, and Log Analytics telemetry.
- **`compose.prod.yaml` already is a single-node deployment.** It was built (ADR-0008 §4 / M6-07)
  to reproduce the whole cloud topology on one machine: 4 app images + Caddy terminating TLS on
  one origin per app + one-shot migrator + DP keyring volumes. Its only laptop-isms are the local
  CA (`.docker/prod-https/`, `trust-ca-entrypoint.sh`) and an in-compose postgres — both of which
  a real host with real domains makes unnecessary.
- ACA-specific machinery that exists only to fight the platform: KEDA cron warm window +
  mandatory `http_scale_rule` (ADR-0027), single-active-revision sweep (ADR-0029), measured
  43–62 s cold starts with auth's 31 s dominating, LAW daily-quota juggling, the
  "deployed is not running" revision trap.
- CI images are `linux/amd64` only; no multi-arch buildx exists.
- Two projects × (prod + staging) ≈ 16 .NET containers + Caddy. Idle RSS ~150–250 MB each →
  a 4 GB box is a lie waiting to OOM; 8 GB fits comfortably.

## Decision

### 1. One Hetzner VPS hosts everything, split only on real users

A single **CX32 (4 vCPU, 8 GB, amd64, Ubuntu 24.04 LTS, Falkenstein)** — ~EUR 7/month + ~20% for
snapshot backups (verify price at checkout) — runs prod and staging of both projects. That is a
flat ~EUR 8–9/month versus ~EUR 55–180/month of Azure burn, with zero cold starts. The split
trigger is explicit: real player traffic on lotro-translator.pl, not a hypothetical. CX22 (4 GB)
is rejected as the "cheapest" option — see Context; amd64 over ARM (CAX) because the images are
amd64 and multi-arch buildx is pure added surface.

> **Amendment (2026-07-12, bring-up day):** the CX32 in Falkenstein was unavailable at checkout,
> so the fleet is **two CX23 boxes in Nuremberg** instead — `lotro-prod` (167.233.159.221, backups
> on) hosts BOTH prods, `lotro-staging` (91.98.74.228, no backups) hosts BOTH stagings. This
> **splits prod from staging by machine rather than deferring the split to real-user traffic**, and
> each box is 4 GB (CX23), not the 8 GB this section argued for — the "4 GB is a lie waiting to
> OOM" concern from Context now applies per box (~8–9 containers on prod), so the prod box watches
> memory and adds a swapfile if needed (see the runbook). The single-file / two-compose-projects
> design of §2 is unchanged; each box simply runs one project. The boxes run **Ubuntu 26.04 LTS**
> (image availability), not 24.04 — `scripts/hetzner/bootstrap.sh` (HETZ-01) is verified on both.
> Server facts, IPs and the (re)provisioning recipe live in `docs/deployment/runbook.md`.

### 2. `compose.hetzner.yaml` derived from `compose.prod.yaml`, minus the laptop-isms

The Hetzner stack is the parity stack with three deletions and one swap: **delete** the local CA
+ `trust-ca-entrypoint.sh` mounts (Let's Encrypt certs are OS-trusted), **delete** the in-compose
postgres (Neon stays the DB for prod AND staging — self-hosting the DB would trade a managed
PITR story for owning backups), **delete** mailpit/aspire from the critical path (profiles stay
optional), **swap** the Caddyfile to real domains with automatic ACME. `compose.prod.yaml` itself
is untouched — it remains the laptop parity stack. Prod and staging are two compose projects
(`-p lotro-prod` / `-p lotro-staging`) off one file, parametrized by env file + image tag.

### 3. CD becomes ssh + compose; two-stage promotion survives

`cd.yml`'s build→GHCR legs stay. The deploy legs become: ssh as the `deploy` user → migrator
one-shot → `docker compose pull && up -d` → `scripts/smoke.sh` (fingerprint assertion included).
Staging deploys automatically on merge; prod stays behind the same gated GitHub Environment as
today (ADR-0018 flow, new target). Terraform (`iac/`), Key Vault, and the Azure workflow legs are
retired. A deploy is seconds of container restart — acceptable pre-launch; zero-downtime rollouts
are a real-users problem, and ADR-0023's forward-only, N-1-compatible migration discipline stays
binding regardless (the migrator still runs before the new app containers).

> **Amended 2026-12-24 (#1349):** people use the site now, and a deploy takes the website away for
> about 20 seconds. See "Amendment: a page while a deploy restarts the apps".

### 4. Secrets live in git-ignored env files on the server

One `/opt/lotro/.env` per box (`chmod 600`; prod holds the prod secrets, staging the staging
ones — the per-box file is what compose auto-loads and what `COMPOSE_PROJECT_NAME` in it selects),
assembled once from: fresh Neon connection strings, regenerated OpenIddict keys (invalidates
sessions — free pre-launch), Brevo SMTP key and admin seeds from the owner. `.env.hetzner.example`
in-repo documents every variable; the runbook maps each to its source of truth and rotation
command. No vault service replaces Key Vault — for a solo-maintainer box, an 0600 env file plus
the existing GitGuardian/gitleaks gates is the right-sized answer (YAGNI).

### 5. LotroKoniecDev owns the server-level infra; TheKittySaver mounts alongside

Bootstrap script, shared Caddy, and the runbook live in this repo (precedent: the shared Log
Analytics workspace lived only in `iac/azure-law.tf`). TheKittySaver gets its own compose stack,
CD tickets, and a twin ADR in its own repo, deployed to `/opt/tks` behind the same Caddy —
after LOTRO prod is live.

### 6. ADR-0027 and ADR-0029 are obsolete-by-platform

The warm window, `http_scale_rule` rule, and revision sweep solved ACA economics and ACA revision
semantics. On an always-on VPS they have no referent. Their Status lines get an
"obsolete — platform retired by ADR-0034" note (HETZ-06); the daily GH Actions health ping stays
(free, still a useful uptime signal).

## Consequences

### Positive

- Flat ~EUR 8–9/month for everything; no annual credit-eligibility ruleta; no cold starts
  (43–62 s → 0), which also shrinks the auth cold-start × Neon-resume race window.
- The deployment model becomes the thing already proven on a laptop (`compose.prod.yaml`
  exercised the same Dockerfiles, Caddy topology, forwarded headers, DP keyrings).
- Terraform, Key Vault, KEDA, revision management, LAW quotas — all deleted, not maintained.

### Negative / Accepted Trade-offs

- Single point of failure: one box, one region. Accepted pre-launch; the split trigger is §1.
- Self-managed OS security (ufw, fail2ban, unattended-upgrades — HETZ-01) replaces a managed
  platform's patching.
- Deploys cause seconds of downtime (no rolling revisions). Accepted; revisit with real users.
  **Revisited 2026-12-24 (#1349):** the downtime stays, and Caddy shows a page meanwhile (amendment
  below).
- Observability shrinks: no LAW. OTLP endpoint stays configurable; aspire-dashboard remains an
  optional profile. A real telemetry sink is a later, deliberate decision.
- Neon stays a third-party dependency; its free-tier limits (storage cliff ~0.5 GB) are now the
  binding infra constraint.

## Alternatives Considered

### A. Retry/renew Azure for Students

Renewal currently refused; even on success it is a 12-month fuse with an eligibility check at the
end, and the ADR-0027 hackery exists only to make ACA affordable. Rejected as the platform; a
successful retry merely funds a calmer migration.

### B. PaaS free tiers (Fly.io, Railway, Render, Koyeb)

Free tiers are revocable marketing (both projects just experienced exactly that failure mode),
multi-app + custom-domain TLS + one-shot migrators fit awkwardly, and per-app pricing crosses a
VPS within months. Rejected.

### C. ARM (CAX11/21) for the lower price

Requires multi-arch buildx in CI and re-verifying native-dependency behavior for four images to
save ~EUR 2/month. Rejected — wrong side of the effort/price curve.

### D. Coolify/Dokploy on the VPS

A deploy UI would replace the exact compose + ssh mechanics the repo already has proven and
tested. New tool surface, same outcome. Rejected (YAGNI).

### E. Self-hosted postgres in the compose stack

compose.prod.yaml already carries the service, but it would trade Neon's PITR + MIGR-04 snapshot
machinery (ADR-0025) for hand-rolled backups on the same failure domain as the apps. Rejected.

## Implementation Notes

- New: `scripts/hetzner/bootstrap.sh` (no `.ps1` twin — runs on the server, the twins rule
  covers dev machines), `compose.hetzner.yaml`, `.docker/hetzner/Caddyfile`,
  `.env.hetzner.example`, `docs/deployment/runbook.md`
- Changed: `cd.yml`/`deploy.yml` (ssh deploy legs), `docs/deployment/runbook.md` (rewritten),
  `CLAUDE.md` (M6 section), ADR-0027/0029 status lines
- Retired: `iac/` Azure resources, `seed-keyvault.{sh,ps1}`, `infra.yml`, local-CA mounts in the
  Hetzner stack (parity stack keeps them). The Terraform root and the Key Vault seeders are not
  deleted but **entombed** in `docs/deployment/azure-graveyard/` (read-only, never runnable) — the
  `iac/<file>` references throughout ADRs 0013/0016/0017/0019/0020/0027/0029 resolve there
- Execution: epic #486, tickets #487–#492; owner-assisted bring-up is #491;
  plan: `docs/deployment/hetzner-migration-plan.md`

## Amendment: two segregated networks per box — Caddy is the only shared trust boundary (2026-07-13, #506)

§5 put the guest TheKittySaver stack "behind the same Caddy" but never stated the trust boundary
between the two stacks, and the first implementation made them share **one** Docker network
(`lotro-{env}_default`, `10.60.0.0/24`): TKS joined ours as `external` so the shared Caddy could
reach it. That co-tenancy had two consequences the post-migration security review (2026-07-13)
flagged: (1) **cross-stack pivot** — a TKS container sat inside our
`ForwardedHeaders__KnownNetworks__0` and could reach `auth-api:8080` / `tms-api:8080` /
`frontend:8080` directly, bypassing Caddy (and vice versa); (2) **header spoofing** — any container
on the network could set `X-Forwarded-*` and be believed, because trust was scoped to the whole
`/24`, not to the proxy.

The trust boundary is now explicit and enforced by topology: **Caddy is the only component the two
stacks share.** Each box runs two networks — `default` (`10.60.0.0/24`, our stack alone) and `tks`
(`10.61.0.0/24`, `name: ${COMPOSE_PROJECT_NAME}_tks`, the guest stack alone). Caddy is the sole
container on both, pinned to a static IP on each (`10.60.0.100` / `10.61.0.100`); the `TKS_DOMAIN_*`
back-channel aliases move onto the `tks` network. The apps narrow
`ForwardedHeaders__KnownNetworks__0` from the `/24` to Caddy's `10.60.0.100/32`, so a forged
`X-Forwarded-*` from any non-Caddy container is no longer honoured, and no TKS container can address
our apps at all (it is off `10.60.0.0/24` entirely). The static-IP↔KnownNetworks lockstep the
existing subnet comment already mandated now extends to the exact host address.

This is a `compose.hetzner.yaml` + docs change only; `compose.prod.yaml` (the laptop parity stack,
which never co-tenants TKS) is untouched. The guest side is the twin ticket
koniecdev/TheKittySaver#295 (re-point its `external` network from `${project}_default` to
`${project}_tks`); deploying this ADR re-creates the lotro stack with the new topology, so the TKS
stack must be re-pointed and re-upped (`down` + `up -d` in `/opt/tks`) right after the lotro deploy
on each box — see the runbook's bring-up notes.

## Amendment: a page while a deploy restarts the apps (2026-12-24, #1349)

§3 accepted "seconds of container restart" because nobody used the site. Since 2026-11-11 an outside
translator works on prod, so a deploy can now cut off a person in the middle of a save. On 2026-12-02
the owner chose to show a "we are back in a moment" page while the apps restart.

### What a deploy costs

Read from the logs of three prod deploys:

| Prod deploy | Website with no container | First good answer |
|---|---|---|
| 2026-12-12 | 16.0 s | about 21 s |
| 2026-12-15 | 17.0 s | about 26 s |
| 2026-12-20 | 16.7 s | about 24 s |

`up -d` removes all three apps first and starts the website last. In those 16 seconds it runs the
migrator a second time (about 4 s), then waits for the health check of the sign-in server (5.5 s) and
of the translation API (5.5 s).

### Decision

- **Caddy answers for an app that does not.** `handle_errors` in the Caddyfile gives a browser a short
  Polish page on the website's and on the sign-in server's address. The page keeps Caddy's 502, so
  every monitor sees what it saw before. An error page that an app sent itself passes through.
- **The page is text inside the Caddyfile**, not a file beside it. A file would need a new mount, a new
  line in the deploy's copy step and one in the rollback.
- **It never refreshes by itself, and the website's page has no link to refresh.** Both would load the
  page again without the text the translator just sent. The browser's own refresh sends it again.
- **Its words must hold outside a deploy too.** Caddy cannot tell a deploy from an outage, and a switch
  that `deploy.sh` turns on and off could stay on.
- **Failed calls stay in the log.** One `handle_errors` moves the "app did not answer" lines of every
  site on that Caddy to a level its default log drops, so the Caddyfile adds a second, named log. It
  keeps every error Caddy raises itself, so a refused telemetry push (401) now leaves a line too. A
  line holds the site, the path and the visitor's address, without the query and the headers. The
  journal deletes it after 14 days like every other line (ADR-0084).

### Limits

- No page while Caddy itself is recreated: nothing answers then.
- No page from an app that accepts the connection and never answers. The browser keeps loading, as
  before.
- A new or changed page shows from the next deploy on, because `deploy.sh` reloads Caddy after the apps
  have restarted.
- The translation API keeps the empty 502: no person opens it in a browser.

### Options compared

- **Keep the empty error page and write a new reason.** Rejected: 20 seconds of an error with no words
  is the problem itself.
- **Blue/green: start a second set of the apps, switch Caddy, stop the old set.** It would remove the
  downtime. The ticket and older comments said that a 4 GB box cannot hold it, but nobody has measured
  that, and the numbers we have do not show it (ADR-0050: 2.1 GiB free on prod in August 2026; three
  more apps take about 450–750 MB by this ADR's own figures). The cost is a new rollout: the website and
  both APIs would have to switch at the same moment, because an API change may break the older website
  in 0.x. The owner chose the page. If the downtime itself becomes a problem, this is the option to
  open again, and it starts with a measurement of the memory.
- **Let Caddy hold the request until the app is back.** For a page view it is worse: the tab loads for
  20 seconds and says nothing. For a save it would work: in a test, a 30 kB form waited until the app
  was back and arrived once. It goes past the owner's decision, and it can be added later.
- **Make the restart shorter.** A shorter health-check interval during the start, and no second
  migrator run, could save several seconds. Not measured on a server, and the page is needed either
  way, so it is a change of its own.

## References

- Epic #486; tickets #487 (bootstrap), #488 (compose+Caddy), #489 (secrets), #490 (CD),
  #491 (bring-up + DNS), #492 (Azure retirement)
- ADR-0008 (cloud-agnostic deployment — its §4 parity stack is what made this migration cheap),
  ADR-0018, ADR-0023, ADR-0024, ADR-0025, ADR-0027, ADR-0029
- `docs/deployment/runbook.md` — env-var matrix the Hetzner stack must reproduce
- Hetzner cloud pricing: https://www.hetzner.com/cloud/
