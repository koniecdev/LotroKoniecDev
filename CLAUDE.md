# CLAUDE.md — LotroKoniecDev

> Project memory, **self-contained**: a fresh clone has everything the AI needs, with no
> machine-local config. When a doc in this repo and the code disagree, **the code wins**: read the
> file, use what's there, and fix or flag the stale doc. The **wiki** is the one exception and
> outranks both (see "Source of truth"). A limit in `docs/quality-attributes.md` is a target, not a
> description: when the code misses it, the gap is in the code. The area rule files in
> `.claude/rules/` and `tests/CLAUDE.md` have the same standing as this file (see "Area rule files").

## What this is

A **LOTRO Polish translation platform** on **.NET 10 / C# 14** (`Directory.Build.props` is
authoritative): **two bounded contexts in one repo**, integrating through a file contract:

1. **Patcher** (shipped, **stable**): a CLI that exports English texts from the game's binary DAT
   file (`export`), injects `||`-format Polish translations back (`patch`), and launches the game
   (`launch`). The Avalonia desktop app (M4, ADR-0033) is a GUI over the same Application handlers.
2. **TMS — Translation Management System** (built and deployed): PostgreSQL + Web API + Blazor
   SSR + self-hosted OpenIddict auth. Translators import the CLI export, edit with a review
   workflow, and export `polish.txt` back for patching.

**Architectural identity:** Vertical Slice Architecture, a DDD domain, the Result monad, a
self-hosted OpenIddict sign-in server, Docker Compose and the testing discipline below. **This
repo's own code is the only reference:** a new slice mirrors its nearest sibling here, and nothing
outside the repo is a template (ADR-0002 §4). **NO MEDIATOR, repo-wide (ADR-0001):** in-house
`ICommand`/`IQuery` handlers; the `Mediator`/`MediatR` packages are forbidden. Never add them back.

## Project status — deployed, versions 0.x, first real users

