# Pre-launch security review

This document records the security review of the system before release 1.0: what was checked, what
was found, and where each finding went. "Clean" is a result too, and it counts only when it is
written down.

#1456 reviewed the player path on 2026-12-13, at commit `ed3d47fd`: flows 1 to 5 below and the
seams between them. #1674 reviewed its own part of flow 6, the error reports, on the same day, and
#1675 reviewed the other part, the automatic crash reports and the usage statistics, on 2026-12-14.
#1723 reviewed the report of a failed update, which carries the installer's log, on 2026-12-20.
#699 adds its own rows for every other flow.
#1443 reviewed the signing step it added to flow 5, also on 2026-12-13.

## Summary

| Flow | Ticket | Date | Outcome | Findings |
|---|---|---|---|---|
| 1. The installer | #1456 | 2026-12-13 | findings | #1709 (fixed), #1710, #1711, #1719; two cases added to #1443; one case closed by #1707 |
| 2. The app's self-update | #1456 | 2026-12-13 | findings | #1709 (fixed), #1711, #1718; three cases closed by #1707 |
| 3. The translation download | #1456 | 2026-12-13 | findings | #1720; cases added to #1380 and #1381; one case closed by #1707; CLI-only items handed to #699 |
| 4. Patch and Play | #1456 | 2026-12-13 | findings | #1711, #1714, #1715, #1716 (fixed), #1717, #1719, #1721; a case added to #1656; three cases closed by #1707 |
| 5. The desktop release workflow | #1456 | 2026-12-13 | findings | #1709 (fixed) |
| Seams between flows | #1456 | 2026-12-13 | findings | #1710, #1712 (fixed), #1716 (fixed), #1720; three cases closed by #1707 |
| 6. Error reports | #1674 | 2026-12-13 | findings | four, all fixed in #1674 |
| 6. Usage statistics and automatic crash reports | #1675 | 2026-12-14 | findings | two, both fixed in #1675 |
| 6. The report of a failed update | #1723 | 2026-12-20 | findings | two, both fixed in #1723 before its merge |
| Signing step of the release workflow | #1443 | 2026-12-13 | findings | four: three fixed in #1443, one closed by #1707; a case added to #1709 and fixed there |
| The app without admin rights | #1707 | 2026-12-14 | findings | three, all fixed in #1707 before its merge |

Two more findings were reported privately. They are not listed by flow until they are fixed.

#699 adds one row for each of its flows under these rows.

Outcome words: `findings` means at least one finding went to a ticket or a private report, or was
fixed in the ticket that reviewed the flow; `clean` means the flow was reviewed and nothing was
found; `pending` means the flow is not reviewed yet.

## How the review was done

- The built-in `/security-review` command reviews only the new diff of a branch. It leaves out
  problems that already exist, and several kinds of question this review had to ask: environment
  variables, sizes and limits, workflows, missing hardening, races, old native libraries and shell
  scripts. So each flow was reviewed by one read-only agent that used the command's method (trace
  untrusted input to sensitive operations and privilege boundaries, with `file:line` evidence and
  an exploit path) without those exclusions. A sixth read-only agent reviewed the seams.
- The session checked every finding in the code before it sorted it.
- No exploit was run, and nothing was tested by changing a Windows PC's registry or environment. A
  behaviour that cannot be proven without that is recorded as unproven, with the test that would
  prove it.
- Two live checks, both read-only: the owners and rights of the install folders on a Windows 11 PC
  with the app installed (2026-12-13), and three anonymous downloads of the public translation file
  to read its size and headers.
- Where a finding rests on a public source (Microsoft Learn, the Inno Setup or .NET runtime source,
  MITRE ATT&CK, a public write-up), its ticket names it.

The outcome of each finding:

| Word | Meaning |
|---|---|
| confirmed | The path is shown in the code or in public sources. `(low)` marks a small impact. |
| unproven (Windows behaviour) | The path depends on a behaviour of Windows, a library or GitHub that was not tested. The ticket, or this document, gives the test that would prove it. |
| not a finding | Checked, with the reason. |
| known | Already decided or filed; the pointer says where. |

