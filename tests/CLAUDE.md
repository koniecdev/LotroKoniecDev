# Tests

The testing rules every session must follow live in the root `CLAUDE.md` → "Testing philosophy".
This file holds the details per suite.

## Run Tests

```bash
dotnet test                                            # everything runnable on this OS; exits 0 when it all passes
dotnet test tests/LotroKoniecDev.Tests.Unit            # unit only — always green, every OS
dotnet test tests/LotroKoniecDev.Infrastructure.Tests.Integration  # cross-platform patcher adapters — every OS, no Docker
dotnet test tests/LotroKoniecDev.Tests.Infrastructure  # Windows-only adapters, the desktop exe and the CLI exe — Windows only; elsewhere prints "not run"
dotnet test tests/LotroKoniecDev.Tests.E2E             # full CLI pipeline — Windows only; elsewhere prints "not run"
dotnet test tests/LotroKoniecDev.TranslationSystem.E2E.Tests  # real-process TMS stack — REQUIRES Docker (builds 3 images)
dotnet test tests/LotroKoniecDev.Frontend.E2E.Tests          # browser stack via Testcontainers — REQUIRES Docker (4 images + Playwright)
dotnet test --filter "FullyQualifiedName~Fragment"     # filter by name
```

Full project inventory (17 projects):

