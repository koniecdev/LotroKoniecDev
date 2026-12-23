# ADR-0033: Avalonia UI instead of WPF for the M4 desktop player app

**Status:** Accepted
**Date:** 2026-07-12
**Decision-makers:** Solo maintainer
**Related:** M4 milestone (epic #472; tickets #41–#46), ADR-0001 §2 (handler consumers), `docs/knowledge-base/russian-project.md`

## Context

M4 plans a small desktop player app — two buttons (**Patch**, **Play**) over the existing patcher
Application handlers (`Features/{Exporting,GameLaunching,Patching,PreflightChecking,
TranslationFileSyncing,UpdateChecking}`) plus the M2-20 TMS auto-download. Every M4 artifact
(epic #472, tickets #41–#46, the CLAUDE.md roadmap digest, ADR-0001 §2's "WPF view models later")
says **WPF**. Nothing is implemented yet, and there are no users — the framework choice is free
today and expensive later.

Facts that constrain the choice:

- **The hard Windows lock is native interop, not the GUI.** `DatFile/DatExportNative.cs` P/Invokes
  `datexport.dll` (x86 Windows native, shipped with `msvcp*/msvcr*/zlib1T` runtime DLLs). Patching
  requires a Windows or Wine/Proton process regardless of UI framework.
- **Steam Deck is a real audience and needs no new architecture — only a Wine-tolerant app.**
  LOTRO has no Linux build; on Deck it runs under Proton, and `client_local_English.dat` is a plain
  file inside the Proton prefix. Patching is file I/O: a Windows exe run in the game's prefix
  serves Deck users as-is. The GUI framework alone decides whether that path works.
- **WPF is the one .NET UI framework that closes the Proton path.** It renders through
  milcore/DirectX9 and is notoriously broken under Wine. Avalonia renders through Skia, behaves
  well under Wine, and additionally runs natively on Linux/macOS.
- **The Russian sister project already ran this experiment**
  (`docs/knowledge-base/russian-project.md`, `docs/RUSSIAN_PROJECT_RESEARCH.md` §3): their
  first launcher, Elanor, was **C# WPF** — exactly our current M4 plan. They paid for a full
  rewrite to C++ Qt (Legacy v2 → Legacy 3.0) and today ship Windows (primary) plus Linux/Steam
  Deck via Proton, with tested compatibility across Proton 5.13-6, 6.3-8 and GE-Proton9. Their
  Linux/Steam Deck support is listed in our own research as a lesson worth learning (§9.1.7).
- Avalonia's programming model is XAML + MVVM — near-identical developer experience to WPF for a
  two-button app, so the switch costs ~nothing at this stage.

## Decision

### 1. The M4 desktop app is Avalonia UI, not WPF

Cross-platform .NET, XAML + MVVM, Skia rendering. The epic's shape is unchanged: a GUI shell over
the existing patcher handlers + TMS auto-download, no new backend surface.

### 2. M4 MVP still targets Windows only; the Proton path must stay open

The M4 Definition of Done stays "on a Windows box". Steam Deck support (running the app inside the
game's Proton prefix, as the Russian Legacy launcher does) is an aspiration, not an M4 acceptance
criterion — but no M4 implementation choice may re-close it: no Windows-only APIs in the app
project beyond what the patcher Infrastructure already imposes, and Windows-specific bits (install
path detection via registry, elevation) live behind abstractions.

### 3. Handler consumption follows ADR-0001 unchanged

View models constructor-inject the closed `ICommandHandler<,>`/`IQueryHandler<,>` interfaces
exactly like `LotroKoniecDev.Cli` commands do. ADR-0001 §2's "WPF view models later" now reads
"Avalonia view models" — same pattern, different shell.

### 4. Native Linux is out of scope until an in-house DAT writer exists

A native Linux build cannot call `datexport.dll`. The Russians solved this with their own C++
LotroDat library; our equivalent (a managed DAT writer) is a large, separate, post-MVP effort that
gets its own ADR if it ever earns its keep. Until then, "cross-platform" means "Wine/Proton
friendly", nothing more.

### 5. Naming follows the decision

The milestone reads "M4 — desktop player app (Avalonia)"; epic #472 and its child tickets are
re-titled and re-aligned (M4-06 "WPF tests" becomes headless UI tests via `Avalonia.Headless`).

## Consequences

### Positive

- The Steam Deck/Proton path stays open with zero extra M4 scope — the exact user-base expansion
  the Russian project validated (research §9.1.7).
- If a managed DAT writer ever lands, the GUI is already cross-platform; no Elanor-style rewrite.
- `Avalonia.Headless` enables real UI tests in CI on Linux runners — WPF tests would have been
  Windows-runner-only, like the patcher E2E suite.
- Same XAML/MVVM skillset and the same ADR-0001 consumer pattern; switch cost today is ~zero.

### Negative / Accepted Trade-offs

- Third-party OSS dependency instead of a Microsoft-shipped framework — smaller ecosystem, fewer
  Stack Overflow answers, own release cadence. Accepted: Avalonia is the de-facto standard for
  cross-platform .NET desktop and is actively funded.
- Licensing (verified 2026-07): the framework is **MIT** — free for any app, and AvaloniaUI states
  the core's MIT license is contractually protected. Only the optional **Accelerate** dev tooling
  (VS extension, DevTools, Parcel previewer) is commercially licensed, with a free Community
  Edition; none of it ships in the app. This repo builds with the MIT NuGet packages only
  (Rider's previewer is the independent OSS AvaloniaRider plugin), so no exposure.
- No Windows-native look & feel out of the box (Fluent theme approximates it). Irrelevant for a
  two-button utility.
- "Runs under Proton" is asserted from Avalonia's Skia rendering and the Russian precedent, not
  yet proven for our exe — verifying it on a real Deck/Wine prefix becomes an explicit (post-)M4
  task instead of an assumption.

## Alternatives Considered

### A. WPF (the original plan)

Mature, Microsoft-shipped, the M4 tickets already say it. Rejected. It is the single .NET UI
choice that closes the Proton/Steam Deck path, and the Russian project's Elanor→Qt history is a
paid-for demonstration of what escaping it later costs.

### B. .NET MAUI

Microsoft's cross-platform framework. Rejected. No Linux target at all (Windows/macOS/iOS/Android
only), so it fails the exact motivation for leaving WPF; desktop is its second-class citizen.

### C. C++ Qt (the Russian endgame)

Proven by Legacy 3.0. Rejected. Abandons the whole point of M4 — reusing the patcher Application
handlers 1:1 in-process — and swaps our entire toolchain for a UI shell.

### D. WinForms

Tolerates Wine better than WPF. Rejected. Legacy technology with no cross-platform future and no
MVVM story; if we're choosing for Wine-friendliness anyway, Avalonia gives that plus native Linux.

### E. No desktop app — web frontend only

Rejected. Patching requires local file access and x86 native interop on the player's machine;
that is the entire reason M4 exists.

## Implementation Notes

Nothing is implemented now (M4 is not started); this ADR only re-points the plan:

- Epic #472 + tickets #41, #42, #43, #45, #46 — re-title "WPF" → "Avalonia", align bodies
  (incl. #46: `Avalonia.Headless` test approach).
- `CLAUDE.md` — roadmap digest and M4 mentions updated ("WPF player app" → "desktop player app
  (Avalonia)").
- ADR-0001 §2 — the "WPF view models later" wording is superseded by this ADR (0001 itself is
  otherwise untouched and stays Accepted).
- Future app project lands under `src/Player/` at M4-01; project naming is decided there (done:
  see the 2026-10-21 amendment).

## Amendment (2026-10-21) — the app is two projects, not one

**Ticket:** #41 (M4-01), which was to decide the project naming (Implementation Notes above).

M4-01 put the app in two projects under `src/Player/`:

- **`LotroKoniecDev.DesktopApp`** is the exe, `LotroPoPolsku.exe`. Like the CLI, it is
  `net10.0-windows`, x86 and `win-x86`, because it loads the patcher Infrastructure and, through
  it, `datexport.dll`. It holds only the composition root and the Avalonia start-up.
- **`LotroKoniecDev.DesktopApp.Presentation`** holds the `App`, the windows and the view models. It is
  plain `net10.0` and references Application only.

**Why two.** A `net10.0` project cannot reference a `net10.0-windows` one, and an x86 assembly
cannot load into the x64 test host of a Linux runner. With one x86 Windows project, the Linux UI
tests this ADR counts on (#46) could not exist. The split also makes most of §2 a build rule: in a
plain `net10.0` project the platform analyzer (CA1416) fails the build on a .NET API marked
Windows-only, such as the registry. A P/Invoke into a Windows DLL or a hard-coded Windows path still
compiles there, so those stay a review rule: Windows-only code lives in the exe, behind an interface
the UI injects. The architecture suite adds the rest: the UI never reaches the patcher Infrastructure
or the Cli, and, like the rest of the patcher, never reaches the TMS.

**Tests follow the same line.** `DesktopApp.Tests.Unit` runs the real windows on Avalonia's headless
platform, on any OS. The composition root needs the x86 Windows graph, so its test lives in the
Windows-only `Tests.Infrastructure` suite.

## Amendment (2026-11-17) — every text in the app is Polish

**Ticket:** #43 (M4-03), owner decision of 2026-11-16 on #43, points 1 and 2.

Every text the app shows is Polish: windows, panels, buttons, dialog titles, errors and notices.
There is no language switch, because Polish is the only language (YAGNI). The texts are constants
next to the view model that shows them (`GameFolderTexts`, `SettingsTexts`, `PlayerNotices`), not
resource files, for the same reason.

The patcher's own texts stay English, because they are for the log and the CLI: the locator's
install names and progress lines, and the `DomainErrors` messages. The app never shows them. It
turns each case into its own Polish text.

The English labels #41 put in the main window (Status, Game version, Patch version, Patch, Play)
stay until #42, which wires those buttons and replaces the labels (owner decision 1 on #42).
`requireAdministrator` comes with #1464 instead of #42 (amendment of 2026-11-18).

## Amendment (2026-11-18) — admin rights at start come with #1464

**Replaced on 2026-12-13 (#1707):** the app asks for no admin rights, and a developer needs no elevated
session to run it. See the last amendment.

**Ticket:** #1464 (M4-13); owner decision 2 on #42 (2026-11-16).

The app asks for admin rights once, at start (`requireAdministrator` in `app.manifest`), and never
starts itself again with them. #1464 adds it instead of #42, because an elevated app is safe only
with its files under its own folder, which ADR-0069's amendment of 2026-11-18 sets up in the same
change.

The 2026-10-21 line holds for the new code. The single-copy rule (`RunningCopyClaim`) is plain code
in Presentation, behind `IRunningMutexOpener`, so `DesktopApp.Tests.Unit` tests it on Linux. The
Windows parts sit in the exe: the mutex adapter and the second copy's message, a `MessageBoxW`
call shown before Avalonia starts. Wine has `MessageBoxW`, so the Proton path in §2 stays open.

For developers, `dotnet run` and Rider's Run of the app need an elevated session from now on;
otherwise Windows refuses to start it (error 740).

## Amendment (2026-11-18) — Patch and Play

**Ticket:** #42 (M4-02); owner decisions on #42 of 2026-11-16, 2026-11-18 and 2026-12-06.

- **The view model composes the steps itself**, as the CLI's `launch` composes the sync and the
  launch: the download (`SyncTranslationFileCommand`), the app's copy of the translation file, then
  `PatchIfNeededCommand` for Patch or `GameLaunchingCommand` for Play. §3 holds: the handlers are
  injected closed. The view model also injects four ports where no rule needs a handler:
  `IGameProcessDetector` for the check that the game is not running and, with `IGameLauncher`, for
  Play with auto-patch off; `IDesktopPatchWorkspace` for the copies under `data\`, as
  `GameFolderViewModel` injects `IDatFileLocator`; and `ISessionEndHold` for the shutdown hold
  (below).
- **Patch runs the launch's patch steps without the launch.** The steps that patch when the
  translation file changed, and otherwise repair the subfiles a game update replaced (spec 0012
  Tier 0), moved out of `SimplifiedGameLaunchingStrategy` into `IPatchIfNeededService`. The launch
  calls it with no progress, so the CLI prints what it printed before; the Patch button passes the
  progress bar.
- **With auto-patch off, Play uses no translation file.** It checks that the game is not running and
  starts the launcher: no download, no copy, no Tier 0 repair. Owner decision 3 of 2026-11-18 (a
  missing override stops Patch and Play) is about a file the run uses, so it does not stop this
  Play.
- **The game's exit is not tracked.** The launch does not wait for the game (the settled flow), so
  Play's last status says that the launcher started, and the buttons come back at once.
- **A close waits for a run.** Closing the last window ends the app, and the end of its one scope
  disposes the game file's handler, which closes the native handles while a write may still be
  going. So the main window refuses every close during Patch or Play, with a Polish line. A close
  during an update download is not refused. The update's own shutdown is a forced close, which
  ignores the refusal, and it never overlaps a run, because both take the busy gate.
- **Windows' shutdown or log-off waits for a run too** (owner decision on #42 of 2026-12-06). It
  reaches the lifetime's `ShutdownRequested` before any window closes, and the splash hand-over
  cancels it while a run goes. Avalonia answers Windows' question from a hidden window of its own,
  with no reason, so the run also starts an `ISessionEndHold`: the exe's Windows adapter makes the
  main window say no too and sets the reason „Trwa nakładanie spolszczenia” on it, and ends both
  when the run ends. Windows-only code lives in the exe (§2), so the rule that answers the message
  sits in Presentation and the native calls in the exe. A failure there is logged and never stops
  the run. Windows can still end the session: the player may choose "Shut down anyway", and a
  critical shutdown is not held. Whether Windows lists the hidden window as a second entry with no
  reason is checked by hand on Windows.
- **A run that applies no row records no translation file.** Patch shows it as a failure (owner
  decision on #42 of 2026-12-06), and the stored hash goes, so the next run patches again. When the
  translation file changed, the old hash goes before the patch writes, because the patch replaces
  the snapshot (spec 0012 Tier 0, "Built" notes). The CLI's `launch` shares the step: it records no
  hash either, still starts the game and says that nothing was applied.
- **Each game file has its own patch state** under `data\games\` (ADR-0069 amendment of 2026-11-18,
  item 2), so one install's ledger and stored hash never judge another.
- **The busy gate covers every write:** Patch, Play, the update, the settings window's save and the
  first-run panel's save.

## Amendment (2026-11-18) — the patcher Infrastructure is two projects

**Ticket:** #1321 (M4-07).

The 2026-10-21 amendment split the app along the platform line. This one does the same one layer
down. A project has one target, so one Windows file made the whole patcher Infrastructure
`net10.0-windows`/x86: its network and storage adapters built only for Windows, their tests ran only
on Windows, and the Linux CI never ran them.

- **`LotroKoniecDev.Infrastructure`** is plain `net10.0` AnyCPU: the network clients, the storage
  adapters, the diagnostics and the app-update workspace. `AddInfrastructureServices()` registers
  them.
- **`LotroKoniecDev.Infrastructure.Windows`** is `net10.0-windows`, x86. It holds the six native
  DLLs (`datexport.dll`, the msvc runtimes, `zlib1T.dll`) and the Windows adapters: `DatExportNative`,
  `DatFileHandler`, `DatFileLocator`, `GameLauncher` and `InstallerFileOpener`.
  `AddWindowsInfrastructureServices()` registers its five ports: `IDatFileHandler`,
  `IDatVersionReader`, `IDatFileLocator`, `IGameLauncher` and `IInstallerFileOpener`. A Linux host
  (#1322) registers only the cross-platform part and puts stand-ins in place of those five.

A `net10.0` project cannot reference a `net10.0-windows` one, and the Windows registration does not
call the cross-platform one either. So each host on Windows (the CLI and the desktop exe) references
both projects and calls both registration methods, and a Linux host calls one: the list of what a
host registers is written in the host. A host that forgets a call fails `ValidateOnBuild` at start.

**The placement rule.** A class goes to the Windows project when it calls a Windows-only .NET API or
a Windows DLL, or when it starts a Windows program. Everything else stays cross-platform. That
includes `GameProcessDetector`: it looks for the game's Windows process names through
`Process.GetProcessesByName`, which runs on every OS, and where no such process runs it answers "not
running". It also includes a class whose promise holds everywhere while one edge case depends on
Windows: `WriteAccessChecker` reads the sharing-violation error code, and `AppUpdateWorkspace` leaves
a folder Windows will not delete. The test of that edge case stays in the Windows-only suite.

**What enforces it.** CA1416 fails the build on a Windows-only .NET API in a `net10.0` project, and
NU1201 stops a `net10.0` project from referencing the Windows one. `PatcherPlatformTests` in the
architecture suite now covers the P/Invoke half of the 2026-10-21 review rule: no patcher `net10.0`
assembly may declare a P/Invoke (into any library, not only a Windows DLL) or use `NativeLibrary`.
A hard-coded Windows path still compiles anywhere, so that half stays a review rule, and so does
"starts a Windows program": starting a process is a cross-platform .NET API.

**Tests follow the same line.** `LotroKoniecDev.Infrastructure.Tests.Integration` (`net10.0`, in the
Linux gate) tests the cross-platform adapters, and it builds the Application and Infrastructure
registrations with stand-ins for the five Windows ports. `Tests.Infrastructure` keeps the Windows
adapters' tests, the tests that need Windows file semantics (an ACL, a sharing violation, a folder
Windows will not delete while a file in it is open) and the desktop exe's tests.

§4 is unchanged: the player app is still a Windows exe, and `datexport.dll` still needs one.

## Amendment (2026-12-06) — no setting chooses the translation server

**Ticket:** #1481 (M4-14); owner decisions on #1481 of 2026-11-19.

The desktop app has no setting that chooses its translation server. The address is built in: Patch
and Play always download from `TmsConstants.DefaultBaseUrl`. The settings window has no address
field, `config.json` has no address key, and there is no hidden setting for testing either. A later
ticket that wants a server setting in the desktop app needs a new owner decision and an amendment
that replaces this one.

- **Why.** No player needs the field: the player installs one program, clicks Play and never types
  a server address (wiki, `Wersje-systemu`). But a field that can send the app to any server looks
  like a backdoor we left in on purpose, and someone could talk a player into using it ("type this
  address, the translation is better there"). That server could then put any text into the game,
  for example a phishing link. The per-row source guard (ADR-0047) does not stop it: the source
  digest is a plain SHA-256 of the English text, with no key, so anyone with the English file can
  compute it. The app's own updates come from GitHub releases, not from this address (spec 0016),
  so the field could never install code.
- **The root URL is built in, not configuration.** For the desktop app, ADR-0041 §2's "one root URL
  per service" is this constant. The app still finds every endpoint by rel in the service document
  there, and the discovered link and the `.endpoint` fallback must keep that origin (#611), so every
  download ends at our server.
- **What it reverses.** In the owner decision on #43 of 2026-11-16, the address part of decision 2
  (the settings window keeps a server address field) goes, and so does decision 3's default for that
  field. The rest of decision 3 still holds: the address is `TmsConstants.DefaultBaseUrl`, with no
  second constant.
- **An old `config.json`.** A file with a `serverAddress` key loads normally, with every other value
  kept. The store reads only the fields it knows, so the key is ignored with no note and no log
  line, and the next save leaves it out. No desktop release had shipped, so no player had the field.
- **The player's own file stays** (owner decision on #43, point 2). It is a path the player picks
  and sees in the settings window. It is read again on every run and may be a network share, so it
  can carry hostile text too. #1456 reviewed it on 2026-12-13: #1714, #1715, #1716, #1711 and #1656
  (`docs/security/pre-launch-review.md`, flow 4).
- **The CLI is not part of this change.** Its `--tms-url` option stays.

## Amendment (2026-12-07) — one button, „Graj”

**Ticket:** #1668 (M4-19); owner decisions on #1668 of 2026-12-07.

The main window has one run button, „Graj”. The „Nałóż spolszczenie” button is gone, and so is the
settings checkbox „Nakładaj spolszczenie przy uruchamianiu gry” with its setting. „Graj” always does
what it did with the checkbox on: it downloads the translation (or uses the player's own file),
applies it when it changed, repairs what a game update replaced, and starts the launcher. Two equal
buttons made a new player guess which one to click, and the wiki describes one click (`Wersje-systemu`).
This amendment replaces these parts of the 2026-11-18 "Patch and Play" amendment:

- **The view model runs one flow.** It composes the download (`SyncTranslationFileCommand`), the
  app's copy of the translation file and `GameLaunchingCommand`. It injects three ports where no
  rule needs a handler: `IGameProcessDetector`, `IDesktopPatchWorkspace` and `ISessionEndHold`.
  `IGameLauncher` is not one of them any more: only the launch's strategy starts the launcher. This
  replaces the first bullet.
- **The launch command carries the caller's progress.** `GameLaunchingCommand` has an optional
  `Progress`, and the strategy hands it to `IPatchIfNeededService`. The app passes the main window's
  progress bar. The CLI's `launch` passes nothing, so it prints what it printed before. The other
  handlers that report (`ApplyPatchCommandHandler`, `ExportTextsQueryHandler`,
  `InstallAppUpdateCommandHandler`) still take the port from DI. The launch cannot: in the CLI that
  port prints a line per report, and `launch` prints none. `PatchIfNeededCommand`, its handler and
  its validator had no caller left, so they are gone. This replaces the second bullet.
- **What the bar shows.** The bar moves with no percent while „Graj” checks the game, downloads and
  copies the file. `IPatchIfNeededService` reports 0% right before each write (a patch of a changed
  file, or a repair), the patcher then reports every 1000 accepted rows (rows that passed its checks,
  written or not yet), and the run ends at 100. A write under 1000 rows goes from 0% to 100. A run
  that writes nothing keeps the moving bar until it ends at 100. The 0% report reaches only a caller
  that passes a progress, and the CLI's `patch` never calls that service, so no CLI output changes.
- **No setting turns the patch off.** The third bullet ("With auto-patch off…") goes. An old
  `config.json` with an `autoPatch` key loads with every other value kept: the store reads only the
  fields it knows, so the key is ignored with no note, and the next save leaves it out (the same
  rule as `serverAddress` in the amendment above). No desktop release had shipped, so no player had
  the key.
- **A run that applies no row.** The hash rule of the 2026-11-18 bullet stays: the translation file
  is not recorded, so the next run patches again. The launcher still starts, and „Graj” ends at 100
  with its warning text, as Play did (#42). "Patch shows it as a failure" goes with the button.
- **The game's exit, a close, Windows' shutdown and the busy gate.** In those bullets, "Play" and
  "Patch or Play" now read "„Graj”" and "a „Graj” run", and "the buttons come back at once" reads
  "the button comes back at once". The busy gate covers „Graj”, the update, the settings window's
  save and the first-run panel's save.

**What it reverses.** Decision 2 on #43 of 2026-11-16, as far as it kept an auto-patch checkbox that
is on by default, and #42's Patch button. Whether „Graj” works for a game installed through Steam is
not checked. If it does not, a way to apply the translation without starting the game comes back as
its own ticket.

**Alternatives that were not chosen.**

- *The view model runs `PatchIfNeededCommand`, then starts the launcher itself.* It keeps a second
  copy of the launch order in the app, next to the strategy the CLI uses, and keeps `IGameLauncher`
  in the view model and a command only the app uses.
- *The launch handler or strategy takes the progress port from DI.* In the CLI that port prints a
  line per report, so `launch` would print new lines.
- *A keyed progress port in each host.* More wiring in two hosts for what one optional property does.
- *A flag on the command, with the strategy taking the port from DI.* The command stays plain data,
  but the strategy would hold the CLI's printing port and depend on a flag to stay silent.
- *`PatchingService` reports 0 at the start, or more often.* The CLI's `patch` prints a line per
  report, so its output would change for no player need.
- *The view model switches the bar to a percent before the launch call.* A run that writes nothing
  would show a still 0% next to steps that write nothing, and the view model cannot know whether a
  write will happen.

## Amendment (2026-12-08) — the update runs in a start window, before the main window

**Ticket:** #1679 (M4-23).

The owner decision of 2026-12-08 on #1679 replaces point 4 of the owner decision of 2026-11-16 on
#45: the app updates itself at start, with no question, the way Discord does. Spec 0016 ("Start
window", "Update", "An install that fails") holds the flow; this amendment changes what the
earlier amendments say about the app's windows.

- **A start window comes first.** The splash of #41 becomes the start window
  (`Presentation/Start/`, wired by `AppStart`). It runs the update check, and the update when there
  is one, before anything of the main window is built. The main window is built from the same
  app-wide scope only when the start window hands over. One DI graph is enough: validation builds
  call sites, not instances, so the main window's view models are built only when resolved. No type
  in `Presentation.Start` depends on a type of the main window, and an architecture test
  (`DesktopAppStartTests`) checks it.
- **The update is outside the busy gate.** It runs before the main window exists, so „Graj” cannot
  overlap it. "The busy gate covers every write: Patch, Play, the update, …" (2026-11-18) and "The
  busy gate covers „Graj”, the update, …" (2026-12-07) now read without "the update".
- **A close waits for a run** (2026-11-18): "A close during an update download is not refused. The
  update's own shutdown is a forced close, which ignores the refusal, and it never overlaps a run,
  because both take the busy gate." goes. The app no longer closes itself for an update: the start
  window waits for the installer, and the installer's Restart Manager closes it. The start window
  refuses only the player's own close, and only while it checks, downloads or starts the installer
  (owner decision of 2026-12-08 on #1679); a Windows shutdown, a log-off and the Restart Manager's
  close always pass.
- **Windows' shutdown or log-off waits for a run too** (2026-11-18): "the splash hand-over cancels it
  while a run goes" now reads "the start window's hand-over to the main window wires the hold, which
  cancels it while a run goes".

**Alternatives that were not chosen** (spec 0016, "Alternatives considered"): a second DI graph only
for the update, which guards only against a fault in the graph that fails on every machine and that
the release smoke test stops; a separate updater exe, which costs a second runtime, manifest and
shortcut target; side-by-side version folders, which need a launcher project and a one-time move.

## Amendment (2026-12-13) — no admin rights, and a sixth Windows port

**Ticket:** #1707 (M4-25); owner decisions of 2026-12-13 there.

The app runs without admin rights and is installed for each player in their own profile. ADR-0069's
amendment of the same day holds the decision and its risks, and spec 0016 the behaviour.

- A game folder that Windows protects gets write rights once, through Windows' own tool. That is a patcher
  use case (`Application/Features/GameFolderAccess/`), and the start of the tool is a sixth Windows port,
  `IGameFolderGrantor` in `LotroKoniecDev.Infrastructure.Windows`. The CLI registers it too and never calls
  it.
- The question sits in the main window above „Graj” (`GameFolderAccessViewModel`), between two runs and
  never inside one, so it stops neither a close nor a Windows shutdown.
- The check of a start as administrator and its message sit in the exe, like the single-copy message.
  `dotnet run` and Rider's Run need no elevated session any more; an elevated one gets that message.

## Amendment (2026-12-15) — „Spolszczenie” turns the patch off, and „Napraw teksty”

**Ticket:** #1733 (M4-30); owner decisions in its body (2026-12-14) and in its "Owner decision" comment
(2026-12-15). Spec 0022 holds the behaviour.

- **A setting turns the patch off again.** „Spolszczenie” in the settings window (`translationEnabled` in
  `config.json`, on when it is missing). This reverses the bullet "No setting turns the patch off" of the
  amendment of 2026-12-07 and decision 2 on #1668. Unlike the checkbox #1668 removed, off does not leave
  old Polish in the game: „Graj” first gives the game a clean English text file, which only the game's
  launcher can make.
- **A second starter of the launcher.** With the switch off, and right after a clean start set the game
  file aside, „Graj” starts only the launcher, through `StartLauncherCommand`, from the game folder. Every
  other start still goes through `GameLaunchingCommand` and its strategy, so the launch order stays in one
  place, and the view model still does not inject `IGameLauncher`.
- **The clean start is a patcher use case** (`Application/Features/CleanStart/`). `SettleCleanStartCommand`
  decides at the next „Graj” whether the launcher's new file stays. The cross-platform port
  `ICleanStartFiles` renames and deletes the game files and keeps two markers per game under
  `data\games\<key>\`. The view model injects it next to its other three ports.
- **The uninstaller starts the app with `/restore-english`.** That start reads the flag before anything
  else, ends quietly when UAC raised it or another copy runs, never builds a window, never runs the update
  and asks nothing but „Przywrócić angielską wersję gry?” in a Windows message box. It runs
  `EnglishRestoreQuestion` (Presentation), which settles a clean start left half way through
  `SettleCleanStartCommand`, as the next „Graj” would, before it asks, and then acts through
  `RestoreEnglishCommand`.

**Alternatives that were not chosen.**

- *The uninstaller's logic in Inno Setup's Pascal, as the ticket first said.* It would need its own reader
  of `config.json`, its own check for a running game and a note file to tell the app that a game's patch
  state must go. None of it can be unit-tested, and the silent uninstalls in CI never reach it.
- *A flag on `GameLaunchingCommand` that skips the patch.* Its translation and version paths would mean
  nothing then, and the CLI's command would carry a setting only the app has.
- *`IGameLauncher` back in the view model.* The amendment of 2026-12-07 took it out so that one place
  starts the launcher in the normal flow; a command keeps the view model composing handlers.
- *English from the translation server.* The `||` file carries no English, and the server's English can be
  older than the game's (ADR-0047).

## Amendment (2026-12-19) — the Windows project may use the cross-platform one (#1682)

**Ticket:** #1682 (M4-24).

The game search now reads Steam's library list and walks the drives folder by folder. Neither calls a
Windows-only API, so by the placement rule of 2026-11-18 that code goes to `LotroKoniecDev.Infrastructure`,
where the Linux gate tests it. `DatFileLocator` stays in `LotroKoniecDev.Infrastructure.Windows`, because it
reads the registry, and it uses that code. So `Infrastructure.Windows` now references `Infrastructure`.

- Only this direction is allowed. NU1201 still stops a `net10.0` project from referencing the Windows one,
  so the reference cannot turn into a cycle.
- The two registration methods stay apart: `AddWindowsInfrastructureServices()` still does not call
  `AddInfrastructureServices()`, and each host on Windows calls both.
- No host gains an assembly: the CLI, the desktop exe and `Tests.Infrastructure` already referenced both
  projects.

## Amendment (2026-12-21) — a seventh Windows port (#1712)

**Ticket:** #1712; owner decision of 2026-12-21 there.

The update check asks whether the running program is the installed app, so a copy of it in another folder
stops updating the real install at every start. The check reads the player's registry and resolves paths with
a Windows call, so it is a seventh Windows port, `IInstalledCopyCheck`, with its adapter in
`LotroKoniecDev.Infrastructure.Windows`. The CLI registers it too and never calls it, and the Linux DI test
gets a stand-in for it. Spec 0016, "A copy of the app", holds the rule.

## Amendment (2026-12-23) — a close stops the download (#1381)

**Ticket:** #1381; owner decision of 2026-12-23 there.

„Graj” now waits up to 10 minutes for a slow translation file (spec 0001, "Distribution — the cacheable
translation file"). A window that refuses to close for that long would be wrong, and during the download the
reason for the refusal does not hold: no game file is open, so no native handle can close under a write.
This changes two bullets of 2026-11-18, "A close waits for a run" and "Windows' shutdown or log-off waits for
a run too", with their later edits:

- **During the download every close works at once.** It cancels the download, the window closes and the app
  ends, whatever the reason of the close. Nothing after the download runs: no copy, no patch, no launcher.
  A Windows shutdown, a log-off and the Restart Manager's close are not held then.
- **The rest of the run refuses a close and holds a shutdown, as before.** The owner's words are "from the
  moment the app starts to write to the game". The app reads them as "the download has ended", because only
  short steps on this computer lie between the two. The steps before the download refuse a close too: they
  give the rights to the game folder and set the game file aside.
- **A run that downloads takes its `ISessionEndHold` twice**, before the download and after it. A shutdown
  that Windows asked for before the download is held, as before. The hold ends when the download starts; what
  Windows' "this app is preventing shutdown" screen shows from then on is not checked.
- **A cancelled download never counts as a failed one.** The caller's cancel leaves both HTTP adapters as an
  `OperationCanceledException`; only a timeout is a network error that goes on with the earlier file.
- **After 5 seconds the status says what the app waits for.** The bar stays without a percent: the server
  sends no length with a compressed file.
- **The game can start during a long download**, so the run checks again after the download and the copy into
  the app's own working file, before it removes the mark of a clean game file.
- **The close can end the process in the middle of the save**, so `TranslationFileCache.Save` replaces the
  file and its `.etag` each in one step. Only while another program holds the file open, which stops that
  step on Windows, it writes in place, as before.

**Alternatives that were not chosen.**

- *The same wait with no way to close the window*, *a button that skips the download*, and *a limit of about
  30 seconds for a player with an earlier file.* The owner did not choose them. The button can come later.
- *Refuse the first close, cancel, and close the window when the run has ended.* It needs an event, a flag
  and a text, a stuck step would keep the window open, and it does not protect the save from a Windows
  shutdown.
- *Launch with the earlier file and finish the download in the background.* A player who closes the app after
  „Graj” would lose the download every time, and a first run has no file to launch with.
- *Download before the run's first change in the game folder*, so one hold would be enough. A clean start
  starts only the launcher, with no download (spec 0022, R5), so „Napraw teksty” would wait for a file it
  does not use.

## References

- `docs/knowledge-base/russian-project.md` + `docs/RUSSIAN_PROJECT_RESEARCH.md` §3, §9.1 —
  Elanor (WPF) → Legacy v2/3.0 (Qt), Proton compatibility matrix, lessons list
- Epic #472 (M4 tracking), tickets #41–#46
- ADR-0001 — slim SRP handlers (consumer pattern the view models follow)
- ProtonDB — LOTRO on Linux/Steam Deck: https://www.protondb.com/app/212500
- Avalonia UI: https://avaloniaui.net/
