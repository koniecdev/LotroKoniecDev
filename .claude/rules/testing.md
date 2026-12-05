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
    `Frontend.Tests.Integration` (the Frontend host in memory, no database; #915).
  - Browser/E2E (Testcontainers + Playwright, ADR-0009; Docker-required, off the PR gate by name):
    `TranslationSystem.E2E.Tests`, `Frontend.E2E.Tests`.
  - The patcher test projects (`Tests.Unit`, `Tests.Infrastructure`, `Tests.E2E`) stay as they
    are; the patcher's cross-platform adapters are tested in `Infrastructure.Tests.Integration`
    (real files, no Docker; ADR-0033).
