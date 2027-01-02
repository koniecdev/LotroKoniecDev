# LOTRO Polish Translation Platform

<img src="docs/assets/branding/mofin-logo.png" alt="Polskie LOTRO logo: a golden quill inside a golden ring" width="120" />

> An end-to-end platform that lets a community translate **The Lord of the Rings Online** into
> Polish: a web-based **Translation Management System** for the editorial workflow, plus a
> game-patching **CLI** that injects the approved translation back into the game.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![C# 14](https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white)
![Blazor SSR](https://img.shields.io/badge/Blazor-Static%20SSR-5C2D91?logo=blazor&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-EF%20Core-4169E1?logo=postgresql&logoColor=white)
![OpenIddict](https://img.shields.io/badge/Auth-OpenIddict%20OIDC-FF6F00)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)
![Caddy](https://img.shields.io/badge/Ingress-Caddy%20%2B%20Let's%20Encrypt-1F88C0?logo=caddy&logoColor=white)
![Hetzner](https://img.shields.io/badge/Hosting-Hetzner%20VPS-D50C2D?logo=hetzner&logoColor=white)

**🔗 Live:** https://lotro-translator.pl &nbsp;·&nbsp; **Staging:** https://staging.lotro-translator.pl

**💬 Community:** the [LOTRO po polsku](https://discord.gg/sncXwa64Ex) Discord server, in Polish:
help with the patcher, reports of bad translations, and agreeing on terms.

<a href="https://discord.gg/sncXwa64Ex"><img src="docs/assets/branding/mofin-discord-banner.png" alt="Tłumacz LOTRO razem z nami. Dołącz do Discorda!" width="600" /></a>

Logo and banner: MoFin (all rights reserved, used with permission)

---

## Overview

The Lord of the Rings Online has no official Polish localization. Historically, the only way to play
in Polish was to hand-edit the game's **binary `DAT` files** — fragile, solitary work that is easy to
corrupt and breaks on every game patch. This project turns that into a proper, collaborative pipeline.

It is built as **two cooperating products** that share a single versioned file contract — not code:

1. **Translation Management System (TMS)** — a web platform where translators import the game's
   English texts, translate them with a review/approval workflow, and the system publishes a
   ready-to-apply translation file. *(Sections below, top.)*
2. **Patcher** — a command-line tool that exports the English texts from the game, downloads the
   approved Polish file from the TMS, injects it back into the `DAT`, and launches the game.
   *(Section at the bottom.)*

> **Under the hood:** a from-scratch, production-deployed **.NET 10** system built on Domain-Driven
> Design, Vertical Slice Architecture, CQRS, a Result-monad error model, a self-hosted OAuth2/OIDC
> server, Blazor static SSR, reverse-engineered binary-format handling, and a containerized
> CI/CD pipeline that deploys itself. Architecture notes are in each section and in
> [`docs/`](docs/).

### How it works — the core loop

```mermaid
flowchart LR
    DAT[("LOTRO<br/>DAT files")]
    CLI["Desktop App/CLI<br/>(export · patch · launch)"]
    TMS["TMS Web API<br/>+ PostgreSQL"]
    PORTAL["Blazor SSR<br/>translator portal"]

    DAT -- "1 · export English texts" --> CLI
    CLI -- "2 · exported.txt → import" --> TMS
    TMS --- PORTAL
    PORTAL -- "3 · translate · review · approve" --> TMS
    TMS -- "4 · publish polish.txt" --> CLI
    CLI -- "5 · inject Polish + launch game" --> DAT
```

When the game updates, the new English export is re-imported: texts whose English source changed are
automatically **invalidated** (flagged *needs review*) and **excluded** from the published file until
a translator re-approves them — so the game never shows a stale Polish line for changed content.

---

## Translation Management System (TMS)

The web application at the heart of the project — where the human translation work happens.

### What a translator can do

- **Import** a version-bound game export (`exported.txt`). The import runs a **diff** against the
  existing catalog and reports what changed: *added / English-changed / invalidated / removed /
  unchanged*, plus the rows that were our own Polish coming back from a patched game file.
- **Browse, search and filter** the whole catalog — by English or Polish text, FileId or GossipId, and by status
  (*untranslated · draft · approved · needs review · nothing to translate*) — with pagination.
- **Translate** in a **side-by-side editor**: read-only English on the left, the Polish translation
  on the right. A save is refused when the Polish does not keep every `<--DO_NOT_TOUCH!-->` argument
  placeholder of the English, so dynamic values like player names or item counts are never broken.
- **Review & approve** (single rows or a bulk selection): approving a translation publishes it into
  the distributed file; changed English re-opens a row for review.
- **Track game versions**: the catalog is bound to a LOTRO version; admins register versions
  manually *(automatic detection from the official forum is deferred until after MVP)*.
- **Export / download** the approved `polish.txt` in one click — the same artifact the Patcher CLI
  pulls automatically (served with `ETag`/`304` caching).
- See a **progress dashboard**, behind **authentication with roles** (translator / admin); a public
  landing-page snapshot exposes the aggregate counters anonymously.

### Architecture & engineering

| Area | Choice |
|---|---|
| **Language / runtime** | .NET 10, C# 14, ASP.NET Core Minimal APIs |
| **Application architecture** | **Vertical Slice Architecture** — one feature = endpoint + command/query + handler; **no MediatR** (a small in-house messaging abstraction instead — [ADR-0001](docs/adr)) |
| **Domain** | **DDD** aggregates + value objects (no primitive obsession); business failures are **values, not exceptions** (a `Result`/`Error` monad) |
| **Persistence** | **PostgreSQL** + EF Core (Fluent API only); **CQRS** read/write split — queries read POCO read-models, commands mutate aggregates via repositories + unit of work |
| **Authentication** | self-hosted **OpenIddict** authorization server (OAuth2 / OIDC, authorization-code + PKCE, refresh tokens, JWKS); the API is a JWT-bearer resource server; translators are provisioned lazily on first authenticated request |
| **Frontend** | **Blazor static SSR** (no WebAssembly, no SignalR circuit) as an **OIDC relying party** with silent token refresh; a **HATEOAS**-driven UI where the server's link relations decide which actions a user sees |
| **Bounded contexts** | TMS and Patcher integrate **only** through the versioned `\|\|` translation-file contract — round-trip-tested against golden fixtures on both sides, so the format can never drift unnoticed |
| **Observability & ops** | Serilog + OpenTelemetry; **Docker Compose** behind a **Caddy** reverse proxy (automatic Let's Encrypt TLS); **GitHub Actions** CI/CD that ships signed, provenance-attested images to a **Hetzner VPS** over ssh, with a gated **staging → production** promotion ([ADR-0034](docs/adr/0034-hetzner-vps-instead-of-azure-container-apps.md)) |
| **Quality gates** | zero-warning builds (`TreatWarningsAsErrors`), ADR-driven decisions, spec-first features, secret scanning (pre-commit gitleaks + CI + GitGuardian), and a layered test suite (unit · integration on real PostgreSQL · Playwright browser E2E) |

### Repository layout

```
src/
  TranslationSystem/   TMS — Primitives · Domain · ReadModels · Projections · Persistence · Contracts · API
  AuthSystem/          self-hosted OpenIddict + ASP.NET Identity authorization server
  Frontend/            Blazor static-SSR translator portal (OIDC relying party)
  SharedKernel/        Result/Maybe monads, building blocks, in-house messaging abstraction
  Patcher/             game-side CLI — Cli · Application · Domain · Infrastructure (+ .Windows) · Primitives
  Utilities/           small shared helpers: HATEOAS links, logging, options
tests/                 Unit · Integration (real PostgreSQL) · E2E (CLI + Playwright browser)
docs/                  API · domain · invariants · ADRs · specs · deployment runbook · knowledge base
```

### Run the TMS locally (dev)

The dev loop is **infrastructure in Docker + the three apps on the host** (fast hot-reload, no image
rebuilds):

```bash
scripts/up.sh                     # boots Postgres + RabbitMQ + migrator + Mailpit + Aspire dashboard
                                  #   (Windows: scripts/up.ps1)
dotnet dev-certs https --trust    # one-time, so the host serves trusted HTTPS

# then start the three apps (Rider compound ".run/TMS dev (all hosts)", or individually):
dotnet run --project src/AuthSystem/LotroKoniecDev.AuthSystem.API                # https://localhost:5003
dotnet run --project src/TranslationSystem/LotroKoniecDev.TranslationSystem.API  # https://localhost:5002
dotnet run --project src/Frontend/LotroKoniecDev.Frontend                        # https://localhost:7017
```

```bash
dotnet build LotroKoniecDev.slnx   # zero-warning build gate
dotnet test                        # everything runnable on this OS; exits 0 when it all passes
```

The TMS and auth integration suites and both `*.E2E.Tests` suites need a running Docker daemon;
`tests/CLAUDE.md` lists every suite and what it needs.

Full operator procedure (environment-variable matrix, secret generation, bring-up sequence, DB
migrations) lives in [`docs/deployment/runbook.md`](docs/deployment/runbook.md). A separate
production-parity stack runs via `scripts/up-prod.sh` (`compose.prod.yaml`).

### Documentation

Generated **from the code** (the code is the source of truth):

- [`docs/API.md`](docs/API.md) — full HTTP API reference: every `/api/v1/...` endpoint, authorization
  policies, request/response shapes, status codes + `ProblemDetails`, and the translation-file
  distribution endpoint (`ETag`/`304`).
- [`docs/tms-handbook.md`](docs/tms-handbook.md) — the whole system in one document, from the
  domain to deployment.
- [`docs/DOMAIN.md`](docs/DOMAIN.md) *(in Polish)* — a tour of the domain model: aggregates (`Translation`,
  `GameVersion`, `Translator`), value objects, the update/invalidation lifecycle, and the CQRS split.
- [`docs/INVARIANTS.md`](docs/INVARIANTS.md) *(in Polish)* — catalogue of enforced business rules, each tagged
  *domain* / *application* with a `file:line` anchor.
- [`docs/auth-tutorial.md`](docs/auth-tutorial.md) *(in Polish)* — authentication end-to-end (OpenIddict server,
  JWT-bearer resource server, JWKS, lazy translator provisioning, roles & policies).
- [`docs/adr/`](docs/adr) — architecture decision records · [`docs/specs/`](docs/specs) — feature
  specs · [`docs/knowledge-base/`](docs/knowledge-base) — empirical findings about the DAT format and
  how translations survive game updates.

---

## The Patcher (game-side CLI)

A shipped, empirically-proven command-line tool that reads and writes LOTRO's binary `DAT` files. It
is the bridge between the game on a player's machine and the translation file the TMS produces.

### What it does

- **`export`** — pulls every English text out of the game's `DAT` file into `data/exported.txt`
  (the starting point for translation; this is what gets imported into the TMS).
- **`patch`** — injects a Polish translation file back into the `DAT`, even when the file has not
  changed. Use it after a game update put some rows back to English (`launch` re-patches only when
  the file changed), or to patch a copy of the `DAT` for a test. Rows whose English moved stay
  skipped either way (see `source_digest` below).
- **`launch`** — hashes the translation file, re-patches **only if it changed**, then starts the
  game. Live testing across real game updates (including a major 47.2 → 48.0 patch) proved that
  translations survive updates, so this is the recommended day-to-day command. An update does
  replace whole text subfiles now and then, and the Polish in them goes with them. So when the file
  is unchanged, `launch` also compares the DAT with the iteration snapshot saved after the last
  patch, and re-patches from the local file when an update replaced anything (spec 0012 Tier 0).
  Last, it points the few texts whose font has no Polish letters to another font of the game, so
  they do not show "?" (ADR-0083).
- **Auto-download:** before all that, `launch` downloads the latest approved file from the
  production translation server (`https://tms.lotro-translator.pl/`, `ETag`-cached), so players
  always get the current translation without manual steps. It **replaces the file you name**
  (`translations/<name>.txt`, or the path you pass) with the server's file, unless the server says
  it has not changed since the last download. If the server cannot be reached, `launch` goes on
  with the file already on disk. `--tms-url <root>` points it at staging or a local server instead,
  and `--skip-sync` turns the download off.

It also **auto-discovers** the LOTRO install (default Standing Stone Games path, Steam, the Windows
registry, then a disk scan), and maps failures to clear exit codes. Before they touch the `DAT`,
`patch` and `launch` both stop while the game or its launcher is running. `patch` also stops when
it cannot write to the game folder or to the `DAT` itself, and it keeps a `.backup` of the `DAT`.
When the `DAT` refuses a write, the message says why (marked read-only, no permission, or open in
another program) and what to do.

### Requirements & usage

- **Windows** (x86/x64), [.NET 10 Runtime x86](https://dotnet.microsoft.com/download/dotnet/10.0),
  and an installed copy of LOTRO. Writing into `Program Files` needs administrator rights; reading
  does not, so `export` runs without an elevation prompt.

```bash
export.bat                 # game DAT  → data/exported.txt (reads only — no elevation)
patch.bat polish           # translations/polish.txt → game DAT (self-elevates)
lotro.bat polish           # launch: download the newest file → hash-check → patch if changed or an update replaced subfiles → start the game
lotro.bat polish --skip-sync   # the same, without the download
# equivalent: dotnet run --project src/Patcher/LotroKoniecDev.Cli -- launch polish
```

`patch.bat <name>` resolves `translations/<name>.txt`; you can also pass an explicit translation
path and/or an explicit `DAT` path. A `.backup` of the `DAT` is written next to the original — to
revert, copy it back over `client_local_English.dat`.

To patch a file you edited yourself, use `patch <name>` or `launch <name> --skip-sync`: neither of
them downloads anything or replaces the file. A plain `launch <name>` may replace it with the
server's file. Do not switch between a copy under another name and the server's file: each
translation file keeps its own record of what it wrote (`<file>.ledger`). So edits from a copy land
only on rows that still hold English, and a row you patched from the copy later refuses the
server's translation as `source moved` (see `source_digest` below). This is about your own texts
only: a row that holds an older approved text from the server takes the newer one from any copy of
the patcher, because the server's file lists the older approved texts of each row (`#older`, below).

### The desktop app: turning the translation off

The desktop app (`LotroPoPolsku.exe`, ADR-0033) runs the same flow behind one button, „Graj”. Its settings
window has two more controls (spec 0022):

- **„Spolszczenie”** turns the translation off. The next „Graj” moves the game's text file aside, and the
  game's launcher downloads a clean English one when it starts. After that „Graj” only starts the
  launcher. Turn it on again, and the next „Graj” applies the translation.
- **„Napraw teksty”** gives the game the same clean start with the translation on. When the launcher shows
  its login screen, close it and click „Graj” again: the translation is applied from zero. Use it when
  old Polish texts stay in the game: a text replaced before 2026-11-29, which the server's file cannot
  name (see `#older` below), or a text from a copy you edited yourself. Until the next „Graj” moves
  the file, the same place shows „Anuluj naprawę tekstów”, which drops the request.
- If the launcher does not make the new file, or leaves it unfinished (for example when it is closed too
  early), the next „Graj” puts the old file back, so the game still starts, and tries again at the „Graj”
  after that.
- Uninstalling the app asks „Przywrócić angielską wersję gry?”. „Tak” deletes the game's text file, and the
  launcher downloads a clean one at its next start.

### Translation file format (the inter-context contract)

Each line is one translation; `#` starts a comment (one kind of `#` line, `#older`, is read; see
below):

```
file_id||gossip_id||translated_text||args_order||args_id||approved||source_digest
```

```
# Simple text:
620756992||1001||Witaj w Śródziemiu!||NULL||NULL||1||3f9a1c0e7b2d4a55

# Text with a dynamic argument (e.g. a player name):
620756992||1002||Witaj, <--DO_NOT_TOUCH!-->!||1||1||1||9c02e4d1a7f0b366

# Reordered arguments ("Level {0}: {1}" → "Poziom {1}: {0}"):
620756992||1004||Poziom <--DO_NOT_TOUCH!-->: <--DO_NOT_TOUCH!-->||2-1||1-2||1||1a2b3c4d5e6f7081
```

`source_digest` (ADR-0047) identifies the **English** the row was translated from — 16 hex
characters of a hash over that text and its argument columns. The patcher writes a row only when
the DAT still holds that English (or what the patcher itself last wrote there), so a translation
made for the previous game version never lands on top of a reworded one: the player sees English
instead. A row without the column is parsed, reported and **not** written. Readers on both sides
still accept the older six-column form; the writers always emit seven. A file for the import has the
column on every row or on none; a file for the patcher may mix both.

A row may be followed by a line that lists the digests of its older approved texts (ADR-0047,
amendment of 2026-12-19; spec 0023):

```
620757437||19237534||Panel Wtyczek||NULL||NULL||1||3f9a1c0e7b2d4a55
#older||620757437||19237534||00112233445566ff||9c02e4d1a7f0b366
```

Each digest is hashed the way the patcher hashes a fragment that holds the text, and the patcher also
writes a row over a fragment that holds one of them. So another copy of the patcher (the desktop app
after the CLI, a copy in a new folder, a moved game) still replaces our older Polish with the newer
approved text, with no ledger of its own. The server lists only texts approved since the row's last
English change, and its history starts on 2026-11-29, so a text replaced before that day is not
listed. Patchers released before this line existed skip it as a comment. One accepted trade-off: a
new English that is exactly an older approved Polish of the row, written for the current English,
counts as our own text and gets today's translation.

`<--DO_NOT_TOUCH!-->` marks a game-supplied argument and must be kept verbatim: a row with a
different number of them than the English is refused when it is saved, and the patcher reports it
and does not write it (#1437); `args_order`
reorders arguments (`NULL` or e.g. `2-1`); `approved` is `1` when the line is approved. The text may
hold no control character other than a tab, CR or LF, and neither U+2028 nor U+2029: the patcher
reports such a row and does not write it (ADR-0043). Changing this format requires an ADR and updated
golden fixtures in **both** the Patcher and the TMS.

---

## A note on the `.claude/` directory

This project is developed with AI assistance, and that setup is checked in rather than hidden. If
you cloned the repo and wondered what those files are, they split cleanly in two:

- **For anyone working on the code** — [`CLAUDE.md`](CLAUDE.md) (conventions, layer rules, house
  style; the detail of a rule for one area is in `.claude/rules/`), `.claude/commands/` (`/spec`,
  `/feature`, `/ticket`, which needs access to Claude Fable, `/adr` and a few more) and
  `.claude/agents/dat-format-expert.md`, which writes down the DAT binary format and the
  `datexport.dll` call surface. The first and the last are worth reading as plain documentation
  even if you never run an AI tool.
- **For the maintainer only** — `scripts/claude/` and [`docs/claude-loop.md`](docs/claude-loop.md),
  an autonomous backlog loop that needs write access to this repository. `scripts/claude/` is a
  copy of the maintainer's loop engine: do not edit it here. Nothing there is required to build,
  test or contribute; see [`scripts/claude/README.md`](scripts/claude/README.md).

**If you are filing an issue:** that loop reads issue text as instructions, so every ticket passes a
provenance gate (ADR-0026) that trusts only writers with repository access, and fails closed.
Issues from outside are read by a human first — nothing you write in an issue reaches `main` on its
own.

---

## Project status & roadmap

Version 0.x, actively developed: the website is live and has its first outside translator, and 1.0
will be the release for players. The Patcher (**M1**) is shipped and proven on live game updates. The
TMS backend (**M2**, minus the forum watcher — game versions are registered manually for now), the
Blazor frontend (**M3**) and the deployment pipeline (**M6** — Docker Compose on a Hetzner VPS +
Neon Postgres, staging → production promotion) are built and **deployed** (see the live link above).
Next up: a
**game-content catalog** layer over the flat rows (M7 — started: the database tables, the API, the upload of its data,
the start page with the zones of the game and its sums on „Panel”, the list of quests, deeds and items and the page of
one entry exist) and a **desktop player app** (M4, Avalonia) — a GUI over the same patcher engine and TMS download. Backlog and
milestones: GitHub issues (`M{milestone}-{nn}` titles).

## License & disclaimer

The code of this project is licensed under the [MIT License](LICENSE) © Artur Koniec. MIT covers
**our code only** — bundled third-party binaries (notably `datexport.dll`), the logo and banner
artwork by MoFin, and any game content are **not** covered; see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for details.

This is an unofficial, non-commercial fan project, not affiliated with or endorsed by Standing
Stone Games or Middle-earth Enterprises. Standing Stone Games and its marks are trademarks of
**Daybreak Game Company LLC**. *The Lord of the Rings Online* and the characters, items, events and
places therein are trademarks of **Middle-earth Enterprises, LLC**, used under license.