| Project | Kind | Needs |
|---|---|---|
| `LotroKoniecDev.Tests.Unit` | patcher unit | nothing (pure) |
| `LotroKoniecDev.Architecture.Tests.Unit` | repo-wide structural rules over the production assemblies (NetArchTest.Rules, reflection, the operations of every EF migration) | nothing (pure) |
| `LotroKoniecDev.SharedKernel.Tests.Unit` | SharedKernel unit (monads, building blocks, `Ensure`, strongly typed IDs) | nothing (pure); Stryker target |
| `LotroKoniecDev.Logging.Tests.Unit` | `Utilities/Logging` redaction unit | nothing (pure) |
| `LotroKoniecDev.TranslationSystem.Domain.Tests.Unit` | TMS domain unit | nothing (pure); Stryker target |
| `LotroKoniecDev.TranslationSystem.API.Tests.Unit` | TMS handlers, auth and endpoints (fake read DbContext, stub accessor and provisioner), and the account event consumer: its pauses on a fake clock (#1223), and the metrics and log lines its alert rules read, checked against the Grafana rule file (#1087), and which alerts mail and which show only in the daily report: the level of each rule and the muted route (#1693) | nothing (pure) |
| `LotroKoniecDev.Frontend.Tests.Unit` | Blazor SSR components and infrastructure (bUnit); the website's copy of the desktop app's release rule, which `DesktopReleaseRuleParityTests` runs side by side with the app's own update check through a test-only reference to the patcher Application (#1650) | nothing (pure) |
| `LotroKoniecDev.DesktopApp.Tests.Unit` | desktop app UI (#41, #43, #45): the view models (incl. the progress bar the update and „Graj” report to, the busy gate, the first-run search and its questions, and the search the player starts again (#1729), the settings and their store over an in-memory `config.json`, and „Graj” over stubbed handlers with a fake shutdown hold, #42, #1668), the dialog adapter's answers when no dialog can open, the main window and settings window layouts, a run's disabled buttons, bar and refused close, its download with the line after 5 seconds and the close that stops it (#1381), the start window's update with no question, the closes it refuses, its hand-over to the main window with the reason and the hold of a Windows shutdown during a run, the update with a main window that cannot be built (#1679), and the rule that answers Windows' end-of-session question, on Avalonia's headless platform; the one-running-copy rule over a fake mutex opener (#1464); the question about a protected game folder and the run after each answer (#1707); the log of exceptions no code caught and of tasks nothing awaits (#1672); the error report (#1674): which errors offer one, that only a click sends, its control and window, and the question after a crash, and the report of a failed update with the installer's log (#1723); the two consents (#1675): the consent file, the question after the hand-over, the settings switches, the automatic crash report and the usage sessions they start or end; the translation switch, „Napraw teksty”, „Graj” with a clean start of the game's text file and the uninstaller's question about the game's English (#1733) | nothing (no screen; runs on Linux too) |
| `LotroKoniecDev.AuthSystem.API.Tests.Unit` | auth-api: startup settings checks, the account entity's lock rule (#1661), handlers, middleware, pages, services, outbox and inbox, seed retry policy, when the timed jobs run (#948); the parser that finds the test brokers' image in `compose.hetzner.yaml` (#1739); the wait that creates the queues on a new test broker (`BrokerReadiness`, #1856); the e-mail consumer's metrics and the log lines its alert rules read (#1087) | nothing (pure) |
| `LotroKoniecDev.TranslationSystem.API.Tests.Integration` | in-process API against real PostgreSQL (Testcontainers; forged test tokens); the start word `mark-nothing-to-translate`, a mistyped one and a run with no database also start the API as its own process from the output folder (`ApiProcess`), because only a process has an exit code (#1822) | Docker |
| `LotroKoniecDev.AuthSystem.API.Tests.Integration` | in-process auth-api against real PostgreSQL (Testcontainers), in four groups at the same time (below); the servers' Caddyfile on their Caddy image: the page a browser gets while the website or the sign-in server is away (#1349) | Docker |
| `LotroKoniecDev.Frontend.Tests.Integration` | in-process Frontend host in Production, as every box runs it (`WebApplicationFactory`, #1187): startup checks such as the caller keys (#915); the real OIDC sign-in against a stand-in token endpoint (the token answer it accepts, #1026, the refresh time it stores, #1025, and the client secret and PKCE verifier it sends, ADR-0074); the sign-up button's sign-in, which asks the sign-in server for its sign-up form with `prompt=create`, while the login asks for no prompt (#1575); a sign-in return the website cannot match: the wanted page for a signed-in user, one new sign-in, then the "took too long" page, the error page only for a failure of the sign-in server, and the log line that says which one the visitor got (#1578); the silent sign-in of a returning user: who is sent to the sign-in server with `prompt=none` and who is not, the answer to a script's navigation on a public page and on the login route (#1955), a page loaded ahead of time, every refused or failed return, and the cookie that starts it (#1099); the `no-store` header on every redirect on the way to the sign-in (#1578); pages and sign-in while the sign-in server is down (#1058, #1153); every page's form post while its data fails to load (#1122, which is why its csproj repeats one Frontend runtime switch); the game versions page's delete question, the address its form posts to and the redirect after a delete (#549); the same page's form for a wrong number: what reaches the API, the typed number kept after a refusal, the list read again after a lost answer, and a post for a form the page no longer draws (#722); the editor's save from an address with the list's state: the redirect keeps it, and the recovery form posts back to that address, and a list value the editor cannot read still shows the editor (#1452); the editor's slip warnings: „Zapisz” on a text with slips sends no save and stops with a warning, „Zapisz mimo to” saves it as typed, a fixed text saves, a row that does not load gets no stop and sends no save (#1588), and after a refused save they follow the typed text (#1489, #1571), and so does the line that names who saved the stored text, which a read-only row keeps (#1544); the editor's "Zapisz i następny": the pressed button and the text the form showed, no save for an unchanged text, the read of the rows after the row's place and each redirect (next row, back to the list, a save whose English changed meanwhile, a refused save, a failed read, a row that does not load, two posts in a row) (#1490), and the slip stop with „Zapisz mimo to” next to „Następny”, which saves and opens the next row (#1571); the editor's "Następny": no save with any text, a blank one included, and each redirect (next row, back to the list, a failed read, no place, a row that does not load), and the button still there after a refused save (#1585); the editor's „Zapisz we wszystkich identycznych”: the slip stop it shares with „Zapisz” and both „mimo to” buttons (#1571), the href read from the panel, the plain save only for a changed text when no row to fill is left, the refusals, the "outcome unknown" line and the lines after the redirect (#1587); the editor's panel of rows with the same English after a refused save or approve, asked for only after the write and never on a good post (#1482), and a save that still works while that panel does not answer (#1549); a save, a fill and the list's save after someone else saved the row: the tag the form posted goes to the API whatever the fresh row holds, the refusal shows the current text, keeps the typed one and carries the new tag, the second press saves, and every other stop or refusal keeps the posted tag (#1589, on `Shared/OneRowTranslationSystem.cs`, a stand-in API that keeps the tag rule); the editor's approve form: the proposal id and the time the page showed go to the API whatever the fresh row holds, a missing or unreadable value sends nothing, a posted proposal that is live already redirects as approved, and a row that no longer offers approve, or no longer offers a save, says so instead of the bad request page (#1384), and an approve refused for the marker count asks to fix the text in the field, or points to the newer text when the refused one is the old text (#1524); the editor's history and its restore form: the order of the reads and the write on a GET, a good restore, a refused one and any other refused post, the version and the time the page showed, a history that cannot be read or that the row does not offer, a version that is back already, one the page no longer has and one that offers no restore, the sentence of each refusal, and an entry of a kind the website does not know (#50); the translation list's bulk approve: the proposal ids and times the list showed go to the API whatever the fresh list holds, and a ticked row without them gets the API's refusal on the page (#1384); the translation list's save in place: a good save's streamed redirect back to the same list at the saved row, the stop before the save against the row as it is now, with „Zapisz mimo to”, in the open row or a recovery form, and no stop for a row that offers no save (#1571, #1369), a refused save in the open row or in a recovery form when the row left the list or lost its form, a save while the API or the list is down, a form sent after the session ended, which goes to sign-in instead of the bad request page, a post marked as Ajax, which gets 401 and the access-denied page (#1493); the glossary page's forms: what an add, a change, a removal and a file upload send, each redirect, a conflict that keeps the typed text and its old version, and a post for a term that is gone; and the editor's stop on a missing term (#1369); the admin's account page's role forms: the redirect after a change and a post for a form the fresh list no longer draws (#1488); the account pages' change-address and delete forms: the box after a good post, which says where to look for our e-mail (#1640); every image and the tab icon the home page names are served (#1371); the head that search engines and link previews read: the home page title, the canonical address of each public page, the preview tags on every page and the preview image they name, all on the request's own origin (#1416); the cookie notice and its cookie on a streamed page and on the 404 page (#1339); the error page for a request that is not a GET: it runs as GET with the first answer's status, so a data download post with a bad or missing token shows the bad request page instead of a server error, and the request log still sees the method the browser sent (#1555); the bad request page for every page form that Blazor refuses: another account's token, no token, a form name the page does not have, and more fields than a form takes (#1562); the install page's download button: the redirect to the newest signed installer, the Polish notice when nothing can be offered, the page that calls GitHub for nothing, and the call to GitHub that carries nothing of ours (#1650); how big a form each page takes, on Kestrel on a free local port, because the in-memory server does not hold the limit: 1 MB everywhere, and up to 256 MB only for an admin on the import page, who still gets to the sign-in when the session ended meanwhile (spec 0003), and the bad request page for a form over the limit (#1562); the roles a session takes from the ID token of a real sign-in; the list's copy script: one deferred file with its fingerprint, and no inline script or handler on the page (#1683); a visitor on the pages with the game's texts goes to the sign-in with the whole address, filters included (#369, #1955); the page of one catalog entry: a real 404 for an entry that does not exist, and its approve form as a browser posts it, with the parts of 100, the ticks that come back and every way it can fail (#370); the posts of an editor opened from a catalog entry: the next text of the entry read after the save, the entry's page after the last one, an entry that cannot be read or no longer has the text, a row that does not load, and the entry and the catalog list that every redirect keeps (#371); the upload of the catalog zip: the answer in its panel with the counts and the Polish notices, each refusal at its place with the typed label kept, no call to the API after it, and a post when the API offers no such import (#1952); „Panel” with the sums of the catalog, with an empty catalog, with a catalog call that fails, and its four numbers in the stream before the catalog answers (#372); the compressed pages (#1568): the list part by part while its data loads, its streamed redirect after a save, a page that does not stream and the 404 page, a page in parts about as small as in one piece, and what stays as it is: a page and the streamed list another site asked for, a request with no `Sec-Fetch-Site` or no `Accept-Encoding`, a page in Development, the stylesheet's copy from the build and the translation file with its length; and the form token, whose text changes with every answer | nothing (no Docker); a temp keyring folder |
| `LotroKoniecDev.TranslationSystem.E2E.Tests` | real-process TMS stack over HTTP | Docker (3 images) |
| `LotroKoniecDev.Frontend.E2E.Tests` | Playwright browser stack | Docker (4 images + browser) |
| `LotroKoniecDev.Infrastructure.Tests.Integration` | the patcher's cross-platform adapters against real files and stub HTTP handlers, and the Application + cross-platform registration with stand-ins for the seven Windows ports; the error report on the wire, the crash marker and the end of the log (#1674); a usage session update on the wire and the usage session file (#1675); the files of a clean start: the rename of the game file, the put-back and the reset of its patch state (#1733); Steam's library list and the game's app manifest, and the drive scan's walk, over real folders and a stand-in listing (#1682); the desktop app's full log moved aside at a start (#1716) | nothing (no Docker); temp folders |
| `LotroKoniecDev.Tests.Infrastructure` | the patcher's Windows adapters, the tests that need Windows file semantics, the desktop exe and the CLI exe (#1672); the error report in the real container with a stub network, and the log read while its logger holds it (#1674); the usage statistics in the real container with no consent and on and off, where the consent file lives, the usage session file while another program holds it, and the registrations of the consent and the statistics (#1675); the clean start's files held by another program or refused by their rights, and the uninstaller's flag read from `installer/LotroPoPolsku.iss` (#1733); the game search over temporary folders, a registry stand-in and stand-in drives, its log lines, and the CLI console that keeps only its warnings, the drive scan's walk on a real junction, a real System folder and a real hidden folder, and Steam's library list while another program holds it open (#1682); whether the running program is the installed app, over real junctions and a hard link with a stand-in for the registry, and the uninstall key and program name read from `installer/LotroPoPolsku.iss` (#1712); the log as a start of the app opens it, and a full log another program holds (#1716); the font step over the real library, on a small DAT and on a copy of the game's own (#1810) | Windows + the x86 .NET runtime (elsewhere not run); one test also needs the real DAT (else skipped) |
| `LotroKoniecDev.Tests.E2E` | patcher CLI full pipeline | Windows (elsewhere not run) + real DAT (else skipped) |

> **Bare `dotnet test` needs Docker.** Both `*.E2E.Tests` suites run whenever the whole solution
> is tested, and each builds its images and boots its stack. They are off the PR/CI gate by name
> (below); target a specific project when you have no Docker.

> **The two API integration suites stop a run that hangs** (`tests/Shared/ContainerSuite.targets`,
> #1471). After 5 minutes in which no test started or ended, `dotnet test` stops the test host and
> fails; `--blame-hang-timeout` changes the limit for one run. A container that is not ready after 3
> minutes fails the tests that need it. A stopped run still prints a result line for the tests that
> finished, and that line can say "Passed!": "Test Run Aborted" and the exit code are what say it is
> red. A hang inside a fixture names no test. The time a container needs to start counts too, so pull
> the images first on a slow connection. In `pr-verify` the job's own 25-minute limit can come first.

> **`RequestBodyLimitTests` of both API integration suites runs on Kestrel on a free local port**, because the
> in-memory test server holds no body limit. A new limit is proven there. `tests/Shared/AskedContent.cs` shows
> whether the server wanted a body.

> **The auth integration suite runs in four groups at the same time** (#1621). The classes that derive
> from `EndpointsTestBase` or carry `[Collection("AuthApi")]` are split over the groups. A group has its
> own server, database and data protection keys, and runs one test at a time. `AuthApiCollectionFactory`
> picks the group from a hash of the class name, so a new class needs no choice. When one group gets much
> longer than the others, change the `Seed` there: the pull request of #1621 has a script that finds one.

## Mutation Testing (Stryker.NET)

Mutation testing runs on the two purest, highest-value layers, `TranslationSystem.Domain` and
`SharedKernel`, as a **PR gate** (`.github/workflows/mutation-test.yml`: path-filtered +
`workflow_dispatch`, one matrix leg per target). The tool is pinned in `.config/dotnet-tools.json`;
each target has its own `stryker-config.json`.

```bash
dotnet tool restore                                            # once — restores dotnet-stryker (pinned)

# Run from each test project directory; writes ./StrykerOutput/ (gitignored) with the HTML report:
( cd tests/LotroKoniecDev.TranslationSystem.Domain.Tests.Unit && dotnet stryker )
( cd tests/LotroKoniecDev.SharedKernel.Tests.Unit            && dotnet stryker )
```

Thresholds are high 80 / low 70 / **break 67**: `break` fails the run (and the CI leg) when the
mutation score drops below it. It is a calibrated starting point; adjust it in the per-project
`stryker-config.json` after reading the baseline report.

## Framework & Libraries

- **xUnit** (`Fact`, `Theory`, `InlineData`) and **Shouldly** (`.ShouldBe()`, …): the test framework
  and assertions in every suite. **NSubstitute** (`Substitute.For<IInterface>()`): the mocks, in
  every suite that stubs a boundary.
- **NaughtyStrings**: the Big List of Naughty Strings, for hostile-input theories (see below).
- **NetArchTest.Rules**: architecture tests only (`LotroKoniecDev.Architecture.Tests.Unit`).
- **Verify.Xunit**: snapshot tests for API response contracts and rendered SSR markup (see below).
- **bUnit**: renders Blazor components in `Frontend.Tests.Unit`.
- **Avalonia.Headless**: the desktop app's UI tests (#41) run the real `App` and windows on
  Avalonia's headless platform. One session per run (`HeadlessSessionFixture`), and every window
  is touched only inside `Session.Dispatch`, on the session's UI thread.
  A test waits for the app only through `TestWait.WaitUntil`, never with its own loop: its error
  names what never came (#1861).
- **Microsoft.AspNetCore.Mvc.Testing**: the in-memory hosts of the three integration suites.
- **Testcontainers** (PostgreSQL, RabbitMQ) and **Microsoft.Playwright**: real databases, brokers
  and the E2E stacks.
- **Microsoft.Extensions.TimeProvider.Testing**: `FakeTimeProvider`, for code that waits on a
  `TimeProvider` timer, which a substitute cannot fire. Used for the response-time floor (ADR-0059)
  and the timed jobs (#948) in `AuthSystem.API.Tests.Unit`; for the broker consumers' pauses in both
  API unit suites (#1223, through the linked `tests/Shared/TimerWatchingTimeProvider`), and for the rebuild
  worker's pause after a failed count of the catalog in the TMS one (#1968); as
  OpenIddict's stopped clock in `AuthSystem.API.Tests.Integration` (#1014); for the sign-out
  revoke's time limit (#964) and the silent sign-in's wait for the discovery document (#1099) in
  `Frontend.Tests.Unit`; for the access token's refresh time in
  both Frontend suites (#1025); for the download button's lookup of the desktop installer in
  `Frontend.Tests.Unit` (#1650); for the age of the desktop app's update record in
  `Infrastructure.Tests.Integration` (#1679); for the desktop app's usage sessions in `Tests.Unit` and the
  times of its consent file in `DesktopApp.Tests.Unit` (#1675); and for the pause between the tries to
  delete the installer's old log in `Infrastructure.Tests.Integration` and `Tests.Infrastructure` (#1780,
  through the linked `tests/Shared/TimerWatchingTimeProvider` where a test counts the clock's wake-ups);
  and for the time limits of the translation file's download in `Infrastructure.Tests.Integration` and the
  line „Graj” shows after 5 seconds in `DesktopApp.Tests.Unit` (#1381).
- **Xunit.SkippableFact**: tests that need Windows and a real DAT, in `Tests.E2E` and one in `Tests.Infrastructure`.
- **Bogus**: generated user data in `AuthSystem.API.Tests.Integration` and `TranslationSystem.E2E.Tests`.
- **coverlet.collector**: code coverage.
- Versions: `Directory.Packages.props` is the single source of truth.

## Real-key release signatures (`tests/Shared/DesktopReleaseSignatureGoldenCases.cs` — #1598)

Two signatures that the maintainer's two hardware keys made over a SHA-256 file for version 0.0.0
with an all-zero hash (ADR-0080). The file is linked into `Tests.Unit`, `Tests.Infrastructure` and
`Infrastructure.Tests.Integration`, so the verifier is proven on what `ssh-keygen -Y sign` really
writes, on Linux and on Windows x86. Never regenerate them with a software key: a new pair needs the
real keys again.

## Hostile-string theories (`tests/Shared/NaughtyStringCases.cs` — #569)

String-heavy seams are tested with the **Big List of Naughty Strings**: emoji and other surrogate
pairs, RTL/bidi controls, zero-width and combining marks, quote/escape/injection soup, non-ASCII
digits. The theory sources live in **one file**, `tests/Shared/NaughtyStringCases.cs`, **linked**
(`<Compile Include="..\Shared\…" Link="Shared\…" />`) into each pure unit suite that needs them:
`Tests.Unit`, `TranslationSystem.API.Tests.Unit`, `TranslationSystem.Domain.Tests.Unit`. A new
suite adds the link and the `NaughtyStrings` package reference instead of copying lists, and a new
category goes into that file instead of a test.

Sources: `All`, `UnicodeHazards` (UTF-16 length hazards), `DelimiterHazards` (collides with a
delimited text format), `NonAsciiDigits` (id columns), `SubmittableText` / `BlankText` (what the
API's `NotEmpty()` lets through as translated text, and what it does not), `PipeRuns` (not from the
corpus: every string over `{'a','|'}` up to six characters, 127 entries, so both `||` parsers are
tested against the delimiter collision of #597 exhaustively), and `AllValues`, the raw list, for a
suite that must filter the corpus to what its seam accepts **before** building a `TheoryData`, so
its assertion stays unconditional. Entries are de-duplicated, because a duplicate logs "Skipping
test case with duplicate ID" on every run.

Both sides of the `||` contract have hostile round-trip coverage:
`TranslationFileParserNaughtyStringTests` + `FragmentNaughtyStringTests` (patcher: the parser and
the VarLen/UTF-16 binary writer), `TranslationFileNaughtyStringTests` + `ParserContractParityTests`
(TMS: the serializer, the import parser and the cross-parser drift guard), and
`NaughtyStringValueObjectTests` (TMS domain: a VO factory answers with a `Result`, never an
exception).

**The corpus does not reach every interesting case.** It has no empty string, no real newline, no
literal `\r`/`\n` escape and no entry ending in an odd run of `|`, which are the collisions this
format is weakest at. Those are written by hand as `[InlineData]` theories next to the corpus ones
(and, for pipe runs, generated by `PipeRuns`). When you add a seam, check that its hazard is in the
data before you trust a `MemberData` theory to cover it.

A test that pins **known-lossy** behaviour says so in place and names its defect ticket. Do not
"fix" such a test: fix the defect, then change the assertion on purpose.
`Write_PieceLongerThanTheVarLenCeiling_ShouldThrow` is not such a pin: it tests the last resort
behind `Fragment.IsWritablePiece` (ADR-0043). **One pin is open today:**
`ApplyTranslations_FewerThanAThousandAcceptedRowsNextToSkippedOnes_ShouldReportNoProgress` pins that
skipped rows do not move the patch's progress (#1670). The next one added should name its ticket here.

The `||` rule lives in **two types per context, duplicated by design**: `TranslationLineEscaper`
(the content escape) and `TranslationLineCarver` (the field boundaries). Each has its own unit
suite in each context, plus `BothEscapers_…` / `BothCarvers_…` in `ParserContractParityTests`. The
contexts share the file, never code, so the parity tests are the only thing keeping the copies in
step: **change one copy, change the other in the same commit.** The placeholder marker is a third
such pair (#1437): `DatFormatConstants.Placeholder` with `TranslationSource.CountPlaceholders` in the
TMS, and `DatFileConstants.PieceSeparator` with `Translation.GetPieces` in the patcher, pinned by
`BothPlaceholderMarkers_…` and `TmsPlaceholderCount_…`. Parity alone is not enough either:
in #597 both parsers carved a line the same wrong way, and only the round trip through each
context's own writer caught it.

## Snapshot tests (Verify — #571)

A snapshot is for a large structured output that hand-written asserts only ever cover in part. Two
seams qualify today, each with a `Snapshots/` folder:

| Suite | Snapshots | Pins |
|---|---|---|
| `TranslationSystem.API.Tests.Integration/Tests/Snapshots/` | `TranslationContractSnapshotTests` (HATEOAS list, middle page, empty envelope, HATEOAS detail, a row's history, plain-JSON list), `CatalogEntryContractSnapshotTests` (a catalog entry as admin, and the catalog list as a translator), `DiscoveryContractSnapshotTests` (the service document, anonymous and as admin), `GlossaryContractSnapshotTests` (the glossary and its history, as admin), `ProblemDetailsSnapshotTests` (400/404/422 + 401/403) | the whole response body: property names, nesting, JSON types, the complete link set |
| `Frontend.Tests.Unit/Snapshots/` | `HomeMarkupSnapshotTests` (4 states incl. zero-catalog), `TermsMarkupSnapshotTests`, `InstallMarkupSnapshotTests` | the whole rendered SSR markup of the page |

Seed for the shape you are pinning, not the shape that is easy: the API fixture seeds three rows so
a **middle page** (the only place `previous-page` and `next-page` both appear) and the **empty
envelope** are covered, and the Home counters are five-figure so the NBSP group separator renders.

**Which tool owns what** (the root `CLAUDE.md` states the rule):

- **Golden fixtures** own the `||` file contract on both sides. Snapshots never replace them: the
  format changes only via ADR, and its fixtures are round-tripped, not compared.
- **Plain asserts** own behaviour: "an admin sees `approve`, a translator does not" is a statement
  about many inputs, so it stays a `[Theory]`.
- **Snapshots** own shape: the fields nobody thought to assert. The behavioural suites
  (`TranslationAggregateHateoasTests`, `ProblemDetailsContractTests`, `HomeTests`, `TermsTests`)
  all stay; deleting an assert because "the snapshot covers it" is wrong.

**Re-accepting a verified file is a deliberate, reviewed act.** `*.verified.*` files are committed
and ARE the pinned contract; `*.received.*` files are a run's scratch output and are git-ignored.
When a snapshot fails, read the diff: either the change was intended (rename the received file over
the verified one, in the same PR) or you found a regression. Never re-accept a batch without reading
each diff.

Everything is configured once in **`tests/Shared/VerifyModuleInitializer.cs`**, linked into every
snapshot suite, so all of them scrub the same way: inline GUIDs, ISO-8601 instants, 64-char hex
digests (the translation file's SHA-256, also the strong `ETag`) and the `traceId` of every
`ProblemDetails`. The diff-tool launcher is off there, because a GUI popping up would hang a
headless run.

Worth knowing before you add one:

- The scrubbers match by **shape**: a regex fires only on text that still looks like a GUID, an
  instant or a digest. A regression that changes the shape (an instant as a Unix epoch) leaves the
  raw value in the snapshot and fails the test.
- API snapshots go through `ApiSnapshot`, which re-indents the body via `JsonNode`, so what is
  pinned is the **logical** contract and Polish reads as Polish. Nothing else checks the raw
  encoding, so `ApiSnapshot.ShouldServeUnescapedUtf8Async` asserts it on the **raw** body, and
  every snapshot with Polish in it calls that too.
- A markup snapshot is the component's **rendered body only**. bUnit's `Markup` leaves out
  `<PageTitle>` / `<HeadContent>`, so head metadata needs its own assert.
- A snapshot suite reads its `*.verified.*` files from the source tree (and writes `*.received.*`
  on failure). That is the allowed exception to "unit tests are pure: no filesystem", because the
  file is the pinned contract, not generated output under test.

Do not snapshot a small `Result` or a three-field DTO: a plain assert says more, in the failure
message.

## Unit Tests (LotroKoniecDev.Tests.Unit)

- `Shared/`: `TestDataFactory` (binary SubFile builder; extend it, do not hand-roll bytes),
  `InMemoryDatFileHandler` (a DAT in memory that keeps state across a patch, an update and launches),
  `ReleaseSignatureBuilder` (desktop release signatures made with a software key, with one part
  broken at a time, #1598) and `FailedInstallerLogs` (two real Inno Setup logs of failed updates, with
  made-up names in place of the real ones, #1723).
- `Tests/Core/`: `Error`, `ValueObject`, `Result`, `VarLenEncoder`, the default TMS address.
- `Tests/Extensions/`: the `Result` extensions and the `LoadSubFile` guards against corrupt data.
- `Tests/Features/`: the handlers and services (export, patch, launch with the Tier 0 wipe repair and the font step,
  preflight, TMS file sync, endpoint resolution, integrity, version baseline, update check, and the
  desktop app's own update: its version, the release policy, the check and the install, #45, and
  the release signature's verifier, #1598).
- `Tests/Models/`: `Fragment`, `SubFile`, `Translation`, the source digest, the iteration
  snapshot, the rule that picks a font with Polish letters (`GameFontRule`, ADR-0083), the file size a DAT header records (`DatFileHeader`) and which game folders need the
  player's confirmation (`DatFileLocation`, ADR-0069).
- `Tests/Parsers/`: the translation file parser, `TranslationLineCarver` and
  `TranslationLineEscaper`.

Command handlers are built with their **real FluentValidation validator** (validators have no
dependencies) and mocked ports. Unit tests are **pure** (no filesystem assertions, no network, no
real DAT) and **platform-agnostic**: build paths with `Path.Combine`, never hardcode `C:\`.

## Architecture Tests (LotroKoniecDev.Architecture.Tests.Unit)

The mechanical guard for the structural house rules in `CLAUDE.md` and the ADRs. It reads the
production assemblies and the migration files embedded in the test assembly (no DB, no filesystem, no
network), so it runs in the normal unit gate on every OS.

| File | Rule |
|---|---|
| `PatcherLayeringTests` | Cli / Infrastructure -> Application -> Domain -> Primitives; the lower layer never reaches up |
| `NoMediatorTests` | ADR-0001: no `Mediator` / `MediatR` type anywhere in production IL |
| `BoundedContextIsolationTests` | patcher <-> TMS share the `\|\|` file, never code; the Frontend sees `Contracts`, never a domain or DbContext; the TMS never links the auth server internals |
| `PersistenceDirectionTests` | patcher/TMS domain, read models and contracts carry no EF Core or Npgsql |
| `CqrsSeparationTests` | a query handler never injects a repository, `IUnitOfWork` or the write DbContext; a command handler injects `IValidator<TCommand>` |
| `HandlerConventionTests` | handlers are `internal sealed`; no `IValidator<TQuery>` (validators are command-only) |
| `SealedConventionTests` | every class is sealed unless another production type derives from it |
| `PatcherPlatformTests` | ADR-0033: the patcher's `net10.0` assemblies declare no P/Invoke and never use `NativeLibrary`; native code lives in `Infrastructure.Windows` |
| `DesktopAppStartTests` | spec 0016 (#1679): the desktop app's start window, which runs the update before the main window is built, reaches no type of the main window |
| `MigrationSafetyTests` | ADR-0023 §4: every operation of an EF migration that is not on the safe list needs the `MIGRATION-SAFETY: acknowledged — <reason>` comment in its file; every `.cs` file in a `Migrations` folder under `src/`, except the Designer and snapshot files, is a migration the suite loads, and every loaded migration has its file |
| `SuiteSelfTests` | the suite can still say "no": pins a dependency that really exists, proves the P/Invoke scan finds the runtime's own P/Invokes, and fails when a production project escapes the search set |

**NetArchTest.Rules** checks dependency rules (it scans the full IL of every member); **plain
reflection** checks the conventions its predicate DSL cannot express ("sealed unless something
inherits it", a validator's generic argument).

Adding a production project? Add the `ProjectReference` **and** the entry in
`Shared/ProductionAssemblies.All`; `SuiteSelfTests` fails until you do. `ProductionAssemblies.Patcher`
(the patcher side, which the isolation and platform rules read) is derived from `All`, so a patcher
project joins it with no extra step. A new helper under `src/Utilities/` with a new name prefix joins
`OutsideThePatcher`; until it does, the patcher's stricter rules apply to it too. The three patcher
`net10.0-windows` assemblies (Infrastructure.Windows, Cli and the desktop app's exe) are left out
because a `net10.0` project cannot reference them. They sit at the top of the layering, so rules
about them are stated as forbidden namespaces on the assemblies below.

`SealedConventionTests.KnownViolations` is **empty**: a new violation fails the gate. Adding an
entry instead of sealing the type needs a ticket to point at, and a second test fails once an entry
stops violating, so the list cleans itself.

## Cross-platform Infrastructure Tests (LotroKoniecDev.Infrastructure.Tests.Integration)

Tests of the patcher's cross-platform adapters (`LotroKoniecDev.Infrastructure`, `net10.0`; ADR-0033,
2026-11-18 amendment): the sidecar stores (ledger, file cache, iteration snapshot), the check of why
the game file refuses a write (Read-only flag, a missing file), the network adapters (downloader,
discovery client, forum fetcher, the desktop app's GitHub release client), the desktop update's
download folders (#45), its update record (#1679), the installer's marker of an unfinished install and
its name in the installer script (#1710), the installer's log a report of a failed update reads, with its
UTF-8 mark, the old log deleted before each update and no account name in the script's log lines (#1723),
the desktop app's log that is too long at a start (#1716),
and the copies of the translation file „Graj” uses (#42). The GitHub client
must hand back the signed `.sha256` text byte for byte, served as `application/octet-stream` or with
no content type (#1598).
The network tests drive the adapters' integrity, response-size and timeout checks over an in-memory
stub `HttpMessageHandler`, with no real network. Two suites are the exception, because they check the switches
of a real client against a listener on this computer's own address: `ErrorReportHttpClientTests` (#1674) and
`TranslationServerHttpClientTests` (#1381, the compressed answers). A test that asserts on real file output belongs
here or in `Tests.Infrastructure`, never in `Tests.Unit`.
`InfrastructureDependencyInjectionTests` builds Application and `AddInfrastructureServices()` with
validation on and stand-ins for the seven Windows ports, and resolves every patcher handler. It runs
in the PR gate on Linux, picked up by its `*.Tests.Integration` name, and needs no Docker. The
`windows-tests` workflow also runs the whole suite on Windows with `--arch x86` (#1450): the CLI and
the desktop app run these adapters in a 32-bit process.

A case that needs Windows file semantics (an ACL, a sharing violation, a folder Windows will not
delete while a file in it is open) stays in `Tests.Infrastructure`, in a class with the same name.

## Infrastructure Tests (LotroKoniecDev.Tests.Infrastructure)

Tests of the patcher's Windows adapters (`LotroKoniecDev.Infrastructure.Windows`): the game
launcher, the `datexport.dll` interop, the desktop update's held installer (#45), the write rights to a
game folder (#1707: the real `icacls` on a temporary folder, with no prompt) and the real
keys' release signatures through the verifier in a 32-bit process (#1598), plus the
cases of the cross-platform adapters that need Windows file semantics: the write check's ACL and
held-file refusals (#1248), the update folder clean-up while an installer holds its file, a save of the translation file while
another program reads it (#1381), the update record while another program holds it, the exit code of a started installer (#1679), the installer's old log while
another program holds it and the whole installer log the app's real container reads for a report (#1723), and a read of the
player's translation file that fails after the open (a range another program locked, #42).
Desktop app suites sit here too, because only this Windows suite can load the x86 exe:
`DesktopAppDependencyInjectionTests` builds its composition root with the real adapters,
`DesktopAppManifestTests` reads the built `LotroPoPolsku.exe`, `DesktopSettingsFileTests`
saves and reads `config.json`, deletes `consent.json` (a missing file or folder counts as deleted, a
held or read-only one throws and stays, #1737) and checks files on the real disk, `DesktopAppDataFolderTests`
checks that the app keeps its files under the exe's folder (#1464), `DesktopAppLogTemplateTests`
that every log line carries its date (#42), `DesktopAppLogFileTests` that a full log gets a new file under
the same name (#1716), `WindowsSessionEndHoldTests` what a real, hidden
Avalonia window answers to Windows' end-of-session question and which reason it carries, during a
run and after it (#42; one Avalonia app per test run on its own STA thread, `AvaloniaWin32Fixture`),
`StartWindowCloseTests` what the start window does with Windows' close message in each phase of the
update (#1679; `DesktopApp.Tests.Unit`'s `StartWindowTests` checks the same on the headless platform,
through the window's own close handler, so the PR gate covers it too), and
`DesktopAppRunningMutexTests` checks the Windows mutex answers behind the one-copy rule.
The CLI's tests sit here for the same reason, because the CLI is a win-x86 exe too (#1672):
`CliExceptionHandlerTests` checks the exit code and the log line of each exception Spectre hands
over, through stand-in commands (`Shared/CliStandInCommands.cs`), `CliProgramTests` the app as
`Main` builds it, and `CliCommandCatchTests`, `ConsoleStatusReporterTests` and
`BackupManagerTests` that the commands' own catches and a failed restore reach `patcher.log`.

`DatFileHandlerTests` (#1800, ADR-0085) runs the real `datexport.dll` with no game file: `Shared/SmallDat.cs` lets the
library make a DAT of 1 MB, `Shared/FullDisk.cs` stops every file the library writes from growing, and
`Shared/SecondDatFileHandler.cs` makes the load of the library fail. The library keeps one list of open DATs for the
whole process, so tests that open a DAT stay in this one class: xUnit runs the tests of a class one after another.
The font step of a launch (#1810, ADR-0083) is tested here too, on the small DAT and on a copy of the game's own.
`Tests.E2E` cannot do that: it drives the CLI, and no command shows a font number. The second test takes the game file
from `Tests.E2E/TestData/` and **skips** without it.

The project targets `net10.0-windows` with an x86 `PlatformTarget`. It builds everywhere and
**runs on Windows only**, where it needs the x86 .NET runtime (without it the run aborts and
`dotnet test` exits 1). Off Windows, `dotnet test` compiles it, runs none of its tests, prints one
`LotroKoniecDev.Tests.Infrastructure: not run` line and exits 0
(`tests/Shared/WindowsOnlyTestRun.targets`, #816). None of its tests count as Skipped, because none
start. When `DOTNET_ROOT` points at an x64 .NET install, the x86 test host reads it too and aborts
with `0x800700C1`: set `DOTNET_ROOT_X86` to the x86 install.

**In CI** it runs in `.github/workflows/windows-tests.yml` on a `windows-2025` runner (#1450), for
every PR and every push to `main` that the change classifier calls code, or that changes that
workflow. It is not a required check, but `/merge-train` skips a PR whose run failed. The runner
process has admin rights, and no test needs them or a person at a prompt. That job leaves `Tests.E2E` out: without the game file every E2E
test skips, and so does the one test here that needs it. The `needs-windows-check` hand check (`docs/labels.md`)
still covers them.

## E2E Tests (LotroKoniecDev.Tests.E2E)

Full-pipeline tests that drive the CLI (`ExportE2ETests`, `PatchE2ETests`, `ErrorPathE2ETests`,
`StoppedPatchE2ETests`) against a real DAT, plus `CleanStartFilesE2ETests`, which only reads the real DAT's header and needs
no copy. They use `SkippableFact` and **skip** when
`TestData/client_local_English.dat` is missing (setup: the project's `README.md`). Off Windows the
project is not run at all, because the CLI is a win-x86 program: `dotnet test` prints one
`LotroKoniecDev.Tests.E2E: not run` line instead (`WindowsOnlyTestRun.targets`, #816).

The DAT is 2 GB, so the tests of one class share one copy of it through a class fixture, deleted
when the class's last test is done (#1408). `PatchE2ETests` uses `PatchedDatCopy`: one patch with
the repo's translation file, and every test checks one fact about that result. A new patch test
checks the same result, or patches the shared copy again after it. `SharedDatCopy` serves the tests
that leave the copy as they found it, so a test that changes a read-only flag or an ACL puts it back
in `finally`. A fresh copy for one test (`E2ETestFixture.CreateTempDatCopy()`) is the exception,
and the test says why it needs one.

`StoppedPatchE2ETests` (#1800, ADR-0085) makes a fresh copy for each of its three tests, one at a time. Two of
them start `patch` as a child process and kill it (`E2ETestFixture.RunCliAndKillAsync`): when the journal
appears, and when the DAT gets a new length, which is the first change after the mark in its header. They
write a file that changes every text of the game, so the save takes long enough to be killed. The third
denies "add a file" on the folder of the copy. #1784 removes the CLI `patch`, so it has to give the two
kill tests another program that writes the DAT.

## TMS Real-Process E2E Tests (LotroKoniecDev.TranslationSystem.E2E.Tests)

`E2ETestFixture` builds the `auth`/`tms`/`migrator` images (`SKIP_DOCKER_BUILD=true` reuses the
ones this worktree built last time) and starts, on a private network, PostgreSQL (with
`scripts/init-postgres.sh` bind-mounted for the second `lotro_auth` DB), the one-shot migrator,
`auth-api` (env `Testing`: the password-grant `lotrokoniecdev-test` client and a seeded Admin) and
`tms-api` on `http://+:8080`, waiting on `/health/live`. Tests drive the loop over real HTTP with
**real auth-api tokens, checked by tms-api through live JWKS, and lazy translator provisioning**:
the layer the in-process `*.Tests.Integration` suites fake with forged tokens.

- `AuthFlowE2ETests`: a real Admin token is accepted and the first write provisions the translator;
  a registered Translator's token is accepted; no token or a garbage token gets 401.
- `CoreLoopE2ETests`: register version → import → list → save → approve → download (+ ETag/304).
- `UpdateCycleE2ETests`: a later import rewords an approved row's source, so the row is invalidated
  and dropped from the file.

## Frontend Browser E2E Tests (LotroKoniecDev.Frontend.E2E.Tests)

A **Playwright** suite over the same Testcontainers idiom (ADR-0009: no compose file, no
FluentDocker). `PlaywrightStackFixture` builds the `auth`/`tms`/`frontend`/`migrator` images and
boots the whole browser-facing stack over HTTPS on one network, plus Mailpit for the real
sign-up e-mail and a Playwright browser container. The host test connects to that browser, so
`https://auth-api:8443` means the same thing to the browser and to the frontend's OIDC
back-channel (the single-`Authority` constraint of ADR-0006). It references no project: it drives
everything over HTTP and the browser. The flows live in `Flows/`: the register → finish from the mail → login →
logout happy path, both steps of the sign-up sent only once (#1877), the sign-up from the website's top bar that ends on the website signed in (#1575),
a sign-in page left open too long and a replayed sign-in return, which both end on the wanted page
(#1578), the silent sign-in of a remembered user after the browser was closed, in a tab left open and on
Back to an address with a `#`, and the users who must not get it (#1099), the one call to the sign-in server when
Blazor's script needs a sign-in, and an old link to the list that opens the same list after it (#1955), the auth pages' CSP, the one-time-link pages (back, reload, double click), the
submit-once button, the e-mail change success style, the cookie banner, self-hosted fonts, the
account's GDPR self-service, the home page's Discord band and its box layout, its step height and a
visitor's top bar on a phone (#1575), the top bar's Discord pill and its rows: next to the logo, its own
row on a phone too narrow for it, and the links on a second row only when they do not fit (#1590), the
rows of buttons whose labels stay on one line on a phone: the home page's, the e-mail change form's and the ones
above the history of one glossary term (#1582), the fields and buttons of every form row, which are level on a wide
screen and stack on a phone, and the look of a link, in text and in a menu, a card or a button (#1935), the
footer's columns and risk note (#1575) and the partner logo (#1681), the page width up to
1920 px and the gap between boxes on the home page and in the editor (#1572), the translation list's
filter row layout, the list's copy button (#1683: the exact English on the clipboard, the label and what
a screen reader hears, the next page and Back, a refused copy, our script file blocked, and the label on
a phone), the editor's way back to the same list after a save (#1452), a FileId that opens its
file in a new tab and leaves the list as it was (#1756), the list's save
in place (#1493): the page scrolls back to the saved row below the navbar, the note sits in that
row's Polish cell and the row is marked, also after the next page and Back, and on a phone the
table scrolls sideways to the note (#1570), the list comes compressed to a real browser (#1568), a refused save
stays in its row with no mark, a row that left the filter leaves a note, and bulk approve still
works; a text with a slip stops before the save in the list and in the editor, saves once it is fixed,
and „Zapisz mimo to” saves it as it stands, after „Zapisz i następny” too, then opens the next row (#1571); and the editor's
"Zapisz i następny" (#1490): three presses through an untranslated search, the last row of a page to
the first row of the next, and an approved row passed with no edit that stays approved; a save from the list on an approved row, with the same text, which changes nothing (#1589), and with a new text, that keeps it approved until the change is approved (#1384); the same row open in two tabs, where the second save is refused and its second press saves, and Back, which brings a typed text back only while the row shows the same Polish (#1589); "Następny"
(#1585) on an empty untranslated row, which opens the next row and saves nothing, and the editor's
save row on a phone, on the slip stop too (#1571); and the copy of one text into every row with the same English and no approved translation (#1587, #1648), with the
save row on a phone at a five-digit count and on the slip stop, six buttons since #1571, and at 360 px with the longest label (#1582). The editor's approve row and its panel head stay on one line on a phone (#1384). The editor's history puts an older version back, and with a long text it fits a phone (#50). An author with a 150-letter name does not make the list scroll sideways at 1366 and 1920 px, where the name is cut and its tooltip holds it whole, and the editor wraps the name inside its Polish panel (#1544). The list flows and the editor flows seed
their rows once per stack through the import page as the seeded admin, in one shared import
(`Infrastructure/TranslationRowsSeed.cs`), because an import removes every row it does not carry
(ADR-0009 §5 amendment). The glossary flow adds a term, stops one save on it, and checks that Back never puts
an old text next to a newer version (#1369). The catalog flow searches, sorts and turns the page, the
page never scrolls sideways, and what is typed into its form while it loads stays there: a lock on a table
(`HoldTranslationTableAsync`) holds the answers back (#369). `Infrastructure/CatalogSeed.cs` uploads its quests as a
small zip through `/import-export`, as the admin. The flow of that upload checks a refusal, the counts, that a
double click sends the zip once, and that the button works again after a stopped upload and when the browser or
Blazor brings the page back (#1952). An import replaces every quest and deed, so another flow that imports a zip must carry these too. The start page's
flow goes from a zone to a quest and back, opens a zone with parts, and types into the search box: with no accent, with
no match, before the names load, and with our script file blocked (#1974). The sums of the catalog on „Panel” agree with
the start page, and a click on one scrolls to its closed group there (#372). The flow of one
quest goes from the list to its page and to the editor and back, ticks the saved text with „Zaznacz gotowe” and
approves it, and Back never puts an old tick on a newer text (#370). Another quest is walked text by text in the
editor, from a filtered catalog list and back to the same list, and a typed text does not follow a link to another
text (#371). One quest goes all the way: the admin's upload, a translator's two saves, the admin's approval and the
players' file, and the upload alone changes no translation row and builds no file (#373).
Topology, local runs and image clean-up: the project's `README.md`.

The website and the auth host run in `Testing`, so their real CSP is on (#693, #1683). The base class
collects the violations in `CspViolations`; a flow that wants its pages checked asserts that it is
empty. Under this CSP, `WaitForFunctionAsync` needs a function (`() => …`): a plain expression throws an
`EvalError` when the condition is not true yet, and adds a violation of its own.

Locators follow Playwright's guidance: `GetByRole` / `GetByLabel` first, `data-testid` only where
an element has no stable accessible name (`Infrastructure/Locators.cs`).

## Rules for both E2E suites

- **Off the PR gate by name.** The projects are named `…E2E.Tests` (not `*.Tests.Unit` /
  `*.Tests.Integration`), so the `pr-verify.yml` / `ci.yml` test globs skip them. They run through
  `.github/workflows/e2e.yml` (jobs `e2e` and `e2e-frontend`): by hand with `workflow_dispatch`, and
  on their own only on Dependabot PRs that touch `Directory.Packages.props`,
  `.config/dotnet-tools.json`, a Dockerfile (CI-03 / #433) or `compose.hetzner.yaml` (its RabbitMQ
  pin, #1739). Or run them locally. The solution
  build compiles them, so the zero-warning gate still covers them.
- **Containers start from image IDs, never from tags (#884).** A fixed tag let a second worktree's
  build move the tag while the first run was starting its containers, so that run tested the other
  worktree's code. `tests/Shared/E2EWorktree.cs`, linked into both projects, builds with
  `--iidfile` and hands each container the ID its own build produced. The tag only names the
  worktree (`<repository>:<suite>-<folder>-<8 hex of the solution path>`, label
  `lotrokoniecdev.e2e`), so `SKIP_DOCKER_BUILD=true` reuses this worktree's images. Never start a
  container from a tag, and never give a fixture its own copy of the build loop.
- **One run of a suite per worktree at a time.** A second run in the same worktree takes the tag,
  Docker's containerd store deletes the first run's image, and that run fails with
  `pull access denied for sha256` (#889).

## N-1 schema seam (integration factories — ADR-0024)

Both API integration factories carry `N1CompatSchemaSeam` (twin copies: keep them in sync). When
`N1_COMPAT_SCHEMA_SCRIPTS_DIR` is set, the factory applies a pre-generated idempotent HEAD schema
script (`translation.sql` / `auth.sql`) to its fresh PostgreSQL container before its own
`MigrateAsync()` (which then does nothing), so the suite runs **its** code against a **newer**
schema. Only `scripts/n1-compat.sh` (the N-1 proof, `n1-compat.yml`) sets the variable; normal
runs are untouched. Every misconfiguration throws. Keep `TRUNCATE … CASCADE` in test resets: a
plain TRUNCATE breaks once a newer schema adds a referencing child table. A new integration suite
with its own DbContext must adopt the seam (a new script file name and the same apply call).

## Conventions

- Test class naming: `{ClassUnderTest}Tests`
- Method naming: `MethodName_Scenario_ExpectedResult`
- AAA structure; assertions inline in the test method, never hidden in helpers
- One reason to fail per test (several Shouldly calls for one concept are fine)
- `[Theory]` + `[InlineData]` for boundary/unhappy-path matrices
- Shouldly style only, no raw `Assert.*`
- Never put `?.` in front of a Shouldly call: on a null value, `?.` skips the rest of the line, so
  nothing is checked and the test passes. Write `ContentType.ShouldNotBeNull().MediaType.ShouldBe(…)`,
  not `ContentType?.MediaType.ShouldBe(…)`. Where a null really is a pass, put the null-conditional
  part in parentheses so the check always runs (#887)
- `.Received()` only for side effects invisible in the return value (cleanup, "must NOT have been
  called on validation failure"), never to mirror internal call patterns
- Shared test data builders go in `Shared/` (extend `TestDataFactory`, do not hand-roll bytes)
- A file a unit or integration test reads is a build input. If an inert rule in
  `scripts/ci/classify-changes.sh` matches it (a script under `scripts/`, a root compose file),
  add it to `CODE_INPUTS` there in the same change, with a case in its self-test. Otherwise a PR
  that changes only that file skips the test, and the failure shows up later in someone else's run
  (#1163). The `windows-tests` workflow reads the same `code` verdict, so this holds for a
  `Tests.Infrastructure` test too. Do not point a test at a file that `paths-ignore` in
  `.github/workflows/ci.yml` skips (`docs/`, `.claude/`, the inert Markdown): main never re-runs
  the test after a change to it. The same goes for any other `*.md` file outside `src/` and
  `tests/`: after a green run, a ticket's later commit that changes only such files, `docs/` or
  `.claude/` may be pushed with no new run (`/ticket` step 7, #1748)
- Every test database starts from `PostgresImage.Name` (`tests/Shared/PostgresImage.cs`, linked
  into every suite that starts PostgreSQL), never from its own image tag (#1002)
- Every test broker starts from `RabbitMqImage.Name` (`tests/Shared/RabbitMqImage.cs`, linked into
  every suite that starts RabbitMQ), which reads the servers' one RabbitMQ pin in
  `compose.hetzner.yaml` at run time, so a Dependabot bump of that pin moves every broker (#1739).
  Never give a fixture its own broker image tag. `CaddyProxyFixture` reads the servers' Caddy pin
  from the same file (#1349)
- A test start that creates queues on a new broker does it through `BrokerReadiness`
  (`tests/Shared/BrokerReadiness.cs`), and a host's factory does it before the host starts, so the
  host's consumer never creates them at the same time (#1856). `RabbitMqMessagePublisherTests` lets
  the real publisher create them instead, or a publisher that stopped declaring would stay green
- A test that needs a host outside Development and Testing (because Testing turns the rule off)
  boots it in **Production**, as both boxes run it (`compose.hetzner.yaml`). A Staging row may sit
  next to it, never in its place: a test that boots only Staging stays green when a change breaks
  the rule in Production (#1187)
- Every in-memory host factory overrides `CreateHost` with `HostStartOrder.BuildAndStart`
  (`tests/Shared/HostStartOrder.cs`, linked into the three in-memory host suites), and a new
  `WebApplicationFactory` does the same. Without it, a test that expects a refused start flakes in
  a busy full run (#1040). `HostStartOrderTests` checks the start order on every run
