# ADR-0085: The patcher writes the game file through the library's own journal

**Status:** Accepted
**Date:** 2026-12-23
**Decision-makers:** Solo maintainer (the "Owner decision" comment on #1800, 2026-12-23)
**Related:** Patcher (`Infrastructure.Windows/DatFile/DatFileHandler`, `Features/Patching/PatchingService`,
`Features/CleanStart/SettleCleanStartCommandHandler`), the desktop app; amends ADR-0043 §4 and ADR-0083 §5;
ADR-0047 (guarded text writes); specs 0012 (update resilience), 0016 (rights to the game folder), 0022 (clean
start); tickets #1800, #1810, #1820, #1784, #1711, #1745

## Context

`datexport.dll` replaces a record in two steps: it takes the old one out of the game file and puts the new one
in. We opened the file with flag 130, where both steps go to the disk at once. A program that is killed between
them loses the whole record, for good:

- The launcher does not bring it back. It says that there is nothing to update.
- The next patch skips the rows of that record as "not found", and then saves the damaged file as good.
- Another order of calls does not help. The library's put takes the old record out by itself
  (`docs/knowledge-base/game-fonts-2026-12-23.md`).

The first idea was to notice the loss and tell the player to click „Napraw teksty”. Then we found that the
library has a safe way to save, and that the game's launcher uses it. The measurements are in
`docs/knowledge-base/dat-library-journal-2026-12-23.md`. The facts that decide:

- With the open flag `0x100` added (386), writes stay in memory until `Flush`. `Flush` writes them to a journal,
  `<game file>.jrnl`, and sets a mark in the header of the game file. Then it changes the file, clears the mark
  and deletes the journal.
- Killed before the mark is set, the file is the old one, byte for byte. Killed after it, the next open with 386
  finishes the save. No record was lost at any of 56 points where the program was killed.
- LOTRO's launcher finishes a save that our patch started, and the library finishes one that the launcher started.
- A file with the mark is half changed. An open without the journal flag works, but it lists thousands of records
  too few and says nothing.
- On a disk that is really full, flag 130 broke the game file: it did not open again, also when there was space.
  With 386 the file stayed the old one, or was finished when there was space.

## Decision

### 1. Every write goes through the journal

`DatFileHandler` opens the game file for writing with 386. A patch that is killed leaves all the old texts or
all the new ones, and nobody has to notice or repair anything. The app shows no message about it.

A run saves once, at its end. The launcher saves in steps of about 10 MB, which needs less memory. We do not
copy that, because a kill would then leave some new texts and some old ones, and each step would need its own
check.

### 2. The mark decides, never the journal file

A stopped save is finished **before any read or write of the file**. `DatFileHandler.Open` does it, for reads
too. The number at `0x16C` of the header says if there is one: it is 0 in a whole file.

- A journal next to a file without the mark means nothing. The library ignores it and deletes it at the next
  open with 386. A check for the journal file would block a player whose launcher left one (#1733).
- A marked file that cannot be finished is refused. It is never read as it is, and it is never opened with 130. A file
  whose header cannot be read is refused too, because the mark could be there.
- `ReadVersion` does not finish the file. It reads two numbers that do not depend on the records.

### 3. A clean start finishes the save before it moves the file

A rename parts the file from its journal, and then nothing can finish it. So `SettleCleanStartCommandHandler`,
which runs before every rename and delete of the game file, calls `FinishStoppedWrite` first. When that fails, it
logs a warning and goes on. A file that no journal can finish has only one repair, and that is the clean start.

### 4. A failed save records nothing

`Flush` now returns a result. When it fails, the run saves no ledger, no snapshot and no hash, so the next „Graj”
writes again.

- **`Flush` calls the library twice.** The library drops the result of its second half: when the change of the
  file fails, it still returns 1. A second call then returns 0, and after a good save it returns 1.
- After a failed save the file can be old, half changed with the mark, or completely new, because closing the
  file tries the save once more. §2 handles all three.
- After a failed save the run closes the file and does not call `Flush` again. Closing repeats the save by
  itself, and nobody could use another result.
- **After a failed save the library does not close the file.** Its own close stops at the failed save and forgets
  the Windows handle. Our process would then keep the file locked until it ends, so the launcher could not open it
  and the next „Graj” would fail too. So `DatFileHandler` looks after every close if the file is still locked, and
  closes the handle that our process has to it (`AbandonedDatHandle`). The library has no call for this. It is the
  same after an open that throws, also a read-only one, for example on a damaged file or when there is no memory for
  the journal. When the library was reading the journal at that moment, the journal stays open too, and every later
  save would fail. So both files are released.

### 5. A failed write of one record puts the old bytes back

`ReplaceSubFile` reads the old bytes, writes the new ones, and puts the old ones back when the write fails. The
journal does not make this needless: closing the file saves a delete that has no put after it. There is one
exception. After a refused delete (`DeleteRefused`) the old record is still there and nothing is put back, because on
a full disk a put back with 130 can break a file that was whole. The code never looks for the record in the list,
because the library keeps an old list for as long as the file is open. When the put back fails too, the run ends at
once and records nothing. #1810 uses the same method.

### 6. A folder that refuses new files is written as before

The journal is a new file in the game folder. When the folder refuses new files, the library reports each write
as good and saves nothing. So the handler tries the folder first (`IWriteAccessChecker.RefusesNewFiles`) and opens
with 130 there. This is the player who chose „Tylko plik z tekstami gry” for a protected folder (spec 0016). For
them a kill in the middle of a write can still lose one group of texts. The owner accepts this as a known limit,
with no message and no warning (2026-12-23). „Napraw teksty” repairs such a loss after the player allows „Cały
folder gry”.

A full disk is a danger there too, as it was before. The write fails, and the old bytes may not go back either. The
run then ends at the first such record, so a few groups of texts can be lost, not all the rest.

Only missing rights lead to 130. When the test of the folder fails for another reason, such as a full disk, the
handler keeps the journal: the worst case is then a failed save, while 130 on a full disk breaks the file.

### 7. Finishing a save keeps the rule of ADR-0047

The rule is that old Polish never lands on changed English. Every row of a stopped save passed the source guard
before the save. Nothing else changes the file in between: the launcher and our own code finish the save before
they do anything else.

## Consequences

### Positive

- A killed patch loses no text. This also holds for the first patch and for the font change of #1810.
- No new state file, no new message, and nothing for the player to do.
- A full save is not slower: all writes and the save together took no longer than before.

### Negative / Accepted Trade-offs

- A patch of every text in the game needs about 190 MB more memory and, for a moment, 160 MB more disk space.
  Today's translation needs far less.
- A full disk makes the patch fail until there is space. The file can keep its mark until then, and no program can
  open it for writing. What the launcher does with it then was not measured.
- „Napraw teksty” on a file that cannot be finished, for example on a full disk, parts it from its journal. When the
  launcher then cannot make a new file either, the old one comes back and nobody can finish it. Every patch fails until
  the player clicks „Napraw teksty” again with free space. The journal could move together with the file
  (alternative G), but three failures in a row are too rare for that code.
- A player who deletes the journal right after a kill has a file that nobody can finish. Every patch then fails,
  and „Napraw teksty” repairs it.
- The player with „Tylko plik z tekstami gry” keeps the old risk (§6).
- A game that an older version of the app damaged is not found, because nothing recorded the loss.
- A power cut was not tested. The library writes the journal, the mark and the changes to the disk in the right
  order, but we promise nothing.
- The command-line `patch` can copy a half-changed file to its `.backup`. #1784 removes that command.

## Alternatives Considered

### A. The library's own journal

Chosen.

### B. Notice the loss and tell the player

It needs a list of the records, saved before every run, because a first patch has no earlier list. It cannot tell
a lost record from one that a game update removed. The player has to click, let the launcher download 2 GB, and
click again. Rejected.

### C. Our own copy of the old records on the disk

Before each write the app would save the old bytes, and the next start would put them back. It needs 300 to 400
lines and a new state file, and it works only when the same Windows account starts our app again. The launcher
would not know about it. Rejected.

### D. Patch a copy and swap it in

Also makes the loss impossible. It copies 2 GB for each new translation and needs the right to the whole folder.
Rejected.

### E. Leave out our own delete

Measured in #1584 with flag 130: 74 of 110 kills lost the record without the delete, 73 with it. Rejected.

### F. Open every file with 386, and read no mark

Every open would then write to the file, also for an export or an update check. Rejected.

### G. Move the journal together with the renamed file

More code than finishing the save first, and every place that moves the file would have to remember it. Rejected.

### H. Write with 130 when a save fails

On a full disk this breaks the game file (measured). Rejected.

## Implementation Notes

- `DatExportNative`: `OpenFlagsReadWriteJournaled`; `Flush` returns the library's number.
- `DatFileHeader.HasStoppedWrite`: the mark. It has its own length, so `BytesNeeded` stays as it was.
- `IDatFileHandler`: `Flush` returns a `Result`; `PutBackSubfileData` is a put without the delete;
  `FinishStoppedWrite`.
- `DatFileHandlerExtensions.ReplaceSubFile`: §5.
- `AbandonedDatHandle`: the last point of §4.
- `PatchingService`: the order is save, then ledger, then snapshot.
- Tests: `DatFileHandlerTests` runs the real library on a small DAT that the library makes itself, so CI runs it on
  Windows with no game file. It covers a stopped save, a full disk and a folder that refuses new files. The kill of
  a real patch on the game's own file is in `Tests.E2E` (`StoppedPatchE2ETests`), which CI skips. #1784 removes the
  command-line `patch` that it starts, so it has to give it another program to kill.

## References

- `docs/knowledge-base/dat-library-journal-2026-12-23.md`: the measurements
- `docs/knowledge-base/game-fonts-2026-12-23.md`: the loss, and why another order of calls does not help
- `docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`: the launcher's own journal
- ADR-0043, ADR-0047, ADR-0083; specs 0012, 0016, 0022
- #1800 (this decision), #1584 (found the loss), #1733 (why a journal file alone decides nothing)
