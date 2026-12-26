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
  asks"). See "Start window", "Update check", "Update", "The update record", "An install that
  fails" and "Signing". 2026-12-13 by #1674 (M4-21): after a crash, the start window asks about an
  error report once the update is done, and closing that question opens the main window (spec 0020).
  2026-12-13 by #1707 (M4-25): the app runs without admin rights and is installed for each player in
  their own profile, a game folder that Windows protects gets write rights once, and an install of 0.2.x
  moves out of Program Files by itself. This replaces #1464's admin rights at start and "for all users"
  from #45. See "Installer", "The move from Program Files", "Where the app keeps its files", "Admin rights
  for a protected game folder" and "Update". 2026-12-14 by #1731 (M4-29): the owner builds and signs the
  installer on his own computer, and a release run takes it from a draft release made for that run; no
  workflow logs in to Certum. See "Release workflow" and ADR-0082. 2026-12-15 by #1733 (M4-30): the
  uninstaller asks whether to give the game back its English, which reverses decision 4 of 2026-11-16 on
  #45 ("the game folder is never touched"), and a clean start asks only for the whole game folder. See
  "Uninstall", "Admin rights for a protected game folder" and spec 0022. 2026-12-15 by #1650 (M4-18): the
  website's install page offers the newest signed installer through its own download address. See "The
  website's download button". 2026-12-20 by #1710: every install over an earlier one backs up and
  restores, silent or in the wizard; the restore tries a failed copy again and puts the exe first; a
  failed install that could not put every file back leaves a marker, and a player's start then installs
  that version again. See "Update check", "The update record", "An install that fails" and "Alternatives
  considered" (version folders). 2026-12-21 by #1712: a copy of the app outside the folder the installer
  updates asks for no update and says why, and an old file that the move from Program Files can neither
  delete nor rename is deleted at the next Windows restart. See "Update check", "Start window", "The move
  from Program Files", "A copy of the app" and "Alternatives considered".
- **Related:** ADR-0080 (the signature on updates), ADR-0082 (the code signature), ADR-0070 (amended
  2026-11-16 for desktop releases, 2026-12-07 and 2026-12-13 for their approvals), ADR-0033 (the two desktop projects), ADR-0067 §7 (GitHub is
  outside our trust boundary), ADR-0069 (amended 2026-12-13 for an app without admin rights), wiki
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

