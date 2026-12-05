---
paths:
  - "tests/**"
---

# Testing — detail of the rules

The rules are in the root `CLAUDE.md` → "Testing philosophy". Facts about one suite (what it needs,
how to run it, its libraries) are in `tests/CLAUDE.md`. This file holds the detail of the rules.

- **Other test tools** are used only for their own job, each listed with where it is used in
  `tests/CLAUDE.md` → "Framework & Libraries": for example NetArchTest.Rules for architecture
  rules, Verify.Xunit for snapshots, bUnit for components, Avalonia.Headless for the desktop app's
  windows, FakeTimeProvider for timers no substitute can fire, Testcontainers and Playwright for
  real databases and the E2E stacks.
- **Snapshots (#571).** Plain asserts own behaviour across many inputs, and a Verify snapshot owns
  "did anything about this large payload change" (TMS API response bodies, Blazor SSR markup).
  `*.received.*` is git-ignored scratch. One shared scrubber set
  (`tests/Shared/VerifyModuleInitializer.cs`) keeps runs deterministic; a snapshot that churns is
  worse than none.
- **Architecture tests.** `tests/LotroKoniecDev.Architecture.Tests.Unit` enforces, over assembly
  IL and in the normal unit gate: the patcher dependency rule, no-mediator (ADR-0001), patcher/TMS
  isolation, the Frontend's contracts-only reach, the persistence direction, the CQRS split and the
  sealed / `internal`-handler / commands-only-validator conventions. A self-test fails until a new
  production project joins `ProductionAssemblies.All`.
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
