---
paths:
  - "src/**/Migrations/**"
  - "scripts/**/check-migration-safety*"
  - "scripts/**/n1-compat*"
  - ".github/workflows/n1-compat.yml"
---

# Migrations — detail

The rule is in the root `CLAUDE.md` → "Migrations are forward-only and N-1 backward-compatible"
(ADR-0023).

- Why: the deploy gate commits the schema **before** traffic moves, and rollback reverts code,
  never schema, so the running app revision must survive every migration. Recovery is roll-forward
  or a Neon restore (PITR or the MIGR-04 pre-migration snapshot branch; runbook).
- Destructive operations are: drop or rename a column or table, change a type, add `NOT NULL`,
  tighten a constraint or a unique index over existing data. The `MIGRATION-SAFETY: acknowledged —
  <reason>` comment is checked by the CI gate (#338 / MIGR-03, `scripts/check-migration-safety.sh`).
- The N-1 proof runs the previous release's integration suites against the HEAD schema
  (`n1-compat.yml` / `scripts/n1-compat.sh`, ADR-0024). The factories' seam is
  `N1_COMPAT_SCHEMA_SCRIPTS_DIR`, inert in normal test runs (`tests/CLAUDE.md` → "N-1 schema seam").
- **Row locks before table locks (#1384, a test pins it).** A migration that updates rows never asks
  for a table lock (`ADD CONSTRAINT`, `CREATE INDEX`, `ALTER COLUMN`) later in the same migration: a
  save of the running release that waits for one of those rows then deadlocks with it. Put such a
  step in a migration of its own, which holds no row lock.
- **Never a stronger lock on the same table (#1384, a test pins this too).** An `ADD COLUMN` (which
  takes the strongest lock) comes before a foreign key that points at that table (which takes a
  weaker one first), or a transaction of the running release that read the table and then writes
  deadlocks with it.