- An Inno Setup installer, in Polish, for the player alone (#1707), with a desktop shortcut, a Start
  Menu entry and an uninstaller.
- A GitHub Actions workflow that builds, tests and, after the owner's approval, publishes a desktop
  release from "Run workflow" on `main`, and runs the same build and install test on pull requests
  that touch the app.
- The update check at start and the update itself (download, SHA-256 check, run the installer).
- The ADR-0070 amendment, the runbook section "Cutting a desktop release", the CLAUDE.md lines and
  one sentence in the wiki page `Wersje-systemu`.

## Out of scope

- Windows SmartScreen's trust in a new file. Since #1443 the files are signed, so Windows names the
  publisher, but SmartScreen can still warn until enough people have run the file (ADR-0082).
- The CLI wrappers `patch.bat` and `lotro.bat`, which start themselves again as administrator (#1707).
- The Patch and Play buttons and their use of the shared busy gate: #42 (a comment on #42 names the
  gate).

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
  version is not higher than the highest existing `desktop-v` tag; the run is a re-run (attempt 2 or
  later, #1709). `scripts/ci/desktop-release-check.sh` makes these checks, and
  `scripts/tests/desktop-release-check.tests.sh` tests each one in `pr-verify` and `ci`. Inputs reach
  scripts only through `env:`.
- **Build** on `windows-2025`: publish the exe with `-p:Version=X.Y.Z -p:DebugType=embedded`.
- **The owner signs, on his own computer** (#1731, ADR-0082 amendment of 2026-12-14): while the run waits
  for its first approval, `scripts/sign-desktop-installer.ps1 <run id>` checks the run, downloads its exe,
  and builds the installer with `scripts/ci/desktop-release-build-installer.ps1`, which runs Inno Setup 6
  (called by its real path) and signs the exe, the uninstaller and the installer with his Certum
  certificate, each with a timestamp. The installer's product version text is the stamp
  `X.Y.Z+<12 digits of the commit>.<run id>`. The script writes the SHA-256 file and uploads both files to a
  draft release tagged `signed-installer-run-<run id>`, then the owner approves. It refuses a re-run, and a
  run in which a job ran, in any attempt, outside GitHub's hosted runner group, before it signs and again
  before `MATCH` (a later job whose runner has no group yet is left to the hardware-key script; #1709). Next
  to `MATCH` it prints the `Get-FileHash` line that the owner runs on the
  downloaded installer before his test install (ADR-0080 §6, amendment of 2026-12-21).
- **Take the owner's installer** on a second `windows-2025` runner, in the `desktop-release` environment,
  after the first approval (`signed-installer`): refuse a re-run (#1709), take both files from exactly one draft of this run, and
  refuse them unless the SHA-256 file matches, the stamp names this run, and the installer's signature is
  valid, timestamped, from Certum, holds its issuer's certificate and was made with the certificate whose
  thumbprint is the environment variable `DESKTOP_SIGNER_THUMBPRINT`. Then hand both files on as the
  `desktop-installer` artifact, hand the SHA-256 to the next jobs as a job output, and delete the draft. A
  missing draft or pin, or a file that fails a check, ends the run here: there is no unsigned release.
- **Install test** on a third, clean `windows-2025` runner: check that the installer is the one the job
  before handed on, matches its SHA-256 file, carries this run's stamp and is signed, print who signed it, move a real installed 0.2.2 out of
  Program Files (#1707, see "The move from Program Files"), uninstall it, install the new version with the app's update flags, check that the installed exe and the
  uninstaller are signed with the same certificate, that no other maker's DLL changed and that the exe
  carries version X.Y.Z, check the app's folders (#1464), install it a second time over the running app,
  start a second copy (it must show its message and end), try a silent uninstall while the app runs (it
  must refuse), uninstall it, and check what each step left behind (the AC list below). "Signed" means
  status `Valid`, a timestamp, a Certum issuer, and that issuer's certificate inside the file.
- **Publish:** only after the install test, a job with `contents: write` waits for the owner's second approval
  in the `desktop-release` environment (#1637: the owner is its only reviewer, only `main` may use
  it, and administrators cannot skip it). A rejected run creates nothing. After the approval the job
  runs the version check again (so a re-run of that job refuses a version that is no longer the next
  one, and refuses any re-run once its commit is no longer the head of `main`, #1709), checks that both
  files are the ones the `signed-installer` job took, then creates the ref `refs/tags/desktop-vX.Y.Z` on the dispatched commit through
  the git refs API (GitHub refuses an existing ref, so two runs cannot both win), then
  `gh release create --verify-tag --latest=false` with both files. The release is published at
  once, with no draft (owner decisions on #45 and #1637). The draft that carries the owner's installer to
  the run is not such a draft: it has no `desktop-v` tag, it is never published, and the run deletes it.
  This second approval is the owner's check on
  this workflow's path, not a lock: a write credential can still publish a release without this
  workflow. The app refuses such a release, because only the
  maintainer's hardware key can make its signature (ADR-0080).
  If the release step fails or is cancelled after the tag was made, the job deletes a draft release
  under the tag and tries to delete the tag (`scripts/ci/desktop-release-cleanup.sh`, with a stub-`gh`
  self-test that pr-verify and CI run). The `desktop-v` tag ruleset lets only the repository admin
  delete a tag (#1709, ADR-0070 amendment of 2026-12-21), so that delete fails with a message that tells
  the owner to delete the tag by hand. A release that already went public stays, with its tag: apps may
  already have taken its file. When the job cannot ask GitHub about the release, or gets an answer
  it does not expect, it keeps the tag and warns; the runbook says how to check it by hand.
- **Not Latest:** a desktop release is never marked Latest. GitHub's "Latest" stays on the server's
  releases, and the server's release step passes `--latest` explicitly. The app never reads Latest.
- **Pull request leg:** the same build and install test, with version 0.0.0 and `contents: read`. Its `sign`
  job builds the installer with the owner's build script and signs it with a self-signed certificate made
  in the run, which Windows does not trust, so the test expects the status `UnknownError` there instead of
  `Valid`. It names no environment and skips `signed-installer` and the release job, so it never waits for
  an approval. It tests the owner's script and the script that takes his installer with a stand-in for
  `gh`, but it cannot prove the owner's computer, nor the draft as GitHub hands it to a release run (ADR-0082
  §6, as amended on 2026-12-14). It is not a required check. It is the
  only proof of the workflow before it reaches `main`, and the first CI run that starts the desktop
  app (and so its composition root with `ValidateOnBuild`).

### Installer (`installer/LotroPoPolsku.iss`)

- Fixed `AppId` `{53881929-2972-43D8-ACE2-1AED0D822D9F}`. It ties every later version to the same
  install, so never change it.
- `PrivilegesRequired=lowest`, installed for the player into `{autopf}\LotroPoPolsku`, which is then
  `%LOCALAPPDATA%\Programs\LotroPoPolsku` (owner decision 3 of 2026-12-13 on #1707). No admin prompt, for
  the install or for an update. Each Windows account installs the app for itself. Polish wizard only. No
  folder page (`DisableDirPage=yes`): another account can neither read nor change the app's files in the
  player's profile, and a folder such as `C:\Games` inherits write rights for every user from the drive
  root. Never an install for all users (`PrivilegesRequiredOverridesAllowed`).
- `UninstallLogMode=overwrite`: each install writes its uninstall log anew. The elevated Setup of a move
  marks its log as an administrator's, and only a new log drops that mark (Inno Setup 6.7.1 source:
  `Setup.Install.pas`, `Setup.UninstallLog.pas`). The price: a release that stops shipping a file must
  delete it itself.
- **Not under another account.** A Setup with admin rights whose account is not the one at the screen (a
  player who typed another administrator's password) would install into that administrator's profile. It
  stops with exit code 7 instead, changes nothing and tells the player to start it with a normal double
  click.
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
  own in a silent one, and `nowait` so the installer does not wait for the app to close. An installer
  that runs with admin rights hands the exe to the player's own Explorer, so the app starts without them
  (#1707). One that UAC raised starts nothing when there is no desktop shell, and every other one starts the
  exe itself. The restart after a failed silent install is never made by a Setup that UAC raised either: the
  app would only show its message. With UAC off it is made as before.
- **Uninstall while the app runs:** the uninstaller cannot remove a running exe, so it asks in
  Polish to close the app first (OK checks again, Cancel stops the uninstall). The app holds the
  named mutex `Global\LotroPoPolsku_Running` while it runs, and `LotroPoPolsku_Running` beside it,
  which matters only when Windows refuses the global one. The `[Code]` section checks both in
  `InitializeUninstall`; `CheckForMutexes` is true when either exists. A silent uninstall cannot ask,
  so it stops and removes nothing. This is not an `AppMutex` directive: that one would also stop a
  silent update, which closes the app itself. A mutex the app may not open counts as a running
  copy. A name another kind of object holds never stops the app; the app logs it as a Warning.
  Each account uninstalls only its own copy, which it runs itself, so the uninstaller sees the mutex
  of that copy. Unlike the app, Inno Setup's `CheckForMutexes` counts a mutex it may not open, such as
  one that another account's copy holds, as no mutex. A second copy that only shows its "already
  running" message holds no mutex by design. If the first copy has ended while that message is
  open, the uninstaller does not see that copy: it removes the rest and leaves that exe behind,
  and the player deletes it by hand.
- **Uninstall removes only what the installer put in** (owner decision): the program files, both
  shortcuts and the uninstall entry. `{app}\data` (the settings, the log, and from #42 the downloaded
  `polish.txt` and its `.ledger`, ADR-0047 §4) and `{app}\updates` stay, so the install folder stays
  too. The game folder changes only through the app's question „Przywrócić angielską wersję gry?”, which
  the uninstaller starts after its own confirmation: it first settles a clean start the player left half
  way, as the next „Graj” would, and „Tak” deletes the game's text file (spec 0022; owner decision of
  2026-12-14 on #1733, which reverses decision 4 of 2026-11-16 on #45). A silent uninstall, and one that
  UAC raised, never asks and never touches the game.

### The move from Program Files (#1707)

The versions up to 0.2.x were installed for all users under Program Files (x86), and their app runs as
administrator. Such an app starts the new installer with admin rights and waits for its exit code. The
installer then moves the install:

1. **Before anything changes** (`PrepareToInstall`) it stops with exit code 7 when it runs under another
   account than the player's, when the old exe cannot be deleted (it opens the exe for a delete, which
   changes nothing), and, in an install by hand, while the old app runs. The old app runs on and shows its
   reason.
2. **It installs the new version** as any other install. A copy that fails ends with exit code 5; Inno
   Setup removes the new files, and the old app runs on.
3. **After the copy** (`ssPostInstall`) it ends the old app, deletes the old exe and the 12 other files
   that every version up to 0.2.2 installed, the old uninstaller, the old uninstall entry and both shared
   shortcuts. The install is done by then, so a step that fails is only logged. An old exe that cannot be
   deleted is renamed, so it can never start this move again. An old file that another program holds even
   against that (the exe when it can be neither deleted nor renamed, or a file of the list that stays) is
   deleted by Windows at its next restart (Inno Setup's `RestartReplace` with no target, owner decision of
   2026-12-21 on #1712). Only an elevated Setup runs the move, which Windows needs for that, and only an
   administrator can change the default old folder. An administrator's `/DIR=` install elsewhere may not be
   so protected, but there the old app, which runs as administrator, was replaceable all along (ADR-0069,
   2026-11-18 item 3), so the delete adds nothing to it. Windows refusing the delete is only logged too.
4. **It starts the new app through Explorer**, so the app runs without admin rights. With no desktop shell a
   Setup that UAC raised starts nothing, and the player starts the app; with UAC off it starts the exe itself.

- `data\` and `updates\` stay in the old folder, as after an uninstall. The new app copies the settings and
  every `games\<key>\` folder (with its ledger) from there at its start, whenever its own `data\` lacks
  them, and never overwrites. The installer does not copy them: it has admin rights, and the player's
  profile is a folder that a program of the player can fill with links. A copy that fails is a Warning in
  the log, the app goes on, and the next start tries again. One limit: when the player runs „Graj” in
  between, that game has a new folder, so its old ledger is never copied. Some of its rows then keep our older
  Polish that the server's file does not list (replaced before 2026-11-29; ADR-0047, amendment of 2026-12-19)
  until the game replaces them (ADR-0047 §4).
- The old uninstaller is not used: it refuses while the app runs, and it starts a copy of itself from the
  player's `%TEMP%` with admin rights.
- **Not covered.** The uninstaller of a moved copy asks for admin rights until the first update writes its
  log anew. Other Windows accounts lose the shared shortcut and install the app for themselves, and every
  old taskbar pin breaks. The installer that ran the move (33 MB) stays in the old `updates\`. An old install
  that an administrator put elsewhere with `/DIR=` is moved too, but the app copies settings and ledgers only
  from `Program Files (x86)\LotroPoPolsku\data`. An app of
  0.2.x that runs under another administrator's password cannot move: it stays on its version and tries
  again at each start. Windows' Administrator Protection is not tested. An old file deleted at the restart
  stays until then. The old exe and its graphics libraries (`libSkiaSharp.dll` at least) all held that long
  would let a shortcut the player made, or a start by hand, run the old app as administrator, which then
  starts the installer again at each of its starts, until the restart. A file Windows refused to delete at the restart stays for good. The `.old`
  exe, the old shortcuts and the old uninstall entry are not deleted at the restart: none of them can start
  an update.

### Where the app keeps its files (#1464, #1707)

- The app runs without admin rights (`asInvoker`, owner decision 1 of 2026-12-13 on #1707). The level
  stays written in the manifest: without one, Windows may redirect a 32-bit app's refused writes.
- **Started as administrator, the app shows a message and ends** (owner decision of 2026-12-13 on #1707):
  "LOTRO po Polsku nie potrzebuje już uprawnień administratora. Zamknij to okno i uruchom program zwykłym
  podwójnym kliknięciem.", and how to clear the compatibility setting that asks for them. It checks this
  before the mutex, the log and every other file. Only a start that has a normal one beside it is refused
  (`TokenElevationTypeFull`): with UAC turned off, and for the built-in Administrator account, every start
  has admin rights, so the app runs. Nothing restarts the app by itself, so nothing can loop.
- Everything the app keeps for itself sits under the exe's folder (`AppContext.BaseDirectory`), in the
  player's own profile (ADR-0069, amendment of 2026-12-13):
  - `data\config.json` and `data\LotroPoPolsku.log`, and `data\LotroPoPolsku.old.log` after a start that
    found the log over 10 MB (#1716);
  - `data\crash-report.json`, from a crash until the next start (spec 0020);
  - `data\consent.json`, the player's answer to the two consents, and `data\session.json`, only while
    the usage statistics are on (spec 0021);
  - `updates\<guid>\`, one per downloaded installer, and `updates\update-install.log`;
  - from #42 on, the downloaded translation file and its sidecars, in `data\`.

  Nothing of the app's goes to the player's `%AppData%` or `%TEMP%`, and the exe unpacks nothing at
  start. A developer build uses its own `bin` folder by the same rule.
- **One copy per PC.** A second start shows a message box with the caption "LOTRO po Polsku już
  działa" and the text "LOTRO po Polsku jest już uruchomione. Jego okno może być zminimalizowane
  albo otwarte na innym koncie Windows na tym komputerze.", and ends. The first copy keeps running. The
  `Global\` mutex decides, so a copy in another Windows account counts: two accounts can share one
  game. A global mutex the app may not open counts as such a copy. The plain name
  decides only when another kind of object holds the global name, and when both names are held that
  way the app starts anyway.
- **Per account, not per PC** (#1707). Each Windows account has its own install, settings, log and
  ledgers, and no other account can read them. Two accounts that play one shared game therefore keep two
  ledgers. A row that the other account patched, and whose Polish changed since, takes the newer text when
  the server's file lists the older one (ADR-0047, amendment of 2026-12-19). Otherwise it is skipped as
  "source moved" until that account runs the app again or a game update brings the English back (ADR-0047 §4).
- `data\` is not a place for a DAT. The locator's `data\client_local_English.dat` probe resolves
  against the working directory, which the app sets to its own folder at start, whoever starts it.
  That source needs the player's confirmation (ADR-0069).

### Admin rights for a protected game folder (#1707)

- The game file can be written without admin rights in a normal folder, on another drive and in a default
  Steam folder. Windows refuses the write in a protected folder such as Program Files. Only then „Graj”
  asks, before the run, in a panel above the button.
- **The player chooses** (owner decision 3 of 2026-12-13 on #1707), and Windows shows one admin prompt:

  | Choice | Who may change what afterwards | The game's launcher | The launcher makes a deleted text file again |
  |---|---|---|---|
  | „Cały folder gry” (first, the default look) | Every program and account: every file in the folder, LOTRO's own uninstaller included | No longer asks for admin rights | The new file has the rights; the app never asks again |
  | „Tylko plik z tekstami gry” | Every program and account: that one file | Still asks at every start | The new file has no rights; the app asks again |
  | „Nie teraz” | Nothing changes | As before | – |

  Measured with the real launcher: `docs/knowledge-base/launcher-write-rights-2026-12-13.md`.
- Nothing about the choice is saved. The rights on the game file are the state, and every „Graj” reads them.
- A clean start (spec 0022) renames the game file, which adds a file to the folder. Only the whole folder
  allows that, so its question offers „Cały folder gry” and „Nie teraz” only, and its grant counts only when
  the folder takes a new file too (owner decision of 2026-12-15 on #1733).
- **Known limit of „Tylko plik z tekstami gry”** (owner decision of 2026-12-23 on #1800). The patch writes the
  game file through a small journal file next to it, so that a killed app loses no text (ADR-0085). This folder
  refuses that file, so the texts are written without it. If the app is killed in the middle of a write, or the
  disk is full, a group of texts can be lost. The app shows no warning and no message about it. „Napraw teksty” repairs it after
  the player allows „Cały folder gry”. One loss is different: when one of the three records that the fonts of the
  Polish texts need is gone, „Graj” says that the file is damaged and points to „Napraw teksty” (ADR-0083 §5).
- No run is going while the panel is open, so the player can close the app and Windows can shut down. A
  save of the settings closes the panel, because it may name another folder.
- After „Nie teraz”, a "No" at the Windows prompt, a refused folder or a failed grant, the run goes on
  without the rights. The launcher starts when no text had to be written. Fonts without Polish letters then stay as
  they are, and the status does not say so (ADR-0083 §5). When the patch or the repair
  failed and Windows still refuses the write, the status says why. Only a failed grant offers an error
  report.
- The rights are given by Windows' own `icacls.exe` from the system folder, started with `runas`, so no code
  of ours runs with admin rights. It gives the built-in Users group (by SID, its name differs between
  Windows languages) the right Modify: `"<folder>" /grant *S-1-5-32-545:(OI)(CI)M`, or
  `"<folder>\client_local_English.dat" /grant *S-1-5-32-545:M`. Its exit code is only logged; a new write
  check decides.
- **The guard.** Any program of the player can change `config.json`, so the app checks the folder itself.
  It opens the game file, takes the real path from the open file, and keeps the file open until `icacls`
  ends: Windows then lets nobody rename or replace the file or a folder above it. It refuses:
  1. a path that is not on a drive letter, such as a network share;
  2. a part of the path that Windows' path rules can read as another name: one that ends in a space or a
     dot, or a device name such as `CON`;
  3. a drive root;
  4. `Program Files` or `Program Files (x86)` itself, on any drive;
  5. the Windows folder and everything in it;
  6. a file that is not `client_local_English.dat`, or a folder with no `LotroLauncher.exe`;
  7. a folder that Administrators, SYSTEM or TrustedInstaller do not own, or that holds a folder they do not
     own, or a junction or symbolic link to a folder;
  8. a folder, or any folder inside it, where the player can add a file or a folder.

  Rules 7 and 8 check who owns each folder today and what the player's own account can add there. A game
  folder as SSG's installer makes it passes them, and a folder that another account made or opened does not.
  The grant of the whole folder reaches every folder inside it and follows a hard link to the file behind it,
  and a folder of another account could be full of them. The guard checks the path first and reads the folders
  inside only for a path that passed, so a saved path in a large tree costs no walk. The real game folder has 49 folders inside, and the check of all
  of them takes about 0.2 s.
- The text for a refused folder gives no steps for changing the rights by hand, because the app refused the
  folder for safety. It names an antivirus as a possible cause, for a folder of the player's own, and
  otherwise tells the player to copy the game to an ordinary folder.

### Start window (#1679)

- The owner decision of 2026-12-08 on #1679 replaces point 4 of the owner decision on #45: no
  question and no "Nie". In 0.x the server may change with no transition period, and an installed
  app does not update together with the server, so an old app costs more than a short wait at
  start.
- The app's first window is a small start window (`Presentation/Start/`, wired by `AppStart`). It
  checks for an update, and when a newer signed release exists it downloads it with a progress bar
  and starts the installer. The main window is built only when the start window hands over: when
  there is nothing to install, when the check or the update failed, when the app is a copy outside the
  install folder (#1712), or after any exception. It then shows the start window's reason in one line
  (`UpdateStatusText`), and „Graj” works there.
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

- Old update folders under `{app}\updates` are deleted first; the installer log, the update record and
  the installer's marker of an unfinished install in that folder stay. A failure there is ignored.
- Then the app checks whether it is the installed app (see "A copy of the app") and logs the answer.
- Then the app looks for that marker (see "An install that fails") and logs a Warning when it is there.
- Then the app reads and deletes the update record (see "The update record"), before the version
  check, so a 0.0.0 build reads it too. It may skip the update for this one start.
- A 0.0.0 build stops here, with nothing shown.
- A copy of the app whose install on record holds another program stops here too (#1712). It asks GitHub
  nothing, downloads nothing and opens the main window with "Ta kopia programu nie aktualizuje się sama, bo
  nie działa z folderu instalacji. Zainstalowany program aktualizuje się sam: uruchom go ze skrótu „LOTRO po
  Polsku” w menu Start lub na pulpicie. Ta kopia działa w wersji X.Y.Z.", with no report button.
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
  window opens with nothing to say, except one case: the same version with the marker installs that
  version again, unless the update record holds the repair for a later start (#1710, see "The update
  record"). No desktop release among the 100 → the check failed (never "up
  to date"). A release that has its installer and its `.sha256` but no signature yet is not
  installed and is no failure either: nothing is shown until the maintainer signs it (#1598).
- The whole check has 10 seconds. A failure (offline, a timeout, GitHub's limit of 60 anonymous
  requests an hour, an error status such as a 404 or a 5xx, an answer too large or not readable)
  opens the main window with a short Polish reason, and the app runs on its version.

### A copy of the app (#1712)

The installer always updates the folder on record and starts the exe there. A copy of that folder
elsewhere that ran it stayed on its own version, so at each of its starts it found the same update,
installed it into the real install again and ended: it never opened its main window.

- **The rule.** The app updates only when it is the installed app, or when no install is on record. It
  reads Inno Setup's own `Inno Setup: App Path` value from
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{53881929-2972-43D8-ACE2-1AED0D822D9F}_is1`,
  which is the folder Setup updates (the per-player install, #1707), not `InstallLocation`, which Setup
  never reads. It opens the running exe and `LotroPoPolsku.exe` in that folder by path and compares their
  real paths, letter case ignored. Links on both sides are resolved, so a start through a junction to the
  install, or a recorded path through one, is still the install. A hard link elsewhere keeps its own name
  and so counts as a copy: its `updates\` would sit next to it.
- **No install on record updates** (owner decision of 2026-12-21 on #1712): no value, a value that is not a
  full path, or no exe in that folder. A real install that lost its record (a registry cleaner, a profile
  restored from a backup) must keep updating, and the app may not tell the player to install by hand
  (ADR-0080 §7). Setup then makes a new install, and the copy is refused from its next start.
- **A read or a path that fails updates too**, with a Warning: a check that cannot answer must never stop a
  real install's updates.
- The value sits in the player's own registry, which any program of the player can change. The check only
  stops a loop: it guards nothing.
- A copy still takes its update record, so the record acts once, but a failed attempt in it never makes a
  copy skip: the skip's text promises a try at the next start, which a copy never makes.
- The answer is logged for every build, a 0.0.0 build too, so the release workflow proves it on a pull
  request. The line carries no path: the path comes from a value any program of the player can write.
- **Not covered.**
  - Copies of the versions already out (0.2.0 to 0.5.0, and 0.1.x each time the player says yes to its
    question) have no such check, and no installer can stop them: their own code downloads the installer
    again at each start, whatever it answers. Such a copy keeps installing into the real install at each of
    its starts until the player deletes it (owner decision of 2026-12-21 on #1712: no backstop in the
    installer).
  - The real install started by another name than the one on record (for example by a network name while
    the record holds a drive path) counts as a copy, so it does not update until it is started by its
    shortcut again.
  - On a PC with no install, a copy's first update makes a new install in the player's profile, with its
    shortcuts. The copy stays on its version and is refused from its next start.
  - A recorded folder that cannot be written makes a copy's update fail at each start, as before this
    change.
  - When the installer starts the installed app while the copy still waits for it, that app may meet the
    copy's running mutex and show "LOTRO po Polsku już działa". It depends on timing.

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
- It starts the installer with the player's own rights, as a plain child process (`UseShellExecute = false`,
  #1707), with exactly these arguments:
  `/SILENT /NOCANCEL /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS "/LOG=<log>"`,
  where `<log>` is `{app}\updates\update-install.log` and its folder is created first. The log of the
  last attempt is deleted first, or emptied when another program holds it, so a report of a failed update
  never sends it (#1723, spec 0020 "A failed update").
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
  failure through `[Code]` (see "An install that fails").
- **No `runas` and no shell start** (#1707): the installer writes only into the player's profile, so it
  needs no admin rights and Windows shows no prompt. The shell would read how to start an `.exe` from the
  player's own registry too (ADR-0069, 2026-11-18 amendment, item 6), and a plain start does not.
- **What the held handle covers:** Windows creates the installer process from the held file, so the program that starts is the file that was hashed, and no other program can
  write, delete or rename the file until then. Inno Setup then reads the same file again by path to
  unpack its setup data, after the hold ended. The hold does not cover those reads (see
  Assumptions).
- Any failure (a refused signature, a mismatch, a refused host, a limit, a network error, a non-zero
  exit code of Setup) opens the main window on the old version
  with a Polish reason, and „Graj” works there. It also deletes that update's download folder once
  the held file is released, so a refused file does not stay under the installer's own name (a
  folder that cannot go now goes at the next start). A non-zero exit code names a common cause:
  "Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”." (owner
  decision of 2026-12-08 on #1679). No text tells the player to turn an antivirus off or to
  download the installer by hand.

### The update record (#1679)

- One small file, `{app}\updates\update-record.json`, with the kind, the version and the UTC time
  it was written (`{"kind":"InstallStarted","version":"0.3.0","writtenAt":"…"}`). Only the app
  writes it. A program of the player can change it too, and can then make a start skip its update; it
  could as well replace the app (#1707). A new record replaces the old one.
- `InstallStarted` is written just before the app starts the installer. `DownloadFailed` is written
  when a download of the `.sha256`, the `.sig` or the installer fails or runs out of time, a full
  disk during the installer's download included, and when the downloaded installer does not match
  its hash: the whole installer came down for nothing. A refused signature, a broken `.sha256`, a disk
  error outside the downloads (the download folder, the installer's log, the open of the installer)
  and a failed start write none: they cost no big download. When the installer does not start, or
  Setup ends with an error while the app still runs, the app deletes the `InstallStarted` record it
  wrote: no install ran that the next start could take for a finished one (#1710).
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
  - `InstallStarted` for the installed version, with no marker of an unfinished install: the install
    worked. The app logs "updated to X".
  - `InstallStarted` for the installed version, with the marker (#1710): the record no longer proves
    the install worked. On the installer's restart, and at most one hour old, it skips that start as
    for another version. With no flag and at most one hour old, it is Setup's own start after a
    success whose marker Setup could not delete: the app logs "updated to X" and holds the repair for
    a later start, so a marker that stays costs one reinstall at each player start, never a loop of
    installs with nobody at the PC. An older record holds nothing back.
  - A file the app cannot read is deleted and logged as a Warning. On the installer's restart it
    still skips that start, like `InstallStarted`, so a record an antivirus holds cannot start a loop
    of installs; at a player's start it skips nothing.
- The release smoke test writes such a record by hand before most of its installs, so it repeats
  the file name, and it looks for the installer's marker under its name. The installer script repeats
  the argument. That run fails when either copy differs. `UnfinishedInstallMarkerNameTests` keeps the
  marker's name and the `updates` folder equal in the app and the installer script.

### An install that fails (#1679, #1710)

- Inno Setup deletes an old file before it puts the new one in place, and its rollback after a
  failure only removes files that did not exist before the install. It never puts back a file it
  already replaced (Inno Setup 6.7.1 source: `Setup.Install.pas`, `Setup.UninstallLog.pas`). A copy
  that fails partway could leave a new exe next to old libraries, and that app may not start.
- So every install over an earlier one (`{app}\LotroPoPolsku.exe` exists), silent or in the wizard
  (#1710), makes a backup in `PrepareToInstall`. Every install first deletes an old backup, whatever
  the exe, so only this run's own backup is ever put back; with no exe it tries once and goes on, since
  it makes no backup. Then it copies every file of `{app}` (all but
  `data\`, `updates\` and the uninstaller) into `{app}\updates\install-backup\`, and writes a marker
  file last. An old backup that cannot be deleted within the same 20 tries as a copy back, or a backup
  that cannot finish (a full disk), stops
  Setup there with exit code 7, before any file changes. The app, which still runs, shows the reason;
  the wizard shows "Nie można zrobić kopii zapasowej programu przed aktualizacją, więc nic nie zostało
  zmienione. Uruchom instalator ponownie za chwilę." The backup sits under `{app}`, next to the files
  it protects and on the same drive, never in `%TEMP%`, which Windows and clean-up tools empty.
- When an install reached the copy (`ssInstall`) but not its end (`ssPostInstall`) and made its backup,
  Setup's `DeinitializeSetup` first writes the marker of an unfinished install,
  `{app}\updates\install-unfinished.marker`. Then it puts back the files the failed install changed:
  - It compares each file with its backup once (SHA-256), before any copy. A file that is missing, or
    that it cannot read, counts as changed.
  - When the copy installed the new exe, the exe goes first: a hook that runs after the exe's own copy
    finished (`AfterInstall` on its line in `[Files]`) notes that. The exe's line comes after every file
    of the publish folder, so by then every library is new. The restore is then all or nothing: it starts
    only when no other program holds a changed file (it waits as long as one copy back may try), and
    otherwise it copies nothing, so the new exe stays with the new libraries and the marker stays. When
    the exe cannot go back, nothing else does: a new exe next to new libraries is never worse than an old
    one next to a new library. A backup that lost its copy of the exe counts as a changed exe that cannot
    go back. A file that only the new version ships is gone in both cases: Inno Setup's rollback removed it
    before the restore (see "Not covered").
  - When the copy stopped before the exe, or at it, the exe is still the old one. It goes back only when
    the failed copy left none, and it never stops the rest, so the libraries always go back then.
  - A copy that fails is tried again, up to 20 tries 500 ms apart, because an antivirus often holds a
    file it has just seen for a moment. Setup's log names each failed try, each file that came back
    on a later try, and each file it could not put back.
  - The restore deletes nothing; Inno Setup's rollback has already removed the files that only the
    newer version added.
- When every changed file is back and no earlier failed install left the marker, Setup deletes the
  marker; otherwise it stays, and a later start installs that version again. Then the backup goes. A
  marker that could not be written is tried again once the backup is gone, which frees its space on a
  full disk.
- After a silent install, it then starts `{app}\LotroPoPolsku.exe /after-failed-update`, but only when
  the app's mutex is gone and the exe exists. With no exe nothing starts. After the wizard nothing
  starts: the player sees Inno's error.
- That start skips the update once, opens the main window with the reason, and „Graj” works. The
  player's next start tries the update again (owner decision of 2026-12-08 on #1679). With the marker,
  that start installs the installed version again when the newest signed release is that version, or
  the newer release when there is one (#1710, see "Update check"). The repair goes through the same
  install with every check of "Update" and "Signing". It survives a failed download (that start skips
  once, and the marker stays), a refused signature, an installer that does not start, a Setup that
  fails while the app runs, and a repair that fails again, until an install succeeds.
- A successful install deletes the marker first, before the `[Run]` entries start the new version,
  and then the backup, at `ssPostInstall`. The next start's clean-up deletes any backup left behind,
  never the marker.
- **Not covered:** an app that cannot start cannot repair itself; the player runs the installer again.
  In the wizard, Inno's Ignore button keeps the old file next to new ones and the install counts as a
  success, so nothing is put back and no marker stays. A crash, a power cut or a Windows shutdown during
  the copy skips `DeinitializeSetup`, so nothing is put back and nothing starts; by the `[Files]` order a
  new exe then has new libraries, and only `LICENSE` and `THIRD-PARTY-NOTICES.md` can be old, while an
  old exe gets the next start's normal retry. A marker that Setup cannot delete after a success costs
  one reinstall at each player start until it can be deleted. A `/SILENT` run by hand, with no record,
  can install once again at its restart. The retries may not outlast a long antivirus hold (unproven);
  then the marker and the repair take over. A program that takes hold of a changed file after the
  restore found every one free, and before its copy, can still leave the old exe next to a new library;
  the marker stays, and the repair needs an app that starts. When the restore keeps the new exe, a file
  that only the new version ships is missing (Inno Setup's rollback removed it), so a release that adds a
  file the app needs at start leaves an app that may not start and cannot repair itself; today's releases
  ship the same files. A program that holds `LICENSE`,
  `NOTICE` or `THIRD-PARTY-NOTICES.md` open without delete sharing makes every update fail during
  the copy: the Restart Manager closes only programs that hold an `.exe`, `.dll` or `.chm` of the
  app (Inno Setup's default `CloseApplicationsFilter`). A wider filter is not used: with
  `/FORCECLOSEAPPLICATIONS` it would force-close any program, an editor with unsaved work included,
  that has a text file of the app open. When another program holds the mutex name as another kind
  of object, the app runs with no mutex, and the restart after a failed install may start a second
  copy next to it; that second copy ends with its "already running" message. A player who starts the
  app by hand while Setup copies or restores (the app is closed then) breaks the update: that start's
  clean-up deletes the backup, and the started app holds files Setup must replace, so the copy fails
  and nothing is put back. That was so before #1679 too, with no backup at all. A marker written by
  then makes a later start install that version again.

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

### The website's download button (#1650)

The home page's „Dla graczy” box has one button, to the website's own install page `/instalacja` (alias
`/install`). Players never land on a GitHub page (owner decisions 1 and 2 of 2026-12-15 on #1650).

- The install page's download button links to `GET /download/installer` on the website. That route answers
  a `302` straight to the installer of the release the app would install: the same list call, the same pick
  and the same file addresses as "Update check". The website may not reference the patcher, so it keeps its
  own copy of the rule (`Frontend/Infrastructure/DesktopReleases/`), and `DesktopReleaseRuleParityTests`
  runs the same release lists through the app's own check. The redirect goes to the address the rule builds,
  never to GitHub's string.
- Like the app's offer, it checks that the signature file is there, not the signature: the browser fetches
  the installer from GitHub, so the website never sees its bytes. #1740 brings the real check, with a copy
  on our own server.
- It looks only when someone clicks, never when the page renders, and never in the background. One lookup
  runs at a time. A found address is served for 10 minutes. A failed lookup waits at least a minute, or
  until GitHub's rate limit resets (`retry-after`, or `x-ratelimit-reset` when `x-ratelimit-remaining` is 0),
  at most an hour. The lookup runs on the host's stop token with a 10-second limit, never on the visitor's
  token, so a visitor who leaves cannot start a second lookup.
- No HybridCache, unlike the ticket's first task list: one key with one expiry would drop the last good
  address after 10 minutes and could not hold the wait. A small in-memory locator does it, one value for
  every visitor.
- After a failed lookup the button keeps serving the last good address. That helps when GitHub's API fails
  or rate-limits us, not when all of GitHub is down or the release was deleted: then the player still
  reaches GitHub's own error page (#1740). With no address found yet, the route goes back to
  `/instalacja?pobieranie=niedostepne`, which shows a Polish notice. Never a `503`: the status pages send
  that one to the sign-in notice.
- The link turns off Blazor's enhanced navigation (`data-enhance-nav="false"`) and has no `download`
  attribute, so a click is one plain download and the notice page is never saved as a file.
- The call to GitHub carries a generic User-Agent and nothing of ours: no token, no caller key, no visitor
  address. Its client follows no redirect and does not retry.
- Logging (#977): a rate-limit answer, an answer we cannot use (a redirect, an error status below 500, a
  body that is not GitHub's list or is too large, no signed desktop release) and any failure with no address to serve are
  Warning. A timeout, a 5xx or a network error while the last good address is served is Information.
- The page tells the player, next to the button, that the app updates itself with no question, where the
  privacy policy's desktop app section is, and how to remove the app (the `data` and `updates` folders
  stay), as PKE art. 399 ust. 4 asks (decision 4 of 2026-12-15). Its guide names the publisher on the code
  signature (ADR-0082), so a player can tell our installer from a look-alike.

### Logging (#977)

A failed or slow check and a failed download are Information. A refused signature, a hash mismatch,
a SHA-256 file that does not hold one hash for the installer, and a refused host are Warning: they
should never happen and may be an attack. A file over its size limit stays Information: the limits
protect the app, and a bigger installer can be a real release. A Setup that ends with an error while
the app runs, and an update record that cannot be written, read or deleted, are Warning: they should
never happen (#1679). The installer's marker of an unfinished install is a Warning at every start that
finds it, because our own install failed, and the offer of the same version again is Information
(#1710). A skipped update and "updated to X" are Information. Whether the app runs from its install
folder is Information at every start, and a check that could not answer is a Warning (#1712). The hand-over to the main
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

The write rights to a protected game folder (#1707) are a slice of the same kind,
`Features/GameFolderAccess/`: the guard's rules are plain code, tested on Linux, and the start of `icacls`
is the port `IGameFolderGrantor` in `LotroKoniecDev.Infrastructure.Windows`. `OldInstallDataCopier`, in the
cross-platform Infrastructure, copies the old install's files. The check of a start as administrator
(`AdminRightsCheck`) sits in the exe.

Whether the app runs from its install folder (#1712) is the port `IInstalledCopyCheck`, the seventh Windows
port, with its adapter `InstalledCopyCheck` in `AppUpdating/` of `LotroKoniecDev.Infrastructure.Windows`: it
reads the registry and resolves paths with `GetFinalPathNameByHandleW`, shared with `GameFolderGrantor`
through `FinalPath`.

## Contract

- **Trigger:** the desktop app starts; its start window runs the check, and the update when the
  check finds a newer signed release (#1679).
- **Input:** `CheckForAppUpdateQuery(string InstalledVersion, bool StartedAfterFailedInstall)`;
  `InstallAppUpdateCommand(DesktopVersion Version, Uri InstallerUri, Uri ChecksumUri,
  IProgress<AppUpdateStage> Stage)`.
- **Output:** `AppUpdateCheckResponse` (outcome `DevelopmentBuild`, `UpToDate`, `UpdateAvailable` with the
  version and the installer and `.sha256` URLs, `CheckFailed` with the error, `Skipped` with the
  failed attempt, or `NotTheInstalledCopy` for a copy outside the install folder, #1712); `Result` for the install, which comes back only when Setup ends while the app
  runs. The install reports `Downloading`, `StartingInstaller` and `WaitingForInstaller`. It builds
  the signature's URL from the version, the one address the validator would accept for it (ADR-0080
  §4).
- **Errors:** `DomainErrors.AppUpdate.*`, each mapped to a Polish reason the main window shows.
- **Files touched:** `{app}\updates\<guid>\` (the downloaded installer),
  `{app}\updates\update-install.log` (the installer's log), `{app}\updates\update-record.json` (the
  update record), `{app}\updates\install-backup\` (the installer's backup during an update),
  `{app}\updates\install-unfinished.marker` (the installer's marker of an install that did not finish;
  the app only reads it). Never the game folder.

## Acceptance criteria

- [ ] A dispatch refuses, before any build: a ref other than `refs/heads/main`, a version off the
      grammar, 0.0.0, an existing `desktop-vX.Y.Z` tag, a version not above the highest
      `desktop-v` tag.
- [ ] A valid dispatch publishes the exe stamped X.Y.Z with a .NET 10 SDK (any other SDK fails the
      run), takes the installer the owner built with Inno Setup 6 on his computer (#1731), and
      on the runner: the move from a real 0.2.2 (#1707), with the old exe held open, exits 7, leaves the
      old app running and makes no new folder, key or shortcut; without that hold it exits 0, ends the old
      app, leaves only `data\` and `updates\` in the old folder, removes the old key and both shared
      shortcuts, and the new app opens its main window with the same settings and the same ledger; then, on
      a clean PC again, install 0, over an empty folder that holds only an old backup with its marker and a
      held `LICENSE`, exits 5, puts nothing of the old backup in place, deletes it, leaves no marker and
      starts nothing (#1710, case f); install 1 exits 0 and leaves the exe with `NOTICE`, `LICENSE` and
      `THIRD-PARTY-NOTICES.md` and no `*.pdb`, both shortcuts, the uninstall key, and an app
      process that opened its main window and is still alive 10 s later; install 2 over the running
      app, with an install-started record for its own version, exits 0 and leaves a new app process
      that opened its main window, logged its update, logged no unfinished install and left no marker
      (#1710); install 3, with an
      install-started record for another version, a changed `NOTICE` and a held `LICENSE`, exits 5,
      puts the old `NOTICE` back, leaves no marker, starts the app, which skips its update, takes the record and stays
      alive, and no other account has rights to `{app}\updates`; install 4, with `LICENSE` held so that the backup
      cannot read it, exits 7, leaves the app running and `NOTICE` as it was, and leaves no backup
      (#1679); install 4b, with an old backup it cannot delete, exits 7, leaves the app running and
      `NOTICE` as it was, install 4c, whose old backup lets go while Setup tries again, works, and install
      4d, with a held file where the backup folder goes, logs it and exits 7 (#1710);
      installs 5 and 6 fail like install 3 with the backup's exe held with no
      sharing (#1710), and both have the marker by the restore's first failed try: install 5 lets it go at
      that try, logs the exe put back on a later try,
      puts the old `NOTICE` back and leaves no marker; install 6 holds it to the end, logs the
      exe as left, puts no other file back, keeps the marker, and its restarted app, with a record for this
      very version, skips its update, logs the unfinished install and logs no update; install 7 fails like
      install 3 with that marker still there, puts every file back and keeps the marker; install 8 works,
      deletes the marker before the new app starts, and that app logs its update and no unfinished install;
      install 9 stops at a held `NOTICE`, before the exe, with the backup's exe held to the end, and never
      tries to put the exe back and leaves no marker; install 10 stops at the exe itself (the app stopped,
      its exe held, `/NOCLOSEAPPLICATIONS`), puts `NOTICE` back, never tries the exe and leaves no marker;
      install 11 stops before the exe with the exe and a planted file two folders deep deleted, puts both
      back and leaves no marker; install 12, like install 6 with a folder under the marker's name until
      Setup logs the failed first write, makes the marker in the second write; install 13, whose backup is
      deleted before the restore, tries no copy and keeps the marker; install 14, whose backup lost its
      exe after the copy installed the new one, puts nothing back and keeps the marker; install 15, with a
      backup exe that differs and the new `NOTICE` held when the restore starts, copies nothing, keeps the
      installed exe and the marker, and logs why; install 16, like install 15 with `NOTICE` let go once the
      restore logs that it waits and a library gone missing, puts the exe, the library and `NOTICE` back and
      leaves no marker; install 17, which stops before the exe with one planted file gone and another
      changed and held to the end, puts back the missing one, waits for nothing, leaves the held one and keeps
      the marker; the uninstall removes what Setup installed,
      both shortcuts and the key, and leaves only `data\` (and `updates\`) in the install folder,
      with a marker file in `{app}\data`.
- [ ] After install 1 (#1464, #1707): the installed exe and the installer ask for `asInvoker`; the app the
      installer restarts after install 3, and a second copy, stay alive with `DOTNET_STARTUP_HOOKS`
      pointing at a file that does not exist, so they load no startup hook; the app's log is in `{app}\data`; nothing of the app's is in the
      player's `%APPDATA%` or `%TEMP%`, including the `.net` unpack folder; every native DLL of the
      publish folder sits next to the exe; Users, Authenticated Users, Everyone and INTERACTIVE have no
      right at all on `{app}`, `{app}\data` and the log; no copy shows the "already running" message.
- [ ] After install 2, a second start from another folder shows the "already running" message,
      does not keep that folder as its working folder, and ends with exit code 0 once the message
      is closed; the first copy keeps running.
- [ ] Only then, and only after the owner approves the run in the `desktop-release` environment,
      the tag `desktop-vX.Y.Z` names the dispatched commit and a published release, not Latest,
      carries the installer and a `.sha256` that `sha256sum -c` accepts. A rejected run leaves no
      tag and no release (#1637).
- [ ] The exe, the uninstaller and the installer of a release are signed and timestamped with the
      owner's Certum certificate, `Get-AuthenticodeSignature` reports `Valid` for all three on a machine
      that never saw the signing computer, and every DLL keeps its bytes. An installer that is not in
      exactly one draft of this run, names another run in its stamp, or carries a signature from any
      certificate but the pinned one leaves no tag and no release (#1443, #1731).
- [ ] No workflow logs in to Certum, and the `desktop-release` environment holds no secret (#1731).
- [ ] A pull request builds the installer with the owner's build script, signs it with a certificate of its
      own and waits for no approval (#1443, #1731).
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
      read, a key a `desktop-v` release on `main` does not trust, and a run in which a job that ran,
      in any attempt, was not in GitHub's hosted runner group (#1709); after the touch, a signature
      that does not verify, cannot be read, is over sha512 or lacks a flag, and a failed upload.
      Before the touch it prints the run's attempt and its start, and names the previous release:
      the highest earlier one whose `.sig` verifies with this key, whose `.sha256` names its own
      installer, and whose tag points at the commit of a release run the owner approved; it names
      every release it passed over, with the reason (#1709). It prints the keys in the release's signers file by
      fingerprint with each key that release did not trust marked NEW and each key it trusted that
      this release dropped marked DROPPED (or says it had nothing to compare them with), and lists
      the commits since then, all as plain text and as a reading aid (ADR-0080). Its self-test
      covers each case.
- [ ] On a match, the app writes the install-started record, starts the installer without admin rights
      and with exactly the pinned argument string, releases the held file and waits for Setup's
      exit code; it never closes itself first (#1679, #1707).
- [ ] A start as administrator shows a message and ends, and writes no file. With UAC turned off the app
      runs (#1707).
- [ ] A game in a folder the player can write: „Graj” applies the translation and starts the launcher
      without admin rights, and asks nothing (#1707).
- [ ] A game in a protected folder: „Graj” asks before the run, with both choices and "not now", and
      gives exactly the chosen rights after one Windows prompt. The next „Graj” asks nothing, unless the
      player chose only the text file and the launcher made it again. "Not now" and a "No" change nothing
      and start the launcher when no text had to be written (#1707).
- [ ] The app never asks for rights to a folder the guard refuses. Each refused kind has a test, and so do
      a junction in the saved path, a folder that changed between the question and the grant, and a rename
      of a folder above the held game file (#1707).
- [ ] An elevated installer under another account than the player's exits 7 and changes nothing (#1707).
- [ ] The first start after the move brings the settings and every ledger, never overwrites a file the app
      has, and tries again at the next start after a failure, for every game that has no folder yet (#1707).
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
- [ ] Every install over an earlier one backs up and restores, silent or in the wizard, and first deletes
      any old backup. The restore puts back only changed files, the exe first when the copy installed it,
      and then all or nothing: it waits until no other program holds a changed file, copies nothing when one
      stays held, and puts nothing else back when the exe cannot go back; it tries a failed copy again and
      logs each try (#1710).
- [ ] A failed install that could not put every file back keeps the marker of an unfinished install, and
      only a success deletes it. With the marker, the installer's restart skips with a Warning and logs no
      update; a player's start installs the installed version again, or a newer one; Setup's own start after
      a success whose marker stayed holds the repair for a later start; a failed download of the repair
      skips once and keeps the marker. An installer that does not start, or a Setup that fails while the
      app runs, leaves no `InstallStarted` record (#1710).
- [ ] No main window has an update question, a "Tak" or a "Nie" for an update (#1679).
- [ ] A copy of the app whose install on record holds another program asks GitHub nothing, also with a
      copied marker of an unfinished install, and opens the main window with its Polish reason and no
      report button. The installed app updates, also when it starts through a junction. No install on
      record, or a check that cannot answer, lets the update go on. The release workflow proves the answer
      for the installed app, a start through a junction and a copied folder (#1712).
- [ ] The move from 0.2.2 with the old exe and a library held through the removal ends with exit code 0,
      deletes every other old file, the old uninstall entry and both shared shortcuts, and leaves a delete
      at the next restart on Windows' list for each held file (#1712).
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
- A program that runs as the player can change the app's files, the downloaded installer after its start
  and the update record. That gives it nothing, because the app and its installer run with the same rights
  as that program (#1707). The held handle and the signature check stay: they refuse a changed download and
  a release the maintainer did not sign.
- A second start ends (#1464). When another program holds the mutex name as another kind of object,
  two copies can run, and an update in one can force-close a patch in the other. That needs a
  program that already runs on the PC, and is accepted.
- A standard user needs an administrator's password only for the one prompt about a protected game folder.
  The rights then count for every account, so the app runs as the player afterwards (#1707).

## Alternatives considered

- **Admin rights at start, for all users, under Program Files** (#1464, shipped up to 0.2.x): every player
  got the Windows prompt at each start, and most of them for nothing. The app then passed its rights on to
  the launcher, and a program of the player had several ways to use them
  (`docs/security/pre-launch-review.md`). Replaced by #1707.
- **The `runas` verb for the update's start** (#45 to 0.2.x): needed only while the installer wrote into
  Program Files (#1707).
- **Keep the handle until Inno Setup closes the app:** Inno Setup reads the installer again at
  install time, after the app has closed, so a gap stays.
- **A download folder only admins can write:** taken in #1464 while the app ran as admin. Without admin
  rights a swapped installer gains nothing, so the folder is the player's own again (#1707).
- **Code signing instead of the checks in "Update" (#1443):** it tells the player who made the file, but
  it does not stop a read by path of a swapped file. It came later for the publisher's name (ADR-0082),
  and it does not skip SmartScreen's warning about a new file.
- **The newest release through `matching-refs` plus `/releases/tags/{tag}`:** safe from the
  100-release window, but two requests under the 60-an-hour limit, and the owner decision says that
  the check lists the releases.
- **MSIX, an in-place exe swap, another installer framework (such as Velopack):** ruled out by the owner
  decisions (Inno Setup, run the installer). An install per player was ruled out too while the app ran as
  admin; #1707 took it once the app needs no admin rights.
- **The move: start Setup again as the player, refuse the old app's update, or a bridge release** (#1707).
  The first needs a token taken from Explorer in Pascal code, loses Setup's exit codes, and CI would never
  run the branch players use. The second leaves every 0.2.x asking for admin rights for good. The third
  would be a signed app that asks for admin rights, which the owner ruled out (ADR-0082).
- **A silent restart without admin rights when the app was started as administrator** (#1707): more code,
  and on a PC that gives those rights without asking it could go round for ever. The owner chose a message.
- **Only the folder, or only the text file** (#1707): each choice has a cost the other does not have, so the
  owner decided that the player picks.
- **A helper program of our own that writes the game file with admin rights** (#1707): our code would run as
  administrator again, at every patch.
- **A build started by a tag push, a draft release, a separate repo or the server as the update
  source:** ruled out by the owner decisions and the ADR-0070 amendment.
- **Designs that make a mixed folder impossible** (owner decision of 2026-12-20 on #1710, which keeps one
  install folder): a half-replaced install could not happen, even after a crash or a power cut. #1679
  said the backup and restore covered every failure that ends Setup in order; #1710 showed it does not
  (a file the restore cannot copy back), and the retries, the marker and the repair now close that gap.
  Each design was weighed and not taken:
  - A small stable launcher that starts the newest complete `{app}\app-X.Y.Z\`, as Discord and Squirrel
    do: a second signed exe, which must update itself, a launcher project, a new layout, a clean-up of
    old folders and a one-time move from today's one folder, which carries the same in-place risk.
  - One folder per version with no launcher, the shortcuts switched only at the end of the install: a
    taskbar icon the player pinned keeps the old path and breaks once the old folder goes, the update
    flow of "Update" changes, and `data\` moves out of the exe's folder (#1464).
  - One exe with the native libraries inside, so the install replaces one file: .NET would unpack the
    libraries into `%TEMP%` at the first start, which reverses #1464 and can set off antivirus warnings,
    and every version would leave its unpacked folder behind.
- **A separate updater exe:** it would also cover a fault in `Main`, Avalonia and the start window.
  Not taken (#1679): a second self-contained x86 runtime, a second manifest, mutex and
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
- **For a copy outside the install folder** (#1712), each weighed and not taken:
  - Comparing the text of the exe's folder with the recorded one: a start through a link to the real
    install would look like a copy, and that install would never update.
  - Comparing file ids instead of real paths: a hard link elsewhere has the same id but its own
    `updates\`, so it would still go round.
  - Setup updating the copy itself (`/DIR=` with the copy's folder): the uninstall entry and the shortcuts
    would move to the copy, and a copy in a folder every user can write would become the install (ADR-0069).
  - One update folder or record for every copy: the copy's version stays old, so it would still find the
    update at each start, and each copy's clean-up would delete the others' downloads.
  - A check at the top of `Main` that ends a start through a link: the app's folder is the player's own
    (#1707), so it would only stop players who use a link of their own.
  - The installer refusing to run when the app that started it is not in `{app}`: the only design that
    reaches copies of the versions already out, but their own code downloads the installer again at each
    start whatever it answers, so a refusal only swaps one wasted run for another and adds a path check to
    every real update (owner decision of 2026-12-21 on #1712).
  - Keeping the old install whole when the move cannot remove its exe: the old app would try again only
    when the player starts it, it would run as administrator until then, and two entries would stay in
    the app list, maybe for good (owner decision of 2026-12-21 on #1712: delete at the restart).
