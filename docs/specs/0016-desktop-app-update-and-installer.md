# Spec 0016: Desktop app installer and self-update

- **Status:** Implemented
- **Date:** 2026-11-16
- **Author:** koniecdev
- **Ticket:** #45 (M4-05)
- **Amended:** 2026-11-18 by #1464 (M4-13): admin rights at start, every file of the app under its
  own folder, one running copy. See "Where the app keeps its files". 2026-12-07 by #1637 (M4-17):
  the publish waits for the owner's approval in the `desktop-release` environment. See "Publish".
  2026-12-07 by #1598 (M4-16): the app installs only a release the maintainer signed with a
  hardware key, and offers only one that carries a signature file. See "Release assets", "Update",
  "Signing" and ADR-0080. 2026-12-08 by #1679 (M4-23): the update runs at start in a start window,
  with no question, before the main window is built; a failed silent install puts the app back and
  starts it; the maintainer signs a release only after he installed and started it. 2026-12-13 by
  #1443 (M4-10): the workflow signs the exe, the uninstaller and the installer with the owner's Certum
  certificate, and the owner approves a release twice. See "Release workflow", "Installer" and
  ADR-0082. The owner
  decision of 2026-12-08 on #1679 replaces point 4 of the owner decision of 2026-11-16 on #45 ("it
  asks"). See "Start window", "Update check", "Update", "The update record", "A silent install that
  fails" and "Signing". 2026-12-13 by #1674 (M4-21): after a crash, the start window asks about an
  error report once the update is done, and closing that question opens the main window (spec 0020).