Active development, numbered **0.x**; 1.0 is the release for players (wiki page `Wersje-systemu`,
epic #1346). Since 2026-11-11 an outside translator works on prod, so **prod data cannot be
re-created by hand**. **API/code breaking changes stay free in 0.x** (owner decision, #1344),
because every client ships from this repo and deploys with it: no back-compat shims, no deprecation
windows. A release is a git tag + a GitHub Release on the commit prod runs, and CD builds each
commit once (ADR-0070; runbook → "Releases"). A merge deploys staging only; production is deployed on
request, and the owner approves it in the browser, never through the API (ADR-0091). The desktop app has its own `desktop-vX.Y.Z`
releases, made by "Run workflow" on `desktop-release.yml`. The owner approves each run twice in the
`desktop-release` environment, before the run takes the installer he signed on his own computer
(ADR-0082) and before the publish, only in the browser and never through the API; no workflow starts
on a tag (ADR-0070, 2026-11-16, 2026-12-07, 2026-12-13 and 2026-12-14 amendments; spec 0016). An
installed app installs a desktop release only when the owner's pinned hardware key signed it, and
only one that carries a signature file
(ADR-0080). It installs it at start, with no question, before the main window opens, and the owner
signs a release only after he installed and started it himself (#1679). The one exception is the
**database schema**: migrations follow ADR-0023 (forward-only, N-1 backward-compatible,
expand→backfill→contract) whatever the user count.
Live backlog: `gh issue list`. Where an issue body conflicts with this file, **this file wins**:
align the ticket before coding.

## Architecture — two bounded contexts, one file contract

```
src/
  Patcher/LotroKoniecDev.{Primitives,Domain,Application,Infrastructure,Infrastructure.Windows,Cli} ← PATCHER (stable)
  Player/LotroKoniecDev.DesktopApp{,.Presentation}                                       ← M4 desktop app: x86 exe + cross-platform Avalonia UI (ADR-0033)
  SharedKernel/LotroKoniecDev.SharedKernel                                                ← TMS-side building blocks
  TranslationSystem/LotroKoniecDev.TranslationSystem.{Primitives,Domain,ReadModels,ReadModels.EntityFramework,Projections,Persistence,Contracts,API}
  AuthSystem/LotroKoniecDev.AuthSystem.{API,Domain,Infrastructure,Persistence,Contracts}  ← self-hosted OpenIddict
  Frontend/LotroKoniecDev.Frontend                                                        ← Blazor Static SSR, OIDC RP
  Utilities/LotroKoniecDev.{Hateoas,Hateoas.Abstractions,Logging,Options}
```

**The contexts share a data contract, not code: the `||` translation file.** CLI `export` →
`exported.txt` → TMS import; TMS export → `polish.txt` → CLI `patch`. Each context owns its own
parser/serializer; **golden fixture files + round-trip tests on both sides** guard against format
drift, and the format changes only via ADR. The TMS never references `datexport.dll`/DAT code (it
runs in Linux containers); the patcher never touches the DB (it runs on a Windows gaming box).
Distribution is HTTP, not integration: the CLI launch flow auto-downloads the current translation
file from the TMS API (ETag-cached; M2-20), and the M4 app uses the same download.

### Patcher — stable (shipped & empirically proven)

Strict Clean Architecture; dependency rule: **Cli / Infrastructure → Application → Domain →
Primitives**. **Stable, not frozen** (ADR-0002 amendment, 2026-06-25): the bar for touching the
patcher is high, but refactors, renames and restructuring are allowed when they earn their keep.
**Any change must keep every existing test green without touching its assertions**, and behaviour
proven in `docs/knowledge-base/` must not regress. The DAT/`||` file format changes only via ADR +
updated golden fixtures.

### TMS — vertical slices in the API project

A **new** TMS slice mirrors the nearest existing sibling slice, and "Anatomy of a feature slice"
below gives its shape: a record on the in-house `ICommand`/`IQuery`, a handler whose closed
interface is registered in DI explicitly, and validation and logging inside the handler.

**Domain events: decided, not built yet (owner decision 2026-12-28).** #1917 builds our own small
mechanism, with no MediatR and no event sourcing. After it, a change that has a next step which more
than one place has to remember raises an event (#1918, #1919, #1422). Until #1917 is merged, build no
dispatcher in another ticket.

## Source of truth — the wiki outranks specs, ADRs and code

The GitHub wiki (`koniecdev/LotroKoniecDev.wiki`, cloned **beside** the repo, never inside it) is
where the owner writes down how the product is meant to behave. It is the **highest authority in
the project**: above `docs/specs/`, above `docs/adr/`, above the code. The code-wins rule above
settles a repo doc against the code; it does not outrank the wiki.

**When the wiki and the product disagree, never fix it silently and never "just align the wiki".**
The order is fixed (precedent #726 → #728):

1. **Open a ticket for the inconsistency.** State what the wiki says, what the product does, and
   where each is asserted (file, ADR section, wiki line). Do not decide it yourself: the wiki holds
   business intent and only the owner rules on intent.
2. **The verdict lands in the wiki first.** Until the wiki says it plainly, the question is not
   settled, and nothing downstream may be built on the answer.
3. **Then open a second ticket to bring code, specs and ADRs in line with the corrected wiki,**
   citing the wiki as its authority. An ADR that now contradicts the wiki is amended or superseded;
   it does not win because it was written first.

## Read-first routing (do this BEFORE touching the area)

| You're about to… | Read first |
|---|---|
| Build/change a **TMS slice** | the nearest existing sibling slice in `TranslationSystem.API/Features/…`; no fitting sibling → "Anatomy of a feature slice" below |
| Work a GitHub ticket end-to-end | **`/ticket <number>`** (this file wins over the ticket — see Project status) |
| Triage tickets before working them (premise check, no implementation) | **`/preflight <numbers…>`**: wiki-first READY/CLARIFY/BOUNCE verdict comment + lane per ticket; then `/ticket` per READY one, each in a fresh session |
| Make a PR body, report or comment readable for a non-native reader | **`/b2-english <PR# / comment URL / file>`**; `/ticket` and `/work-ticket` run it on the PR body before `gh pr create` (#1083) |
| Touch the `\|\|` translation file (parser, serializer, a column) | `README.md` → "Translation file format", the rules digest below, ADRs 0039/0042/0043/0047; golden fixtures on both sides; the format changes only via ADR |
| **File** an issue, label one, or title one | `docs/labels.md` *before* `gh issue create`: the five axes, the title convention, the three-signal epic rule, one bug class per ticket and collective tickets. It is shared 1:1 with the maintainer's other repo; a change in one is ported to the other in the same session. `/ticket` step 7 decides first whether a review finding gets a ticket at all |
| Run the backlog autonomously (Loop mode) | **`scripts/claude/start-loop.sh <numbers>` in a plain terminal**, never from a session (#969); **`/backlog <numbers>`** prints that line, `/backlog` after the run reports the roll-up. Manual: `scripts/claude/LOOP.md`; this repo's settings: `docs/claude-loop.md` |
| Merge reviewed PRs | **`/merge-train`**: merges only PRs the owner approved by assigning themselves after the last push, and fixes an approved PR's conflicts itself (ADR-0060) |
| Touch DAT binary parsing / writing / native interop | delegate to the **`dat-format-expert`** agent |
| Re-investigate update behaviour, vnum, translation survival, launch flow | **don't**: empirically settled in `docs/knowledge-base/` (start at its README) |
| Make a non-trivial architectural/modeling decision | skim `docs/adr/`, then **write a new ADR** (`/adr`); anchors: 0001 (no mediator), 0002 (TMS pivot + freeze/unfreeze amendments), 0008 (cloud-agnostic deployment + env strategy), 0009 (browser E2E via Testcontainers + Playwright) |
| Plan a change that touches outages, deploys, lost work, speed, capacity or hosting cost, or that trades one quality for another | `docs/quality-attributes.md`: the limits, and when to ask the owner. When two qualities conflict, the first one wins: security of accounts and personal data; the translators' work and the player's game file; simplicity for one maintainer; speed; uptime; cost. Cost is last, but its limit stays hard. This order is for new choices and reopens no older decision (owner decision 2026-12-29, #1927) |
| Cut a server release, or see what waits for one | **`scripts/release.sh`** (`--list` only shows the changes and the number), run by the owner in a plain terminal, never from a session: runbook → "Releases", ADR-0070, ADR-0091 |
| Deploy/operate the stack, or set env vars per environment | `docs/deployment/runbook.md`: env-var matrix, secret generation, the issuer/redirect/authority/CORS gotchas, bring-up sequence, DB migrations. Ingress: ADR-0034 (Caddy) + **ADR-0041** (no gateway behind it) |
| Add a proxy/gateway, expose a new service, or wire a client to an API path | **ADR-0041**: no API gateway. Clients resolve endpoints by **rel name** (ADR-0040's vocabulary), never by hardcoded path |
| Touch the update lifecycle (GameVersion, import diff, invalidation, distribution, CLI sync) | `docs/specs/0001-game-update-lifecycle-and-translation-invalidation.md` + **ADR-0089**: the version number is the order, never `DetectedAt`; a new version must move forward, and a wrong number is corrected, not re-registered |
| Touch a save, an approve, a fill or anything that reads the Polish text of a row | `docs/specs/0014-translation-review-flow.md` + **ADR-0078**: every save of a new text is a waiting proposal inside the row's aggregate, the row keeps the live text, and every load brings the row with its two proposals (EF auto-includes them, the import's load too). A save names the text it replaces in `If-Match` (ADR-0040 amendment, #1589) |
| Touch update-day behaviour on the client (sentinel, orchestrator, any new DAT write path) | `docs/specs/0012-update-resilience.md` (Tier 0/1 rules as amended 2026-08-17) + **ADR-0047**: every write of a text goes through the per-row source guard; the no-masking invariant has no path exceptions. A font number is no text and has its own rule and step (**ADR-0083**) |
| Touch the game-content catalog (CatalogEntry/TextSlot, Companion zip import, catalog browser, memberships) | `docs/specs/0008-game-content-catalog-layer.md` + **ADR-0086** (`CatalogEntry` is an aggregate with its texts; a DID is unique only with its kind; a read that shows or counts an entry's texts adds `CatalogEntryTexts.OthersIn`, #1895, and leaves out a stored `FoundName`, the name of an item, that has no live row, #374; the zone and the group of a category are worked out on every read by `CatalogCategoryPlaces`, never stored, #1974) + `docs/knowledge-base/lotro-companion-data-model.md` (the verified `key:<FileId>:<GossipId>` join; never join on text). Naming rule: the concept is **never called "entity"** |
| Touch the glossary (an entry, its history, how a term is found, the warning before a save) | `docs/specs/0024-glossary.md` + **ADR-0090**: the entry writes its own history, `EnglishTerm` and `MatchText` store the rule of `GlossaryTermText` (a change of it needs a backfill of both), and a row's terms come only from `TranslationDetailReader` |
| Implement a feature whose business rules are fuzzy | **`/spec`** first (seed → questions → agreed spec in `docs/specs/`) |
| Plan any ticket's fix, or act on a negative claim, a cause outside the repo, or a ticket's own conclusion | the **`ticket-triage`** agent writes the verdict and the plan, then **`/buddy`** with its design challenge, before the verdict is posted, on every ticket (no `/buddy` → its fallback agent): `/ticket` step 2 |
| Review a finished change | the reviewers that `/ticket` step 7 names ("Who reviews each round") on every diff, small ones too, fresh ones per round until the review ends as that block says (no round limit, #1556), then `/code-review` as the second pass; before each round with an Opus reviewer a **`test-gap-hunter`** on the session's model tries one mutant on every changed branch and drafts the missing tests (#1747); the whole suite runs once per commit in a **`gate-runner`** run in its own throwaway worktree, for every round and every push that no green gate report covers yet (`/ticket` steps 7 and 8) |
| Sort review findings, file one, or triage an `audit` ticket | **`/ticket` step 7, the four buckets** (which finding gets a ticket) + **ADR-0067 §8** (what is not a finding) + ADR-0008 §3 (the bar for a startup check) + ADR-0069 (the game launcher is not checked) + `docs/labels.md` → "One bug class per ticket" and "Collective tickets" |
| Understand the backlog / milestones | `gh issue list` + Roadmap below |
| Compare with the Russian sister project | `docs/RUSSIAN_PROJECT_RESEARCH.md` + `docs/knowledge-base/russian-project.md` |

## Area rule files

The rules every session needs are in this file. The explanation and the detail of a rule that
matters only in some folders are in a rule file under `.claude/rules/`, which Claude Code loads
when a session reads a file its `paths:` list matches. `git diff` and `git show` load none. So an
agent or a brief that checks a change reads the rule files below for the folders it touches.

| Rule file | Loads for |
|---|---|
| `.claude/rules/frontend.md` | the website (`src/Frontend/`), its tests, the SSR-purity guard and the smoke script |
| `.claude/rules/auth.md` | the sign-in server (`src/AuthSystem/`), its tests, the Frontend E2E suite (it checks the auth pages' CSP), the SSR-purity guard and the smoke script |
| `.claude/rules/tms.md` | the translation system (`src/TranslationSystem/`, `src/SharedKernel/`) and their tests |
| `.claude/rules/patcher.md` | the patcher and the desktop app (`src/Patcher/`, `src/Player/`), their tests, the installer, the `.bat` wrappers, the desktop release workflow and scripts, and the Windows test workflow |
| `.claude/rules/hypermedia.md` | all code under `src/`, the client-hypermedia guard, the hypermedia, query-option, HTTP-client and discovery tests |
| `.claude/rules/rate-limit-keys.md` | the three web apps, `src/Utilities/`, the env examples, the compose files, the scripts that set the frontend key, the rate-limit and HTTP-client tests |
| `.claude/rules/hybridcache.md` | the website and the translation system, and the discovery tests |
| `.claude/rules/migrations.md` | every `*.Persistence` project (its EF configuration and its migrations), the persistence tests, the migration-safety test and the N-1 proof |
| `.claude/rules/docker-dotnet.md` | every Dockerfile, project, props and targets file, the solution file, `.dockerignore`, `global.json`, `nuget.config`, `.globalconfig`, the local tool manifest, Dependabot and the workflows, the restore-graph guard |
| `.claude/rules/scripts-ci.md` | `scripts/`, `.github/` and the daily report's command on the server (`.docker/observability/report/`) |
| `.claude/rules/testing.md` and `tests/CLAUDE.md` | `tests/` |

A session on a branch cut before these files existed reads them from `origin/main` (`/ticket`
step 6, `/work-ticket` step 5).

## Commands

```bash
# Build — zero-warnings gate: TreatWarningsAsErrors is on repo-wide; any warning IS a failing build
dotnet build LotroKoniecDev.slnx

# Tests — the unfiltered run is the gate before EVERY push (one exception: "Testing philosophy");
# the filtered ones are for iterating only.
# The TMS and auth integration suites and both *.E2E.Tests suites need Docker. Every suite and what
# it needs: tests/CLAUDE.md.
dotnet test                                            # everything runnable on this OS; exits 0 when it all passes
dotnet test tests/LotroKoniecDev.Tests.Unit            # fast, pure unit (must always be green)
dotnet test --filter "FullyQualifiedName~Fragment"     # filter by name

# Run the CLI or the desktop app (Windows; needs LOTRO): .claude/rules/patcher.md

# GitHub tickets
gh issue list --state open                             # backlog; titles follow "M{milestone}-{nn}: Title"
gh issue view <n>                                      # body holds Context / Depends on / Tasks / Acceptance criteria
gh issue develop <n> --checkout                        # create + checkout the linked "{n}-{kebab-title}" branch
gh pr create --fill --body "Closes #<n>"               # PR title mirrors the ticket; body closes it

# Backlog loop — start it in a plain TERMINAL, never from a Claude Code session (#969). Manual: scripts/claude/LOOP.md
scripts/claude/start-loop.sh 123 130 131               # exactly these tickets (the normal use); -j 1 = one at a time; -n 3 = next 3 ready
touch .claude/backlog-loop.lock/stop-after-running     # from the main checkout: finish the running tickets, start no new ones (#1050); Ctrl-C twice within 5 s stops them too (#1547)
scripts/claude/next-ticket.sh                          # print the next READY ticket

# Server release — the owner runs it in a plain TERMINAL; he approves the production deploy in the browser
scripts/release.sh --list                              # what is on main but not released, and the proposed number
scripts/release.sh                                     # wait for CI, ask for production, write the notes, tag, publish

# TMS — EF Core migrations (the write context owns them; --connection works without appsettings or a live DB).
# dotnet-ef is a pinned local tool (dotnet tool restore). No --startup-project: dotnet-ef 10.0.9
# mis-parses it when it equals --project.
dotnet ef migrations add <Name> \
  --project src/TranslationSystem/LotroKoniecDev.TranslationSystem.Persistence \
  --context ApplicationWriteDbContext \
  -- --connection "Host=localhost;Database=lotro_translation;Username=postgres;Password=changeme"

# TMS dev — infra-only compose + three host Kestrels (ADR-0006, amended #190/M6-14)
scripts/up.sh                                          # (up.ps1 on Windows) creates .env from .env.example, then `docker compose up`:
                                                       #   postgres + rabbitmq + migrator + mailpit + aspire; NO app images
docker compose up --build migrator                     # rebuild the migrator image after adding an EF migration
docker compose down                                    # add -v to also drop the postgres volume (fresh DB)
dotnet dev-certs https --trust                         # one-time, so the host Kestrels serve HTTPS
# The apps run on the HOST (hot reload, breakpoints): Rider compound ".run/TMS dev (all hosts)", or each one:
dotnet run --project src/AuthSystem/LotroKoniecDev.AuthSystem.API                 # auth-api → https://localhost:5003
dotnet run --project src/TranslationSystem/LotroKoniecDev.TranslationSystem.API   # tms-api  → https://localhost:5002
dotnet run --project src/Frontend/LotroKoniecDev.Frontend                         # frontend → https://localhost:7017
# aspire :18888 · mailpit :8025

# TMS — production-PARITY stack (compose.prod.yaml; ADR-0008 §4) — separate from the dev compose
scripts/up-prod.sh                                     # (up-prod.ps1) bootstraps .env.prod (generated secrets), the local CA and
                                                       #   certs, maps *.lotro.test to loopback, then up. Args pass through (--build, -d)
docker compose -f compose.prod.yaml --env-file .env.prod --profile local-smtp --profile local-otel up  # + mailpit + aspire (all-local)
docker compose -f compose.prod.yaml --env-file .env.prod down            # add -v to drop prod volumes (fresh DB/keys)
# Browser OIDC login: https://app.lotro.test
```

How the two stacks differ (one OIDC authority on `localhost` in dev; the parity stack runs the
four images behind Caddy with real keys and a local CA): `docs/deployment/runbook.md` → "Bringing
the stack up" and ADR-0006.

## DAT binary format

The SubFile / Fragment / VarLen layout is catalogued in the **`dat-format-expert`** agent (every DAT
parse, serialize or interop change goes through it) and lives in the patcher's Domain parsers; the
empirical findings (chunk patching, survival, vnum) are in `docs/knowledge-base/`. Texts are
SubFiles with FileId high byte `0x25`.

## Translation file format — THE inter-context contract

Format, columns and worked examples: `README.md` → "Translation file format" (the one copy;
`<--DO_NOT_TOUCH!-->` is the argument placeholder). Each context owns its own parser/serializer, and
**golden fixtures + round-trip tests on both sides** pin the contract; results are sorted by FileId
then GossipId for sequential DAT I/O. The rules below stay in force; each ADR holds the reasoning:

- `args_order` / `args_id`: `NULL` or `1-2-3` (1-indexed in the file, 0-indexed internally);
  anything else **rejects the row and is reported** (ADR-0042): a CLI patch warning, a failed TMS
  upload. Whether the positions fit is checked downstream in `Fragment.TryReorderArgRefs`.
- **The line is CARVED, never `Split`** (ADR-0042, #597): `||` inside content and a trailing run of
  `|` are legal; each context's `TranslationLineCarver` scans forward for the id separators and
  backward for the tail (three or four fields, sniffed from the last field). Never reintroduce
  `Split`.
- **Content escape `\`→`\\`, CR→`\r`, LF→`\n`, injective** (ADR-0039): every writer escapes, every
  reader unescapes, via each context's `TranslationLineEscaper`; text held anywhere else is RAW.
- **Content ≤ 32767 UTF-16 code units, bounded by the DAT, not the file** (ADR-0043): refused at
  the TMS API (`SaveTranslatedText.Validator` + a `CHECK` constraint, never a `varchar(n)`
  narrowing), warn-skipped by the patcher before any write (`Fragment.IsWritablePiece`);
  `Fragment.Write` still throws as the last resort.
- **The `<--DO_NOT_TOUCH!-->` count must match the English** (#1437, ADR-0043 amendment): the TMS
  save refuses Polish with a different count than the row's current English (400
  `TranslationEntity.TranslatedText.PlaceholderCountMismatch`, checked in the handler before the
  save permit), an approve refuses it with the same code, because an import can change the English
  after the save (`Translation.Approve`, #1524), and the patcher skips and reports a row whose piece
  count is not the fragment's argument count + 1 (`Fragment.FitsPieceCount`).
  `ParserContractParityTests` keeps the TMS copy of the marker and its count in step with the
  patcher's cut.
- **A character no text of the game uses stays out of the saved Polish and the DAT** (ADR-0043
  amendment of 2026-12-13): a control character other than tab, CR and LF, or U+2028 / U+2029. Every
  path that stores Polish calls `UnsupportedCharacters.RemoveFrom` before its checks, and
  `TranslationProposalText.Create` refuses what is left; the patcher skips and reports such a row
  (`Translation.FindUnsupportedCharacter`). `ParserContractParityTests` keeps the two copies equal.
- **Stale Polish never lands over changed English: an INVARIANT enforced per row at write time**
  (ADR-0047, #659). The 7th column `source_digest` (16 hex of the framed SHA-256 `SourceHash`) must
  match the fragment's English, what the patcher last wrote there (`<file>.ledger`), or one of the
  row's older approved texts that the server lists on the `#older` line after the row (ADR-0047
  amendment, #1728), whatever path writes the DAT; otherwise the row is skipped and reported as
  `source moved`. One accepted exception (owner decision of 2026-12-19): a new English that is
  exactly an older approved Polish of the row, written for the current English, counts as our own
  text. No operator override; a six-column file is not patchable; digest parity is a golden fixture
  pinned on both sides.
- **Changing this format requires an ADR + updated golden fixtures in BOTH contexts.**

## Game update behavior — empirically settled, do not re-test

`docs/knowledge-base/` (README index) holds the proof: the **forum version** is the reliable game
version (DAT vnum 112/3 is dead as a content signal), the launcher patches **chunk-based** so
translations survive updates per SubFile (9 live tests incl. two majors; a modified SubFile reverts
its fragments, and repair is the normal re-patch / the spec-0001 invalidation loop), and the
simplified hash-check → patch → launch flow is validated. Re-investigating any of it is a BOUNCE.

## Project house rules

- **Zero warnings.** `TreatWarningsAsErrors` is repo-wide. Fix it; don't suppress it (a scoped
  `.editorconfig` exception needs a stated reason, like the `Result._value` guarded getter).
- **Errors are values, not exceptions.** Business failures → `Result.Failure(Error)` via
  `DomainErrors.*` factories / `Error.Validation(...)`. Guards (`Ensure`,
  `ArgumentNullException.ThrowIfNull`) are for **programmer** errors only. The API's
  `ExceptionHandlers/` are safety nets, not a control-flow mechanism.
- **A Warning means someone should look (#977).** Log a Warning only for what should never happen
  (a token with no user id, a failed database read) or may be an attack (a wrong password, a reused
  refresh token, a wrong PKCE verifier). A refusal that is the normal result of what the user or an
  admin did, or of time passing (an expired token, a token refused because the account was locked or
  deleted earlier), is Information. Production keeps Information, so nothing is lost; Debug is too
  low, because production drops it. When one log line covers both kinds, it is a Warning. A ticket
  that asks for "a warning" means "a log line": pick the level by this rule.
- **No mediator; slim SRP handlers (ADR-0001), repo-wide.** One use case = one record + one handler
  implementing the in-house `ICommandHandler<,>`/`IQueryHandler<,>`. Consumers inject the closed
  handler interface directly.
- **DI validation is always on (#572).** Every composition root enables `ValidateScopes` +
  `ValidateOnBuild` in ALL environments (`builder.Host.UseDefaultServiceProvider` on the three web
  hosts; the CLI and the desktop app: `.claude/rules/patcher.md`); a new host copies the pattern. It
  validates registered services only, so endpoint integration tests stay the guard for a forgotten
  closed handler registration. In the CLI, Spectre command types are registered `AddScoped` and
  resolved through one process-lifetime scope; a new CLI command follows suit, and a change to that
  graph needs a Windows `export`/`patch`/`launch` smoke.
- **CQRS read/write split, day 1 (ADR-0002 amendment).** Query handlers read POCO `ReadModels`
  through `IApplicationReadDbContext`; command handlers load and mutate aggregates via
  repositories + `IUnitOfWork`. The write model never serves list/search queries; every new
  aggregate ships with its read model + EF configuration in the same change. A query reaches a
  related row (the row a foreign key points at, or the child rows) through a navigation of the read
  model, never through a `Join` on that key (owner decision 2026-12-29, #1921). A subquery on that
  key counts as such a `Join`. This covers a query you write or change; older ones are not swept.
  Detail, and what to do where there is no foreign key: `.claude/rules/tms.md`.
- **TMS ships with auth from day 1.** Endpoints are authorized by default (public ones are
  explicit), and edited rows carry user attribution: each `TranslationProposal` names its author
  and the person who decided it, as `TranslatorId` foreign keys to the translator profile
  (ADR-0004 §2, ADR-0078). Only signed-in people see the game's texts (owner decision 2026-12-29,
  #1955): the translation list, the catalog and any new read of them ask for the translator role,
  because a service token names no person. The players' translation file stays open. An answer of
  the translation API to a caller with no user carries no person's name or id (INV-0.7). The owner
  ruled this for no token and for a refused token such as an expired one (#1543), and a service
  token gets the same answer. A new anonymous endpoint follows the rule.
- **Who checks what: the standard OAuth roles (ADR-0067, #1098).** The website is the client, the
  sign-in server issues the tokens, and the translation API and the account API are resource
  servers. The website checks only what OpenID Connect asks of a client, and the OIDC handler does
  that. The access token is opaque to the website: no check of its shape, signature, size, `exp`
  claim or characters, because the translation API checks every token it receives. A renewal
  answer the website cannot use ends the session cleanly, or counts as temporary (429, 5xx, a
  network error, a timeout). Guards on where our secrets go stay; checks on whether our own server
  told the truth go. Built-in OpenIddict and ASP.NET Core behaviour comes first, and own protocol
  code carries a written reason. **A review finding that asks for a new check of what one of our
  own parts sends, for an answer that part never sends by design (a token of the wrong shape from
  our sign-in server, our own settings already checked at startup), is not a defect of the part
  that receives it.** Sort it as already decided, with a pointer to ADR-0067 §8. If a real path
  makes our part send that answer, file it against that part, with the path. Always still findings
  (ADR-0067 §7): our own part being down, slow or failing (a 5xx, a timeout, a failed save); the
  one clean path for an answer the code cannot use; a guard on where a secret goes (another host,
  plain HTTP, a page, an e-mail, a log line); a resource server's check of a token it receives; and
  input from outside our trust boundary (browser, user, imported files, DAT bytes, the CLI and its
  settings, third-party services), except a check of who made the game launcher (ADR-0069). Least
  privilege between our parts (#1086) is a separate, valid question.
- **Hypermedia links are authorization-aware, not role-branched (ADR-0040).** A link factory
  replays the target endpoint's own policy before it emits a link, so a rel is never advertised to a
  caller who would get 401/403 following it. Never restate a role rule inside a link factory: it
  encodes *state* rules only. A write that changes more rows than its address names gets its own
  endpoint and rel, never a flag on an existing write, and its link sits where the server knows the
  state rule (#1587). The TMS service document (`GET /`) is the one deliberate `AllowAnonymous` hole
  in authorized-by-default; only parameterless entry points belong in it, and id-keyed affordances
  live on the representation that carries the id.
- **No API gateway; the discovery document IS the client contract surface (ADR-0041).** Nothing sits
  in the request path between Caddy, each API's discovery root and the SSR frontend. So **rel names
  are a frozen public contract**: additions are cheap, renames break every client. A client takes
  one root URL per service (from its config; the desktop app's is built in, ADR-0033) and resolves
  everything else by rel (#610 frontend, #611 CLI). A service split does **not** justify a gateway.
- **Validation:** FluentValidation **for commands only**: the command handler injects
  `IValidator<TCommand>` and maps failures to `Result` (never throws). Queries validate inline in
  their handler. Every validator must be registered in DI.
- **Handlers are orchestrators.** Business logic lives in domain/application services; handlers
  validate, delegate, return.
- **No primitive obsession in the domain layer.** Every domain concept that carries a constraint
  or identity is a `ValueObject`, never a raw `string`, `int`, `Guid`, etc. Golden templates:
  `TranslationSystem.Domain/Aggregates/GameVersionAggregate/ValueObjects/LotroNotationVersion.cs`
  (constrained-string VO) and
  `TranslationSystem.Domain/Aggregates/GameVersionAggregate/Entities/GameVersion.cs` (an aggregate
  that models its constrained version concept as a VO; its timestamp and enum stay primitive,
  because they carry no extra invariant).
- **The domain model stays whole until a measured bottleneck says otherwise (owner decision
  2026-11-29, #1600).** A load returns the whole aggregate, meaning everything its rules read, and a
  write goes through the aggregate's own methods. Parts of an aggregate load through the write
  context's model (a value object as a complex type, an owned type or a converted property, a child
  entity through `AutoInclude`), never through an `Include` in a repository method; another aggregate is
  referenced by its id, never by a navigation (ADR-0079). A new shortcut around the aggregate (a
  load that leaves part of an aggregate out, a set-based write that skips its methods) needs a
  bottleneck measured on realistic data, with the numbers in the ticket or ADR that takes it.
  Shortcuts taken before the rule stay (`.claude/rules/tms.md`).
- **EF Core (`TranslationSystem.Persistence`):** Fluent API only (never attributes), `nameof()` for
  column names, `MaxLength`/`Precision`+`Scale` over `HasColumnType`, no needless `IsRequired()`
  (value types & non-null strings are already required), FK property names parametrized with
  `nameof()`. Every database rule (a unique or partial index, a CHECK, a foreign key) is declared
  in the EF configuration, never only in a migration's raw SQL, so the model says what the
  database enforces. Code that answers a broken rule matches it by its name from a `Consts` class,
  as `TranslationProposalConflictExceptionHandler` does (owner decision 2026-11-28, #1384).
- **VO persistence mapping: `ComplexProperty` by default, `OwnsOne` when an index is needed.**
  `ComplexProperty` is the right mapping for a VO (pure value, no identity tracking), but it cannot
  be indexed in EF Core 10 (fixed in EF Core 11). With `OwnsOne`, define `HasColumnName` explicitly
  and put `HasIndex` inside the owned builder. A VO that holds one value and whose column shares an
  index with another column of the row is a plain property with a value converter (`HasConversion`),
  because neither mapping can be a part of such an index (ADR-0079, amendment of 2026-12-24; first
  case: `CatalogEntry`).
- **An id that another system owns is never our primary key (#1425).** That covers the game's
  `FileId`/`GossipId`, the DID in the LOTRO Companion data and any other outside id. It is an
  ordinary column with an index, never the key or a part of it, so their renumbering or a wrong
  guess about their uniqueness changes a column or an index, not our keys. Our tables key on our own
  id, normally a GUIDv7 (`Guid.CreateVersion7()`, wrapped in a typed `<Name>Id` where the domain has
  one). Check their data and decide, before the table ships, whether the outside id's index is
  unique: making it unique later, over live data, is destructive (ADR-0023). `Translation` is the
  template: `TranslationId` is the key, and `(FileId, GossipId)` is a unique index on the owned
  `FragmentKey` (first case: #363). Tables that a library shapes (ASP.NET Identity, OpenIddict, EF's
  migration history) keep the library's keys. The sign-in session keys on a random GUID on
  purpose, because its id is the session key (ADR-0062, `SignInSession.Create`).
- **Migrations are forward-only and N-1 backward-compatible (ADR-0023).** The running app revision
  must survive every migration. Never rely on `Down()` outside local dev. Destructive operations
  (drop/rename a column or table, change a type, add `NOT NULL`, tighten a constraint / unique index
  over existing data) ship as **expand → backfill → contract across ≥ 2 deploys**. A migration with
  an operation that `MigrationSafetyTests` does not know as safe (raw SQL included) carries an
  in-file `// MIGRATION-SAFETY: acknowledged — <reason>` comment with a true reason, or the unit
  tests are red. Migration-touching PRs also run the N-1 proof (ADR-0024). A migration that updates
  rows never asks for a table lock later in the same migration, and no migration makes its lock on a
  table stronger (#1384). A backfill whose repeat can undo a person's choice is started by a person,
  never by a deploy or a start of the app (#1822). Detail: `.claude/rules/migrations.md`.
- **Right-size the design: YAGNI by default.** Before proposing an abstraction, cache, config knob,
  queue, or new infra, check it solves a **real, present** need from the current spec/ticket. Pick
  the simple path and note the trade-off in one line. **YAGNI prices both sides (#1115).** A
  convention every writer must remember is a cost too, and so is a guard or a test that polices it.
  When a ticket asks for a guard around a hand-kept convention, put the mechanism that would remove
  the convention next to it, with rough sizes, and pick the smaller and more readable one (ADR-0038
  §6 amendment).
- **Agent fan-out is budgeted; the code review runs on two models (#1318, #1412, #1786).** Hard cap:
  **max 4 subagents in parallel**, no chained waves by default. Two committed agents have a pinned
  model, both at `xhigh`: `code-reviewer` on **Claude Opus 5.6**, and `code-reviewer-fable`, the
  same reviewer on **Claude Fable 5.2**. The review covers every diff, small ones too, and uses two
  models because each one misses defects the other finds. `/ticket` step 7 ("Who reviews each
  round") is the one copy of who reviews which round, what ends the review and what replaces a
  reviewer that failed. Nothing replaces Fable: without it, the run pushes its branch and stops
  with no PR (#1899). `ticket-triage`, which judges every ticket and writes its plan
  (`/ticket` step 2), is not pinned. It writes the plan in its own fresh context, so the session
  that builds never writes its own plan: it only applies the second `/buddy` run's corrections,
  each checked against its source, and sends them to a triage revision when one needs judgment
  (`/ticket` step 2, #1641). Every ticket's plan also gets the `/buddy` challenge (#1306),
  `/code-review` stays the second pass, and the whole suite runs once per commit, in a
  `gate-runner` run in its own throwaway worktree: for every review round and every push
  whose commit no green gate report covers yet (`/ticket` steps 7 and 8, #1319, #1594, #1748). The
  reviewers run no gate. Nor do they run the full hunt for missing tests: a `test-gap-hunter` does
  that before each round with an Opus reviewer, and from round 2 a missing test for unchanged code
  the reviewer showed right is a Minor test gap the session fixes without a new round (`/ticket`
  step 7, #1747).
  `ticket-triage`, `gate-runner`, `test-gap-hunter`, `dat-format-expert` and `/code-review` follow
  the session's model and effort. A triage that fails gets one retry as a `general-purpose` agent
  (`/ticket` step 2). Never pass `model` or `effort` when you spawn a reviewer or `ticket-triage`,
  except where `/ticket` step 7 says so: either beats the reviewer's pin or replaces the session's
  model and effort that the triage follows. Never run Fable at `max`. Loop-mode worker sessions take
  model and effort from the maintainer's machine-local policy (without it the scripts fall back to
  **effort high**, the `LOOP_EFFORT` default), unless the prompt for that run says otherwise, and
  the triage follows them. This applies to interactive sessions and loop workers alike. If this
  prose and the agent frontmatter disagree, the frontmatter wins.
- **Token discipline.** About half the spend is cache reads (context length × turn count), so the
  levers are fewer turns and shorter contexts. Batch independent tool calls into one message; chain
  dependent shell steps with `&&` when only the final result gates (`build && test` is one call).
  One ticket = one session: `/clear` after the PR, because a second ticket in the same context pays
  for the first one's whole conversation on every turn. Questions to the user belong in `/ticket`'s
  step-2 gate and nowhere later: the prompt cache dies after 1h idle, so deliver on documented
  assumptions and fix from the Ticket report instead. Auto-compaction stays at its ~967k default on
  purpose: never set `autoCompactWindow`, `CLAUDE_CODE_AUTO_COMPACT_WINDOW` or
  `CLAUDE_CODE_DISABLE_1M_CONTEXT`. Past ~500k in `/context`, finish the ticket (a review in
  progress still runs until it ends as `/ticket` step 7 says), report, `/clear`. Pick the model
  before the first prompt: `/model` mid-session is a full cache miss on every model, while
  `/effort` keeps the cache on the current models. Back-to-back sessions reuse only the tool layer
  of the cache, so batch them for focus, not for cache.
- **Frontend is Static SSR, enforced.** No WebAssembly, no SignalR circuit, no per-user server
  state; forms post via `<form method="post" @formname @onsubmit>` (the SSR `@onsubmit` special
  case) or `<EditForm OnValidSubmit>`, never interactive `@on*` handlers, `@rendermode`,
  `StateHasChanged` or `AddInteractive*`.
  **No inline `<script>` either (#670):** the Frontend's CSP sends `script-src 'self'`, so an
  inline script is dead; put the code in a file under `wwwroot` (a nonce in
  `SecurityHeadersMiddleware` if one truly must be inline), never `'unsafe-inline'`. An inline
  handler (`onclick=`) is dead for the same reason.
  **A small script file under `wwwroot` is allowed for an extra the page works without (owner
  decision 2026-12-09, #1683)**: with our file blocked, the page works as before and shows no dead
  control. `js/copy-text.js` is the template.
  `scripts/check-ssr-purity.sh` gates it in both `pr-verify` and `ci`. Interactivity a page depends
  on, or an inline script, is an ADR-first architecture change. A form takes at most 1 MB: a page that needs more
  raises the limit only for itself and for the accounts that need it, never for the whole site. Both APIs
  read a request body of at most 1 MB too: an endpoint that needs more raises it only for itself, and a new
  website client to an API carries `JsonBodyLimitDelegatingHandler`. A page that draws a named form only
  after its data loaded puts `<PostedFormTarget>` in its load-failure branch (#1122); a page whose row
  forms change after a post also redirects after a success, and puts `<PostedFormTarget>` in its loaded
  branch for its own forms the fresh list no longer draws (#1488). A new way to the sign-in server first
  answers Blazor's script with `ScriptNavigation` (#1955). Why: `.claude/rules/frontend.md`.
- **Never touch the request inside a `HybridCache` factory (#825).** Read the cache with
  `DisableUnderlyingData`, make the call in the request on a miss, and `SetAsync` only a good answer
  (`DiscoveryCache` is the template). A factory may compute only from its `state` argument. Why:
  `.claude/rules/hybridcache.md`.
- **Auth Razor Pages: never put a caller-supplied value in an `asp-route-*` attribute (#681,
  #682)**: use a plain HTML-encoded attribute such as a hidden input (`Html.Raw` is a sink too).
  **The auth origin sends its own CSP, so an auth page has no inline `<style>` or script (#693,
  #833)**: styles go in `wwwroot/account.css` or `wwwroot/error-page.css` (a rule that changes a
  shared class for one page goes at the end of `account.css` under that page's body class), page
  script in a file under `wwwroot`, and the frontend keeps `ResponseMode.Query` (OpenIddict's
  form_post page uses an inline script this CSP blocks). **Auth Razor Pages are rate limited by
  default; opting out is the explicit act (#692)**: never replace the group default with a plain
  `RequireRateLimiting` on that group, and a page budget counts POSTs only.
  Mail sent to a caller-typed address gets a second budget keyed by the recipient's inbox, a
  `MailboxKey` built from Identity's normalized form, never the typed text (ADR-0055, ADR-0057); a
  confirmed account's password reset keys on the account id; the permit is the last check before
  the send, never in the dispatch leg. **Every path that resets a password calls
  `ApplicationUser.EndWrongPasswordLock` right before `ResetPasswordAsync` (#1661)**, and never
  clears `LockoutEnd` itself. Detail: `.claude/rules/auth.md`.
- **An anonymous answer that hides whether an address has an account waits for a time floor
  (ADR-0059, #840)**, through `IResponseTimeFloor.HoldAsync`, and every path after the address
  lookup verifies exactly one password hash (a dummy one where there is no real one). A new
  anonymous page or endpoint that looks an account up by a typed address and hides the result joins
  the list in `.claude/rules/auth.md`, with a test in `ResponseTimeFloorEndpointTests`, in the same
  change.
- **A per-address rate limit the frontend can reach is keyed on the visitor, never on the frontend
  container (ADR-0054, #819, #823).** A new per-address policy keys through
  `RateLimitPartitionKeyResolver.KeyFor`, never through `RemoteIpAddress.ToString()`. A new
  outgoing path from the frontend to either API carries `FrontendCallerDelegatingHandler` with that
  API's key, outside any resilience handler. The browser-facing page policies and `register-limit`
  stay on the connection's address on purpose. `FRONTEND_CALLER_KEY` lands on the staging box
  before a change that needs it merges. Which policies use which key:
  `.claude/rules/rate-limit-keys.md`.
- **Every user-visible date is Poland time, never raw UTC (#736).** Static SSR has no reader time
  zone: the container's zone is UTC and the request carries none. A stored instant is converted to
  `Europe/Warsaw` when it is printed (page, e-mail or download file name) through the context's own
  extension (`Frontend.Infrastructure.Formatting.DateTimeOffsetExtensions`,
  `AuthSystem.API.Extensions.DateTimeOffsetExtensions`). A timestamp that stands alone carries the
  words `czasu polskiego`; a sentence that already names the zone uses the unlabelled overload. UTC
  stays the wire and storage format, and the runtime images ship `tzdata`.
- **No client hardcodes an API path, enforced (#610 frontend, #611 CLI).** There is no gateway
  (ADR-0041), so every entry point is resolved by **rel name**, and every id-keyed action follows
  the href the loaded resource advertises. A missing rel is a failure, never a locally composed
  path. An href off the client's configured origin is refused, and no frontend client to either API
  follows a redirect: every frontend client starts on `CreatePrimaryHandler`, and one with its own
  handler switches redirects and cookies off. The website reads the sign-in server's addresses from
  its OIDC discovery document (`SignInServerDiscovery`), never from a `connect/…` path.
  `scripts/check-client-hypermedia.sh` gates it in both `pr-verify` and `ci`. The CLI's download
  resolves from discovery too: the `.endpoint` sidecar is an outage fallback only, a server that does
  not answer never holds the launch (spec 0001 Q5; a file that keeps coming is waited for, 10 minutes
  at most, #1381), its TMS clients never follow a redirect, and the patcher's one allowed shared
  reference is `Utilities/LotroKoniecDev.Hateoas.Abstractions`. Detail:
  `.claude/rules/hypermedia.md` and `.claude/rules/patcher.md`.
- **A client's query options live in one Contracts record (#1478).** Every option a client sends to
  the translation API in the query string is a property of an `<Action>Request` record in
  `TranslationSystem.Contracts`, bound with `[AsParameters]`, and the client builds the address with
  the record's `ToQueryParameters()`. Never `[FromQuery]`, a plain lambda parameter or a hand-read
  `Request.Query`. Detail: `.claude/rules/hypermedia.md`.
- **A .NET major moves only in a PR of our own, never through Dependabot (#1444).** The repo stays
  on .NET 10. A PR that adds a package checks it against the ignore list in
  `.github/dependabot.yml`. The move is one PR that changes the target frameworks, the images, the
  SDK version CI installs, those packages and every `dependabot.yml` entry that waits for it.
  Detail: `.claude/rules/docker-dotnet.md`.
- **Docker restore layers are loud and gated (ADR-0028, amended).** Every Dockerfile that lists
  `.csproj` files must COPY the **full transitive closure** of the projects it restores, and image
  builds run `dotnet build`/`publish` with **`--no-restore`**. A new project must join every
  Dockerfile whose restore graph reaches it. The app images copy only `src/` and the root files
  they name, never `COPY . .`, so a new root file that the build reads joins every Dockerfile too
  (#1793). **The Blazor exception (#414):** never add the flag back to the frontend image's
  `dotnet build`; `publish` keeps it. Detail: `.claude/rules/docker-dotnet.md`.
- **Guard scripts and self-tests.** Every `scripts/check-*` guard exits 2, never passes, on a
  missing folder, a folder with nothing to scan, or a file it cannot read (#1079), and its self-test
  runs first in both workflows; a new guard copies that. Every bash guard runs `export LC_ALL=C`
  (#1162), so a pattern for a space that C#, Razor or Docker reads uses `[^!-~]`, except in a
  pattern that allows a line or ends a scan, which keeps `[[:space:]]` unless nothing valid can stand
  in that place; a guard change is proven on Linux with `LANG=C.UTF-8`. On a PC, run a guard
  or a self-test through `scripts/run-script-checks.sh <paths>` (#1473).
  `scripts/ci/check-stack-files.sh` is the one exception (#1005): it needs Docker itself, so run it
  directly on Linux and macOS. On Windows only CI runs it, and its missing run there neither turns a
  gate red nor holds back the PR. A self-test never shares a
  fixed path, port or container name with another one, and it signals only a process that it knows is
  its own, never a `$PPID` that a background process wrote down (#716). A self-test that
  runs a git command that writes to a repo (`commit`, `merge`, `rebase`, `am`, `fetch`) points
  `GIT_CONFIG_GLOBAL` at a file in its own temp folder that sets `maintenance.auto = false` (#1631). In every bash script under
  `scripts/` (the engine copy `scripts/claude/` is fixed in the engine), check text that is already
  in a variable with a here-string, never by piping it into `grep -q` or another reader that stops
  early (`head`, `grep -m`, `awk '… exit'`); when a command's output can be big, capture it first
  and check the variable (#1365). Why: `.claude/rules/scripts-ci.md`.
- **Required PR checks always report, and decide inside themselves what to run (#791).** Never
  path-filter a required check (`on.paths` / `paths-ignore`), and never put it behind a helper job:
  the required job has no `needs:` and no job-level `if:`, classifies the diff in its own first
  steps, and every later step has no `if:` or exactly `steps.diff.outputs.<verdict> != 'false'`.
  Exactly one job in all workflows carries the required name. A new required check joins
  `scripts/tests/pr-verify-required-check.tests.sh`. Why: `.claude/rules/scripts-ci.md`.
- **CI runs what the diff can break, nothing more (`scripts/ci/classify-changes.sh`).** Its three
  verdicts (`code`, `guards`, `images`) stay independent, and a **build input** never goes in the
  inert list. `ci.yml` (main) never self-skips its .NET steps, because CD triggers on CI success; it
  filters cheap content with `paths-ignore` instead. Detail: `.claude/rules/scripts-ci.md`.
- **`GET / -> 200` never proves the Blazor frontend works.** A `[StreamRendering]` page returns 200
  with its spinner frame before it fetches anything. The sign of a healthy image is the
  **fingerprint**: `@Assets[]` renders `_framework/blazor.web.<hash>.js` only when
  `MapStaticAssets` resolved its manifest. `scripts/smoke.{sh,ps1}` leg 2 asserts that. CD smokes
  the live origins right after the new containers start, because the box has no 0%-traffic
  candidate, and a red smoke rolls the box back (runbook → "There is no blue/green").
- **Git is rebase-based, and GitHub deletes a merged branch.** Bring a feature branch up to date with
  `git rebase main`, never `git merge main`; no merge commits in feature branches, from any tool
  (remote `main` is squash-only). `/merge-train` updates a branch with GitHub's rebase, never falls
  back to a merge, and never merges a branch that holds a merge commit. An approved branch in
  conflict, or one with a merge commit, is the train's own job: it rebases locally, fixes the
  conflict, runs the full gate and pushes with `--force-with-lease`. A rebase keeps the owner's
  approval when its result is exactly the approved code on top of `main`, and so does the train's
  own recorded conflict fix (ADR-0060, amended 2026-09-28 and 2026-10-05). The repository setting
  "Automatically delete head branches" deletes the branch of every merged pull request, ours too
  (owner decision of 2026-12-28, ADR-0060 amendment of 2027-01-02); "Restore branch" on the pull
  request brings it back. **So a missing branch never proves that the work is not in `main`:** look
  for the ticket's pull requests (`/ticket` step 0). Nobody deletes a branch by hand: plain
  `gh pr merge --squash` (never `--delete-branch`), never `git branch -d/-D`, never
  `git push origin --delete`. The local branch stays, and so does a branch with no merged pull
  request. `delete-merged-dependabot-branches.yml` is the safety net for a Dependabot branch the
  setting missed, because Dependabot uses the same branch name again and loses its next pull
  request, with no error, while the old branch exists (#1763). One that this workflow kept or could
  not delete is the one exception to "never by hand" (runbook → "The Dependabot branch sweep").

## Code style (C#) — repo-authoritative

- **Sealed** all types unless there is explicit inheritance.
- **Explicit constructors** in classes; no primary constructors for a `class` (records are fine).
- `var` **only for anonymous types**; explicit types everywhere else.
- **LINQ methods**, never query syntax. **Pattern matching**, except inside a query expression.
- **File-scoped namespaces**, **Allman braces**, no `#region`.
- **Documentation uses `/// <summary>` XML doc comments**, never plain `//` comments, to document a
  type or member. Omit it when the name already explains the intent; keep plain `//` for the
  non-obvious *why* inline in logic.
- **Comments are written in simple English, level B1-B2 (#675).** Short sentences, common words,
  one idea per sentence. No chains of em-dashes, no stacked clauses, no vocabulary a non-native
  reader has to look up. A comment nobody can read on the first pass is a defect, even when every
  word in it is true.
- **A comment explains the *why*, never the *what*.** If the name and the code already say it,
  write nothing: `MarkAsProcessed` does not need "Marks the version as processed". Keep the reason
  and the pointer (`spec 0001`, `ADR-0047`, `#624`); leave the full story to the ADR or the spec,
  and never repeat the same explanation in a doc comment, an inline comment and a document at once.
- **Comments stay short and carry no history (2026-10-23).** As a rough guide, an inline why is
  one or two lines, a member doc up to three sentences, a type doc up to about five. No
  `<summary>` or `<param>` that repeats a name, and no test `<summary>` that repeats the test
  name. No story of how the code got here ("used to", "before #123", "the first attempt"): git,
  the PR and the ADR keep it, and a ticket number stays only as a pointer to the reason. A comment
  that no longer matches the code is a defect, fixed in the same change.
- Code & identifiers in **English**.
- **Log lines use the `[LoggerMessage]` source generator (#1143).** Each one is a
  `private static partial void Log…(ILogger logger, …)` method on a `partial` type, and it sits
  with the private helper methods. Never write a `LoggerMessage.Define` delegate in a static field:
  CA1848 accepts both styles, so the build does not stop it (#1062).
- **Member order: one order for every type, tests included** (golden template:
  `TranslationSystem.Domain/Aggregates/GameVersionAggregate/Entities/GameVersion.cs`). Top to
  bottom: (1) constants, right under the type declaration, (2) fields, (3) properties,
  (4) public/internal methods, (5) the `static` factory method(s) (`Create`), when the type has
  one, (6) constructors (in a domain class: the domain ctor, then the parameterless EF ctor),
  (7) private helper methods. A constant, field or property never sits below a constructor or a
  method. Handlers, services, validators, page models and test classes follow the same order, so
  adding a factory later never moves the constructors. Older code breaks this in many files and is
  not swept (owner decision, 2026-10-09), but no new case is added: a member you add goes in its
  right place even when its neighbours are wrong, and if it joins a group in the wrong place, move
  the whole group. Never copy a wrong placement from the code around it (#1055).

## Anatomy of a feature slice

### Patcher slice (stable — the reference shape; bugfixes & deliberate refactors)

`Application/Features/<Area>/`: `<Action>Command.cs` (sealed record `: ICommand<Result<T>>`) +
`<Action>CommandHandler.cs` (internal sealed, explicit ctor DI) + validator (commands only) +
response record. Wired in `ApplicationDependencyInjection`; the CLI injects the closed interface
and maps failures via `ErrorMapper.MapErrorToExitCode`. Canonical examples: `Features/Patching/`,
`Features/PreflightChecking/`.

### TMS slice (the shape going forward — VSA in the API project)

```
TranslationSystem.API/Features/<Area>/<Action>.cs

internal sealed class <Action> : IEndpoint
{
    internal sealed record Command(…) : ICommand<Result<TResponse>>;          // or Query : IQuery<…>

    internal sealed class Handler : ICommandHandler<Command, Result<TResponse>>
    {
        // explicit ctor DI — command: repositories + IUnitOfWork + IValidator<Command>;
        // query: IApplicationReadDbContext (read models only)
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder) { … } // injects the closed
}                                                                             // handler interface
```

Wire the rest, **all three steps, every time**: (1) explicit DI registration of the closed handler
interface, (2) request/response DTOs in `TranslationSystem.Contracts`, (3) tests: domain/handler
unit tests + an endpoint integration test against real PostgreSQL. There are no pipeline
behaviours: validation and logging (`ILogger<Handler>`) live inside the handler. **Mirror the
nearest existing sibling slice** rather than inventing structure.

## Testing philosophy — repo-authoritative

Per-suite details (inventory, libraries, snapshots, E2E, conventions): `tests/CLAUDE.md`. Detail of
the rules below: `.claude/rules/testing.md`.

- **Black box over the public seam, never the implementation.** Assert observable behaviour:
  inputs in → `Result`/persisted state out. NSubstitute stubs **genuine boundaries**
  (`IDatFileHandler`, `IForumPageFetcher`), never internals you own.
- **`.Received()` policy:** only for side effects invisible in the return value (resource cleanup,
  "destructive op was NOT called on validation failure"). If the return value already proves it,
  `.Received()` is forbidden: a behaviour-preserving refactor must never break a test.
- **Unit tests are pure:** no filesystem, no network, no DB, no order dependence. Real-resource
  verification belongs to integration projects.
- **The whole suite green locally before every push, unconditionally (one narrow exception,
  below).** `dotnet test`, no filter: everything runnable on this OS, and it exits 0 when all of
  that passes. Off Windows the two Windows-only patcher suites (`.Tests.Infrastructure`,
  `.Tests.E2E`) are compiled but not run, and each prints one "not run" line (#816). Never narrow it
  to the touched area, and never run integration only "when the slice ships an endpoint": deciding
  from the diff which suites a change can reach is the mistake, not the shortcut. **One narrow
  exception** (owner decision of 2026-12-15, #1748): a green run also covers a later commit on
  top of it that changes only documentation, by the fixed path list in `/ticket` step 7. A list, not
  a judgement. `pr-verify` runs unit **and** integration on every PR, so a leg you skip locally fails on a runner minutes
  later. A suite that cannot run here is unproven: say which, and do not open the PR. In a ticket
  run a `gate-runner` makes this run (`/ticket` steps 7 and 8, #1594). Between review rounds the
  session runs only quick checks (the build, the test projects the diff touches, the guards, the
  self-tests the diff reaches and the look at a changed page); they are not the gate.
- **A change to what a user sees gets a look at its screenshots before its push** (#1934). Owner
  decision of 2026-12-29: a session that touches the UI takes screenshots in its run, because
  without them it cannot know that nothing is out of line. The details are ours. `/ticket` step 7
  ("The look at a changed page") has the commands that say when it is due, and names the recipes. A
  conflict fix by `/merge-train` follows it too.
- **Edge cases are first-class.** The happy path is the floor. `[Theory]` + `[InlineData]` for the
  unhappy-path/boundary matrix (empty, max, malformed, already-in-state).
- **AAA always; assertions inline in the test method.** DRY the Arrange (builders), never the
  Assert. One reason to fail per test.
- **Tooling: xUnit + Shouldly + NSubstitute** for the framework, assertions and mocks. Naming:
  `MethodName_Scenario_ExpectedResult`. Other tools only for their own job, each listed in
  `tests/CLAUDE.md` → "Framework & Libraries".
- **Snapshots pin shape; they never replace an assert (#571).** Golden fixtures own the `||` file
  contract on both sides (a snapshot must not replace them), plain asserts own behaviour across
  many inputs, and a Verify snapshot owns "did anything about this large payload change" (TMS API
  response bodies, Blazor SSR markup). Deleting an assert because "the snapshot covers it" is
  wrong. `*.verified.*` files are committed and ARE the pinned contract;
  **re-accepting a verified file is a deliberate, reviewed act**: read the diff, then land it in
  the same PR as the change that caused it.
- **The structural house rules are a TEST, not review memory.**
  `tests/LotroKoniecDev.Architecture.Tests.Unit` enforces them over the production assemblies, in
  the normal unit gate. **A new production project must join `ProductionAssemblies.All`** or it
  escapes every rule. Changing a rule is an architecture decision: fix the code, or write the ADR
  first; never weaken the test to green.
- Platform honesty: tests must pass on macOS, Linux AND Windows: `Path.Combine`, never a hardcoded
  `C:\`.
- **TMS test projects follow one naming scheme**, all under `tests/LotroKoniecDev.<name>`: unit,
  integration (never in a Unit project) and E2E suites as `.claude/rules/testing.md` lists them.

## Workflow (the loop that compounds)

1. **Ticket before code.** Work flows from GitHub issues (`M{milestone}-{nn}: Title`, one
   `priority-*` + one `type-*` + any `area-*`; full taxonomy in **`docs/labels.md`**). Run
   **`/ticket <n>`**.
2. **Spec before code.** Anything non-trivial gets `docs/specs/NNNN-*.md` (via `/ticket` or
   `/spec`). Open questions are **extracted for the user, never invented**. Implementation starts
   only at **Status: Agreed**.
3. **Decision before code.** A non-trivial modeling/architecture choice → **`/adr`** first.
4. **Slice, mirror, test, review.** Branch as `/ticket` steps 0 and 5 say.
   Implement by mirroring the nearest sibling slice, add tests, commit and rebase on
   `origin/main`, then run the review gate (`/ticket` step 7: a `test-gap-hunter` before each
   round with an Opus reviewer, the reviewers that step names for each round on every diff, with a
   `gate-runner` report that covers the commit, then `/code-review` as the second pass; before the
   second pass, both security passes (**`/security-review`** and **`/security-review-second`**) for
   anything touching native interop, file protection, auth, or the player path: the desktop app
   and the patcher code it runs, the installer and the desktop release workflow, with the folders
   in `/ticket` step 7).
   **Green build + zero warnings + clean review = "done", not before.**
5. **PR closes the ticket.** Title mirrors the ticket; body contains `Closes #<n>`. Push and open
   the PR without asking (the ticket is the authorization), as the last step, only when every gate
   is green (`/ticket` step 8); **merging is the one step that always needs a separate explicit
   ask.** **A known bug that stays in the code has a ticket before the PR opens, unless an older
   decision accepts it. A small one that is older than the diff becomes a case of a collective
   ticket, whoever can meet it, and a private security finding keeps its own route** (owner decisions
   2026-12-23, #1824, and 2026-12-29, #1942; `/ticket` step 7 sorts them). **No merge with open CodeQL alerts:** the CodeQL check succeeds even when it uploads
   findings, so before any merge (interactive or loop) list
   `gh api "repos/{owner}/{repo}/code-scanning/alerts?ref=refs/pull/<n>/merge&state=open"` and fix
   every alert (dismiss only with a stated reason); `/merge-train` enforces this.
6. **Feed the flywheel.** A reusable correction is persisted: a global rule → **this file**; a real
   decision → a new ADR; an empirical DAT/update finding → `docs/knowledge-base/` (dated). The same
   mistake made twice means a rule is missing.
   - **This file has no size cap.** A new piece goes in only if a session would decide worse
     without it. The rule itself (what a session must or must never do) goes here, in as few words
     as keep its meaning. Its explanation and detail for one area go to that area's rule file (see
     "Area rule files"), and the story of how it came about goes to its ADR or ticket.
   - A change to a rule file's `paths:` list updates its row in the "Area rule files" table in the
     same change. New test text goes to `.claude/rules/testing.md` when it explains a rule, and to
     `tests/CLAUDE.md` when it is a fact about one suite.
   - **An owner ruling that reaches past its own ticket goes into an ADR or this file in the same
     session (2026-10-11).** A ruling that lives only in an issue comment says nothing about how far
     it reaches, so the next session stretches it or misses it (PR #1068, #1023 vs #966, PR #952).
   - **"The owner decides" in a ticket, unless a later owner comment answers it, is a question,
     never a default:** ask it at the `/ticket` step-2 gate, or BLOCK a headless run, and never pick
     the strictest option because "the owner ruled no path out" (PR #1063). One case of a collective
     ticket leaves its list instead (`docs/labels.md`).
   - **Before you follow an acceptance criterion that sets visible behaviour** (a status code, a
     sign-out, a log level, a limit), search the owner's rulings on the same flow:
     `gh issue list --state all --search "\"Owner decision\" <flow words>"`. A conflict
     is CLARIFY, never a silent winner.
   - A lesson too narrow for any of those goes to `.claude/agent-memory/<agent>/`, which is
     **gitignored** (this repo is public). Treat it as a scratchpad: a lesson worth keeping is worth
     promoting to a shared, checkable place from the list above.

### Loop mode — one ticket = one PR, in its own fresh headless process and worktree

Two non-negotiables: **one ticket = one PR** (git hygiene) and **one ticket = one fresh context**
(cost and quality). The full manual, with every outcome and setting, is `scripts/claude/LOOP.md`;
this repo's settings and their reasons are in `docs/claude-loop.md`.

- **`scripts/claude/` is a copy of the maintainer's shared loop engine: never edit it here.** It
  is byte for byte one engine commit, named with its tree id in the stamp
  `scripts/claude-loop.engine`, and `scripts/claude/verify-copy.sh` fails CI when the copy is not
  the tree its stamp names. A loop bug or feature is fixed in the engine and arrives here in
  a sync PR, worked by hand with `/ticket`, never by the loop. A ticket that asks for a hand edit
  inside the copy (a loop fix or feature, not a sync) is mis-scoped: BOUNCE it (`/ticket`) or end
  BLOCKED (`/work-ticket`), and never edit the stamp to make the check pass. What this repo decides for itself is
  `scripts/claude-loop.conf`, a reviewed file like any other.
- **The loop is a script, not a session.** The owner starts the conductor
  (`scripts/claude/backlog-loop.sh`) with `scripts/claude/start-loop.sh` in a plain terminal,
  never from a Claude Code session: a background command there is killed after two hours with no
  cleanup, and a batch runs five hours or more (#969). `/backlog <numbers>` only prints that line,
  and `/backlog` after the run reports the roll-up. It takes the tickets the owner names, or picks
  ready ones (`next-ticket.sh`).
- Each ticket runs in a **fresh headless process** (`work-ticket.sh` → `claude -p "/work-ticket
  <n>"`) inside its **own worktree** `.claude/worktrees/ticket-<n>` cut from `origin/main`, up to
  three at once. The loop adds no limit the maintainer did not ask for: no time limit, ceiling or
  stuck-session watchdog on a run, no review round limit, and no cut on the BLOCKED comment (owner
  decisions 2026-11-22 and 2026-11-24, #1503, #1507, #1556). A finding or a plan that adds one is
  already decided. The session
  does the whole slice (claim check, spec weight, branch, implement, commit, tests, review gate,
  push → PR), ends with a `STATUS: DONE|BLOCKED` block and dies. No LLM context outlives a ticket;
  an orchestrator *session* that collects every ticket's returns is a retired anti-pattern.
- **Only maintainer-written tickets may drive the loop** (this repo is public): `issue-trust.sh`
  refuses any issue whose author *or any commenter* lacks write access, fails closed, and runs in
  front of the session, so naming a ticket cannot bypass it (ADR-0026).
- **The loop stops at the PR (ADR-0060).** Nothing in it merges or assigns. The owner approves a PR
  by **assigning themselves** (GitHub does not let an author approve their own PR), and
  `/merge-train` merges only PRs assigned after their last push, with green required checks and
  zero open CodeQL alerts. No session ever sets the assignee.
- **Never let two tickets share a working copy.** The main checkout is never touched. A ticket
  with an open PR or a worktree is skipped, except a worktree kept after a usage limit, whose
  session the next run resumes (#934). Leftovers of a failed or blocked run are committed (never
  deleted, never stashed) on a `loop-salvage/<n>-<timestamp>` branch. BLOCKED tickets get the
  `loop-blocked` label plus the open questions as an issue comment. Business questions are
  **extracted for the user, never invented**, by the worker and the conductor alike.
- Starting the loop **is** the standing authorization for commit → push → PR, never for a merge. A
  single large change (a whole new module) is **one ticket**; a large diff is fine, two tickets in
  one working copy or one context are not.

## Roadmap (digest — details live as GitHub issues; `gh issue list`)

- **M1 — Patcher: DONE**, empirically proven on live game updates.
- **M2 — TMS backend: DONE** (core loop + update lifecycle, spec 0001; CLI auto-download M2-20).
  **The forum watcher (M2-18 / #85) is cut to post-MVP** (owner decision 2026-06, ADR-0030):
  game-version registration stays manual, like the export→import pipeline. Neither the loop nor a
  contributor works #85 without an explicit owner go-ahead.
- **M3 — Frontend (Blazor Static SSR): DONE.**
- **M6 — Deployment: DONE.** CD over ssh + `docker compose` to a **Hetzner VPS** (Caddy ingress,
  Let's Encrypt TLS) + Neon Postgres, staging on merge + prod on request (ADR-0091; ADRs 0008–0029 for the
  pipeline; **ADR-0034** moved the hosting off Azure). Ops details: `docs/deployment/runbook.md`.
- **LEGAL — GDPR/compliance pack: DONE** (epic #459). Account-takeover hardening continues under
  epic SEC-00 (#691).
- **M7 — Game-content catalog: started** (spec 0008, agreed 2026-07-06; ADR-0086; epic #362, tickets
  #363–#375 and #1895). Catalog entries join the flat rows **by `(FileId, GossipId)` keys, never text**, and
  the lens never changes translations or triggers the artifact. Naming rule: **CatalogEntry, never
  "entity"** (user decision 2026-07-06).
- **M4 — desktop player app (Avalonia, ADR-0033): started** (epic #472). A GUI over the patcher
  handlers + the same TMS auto-download the CLI ships. Every new text is Polish (ADR-0033
  amendment). The MVP is Windows-only, but the framework keeps the Steam Deck/Proton path open (WPF
  would close it).
- **Post-MVP backlog (cut from MVP):** bulk operations, keyboard shortcuts, AI review, Discord
  notifications, public API versioning, crowdsourced game-version reports, per-language roles,
  Companion data auto-fetch from GitHub. **Epic TP-00 (#377)** parks
  the post-M7 productivity/ecosystem pack with its evidence and promotion order (TP-01/TP-10 are
  `/spec`-first).

## Proactive command use

The `/ticket`, `/spec`, `/feature`, `/adr` workflows are model-invocable: reach for
them yourself when the request matches, without waiting for the user to type the slash.

- User references **a ticket number or pastes an issue** → **`/ticket`**.
- User asks **which tickets are worth working / whether they make sense** ("czy te tickety mają
  sens", "co brać najpierw", "przejrzyj backlog zanim zaczniemy") → **`/preflight`** over them:
  verdicts and lanes only, never start implementing from a list.
- User floats a **rough feature idea** with unclear business rules → **`/spec`** first.
- User describes a **concrete new use case** → mirror the nearest sibling slice (**`/feature`
  scaffolds the patcher-style Application slice**; for a TMS slice, mirror the nearest TMS sibling
  and "Anatomy of a feature slice").
- User is **settling an architecture/modeling choice** → **`/adr`** first, then implement.
- **Any ticket's plan**, and any diagnosis resting on a **negative claim** ("not our code"), a
  **cause outside the repo**, or the ticket's own conclusion → **`/buddy`** before acting
  (`/ticket` step 2, on the `ticket-triage` agent's plan); a better design that needs the
  maintainer is a question, never the old design by default.
- Any **DAT binary format work** → the **`dat-format-expert`** agent.
- User says **"kontynuuj pracę w pętli" / "continue the loop" / "work through the backlog" /
  "jazda dalej"** (any keep-grinding-tickets phrasing) → **`/backlog <numbers>`** with the tickets
  the owner names (ask once which ones when none are named: `/backlog` with no arguments only
  reports the last run). It prints the terminal command for the owner to run. NEVER start the loop
  from a session, in the background or not (#969); NEVER grind tickets inline in the current session
  or spawn per-ticket subagents from it; never route to `/loop`.

Don't narrate "I'll run the command": follow the workflow and report results. Never scaffold off a
vague one-liner: if a business rule is unclear, ask once, then proceed.
