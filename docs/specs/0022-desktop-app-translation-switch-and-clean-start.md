# Spec 0022: Turning the translation off, and a clean start of the game's texts

- **Status:** Implemented
- **Date:** 2026-12-15
- **Author:** koniecdev
- **Ticket:** #1733 (M4-30)
- **Related:** spec 0016 (installer, uninstall, protected game folder), spec 0012 (Tier 0 snapshot),
  ADR-0033 (amendment of 2026-12-15), ADR-0047 §3 and §4, ADR-0069 (amendment of 2026-12-13),
  `docs/knowledge-base/launcher-write-rights-2026-12-13.md`,
  `docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`, #1728, #1707, #383, #1745

## Business context

A player who installed the Polish translation has no way back to the English game. Nothing in the
app turns the translation off, and uninstalling the app leaves the game in Polish. A player who moved
from the CLI also keeps some old Polish texts that nothing can remove. Only the game's launcher can
give the text file back in clean English: when the file is missing, it makes the whole file again at
its next start (tested on 2026-12-13, 3 of 3 tries, then 0 of 5 a few hours later).

## Goal

The player turns the translation off and gets the English game, turns it on and gets Polish again,
repairs every old Polish text with one button, and can get the English game back when uninstalling.

## In scope

- A switch „Spolszczenie” and a button „Napraw teksty” in the settings window.
- The clean start in the „Graj” path: the game's text file is set aside, the launcher makes a new
  one, and the next „Graj” checks it and either keeps it or puts the old file back.
- The uninstaller's question „Przywrócić angielską wersję gry?”.

## Out of scope

- Noticing a launcher repair or a hand delete that happens outside the app: #383.
- Restoring English from the translation server: the server's English can be older than the game's
  (the masking class of ADR-0047), and the `||` file carries no English.
- A copy of the game file kept by the app: 2 GB per game, and stale after every game update.

## Owner decisions

From the ticket body (2026-12-14) and the two `**Owner decision:**` comments on #1733 (2026-12-15):

1. A switch, not a one-time button. The switch and „Napraw teksty” sit in the settings window, and
   „Napraw teksty” is part of this work.
2. When the launcher does not make a new file, the app puts the old file back at the next „Graj”.
   The game works, still in Polish. The app says that the clean start failed and tries again at the
   „Graj” after that.
3. The uninstaller asks „Przywrócić angielską wersję gry?”. The default button (Enter) is „Nie”. A
   silent uninstall never touches the game file. This reverses decision 4 on #45 (2026-11-16: "the
   game folder is never touched").
4. Setting the file aside needs the right to add a file in the game folder. The "only the text file"
   grant of #1707 does not give it, so the clean start's question offers only „Cały folder gry” and
   „Nie teraz” (2026-12-15, answer 1).
5. The switch reverses decision 2 on #1668 (2026-12-07: „Graj” always applies the translation) and
   the ADR-0033 line "No setting turns the patch off" (2026-12-15, answer 2).
6. Off means English for every game the app points at, a newly chosen game folder included. The
   clean start state is kept per game file, not once for the app (2026-12-15, answer 3).
7. An uninstaller that UAC raised does not ask and does not touch the game (2026-12-15, answer 4).
   "Raised" means `RunsRaisedByUac`, the same rule as the app's `AdminRightsCheck`: with UAC off, or for
   the built-in Administrator, the uninstaller still asks.
8. A new file shorter than the size its DAT header records is broken (R4(c)), because the launcher
   writes in place and never repairs a cut file (measured,
   `docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`). A good new file still replaces the
   old one at once. Keeping the old file until something proves the new one is #1745 (2026-12-15,
   second `**Owner decision:**` comment, answer 1).
9. A „Napraw teksty” request can be withdrawn while nothing has been moved yet (2026-12-15, second
   `**Owner decision:**` comment, answer 2).

## Business rules & edge cases

### State

- `config.json` gets `translationEnabled` (a JSON bool). A missing key or `null` means on. Another
  JSON kind is dropped with a note, as every other value of the file is (ADR-0067 §7).
