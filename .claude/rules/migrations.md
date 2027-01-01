---
paths:
  - "src/**/*.Persistence/**"
  - "tests/**/Persistence/**"
  - "tests/LotroKoniecDev.Architecture.Tests.Unit/**/*Migration*"
  - "scripts/**/n1-compat*"
  - ".github/workflows/n1-compat.yml"
---

# Migrations — detail

The rule is in the root `CLAUDE.md` → "Migrations are forward-only and N-1 backward-compatible"
(ADR-0023).

- Why: the deploy gate commits the schema **before** traffic moves, and rollback reverts code,
  never schema, so the running app revision must survive every migration. Recovery is roll-forward
  or a Neon restore (PITR or the MIGR-04 pre-migration snapshot branch; runbook).
- **Which operations need the `// MIGRATION-SAFETY: acknowledged — <reason>` comment**
  (`MigrationSafetyTests`, ADR-0023 §4 amendment of 2026-12-24). The test reads the operations of
  every migration's `Up()`, merged ones too, and every operation it does not know as safe needs the
  comment. The comment has a line of its own, the reason starts on that line, and one comment covers
  the whole file. Safe with no comment:
  - a new schema, and a new table with everything inside `CreateTable`;
  - a new column that is nullable or has a default, is not computed and has no annotation;
  - a plain (not unique) index;
  - a column, index, constraint or key on a table that the same migration creates.
- **These pass with no comment, but they have a cost, so check them by eye** (the ADR has the
  detail): a plain index blocks writes while it builds (reads too, when the same migration adds a
  column to that table first, so on a big table give the index a migration of its own), and refuses
  very long text; a default computed for each row rewrites the table; a foreign key from a new table
  locks the old one for a moment, and can stop an older release from deleting a row it points at.
  SQL typed inside an argument (`type:`, `defaultValueSql:`, `filter:`) is not read at all, and
  neither is a step that an `if` of its own in `Up()` leaves out of the test run.
- A migration file stays in the `Migrations` folder of its project and is named `<id>.cs`. A `.cs`
  file that is not a migration, a Designer file or a snapshot does not belong there. The test compares
  the files with the migrations it loaded, and fails when one has no match.
- The fast check after a new migration:

  ```bash
  dotnet test tests/LotroKoniecDev.Architecture.Tests.Unit --filter "FullyQualifiedName~MigrationSafetyTests"
  ```

- The N-1 proof runs the previous release's integration suites against the HEAD schema
  (`n1-compat.yml` / `scripts/n1-compat.sh`, ADR-0024). The factories' seam is
  `N1_COMPAT_SCHEMA_SCRIPTS_DIR`, inert in normal test runs (`tests/CLAUDE.md` → "N-1 schema seam").
- **Row locks before table locks (#1384, a test pins it).** A migration that updates rows never asks
  for a table lock (`ADD CONSTRAINT`, `CREATE INDEX`, `ALTER COLUMN`) later in the same migration: a
  save of the running release that waits for one of those rows then deadlocks with it. Put such a
  step in a migration of its own, which holds no row lock.
- **A change over the proposals and the rows (#1345, tests pin it).** Every save, approve and reject writes
  `TranslationProposals` first and `Translations` second, and a list reads the rows first. So a column on each table
  takes two migrations, and a key between them starts with
  `LOCK TABLE translation."TranslationProposals" IN SHARE ROW EXCLUSIVE MODE`.
- **Never a stronger lock on the same table (#1384, a test pins this too).** An `ADD COLUMN` (which
  takes the strongest lock) comes before a foreign key that points at that table (which takes a
  weaker one first), or a transaction of the running release that read the table and then writes
  deadlocks with it.
- **A backfill whose repeat can undo a person's choice is a step that a person starts**, never one that a
  release runs by itself: a start word of the API image, read by `StartArguments` (#1822; ADR-0023, amendment
  of 2026-12-26). Any other backfill outside a migration is a check in every run (ADR-0065 §5).