- **Related:** ADR-0080 (the signature on updates), ADR-0082 (the code signature), ADR-0070 (amended
  2026-11-16 for desktop releases, 2026-12-07 and 2026-12-13 for their approvals), ADR-0033 (the two desktop projects), ADR-0067 §7 (GitHub is
  outside our trust boundary), ADR-0069 (amended 2026-11-18 for the app's folders), wiki
  `Wersje-systemu`, #42 (the Patch and Play buttons), #43 (settings), #1443 (signing), #1321 (moves
  the patcher's network adapters to a cross-platform project). Sibling slice to mirror:
  `Application/Features/TranslationFileSyncing/`.

## Business context

A player must install one program and play in Polish, with no .NET to install and no `.bat` files
(wiki `Wersje-systemu`, 1.0 point 1). The desktop app (M4) is that program, but today it is only a
single exe that a player has to copy by hand, and nothing tells them when a new version exists.
The owner's decisions on #45 (2026-11-16, two `Owner decision` comments) fix how it ships and how
it updates.

## Goal

A player installs the app with a normal Windows installer and removes it from Windows settings.
When a newer signed version is out, the app installs it at start, with no question, the way Discord
does (#1679). A failed update never blocks the game.

## In scope

- An Inno Setup installer, in Polish, for all users, with a desktop shortcut, a Start Menu entry and
  an uninstaller.
- A GitHub Actions workflow that builds, tests and, after the owner's approval, publishes a desktop
  release from "Run workflow" on `main`, and runs the same build and install test on pull requests
  that touch the app.
- The update check at start and the update itself (download, SHA-256 check, run the installer).
- The ADR-0070 amendment, the runbook section "Cutting a desktop release", the CLAUDE.md lines and
  one sentence in the wiki page `Wersje-systemu`.

## Out of scope

- Windows SmartScreen's trust in a new file. Since #1443 the files are signed, so Windows names the
  publisher, but SmartScreen can still warn until enough people have run the file (ADR-0082).
- Admin rights at start, the native libraries next to the exe and a download folder only admins
  can write: #1464 added them later (see "Where the app keeps its files"). Every copy now runs as
  admin, so an update shows no UAC prompt.
- The Patch and Play buttons and their use of the shared busy gate: #42 (a comment on #42 names the
  gate).
- Restoring English game files on uninstall: no such feature exists, and the uninstaller never
  touches the game folder.

## Business rules & edge cases

### Version numbers

- The desktop app has its own numbers, separate from the server's `vX.Y.Z` releases. A desktop
  release is the tag `desktop-vX.Y.Z` plus a GitHub Release with the same name. The first one is
  `desktop-v0.1.0`.
- **Grammar** (one parser for the tag and for the version the app was built with):
  `^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$`. No leading zeros, no
  pre-release suffix, each part at most nine digits so it fits an `int`. Versions compare part by
  part.
- **0.0.0 is a developer build.** A build that was not stamped by the release workflow (a local
  build, a PR run) carries 0.0.0 and never checks for updates. A value that does not parse counts as
  0.0.0. The release workflow refuses to publish 0.0.0.
- The exe carries its version as the assembly metadata `DesktopVersion`, set from `$(Version)`. The
  csproj sets `<Version>0.0.0</Version>`; the release workflow overrides it with `-p:Version=X.Y.Z`.

### Release assets (a contract every shipped app keeps)

- `LotroPoPolsku-Setup-X.Y.Z.exe`: the installer.
- `LotroPoPolsku-Setup-X.Y.Z.exe.sha256`: one line, in `sha256sum` format: 64 lower-case hex
  characters, two spaces, the installer's file name, a line feed. ASCII, no byte order mark. The app
  accepts upper-case hex too, ignores a leading `*` before the name (binary mode) and trailing
  whitespace, and refuses a file that names another file.
- `LotroPoPolsku-Setup-X.Y.Z.exe.sha256.sig`: the maintainer's signature over the `.sha256` file,
  armored as `ssh-keygen -Y sign` writes it (at most 4 KiB; ADR-0080). It is uploaded after the
  release is published, so a release has it only once the maintainer signed it (see "Signing").
- A release that lacks any of the three assets is never offered.

### Release workflow (`.github/workflows/desktop-release.yml`)

- **Trigger:** `workflow_dispatch` with the inputs `version` (required) and `notes` (optional), and
  `pull_request` on the paths that build into the installer. No workflow starts on a tag, a release
  or a created ref (ADR-0070; `scripts/tests/commit-image.tests.sh` enforces it).
- **Refusals before any build** (dispatch only): the ref is not exactly `refs/heads/main`; the
  version does not match the grammar; the version is 0.0.0; the tag `desktop-vX.Y.Z` exists; the
  version is not higher than the highest existing `desktop-v` tag. `scripts/ci/desktop-release-check.sh`
  makes these checks, and `scripts/tests/desktop-release-check.tests.sh` tests each one in
  `pr-verify` and `ci`. Inputs reach scripts only through `env:`.
- **Build** on `windows-2025`: publish the exe with `-p:Version=X.Y.Z -p:DebugType=embedded`.
- **Sign** on a second `windows-2025` runner, in the `desktop-release` environment, so a dispatch waits
  for the owner's first approval (#1443, ADR-0082): install Certum's client, log in with the
  environment's two secrets, and build the installer with the image's Inno Setup 6 (called by its real
  path), which signs the exe, the uninstaller and the installer, each with a timestamp. Then write the
  SHA-256 file from the signed installer, and hand the same SHA-256 to the next jobs as a job output. A
  missing secret, a failed login or a failed signature ends the
  run here: there is no unsigned release.
- **Install test** on a third, clean `windows-2025` runner: check that the installer is the one the sign job
  made, matches its SHA-256 file and is signed, print who signed it, install it with the app's update flags, check that the installed exe and the
  uninstaller are signed with the same certificate, that no other maker's DLL changed and that the exe
  carries version X.Y.Z, check the app's folders (#1464), install it a second time over the running app,
  start a second copy (it must show its message and end), try a silent uninstall while the app runs (it
  must refuse), uninstall it, and check what each step left behind (the AC list below). "Signed" means
  status `Valid`, a timestamp, a Certum issuer, and that issuer's certificate inside the file.
- **Publish:** only after the install test, a job with `contents: write` waits for the owner's second approval
  in the `desktop-release` environment (#1637: the owner is its only reviewer, only `main` may use
  it, and administrators cannot skip it). A rejected run creates nothing. After the approval the job
  runs the version check again (so a re-run of that job alone refuses a version that is no longer
  the next one), checks that both files are the ones the sign job made, then creates the ref `refs/tags/desktop-vX.Y.Z` on the dispatched commit through
  the git refs API (GitHub refuses an existing ref, so two runs cannot both win), then
  `gh release create --verify-tag --latest=false` with both files. The release is published at
  once, with no draft (owner decisions on #45 and #1637). This second approval is the owner's check on
  this workflow's path, not a lock: a write credential can still publish a release without this
  workflow. The app refuses such a release, because only the
  maintainer's hardware key can make its signature (ADR-0080).
  If the release step fails or is cancelled after the tag was made, the job deletes the tag it made,
  and a draft release with it (`scripts/ci/desktop-release-cleanup.sh`, with a stub-`gh` self-test
  that pr-verify and CI run). A release that already went public stays, with its tag: apps may
  already have taken its file. When the job cannot ask GitHub about the release, or gets an answer
  it does not expect, it keeps the tag and warns; the runbook says how to check it by hand.
- **Not Latest:** a desktop release is never marked Latest. GitHub's "Latest" stays on the server's
  releases, and the server's release step passes `--latest` explicitly. The app never reads Latest.
- **Pull request leg:** the same build, signing and install test, with version 0.0.0 and `contents: read`.
  It signs with a self-signed certificate made in the run, which Windows does not trust, so the test
  expects the status `UnknownError` there instead of `Valid`. It names no environment and skips the
  release job, so it has no secret and never waits for an approval. It tests the two Certum scripts with a
  stand-in client, but it cannot prove that Certum accepts the login (ADR-0082 §6). It is not a required check. It is the
  only proof of the workflow before it reaches `main`, and the first CI run that starts the desktop
  app (and so its composition root with `ValidateOnBuild`).

### Installer (`installer/LotroPoPolsku.iss`)

- Fixed `AppId` `{53881929-2972-43D8-ACE2-1AED0D822D9F}`. It ties every later version to the same
  install, so never change it.
- `PrivilegesRequired=admin`, installed for all users into `{autopf}\LotroPoPolsku` (Program Files
  (x86), because the app is x86). Polish wizard only. No folder page (`DisableDirPage=yes`, #1464):
  the app's own files are safe only under Program Files, and a folder such as `C:\Games` inherits
  write rights for every user from the drive root. Never a per-user install
  (`PrivilegesRequiredOverridesAllowed`).
- `MinVersion=10.0`: Microsoft supports .NET 10 on client Windows from Windows 10 on, so Setup
  refuses an older Windows.
- Files: the publish folder without `*.pdb` and without a root `data` or `updates` folder, plus
  `LICENSE` and `THIRD-PARTY-NOTICES.md` from the repo root (`NOTICE` is already in the publish
  folder, spec 0011 LEGAL-09 and LEGAL-12). No DLL is listed by name: the publish folder holds the
  native DLLs next to the single-file exe (`datexport.dll`, its C runtime, Skia, HarfBuzz, ANGLE;
  `IncludeNativeLibrariesForSelfExtract=false`, #1464). The exe has a line of its own with the `sign`
  flag, because it is the only file there that is ours to sign (#1443). A compile with no `SignToolName`
  signs nothing, for a local try.
- A desktop shortcut and a Start Menu entry, always (an update puts back a deleted shortcut).
- `CloseApplications=yes`, `RestartApplications=no`, no `AppMutex`. The `[Run]` entry starts the
  app at the end with `postinstall nowait runascurrentuser`: checked in a normal install, run on its
  own in a silent one, started from the elevated installer so no second prompt and no error 740
  for an app that asks for admin rights, and `nowait` so the installer does not wait for the app to
  close.
- **Uninstall while the app runs:** the uninstaller cannot remove a running exe, so it asks in
  Polish to close the app first (OK checks again, Cancel stops the uninstall). The app holds the
  named mutex `Global\LotroPoPolsku_Running` while it runs, and `LotroPoPolsku_Running` beside it,
  which matters only when Windows refuses the global one. The `[Code]` section checks both in
  `InitializeUninstall`; `CheckForMutexes` is true when either exists. A silent uninstall cannot ask,
  so it stops and removes nothing. This is not an `AppMutex` directive: that one would also stop a
  silent update, which closes the app itself. A mutex the app may not open counts as a running
  copy. A name another kind of object holds never stops the app; the app logs it as a Warning.
  Every copy runs as admin (#1464), so an
  uninstaller run by any admin account normally sees the mutex. Unlike the app, Inno Setup's
  `CheckForMutexes` counts a mutex it may not open as no mutex, so in that case the uninstaller
  goes on and leaves the running exe behind. A second copy that only shows its "already
  running" message holds no mutex by design. If the first copy has ended while that message is
  open, the uninstaller does not see that copy: it removes the rest and leaves that exe behind,
  and the player deletes it by hand.
- **Uninstall removes only what the installer put in** (owner decision): the program files, both
  shortcuts and the uninstall entry. `{app}\data` (the settings, the log, and from #42 the downloaded
  `polish.txt` and its `.ledger`, ADR-0047 §4) and `{app}\updates` stay, so the install folder stays
  too. The game folder is never touched, so the game stays Polish until the LOTRO launcher repairs
  its files.

### Where the app keeps its files (#1464)

- The app asks for admin rights once, at start (`requireAdministrator`, owner decision 2 on #42),
  and never starts itself again with them.
- Everything the app keeps for itself sits under the exe's folder (`AppContext.BaseDirectory`),
  which only administrators can change once it is installed under Program Files (ADR-0069
  amendment of 2026-11-18):
  - `data\config.json` and `data\LotroPoPolsku.log`;
  - `data\crash-report.json`, from a crash until the next start (spec 0020);
  - `updates\<guid>\`, one per downloaded installer, and `updates\update-install.log`;
  - from #42 on, the downloaded translation file and its sidecars, in `data\`.

  Nothing of the app's goes to the player's `%AppData%` or `%TEMP%`, and the exe unpacks nothing at
  start. A developer build uses its own `bin` folder by the same rule.
- **One copy per PC.** A second start shows a message box with the caption "LOTRO po Polsku już
  działa" and the text "LOTRO po Polsku jest już uruchomione. Jego okno może być zminimalizowane
  albo otwarte na innym koncie Windows na tym komputerze.", and ends. The first copy keeps running. The
  `Global\` mutex decides, so a copy in another Windows account counts: they share one install, one
  `data\` and one game. A global mutex the app may not open counts as such a copy. The plain name
  decides only when another kind of object holds the global name, and when both names are held that
  way the app starts anyway.
- **Per PC, not per account.** Every Windows account on the PC shares the settings and the log, and
  can read them. Before, each admin account had its own. Editing `config.json` by hand needs an
  editor started as administrator.
- `data\` is not a place for a DAT. The locator's `data\client_local_English.dat` probe resolves
  against the working directory, which the app sets to its own folder at start, whoever starts it.
  Only an admin can put a file there, and that source still needs the player's confirmation
  (ADR-0069).
- No migration: no desktop release was ever published, so nothing is read from the old
  `%AppData%\LotroPoPolsku`.

### Start window (#1679)

- The owner decision of 2026-12-08 on #1679 replaces point 4 of the owner decision on #45: no
  question and no "Nie". In 0.x the server may change with no transition period, and an installed
  app does not update together with the server, so an old app costs more than a short wait at
  start.
- The app's first window is a small start window (`Presentation/Start/`, wired by `AppStart`). It
  checks for an update, and when a newer signed release exists it downloads it with a progress bar
  and starts the installer. The main window is built only when the start window hands over: when
  there is nothing to install, when the check or the update failed, or after any exception. It then
  shows the start window's reason in one line (`UpdateStatusText`), and „Graj” works there.
- **The emergency path:** nothing of the main window (its view models, its window, its settings,
  the game folder search) is built before the update. So a release with a bug in the main window
  can still update itself to the next, fixed release. An architecture test keeps the start window's
  code away from the main window's types, and a test runs the update with a main window that cannot
  be built.
- **What the emergency path does not cover:** a fault before the start window (the single-copy
  check, the logger, building and validating the DI graph), a fault in Avalonia, Skia or
  `App.axaml`, and a bug in the start window or the update code themselves. A fault in the DI graph
  fails on every machine, so the release workflow's smoke test stops it. The rest is why the
  maintainer installs and starts each release on his own PC before he signs it (see "Signing"). That
  test catches only what shows on his PC: a fault that hits some machines only (for example after an
  Avalonia update) would need the player to install the next release by hand.
- The start window has no title bar, shows in the taskbar with the title "LOTRO po Polsku –
  aktualizacja", and stays on screen for at least 1.5 s, so a quick check does not flicker.
- **Closing it** (owner decision of 2026-12-08 on #1679): the player's own close (Alt+F4, the
  taskbar's close) does nothing while the window checks, downloads or starts the installer. It works
  while the installer runs, so a stuck installer never traps the player; the app then ends. No close
  of the start window ever opens the main window, so a close cannot skip the update. Closing the
  question about a crash does open it: the update has already run (spec 0020). A Windows shutdown or log-off and
  the installer's own close (the Restart Manager) are never refused.
- „Graj” cannot run during an update: the main window does not exist yet. So the update takes no
  busy gate.
- When the installer ends with success while the app still runs (it should not happen, because the
  installer must close the app to replace its exe), the app ends; the installer starts the new
  version.

### Update check (in the start window)

- Old update folders under `{app}\updates` are deleted first; the installer log and the update record
  in that folder stay. A failure there is ignored.
- Then the app reads and deletes the update record (see "The update record"), before the version
  check, so a 0.0.0 build reads it too. It may skip the update for this one start.
- A 0.0.0 build stops here, with nothing shown.
- It calls `GET https://api.github.com/repos/koniecdev/LotroKoniecDev/releases?per_page=100`, with
  the GitHub JSON `Accept` header and no pinned `X-GitHub-Api-Version`: GitHub answers `410 Gone` to
  a retired version, which would end updates for good in every app that still sends it. A request
  without the header gets GitHub's default version, and the five fields the app reads are the same
  in every version. It never uses `/releases/latest`, because
  "Latest" is shared with the server's releases (owner decision).
- It picks the highest version among releases that are not drafts or prereleases, whose tag is
  `desktop-v` plus a valid version, and that carry all three assets with their exact names and with
  download URLs equal to
  `https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-vX.Y.Z/<asset name>`.
- Newer than the app → the update starts at once, with no question. The same or older → the main
  window opens with nothing to say. No desktop release among the 100 → the check failed (never "up
  to date"). A release that has its installer and its `.sha256` but no signature yet is not
  installed and is no failure either: nothing is shown until the maintainer signs it (#1598).
- The whole check has 10 seconds. A failure (offline, a timeout, GitHub's limit of 60 anonymous
  requests an hour, an error status such as a 404 or a 5xx, an answer too large or not readable)
  opens the main window with a short Polish reason, and the app runs on its version.

### Update (no question)

- It reads the `.sha256` (at most 1 KiB) and its `.sig` (at most 4 KiB) into memory and checks the
  signature over the exact text of the `.sha256` before it reads the hash from it (see "Signing"). A
  refused signature starts no download. Only then does it download the installer into a fresh
  folder `{app}\updates\<guid>` (at most 256 MiB, at most 10 minutes, progress on the start
  window's bar). The 10 minutes cover the whole download, not only a silence: a line too slow to
  finish in that time (below about 0.45 Mbit/s for an installer of about 33 MB) fails with the
  timeout reason every time. The next start then skips the update once (see "The update record"),
  so that player waits for the download every other start. Such a player cannot get a new version
  through the app; the app may not tell them to download it by hand (ADR-0080 §7).
- **GitHub hosts only:** https on port 443, no user name or password in the URL, and the host is
  `github.com`, `api.github.com` or ends in `.githubusercontent.com`. The rule is checked on the
  address we ask for and again on the final address after redirects, before any byte of the body is
  read; a redirect that comes back unfollowed (a 3xx, such as https to http) is refused. The suffix
  rule, not a fixed list, because this update path is the only way an installed app can repair
  itself: a fixed list would lock out every installed app the day GitHub moves its download host.
  The `.sha256` and the installer both come from the same content host, after the same redirect
  from `github.com` over TLS. So the wider rule trusts no one beyond GitHub itself: whoever could
  send the redirect elsewhere could change both files, and the maintainer's signature then refuses
  them (see "Signing").
- The app opens the downloaded installer once, read-only, sharing only read access, hashes it
  through that handle and keeps the handle until Windows has started the installer. A hash mismatch
  is refused.
- Just before the start it writes the update record "install started" (see "The update record"). If
  it cannot write it, it starts nothing and shows the reason.
- It starts the installer with the `runas` verb (`Verb = "runas"`, `UseShellExecute = true`) and
  exactly these arguments:
  `/SILENT /NOCANCEL /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS "/LOG=<log>"`,
  where `<log>` is `{app}\updates\update-install.log` and its folder is created first.
  The arguments are one pinned string, never `ArgumentList`: .NET escapes an inner quote as `\"`,
  which Inno does not read. `/NOCANCEL` hides Setup's Cancel button: Setup closes the app before it
  copies, so a cancel would leave the player with no app running. `/FORCECLOSEAPPLICATIONS` ends the
  app while its start window waits for Setup; no „Graj” run can be under way then. A second start
  ends (#1464), unless another program holds the mutex name as another kind of object.
- **The app waits for Setup and never closes itself** (#1679). It releases the held file once Setup
  runs, then waits for Setup's exit code. Inno Setup's Restart Manager closes the app inside the
  install step, after `ssInstall`: `PrepareToInstall` still runs while the app runs (Inno Setup 6.7.1
  source: `Setup.MainForm.pas`, `Setup.Install.pas`). So every way Setup stops before it closes the
  app (its loader fails, `PrepareToInstall` refuses, the Restart Manager cannot close the app) comes
  back to the running app as a non-zero exit code. The app then opens the main window with the
  reason. A Setup that closed the app restarts it itself, after success through `[Run]` and after a
  failure through `[Code]` (see "A silent install that fails").
- **Why `runas`:** Inno Setup's installer asks for no admin rights when it starts. It starts itself a
  second time, with them, through Windows' own `runas` (Inno Setup 6.7.1 source:
  `SetupLdrAndSetup.XPTheme-x86.manifest` is `asInvoker`; `Setup.SpawnServer.pas`). Started plainly
  from an app without admin rights, that second start and its prompt came after the app had closed,
  so a "No" left the player with no app running. With `runas` the prompt comes from the app's own
  start, and a "No" comes back to the app as Win32 error 1223. An installer that already has admin
  rights does not start itself again. Every copy runs as admin since #1464, so it gets no prompt,
  and the "No" path is not reached on Windows. The code keeps the `runas` start and its "No", and their unit tests stay.
  The shell start keeps the process handle, so the exit code of the elevated Setup reaches the
  elevated app. The shell start itself is one of the open paths in ADR-0069 item 6.
- **What the held handle covers:** Windows creates the installer process, with admin rights, from
  the held file, so the program that starts is the file that was hashed, and no other program can
  write, delete or rename the file until then. Inno Setup then reads the same file again by path to
  unpack its setup data, after the hold ended. The hold does not cover those reads (see
  Assumptions).
- Any failure (a refused signature, a mismatch, a refused host, a limit, a network error, a "No" at
  the Windows admin prompt, a non-zero exit code of Setup) opens the main window on the old version
  with a Polish reason, and „Graj” works there. It also deletes that update's download folder once
  the held file is released, so a refused file does not stay under the installer's own name (a
  folder that cannot go now goes at the next start). A non-zero exit code names a common cause:
  "Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”." (owner
  decision of 2026-12-08 on #1679). No text tells the player to turn an antivirus off or to
  download the installer by hand.

### The update record (#1679)

- One small file, `{app}\updates\update-record.json`, with the kind, the version and the UTC time
  it was written (`{"kind":"InstallStarted","version":"0.3.0","writtenAt":"…"}`). Only the app
  writes it, and only administrators can change the folder (ADR-0069 amendment of 2026-11-18). A
  new record replaces the old one.
- `InstallStarted` is written just before the app starts the installer. `DownloadFailed` is written
  when a download of the `.sha256`, the `.sig` or the installer fails or runs out of time, a full
  disk during the installer's download included, and when the downloaded installer does not match
  its hash: the whole installer came down for nothing. A refused signature, a broken `.sha256`, a disk
  error outside the downloads (the download folder, the installer's log, the open of the installer)
  and a failed start write none: they cost no big download.
- At each start the check reads the record and deletes it, so it acts at most once (owner decision
  of 2026-12-08 on #1679):
  - `DownloadFailed`: this start skips the update and opens the main window at once, with the
    reason. The next start tries again. A record that could not be deleted never skips, so it
    cannot skip twice.
  - `InstallStarted` for another version than the installed one, read by the start the installer
    made after a failed install (the app's argument `/after-failed-update`), and at most one hour
    old either way: this start skips the update, so the app never installs in a loop with nobody
    at the PC. A start the player makes always tries again, and so does a start with an older
    record. Anyone can put the argument on a shortcut, but it skips only with a fresh record the
    app wrote, once.
  - `InstallStarted` for the installed version: the install worked. The app logs "updated to X".
  - A file the app cannot read is deleted and logged as a Warning. On the installer's restart it
    still skips that start, like `InstallStarted`, so a record an antivirus holds cannot start a loop
    of installs; at a player's start it skips nothing.
- The release smoke test writes such a record by hand for its third install, so it repeats the file
  name. The installer script repeats the argument. That run fails when either copy differs.

### A silent install that fails (#1679)

- Inno Setup deletes an old file before it puts the new one in place, and its rollback after a
  failure only removes files that did not exist before the install. It never puts back a file it
  already replaced (Inno Setup 6.7.1 source: `Setup.Install.pas`, `Setup.UninstallLog.pas`). A copy
  that fails partway could leave a new exe next to old libraries, and that app may not start.
- So in a silent update, `PrepareToInstall` first copies every file of `{app}` (all but `data\`,
  `updates\` and the uninstaller) into `{app}\updates\install-backup\`, and writes a marker file
  last. A backup that cannot finish (a full disk) stops Setup there with exit code 7, before any file
  changes, and the app, which still runs, shows the reason. The backup sits under `{app}`, never in
  `%TEMP%`: a program running as the player could change a file there, and the elevated restore
  would copy it into `{app}`.
- When a silent install reached the copy (`ssInstall`) but not its end (`ssPostInstall`), Setup's
  `DeinitializeSetup` puts back every file of a backup that has its marker, best effort per file,
  whether the app runs or not. The restore deletes nothing; Inno Setup's rollback has already removed
  the files that only the newer version added. Then it starts
  `{app}\LotroPoPolsku.exe /after-failed-update`, with Setup's own admin rights, but only when the
  app's mutex is gone and the exe exists. With no backup marker nothing is put back, and with no exe
  nothing starts.
- That start skips the update once, opens the main window with the reason, and „Graj” works. The
  player's next start tries the update again (owner decision of 2026-12-08 on #1679).
- A successful install deletes the backup at `ssPostInstall`; the next start's clean-up deletes any
  backup left behind.
- **Not covered:** a crash, a power cut or a Windows shutdown during the copy skips
  `DeinitializeSetup`, so nothing is put back and nothing starts. A program that holds `LICENSE`,
  `NOTICE` or `THIRD-PARTY-NOTICES.md` open without delete sharing makes every update fail during
  the copy: the Restart Manager closes only programs that hold an `.exe`, `.dll` or `.chm` of the
  app (Inno Setup's default `CloseApplicationsFilter`). A wider filter is not used: with
  `/FORCECLOSEAPPLICATIONS` it would force-close any program, an editor with unsaved work included,
  that has a text file of the app open. When another program holds the mutex name as another kind
  of object, the app runs with no mutex, and the restart after a failed install may start a second
  copy next to it; that second copy ends with its "already running" message. A player who starts the
  app by hand while Setup copies (the app is closed then) breaks the update: that start's clean-up
  deletes the backup, and the started app holds files Setup must replace, so the copy fails and
  nothing is put back. That was so before #1679 too, with no backup at all.

### Signing (#1598, ADR-0080)

- The app trusts the public keys in
  `src/Patcher/LotroKoniecDev.Application/Features/AppUpdating/desktop-release-signers.pub`, embedded
  in the app: two FIDO2 `sk-ecdsa-sha2-nistp256@openssh.com` keys, one in daily use and a spare.
- A signature is accepted only when it is an SSHSIG of version 1 by one of those keys, in the
  namespace `lotro-desktop-release`, over SHA-256, with an empty reserved field, made with a touch
  and the PIN (both flags set), with nothing left over, and when it verifies over the UTF-8 bytes of
  the `.sha256` text the app then parses. The `.sha256` names the installer with its version, so a
  signed old release cannot come back under a higher tag.
- Every refusal shows one Polish reason, "brak ważnego podpisu autora programu", and logs the exact
  cause (owner decision of 2026-12-07). No text the app shows for a failed or refused update tells
  the player to download an installer by hand.
- The maintainer signs each release after it is published, with `scripts/sign-desktop-release.sh`
  (runbook, "Cutting a desktop release"). Until then the release is not offered.
- **He signs a release only after he installed and started it on his own PC** (owner decision of
  2026-12-08 on #1679). Every app installs a signed release with no question at its next start, so
  the signature is the one gate before a release reaches every player (ADR-0080 §6).
- Key rotation and key loss: ADR-0080 §5. Every release is signed by a key that every shipped
  version trusts, and the script refuses any other.

### Logging (#977)

A failed or slow check and a failed download are Information. A refused signature, a hash mismatch,
a SHA-256 file that does not hold one hash for the installer, and a refused host are Warning: they
should never happen and may be an attack. A file over its size limit stays Information: the limits
protect the app, and a bigger installer can be a real release. A Setup that ends with an error while
the app runs, and an update record that cannot be written, read or deleted, are Warning: they should
never happen (#1679). A skipped update and "updated to X" are Information. The hand-over to the main
window writes one Information line, "The desktop app opened its main window", which the release
smoke test waits for.

### Where the code lives

ADR-0033's 2026-10-21 amendment says Windows-only code lives in the exe, behind an interface the UI
injects; §2 says the Windows bits live behind abstractions. Read together: the UI project holds
nothing Windows-only, and the Windows parts sit in the exe's Windows-only graph behind a port. So
the use case is a patcher Application slice (`Features/AppUpdating/`, tested on Linux), and the
adapters sit in the patcher Infrastructure: the GitHub client in `Network/` (it reuses the internal
`BoundedResponseReader` and the shared client) and the download folder in `AppUpdating/`, both in
the cross-platform project. The installer start sits in `AppUpdating/` of
`LotroKoniecDev.Infrastructure.Windows` next to `GameLauncher`, because it starts a Windows program
(#1321, ADR-0033's 2026-11-18 amendment). The CLI's graph registers these too and validates them; it
never calls them.

## Contract

- **Trigger:** the desktop app starts; its start window runs the check, and the update when the
  check finds a newer signed release (#1679).
- **Input:** `CheckForAppUpdateQuery(string InstalledVersion, bool StartedAfterFailedInstall)`;
  `InstallAppUpdateCommand(DesktopVersion Version, Uri InstallerUri, Uri ChecksumUri,
  IProgress<AppUpdateStage> Stage)`.
- **Output:** `AppUpdateCheckResponse` (outcome `DevelopmentBuild`, `UpToDate`, `UpdateAvailable` with the
  version and the installer and `.sha256` URLs, `CheckFailed` with the error, or `Skipped` with the
  failed attempt); `Result` for the install, which comes back only when Setup ends while the app
  runs. The install reports `Downloading`, `StartingInstaller` and `WaitingForInstaller`. It builds
  the signature's URL from the version, the one address the validator would accept for it (ADR-0080
  §4).
- **Errors:** `DomainErrors.AppUpdate.*`, each mapped to a Polish reason the main window shows.
- **Files touched:** `{app}\updates\<guid>\` (the downloaded installer),
  `{app}\updates\update-install.log` (the installer's log), `{app}\updates\update-record.json` (the
  update record), `{app}\updates\install-backup\` (the installer's backup during an update). Never
  the game folder.

## Acceptance criteria

- [ ] A dispatch refuses, before any build: a ref other than `refs/heads/main`, a version off the
      grammar, 0.0.0, an existing `desktop-vX.Y.Z` tag, a version not above the highest
      `desktop-v` tag.
- [ ] A valid dispatch publishes the exe stamped X.Y.Z with a .NET 10 SDK (any other SDK fails the
      run), builds the installer with Inno Setup 6, and
      on the runner: install 1 exits 0 and leaves the exe with `NOTICE`, `LICENSE` and
      `THIRD-PARTY-NOTICES.md` and no `*.pdb`, both shortcuts, the uninstall key, and an app
      process that opened its main window and is still alive 10 s later; install 2 over the running
      app exits 0 and leaves a new app process that opened its main window; install 3, with an
      install-started record for another version, a changed `NOTICE` and a held `LICENSE`, exits 5,
      puts the old `NOTICE` back, starts the app, which skips its update, takes the record and stays
      alive, and `{app}\updates` is admin-only; install 4, with `LICENSE` held so that the backup
      cannot read it, exits 7, leaves the app running and `NOTICE` as it was, and leaves no backup
      (#1679); the uninstall removes what Setup installed,
      both shortcuts and the key, and leaves only `data\` (and `updates\`) in the install folder,
      with a marker file in `{app}\data`.
- [ ] After install 1 (#1464): the installed exe asks for `requireAdministrator`; the app stays
      alive with `DOTNET_STARTUP_HOOKS` pointing at a file that does not exist, so it loads no
      startup hook; the app's log is in `{app}\data`; nothing of the app's is in the
      player's `%APPDATA%` or `%TEMP%`, including the `.net` unpack folder; every native DLL of the
      publish folder sits next to the exe; the player, Users, Authenticated Users, Everyone and
      INTERACTIVE have no write right on `{app}` or `{app}\data`, whose owner is Administrators,
      SYSTEM or TrustedInstaller; no copy shows the "already running" message.
- [ ] After install 2, a second start from another folder shows the "already running" message,
      does not keep that folder as its working folder, and ends with exit code 0 once the message
      is closed; the first copy keeps running.
- [ ] Only then, and only after the owner approves the run in the `desktop-release` environment,
      the tag `desktop-vX.Y.Z` names the dispatched commit and a published release, not Latest,
      carries the installer and a `.sha256` that `sha256sum -c` accepts. A rejected run leaves no
      tag and no release (#1637).
- [ ] The exe, the uninstaller and the installer of a release are signed and timestamped with the
      owner's Certum certificate, `Get-AuthenticodeSignature` reports `Valid` for all three on a machine
      that never saw Certum's client, and every DLL keeps its bytes. A missing secret, a failed login or
      a failed signature leaves no tag and no release (#1443).
- [ ] A pull request signs with a certificate of its own, reads no secret and waits for no approval
      (#1443).
- [ ] No workflow starts on a tag, a release or a created ref; `commit-image.tests.sh` stays green
      (since #1637 it also checks the approval gate); actionlint passes.
- [ ] The build and smoke test run on a pull request that touches the app's inputs, with version
      0.0.0, no release and no wait for an approval.
- [ ] A 0.0.0 build makes no request, and its start window opens the main window with nothing to
      say.
- [ ] The check picks the highest valid desktop release with all three assets, and ignores drafts,
      prereleases, server releases, bad tags, missing or misnamed assets and foreign download URLs.
- [ ] A newer release is downloaded with progress and installed with no question; the same or an
      older one opens the main window with nothing to say; no desktop release among the 100 is a
      failed check; a release with no signature yet is not installed and shows nothing (#1598,
      #1679).
- [ ] A failed or slow check opens the main window with a Polish reason, and „Graj” works there.
- [ ] The update refuses a hash mismatch, a host outside GitHub, an unfollowed redirect, a file over
      its limit and a broken `.sha256`, starts nothing then, and the main window shows a Polish
      reason.
- [ ] The update refuses a release whose signature comes from another key, was made without a touch or
      without the PIN, is in another namespace or over another hash, is broken, or does not match
      the `.sha256`. It downloads no installer then, starts nothing and shows "brak ważnego podpisu
      autora programu" (#1598). Tests cover each case, and two fixtures signed by the real keys
      verify on Linux and on Windows x86.
- [ ] `scripts/sign-desktop-release.sh` refuses, before the touch, a release that is a draft, lacks
      a file or is signed already, a release tag (its own or another `desktop-v` one) that is not a
      commit on `main`, its own tag where GitHub's tag list does not show it, a release no single
      successful run built, a `.sha256` or installer that differs from that run's build, a failed
      read, and a key a `desktop-v` release on `main` does not trust; after the touch, a signature
      that does not verify, cannot be read, is over sha512 or lacks a flag, and a failed upload.
      Before the touch it names the previous release (the last signed one, or one from before
      signing; it skips and names unsigned ones), prints the keys in the release's signers file by
      fingerprint with each key that release did not trust marked NEW and each key it trusted that
      this release dropped marked DROPPED (or says it had nothing to compare them with), and lists
      the commits since then, all as plain text and as a reading aid (ADR-0080). Its self-test
      covers each case.
- [ ] On a match, the app writes the install-started record, starts the installer with the `runas`
      verb and exactly the pinned argument string, releases the held file and waits for Setup's
      exit code; it never closes itself first (#1679).
- [ ] A "No" at the Windows admin prompt starts nothing and opens the main window with "nie
      zgodzono się na uruchomienie instalatora".
- [ ] A Setup that ends with an error while the app runs opens the main window with the reason and
      the antivirus hint, and deletes the download folder (#1679).
- [ ] The start window: the player's close does nothing while it checks, downloads or starts the
      installer, and works while Setup runs; no close of it opens the main window; a Windows shutdown
      and the Restart Manager's close are never refused (#1679).
- [ ] The update runs with a main window that cannot be built, and an architecture test keeps the
      start window's code away from the main window's types (#1679).
- [ ] The update record: a failed download skips the next start once; the installer's restart after
      a failed install skips once; a player's start, an old record and a record that names the
      installed version never skip; a record that cannot be deleted never skips twice (#1679).
- [ ] No main window has an update question, a "Tak" or a "Nie" for an update (#1679).
- [ ] A silent uninstall while the app runs refuses and removes nothing; an interactive one asks to
      close the app first.

## Open questions

None. The owner answered the business questions on #45 (2026-11-16).

## Assumptions

- Only the first 100 releases are read. Server releases are rare bookmarks, so the newest desktop
  release is among them for years.
- The GitHub API allows 60 anonymous requests an hour per IP address. Players behind one shared
  address (carrier-grade NAT) may hit it; the check then fails with a reason and tries again at the
  next start. With the update now mandatory, the check is the only way to a new version, so such a
  player may stay behind for a while (#1679).
- "The download takes seconds" is the owner's judgment (#1679), not a measurement: the installer of
  `desktop-v0.1.1` is 33,306,258 bytes.
- The full update path against real GitHub was first proven on 2026-12-08 by the step from
  `desktop-v0.1.0` to `desktop-v0.1.1`, both signed (comment on PR #1666). An app released before
  #1598 checks no signature, so its next update is unchecked (ADR-0080).
- The start window's flow reaches players only from the release after #1679: the release that
  carries it still reaches them through the old question, and a PR build is 0.0.0 and never checks.
  So it is proven on the maintainer's PC with two releases, N with the change and a test release N+1,
  and `desktop-v0.1.0` stays unannounced until N updates itself to N+1 with no question (#1679).
- No green-CI check before a release: `ci.yml` skips docs-only commits and cancels older runs, so
  the tip of `main` often has no run of its own. The runbook says to look at `main`'s CI before
  pressing "Run workflow".
- #1464 closed the five same-user paths the notes on #42 listed (the native libraries unpacked
  into `%TEMP%`, a library beside the downloaded installer, the installer's log, the installer file
  that Inno Setup reads again by path, and the update folders the clean-up deletes by path): all of
  them now sit under `{app}`, inside Program Files, which a program running as the player cannot
  change. The held handle still covers only the start, but nobody without admin rights can swap the
  file after it. What stays open is in ADR-0069's amendment of 2026-11-18, item 6 (the runtime's
  environment variables, a non-default owner policy), handed to #1456. Its verdicts of 2026-12-13
  are in `docs/security/pre-launch-review.md` and in the list under that item.
- A second start ends (#1464). When another program holds the mutex name as another kind of object,
  two copies can run, and an update in one can force-close a patch in the other. That needs a
  program that already runs on the PC, and is accepted.
- A standard user who elevates with an admin's password runs the app as that admin. The app's files
  are per PC, so the settings are the same for both.

## Alternatives considered

- **A plain start, with no verb** (the first version): the prompt came from Inno Setup's own second
  start, after the app had closed (see "Update").
- **Keep the handle until Inno Setup closes the app:** Inno Setup reads the installer again at
  install time, after the app has closed, so a gap stays.
- **A download folder only admins can write:** it removes the swap instead of handling it. Taken in
  #1464, as `{app}\updates`, once the app runs as admin.
- **Code signing instead of the checks in "Update" (#1443):** it tells the player who made the file, but
  it does not stop a read by path of a swapped file. It came later for the publisher's name (ADR-0082),
  and it does not skip SmartScreen's warning about a new file.
- **The newest release through `matching-refs` plus `/releases/tags/{tag}`:** safe from the
  100-release window, but two requests under the 60-an-hour limit, and the owner decision says that
  the check lists the releases.
- **MSIX, an in-place exe swap, a per-user installer (such as Velopack):** ruled out by the owner
  decisions (Inno Setup, run the installer, for all users). A per-user install would also leave the
  exe writable by the user, who runs it as admin.
- **A build started by a tag push, a draft release, a separate repo or the server as the update
  source:** ruled out by the owner decisions and the ADR-0070 amendment.
- **Side-by-side version folders** (a small stable launcher starts the newest complete
  `{app}\app-X.Y.Z\`, as Discord and Squirrel do): a half-replaced install could not happen, even
  after a crash or a power cut. Not taken for 0.x (#1679): it needs a launcher project, a new
  layout, a clean-up of old folders and a one-time move from today's one folder, which carries the
  same in-place risk; the backup and restore covers every failure that ends Setup in order.
- **A separate updater exe:** it would also cover a fault in `Main`, Avalonia and the start window.
  Not taken (#1679): a second self-contained x86 runtime, a second admin manifest, mutex and
  shortcut target, and it is itself a single point of failure that must update itself.
- **A second DI graph for the update:** it guards only against a fault in the graph, which fails on
  every machine and which the smoke test and the signing rule already stop. Not taken (#1679).
- **The app closes itself after the start, as before #1679:** it loses Setup's result, so every
  Setup that stopped before the copy left the player with no app running.
- **Download in the background and install on exit, or a minimum version the server announces:**
  ruled out by the owner decision of 2026-12-08 on #1679 (update first, no question).
- **Inno Setup's `RestartApplications=yes`:** it restarts only apps that called
  `RegisterApplicationRestart`, and only after a completed install, so it never serves a failure.
- **The restart signal as a command-line flag alone:** anyone could put it on a shortcut and skip
  every update. The flag skips only with a fresh record the app wrote, once.