- Each game file has two markers in its own folder under `data\games\<key>\` (`DesktopPatchWorkspace`):
  - `clean-start-requested`: „Napraw teksty” asked for a clean start of this game.
  - `clean-game-file`: the game file is the launcher's clean English file, and the app has not
    patched it since.
- The file set aside is `client_local_English.dat.lotropopolsku-odlozony`, next to the game file
  (`DatFileConstants.SetAsideDatFileName`). It is a rename in the same folder, never a 2 GB copy.
  It is never the CLI's `.backup`.
- A game folder counts as a game folder when it holds the game file or the file set aside, at start,
  in the settings window and in „Graj”.

### Before the run (the question about rights comes between runs, as in #1707)

- **P1.** A set-aside is due when there is no file set aside, the game file and `LotroLauncher.exe`
  exist (only the launcher makes the new file), and either the switch is off and `clean-game-file` is
  missing, or the switch is on and `clean-start-requested` exists. Then the check asks for the right to
  add a file in the game folder.
- **P2.** Otherwise, with the switch on, the check of #1707 runs as before.
- **P3.** Otherwise there is no check: the run writes nothing into the game folder. The one exception is a
  write that was stopped while it changed the game file: every „Graj” finishes it first (ADR-0085).
- The whole-folder check holds the game file, applies the path rules, then tries to add a file in the
  folder (a pass means nothing to ask), then the guard's tree rules and tries. A whole-folder grant
  counts only when the file check and the folder check both pass.

### The run

- **R2.** No game file and no file set aside: „Nie znaleziono pliku gry…”, as before.
- **R3.** The game or the launcher runs: nothing moves, as before.
- **R4.** A file set aside exists. The next „Graj” settles it:
  - (a) No new game file: the file set aside goes back. The status says the clean start failed and,
    when a set-aside is still due, that the next „Graj” tries again. The run then goes on (R6 or R7)
    and moves nothing again.
  - (b) A program still holds the new file open for writing: no file changes, the launcher starts,
    and the status asks the player to close it at its login screen and click „Graj” again. A journal
    next to the game file decides nothing: „Graj” and the uninstall settle only while no launcher
    runs, so a journal there is left from a write that stopped. A mark in the header of the game file
    says if that write had already changed the file. The settle finishes such a write first, before
    (a) (ADR-0085). Then the checks of (c) judge the file.
  - (c) The new file is broken (its length is under half the length of the file set aside, it has no
    DAT header, it is shorter than the file size its DAT header records, it cannot be opened read-only,
    it lists no text subfile, or it lists under 90 % of the text subfiles of the last patch's
    snapshot): the new file is deleted and the old one goes back, as in (a). The launcher writes the
    file in place, and a launcher stopped while it writes leaves a short file that it never repairs;
    the header check catches that file (`docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`).
    A launcher stopped while it applies updates leaves a whole file, which its next start finishes, or a
    half-changed file, which the settle finishes. A half-changed file that cannot be finished cannot be
    opened, so it counts as broken. The length limit is loose on purpose: each patch run can grow our file by 1 MiB
    (`docs/knowledge-base/update-50/RESULTS.md`), so the old file can be far larger than a clean one.
  - (d) The new file is good: the game's patch state is cleared (the ledger, the iteration snapshot
    and the game version file with the stored hash), `clean-start-requested` goes, `clean-game-file`
    is written, and the file set aside is deleted. The ledger goes last before the mark, so a reset cut
    short keeps it with the old file. When the delete fails, the launcher starts with no
    patch and the status says the old file is removed at the next „Graj”.
  - (e) The game file is marked clean and a file set aside is still there: a settle kept the new file and
    could not delete the old one. Only the delete is tried again. The old file back would be Polish with
    no ledger, so its rows that hold a text the server's file does not list would stay skipped (ADR-0047
    §4 and its amendment of 2026-12-19).
  - The app never patches while a file set aside exists.
- **R5.** A set-aside is due (P1, read again) and nothing went back in this run: the game file is
  renamed, and the launcher starts from the game folder with no download and no patch.
  - „Nie teraz” or a "No" at the Windows prompt moves nothing. After a refused folder or a failed grant
    the move is still tried: a folder the app may not ask about can still let the player write. When
    Windows refuses the move, nothing moves. The status says the clean start needs rights to the whole
    game folder (after a failed grant, with a report), or names the folder when the app had nothing to
    ask. The run then goes on (R6 or R7).
  - The `clean-game-file` mark goes before the move: next to a file set aside it means that a settle
    already kept the launcher's new file and only the delete of the old one failed.
  - With the switch off, the game then plays in Polish for this run, and the status says so.
- **R6.** Switch off: the launcher starts. No download, no patch.
- **R7.** Switch on: the flow of today (download, patch, fonts, launch), and `clean-game-file` goes right
  before the patch. A run that fails at the download keeps it, because the game file is still clean.
  After a clean start the stored hash is gone, so the patch runs from zero, and on clean English every
  row whose English matches is written (ADR-0047 §3, clause (a)). The fonts step points texts to fonts with Polish
  letters (ADR-0083). It needs no undo of its own: a clean start replaces the whole file, fonts included.

### The patch state is cleared at the settle, never at the move

A file that goes back must keep its ledger: without it every row that holds an older Polish the
server's file does not list is skipped as "source moved" (ADR-0047 §4 and its amendment of
2026-12-19). This differs from the ticket's task "clear the ledger when
the file is moved aside". Clearing only the ledger is not enough either: the stored hash in the game
version file would make the next „Graj” skip the patch.

### Settings window

- The switch is saved by „Zapisz” with the other fields, under the busy gate. „Anuluj” drops a change
  that was not saved.
- „Napraw teksty” shows only while the switch in the window is on. It needs a saved game folder that
  holds a game, no clean start under way, and a game file that is not already marked clean (a patch
  from zero repairs that one, with no second download). It writes `clean-start-requested` for the
  saved game at once, under the busy gate, and „Anuluj” does not undo it. The request counts only while the saved
  switch is on (P1). It closes an open question about rights, as a save does.
- While the request waits and no file is set aside, the same place shows „Anuluj naprawę tekstów”. It
  deletes `clean-start-requested` at once, under the busy gate, and closes an open question about
  rights too. Once the file is set aside, neither button works until the next „Graj” settles it.
- The main window shows a line while the switch is off.

### Uninstall

- A non-silent uninstaller that UAC did not raise starts `LotroPoPolsku.exe /restore-english` in
  `CurUninstallStepChanged(usUninstall)`, after Inno's own "remove?" confirmation and before any file
  goes, and waits for it. The uninstall goes on whatever the app does.
- The app reads the flag before anything else. A start that UAC raised, or a second copy, ends quietly.
  It never opens a window of its own, never runs the update and never asks about a crash or a consent.
- It asks only when the saved folder passes the store's own check, holds `LotroLauncher.exe` and the
  game file or the file set aside, and the game file is not marked as the launcher's clean one.
- A running game or launcher gives a Polish message, and nothing changes.
- A file set aside is settled first, as the next „Graj” would settle it (R4), also next to a game file
  marked clean (R4(e)): no „Graj” comes after the uninstall. The launcher's new file stays when it is
  whole, else the old file goes back. When a program still writes the new file, nothing changes and a message
  says so. When the old file cannot be deleted, a message names it, so the player can delete the 2 GB by
  hand. After the settle the app asks only when a Polish game file is left.
- The question is a Windows message box with „Nie” as the default button, the game folder and one
  line on what each answer does. „Tak” deletes the game file and any file set aside, clears the game's
  patch state and writes `clean-game-file`; the stored hash goes first, before the game file, so a
  later install never skips its patch on the launcher's clean file. „Nie” changes nothing more.
- A file Windows refuses gives a Polish message, and the uninstall goes on.

## Contract

- **Trigger:** „Graj” and the settings window in the desktop app; `LotroPoPolsku.exe /restore-english`
  from the uninstaller.
- **Input:** `SettleCleanStartCommand(DatFilePath, Files)`, `StartLauncherCommand(GameFolder)`,
  `FindEnglishRestoreQuery(DatFilePath, Files)`, `RestoreEnglishCommand(DatFilePath, Files)`,
  `CheckGameFolderAccessQuery(DatFilePath, Need)`.
- **Output:** `CleanStartSettlement`, the Polish status of „Graj”, the uninstaller's message boxes.
- **Errors:** every file step answers with a `Result`; a failure is shown in Polish, with a report
  only where the player cannot fix the cause.
- **Files touched:** `client_local_English.dat`, its journal `client_local_English.dat.jrnl` (ADR-0085) and
  `client_local_English.dat.lotropopolsku-odlozony` in the game folder; under `data\games\<key>\`: `polish.txt.ledger`, `polish.txt.iterations`,
  `last_known_game_version.txt`, `clean-start-requested`, `clean-game-file`; `config.json`.

## Acceptance criteria

- [ ] With the switch off, the game shows English after the launcher made its new file, and „Graj”
      writes nothing into the game file.
- [ ] With the switch on again, „Graj” puts the current translation on.
- [ ] „Napraw teksty” on a game with old Polish texts leaves none of them after the next „Graj”.
- [ ] If the launcher does not make a new file, the next „Graj” puts the old file back and the game starts.
- [ ] The uninstaller asks the question with „Nie” as the default. „Tak” deletes the game's text
      file. A silent uninstall never touches it.
- [ ] The clean start's question offers only „Cały folder gry” and „Nie teraz”. „Nie teraz” and a "No"
      at the Windows prompt move nothing, and a move Windows refuses moves nothing.
- [ ] Off means English for a newly chosen game folder too.
- [ ] An uninstaller raised by UAC asks nothing and touches nothing.
- [ ] After a crash between the move and the launcher's new file, or a launcher started by hand, the
      next „Graj” settles the file set aside.
- [ ] After a clean file, neither the game version file nor the ledger makes „Graj” skip the patch.
- [ ] A broken new file that no program writes is deleted and the old file goes back; a file set
      aside that cannot be deleted never blocks a run.
- [ ] A new file shorter than the size its DAT header records counts as broken.
- [ ] A waiting „Napraw teksty” request can be withdrawn with „Anuluj naprawę tekstów” until the game
      file is set aside.
- [ ] Both silent uninstalls in `desktop-release.yml` leave a game file and a file set aside untouched.

## Known limits

- Two Windows accounts that share one game keep their own markers, so their switches can fight over
  one file.
- A game folder changed while a file is set aside leaves that file in the old folder.
- After „Tak” at uninstall, the game cannot start until SSG's server serves the file again.
- The 2 GB file set aside stays until the next „Graj”.
- A CLI patch while the switch is off makes `clean-game-file` wrong: the next „Graj” with the switch
  off starts only the launcher on a Polish file. The way out: turn the switch on and click „Graj” once
  (R7 drops the mark), then turn it off again or click „Napraw teksty”.
- A power cut in the seconds right after the launcher's write can leave a file of the right length
  whose data never reached the disk. R4(c) keeps it, and the old file is deleted. #1745 looks for a
  signal that would catch it.
- Steam installs are not checked (ADR-0033, 2026-12-07).
- A launcher repair or a hand delete outside the app is #383.
- The uninstaller's flag has two copies, the `.iss` constant and `EnglishRestoreQuestion.Argument`.
  `DesktopAppUninstallArgumentTests` keeps them equal; only a hand uninstall proves the start itself,
  because a silent uninstall never starts the app.

## Open questions

None. Measured on 2026-12-15 (`docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`): the
launcher wrote the whole file within a minute of its start, before it went quiet. A player who closes
it earlier leaves a short file, which R4(c) refuses, so the old file goes back and the next „Graj”
tries again.

## Assumptions

- A file renamed in the game folder counts as missing for the launcher, as a deleted one does
  (measured on 2026-12-15).
- A file `client_local_English.dat.lotropopolsku-odlozony` next to the game file does not disturb
  the launcher, as the CLI's `.backup` has not since M1.
- The limits leave room for a game update between the patch and the clean start, and the length limit
  also for the growth of many patch runs. If the new file falls below them anyway, the old file goes
  back and the next „Graj” tries again.
- A launcher stopped while it applies updates leaves its journal (`client_local_English.dat.jrnl`) next to
  the game file only when a batch was running. Either way the file's length equals the size in its header.
  When the batch had not started to change the file, R4(c) keeps it, and the launcher's next start deletes the
  journal and applies the rest (measured on 2026-12-15,
  `docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`). When it had, the file has the mark, and the
  settle finishes the batch first (measured on 2026-12-23,
  `docs/knowledge-base/dat-library-journal-2026-12-23.md`).
