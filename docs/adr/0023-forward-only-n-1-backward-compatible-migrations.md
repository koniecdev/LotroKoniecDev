# ADR-0023: Migration safety — forward-only, N-1 backward-compatible, expand → backfill → contract

**Status:** Accepted (amended 2026-11-16, #1378: a branch restore puts the auth database back; amended
2026-12-24, #1430: a .NET test replaces the text gate of §4; amended 2026-12-26, #1822: a backfill step
that a person starts)
**Date:** 2026-07-05
**Decision-makers:** Solo maintainer
**Related:** ADR-0012 (CD pipeline — the §4 migration gate, the §5 shared-schema smoke window,
code-only rollback; its §4 wording is amended alongside this ADR), ADR-0008 (§6 pre-deploy
migration job; its §5 "no backup topology" sentence is superseded alongside this ADR), ADR-0014 +
ADR-0018 (Neon prod / staging — the PITR + branching recovery substrate), ADR-0002 (pre-release
"breaking changes are free" — scoped by this ADR to the product level), epic #335 (MIGR-00),
tickets #336–#340 (MIGR-01…05), audit 0001 finding C4, `docs/deployment/runbook.md`, the
`CLAUDE.md` "Migrations" house rule (added with this ADR, ticket #337 / MIGR-02).

## Context

The zero-downtime rollout bakes in a schema contract that no document states. The deploy order is
fixed by `deploy.yml`:

- **The schema commits first.** The step `Run migrations (gate — rollout blocked unless this
  succeeds)` (`deploy.yml:162`) pins the migrator job to the tested `:sha`, starts it, and polls
  the ACA execution to `Succeeded` before any API rolls (ADR-0012 §4).
- **The previous revision then serves on the new schema.** The health-gated rollout (ADR-0012 §5
  amendment) creates each candidate at 0% traffic; throughout the smoke window the **previous**
  app revision serves 100% of production traffic against the freshly-migrated schema.
- **Rollback moves code, never schema.** `Roll back on failure` (`deploy.yml:352`) restores
  traffic to the previous revision and deactivates the candidate. There is no schema-down path
  anywhere in the pipeline.

So in two windows — every deploy's smoke phase, and the end state of any failed deploy after the
gate — the **N-1 revision runs on the N schema by design**. If a migration is destructive or
backward-incompatible, "roll back on failure" does not return to safety; it returns to an outage:
old code against a schema it cannot read, with `replica_retry_limit = 1`
(`iac/migrator-job.tf:8`) and no automated recovery (audit 0001 C4).

The migrator mechanics are execution-safe but semantics-blind: `scripts/apply-migrations.sh` runs
two self-contained EF bundles under `set -e` (line 19), idempotently via each context's
`__EFMigrationsHistory`. The gate proves a migration **ran**; a valid-but-destructive
`DropColumn` passes it without comment.

Meanwhile the contract is written nowhere and guarded nowhere:

- ADR-0012 §4 closes with "Forward-only (ADR-0008 §6; snapshot before applying in a real
  environment)" — but ADR-0008 §6 only defines the pre-deploy bundle job, not any forward-only /
  compatibility discipline, and **nothing takes a snapshot** (`runbook.md:610-613` and
  `target-requirements.md:38` repeat the same aspirational advice).
- `CLAUDE.md` has no migrations rule, so neither a human contributor nor the **autonomous backlog
  loop** is bound to the invariant the rollout depends on.
- Integration tests run new code × new schema (same commit) — the N-1 window is never exercised.

One tension needs resolving explicitly: ADR-0002 makes breaking changes free (pre-release, zero
users). That freedom is **product-level** — contracts, data semantics, no deprecation windows. It
does not extend to the rollout machinery: even at zero users, a backward-incompatible migration
converts an auto-recovering failed deploy into a broken environment needing manual DB surgery.

What actually exists as a recovery substrate: prod and staging each run on **Neon** (ADR-0014,
ADR-0018), which provides history retention (point-in-time restore) and instant branching —
currently undocumented and unverified in this repo.

## Decision

### 1. Migrations are forward-only; `Down()` never runs in shared environments

Recovery from a bad migration is **roll-forward** (a new migration) or **database restore**
(Decision 5) — never `Down()` / `dotnet ef database update <previous>` against staging or prod.
`Down()` methods stay in the codebase for local dev iteration only (rewinding a WIP migration on
a throwaway DB). Reasons: down paths are untested against real data, lossy by construction for
exactly the operations that matter (the inverse of `AddColumn` is `DropColumn`), and the pipeline
has no down executor anyway — `deploy.yml:352` moves traffic, never schema.

