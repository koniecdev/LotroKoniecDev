# Knowledge Base — Empirical Findings & Research

This folder is the project's **curated knowledge base**: empirical test results, reverse-engineering
notes, reference research, and strategic decisions accumulated during development. It was originally
captured as private development notes and is committed here so the knowledge is **project-shared** —
available on every clone, to every contributor (and to any AI assistant working in this repo).

> **Nature of these notes:** Each file is a *point-in-time observation* dated at capture. Claims about
> code behavior or `file:line` citations reflect the state when written — **verify against current code
> before treating any of it as live fact.** Empirical findings about *LOTRO/DAT behavior* (chunk
> patching, vnum, translation survival) have been re-confirmed across multiple updates and are
> considered stable. See dates in each file.

---

## Index

### Russian LOTRO Translation Project (translate.lotros.ru)
Detailed analysis: [russian-project.md](russian-project.md)
- Same tech DNA: datexport.dll, TextFileMarker `0x25`, same translation format
- Pipeline: Xavian extracts DAT → SQLite → web platform → translators → review → SQLite patch `.db` → Elanor launcher applies
- Desktop launcher (Elanor, C# WPF) uses `-disablePatch -nosplash -skiprawdownload` flags on TurbineLauncher.exe
- NinjaMark: metadata in DAT subfile `620750000`, format `Ru&{version}&{date}&{subscribed}`, detects if official launcher overwrote translations

### LOTRO Companion Data Model — the `(FileId, GossipId)` join (feeds spec 0008)
Detailed analysis: [lotro-companion-data-model.md](lotro-companion-data-model.md)
- Their published XML stores each translatable game-object field it writes as the literal token `key:<FileId>:<GossipId>` — **deterministic, zero-heuristic join** with our `Translations` identity, proven three ways (their labels ⇔ our export; structural tokens ⇔ live 48.7 export; locale-stable keys)
- **A DID is unique only together with its kind** (checked 2026-12-24, ADR-0086): every bird and every consumable is also an item with the same DID. The page has the counts per file: records, texts, tokens on inner elements
- **It does not name every text** (checked 2026-12-25): 86,830 of the 268,221 rows in the quests' own text files (32%) are not in `quests.xml`, and 12% for deeds. The page also counts every place in `quests.xml` and `deeds.xml` that holds a text
- Records keyed by DID (`1879xxxxxx`); quests (14,974) + deeds (5,394) ≈ 215k token refs with semantic roles (name/description/objective N/dialog/progress); our TMS layer is named **Catalog** (never "entity")
- `lotro-data` GitHub repo **is** the live dataset (updated within days of each patch); labels needed only for category names — our English comes from our own export
- Caveats: subset coverage, join on keys never text (`${PLAYER}` vs `<--DO_NOT_TOUCH!-->`), version skew tolerated as dangling refs, no LICENSE (attribution = courtesy decision)

### Grammar marks at the end of game texts — desk research, no live test yet (2026-11-16)
Detailed analysis: [grammar-marks-2026-11-16.md](grammar-marks-2026-11-16.md) (#1370) · live test and the translator rule: #1433
- 200,150 of 792,500 live rows end with a bracket token, almost always a mark like `[e]`, `[ps]` or `[D]`; 87 different tokens
- **A mark is a set of one-letter flags that other texts select on**, proven by our own English rows: `#1:{ [n]| [p]| an[v]| a}` (the article), `{is|are[p]}`, `{he[m]|she[f]|it}`, `{'s|'[s]}`, `{second[1]|seconds}`; `m` male, `f` female, `n` name, `p` plural, `v` vowel sound, `s` ends in "s"; capitals are race and class codes
- Strong third-party evidence that the client reads `[m]`/`[f]` choices written into translated text (the Russian project, same English client); whether it reads the mark of a translated value (`Krasnolud[D]`) is unproven, and a translator cannot change the order of a composed title's parts (`args_order` stays English)
- Every English choice with a flag in it (3,762 rows) sits in a row with arguments, and our pipeline cannot add an argument; the mark is inside `source_digest` and `SourceHash`, so a mark-only change by SSG counts as changed English
- Proposed interim rule: copy every mark exactly (233 of 235 translated rows already do); the end state (lock the mark, or an editable mark from a known set) waits for the live test

### Update 50 "The Wolves of Mordor" — the first single major measured with the E5/E7 tools, and Tier 0 on a real update (2026-10-29)
Detailed analysis: [update-50/RESULTS.md](update-50/RESULTS.md) · before: [update-50/BASELINE.md](update-50/BASELINE.md)
- Measured in a **sandbox copy of the install**: the launcher patches a user-writable copy with no UAC prompt, so nobody has to click and the live game is never touched
- 49.8 → 50: 7,711 iterations (731 English), 16,949 rows added, 7,026 changed, 162 removed; the E5 iteration signal = exactly the 811 changed text subfiles, 0 missed
- E7 corpus: **97.64% survived; 1.47% collateral revert, 0.87% English changed by SSG, 0.02% removed**, every loss inside the E5 set
- **Tier 0 through `launch`:** found all 811 replaced subfiles in 0.2 s, re-patched 798,932 rows in 6.7 s (all 11,846 collateral reverts repaired), skipped all 7,026 changed rows as `source moved`; **0 Polish over changed English**; the next launch, after a launcher start, found nothing
- SSG's current launcher is **not signed**, so `launch` refused to start it; #1290 removed the signature check (ADR-0069)

### E7 — the revert rate of a fully translated corpus, counted, and the source guard on a real update (2026-10-10)
Detailed analysis: [e7-full-corpus-survival-2026-10-10.md](e7-full-corpus-survival-2026-10-10.md) · tool: `scripts/experiments/e7-corpus-survival.ps1` (#1094)
- Every 47.2 row marked `[PL] `, patched into a DAT copy, then the launcher applied the real update to 49.7 on it (forced downgrade): **97.03% survived; 2.57% collateral revert, 0.30% English changed by SSG, 0.11% removed** — 1,661 SubFiles, all of them in the E5 diff (0 missed), no loss outside them, nothing survived inside them
- **Guarded re-patch (ADR-0047) on a real update:** 785,070 written = every survivor + every collateral revert repaired; all 2,347 changed rows skipped as `source moved`; **0 Polish over changed English**; 0.41% of the corpus left in English
- 60 of the changes are letter case only — the guard treats them as changed English (compare case-sensitively in tooling: PowerShell `-eq` is not)

### Every subfile of the live English DAT round-trips byte for byte (2026-10-21)
Detailed analysis: [subfile-round-trip-scan-2026-10-21.md](subfile-round-trip-scan-2026-10-21.md) (#1194)
- Read-only scan of 311,970 subfiles (282,190 text, 806,120 fragments): **0 repeated fragment ids, 0 bytes after the last fragment, 0 round-trip mismatches, so 0 subfiles the #1194 write check refuses** (text and non-text)
- **46% of text subfiles (129,165) store fragment ids out of ascending order** — a rebuild must keep file order, never sort by id

### Which write rights stop the launcher's admin prompt — the whole folder, not the text file (2026-12-13)
Detailed analysis: [launcher-write-rights-2026-12-13.md](launcher-write-rights-2026-12-13.md) (#1707)
- Game in Program Files: with rights on the **whole folder** the real launcher stays without admin rights, and a text file it makes again inherits them; with rights on **`client_local_English.dat` only** our patch works and a game update keeps the right, but the launcher still asks at every start and a new text file has no right
- The launcher makes a deleted text file again by itself (1.99 GB in under 15 s), in clean English
- `icacls` with an inherited entry follows hard links, not junctions or symbolic links
- Never test this with the `RunAsInvoker` switch: VirtualStore makes refused writes look good

### The launcher writes a missing text file in place, and never repairs a cut one (2026-12-15)
Detailed analysis: [launcher-clean-start-write-2026-12-15.md](launcher-clean-start-write-2026-12-15.md) (#1733)
- The new `client_local_English.dat` is written under its real name: 1 MB parts downloaded into `downloading\`, written into the file in about 4 s, then forward iterations with a journal
- Stopped at 52 %, the launcher left a short file and its next start said "No data patching necessary": the game stays broken; stopped at 98 % (forward iterations), its next start finished the file
- Stopped while a batch of forward iterations runs, it leaves its journal `client_local_English.dat.jrnl`; its next start deletes the journal and finishes the file
- The DAT header's file size (offset 0x148) equals the length of every whole file and is larger than a file cut while the parts are written; a whole file has zero bytes near its end, so zeros prove nothing

### Which game fonts have Polish letters, and how a font can be changed (2026-12-23)
Detailed analysis: [game-fonts-2026-12-23.md](game-fonts-2026-12-23.md) (#1584) · decision: ADR-0083
- **45 of the 48 fonts have every Polish letter; three have only "ó"**, and the game draws "?" for a missing letter. Three layout values and the game's default font name one of those three
- Seen in the game: "?" in the descriptions, naming hints and trait names on character creation, and in the search field at a neighbourhood gate. Read from the files, not seen: a few crafting, auction and housing texts. The deed log and the start screen are fine
- **Changing the number of the font repairs the letters (seen by the owner, 2026-12-25).** A copy of a good font under a bad number does not
- A layout (`0x22`), the default font (`58000000`) and a font (`0x42`) can be written like text and put back; **a real update (Update 50 to the current version) left them alone** and replaced only what SSG changed
- **A write stopped in the middle can lose the whole subfile, text included, and the launcher does not bring it back**

### The DAT library has a safe way to save (2026-12-23)
Detailed analysis: [dat-library-journal-2026-12-23.md](dat-library-journal-2026-12-23.md) (#1800) · decision: ADR-0085
- With the open flag `0x100` (386 instead of 130) the library saves through a journal, `<game file>.jrnl`, as the launcher does. **A killed patch then loses no text**; with 130 it can lose the record it is writing
- **A number at `0x16C` of the header marks a half-changed file.** It is not 0 only then. Such a file opens without an error and lists thousands of records too few; the next open with 386 finishes it, and so does the launcher
- A journal next to a file without the mark means nothing
- **`Flush` can say 1 after a failed save.** Only two good answers in a row prove it. In a folder that refuses new files 386 saves nothing and 130 works
- **A full disk breaks the game file with 130** (it does not open again, also when there is space). With 386 it stays whole or is finished later

### DAT Protection: NOT NEEDED — Translations Survive Updates (incl. MAJOR), per-SubFile
Detailed analysis: [dat-protection.md](dat-protection.md)
- **PROVEN by 9 independent tests** including majors 47.2→48.0 (2026-04-23) and 48.8→49.1 (2026-08-02)
- Launcher uses chunk-based patching — fragments in untouched chunks stay byte-for-byte intact
- **Refined 2026-08-02: survival is per-SubFile, not per-fragment** — an update that modifies a
  SubFile replaces the whole chunk and reverts our fragments inside it (first observed 48.8→49.1:
  1/8 reverted); repair = normal re-patch / the spec-0001 invalidation loop
- `attrib +R` protection is unnecessary; legacy `HandleUpdatePath` is actively harmful; vnum-trigger is dead
- Simplified flow (hash-based patch + fire-and-forget) is fully validated

### Live Test — Major Update 2026-04-23 (47.2 → 48.0)
Detailed analysis: [live-test-2026-04-23.md](live-test-2026-04-23.md) · raw intel: [update-48.0/](update-48.0/)
- **First major update since simplified flow existed** — 47.2 → 48.0 (Hatokáli Fells + Rhûn content)
- 4 independent survival channels verified: in-game, export presence, diff stability, launch log
- datexport.dll READ + WRITE paths confirmed compatible with 48.0 DAT schema
- Program Files (x86) perms gotcha: first launch failed non-elevated, retry as admin worked — installer needs UAC manifest

### Live Test — Update 2026-06-25 (48.0 → 48.7)
Detailed analysis: [live-test-2026-06-25.md](live-test-2026-06-25.md) · committed artifacts: [update-48.7/](update-48.7/) · raw intel: `intel/update-48.7/`
- **Second live update; first via the SKIP-path branch** — translations already resident (hash match) → launch only fires the launcher
- 4 independent survival channels verified again; 8/8 byte-identical across 204 diff hunks
- Translations persisted untouched across the whole 48.x cycle (Apr→Jun, identical DAT SHA256 `833C22DE…1826`) with zero re-patch
- datexport.dll READ + WRITE confirmed on 48.7 DAT schema; vnum 112/3 unchanged (4th cycle); forum-fetcher independently returned "48.7"
- DAT grew by exactly +1 MiB = one allocation block (reinforces chunk-based model)

### Live Test — 2026-07-11 (48.8) — first real-world AUDIT-SEC run
Detailed analysis: [live-test-2026-07-11.md](live-test-2026-07-11.md)
- All 7 AUDIT-SEC PRs (#422-429) validated on real Windows for the first time: 42/42 Infrastructure + 23/23 E2E on a main worktree
- AUDIT-SEC-02 (launcher Authenticode) + AUDIT-SEC-03 (restricted DLL search path) confirmed by a live SKIP launch and a forced live PATCH (8/8, 0 warnings) against the real signed launcher and production DAT. The Authenticode check was removed on 2026-10-30, because SSG no longer signs the launcher (#1290, ADR-0069)
- Live forum fetch returned 48.8 while vnum stayed 112/3 — 5th unchanged cycle
- `launch`'s SKIP path never refreshes the stored ForumVersion — only a standalone `patch` does (code-verified); the manual export→import gap is decided in #443 + ADR-0030

### Live Test — Major Update 2026-08-02 (48.8 → 49.1 "In Good Company")
Detailed analysis: [live-test-2026-08-02.md](live-test-2026-08-02.md) · committed artifacts: [update-49/](update-49/) · raw intel: `intel/update-49/`
- **Third live update-test; first MAJOR since 48.0 and first with the TMS deployed** — U49 released 2026-07-22, client landed on 49.1
- **Survival 7/8 — first real casualty in 9 tests, mechanism fully understood:** SSG added 4 fragments to SubFile 620757435 → launcher replaced the whole chunk → our fragment reverted to its (unchanged) English original; counter-proof: surviving pairs' SubFiles kept identical fragment counts
- Content-wise a full major (+7,192 fragments — more than 48.0) at a DAT growth of exactly +1 MiB (in-place chunk rewrites; second consecutive equal-1-MiB growth)
- datexport.dll READ+WRITE confirmed on 49.1; vnum 112/3 (6th cycle); forum-fetcher returned "49.1"
- Our `launch` deliberately skipped this cycle (LEGAL-08 made repo polish.txt synthetic — hash mismatch would have patched synthetic text into the live game); update ran through the official launcher

### Live Test — Chunk Patches 2026-03-16..22
Detailed analysis: [live-test-2026-03-16.md](live-test-2026-03-16.md)
- 5 chunk-patch tests, all simplified-flow branches verified
- Legacy flow: harmful (double UAC, kills game) — confirmed bad
- SKIP path: 2026-03-22 confirmed (hash match → launch in 255ms)

### datexport.dll — the read-only open flag is bit `0x4`, and `export` needs NO elevation (2026-08-07)
Detailed analysis: [datexport-readonly-open-2026-08-07.md](datexport-readonly-open-2026-08-07.md)
- `OpenFlagsRead = 2` never set the read-only bit, so every "read" open asked the OS for `GENERIC_READ|`**`WRITE`** and failed on a file we cannot write; `= 6` (`0x2|0x4`) is the whole fix
- Proven three ways: x86 disassembly of the open helper (`0x10012bb0`), a flag matrix over `attrib +R` / ACL / writable, and a **non-elevated `export` off the live Program Files DAT** — exit 0, DAT byte-identical
- **Measurement trap:** `icacls /deny "(W)"` also denies `SYNCHRONIZE`, so it blocks reads and is not a Program Files proxy — build one with `/inheritance:r /grant:r "user:(RX)"` and assert both preconditions
- Supersedes the "export from a backup copy" workaround in the 48.7 / 49 baselines; #443 Option A is delivered (#629)

### E5 — a per-SubFile size/iteration snapshot detects SSG chunk replacement (2026-08-17)
Detailed analysis: [update-49/RESULTS.md](update-49/RESULTS.md) §E5 · tool: `scripts/experiments/e5-subfile-metadata-snapshot.ps1` (#656/#657)
- **Detector predicate: iteration moved ∨ FileId vanished = chunk replaced since our patch.** Ground-truth coverage 1,277/1,277 touched SubFiles (899 iteration + 378 removed), **0 missed**; negative control (plain launcher start) all-zero despite E1-F1's every-start mtime write
- Measured on a LIVE update (49.1→49.3 hit mid-experiment: 57 replaced / +122 / −9, all caught); the 48.8 backup was diffed **offline** via `-DatPath` — full update-cycle measurement without touching the live install
- One non-elevated read-only open + `GetSubfileSizes` = 0.2 s warm / 1.4 s cold; `size` is a subset of `iteration`, `Version` is dead as a signal
- Redesigns Tier-0 (#565): metadata snapshot replaces content sampling; the diff set is the repair set; the ADR-0047 row-level guard stays (write admission, complementary)
- PowerShell interop trap: loading datexport.dll by absolute path needs `LoadLibraryExW` + `LOAD_WITH_ALTERED_SEARCH_PATH` or its beside-the-DLL dependencies (msvcr71 & co.) don't resolve (win32 error 126)

### E6 — a FileSystemWatcher sees the launcher's writes during the hold, but silence on our DAT is not "update finished" (2026-10-10)
Detailed analysis: [update-49/RESULTS.md](update-49/RESULTS.md) §E6 · tool: `scripts/experiments/e6-fsw-observability.ps1` (#660)
- Measured on a **real cumulative update 47.2 → 49.7** (second box, launcher idle since 2026-04-18: two majors, 5,897 iterations, 1.04 GB) plus two forced-downgrade replays and a plain start
- **Watcher sees writes DURING the hold:** events at most 0.94 s apart through every 3.3–3.9 s English apply, 0 buffer overflows — also in a replay with no polling at all. A self-test shows a generic held-handle writer stays invisible until close, so this is the launcher's write pattern, not a watcher guarantee
- **But the launcher patches DATs one by one and held the English DAT 108.6 s with no write** before its own apply ⇒ "30 s quiet while held" happens mid-update ⇒ **owner decision: branch B cut from MVP** (spec 0012 Q9); the DAT was free the moment patching ended in every observed update, so branch A always had its window
- Every-start write = one moment of lastwrite/other events, no size event; apply = 10–19 moments with size events — but size is no general apply signature (49.4 left the DAT size unchanged); an E5 snapshot diff after a write burst is the sturdier discriminator — adopted as the Tier 1 re-patch trigger (spec 0012 Q10)
- Our own full `patch` (806,120 rows, on a DAT copy) gives the watcher only 22 events in 5.9 s, 0 overflows — the own-write load the Tier 1 loop must filter is negligible
- Side results: E5 on the cumulative update — iteration 1,223 vs size 998 (size missed 18%); a forced-downgrade replay converges **per SubFile, not byte for byte** (E5 diff 0, a different SHA256 every run) ⇒ simulator-based tests (#567) compare snapshots or exports, never file hashes

### Game version sources — nothing local knows "49.4"; the announcement is the signal (2026-08-25)
Detailed analysis: [game-version-sources-2026-08-25.md](game-version-sources-2026-08-25.md)
- The launcher beacon: GLS `GetDatacenters` → `lotrolauncher.server.config.xml` → `Game.Version` = `3601.0066.7272.4024`, **identical to the 2025-08-29 Wayback snapshot** — installer image version, dead like vnum; the real "patch needed" is `patchclient.dll`'s binary protocol on `patch.lotro.com:6015` comparing per-file stamps ("files differ", never a number)
- LOTRO Companion tags releases by hand (`On24.4`) — not a signal (#384 closed)
- **Steam News API** (`ISteamNews/GetNewsForApp?appid=212500`) carries every "Update X Release Notes" as JSON with timestamps — the watcher's source from now on (#85); forum RSS is the fallback, never the HTML
- Windows check the same day: `ProjectVersion` file (`120`, install-day mtime, dead), exe build `4704.0070.4459.4020` logged in `lotroclient64.log` while the server config says `3601.…` (Game.Version is detached from the running client), zero "49.x" in any launcher/client log; `PatchClient.log` downloads `…/patch/iterations/client_cell_5.dat-7381` — per-DAT iterations are literal, monotonic URL segments
- Consequence: the version is a human label on an export; the deterministic local identity is the per-SubFile fingerprint (E5); player safety is the `source_digest` guard, not the watcher

### DAT Vnum — definitively schema-version, not content-version
Detailed analysis: [vnum-observations.md](vnum-observations.md)
- Vnum 112/3 unchanged across 45.x → 47.x → **48.0 major** → 48.7 → 48.8 → **49.1 major** — 6 cycles (two majors), zero movement (latest: [live-test-2026-08-02.md](live-test-2026-08-02.md))
- Vnum = DAT binary schema version, NOT content version — any vnum-triggered logic is dead
- Forum version ("48.0") is the reliable content identifier

### DAT Export Diffs
Detailed analysis: [dat-export-diff-2026-03-22.md](dat-export-diff-2026-03-22.md)
- 47.1→47.2: ~5000 lines, skill rewording
- 47.2→48.0: 587 hunks, +4,231 fragments, new region — stats in [update-48.0/RESULTS.md](update-48.0/RESULTS.md); the raw diff lives in the gitignored `intel/` (repo copy removed 2026-07, LEGAL-08 — verbatim game text)
- 48.8→49.1: 694 hunks, +7,192 fragments — stats in [update-49/RESULTS.md](update-49/RESULTS.md); raw diff only in the gitignored `intel/update-49/` (LEGAL-08)

### LOTRO Update History
Detailed analysis: [lotro-update-history.md](lotro-update-history.md)
- 45.1 → 45.4.1 → 46 → 46.1 → 47 (major) → 47.1 → 47.1.1 → 47.2 → 48.0 (major, 2026-04-23) → 48.7 (2026-06-25) → 48.8 (observed 2026-07-11) → 49 "In Good Company" (major, 2026-07-22) → 49.1 (observed 2026-08-02) → 49.3 (observed 2026-08-17 during E5) → 49.4 (observed 2026-08-22) → 49.5 → 49.6 → 49.7 (observed 2026-10-10 during E6)
- 48.0 content: Hatokáli Fells, Rhûn expansion, Deluxe housing, Edit UI feature

### Game Update Detection & Translation Versioning
Detailed analysis: [update-detection-strategy.md](update-detection-strategy.md)
- Vnum-triggered re-patch is WRONG (would never fire + would be destructive if it did)
- Only valid local trigger: translation file hash change
- Target model superseded by `docs/specs/0001-game-update-lifecycle-and-translation-invalidation.md`
  (forum-only `GameVersion` lifecycle + status-based invalidation); the core insight stands
- Simplified flow is CORRECT as MVP — hash-based trigger naturally evolves into the API model
- Automation of the manual export→upload ceremony re-examined 2026-07-11: `docs/adr/0030` (stays manual, VM runner deferred, #85 gains an e-mail alert)

### VM Test Plan (Friend's 2-Year-Old LOTRO)
Detailed analysis: [vm-test-plan.md](vm-test-plan.md)
- Friend has ~2-year-old LOTRO — potential goldmine for testing a pre-45 version jump
- VM approach: copy his files → snapshot → infinite test attempts
- No registry needed (zero LOTRO registry entries on user's PC)
- Never executed; the separate VM-as-unattended-export-runner idea was deferred in ADR-0030 (2026-07-11)

### Project Strategy Decisions
Detailed analysis: [project-strategy.md](project-strategy.md)
- OSS code (patcher), controlled translations (web platform with review)
- Glossary/style guide critical for consistency (e.g., Tolkien proper nouns)
- Web platform (M3) = for translators; WPF app (M4) = for gamers
- Three presentation layers (CLI + Web + WPF) over shared handlers — the file's "MediatR" wording predates ADR-0001 (no mediator; in-house handler interfaces)

---

## `update-48.0/` — raw intel from the 48.0 major-update test (2026-04-23)

Text evidence behind the 48.0 findings. The multi-GB DAT backups and 82 MB full exports are intentionally
**not** committed (they live in the gitignored `intel/` folder and are regenerable from a LOTRO install);
only the irreplaceable text artifacts are preserved here:

| File | What it is |
|------|-----------|
| [`BASELINE.md`](update-48.0/BASELINE.md) | Pre-update 47.2 snapshot: DAT hash, export stats, the 8 translation pairs |
| [`RESULTS.md`](update-48.0/RESULTS.md) | Full 47.2→48.0 test results, metrics, verdict |
| `diff-47.2-vs-48.0.txt` | Unified diff of the two full exports (587 hunks) — repo copy removed 2026-07 (LEGAL-08, verbatim game text); survives only in the gitignored `intel/update-48.0/`, stats preserved in `RESULTS.md` |
| [`launch-during-update.log`](update-48.0/launch-during-update.log) | Serilog of the launch flow during the update |
| `polish-pre-48.txt` | `polish.txt` snapshot at test time |
| `version-file-pre-48.txt` / `version-file-post-48.txt` | Version file before/after the run |

---

## `update-48.7/` — committed text artifacts from the 48.0 → 48.7 test (2026-06-25)

Same shape as `update-48.0/`. The 1.76 GB DAT backups + 78 MB full exports live in the gitignored
`intel/update-48.7/`; committed here are the irreplaceable text artifacts:

| File | What it is |
|------|-----------|
| [`BASELINE.md`](update-48.7/BASELINE.md) | Pre-update 48.0 snapshot: DAT hash, export stats, the 8 translation pairs |
| [`RESULTS.md`](update-48.7/RESULTS.md) | Full 48.0→48.7 results, metrics, verdict |
| `diff-48.0-vs-48.7.txt` | Unified diff of the two full exports (131 KB, 204 hunks) — repo copy removed 2026-07 (LEGAL-08, verbatim game text); survives only in the gitignored `intel/update-48.7/`, stats preserved in `RESULTS.md` |
| `polish-pre-48.7.txt` | `polish.txt` snapshot at test time |
| `version-file-pre-48.7.txt` | `48|112|3|<hash>` before the run |

No separate launch log was committed for 48.7 — the SKIP-path launch timeline is captured inside
[`RESULTS.md`](update-48.7/RESULTS.md) ("Launch log timeline"); raw logs live in the gitignored `intel/update-48.7/`.

---

## `update-49/` — committed text artifacts from the 48.8 → 49.1 test (2026-08-02)

Same shape as the folders above (quest text in synthetic LEGAL-08 equivalents). DAT backups
(~1.76 GB each), full exports (82.6/83.1 MB) and the raw diff live in the gitignored
`intel/update-49/`; committed here:

| File | What it is |
|------|-----------|
| [`BASELINE.md`](update-49/BASELINE.md) | Pre-update 48.8 snapshot: DAT hash, export stats, the polish.txt fork after LEGAL-08 (repo file synthetic vs DAT-resident set), 8/8 survival baseline |
| [`RESULTS.md`](update-49/RESULTS.md) | Full 48.8→49.1 results: 7/8 survival, the per-SubFile revert mechanism + counter-proof, diff stats, vnum, WRITE test; experiments E1–E4 (2026-08-02) and E5 (2026-08-17, incl. the live 49.1→49.3 measurement) |

No launch log this cycle — our `launch` was deliberately skipped (see RESULTS §deviation).

## `update-50/` — the 49.8 → 50 measurement (2026-10-28 baseline, 2026-10-29 update)

No game text is committed. The DAT backups (~1.9 GB each), full exports (~100 MB), E5 snapshots,
capture logs and the analysis scripts live in the gitignored `intel/update-50/`; committed here:

| File | What it is |
|------|-----------|
| [`BASELINE.md`](update-50/BASELINE.md) | Pre-update 49.8 snapshot: DAT hash, export and E5 counts, the marked E7 corpus, and the sandbox install that patches with no UAC prompt |
| [`RESULTS.md`](update-50/RESULTS.md) | The real update in the sandbox, E7 on the marked corpus, Tier 0 repair through three `launch` runs, and the unsigned launcher (#1290) |

---

## Related committed docs (broader context)

- [`../../CLAUDE.md`](../../CLAUDE.md) — project memory: architecture, roadmap digest, house rules (live backlog: `gh issue list`)
- [`../RUSSIAN_PROJECT_RESEARCH.md`](../RUSSIAN_PROJECT_RESEARCH.md) — full raw Russian-project research (dated 2026-02-09; [russian-project.md](russian-project.md) is its distilled digest)

Earlier raw launch-flow reconstructions (the pre-knowledge-base `LIVE_TEST_RESULTS.md`) were
distilled into [`live-test-2026-03-16.md`](live-test-2026-03-16.md) and the dated files above.
