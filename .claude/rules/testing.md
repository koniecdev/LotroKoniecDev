---
paths:
  - "tests/**"
---

# Testing — detail of the rules

The rules are in the root `CLAUDE.md` → "Testing philosophy". Facts about one suite (what it needs,
how to run it, its libraries, the snapshot tools and the architecture tests) are in
`tests/CLAUDE.md`. This file holds the detail of the rules that `tests/CLAUDE.md` does not.

- **TMS test project names**, all under `tests/LotroKoniecDev.<name>`:
  - Unit (pure): `TranslationSystem.Domain.Tests.Unit`, `TranslationSystem.API.Tests.Unit`,
    `AuthSystem.API.Tests.Unit`, `SharedKernel.Tests.Unit`, `Logging.Tests.Unit`,
    `Frontend.Tests.Unit`.
  - Integration (real PostgreSQL or a booted host, never in a Unit project):
    `TranslationSystem.API.Tests.Integration`, `AuthSystem.API.Tests.Integration`,
    `Frontend.Tests.Integration` (the Frontend host in memory or on a free local port, no database; #915).
  - Browser/E2E (Testcontainers + Playwright, ADR-0009; Docker-required, off the PR gate by name):
    `TranslationSystem.E2E.Tests`, `Frontend.E2E.Tests`.
  - The patcher test projects (`Tests.Unit`, `Tests.Infrastructure`, `Tests.E2E`) stay as they
    are; the patcher's cross-platform adapters are tested in `Infrastructure.Tests.Integration`
    (real files, no Docker; ADR-0033).
- **Why a green whole-suite run also covers a later commit that changes only documentation** (owner
  decision of 2026-12-15, #1748; the check is in `/ticket` step 7): no `dotnet test` project
  reads a file under `docs/` or `.claude/`, or a `*.md` file outside `src/` and `tests/`, so a
  second run shows nothing that the quick checks (the build and the guards) do not show. (The
  signing self-test copies `THIRD-PARTY-NOTICES.md`, but it runs only in the desktop release
  workflow, never in a gate run.) The list is not the inert list of
  `scripts/ci/classify-changes.sh`: that one also holds scripts and Dockerfiles, and the E2E suites
  use some of them (`scripts/init-postgres.sh`). Never widen it to scripts, workflows, Dockerfiles
  or compose files, and never use the classifier for this check.