### 2. Every migration is N-1 backward-compatible — the running revision must survive it

The invariant each migration must satisfy: the **currently-deployed app revision keeps working
against the schema as it stands after the migration** — every query, command and EF model binding
the N-1 code can issue still succeeds. This is not a new constraint; it is what the rollout
already assumes in the two Context windows. This ADR merely makes it binding. Scope: prod and
staging (the environments the pipeline rolls). Local dev databases are throwaway
(`docker compose down -v`) and exempt.

### 3. Destructive changes ship as expand → backfill → contract, across ≥ 2 deploys

Destructive = anything the N-1 model cannot survive, or that can fail on live data:

- dropping a column or table the previous revision still maps;
- renaming a column or table (data survives; the N-1 model still queries the old name);
- changing a column type;
- adding `NOT NULL` to an existing column (the old code does not write it);
- tightening a constraint, or adding a unique index over existing data (the apply itself can
  fail on duplicates, and the still-serving old code can keep writing violations).

The recipe:

1. **Expand** (deploy 1): add the new shape additively — nullable column, new table — with code
   that writes both shapes and reads either.
2. **Backfill**: populate the new shape (inside the migration for small data sets; an idempotent
   follow-up step for large ones).
3. **Contract** (deploy 2+): once no serving revision touches the old shape, drop or tighten it.
   The contract migration is N-1-safe by construction — revision N-1 at that point is the expand
   release, which already stopped depending on the old shape — and it carries the Decision 4
   acknowledgment marker, since the gate will (correctly) flag its DDL.

### 4. Enforcement is a CI text gate (MIGR-03) with an in-file acknowledgment escape hatch

> **Amended by #1430 (2026-12-24):** a .NET test that reads the operations of every migration
> replaces the text gate and both its scripts. The in-file comment stays, and it now needs a reason.
> See the amendment at the end.