Where findings went: the owner decided on 2026-12-13 (#1456, point 2) that a finding a stranger can
trigger remotely today, without a stolen password, is reported privately, and this document says
only "reported privately". A finding that needs a program already running as the player, or admin
rights, goes to a public ticket with the `audit` label. Findings that need write access to the
repository were treated like the second group. A case of an open ticket that nobody has started went
into that ticket as a checkbox (`docs/labels.md`). Each new ticket states the review's recommended
fix as its plan (point 3). Private reports appear only as a count under the summary.

## Flow 1 — The installer

Reviewed: `installer/LotroPoPolsku.iss`, the silent installs in
`.github/workflows/desktop-release.yml`, `app.manifest`, the app's project file, the native DLLs it
ships, spec 0016, ADR-0069 (amendments of 2026-11-17 and 2026-11-18), ADR-0080, and the runbook's
"Cutting a desktop release". Outside: the Inno Setup source (`jrsoftware/issrc`) and its release
notes.

### Checked and sound

- `PrivilegesRequired=admin` with no `PrivilegesRequiredOverridesAllowed`
  (`installer/LotroPoPolsku.iss:24,31-32`): `/CURRENTUSER` is refused, so no per-user install exists.
- The app goes to Program Files (x86) with no folder page (`:27,33`). The earlier folder comes only
  from HKLM in admin mode, so only an administrator can move it.
- `[Files]` gives nobody extra rights: no `Permissions`, no `[Dirs]`, no `[Registry]` (`:50-57`). The
  uninstall key is in HKLM, and the shortcuts sit in the common Start Menu and the Public Desktop
  (`:59-61`).
- Self-contained `win-x86`, single file, native libraries loose next to the exe, nothing unpacked
  into `%TEMP%`, startup hooks off in Release (`LotroKoniecDev.DesktopApp.csproj:15-17,27,30-32`). CI
  proves each one (`desktop-release.yml:175,255-258,269-278`).
- `{app}`, `{app}\data` and `{app}\updates` are admin-only by inheritance. CI checks the owner and
  every write right for Users, Authenticated Users, Everyone, INTERACTIVE and the runner's user
  (`desktop-release.yml:216-234,279-280,325`). The read-only check on a Windows 11 PC found the same:
  owner `BUILTIN\Administrators`, and `BUILTIN\Users` read and execute only.
- The backup for a failed silent update sits in admin-only `{app}\updates\install-backup`
  (`iss:97-100`), leaves `data\`, `updates\` and the uninstaller out (`:104-108`), and is used only
  with its marker, which is written last (`:161,190`). The restart starts `{app}\LotroPoPolsku.exe`
  from Setup's own `{app}`, not from a path the app passed (`:196-197`). CI installs 3 and 4 prove the
  restore and the refused backup (`desktop-release.yml:292-340`).
- The uninstaller leaves `data\` and `updates\` with the same admin-only rights (known: ADR-0069,
  2026-11-18 item 7). A silent uninstall while the app runs removes nothing (`desktop-release.yml:364-381`).
- `datexport.dll` and its static imports load only from the app's folder and System32
  (`DatExportNative.cs:7`); Skia and ANGLE load their system libraries from System32. The image's Inno
  Setup 6.7.1 is past the 6.2.2 fix for CVE-2025-15595.

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F1.1 | unproven (Windows behaviour) | An update runs Inno Setup's own program from the player's temp folder, which a program running as the player can redirect | closed by #1707 |
| F1.2 | confirmed | The owner's test install before signing runs an installer that nothing has checked yet: code of the attacker's choice, which can ask for admin rights itself | fixed in #1709: the owner checks the downloaded file against the `MATCH` hash before the install (ADR-0080, amendment of 2026-12-21) |
| F1.3 | confirmed | First installs and installs by hand check nothing about where the installer came from | #1443 (case added; what stays after it is in "The signing step of the release workflow") |
| F1.4 | not a finding | A policy that makes the creator, not Administrators, the owner: Windows Vista and later ignore it (Microsoft KB 947721), and the installer needs Windows 10 | – |
| F1.5 | not a finding for UAC; unproven under Administrator Protection | Who owns `{app}` on a client PC | recorded here; moot since #1707 (no elevated app). UAC: the read-only check found owner Administrators |
| F1.6 | unproven (Windows behaviour) | The app that the installer starts inherits RedirectionGuard, so in that one session a game folder or own file behind a junction the player made fails (no security loss) | #1719 |
| F1.7 | confirmed (low) | An update installed by hand (the wizard) makes no backup, so a failed copy leaves a mixed install | #1710 |
| F1.8 | confirmed | Every start shows a UAC prompt with an unknown publisher, which a look-alike can copy | #1443 (case added; what stays after it is SG.1 in "The signing step of the release workflow"); closed by #1707 (no prompt at start) |
| F1.9 | confirmed (missing hardening) | Old native libraries without ASLR flags run inside the elevated app | #1711 |
| F1.10 | known | A program that holds the app's mutex name blocks the uninstall | ADR-0069, 2026-11-18 item 5 |
| F1.11 | known | An install outside Program Files through `/DIR=` or an earlier folder needs an administrator | ADR-0069, 2026-11-18 item 3; since #1707 the install is per player, and the folder of the move's one elevated run comes from the player's registry (ADR-0069, 2026-12-13) |

### Risks handed to this review

- ADR-0080 `:197`, "First installs and installs by hand are not covered": **confirmed** (F1.3, with
  F1.2 for the owner's own test install → #1709). Two cases were added to #1443. What stays after #1443 is
  ADR-0080's "A changed main" and the signing-secret risk the owner accepted on #1443 on 2026-12-11.

## Flow 2 — The app's self-update

Reviewed: `CheckForAppUpdateQueryHandler`, `InstallAppUpdateCommandHandler`,
`ReleaseSignatureVerifier`, `SshWireReader`, `GitHubReleaseClient`, `BoundedResponseReader`,
`DesktopReleasePolicy`, `InstallerFileOpener`, `AppUpdateWorkspace`, `Program.cs`,
`RunningCopyClaim`, `WindowsSessionEndHold`, the start window, spec 0016, ADR-0069 and ADR-0080.
Outside: Microsoft Learn, MITRE ATT&CK, the .NET host source.

The trust chain from GitHub to the installer is sound: the pinned hardware key signs the `.sha256`,
the `.sha256` names the version, and the installer is hashed through the handle that is held while
it starts. What stays open is the elevated process's own boundary.

### Checked and sound

- One fixed list URL, never `/releases/latest`, and a strict tag grammar
  (`DesktopReleasePolicy.cs:63-64,101-107`). An asset counts only when its name is exact and its
  download URL equals the one the app computes (`CheckForAppUpdateQueryHandler.cs:156-163`); the file
  name on disk comes from the parsed version (`InstallAppUpdateCommandHandler.cs:71,107`).
- The signature check (`ReleaseSignatureVerifier.cs:47-115`): one SSHSIG v1 blob with nothing left
  over, a byte-equal pinned key, the namespace `lotro-desktop-release`, `sha256`, exactly one
  `sk-ecdsa-sha2-nistp256` signature, the touch and PIN flags, and ECDSA as OpenSSH computes it. Every
  wire read is bounds-checked and never throws (`SshWireReader.cs:15-26,53-59`).
- The `.sha256` (1 KiB) and the `.sig` (4 KiB) are checked before the installer download
  (`InstallAppUpdateCommandHandler.cs:73-97`). The `.sha256` must name this version's installer, so an
  older signed file under a higher tag is refused (`DesktopReleasePolicy.cs:133-150,172-173`).
- The installer is opened once, read-only with no write or delete sharing, and hashed through that
  handle; the handle is released only after the start (`InstallerFileOpener.cs:32-55`,
  `InstallAppUpdateCommandHandler.cs:155-181`). Only a version newer than the stamp in the admin-only
  exe is offered, and never one with no `.sig` (`CheckForAppUpdateQueryHandler.cs:53-56,141-145`).
- Hosts: https, port 443, no user-info, GitHub hosts only, checked again on the final URL after
  redirects and before any body byte (`DesktopReleasePolicy.cs:113-127`,
  `GitHubReleaseClient.cs:391-414`). Every request has a size and a time limit; a declared installer
  over 256 MiB is refused before any file exists (`GitHubReleaseClient.cs:204-208,306-358`).
- A broken, huge, slow or hostile GitHub answer ends in a defined result, and the start window opens
  the main window with a fixed Polish reason. No GitHub text reaches the window or a path
  (`StartWindowViewModel.cs:119-147`, `StartTexts.cs:40-58`).
- The update record is read by names only, deleted at each start, and written before the installer
  starts; a failed write starts nothing (`AppUpdateWorkspace.cs:84-124,150-182`,
  `InstallAppUpdateCommandHandler.cs:168-175`). A proxy or a root certificate that a program running
  as the player sets up can only block or delay updates: the signature, not TLS, is the trust anchor.

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F2.1 | confirmed (by public sources) | The player's own environment loads code into the elevated app (the CLR profiler variables) | closed by #1707 |
| F2.2 | unproven (Windows behaviour) | Library search in the elevated app still falls back to the player's `PATH` | closed by #1707 |
| F2.3 | unproven (Windows behaviour) | The app takes its own folder from the path it was started by, and nothing resolves a link in that path | closed by #1707 |
| F2.4 | confirmed (missing hardening) | Old native libraries with no ASLR load into the elevated app (the same libraries as F1.9) | #1711 |
| F2.5 | confirmed (availability only) | Someone with write access swaps only the installer of a signed release; every second start then does a full download that cannot be closed or declined. ADR-0080 "A freeze" describes the opposite cost | #1718 |

### Risks handed to this review

- ADR-0069, 2026-11-18 item 6, bullet 1 (the player's environment reaches the elevated app):
  **confirmed** (F2.1; F2.2 is its `PATH` part). No project setting turns the profiler variables
  off: Microsoft lists them as N/A in the runtimeconfig. Over-the-shoulder elevation is not reached.
  Under Administrator Protection Microsoft documents a separate account; untested. It went away when
  #1707 landed, because the app now holds no admin rights to give.
- Item 6, bullet 3 (a non-default owner policy, or Administrator Protection): **not a finding** for
  the policy (KB 947721) and for UAC (the read-only check: owner Administrators). Administrator
  Protection is untested (F1.5).
- ADR-0080 `:188-191`, "No player can decline a signed release. Installing and starting it before
  the signature (§6) is the check": two parts. **The decision stays as decided** (owner decision of
  2026-12-08 on #1679): a decline gave no security, because a player cannot judge a release. **The
  check it relies on has findings**: F1.2 (the test install runs before anything checks the file),
  F5.4 and F5.5 → #1709, which fixed all three. The one case #1679 did not weigh is F2.5 (availability
  only) → #1718.

## Flow 3 — The translation download

Reviewed, server: `GetTranslationFile`, `TranslationFileDiskCache`,
`PrecomputedTranslationFileProjector` (approved rows only), `TranslationFileRebuildWorker`,
`TranslationFileFormatUpgradeService`, the rate limits. Client: `TranslationFileDownloader`,
`BoundedResponseReader`, `TranslationSystemDiscoveryClient`, `TranslationFileEndpointResolver`,
`TranslationFileCache`, `SyncTranslationFileCommandHandler`, `PatchAndPlayViewModel`,
`SettingsViewModel`.

Live check, 2026-12-13, three anonymous GETs: the file is 2,557,693 bytes, sent `chunked` with no
`Content-Length`, with a strong SHA-256 ETag and `Cache-Control: private, no-cache`.
`If-None-Match: *` is answered 304.

### Checked and sound

- The download is anonymous with its own limiter, 5 calls a minute per address, keyed through
  `RateLimitPartitionKeyResolver`, and the limiter runs before the endpoint
  (`GetTranslationFile.cs:138-139`, `Program.cs:240-247,322-325`). No stranger input reaches SQL or a
  file name: `lang` must equal `pl`, and the disk copy's name is a language and a 64-hex hash, checked
  where it is built (`GetTranslationFile.cs:156-162`, `TranslationFileDiskCache.cs:288-302`).
- The disk copy gets its final name only after its SHA-256 matches the stored hash, and the ETag sent
  is the one of the copy streamed (`TranslationFileDiskCache.cs:142-169`,
  `GetTranslationFile.cs:131-134`).
- A stranger cannot make the server rebuild the file: only admin approvals, the import, the worker's
  own retry and a start-up upgrade schedule it (`TranslationFileFormatUpgradeService.cs:57-71,98-110`).
  A failed rebuild keeps serving the old file (`TranslationFileRebuildWorker.cs:56-75`).
- Only approved text reaches the file, and an approve names the proposal and the version the reviewer
  saw (`PrecomputedTranslationFileProjector.cs:58-69`, `Translation.cs:175-186,202-255`). A translator
  sets only the content column: ids, arguments, the digest and the approved flag come from elsewhere
  (`PrecomputedTranslationFileProjector.cs:79`, `TranslationFileSerializer.cs:35`).
- The desktop app always downloads from the built-in address; no setting chooses another server
  (`PatchAndPlayViewModel.cs:196`, `TmsConstants.cs:11`).
- Discovery reads at most 1 MiB under a time limit. The discovered link and the `.endpoint` fallback
  must keep the base address's scheme and host, and a missing rel is a refusal
  (`TranslationSystemDiscoveryClient.cs:26,59-73`, `TranslationFileEndpointResolver.cs:61-116`).
- No redirect is followed, TLS validation is the default (no custom callback under `src/Patcher` or
  `src/Player`), the body is capped at 128 MiB even when `chunked`, and it is accepted only with a
  strong ETag equal to its SHA-256 (`InfrastructureDependencyInjection.cs:35-36,69`,
  `BoundedResponseReader.cs:26-38`, `TranslationFileDownloader.cs:67-82`). The stored `.etag` goes
  through the typed header parser, so it cannot inject a header (`:42-49`).
- Nothing in an answer chooses where the client writes. In the desktop app the download and its
  sidecars live in admin-only `{app}\data\download\` (`SyncTranslationFileCommandHandler.cs:88,115`,
  `DesktopPatchWorkspace.cs:111`).
- Our own server failing (5xx, 429, a timeout, a cut body, a wrong ETag) always falls back to the
  earlier download with a defined result (`SyncTranslationFileCommandHandler.cs:54-78`). The window
  shows only fixed Polish texts; server text reaches only the log (`PatchAndPlayTexts.cs:79-90`).

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F3.1 | confirmed | A stored `.etag` of `*` freezes the download for good (desktop app: only an admin can write it; CLI: a program running as the player can) | #1380 (case added); the CLI's folder: #699 |
| F3.2 | unproven (Windows behaviour) | At full size (about 110 MiB, estimated) one sync holds about three copies of the file in the 32-bit app, and an out-of-memory error stops „Graj” with no fallback (confirmed: any unexpected error in the sync skips the fallback, `PatchAndPlayViewModel.cs:197-199,251-255`). 2.56 MB today | #1720 |
| F3.4 | unproven (Windows behaviour) | CLI only: the elevated CLI writes the download and its sidecars into a folder the player can write | #699 (CLI only) |
| F3.5 | not a finding | A break-in at the translation server puts any text into every player's game; the client checks only that the body matches the ETag | ADR-0067 §7: no least-privilege gap on this flow. Damage bound: text only, the patcher's per-row guards hold, and app updates are signed separately (ADR-0080) |
| F3.6 | unproven (Windows behaviour) | A root certificate in the player's own store plus `HTTPS_PROXY` would let a program running as the player change the elevated app's download | closed by #1707 |
| F3.7 | known, plus a new case | 10 seconds for the whole request; a first run in the app has no old file, so a slow connection means no game through the app | fixed in #1381 |
| F3.8 | known | A deleted or changed download with its `.etag` left is trusted | #1380 |
| F3.9 | known | The download is written in place, so a killed write leaves a cut file | the file and its `.etag`: fixed in #1381, except while another program holds the file open on Windows (then it is written in place); the other small files: #1383 |
| F3.10 | known | Every download, a 304 included, reads the hash from the database and keeps it awake | fixed in #1941, except the few cases that ADR-0064 lists, mostly the first full download of each new file |
| F3.11 | known | Compression per download, the per-address limit, and no cap on downloads at the same time | measured in #716: the expected crowd needs no cap (ADR-0064, amendment "what the load test showed") |
| F3.12 | known | An approve does not check the placeholder count against changed English | fixed in #1524 |
| – | not a finding | A check of the discovered link's path, of a 304's ETag, or of the server file's row count, shape or size at download time; a missing `nosniff` on the anonymous `text/plain` answer | ADR-0067 §8; for `text/plain` the WHATWG MIME Sniffing standard never sniffs HTML |

Size margin: 2.56 MB today against a 128 MiB cap, and about 15% headroom at the estimated full size.
A too-large answer showed as `OfflineUsedCache`, and nothing told the owner. Fixed in #1381: it has its own
outcome and a warning, and a first run offers a report.

## Flow 4 — Patch and Play

Reviewed: `PatchAndPlayViewModel`, `PatchAndPlayTexts`, `DesktopPatchWorkspace`,
`DesktopSettingsStore`, `SettingsViewModel`, `GameFolderViewModel`, `PatchIfNeededService`,
`PatchingService`, `Fragment`, `SubFile`, `SourceDigest`, `TranslationLedger`,
`SubFileIterationSnapshotStore`, `GameVersionFileStore`, `FileHasher`, `DatFileHandler`,
`DatExportNative`, `GameLauncher`, the DAT format catalogue, ADR-0047, ADR-0069 and ADR-0033. The
access lists come from the read-only check on a Windows 11 PC with the app installed.

### Checked and sound

- The settings live in `{app}\data\config.json`, not in `%AppData%`
  (`DesktopAppDependencyInjection.cs:29-31`). Only administrators can change that folder, so the read
  path of ADR-0069's 2026-11-17 item 4 is closed.
- A settings save uses a random temp name, `FileMode.CreateNew`, a flush and a move; an unusable file
  is set aside under a random name, never over another file (`SettingsFile.cs:22-56`). The store reads
  each value on its own and refuses a path that is not fully qualified
  (`DesktopSettingsStore.cs:59-110,178-236`).
- The working folder is the app's own before anything else runs, so the locator's `data\` probe stays
  inside `{app}` (`Program.cs:39`, `DatFileLocator.cs:25-26`). The registry is read from HKLM only
  (`DatFileLocator.cs:89`), and a lost folder is replaced only after the player says so
  (`GameFolderViewModel.cs:242-251`). A program running as the player cannot drive the app's windows,
  because Windows' UIPI blocks input from a lower integrity level.
- The working copy goes through a random temp name and a move. The hash and the parse read only the
  admin-only copy, so the source cannot change between them (`DesktopPatchWorkspace.cs:70,93-94,131`,
  `PatchIfNeededService.cs:37,95`). The game folder key is 16 hex characters of a SHA-256, so no path
  escapes `data\games\` (`DesktopPatchWorkspace.cs:118-122`).
- The ledger and the snapshot are swapped atomically, parsed strictly, and sit in the admin-only
  folder, so nobody without admin rights can forge a ledger entry (`TranslationLedger.cs:76-80,95-121`,
  `SubFileIterationSnapshotStore.cs:79-109`).
- The patch writes only approved rows, only into subfiles the DAT lists and that hold text, with every
  piece at most 32767 code units, the ADR-0047 guard on every row, and the piece count equal to the
  arguments + 1; a row with no digest is skipped (`PatchingService.cs:154-198,240-282`).
- A subfile is written back only when a row changed it, and only if its unchanged serialization equals
  the bytes read, so a write never drops bytes our parser did not understand
  (`PatchingService.cs:121-125`, `DatFileHandlerExtensions.cs:41-44`). `ApplyTranslations` was the only
  caller of `PutSubfileData` and the only read-write open. Since #1810 the font step of a launch writes too:
  only font numbers fixed in our code, into a record it read through the same open (`GameFontService`, ADR-0083).
- Managed DAT parsing is bounded: every count is checked against the bytes left
  (`BinaryBoundsGuard.cs:14-32`), and `VarLenEncoder.Write` refuses a value outside 0–32767
  (`VarLenEncoder.cs:34-49`). The put buffer is exactly `data.Length` bytes, and that length is passed
  (`DatFileHandler.cs:234-250`).
- The window refuses to close and the run holds Windows' shutdown, so native handles are never closed
  under a write (`PatchAndPlayViewModel.cs:115-140`). Since #1381 the download alone lets both pass: no
  game file is open then. Our server ships the stored source argument
  order, which the export writes as the identity order (`ExportTextsQueryHandler.cs:85`).

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F4.1 | confirmed | The launcher and the game client get the app's admin token, so on Steam and custom game folders anyone who can write the game folder gets admin rights at the next „Graj” | closed by #1707 |
| F4.2 | confirmed | The player's own translation file is read as administrator through any link and copied to a file every account can read | closed by #1707 |
| F4.3 | confirmed | The own file can put any text into any row, silently, from any path, and it outlives the setting | #1714 |
| F4.4 | confirmed | `args_order` may repeat a position, and the rewiring survives a switch back to our file; a real permutation flips on every re-patch | #1715; the flip: #1721 |
| F4.5 | unproven (Qt and launcher behaviour) | The elevated launcher inherits the player's environment, and Qt 4 loads plugins from `QT_PLUGIN_PATH` | closed by #1707 |
| F4.6 | unproven (native behaviour) | DAT bytes reach `datexport.dll` with no length bound on the read | #1711 |
| F4.7 | missing bound confirmed; native effect unproven | No bound on the text per row, subfile or run; a failed write after the purge may empty the subfile | #1711 |
| F4.8 | confirmed | Per-row warnings have no limit, and the log stops for good at 1 GB | closed by #1716 |
| F4.9 | confirmed | The copy of the own file has no time limit and no cancel, while the window refuses to close | #1656 (case added) |
| F4.11 | unproven (Windows behaviour) | In the first session after an install or update (RedirectionGuard, see F1.6), Patch and Play fail closed with confusing texts | #1719 |
| F4.12 | not a finding (security); functional half unproven | The DAT path goes to `datexport.dll` as ANSI with no best-fit mapping, so no path confusion; a folder name with letters outside the code page may not open | #1717 |
| F4.13 | known | Fixed temp names in `data\games\<key>\` matter only in a developer build | ADR-0069, 2026-11-18 item 2; leftovers after a crash: #1654 |
| F4.14 | known | Cases of open tickets | #1298, #1292, #1656, #1655, #1517, #1651, #1682 |
| F4.15 | not a finding | A process named like the game blocks „Graj” | ADR-0069, 2026-11-18 item 5 (a local program's denial of service) |

### Risks handed to this review

- ADR-0069, 2026-11-17 item 4 (`:188`, the data folder swapped for a junction): **not a finding**.
  Since #1464 the folder is `{app}\data`. On an installed copy Users have only read and execute on
  `{app}` and `data\`, so nobody without admin rights can delete or replace `data\`. Limits: a
  developer build (accepted, 2026-11-18 item 2), an install an administrator moved elsewhere, and a
  start through a junction the player made (F2.3, which #1707 closed).
- ADR-0069, 2026-11-18 item 6, bullet 4 (a game folder the player can write): **confirmed** (F4.1).
  #1707 closed it, because the launcher now gets no admin rights from the app; the real launcher after
  the folder grant is in "The app without admin rights (#1707)" below. The
  remaining path from such a folder into our process is F4.6 → #1711.
- Item 6, bullet 5 (the player's own translation file): **confirmed** → #1714 (F4.3), #1715 (F4.4),
  #1716 (F4.8), #1711 (F4.7), #1656 (F4.9). F4.2, the admin read, was closed by #1707.
- ADR-0033, 2026-12-06 amendment, `:324` (the own `polish.txt` can carry hostile text):
  **confirmed** → #1714, #1715, #1716, #1711, #1656. The per-row guard does not stop hostile rows,
  because its digests have no key and the texts are public.

## Flow 5 — The desktop release workflow

Reviewed: `.github/workflows/desktop-release.yml` (both legs), `scripts/ci/desktop-release-check.sh`,
`scripts/ci/desktop-release-cleanup.sh`, `scripts/sign-desktop-release.sh`, the labeler workflow,
Dependabot, `scripts/tests/commit-image.tests.sh`, ADR-0070, ADR-0080, the runbook and spec 0016. The
live environments, their branch rules and the repository rulesets were read with GET calls only. The
signing step of #1443 does not exist yet, so it is not in this pass.

**Who can start it:** anyone with write access to the repository can dispatch it, but only a dispatch
on exactly `refs/heads/main` builds anything, and only the owner's approval in the `desktop-release`
environment lets the publish job run. Pull requests run the build leg only, with a read-only token.
**Which secrets it can reach:** none. No step reads `secrets.*` or `vars.*`. The only credential is
`GITHUB_TOKEN`: `contents: read` in the build job, and `contents: write` in the release job, after
the approval.

### Checked and sound

- Only `workflow_dispatch` and `pull_request` start it. There is no `pull_request_target`,
  `workflow_run`, `push`, tag or release trigger (`desktop-release.yml:30-55`). A self-test fails a
  PR that makes it start on a tag, a release or a new ref (`commit-image.tests.sh:446-500`); no
  guard refuses a `pull_request_target` or `workflow_run` trigger, so a review of the workflow
  file is the check for those. A release made with `GITHUB_TOKEN`
  starts no run.
- A dispatch from any ref but `refs/heads/main` fails before any build (`desktop-release.yml:82-88`,
  `desktop-release-check.sh:42-43`). The release job adds its own `if:` (`desktop-release.yml:427`), and the
  environment's branch rule allows only the branch `main`.
- `contents: write` only in the release job, and both checkouts set `persist-credentials: false`
  (`desktop-release.yml:64-65,80,431-432,443`). One gap: the release job puts its write token in job-level `env:`
  (`desktop-release.yml:433-435`), so two pinned official actions also receive it; step-level `env:` removes that (a
  case added to #1709, and fixed there: the token now reaches only the four steps that call `gh`; checkout still
  gets it through its own `token` input, and `persist-credentials: false` keeps it out of `.git/config`).
- Pull request runs get a read-only token and no secrets, the release job is skipped for them, no
  Actions cache is used, and artifacts belong to their own run (`desktop-release.yml:61-62,91-94,427,450-454`). The
  signing script's run filter leaves pull request runs out (`sign-desktop-release.sh:167-172`). The
  labeler's `pull_request_target` never checks out PR code (`labeler.yml:12-14,20-32`).
- Every action is pinned by full SHA, each equal to the upstream tag in its comment; NuGet versions are
  exact, NuGetAudit is on, and nuget.org is the only source. Inputs reach scripts only through `env:`,
  and `VERSION` matches an anchored pattern before it reaches `GITHUB_ENV`, a path, a ref or the
  release (`desktop-release-check.sh:20,35,44-45`).
- No publish over an existing tag or release. The tag comes last, and the clean-up runs only for a tag
  the job made and keeps the tag on any unclear answer (`desktop-release-check.sh:49-70`,
  `desktop-release-cleanup.sh:33-57`).
- The live environments match the runbook: admin bypass off, deployment branch `main` only, and the
  owner as the only required reviewer on `production` and `desktop-release`.
- The signing script runs every check before the touch, filters text from `main` before it shows it,
  signs the downloaded `.sha256` only after a byte-for-byte compare with the build artifact, and
  refuses a build from a commit with no signers file (`sign-desktop-release.sh:145-234,228-229,304-315`).

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F5.1 | known | A workflow on any branch, or any write credential, can publish a desktop release or change its files without this workflow; no installed app installs it | ADR-0070, 2026-12-07 amendment ("What it does not do"); ADR-0080 Context |
| F5.2 | known, with two options not weighed | `desktop-v` tags are not protected, so the signing script's "previous release" can be moved or added | fixed in #1709: the previous release must carry this key's signature and point at a run the owner approved, and a tag ruleset blocks moves and deletes (ADR-0070 and ADR-0080, amendments of 2026-12-21) |
| F5.3 | known | A write credential can stop a release from being cut or signed (availability only) | ADR-0080 "A freeze" |
| F5.4 | confirmed (low) | A rejected or failed release run can be revived for 30 days, and it publishes its old commit under a free version | fixed in #1709: a re-run never builds, is never taken by the take job and is never signed, and the release job takes one only at the head of `main` (ADR-0070, amendment of 2026-12-21) |
| F5.5 | unproven (GitHub behaviour) | The signing script proves which run built the files, not which machine ran it | fixed in #1709: both owner scripts refuse a run with a job outside GitHub's hosted runner group (the Certum one before it signs); the GitHub behaviour itself stays unproven |
| F5.6 | not a finding | The signature vouches for what the GitHub-hosted build produced, and some build inputs float (the SDK patch, the image's Inno Setup 6; since #1731 the installer is compiled with the owner's Inno Setup 6 on his computer) | trust in the build platform; an optional one-line note in ADR-0080 |

No ADR hand-off belongs to this flow. The release job publishes at once, so F1.2's swap window opens
at the publish. The signing script keeps no copy of what it checked, so it cannot tell the owner whether the
file of the test install is the one it checked (#1709). Since #1731 it prints the installer's SHA-256, which
the owner compares with the `MATCH` line of his own signing script. Since #1709 the owner also checks the
downloaded file against the `MATCH` hash before the test install, so the window no longer reaches it.

## The signing step of the release workflow

Reviewed in #1443, with the change that adds it (ADR-0082): `.github/workflows/desktop-release.yml`,
`scripts/ci/desktop-release-certum-install.ps1`, `scripts/ci/desktop-release-certum-login.ps1` and its
self-test, `installer/LotroPoPolsku.iss`, the runbook and the ADRs. The live environment, its branch rule
and the rulesets were read with GET calls only. The pull request leg had run on GitHub's runner before the
review; no run has logged in to Certum yet.

**Who can start it:** the same people as flow 5. The `sign` job of a dispatch waits for the owner's first
approval. A pull request, from a fork or not, runs the job with no environment.
**Which secrets it can reach:** the two `CERTUM_*` secrets, in its login step only, after the approval. Its
`GITHUB_TOKEN` can only read.
**What a changed workflow could do with them:** take the login, if the owner approves the run. Only `main`
may use the environment, so the change must be merged first, and it shows in the diff the runbook asks for.

### Checked and sound

- No path reads a secret, a one-time code or the open session without the owner's approval: a pull request
  runs as `refs/pull/N/merge`, which the environment's branch rule refuses even when it names the
  environment, a dispatch from another branch stops in `build`, and a re-run waits for the approval again.
- The login script clears both secrets from its environment before it starts any program, prints only fixed
  error texts, and masks the seed and every code. The self-test checks all three.
- The client is checked by SHA-256 and publisher before it runs, and the self-test sees each check refuse a
  file. The hash is the one winget lists.
- `sign` packs the files from `build` and runs none of them. The version is three plain numbers before
  Inno Setup sees it.
- The self-signed certificate cannot be made on a dispatch, and a failed login leaves no certificate to sign
  with, so the build stops.
- `install-test` requires the same certificate on all three files, a timestamp, unchanged DLLs and the
  installer the `sign` job made. Probe runs with one thing broken on purpose proved that it can fail:
  an unsigned exe (run 49127198311), signed DLLs (49127214033), no timestamp (49131516026), another SHA-256
  from the `sign` job (49131526010) and a `.sha256` file that names another file (49131538124).
- The hardware-key signing script accepts only a successful dispatch on `main`, so a pull request's
  installer cannot pass as a release.

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| SG.1 | confirmed in the code, not run | A copy of our signed exe beside someone else's library runs that library under our publisher name, and as administrator if the app asked for admin rights at start. So the signature closes F1.3 and F1.8 only for files that someone else built | closed by #1707: the owner decided on 2026-12-13 that no `sign` job is approved before that merge, a login try included, and the app asks for no admin rights since (ADR-0082, "Remaining risks"). The runbook deletes the signed file of a run that publishes nothing |
| SG.2 | confirmed | The diff the owner reads before the first approval started at a `desktop-v` tag, which anyone with write access can move | fixed in #1443: it starts at the commit of the last run the owner approved, which GitHub records and nobody can edit (the last green run would not do: a changed workflow can turn green with no approval); the case is also in #1709 |
| SG.3 | confirmed (low) | Nothing showed whose certificate signed the files before the publish | fixed in #1443: the install test prints the holder, and the owner reads it before the second approval |
| SG.4 | confirmed (low, hardening) | The install test, which runs our app, could have replaced the installer before the publish | fixed in #1443: the installer's SHA-256 goes to the later jobs as a job output |

### What stays after the signing

- ADR-0080, "A changed main": a build from a `main` that someone else changed gets our signature too.
- The stolen signing login, a risk the owner accepted on #1443 on 2026-12-11. It can sign any file in the
  owner's name, but no installed app takes an update from it (ADR-0080).
- A machine that is not GitHub's (F5.5). The login is gone since #1731, and since #1709 both of the owner's
  scripts refuse a run with a job outside GitHub's hosted runner group, the Certum one before it signs.
- First installs and installs by hand: Windows shows the publisher and does not stop a file that names
  another one or none. The player has to read it.

### Not checked

- That Certum accepts the login on GitHub's runner, that no PIN window opens, and that the issuer's
  certificate is inside the file. The first run after the merge proves it.
- What Windows says about one of our files after its certificate is revoked. Public sources say that a file
  whose timestamp is older than the revocation date stays trusted, and the runbook follows that.
- What the Windows prompts show for the signed installer and app. The owner's test install shows it.

### Since #1731 (2026-12-14)

The owner signs on his own computer (ADR-0082, amendment of 2026-12-14), so parts of this section no longer
hold:

- No workflow logs in to Certum, and the environment holds no secret. The two Certum scripts and their
  self-test are gone, and with them the stolen login and the account and code on a command line.
- The installer is compiled and signed on the owner's computer, with `scripts/ci/desktop-release-build-installer.ps1`
  and `scripts/sign-desktop-installer.ps1`. Code from `main` runs there next to his open SimplySign session,
  so he reads SG.2's diff, now with his script in it, before he signs.
- The release run's `signed-installer` job takes the installer from a draft release with a write token, and
  refuses it unless its stamp names the run and the certificate pinned in `DESKTOP_SIGNER_THUMBPRINT`
  signed it. SG.3's holder line stays, and SG.4's job output now comes from `signed-installer`.
- The draft of a rejected run holds a signed installer that no run took. The owner's script deletes it when the
  run does not take it, and the drafts of ended runs at its next start; the runbook covers the rest.
- Not checked yet: the draft as GitHub hands it to the run's token, and the signing tools on the owner's
  computer. The first release after the merge proves them.

## Flow 6 — Error reports

Reviewed in #1674, with the code that adds the reports (spec 0020, ADR-0081). The usage statistics,
the other half of this flow, are #1675.

### Checked

- What leaves the player's PC, and when, and every caller of the sender.
- The scrubber, on the forms these logs produce.
- A hostile answer from Sentry: a redirect, the body, a slow answer, TLS.
- How the elevated app starts Explorer.
- The call that hands the clipboard over to Windows when the app ends.
- A crafted `crash-report.json`.
- Two real reports, read back from Sentry.

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F6.1 | confirmed | Sentry stored the sender's country and city, read from the IP address | fixed in #1674: a scrubbing rule of the Sentry project removes them |
| F6.2 | confirmed | The privacy policy did not say that a report can hold lines of a translation file the player chose | fixed in #1674: the policy says it |
| F6.3 | confirmed | A log line cut in the middle could keep another account's name | fixed in #1674: a line is kept whole or left out |
| F6.4 | confirmed | The client kept cookies | fixed in #1674: cookies are off |

### Accepted

- The bare name of another Windows account, a share name, a proxy's host name and the player's own
  file names can stay in a report. The preview shows them, and the policy says so.
- Anyone can send a report to the project, because its address is public (ADR-0081).

### Not checked

- Which account Explorer opens the link and the folder in, when the player starts the app with
  another account's password.

## Flow 6 — Usage statistics and automatic crash reports

Reviewed in #1675 on 2026-12-14, with the code that adds the two consents (spec 0021, ADR-0081
amendment of 2026-12-14): by the method above (one read-only agent, at the branch's last
commit) and by the code review rounds of the same ticket.

### Checked

- What leaves the PC, and when. An automatic crash report goes out at the start after a crash, only
  with the first consent, and is the click report's text plus the tag `send=auto`. A session update
  goes out at start, when the switch is turned on, and as the last run's closing update; it holds two
  random ids, the times, the status, the release and the environment, and no free text.
- Names of the player or the computer: a session item has none. An automatic report goes through the
  same scrubber as a click report, and the new log lines with the profile path are caught by it.
- Nothing is sent before a consent: every automatic send asks the live answer first, and a missing,
  broken or older `consent.json` means both off. Before the question only "asked, both off" is
  written. `session.json` is never written while the box is off, and a file left from before is
  deleted at start. The release workflow checks both files after a fresh install.
- A hostile answer from Sentry: only the status is read, no redirect is followed, the body is never
  read, and a slow answer stops after 30 seconds. A 429 or a 5xx keeps the queue, which holds at most
  100 updates for at most five days.
- Races between the UI thread and a send on the thread pool, a switch turned off or on during a send,
  and the app's end during a send.
- A crafted `consent.json` or `session.json`. Only programs of the player can write them (ADR-0069),
  so a hand edit is accepted, and both files are read strictly.

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F6.5 | confirmed | A `session.json` with a null update or an empty id read as a record, and the app then failed at every start | fixed in #1675: such a file reads as broken and is replaced |
| F6.6 | confirmed | A write killed halfway left a temporary file with the installation id, which outlived "statistics off" | fixed in #1675: turning the statistics off deletes it too |

### Accepted

- An automatic report has no preview, so a name the scrubber misses can stay in it. The consent
  text and the privacy policy both say so.
- A withdrawal whose write fails makes the app delete `consent.json`, so the next start asks again
  (#1737). Only when the delete fails too (a file another program holds, a read-only file) does the
  withdrawal hold just until the app closes: at the next start the old answer is read from disk, a
  crash from that run goes out with no question when that answer allowed reports, and the statistics
  start again. The screen says so (spec 0021).
- A send already on its way finishes after the switch goes off, within 30 seconds (spec 0021).
- At the first start of a new version, the closing update with the old id and the first update with
  the new id leave one after the other from the same address. Release Health shows only totals, and
  the project stores no address.
- Anyone can send sessions to the project, because its address is public (ADR-0081).

### Not checked

- That Sentry shows the sessions of a real release: the Windows check before the merge of #1675.

## Seams between flows

Reviewed where one flow's output is another flow's input: (1) the downloaded or own file into the DAT
write, (2) the update record into the installer's restart, (3) the shell starts of the installer and
the game launcher.

### Checked and sound

- Seam 1: the bytes on disk are the bytes the ETag covers. The hash runs over the UTF-8 of the decoded
  body, and the file is written as UTF-8 with no BOM (`TranslationFileContentIntegrity.cs:19-28`,
  `TranslationFileCache.cs:24`).
- Seam 1: fields are carved, ids forward and the tail backward, so content cannot move a field of a
  whole line, and a cut last line is rejected or skipped (`TranslationLineCarver.cs:51-126`,
  `PatchingService.cs:154,191-198`). The patcher checks the placeholder count of every admitted row,
  which also covered the approve gap that #1524 closed (`PatchingService.cs:273-282`).
- Seam 1: one working copy, one ledger and one stored hash per game file for both sources. A failed
  download falls back to the last download, never to the working copy
  (`DesktopPatchWorkspace.cs:35-43,51-102`, `PatchAndPlayViewModel.cs:171-174,193-220`). The parse runs
  before the DAT opens, so a file whose every line is rejected writes nothing
  (`PatchingService.cs:56-87`).
- Seam 2: only administrators can write the update record, and Setup never reads it
  (`AppUpdateWorkspace.cs:140-142`). Each failed silent install produces one restart, which skips once;
  a player's start always tries again (owner decision of 2026-12-08 on #1679;
  `CheckForAppUpdateQueryHandler.cs:95-110`).
- Seam 2: no restore of another version on the app's path. The backup is made in the same Setup run
  with its marker last, and a backup left by a crash is deleted at the next start
  (`iss:156-161,187-194`, `AppUpdateWorkspace.cs:30-48`).
- Seam 3: both starts pass a full path, so the per-user `App Paths` key is never read
  (`InstallerFileOpener.cs:36`, `GameLauncher.cs:56-74`). No other shell start exists in `src/`, and
  Inno Setup's two restarts do no association lookup (`iss:67,197`).
- Seam 3: per-user COM registrations do not load in the elevated app (Microsoft: above Medium integrity
  "the COM runtime ignores per-user COM configuration").

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| S.2 | confirmed | The leaked own file (F4.2) also lands in the log, which every account can read and which outlives the uninstall | closed by #1707 |
| S.3 | confirmed (low) | Our own file reaches F4.8's unbounded warnings when the game and the file belong to different game versions | closed by #1716 |
| S.4 | unproven (Windows behaviour) | The patch step also holds every row of a full-size file (about 200–300 MB, estimated), which F3.2 did not count | #1720 |
| S.5 | confirmed (low) | After a partial restore, the app that Setup restarts believes it was updated and never tries again | #1710 |
| S.6 | confirmed (low) | A copy of the app outside the install folder updates the installed copy instead of itself, and installs again at every start | closed by #1712 |
| S.7 | unproven (Windows behaviour) | The shell starts may read the player's own classes (`HKCU\Software\Classes`) | closed by #1707 |
| S.8 | confirmed (low) | A saved game folder that runs through a link the player made gives F4.1's result on an admin-only install | closed by #1707 |
| – | not a finding | The update record forged by a non-admin: only administrators can write `{app}\updates`, and under F2.3 it adds nothing that F2.3 does not already give | – |

### Risks handed to this review

- ADR-0069, 2026-11-18 item 6, bullet 2 (the shell start reads `HKCU\Software\Classes`): **unproven
  (Windows behaviour)**. Microsoft documents that per-user classes win in the merged view and names an
  exception only for COM. Public write-ups show elevated processes that read per-user verbs, but UACMe
  lists two `exefile` variants as fixed in later Windows 10 builds, with no public reason. It goes
  away for the app's own starts when #1707 lands. The one elevated start #1707 keeps, its one-time
  folder grant, is listed in #1707 with this question.

One design for the environment class: F1.1, F2.1, F2.2, F4.5, F3.6, S.7, F4.1 and S.8 share one
cause: the app holds admin rights, so a program running as the player, or anyone who can write the
game folder, can reach them. While the app must run as administrator, no single change closes all of
them: direct starts with our own environment would close bullet 2, F1.1 and F4.5, and only a native
host that cleans the environment before the runtime starts would close F2.1. #1707 (owner decisions
of 2026-12-13) removes the cause instead: the app stops asking for admin rights. So these cases sit
in #1707, and the next section lists what stays elevated after it.

## Risks handed to this review by ADRs and specs

| Source | Verdict | Flow | Where it went |
|---|---|---|---|
| ADR-0069, amendment of 2026-11-17, item 4 (`:188`): the data folder swapped for a junction | not a finding: since #1464 the folder is `{app}\data`, admin-only (access list checked); a start through a player-made junction (F2.3) was closed by #1707 | 4 | – |
| ADR-0069, amendment of 2026-11-18, item 6, bullet 1: the player's environment | confirmed | 2 | closed by #1707 |
| Item 6, bullet 2: the shell start | unproven | seams | closed by #1707 for the app's own starts; confirmed for its one-time grant, and accepted (ADR-0069, 2026-12-13) |
| Item 6, bullet 3: a non-default owner policy, Administrator Protection | not a finding for the policy (KB 947721) and for UAC (access list checked); Administrator Protection untested | 2 | recorded here (F1.5); moot since #1707 |
| Item 6, bullet 4: a game folder the player can write | confirmed | 4 | closed by #1707, then #1711 |
| Item 6, bullet 5: the player's own translation file | confirmed | 4 | #1714, #1715, #1716, #1711, #1656; the admin read (F4.2) was closed by #1707 |
| ADR-0080 `:188-191`: no player can decline a signed release; the test install before the signature is the check | the decision stays as decided (owner decision of 2026-12-08 on #1679); the check has findings F1.2, F5.4, F5.5, all fixed in #1709; the case #1679 did not weigh is F2.5 (availability only) | 1, 2, 5 | #1709, #1718 |
| ADR-0080 `:197`: first installs and installs by hand | confirmed | 1 | #1443 (cases added) |
| ADR-0033, amendment of 2026-12-06 (`:324`): hostile text in the own `polish.txt` | confirmed | 4 | #1714, #1715, #1716, #1711, #1656 |
| Spec 0016 `:575`: ADR-0069's item 6 handed to #1456 | covered by the bullet verdicts above | 2 | – |

## Flow 6 — The report of a failed update

Reviewed in #1723 on 2026-12-20, with the code that adds it (spec 0020, "A failed update"; ADR-0081 amendment
of 2026-12-20): by `/security-review` (one read-only agent, at the branch's last commit),
by the code review rounds of the same ticket and by two forced failures on the owner's PC.

### Checked

- What leaves the PC, and when. The installer's log of the last attempt goes out only on a click, in place of
  the app's log. The automatic crash report never carries it.
- Names. The log goes through the same scrubber as the app's log. Two real logs of failed updates from the
  signed 0.5.0 installer, with made-up names, are the tests' fixture. Two forced failures on the owner's PC were
  sent from the app and read back from Sentry: no account name, profile path or computer name in the event or
  in the attachment.
- An old log never passes as this attempt's log: the app deletes or empties it before each Setup.
- A hostile local file. Any program of the player can write `updates\`. A planted `update-install.log` changes
  only the text the preview shows before the click. A planted `update-record.json` reaches the report only as
  a version that parses.
- The delete of the old log removes a link, not its target, and the app runs without admin rights.
- "Otwórz folder z logiem" opens a fixed path under the app's folder through Explorer.

### Findings

| Id | Outcome | What | Where it went |
|---|---|---|---|
| F6.7 | confirmed | The installer logged the account that runs Setup and the one at the screen when they differ, and the report would send both | fixed in #1723: the line names neither account, and a test checks every log line of the script |
| F6.8 | confirmed (low) | The version of a failed install went from `update-record.json` into the report as it stood | fixed in #1723: only a version that parses goes on |

### Accepted

- A OneDrive folder named after a company or a school, and the short 8.3 form of a user folder outside a
  `Users` folder, can stay in the installer's log. The preview shows them, and spec 0020 lists them.
- The names of other programs that used the app's files during the install go with the log. The privacy
  policy names them.

## The app without admin rights (#1707)

#1707 (owner decisions of 2026-12-13, not landed when this review ran) changes the app: it stops
asking for admin rights at start, a protected game folder gets a one-time write grant for the PC's
users, and the app installs per player, in the player's own profile. The verdicts above describe the
code at `ed3d47fd`, the app as players have it today.

- **Cases that go away when #1707 lands**, because the app then holds no admin rights to give: F1.1,
  F2.1, F2.2, F2.3, F3.6, F4.1, F4.2, F4.5, S.2, S.7 and S.8. They sit in #1707, in its section
  "Cases from the #1456 review", and #1707 checks each one.
- **"Checked and sound" entries that stop holding.** Some rest on folders that become the player's
  own: among them flow 1 (`{app}`, `data\` and `updates\` admin-only; the backup in an admin-only
  folder), flow 2 (the version stamp in the admin-only exe), flow 3 (the download and its side files
  in an admin-only folder), flow 4 (the settings, the ledger, the snapshot and the working copy in an
  admin-only folder; nobody without admin rights can forge a ledger entry) and seam 2 (only
  administrators can write the update record). Others rest on the app being elevated: flow 4 (UIPI
  blocks input from a lower integrity level) and seam 3 (per-user COM registrations do not load).
  Inside the player's own rights none of these is a boundary any more. #1707 already treats
  `config.json` as a file any program of the player can change, and guards the path of its grant.
- **What stays elevated after #1707**, listed in #1707 for its own `/security-review`: the one-time
  folder grant, the one migration install from 0.2.x and the start right after it, and a start the
  player elevates himself. Every installed 0.2.x keeps today's findings until it updates.
- **The one case where #1707 can make an install weaker:** after the grant every user can write a
  Program Files game folder, and if the real launcher still asks for admin rights there, a planted
  launcher gets them through a prompt the player expects. #1707 lists it as its item (iv), with the
  recommended handling.

#1707 landed after this review, and this is what it found on a Windows 11 PC (2026-12-13):

- **The app, its update and the launcher it starts run without admin rights** (medium integrity level):
  after an install, after an update, after a failed update, and right after the move from 0.2.x. The
  update's installer does too. So the cases above are closed. F2.1, F2.2 and F3.6 rest on that check
  alone, and F1.1 keeps its one exception, the move.
- **F4.2 and S.2:** only SYSTEM, Administrators and the player have rights on `data\` and the log.
- **S.7 is now proven:** Windows runs a changed `runas` command from the player's own
  `HKCU\Software\Classes\exefile` with admin rights, in place of the program the app asked for (tried with
  a test account). It stays for the one-time grant, and ADR-0069's amendment of 2026-12-13 says why that is
  accepted.
- **The launcher after the grant.** With rights on the whole folder it no longer asks for admin rights, so a
  planted launcher gets none. LOTRO's own uninstaller in that folder still runs as administrator; the owner
  accepted that. With rights on the text file only, the launcher keeps asking and stays admin-only
  (`docs/knowledge-base/launcher-write-rights-2026-12-13.md`).
- **S.8:** the grant works on the path Windows gives for the open game file, and a test covers a junction.
- **The move from 0.2.x** runs our installer as administrator once. It does not run the old uninstaller, so
  F1.1 applies to Inno Setup's own loader only.
- Not tested: Windows Administrator Protection.

The review of #1707's own change (2026-12-14) ran in a separate session on another model, with the built-in
command and the kinds its default exclusions drop (environment variables, races between a check and its
use, links, writes with admin rights in folders the player controls). It found one Medium in the guard of the
grant, and the blind second code review found two more on the same path: a grant that reached into a folder
inside the game folder, and a forced close by name in the move. All three were fixed in #1707 before its
merge: the first two with tests, and the close, now limited to Setup's own account, by a check on a Windows PC
only. The details of the first stay out of this public file. Four places where the docs said
more than the code were brought in line.

## Small notes

- Runbook step 3 of "Cutting a desktop release" (`docs/deployment/runbook.md:1449-1452`) lists the
  install, the reinstall and the uninstall. The workflow also runs installs 3 and 4 and the refused
  uninstall.
- Spec 0016 (`:266-274`) names only the installer download's 10-minute limit. The client's
  10-second limit (`InfrastructureDependencyInjection.cs:71`) also covers the installer's response
  headers. A timeout takes the clean path (`TimedOut`, then one skipped start).

## Not in this pass

- **The CLI's own download and patch path** (#699): `--tms-url`, the `.bat` wrappers,
  `DatPathResolver`, `BackupManager` and the CLI-only preflight check. #1456 handed #699 two CLI-only
  items: F3.4 and the CLI half of F3.1.
- **Every other flow of the system**, such as sign-in, accounts and the translators' features: #699.
