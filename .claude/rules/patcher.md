---
paths:
  - "src/Patcher/**"
  - "src/Player/**"
  - "tests/LotroKoniecDev.Tests.*/**"
  - "tests/LotroKoniecDev.Infrastructure.Tests.Integration/**"
  - "tests/LotroKoniecDev.DesktopApp.*/**"
  - "installer/**"
  - "*.bat"
  - ".github/workflows/desktop-release.yml"
  - ".github/workflows/windows-tests.yml"
  - "scripts/ci/desktop-release-*"
  - "scripts/tests/desktop-release-*"
  - "scripts/sign-desktop-release.sh"
  - "scripts/tests/sign-desktop-release.tests.sh"
  - "scripts/sign-desktop-installer.ps1"
---

# Patcher and desktop app — detail

The rules are in the root `CLAUDE.md` → "Patcher — stable" and "Project house rules". DAT binary
work goes through the `dat-format-expert` agent.

## Projects

| Project | Role |
|---|---|
| `LotroKoniecDev.Cli` | Spectre.Console commands; resolves paths, reports, maps `Error` → exit code |
| `LotroKoniecDev.Application` | feature slices (`Features/<Area>/`): command/query records + slim handlers + services; `Abstractions/` ports incl. in-house `Messaging/` interfaces |
| `LotroKoniecDev.Domain` | `Result`/`Maybe` monads, `Error` + `DomainErrors`, DAT models (`SubFile`, `Fragment`, `Translation`), `VarLenEncoder` |
| `LotroKoniecDev.Infrastructure` | cross-platform adapters (`net10.0`): forum fetcher, TMS download and discovery, local stores, write and game-process checks, app-update download, Steam's library list and the drive scan's walk (#1682) |
| `LotroKoniecDev.Infrastructure.Windows` | native interop (`datexport.dll`, x86 Windows), DAT handler, the game locator (registry, Steam libraries, drive scan), game launcher, installer start, write rights to a game folder, the check that the app runs from its install folder (#1712) (ADR-0033, 2026-11-18 amendment); it references `Infrastructure`, never the other way |
| `LotroKoniecDev.Primitives` | constants + enums, zero dependencies |
| `tests/LotroKoniecDev.Tests.{Unit,Infrastructure,E2E}`, `tests/LotroKoniecDev.Infrastructure.Tests.Integration` | patcher tests (`Tests.Infrastructure` and `Tests.E2E` run on Windows only; the cross-platform adapters' tests run everywhere) |

The TMS deliberately duplicates the few tiny building blocks it needs (Result/Maybe/Error shapes,
messaging interfaces, in the SharedKernel); consolidating that is an opt-in cleanup, not a mandate.

A warning that a row of the translation file can cause goes through a `PatchWarnings.Category`, and text a
message quotes from that file goes through `TranslationFileQuote`: one file can hold a million bad rows, or
one endless line (#1716).

## Writing the game file (ADR-0085)

- Every open that reads or writes records goes through `DatFileHandler.Open` (`ReadVersion` reads only two numbers
  of the header). It finishes a save that was stopped half way, for reads too, because such a file opens without
  an error and lists thousands of subfiles too few.
- The mark in the header (`DatFileHeader.HasStoppedWrite`) says if a save was stopped, never the journal file
  `<game file>.jrnl`: the launcher leaves one next to a whole file too. Never open a marked file without the journal flag.
- Code that renames or deletes the game file calls `FinishStoppedWrite` first. A rename parts the file from its
  journal, and then nothing can finish it.
- A `Flush` that fails after a text write means the patch failed: save no ledger, snapshot or hash. The font step
  only logs it, and the launch goes on (ADR-0083 §5).
- Replace a subfile with `ReplaceSubFile`, which puts the old bytes back when the write fails.
- Close one open before the next one. The library refuses a second open of the same file, and the file then stays
  locked for the launcher until our process ends.
- An open for writing changes the file even with no write after it. Code that may have nothing to write looks first,
  with a read-only open.
- Every run that goes on to the launcher after the text part also runs the font step (`GameFontService`, ADR-0083). It
  points texts from the three fonts without Polish letters to fonts that have them. The numbers live only in
  `GameFontRule`, and the step never stops a launch.
- A folder that refuses new files is written without the journal, as a known limit (spec 0016).

## The desktop app (M4, ADR-0033)

- The first run finds the game and asks before it uses a folder from outside the allow-list
  (#43, ADR-0069 amendment). „Szukaj ponownie” runs the same search again, and a search started
  while a dropped scan still runs waits for that scan, because a scan cannot be cancelled (#1729).
  The settings window saves `config.json`, and the main window always shows the risk note, whole. It
  shows no launcher notice (#1783).
- The app runs without admin rights and is installed per player, in `%LOCALAPPDATA%\Programs`
  (#1707, ADR-0069 amendment of 2026-12-13). It keeps everything it writes under its own folder
  (`data\`, `updates\`), and one copy runs per PC. Started as administrator, it shows a message and
  ends. Never add a step that needs admin rights: the one exception is the grant below.
- A game folder that Windows protects gets write rights once, with Windows' own `icacls` and after the
  player's choice in the main window: the whole folder, only the text file, or not now (spec 0016,
  "Admin rights for a protected game folder"). Nothing of the choice is saved: the rights on the file are
  the state. Any program of the player can change `config.json`, so every grant goes through
  `GameFolderGuard`, and the question never sits inside a run. A clean start renames the game file, so its
  question offers only the whole folder or not now (spec 0022).
- An install of 0.2.x sits under Program Files with an app that runs as administrator. The installer moves
  it when that app starts it, and the new app copies its `data\` at its first start (spec 0016, "The move
  from Program Files"). The list of old files in the `.iss` is fixed: 0.2.2 was the last such version.
- The main window has one run button, „Graj”. „Spolszczenie” in the settings turns the patch off:
  „Graj” then gives the game a clean English text file, which only the game's launcher can make, and
  starts only the launcher through `StartLauncherCommand`. „Napraw teksty” gives the same clean start
  with the switch on (spec 0022; owner decisions on #1733, which reverse #1668's "no setting turns the
  patch off"). The patch state is cleared only when the launcher's new file is checked, never at the
  move: a file that goes back needs its ledger (ADR-0047 §4). „Graj” works on the app's own copy of the
  translation file, one per game file under `data\games\`, and runs the settled launch flow. It passes
  the main window's progress bar in `GameLaunchingCommand.Progress`, because the CLI's progress port in
  DI prints a line per report.
  A run refuses a close and holds a Windows shutdown or log-off, except during its download, which a
  close stops (#1381, ADR-0033 amendment of 2026-12-23). Never open the game file in that step. Every
  label is Polish (#42; ADR-0033 amendments of 2026-11-18, "Patch and Play", and 2026-12-07, "one
  button").
- No setting chooses the translation server: „Graj” always downloads from
  `TmsConstants.DefaultBaseUrl`, and a hidden setting for testing is ruled out too (#1481, ADR-0033
  amendment of 2026-12-06). Adding one back needs a new owner decision.
- The Inno Setup installer, its release workflow and the update at start: spec 0016 (#45). The
  uninstaller starts the app with `/restore-english`, which only asks whether to give the game back its
  English; a silent uninstall and one that UAC raised never do (spec 0022). The release workflow
  creates the `desktop-vX.Y.Z` tag only after its Windows install test passes and
  the owner approves the run in the `desktop-release` environment (#1637). Every job that creates a
  `desktop-v` tag or its release runs under that environment (ADR-0070, 2026-12-07 amendment;
  `scripts/tests/commit-image.tests.sh` checks it). A re-run of a release run never builds and is never
  signed: the build and take jobs refuse every re-run, the owner's Certum script refuses to sign one, and
  the release job takes one only while its commit is the head of `main` (#1709; ADR-0070, 2026-12-21
  amendment). The owner sets the `desktop-v*` tag ruleset in the browser; no session writes it.
- The owner signs the exe, the uninstaller and the installer with his Certum certificate on his own
  computer, with `scripts/sign-desktop-installer.ps1`, and no workflow logs in to Certum (#1731; ADR-0082,
  amendment of 2026-12-14). The release run's `signed-installer` job takes that installer from the run's
  draft, behind the first approval, and refuses one that names another run in its stamp or that a
  certificate other than the one in `DESKTOP_SIGNER_THUMBPRINT` signed. The `desktop-release` environment
  holds no secret. Never sign a DLL: they are other makers' files. There is no switch for an unsigned
  release. A pull request builds the installer with the same build script and signs it with a throwaway
  certificate, so it cannot prove the owner's computer.
- The owner approves a desktop release only in the browser, and no stored access token may have the
  right to approve one (owner decision of 2026-12-13 on #1443). So no script and no session approves it
  through the API.
- The app runs an update only when the owner's hardware key signed the release's `.sha256`
  (ADR-0080; spec 0016, "Signing"): the owner signs each published release with
  `scripts/sign-desktop-release.sh`, and only after he installed and started it on his own PC
  (owner decision of 2026-12-08 on #1679). The pinned keys live in
  `Application/Features/AppUpdating/desktop-release-signers.pub`, which the app embeds and the
  script reads. That file changes only by ADR-0080 §5 (every release is signed by a key every
  shipped version trusts), and it keeps its path. No text the app shows for a failed or refused
  update tells the player to download an installer by hand (owner decision on #1598), or to turn an
  antivirus off (owner decision of 2026-12-08 on #1679).
- The update runs at start in the start window (`Presentation/Start/`, wired by `AppStart`), with no
  question, before anything of the main window is built (#1679, spec 0016 "Start window"). No type
  in `Presentation.Start` may depend on a main-window type (`DesktopAppStartTests`), and the update
  takes no busy gate. The app waits for the installer's exit code and never closes itself for an
  update. After a failed install over an earlier one, silent or in the wizard, the installer puts back the
  files it changed (the exe first, with retries), and after a silent one it starts the app with
  `/after-failed-update` (never from a Setup that UAC raised, #1707), and that one start skips the update;
  the update record in `{app}\updates` drives the skips. A failed install that could not put every file
  back keeps `install-unfinished.marker` there, which only a successful install deletes, and a player's
  start then installs that version again (#1710; spec 0016, "An install that fails").
- The privacy policy's desktop app section (`PrivacyPolicy.cshtml`, `#desktop-app`) says what the app
  sends and to whom. A change that makes the app call a new address or send something new also
  rewrites every sentence there that it makes false, and moves the page's date, in the same PR. Its
  desktop release is published only after prod serves the new text (#1673).
- The app's log keeps one name, `data\LotroPoPolsku.log`: the error report, the player texts, the privacy
  policy and the release test use it. Never turn on Serilog's rolling, which writes new lines to another
  name. `DesktopLogMover` moves a log over 10 MB aside at a start, and waits while a crash marker holds the
  log's length (#1716).
- An error the player cannot fix offers a report to Sentry next to it (spec 0020, ADR-0081). The app
  builds and posts it itself, without the Sentry SDK. Only the player's click sends one, except a crash
  report the player agreed to send automatically. That consent and the one for usage statistics are asked
  after the main window opens, live in `data\consent.json`, and every automatic send asks the one consent
  gate right before its request (spec 0021, ADR-0081 amendment of 2026-12-14). A new field in a report or a
  session is a new thing the app sends, so the rule above holds for it.

## Run it (Windows; needs LOTRO)

```bash
# `export` only reads and needs NO admin (#629); DAT writes do
dotnet run --project src/Patcher/LotroKoniecDev.Cli -- export                 # DAT → data/exported.txt
dotnet run --project src/Patcher/LotroKoniecDev.Cli -- patch polish           # translations/polish.txt → DAT
dotnet run --project src/Patcher/LotroKoniecDev.Cli -- launch polish          # download (may overwrite translations/polish.txt) → patch if changed → launch; --skip-sync = no download
# or the .bat wrappers: export.bat (no elevation) / patch.bat, lotro.bat (self-elevate)
dotnet run --project src/Player/LotroKoniecDev.DesktopApp                     # desktop app LotroPoPolsku.exe (M4, ADR-0033); never elevated: it then shows a message and ends (#1707)
```

Exit codes (CLI): `0` success, `1` invalid arguments (incl. `ErrorType.Validation`), `2` file not
found, `3` operation failed, `4` cancelled.

## Exceptions that no code caught (#1672)

Both hosts write every exception that no code caught to their log: `UnhandledExceptionLog` in the
desktop app, `CliExceptionHandler` in the CLI (Spectre's handler, the two process-wide .NET events,
and the catch around `Main`). They only write and pick the exit code: they never mark an exception
handled or observed. In the desktop app, an exception that ends the app also leaves
`data\crash-report.json` through `CrashRecorder`, and the next start asks about it once, after the
update and before the main window, or sends it with no question when the player agreed to automatic
reports (spec 0020, spec 0021). A new path that ends the app on an error records it
there too. A task the desktop code starts and nothing awaits goes through
`DroppedTask.Forget`, so its fault reaches the log when it happens; a bare `_ =` is only for a task
that cannot fault, such as the one `ShowDialog` returns.

## Dependency injection in the CLI and the desktop app (#572)

The CLI enables `ValidateScopes` + `ValidateOnBuild` through `ServiceProviderOptions` in its
`TypeRegistrar`. **Spectre command types are registered `AddScoped` and resolved through a single
process-lifetime scope in `TypeResolver`**, because they inject scoped handlers (`AddSingleton` +
a root-provider resolve is a captive dependency that refuses to build). A new CLI command follows
suit. The CLI is `net10.0-windows/win-x86`, so only the Windows-only `Tests.Infrastructure` suite
builds that graph (`CliProgramTests`, #1672), and only the non-required `windows-tests` workflow runs
it in CI (#1450). Changes to it still need a Windows `export`/`patch`/`launch` smoke.

The desktop app (#41) is the same case: `DesktopAppDependencyInjection` validates the same way and
resolves its view models from one app-wide scope. `DesktopAppDependencyInjectionTests` checks that
graph, but only in the Windows-only `Tests.Infrastructure` suite, which only the non-required
`windows-tests` workflow runs in CI (#1450). The cross-platform part of both graphs (Application
plus `AddInfrastructureServices`, with stand-ins for the seven Windows ports) is checked on Linux by
`InfrastructureDependencyInjectionTests`.

## The download URL comes from discovery (#611)

`SyncTranslationFileCommand` takes one input, `TmsBaseUrl`; everything else comes from
`GET {baseUrl}/` with the HATEOAS vendor `Accept` (a plain-JSON request gets a link-less document).

- Discovery is the primary path. The `.endpoint` sidecar next to `polish.txt`/`.etag` is the
  **outage** fallback only: a server that answers but does not advertise `translation-file`, or
  advertises an href off the configured origin, is a refusal, not an outage (no fallback, no
  composed path). A resolved href is re-validated (absolute, https except loopback, same origin as
  the base URL) whether it came from the wire or from disk.
- **Time limits (#1381, spec 0001).** `HttpClient.Timeout` (10 s) covers the connection with the first
  answer, and `TranslationServerContent` applies the same 10 s to each silence inside the body. The file
  has 10 minutes in all, the service document 10 s. A timeout is a network error and the launch goes on
  with the local file; the caller's own cancel leaves both adapters as an `OperationCanceledException`, so
  nobody mistakes it for one. This client alone asks for gzip and brotli, and the size cap counts decoded
  bytes.
- A server that is down must never stop the launch (spec 0001 Q5), so an unresolvable endpoint reports
  `EndpointUnresolvedUsedCache` and the launch continues on the local file; with no local file the
  launch path reports it and exits 2. A failed `.endpoint` write is a logged warning (the next run
  re-resolves it); a failed `Save` of the downloaded file stays fatal.
- The TMS adapters use their own keyed `HttpClient` with **`AllowAutoRedirect = false`**: a 302
  could carry the request off the checked origin, and the redirect target would serve both the body
  and the ETag that hashes it. The forum fetcher keeps redirects: it targets a third-party site.
- **The patcher's one allowed shared reference is `Utilities/LotroKoniecDev.Hateoas.Abstractions`**
  (`MediaTypes.HateoasJson`, and `LinkDto` in tests only), so the vendor media type cannot drift
  between the two ends. The CLI still re-types the link envelope rather than linking
  `TranslationSystem.Contracts`, with a parity test standing in for the compiler.
  `BoundedContextIsolationTests` covers patcher Primitives/Domain/Application/Infrastructure and
  the desktop app's Presentation only: Infrastructure.Windows, Cli and the desktop exe are
  `net10.0-windows`, so nothing mechanically blocks the next reference added there.