- `scripts/check-migration-safety.sh` (+ `.ps1` twin; ticket #338) — the schema analog of
  `check-ssr-purity.sh`: a pure text scan over **newly added** migration files
  (`**/Migrations/*.cs`, excluding `*.Designer.cs` and `*ModelSnapshot.cs`) that fails the build
  when an `Up(...)` body contains a destructive operation
  (`DropColumn|DropTable|RenameColumn|RenameTable|DropIndex|AlterColumn` — exact matrix in #338).
  A **text scan, not a DDL-level linter**: it needs no SDK, so it drops into the exact slot
  ssr-purity occupies in both `ci.yml` (line 37 analog) and `pr-verify.yml` (line 98 analog, with
  the `force_build` self-trigger regex at line 63 extended) — before `setup-dotnet`. Accuracy is
  proportional: EF-generated migrations spell these operations literally. Squawk over
  `dotnet ef migrations script` is the recorded upgrade path if the regex proves too coarse.
- **Escape hatch** — defined precisely here so #338 implements without re-deciding: a line
  comment **inside the flagged migration file** containing the token
  `MIGRATION-SAFETY: acknowledged`, followed by free text naming the reason (which
  expand/contract step this is, or why the destruction is safe — e.g. the table never shipped).
  A flagged file carrying the token passes. In-file beats a PR label: it lands in the diff, the
  blame and the squashed history next to the DDL it excuses, and it works identically in local
  runs and the `.ps1` twin with no GitHub API.

### 5. The recovery net is restore, not rollback

- The real safety valve for a logically-bad or data-corrupting migration that already committed
  is **restoring the database**: Neon PITR / branch-restore. MIGR-01 (#336) verifies it, records
  the actual retention windows for the prod and staging projects, and writes the runbook
  "Recover from a bad migration" procedure. Until #336 lands, the net is ambient and unverified —
  the state this ADR stops papering over.
- MIGR-04 (#339, post-mvp) later wires a pre-migration restore point (a Neon branch) into
  `deploy.yml` immediately before the gate step. Ruled here, answering #339's guard question:
  the snapshot leg is **best-effort, never mandatory** — an unconfigured or failing snapshot API
  skips cleanly (visible in the run summary) rather than blocking the deploy, because Neon's
  ambient PITR already covers the window and a hard dependency on an external snapshot API buys
  availability risk before it buys safety. Revisit only if a real incident shows PITR alone was
  insufficient.
- MIGR-05 (#340, post-mvp) is the eventual automated proof: the previous release's suite against
  the HEAD schema.

### 6. The rule binds humans and the autonomous loop via `CLAUDE.md`

A terse **Migrations** house rule lands in `CLAUDE.md` (this ticket) linking this ADR — the same
mechanism that makes every other repo-wide discipline binding on human contributors and the
backlog loop alike. The stale wording is corrected at its sources: ADR-0012 §4 and ADR-0008 §5/§6
receive dated amendment notes pointing here and at the real mechanisms (MIGR-01 procedure,
MIGR-04 snapshot). The runbook's equivalent aspirational lines are rewritten by #336 together
with the recovery procedure, not here.

## Consequences

### Positive

- The invariant the pipeline silently depends on is named, owned, and — via #338 — mechanically
  enforced for humans and the autonomous loop alike.
- The rollback story becomes coherent: restoring traffic is guaranteed to land on working code,
  because the schema beneath it is contractually compatible.
- Destructive changes become deliberate two-step events with an audit trail (the in-file marker)
  instead of accidents that pass a green gate.
- Recovery gains a named, verifiable substrate (Neon PITR + runbook procedure + optional
  pre-migration branch) instead of an aspirational parenthetical.
- Expand → backfill → contract is the industry-standard discipline; it scales past zero users
  unchanged.

### Negative / Accepted Trade-offs

- Destructive cleanups take ≥ 2 deploys — slower schema housekeeping; pre-release, that ceremony
  is occasionally strictly unnecessary (ADR-0002). Mitigated: the escape hatch costs one comment
  line.
- A text-scan gate is approximate. False positives (e.g. dropping a table introduced in the same
  PR) are acknowledged away rather than auto-detected; false negatives (destructive raw
  `migrationBuilder.Sql("…")`) pass silently until the Squawk upgrade path is taken. *(Closed
  2026-12-24 by #1430: raw SQL needs the comment. See the amendment at the end.)*
- `Down()` methods become permanently dead code for shared environments (still generated, never
  executed there).
- Until MIGR-05 lands, N-1 compatibility is asserted by rule + lint, not proven by a test.
  Accepted: post-mvp, proportional to zero users. *(Closed 2026-07-05: ADR-0024 / #340 adds the
  executable proof — the previous release's integration suites against the HEAD schema, on every
  migration-touching PR.)*
- Nothing restores data automatically — the net is a documented manual procedure. Accepted at
  this scale.

## Alternatives Considered

### A. Forward-only + N-1 contract + expand/backfill/contract + text gate + restore net (this ADR)

Chosen. Matches what the pipeline already does mechanically; adds the missing written contract,
the enforcement, and a verified recovery path.

### B. Down-migrations as the production rollback path

Rejected. `Down()` is untested against real data, destroys data by construction for the exact
operations that motivate rollback, would need its own gated executor in `deploy.yml`, and inverts
the expand/contract model the health-gated rollout already assumes.

### C. No contract — lean on ADR-0002's "breaking changes are free"

Rejected. That freedom is product-level. The shared-schema windows are pipeline-level: without
N-1 compatibility, a failed smoke turns from "traffic restored, incident over" into "previous
revision broken on the new schema" — at any user count.

### D. Squawk (DDL-level lint over `dotnet ef migrations script`) as the gate, now

Rejected for now. More accurate (real DDL), but it needs the .NET SDK and script generation in
CI, so it cannot sit in the cheap pre-`setup-dotnet` slot the ssr-purity pattern occupies.
Disproportionate while EF-generated migrations state the flagged operations literally. Recorded
as the upgrade path in #338.

### E. PR-label escape hatch (`migration-reviewed`) instead of the in-file marker

Rejected. A label is invisible to local runs and the `.ps1` twin, requires the GitHub API in the
scanner, and evaporates from history at squash-merge; the in-file marker rides the diff, the
blame and both scanners for free.

### F. Mandatory pre-migration snapshot on every deploy, now

Rejected. Neon's ambient PITR already covers the window at zero users; a hard deploy dependency
on an external snapshot API adds availability risk before it adds safety. MIGR-04 wires the
snapshot best-effort, post-mvp (Decision 5).

## Implementation Notes

- **New:** this ADR; the `CLAUDE.md` "Migrations" house rule (both ticket #337 / MIGR-02).
- **Amended alongside (same ticket):** ADR-0012 §4 — dated amendment replacing the aspirational
  "(ADR-0008 §6; snapshot before applying in a real environment)" with pointers here and to
  MIGR-01/MIGR-04; ADR-0008 §6 — dated note that the discipline later ADRs cite it for lives
  here; ADR-0008 §5 — the "No HA/backup topology is committed now" sentence superseded by
  ADR-0014/ADR-0018 (Neon) + MIGR-01.
- **Enforcement (ticket #338, not here):** `scripts/check-migration-safety.{sh,ps1}`; wiring into
  `ci.yml` + `pr-verify.yml` mirroring ssr-purity's placement (`ci.yml:37`, `pr-verify.yml:98`,
  `force_build` regex `pr-verify.yml:63`); pass/fail/acknowledged fixtures.
- **Recovery (tickets #336 / #339 / #340, not here):** runbook "Recover from a bad migration" +
  recorded retention windows; best-effort deploy-time snapshot; N-1 CI proof. The same
  aspirational wording in `runbook.md:610-613`, `runbook.md:487-488` and
  `target-requirements.md:38` is superseded in meaning by this ADR and rewritten when #336/#339
  land.
- **Unchanged:** `scripts/apply-migrations.sh`, `Dockerfile.migrator.prod`,
  `iac/migrator-job.tf`, the `deploy.yml` gate and rollback steps — the mechanics already
  implement this model; this ADR writes down the contract they assume. No code change; no build
  impact.

## References

- Epic #335 (MIGR-00) + tickets #336 (MIGR-01), #338 (MIGR-03), #339 (MIGR-04), #340 (MIGR-05)
- ADR-0012 — continuous deployment pipeline (§4 gate, §5 smoke window + code-only rollback)
- ADR-0008 — cloud-agnostic deployment (§6 pre-deploy migration job; §5 backup posture)
- ADR-0014 / ADR-0018 — Neon production / staging projects (PITR + branching substrate)
- ADR-0002 — pre-release, zero users (the product-level freedom this ADR scopes)
- `docs/audits/0001-infrastructure-audit.md` — finding C4 (forward-only on the only live DB,
  no snapshot, no rollback)
- `.github/workflows/deploy.yml` (`:162` migration gate, `:352` traffic-only rollback),
  `scripts/apply-migrations.sh`, `iac/migrator-job.tf`
- `scripts/check-ssr-purity.sh` + `ci.yml:37` / `pr-verify.yml:63,98` — the enforced-gate pattern
  #338 mirrors
- EF Core docs — migrations in production (bundles; down-migrations as a dev-time tool)
- Squawk — <https://github.com/sbdchd/squawk> (the recorded DDL-level upgrade path)

## Amendment (2026-11-16, #1378): a branch restore puts the auth database back

A branch restore rewinds every database on the branch, `lotro_auth` included. A rewound auth
database undoes every account change made since the restore point, and the privacy policy promises
that a restore never brings a deleted account back. So the runbook procedure for §5 saves auth before
the restore and puts it back afterwards:

- When no auth migration is to blame and nothing suggests that the bad release's code damaged
  account rows, it restores a dump of the auth schema taken just before the restore, in one
  transaction, so auth is exactly as it was. The previous release runs on that newer
  auth schema, which §2 guarantees.
- When an auth migration is to blame, or that is not clear, it keeps the rewound auth database and
  copies back, from an export taken just before the restore, every account whose deletion date or
  security stamp moved, and it ends every session. Accounts erased after the restore point are
  erased again by auth-api's finalizer when it starts, and tms-api waits until that is done.
- On both paths every erasure message goes to the translation system again, because its database
  was rewound too.

This changes only how a restore is carried out. Decision 5 (restore, never rollback; the snapshot is
best effort) and Alternative F stand.

## Amendment (2026-12-24, #1430): a .NET test replaces the text gate

The text gate of §4 had a list of six risky calls and let every other call pass. A unique index, a
new constraint or key, an index rename, a required column with no default and raw SQL all went
through on an existing table. A longer list would still miss the next call nobody thought of.

The owner chose a test that turns the list around (#1430). It replaces the two scripts, their
self-test and their steps in `ci.yml` and `pr-verify.yml`:

- **It reads operations, not text.** `MigrationSafetyTests` (`LotroKoniecDev.Architecture.Tests.Unit`)
  creates every migration of both write contexts and walks the operations its `Up()` builds. An
  operation that is not on the safe list needs the comment, one that did not exist when the test was
  written included.
- **Safe with no comment:** a new schema; a new table with everything inside `CreateTable`; a new
  column that is nullable or has a default, is not computed and has no annotation; an index that is
  not unique; and a column, index, constraint or key on a table that the same migration creates. Any
  annotation on a new column asks for the comment, because it can change the SQL in a way the
  operation does not show. A generated `tsvector` column looks like a plain nullable one.
- **The way through stays the same:** `// MIGRATION-SAFETY: acknowledged — <reason>` on a line of its
  own in the migration file lets the whole migration through. The reason must start on that line.
- **Every migration is checked on every run**, not only new ones, so a risky step added to a merged
  migration with no comment is caught too. Seven merged migrations got the comment for this. That is
  one way through, with no list of exceptions to keep.
- **A new project cannot escape by accident.** Every `.cs` file in a `Migrations` folder under `src/`,
  in its subfolders too, except the Designer and snapshot files, is embedded in the test assembly and
  compared with the migrations it loaded. A migration in a project the test does not know fails. Only
  one that is also outside a `Migrations` folder stays unseen.

These pass on purpose, although they have a cost:

- **A plain index on an existing table.** It blocks writes while it builds. It blocks reads too when
  the same migration adds a column to that table first, because that lock stays until the migration
  commits. So on a big table the index gets a migration of its own. On a text column it fails when a
  row holds a very long text, and that stops the deploy. When no row does, the index is built, and
  from then on a save of such a text fails, in the older release too.
- **A default that is computed for each row**, such as `gen_random_uuid()`. It rewrites the table.
- **A foreign key from a new table to an old one.** It locks the old table for a moment. After a
  rollback, the key can stop the older release from deleting a row that the new table points at.
- **SQL text typed inside an argument**, such as `type:`, `defaultValueSql:` or `filter:`. The test
  does not read it.
- **A step behind a condition of its own inside `Up()`**, such as an environment variable. The test
  sees only the operations that `Up()` builds in the test run, with PostgreSQL as the provider.

What it costs: the answer comes after the build, in the unit tests, and no longer in seconds.

**Alternatives.** §4 and Alternative D compared the text gate only with Squawk, never with a test like
this one.

- *A text scan with a list of safe calls.* It also stops the forgotten call, but it still reads text,
  and two scripts must stay the same.
- *Squawk over the generated SQL.* It is the only one that would judge raw SQL and the SQL text typed
  inside an argument. It adds an outside tool and a step that generates the SQL. It stays a later
  option.
- *A fixed list of old migrations inside the test.* It works, but it is a second way through and a
  list that must never grow.

ADR-0024 and ADR-0026 still name the old gate. They describe the time they were written in, and stay
as they are.

## Amendment (2026-12-26, #1822): a backfill step that a person starts

§3 allows "an idempotent follow-up step" for a large backfill. It does not say where such a step lives or who
starts it. #1822 is the first one that a person starts: about 59,700 old rows get the status of #1421.

- **A step whose repeat can undo a person's choice is a start word of the API image.** A person starts it
  after a green deploy (`docker compose run … tms-api mark-nothing-to-translate`), and no release runs it by
  itself. From #1422 on, the admin can take this status off by hand, and a step that runs at every start or
  every deploy would put it back each time.
- **Every other follow-up step is a check in every run**, as in ADR-0065 §5. That form needs nobody to
  remember it, so it comes first.
- **The step writes through the aggregate**, in pages that commit on their own, and it is safe to start again.
  It starts no web server and no background worker, so ADR-0021 §5 (one API per box) still holds beside a
  running one. A first argument that .NET would ignore, such as a mistyped word, is refused, because it would
  start a second web server.
- **It is a plain service, not a command with a handler** (ADR-0001). Every command handler injects the
  validator of its command, and a step with no input has nothing to validate. No endpoint and no message starts
  it either, only `Program.cs`.

**Alternatives.**

- *Every import checks all rows with no Polish.* It is smaller, and it repairs itself after a rollback. But
  each game update would undo the admin's choice of #1422, and the wiki (`Mechanizm-diff`) says that a text
  that did not change is left alone.
- *A check at every start of the API, or a step of the deploy after its smoke test.* The same harm, and a full
  read of the table each time.
- *A migration.* It runs once, so it cannot give the status back after the rollback statement of #1421. It also
  needs the rule a second time, in SQL.
- *An admin endpoint.* A permanent address, link name and page for two or three runs.
- *A raw list of ids first, then the rows by id.* About twice as fast in a prototype of both (15 against 36
  seconds for 776,646 local rows). That is no bottleneck for a step that runs two or three times, and it goes around the
  aggregate (`CLAUDE.md`, "The domain model stays whole").
