# ADR-0069: The patcher starts the game launcher without checking it

**Status:** Accepted
**Date:** 2026-10-30
**Decision-makers:** Solo maintainer (owner decision recorded in #1290, 2026-10-30)
**Amends:** [ADR-0067](0067-who-checks-what-each-of-our-parts-checks-only-what-it-owns.md) §7 item 5
**Related:** Patcher (`Infrastructure.Windows/GameLaunching/GameLauncher.cs`, `Cli/DatPathResolver.cs`,
`Cli/LauncherNotice.cs`, `Cli/Commands/LaunchCommand.cs`); spec 0011 LEGAL-12; tickets #392
(AUDIT-SEC-02), #1290, #1292, #1298, #43; the Update 50 measurement
(`docs/knowledge-base/update-50/RESULTS.md`, PR #1291)

## Context

`launch` patches the translations and then starts `LotroLauncher.exe` from the folder of the game
file (`client_local_English.dat`). That folder comes from `-d`, from a known install location (the
SSG default, Steam, the registry) or, when none of those exists, from a scan of every fixed drive.
The `data/` folder under the working directory is added last; under `lotro.bat` that is the
patcher's own checkout. `lotro.bat` runs the tool as administrator, and the launcher it starts gets
the same rights.

AUDIT-SEC-02 (#392) found the attack in that chain: someone puts a game file and a fake launcher in a
folder anyone can write to, the disk scan finds it, and the fake launcher runs as administrator. Two
guards were added in July 2026: the player must confirm a folder the scan found, and the launcher
must carry an Authenticode signature from Standing Stone Games or Turbine.

During the Update 50 measurement (2026-10-29) the second guard refused the real launcher. SSG no
longer signs it:

| File | Version | Signature |
|---|---|---|
| `LotroLauncher.exe`, 49.8 | 4908.0071.2801.4041 | none |
| `LotroLauncher.exe`, 50 | 5000.0071.3771.4007 | none |
| `LotroLauncher.exe` from the 2019 installer | 2305.0061.1867.4359 | valid, "Standing Stone Games" |
| `lotroclient.exe`, `x64\lotroclient64.exe` | 4908…, 5000… | valid, "Standing Stone Games LLC" |

The installer still ships the signed 2019 launcher, but the launcher updates itself on its first start
and keeps only the previous version in `backup\`. So `launch` patched, repaired, and then refused to
start the game, with exit code 3, for every player with a current install.

A signature also never covered the whole attack. The launcher, the old signed one included, loads
`QtCore4.dll`, `QtGui4.dll`, `QtNetwork4.dll`, `QtWebKit4.dll` and `QtXml4.dll` from the game folder,
and none of them is signed. Anyone who could put a launcher in that folder could put one of these
libraries there instead, and a signed launcher would load it with the same rights.

## Decision

1. **`launch` starts `LotroLauncher.exe` from the game folder with no check of the file.** The
   Authenticode check, its native wrapper and its `GameLaunch.UntrustedLauncher` error are removed.
   With every current launcher unsigned, the check could not tell a real launcher from a fake one,
   so keeping it anywhere would only block.
2. **The guard is how the folder was chosen.** A folder from `-d` or a known install location is
   used with no question: the player or an installer chose it. The Steam default folder is used
   with no question too, although any user on the PC can create the game folder in it; whether to
   ask about it is open in #1298. Any other folder is used only after the player confirms
   it, or picks it from the list (`DatPathResolver`, #392 criterion 2): a folder the disk scan found,
   and `data/` under the working directory when it is the only location. The tool can be started
   from any folder, so `data/` there is not always the patcher's own. This question is now the only
   guard before the launcher starts. It has no test yet; #1292 adds one. `GameLauncher` turns the
   DAT path into a full path first, so the file it finds is the file Windows starts.
3. **`launch` prints a notice on every run** (`LauncherNotice`, in Polish, next to the LEGAL-12 risk
   notice; both are also in the `NOTICE` file next to the exe). It says that the files in the game
   folder are not checked because SSG no longer signs the launcher; that the launcher gets the
   tool's rights, administrator through `lotro.bat`, and asks for admin rights itself when it cannot
   write to the game folder; and that a file a virus replaced can get those rights this way, so the
   player starts the game knowingly. It only informs: no question and no change to exit codes, as
   spec 0011 LEGAL-12(b) asks of the risk notice ("no confirmation prompt — do not annoy").
4. **ADR-0067 §7 item 5 gets one exception.** The launcher and the libraries in the game folder are
   input from outside our trust boundary, but they get no check of who made them. A review finding
   that asks for a signature, hash or publisher check of the launcher or of those libraries is
   already decided: point here. The checks on the game file's content stay (the source guard of
   ADR-0047, the Tier 0 snapshot). How the folder is chosen stays a finding: the scan confirmation,
   a new location source, or a path that reaches the launcher without one of them.

## Consequences

### Positive

- `launch` starts the game again with every current install.
- About 280 lines of code for the native signature check (`WinVerifyTrust`), and its tests, are
  gone.

### Negative / Accepted Trade-offs

- **Whoever can write the game folder can run code with the tool's rights.** That includes malware
  running as the player, which can also change the source tree and the NuGet cache that `lotro.bat`
  builds as administrator. It also includes a second, non-admin account on the same PC when the
  game sits in a folder all users can write to: the Steam default `C:\Program Files (x86)\Steam`
  gives `Users` full control, and that location is used with no question. Such an account can also
  create a game folder there for a player whose game is elsewhere (#1298). A game on a second drive
  may be the same. In the SSG default folder under Program Files, only an administrator can write.
  The notice tells the player this; nothing in the code prevents it. *2026-12-23 (#1783): only the
  command-line tool shows the notice.*
- The only automated test of the AUDIT-SEC-02 attack went with the check. The confirmation that
  stays had no test before this change either (#1292).
- The desktop app (M4) calls the locator directly, so it must ask the same question for a scanned
  folder and show the same notice (tasks added to #43). *2026-12-23 (#1783): the app no longer shows
  the notice.*

## Alternatives Considered

### A. Keep the signature check, but only for a folder the disk scan found

No current SSG launcher has a signature, so this refuses every scanned install, real or fake. It is a
block, not a check. The ticket first recommended it; it was withdrawn on 2026-10-30 for this reason.

### B. Accept an unsigned launcher only in a folder that a normal user cannot write to

This still checks something, but it refuses every install in a user-writable folder: the Steam
default, `D:\Games` and others, which many players choose to avoid the UAC prompt. The owner rejected
it.

### C. Pin the hashes of known launchers

SSG replaces the launcher with every big update (Update 50 did), so the list would break the launch
after each one.

### D. Check the company name in the file's version information

Anyone can write that text into a file.

### E. Start the launcher without administrator rights, even under `lotro.bat`

This would not remove the risk. The real launcher asks for admin rights itself whenever it cannot
write to the game folder, which is every start in Program Files, so players accept that UAC prompt
by habit. A planted launcher could ask the same way, and with the real one unsigned too, both
prompts look the same. It also needs extra Windows plumbing (a token taken from Explorer, or a
scheduled task). Not chosen.

**Reopen this decision** if SSG signs the launcher and its libraries again, or if a player reports a
planted launcher or library.

## Implementation Notes

- Removed: `Application/Abstractions/ILauncherSignatureVerifier.cs`,
  `Infrastructure/GameLaunching/AuthenticodeLauncherSignatureVerifier.cs`,
  `Infrastructure/GameLaunching/WinTrustNative.cs`, `DomainErrors.GameLaunch.UntrustedLauncher`, the
  DI line, `AuthenticodeLauncherSignatureVerifierTests` and the signature test in `GameLauncherTests`.
  `GameLauncher` also drops the read handle it held from the check to the start, because it only
  protected that window.
- Added: `Cli/LauncherNotice.cs`, printed by `LaunchCommand` after `RiskNotice`, and the same text in
  `NOTICE`. `DatPathResolver` asks about `data/` too when it is the only location, and its question
  and the warning in the list of installs say that nothing checks the launcher. `GameLauncher`
  resolves the full path before it checks and starts the file.
- Tests: `GameLauncherTests` checks that a launcher Windows cannot run ends as `GameLaunch.Failed`
  and that a relative DAT path is resolved to a full path; `ErrorPathE2ETests` checks that `launch`
  prints the notice.
- ADR-0067 §7 item 5, the `code-reviewer` agent's list of what stays a finding, and the "Sort review
  findings" row in `CLAUDE.md` point here.

## Amendment (2026-11-17) — the desktop app (#43)

**Ticket:** #43 (M4-03). Owner rulings: #1292 (2026-11-16, an allow-list) and #43 (2026-11-16).

1. **The rule lives in Domain.** `DatFileLocation.NeedsConfirmation` is true unless the folder came
   from the SSG default, Steam or the registry, so a source added later asks by default (#1292). The
   app uses it now. The CLI's `DatPathResolver` moves to it in #1292.
2. **How the app asks.** On a first run with no usable saved folder, the app searches in the
   background:
   - One known install is saved with no question.
   - One folder from any other source gets a Tak/Nie question that says nothing checks the launcher.
   - Several installs are shown as a list, with that warning on every entry that needs
     confirmation. A click on an entry is the confirmation.
   - Nothing found, or „Nie”, leads to the folder dialog.

   A folder the player picks in the dialog or types in the settings counts like `-d`: the player
   chose it. A search result is ignored once the player opens the folder dialog or the settings
   window, so a late result never chooses for a player who is already choosing.
3. **The saved folder is a new location source (§4).** The app keeps the game folder in
   `%AppData%\LotroPoPolsku\config.json` and uses it on later starts with no question: the player
   chose it or confirmed it, or it came from the allow-list. A saved folder that lost its game file
   is replaced only after the player says so: a Tak/Nie that names both folders, a pick from the
   list, the folder dialog or a save in the settings window. Until then the file keeps the old
   folder. A single bad value in the file drops only that value. When the app could not read the
   file, it is not a JSON object, or a value the app reads holds an escape that is not text, the app
   starts from the defaults. Its first save then moves the old file aside, and a file that could
   not be read may only be locked for now, so the app asks before it saves a known install found
   then, even one from the allow-list. A translation file the settings name that is gone at start
   stays in the settings, because its drive may only be unplugged. Since #1464 the file is
   `{app}\data\config.json` (amendment of 2026-11-18).
4. **The risk, and who closes it.** Any program that runs as the player can change that file, and
   so point the app at a folder of its choice. Today nothing reaches the launcher or the DAT with it:
   Patch and Play stay disabled until #42. The app also writes the file as administrator in some
   runs: right after each install or update (#45's installer starts it with `runascurrentuser`),
   and on every start once #42 adds `requireAdministrator`. The player can write to the folder the
   file sits in, so this is the same class as the installer's log on #42's list of same-user paths.
   A file the load could not use is moved aside before the next save, to a new random name next to
   it, never over an existing file; the temporary file of a save has a random name too. So nothing
   can be placed in advance at a name the settings code writes, apart from `config.json` itself. The
   folder itself is the player's too: a program that runs as the player can swap it for a junction
   that points somewhere else. #1456 reviewed that on 2026-12-13: not a finding, because since #1464
   the folder is `{app}\data`, under the install folder that only administrators can change
   (`docs/security/pre-launch-review.md`, flow 4). A start through a junction the player made (F2.3)
   goes away with #1707.
   The app's log, `LotroPoPolsku.log` (#41), is one more fixed name in that folder, open until #42.
   **Before Patch or Play uses the saved folder, #42 closes this read path (for example, settings
   that an elevated app reads from a folder only administrators can write), or the owner accepts it
   in an amendment to this ADR.** Closed by #1464: see the amendment of 2026-11-18.
5. *Replaced on 2026-12-23 (#1783): the app shows only the risk note, and the launcher section of
   `NOTICE` describes only the command-line tool.*
   **The notice.** The main window always shows the LEGAL-12 risk note and the app's own launcher
   notice, in the CLI's order. From #1464 on, the app runs as administrator (owner decision 4
   on #43), so the launcher it starts already has those rights. Its text therefore leaves out the
   CLI's clause that the launcher asks for admin rights itself. `NOTICE` now describes both
   programs. So §3's "both
   are also in the `NOTICE` file" and the Implementation Notes' "the same text in `NOTICE`" no
   longer hold word for word: `NOTICE` carries what both texts say, not either text exactly.
6. **Proton.** Whether the search finds a Steam install under Proton is unproven. The Steam path is
   read inside the Wine prefix, and the drive scan may walk the Linux file tree. Nothing here
   promises the folder dialog as the outcome.

## Amendment (2026-11-18) — the app keeps its files where only administrators can write (#1464)

**Replaced on 2026-12-13 (#1707)** for items 1, 3 and 7, and for the reason behind item 2: see the last
amendment. Item 2's layout of `data\`, item 4 and item 5 stay.

**Ticket:** #1464 (M4-13). Owner rulings: #42 (2026-11-16) point 2 (admin rights once, at start,
never a restart into an elevated process) and point 3 (the log file is the session's choice); #45
(2026-11-16) point 4 (uninstall removes only what Setup installed). This amendment closes item 4 of
the amendment of 2026-11-17.

1. **Admin rights at start.** The manifest asks for `requireAdministrator`, in #1464 instead of
   #42, because an elevated app is safe only with the folders below, and these folders are safe
   only for an elevated app. #42 wires Patch and Play on top.
2. **One folder for everything.** Everything the app reads or writes for itself sits under the
   exe's folder (`AppContext.BaseDirectory`):
   - `data\`: `config.json` and `LotroPoPolsku.log`;
   - `updates\`: one folder per downloaded installer, and the installer's `update-install.log`;
   - from #42 on, Patch and Play's files, all under `data\`. The patcher writes its small files
     next to the translation file it reads, so the app gives it only paths in `data\`:
     - `download\polish.txt` with `.etag` and `.endpoint`: the download from the server, shared by
       every game file;
     - `games\<key>\`, one folder per game file, where `<key>` is 16 hex characters of the
       SHA-256 of the game file's full path in upper case (Windows paths ignore case). It holds
       `polish.txt` with `.ledger` and `.iterations`, the working copy every patch of that game file
       reads, and `last_known_game_version.txt`, the version and the hash of the last translation
       file that applied rows there. Each run copies the download, or the player's own translation
       file read as it is, over that working copy, through a temp file with a random name in the
       same folder.

     The rule: no elevated write next to a path the player chose. The player's own translation file
     is only read, and nothing is written next to it. One working copy per game file means one ledger
     for both sources on each install, so switching between them never leaves rows as
     `source moved` (ADR-0047 §4). One ledger shared by two installs would: our older Polish on the
     second install matches neither its English digest nor the ledger, which describes the first. A
     ledger next to the game file would travel with it, but that is an elevated write in a folder the
     player can write on Steam and in custom folders (item 6). Folders of game files no longer used
     stay; each holds a few MB. One install reached through two paths (a junction, a mapped drive)
     gets two folders: a full patch, and rows that keep our older Polish until the game replaces
     their subfile, the safe direction.

   Installed, that folder is `{autopf}\LotroPoPolsku`, under Program Files (x86). Windows' default
   rights there let only administrators create, change or delete anything, and a folder the
   elevated app creates inherits them, so the app needs no access-list code of its own. A developer
   build uses its own `bin` folder by the same rule. The player can write there, as Consequences
   already accepts for the source tree that `lotro.bat` builds as administrator.
3. **The installer has no folder page** (`DisableDirPage=yes`). A folder outside Program Files,
   such as `C:\Games`, inherits write rights for every user from the drive root, which would open
   every path again and make the exe itself replaceable. `/DIR=` and an earlier install's folder
   can still move it, and both need an administrator. A per-user install
   (`PrivilegesRequiredOverridesAllowed`) is never added.
4. **Code loads only from that folder.** The native libraries (`datexport.dll` and its C runtime,
   Skia, HarfBuzz, ANGLE) ship loose next to the exe. The exe no longer unpacks them into the
   player's `%TEMP%` at start. Startup hooks are off in Release, so `DOTNET_STARTUP_HOOKS` in the
   player's own environment loads nothing.
5. **One running copy.** A second start shows a Polish message and ends; the first copy keeps
   running. The `Global\LotroPoPolsku_Running` mutex decides, so a copy in another Windows account
   counts: every account shares one install, one `data\` and one game. A mutex the app may not open
   counts as such a copy. A program that holds that name can stop the app from starting. That is a
   denial of service, not a way to admin rights, and is accepted.
6. **What stays open**, for the review in #1456:
   The review of 2026-12-13 gave each bullet below a verdict (`docs/security/pre-launch-review.md`):
   bullet 1 (the environment) → confirmed, goes away with #1707; bullet 2 (the shell start) →
   unproven, goes away with #1707 except its one-time folder grant; bullet 3 (the owner policy) → not
   a finding for UAC, Administrator Protection untested; bullet 4 (the game folder) → confirmed, goes
   away with #1707, then #1711; bullet 5 (the player's own file) → #1714, #1715, #1716, #1711, #1656,
   and its admin read goes away with #1707.
   - The .NET runtime reads variables from the player's own environment (`HKCU\Environment`), which
     the player changes without admin rights. The CLR profiler variables
     (`CORECLR_ENABLE_PROFILING`, `CORECLR_PROFILER_PATH`) load a DLL into the elevated app, and the
     EventPipe and crash dump variables make it write to a path the player picks. The player's own
     `PATH` is one more variable of this kind: Windows searches it for a library it finds nowhere
     else. No project setting turns these off. UAC on the same desktop is not a security boundary, so this amendment
     closes the file paths of item 4, not every way from a player's program to admin rights.
   - The app starts the installer, and from #42 the game launcher, through the Windows shell. The
     shell reads how to start a program from the player's own registry (`HKCU\Software\Classes`),
     which the player changes without admin rights. Public UAC-bypass write-ups use this path. Not
     tested here, because it means changing the owner's registry.
   - A PC whose policy makes the creator, not Administrators, the owner of what an administrator
     creates, or that runs Windows Administrator Protection. There `data\` may belong to the player.
     Not proven either way, and no code of ours covers it.
   - The game folder. On Steam and in custom folders the player can already write it
     (Consequences). The rule above protects the app's own files; it does not make such a game
     folder safe.
   - The player's own translation file, from #42 on. The app reads it with admin rights and
     copies it into `data\games\`, which every account can read (item 7). When it sits in a folder
     another account can change, that account can point the read at a file only an administrator
     can read, and then read the copy. As with the game folder, the player's choice of folder is
     trusted; the default (no own file) reads only the app's download.
7. **What players see.** The settings and the log are per PC now, not per Windows account: several
   admin accounts on one PC share one game folder and one set of settings, and every account can
   read them. Editing `config.json` by hand needs an editor started as administrator. The
   uninstaller leaves `data\` and `updates\` in the install folder (#45 point 4). `data\` is not a
   place for a DAT: the locator's `data\client_local_English.dat` probe resolves against the working
   directory, which the app sets to its own folder at start, whoever starts it. Only an
   administrator can put a file there, and that source still needs the player's confirmation
   (amendment of 2026-11-17, item 1).

**Alternatives weighed** (#1464's triage and its two challenges):

- A helper process for Patch and Play only, with the app not elevated: the #42 ruling asks for
  `requireAdministrator`, and the helper would still act on what the unelevated app tells it.
- `%ProgramData%` with an access list set by the installer: Users may create folders there, so a
  program can create the folder first and own it.
- Settings in HKLM: the log, the downloads and the libraries still need a protected folder.
- The folder page plus an access list on the chosen folder: the parent folder stays the player's,
  who can rename the install folder away and put another one in its place.
- A check at start that refuses a folder the player can write: a replaced exe never runs the check.

## Amendment (2026-12-13) — the app runs without admin rights (#1707)

**Ticket:** #1707 (M4-25). Owner decisions of 2026-12-13, in the ticket's body (points 1 to 4) and in its
"Owner decision" comment (three more). They replace point 2 of 2026-11-16 on #42 and "for all users" of
#45.

Nobody had checked how the app works without admin rights when it was planned. It was measured on
2026-12-13: in a folder the player can write, which a default Steam folder is, „Graj” and the launcher need
none. So every player got the Windows prompt at each start for the one case of a protected game folder.

1. **No admin rights at start.** The manifest asks for `asInvoker`. A start as administrator shows a
   message and ends, unless the account has no other kind of start (UAC turned off, the built-in
   Administrator).
2. **Installed per player,** in `%LOCALAPPDATA%\Programs\LotroPoPolsku`, with `data\` and `updates\` in it
   as before. A program of the player can change the app and its files there. That gives it nothing: the
   app runs with the rights that program already has. Another account can no longer read the log or the
   copy of the player's own translation file. There is still no folder page: a folder such as `C:\Games`
   would let other accounts change the app.
3. **A protected game folder: the player chooses, once.** The app asks to open either the whole game folder
   or only the file with the game's texts, and Windows' own `icacls` gives the built-in Users group the
   right to change it (spec 0016, "Admin rights for a protected game folder"). What each choice opens:
   - **The whole folder.** Every program and account on the PC can then change the launcher, the game
     client and the libraries they load, as in a default Steam folder. The launcher no longer asks for
     admin rights, so a planted one gets none from it. One file there still runs as administrator: LOTRO's
     own uninstaller. Whoever changes it gets those rights when the player removes the game. The owner
     accepted this on 2026-12-13; a default Steam folder has the same weakness.
   - **Only the text file.** The launcher and everything else stay admin-only. The launcher keeps asking
     for admin rights at every start, because it writes into every data file of the game
     (`docs/knowledge-base/launcher-write-rights-2026-12-13.md`). When the launcher makes a deleted text
     file again, the new one has no such right, and the app asks again.
   - *2026-12-15 (#1733, spec 0022):* a clean start renames the game file, which adds a file to the
     folder, so its question offers only the whole folder or „Nie teraz”. A grant of the whole folder
     counts only when the folder takes a new file too, also after an earlier grant of the file alone.
4. **The folder is checked before the grant,** because any program of the player can change `config.json`.
   The app works on the path Windows gives for the open game file, holds that file until the grant ends, and
   refuses every folder that is not an administrator's game folder. Spec 0016 lists the rules.
5. **The launcher gets the player's rights** (§3 above for the app). In a protected folder it asks for
   admin rights itself, as when the player starts it by hand. The app's launcher notice says so.
   *2026-12-23 (#1783): the app no longer shows that notice.*
6. **The ledger stays in each account's `data\games\<key>\`** (item 2 of the amendment of 2026-11-18).
   Two accounts with one shared game keep two ledgers. A row that the other account patched, and whose
   Polish changed since, is skipped until that account runs the app again or a game update brings the
   English back (ADR-0047 §4): the safe direction. A ledger next to the game file would serve both, but
   after the "only the text file" choice the app cannot write there.
7. **The open points of the amendment of 2026-11-18, item 6.** Bullets 1 (the environment), 4 (the game
   folder) and the admin read in bullet 5 are closed: the app has no admin rights to give away. So are
   the starts of the installer and the launcher in bullet 2.

**What stays:**

- **The grant is started through the shell with `runas`.** An app without admin rights has no other
  documented way to ask for them. Measured on 2026-12-13 with a test account: Windows does read the
  player's own `HKCU\Software\Classes\exefile\shell\runas\command`, so a program of the player that
  changed it runs its own command as administrator when the player says "Yes". The same change catches every
  "Run as administrator" and every installer the player ever starts, and that program can show such a
  prompt by itself at any time, so this one prompt adds nothing to it.
- **Hard links.** The grant follows a hard link to the file behind it; it does not follow a junction or a
  symbolic link (measured). The guard reads today's owner of the game folder and of every folder in it, and
  what the player's own account can add there. It does not see an account other than the owner that was
  allowed to change a folder's rights, or another account that an administrator let write there by hand; a
  game folder as SSG's installer makes it has neither. One more case stays open, for the whole-folder choice
  only: a link made after the first grant, if something resets the folder's rights and the player agrees
  again.
- **The move from 0.2.x runs our installer as administrator once** (spec 0016, "The move from Program
  Files"). Where it writes comes from the player's own registry (the per-user programs folder, and the
  folder of an earlier per-player install), so a program of the player can steer that one run, and it can
  prepare the folder. When a per-player install is already there, Setup's backup and restore run with admin
  rights in it too, and since #1710 so do those of a wizard Setup that a player starts "as administrator" by
  hand. Inno Setup's RedirectionGuard stops junctions that a non-admin made, from Inno Setup 6.7.0
  on, and only on Windows 11 and Windows 10 22H2 or later; it does not stop a hard link or a planted file.
  Such a program already has admin rights through 0.2.x itself until the move is done
  (`docs/security/pre-launch-review.md`, F2.1). A Setup that UAC raised never starts the app with its own
  token: it hands it to Explorer, or starts nothing. The moved copy's uninstaller asks for admin
  rights, although its files are the player's, until the first update writes its log anew.
- **Windows Administrator Protection** is not tested.

**Alternatives weighed** (the ticket's triage and its two challenges): spec 0016 lists them. Two are about
this ADR:

- *Check every folder above the game for the right to rename or create in it*, as the ticket proposed. Every
  user may create folders on drive C, so it refuses every game there. Holding the game file open stops the
  swap it was meant to stop, and a test proves it.
- *Refuse a game file with a second name (hard link).* It closes nothing that the owner rule leaves open,
  and any program could block the question by making one.

## Amendment (2026-12-19) — Steam's other libraries, and a search that logs (#1682)

**Ticket:** #1682 (M4-24). Owner decisions on #1682 of 2026-12-09 (in the ticket's body) and 2026-12-19
(comment).

A player whose game sits in a second Steam library had to point the app to it by hand, and the log said
nothing about where the search had looked.

1. **Steam's own list of libraries is a known place.** The search finds the Steam folder (the player's
   registry value `SteamPath`, the machine's `InstallPath`, the default folder), reads
   `steamapps\libraryfolders.vdf` there and looks in every library the list names. A hit is the Steam
   source and is used with no question, like the default Steam folder (owner decision of 2026-12-09). Its
   `[!]` mark comes with #1298, for every Steam entry (owner decision of 2026-12-19).
2. **Steam players may move from a question to none.** The search looked for the folder
   `The Lord of the Rings Online`, a name nothing backs. Steam's own name is `Lord of the Rings Online`: the
   app manifest that Steam wrote for a new install on 2026-12-19 says so in `installdir`, as SteamDB does.
   So a Steam install may have been found only by the drive scan, with its question. The search now takes
   the folder name from the game's app manifest and tries both names.
3. **The same risk as the default Steam folder.** The list and the manifests sit in the Steam folder, which
   every account may write (Negative, above). Such an account can name another folder as a library, or
   another folder name for the game. That is the risk the owner accepted in #1298. `SteamPath` is in the
   player's own registry, so changing it needs a program that runs as the player. The machine's
   `InstallPath` is no safer: on a current Steam install, checked on 2026-12-19, the group `Users` has full
   control of the key `HKLM\SOFTWARE\WOW6432Node\Valve\Steam` (the weakness behind CVE-2019-14743), so any
   account can change it. That adds nothing to the risk of the Steam folder itself, and the same limits
   apply to it. The limits on this input
   (ADR-0067 §7):
   - Only a full path on a local fixed or removable drive with a letter is touched, never a network or
     device path, because opening one sends the player's Windows credentials to that host. The drive is
     checked on the text first, before Windows is asked anything about the path: Windows asks a network
     host about a short 8.3 name.
   - A path or folder name that holds a character some reader of the log takes as a line break (a control
     character, U+2028, U+2029) is refused, on its text and again after Windows turns a short name into
     the long one, so it cannot forge a log line.
   - The folder name from a manifest must be one plain folder name.
   - At most 64 libraries are taken from one list, and a file larger than 1 MiB or nested deeper than 8
     levels is refused.
   - Each refusal is a Warning in the log, and every value from outside is printed there with such
     characters replaced and cut at 500 characters.

   Any account can still make a junction in the Steam folder that points somewhere else, with no admin
   rights; that was so before and stays so.
4. **The drive scan walks the folders itself.** An error in one folder skips that folder, not the rest of
   the drive. The walk never enters a folder link (a junction or a symbolic link) or a folder marked System.
   A link may point back up, and in the first session after an install Windows may refuse to follow a link
   that a non-admin made (RedirectionGuard, #1719); one such refusal used to end the scan of the whole
   drive. That is one possible cause of the case of 2026-12-13 (a game in `<drive>:\LOTRO`), next to a
   search the player cut short. A volume mounted in a folder is left out too. A game reached only through a
   link is still found at its real place, when that place is on a fixed drive.
5. **Every step is in the log:** each place checked, each Steam folder and list, each drive (also one left
   out), each drive's counts, up to 20 folders given up with Windows' error code, and in the desktop app a
   search the player cut short. The CLI console keeps only the search's warnings, because it already prints
   the search's progress; its log file keeps every line.

**Alternatives weighed** (the ticket's triage and its two challenges):

- *Steam's uninstall entry in the registry* (`Steam App 212500`, value `InstallLocation`): an admin writes
  it, and it needs no parser. Not chosen: nothing proves that Steam writes it for every library and keeps it
  current, and the owner ruled on the library list.
- *A subclass of .NET's `FileSystemEnumerator` that goes on after an error.* It can name a folder whose
  open failed, but no test can make a real folder fail with any chosen Windows error. The hand walk is
  tested through a stand-in listing, on Linux too.
- *Stop at the first hit, or scan the top-level folders first,* so a search ends before the player gives
  up: out of scope. The new log lines show first whether searches are cut short; #1729 adds a button to
  search again.

## Amendment (2026-12-20) — the player can start the search again (#1729)

**Ticket:** #1729 (M4-28). Owner decision in the ticket's body (2026-12-13): the panel gets the button
„Szukaj ponownie”.

The search ran once, at start. A player whose game it did not find, or who cut it short by opening the
folder dialog, could only point the app to the folder by hand or start the app again.

1. **A second button, „Szukaj ponownie”, next to „Wybierz folder gry…”.** It runs the same search with
   the same rules as §2 of the amendment of 2026-11-17, and the panel shows the result in the same way. So
   the last point of that §2 now reads: nothing found, or „Nie”, leads to the folder dialog and to this
   button. The button is off while a search runs and while the folder dialog is open. The settings window
   does not change.
2. **The saved folder is checked first (§3 of the same amendment).** A saved folder that holds the game
   again, for example on a drive that is back, is used with no question and no search.
3. **Never two scans at once.** The drive scan cannot be cancelled, so a dropped scan still reads the
   disks. A new search started in that time waits for that scan and uses its result. This refines the last
   sentence of that §2: a dropped result is still ignored, unless the player starts a new search before
   that scan ends; then the new search uses it. The player has stopped choosing and asked for a search, so a
   late result still never chooses for a player who is choosing. That result can miss a game installed
   while the scan ran; one more click after it ends starts a fresh scan.

**Alternatives weighed** (the ticket's triage and its two challenges):

- *Wait for the dropped scan, then scan again:* the result is always fresh, but each click in that time
  costs a second full scan of every drive, and the ticket asks to use the running scan's result.
- *A scan that can be cancelled:* it needs a cancellation token through the locator port the CLI shares
  and through the whole walk, and a new search would still wait for the cancel to land.
- *Search again on its own when the dialog closes with no choice:* it does not help a player who installs
  the game later, and the owner chose a button.

## Amendment (2026-12-23) — the app shows no launcher notice (#1783)

**Ticket:** #1783. Owner decisions of 2026-12-21, in the ticket's body. They replace task 6 of #43 and
its acceptance criterion "The launcher notice is shown before the game starts".

1. **§3 now covers only the command-line tool.** The app's main window shows only the risk note (spec
   0011 LEGAL-12), and the launcher section of `NOTICE` is about the command-line tool alone. The
   sentences above that give the app a launcher notice no longer hold.
2. **Why.** The app runs without admin rights (amendment of 2026-12-13). Whoever can change the game
   folder gets no more from „Graj” than from the player's own start of the game, for example from the
   game's shortcut. This also holds with UAC turned off and on the built-in Administrator account: there
   every start of the game has admin rights. The notice asked nothing and stopped nothing, and the
   player cannot check the files, so it gave the player nothing to do.
3. **Three known ways in stay as they were.** The notice closed none of them:
   - A game folder that another account made in the Steam folder, which the app uses with no question.
     The owner accepted it in #1298 (amendment of 2026-12-19, item 3).
   - The grant of the whole game folder, after which every program and account on the PC can change the
     launcher. The owner accepted it (amendment of 2026-12-13, item 3), and the app says so when it asks.
   - A changed `config.json`, which points the app at another folder. Only a program of the player can
     change it, and that program already has the app's rights (amendment of 2026-12-13, item 2).
4. **What stays:** the question for a folder outside the known places and the warning in the list
   (§2), the whole-folder note, and the rule that nobody checks the launcher (§1, §4).

**Alternatives weighed** (the ticket's triage and its challenge):

- *Move the notice to the settings window, or behind a "show more" link:* the player still has nothing
  to do about it.
- *Check the launcher, so that no notice is needed:* SSG signs neither the launcher nor the libraries
  it loads (§1, alternatives A to D).
- *Remove the command-line tool's notice too:* `lotro.bat` still gives the launcher administrator
  rights, so the text is true and useful there. #1784 removes it together with the command.

## References

- #392: AUDIT-SEC-02, the attack and the two guards
- #1290: the unsigned launcher, the options and the owner's choice
- #1292: a test for the scan confirmation
- #1298: a game folder another account creates in the Steam folder
- #1682: Steam's other libraries and the search's log
- #1719: Windows' link guard in the first session after an install
- #1729: the button to search again
- #1783: no launcher notice in the app
- #43: the desktop app's auto-detection
- spec 0011, LEGAL-12: the risk notice the launcher notice follows
- `docs/knowledge-base/update-50/RESULTS.md` (PR #1291): the measurement that found it
