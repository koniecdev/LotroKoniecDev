# The DAT library has a safe way to save (2026-12-23)

**Question (#1800):** a patch that is killed in the middle of a write can lose a whole group of game texts. Can
the patcher write the game file so that nothing is lost?

**Answer:** yes. `datexport.dll` can keep all changes in memory and save them through a journal, a small extra
file next to the game file. LOTRO's launcher saves the same way. We only had to ask for it when we open the file.
The decision that follows from this is ADR-0085.

## How it works

The open flag `0x100` turns the journal on. The patcher used flag 130 to write, so the new flag is 386.

One save, in order (read from the code of the library, and from a log of its file calls):

1. The journal `<game file>.jrnl` is written, flushed to the disk and closed.
2. A **mark** is written into the header of the game file, at `0x16C`, and flushed. It is a checksum of the
   journal and never 0.
3. The game file grows if it has to, and the changes are written into it and flushed.
4. The mark is set back to 0 and flushed.
5. The journal is deleted.

The delete and put calls change only the memory. The save runs in `Flush`. Closing the file saves too, when
something is not saved yet, and always writes a small second batch of its own (29 bytes of journal, the same as
the launcher's at every start, `update-50/BASELINE.md`).

## What was measured

All on copies of `client_local_English.dat` from the test copy of the game: 318,670 records, 287,302 of them
text. **This file is not clean English.** It was patched before, and 11,845 of its exported lines hold Polish
letters. A "full run" writes every text record again with 40 more bytes. Each result was compared with the file
before the run, record by record: content, version and iteration.

### A program that is killed

| Killed | Flag 130 | Flag 386 |
|---|---|---|
| After the delete of one text | the text is gone | the file is the same, byte for byte |
| At a random moment of a full run | 5 of 14 kills lost one record, always the one being written | 0 of 18 lost anything |
| During the writes, or while the journal is written | – | the file is the same, byte for byte. In the second case an unfinished journal stays next to it |
| While the changes go into the file | – | the file is half changed and has the mark. The next open with 386 finishes it: all new texts, nothing missing, no journal |

A run with three changes on a small DAT was also killed before each of its 56 file calls. After the next open with
386 no record was missing in any case.

### A file with the mark

- **It looks fine and is not.** Opened with 6 (read-only) or 130 it gives no error, but it listed only 313,912 to
  316,198 of its 318,670 records. Its length equals the length in its header.
- **The launcher finishes our save.** A half-changed file and its journal of 162 MB went into the test copy of the
  game, and the launcher was started. It wrote for 6 seconds, deleted the journal and said "No data patching
  necessary". All new texts were there and nothing was missing. One run.
- **We finish the launcher's save.** The launcher had an old file (49.8) to update and was killed 12 ms after its
  journal was complete. The mark was set. An open and close with 386 finished that batch, and the launcher then
  applied its last 478 iterations. No record was missing at the end. One run. The same file finished by the
  launcher itself was not compared.
- **Without its journal nobody can finish it.** 386 then refuses to open the file. 6 and 130 still open it, with
  thousands of records missing.

### A journal next to a file without the mark

It means nothing, also when the journal is complete. An open with 6 or 130 leaves it there and reads the whole
file. An open and close with 386 deletes it and changes no record. This is the case of
[launcher-clean-start-write-2026-12-15.md](launcher-clean-start-write-2026-12-15.md): the launcher deleted the
journal of a batch it had not started to apply.

### A broken or forged journal

Only a file with the mark makes the library read a journal. It compares the journal with the mark before it changes
the file. It makes room for each entry before it reads it, so a wrong length does no harm: six forged lengths on a
small DAT, from 16 MB with 4 KB behind it up to `0xFFFFFFFF`, ended in a refused open or in an exception that
`DatFileHandler` catches. The game file did not change. After such an exception the library leaves the file locked. Whoever can plant a journal can also change the game file itself.

### What `Flush` returns

| Case | First call | Second call |
|---|---|---|
| Nothing to save | 1 | 1 |
| A good save | 1 | 1 |
| The journal cannot be written (the folder refuses new files) | 0, and nothing is saved | – |
| The journal is written, but the game file cannot be changed | **1** | 0 |

In the last case the library drops the result of its own second half. So only two good answers in a row prove a
save.

After a failed save the file can be old, half changed with the mark, or completely new: closing it tries the save
once more.

**After a failed save the library does not close the file.** Its close function tries the save again, stops when that
fails, and forgets the Windows handle. The file then stays locked until the program ends. It is the same after a
save that stopped half way. With 130 the file is closed (read from the code of the library, and tested). An open that
throws, for example on a damaged file, leaves the file open as well.

A program can close such a forgotten handle itself. The library does not use its number again: in seven cases another
file got the freed number, and the library's next calls did not touch that file.

### A disk that is really full

A small DAT (`client_map_14.dat`, 23 MB, 65,028 records) on a virtual disk of 80 MB, filled to the last byte or
almost. Every record got more bytes, so the file had to grow.

| Free space | Flag | Result |
|---|---|---|
| Too little for the journal | 386 | `Flush` returns 0. The file is the old one and opens. A part of the journal stays until the next open with 386 |
| Enough for the journal, too little for the file to grow | 386 | `Flush` returns 1, then 0. The file has the mark. 386 cannot open it until there is space. Then the next open finishes it: all new records, nothing missing |
| 2 MB | 130 | The puts return -1 after 18,233 records. The library leaves five extra files (`t_aux_1.datx` and more). **The file does not open again, also when there is space** |
| 2 MB, in a folder that refuses new files | 130 | The puts return -1 from the same place. No extra file. The file opens, but every record that was deleted and could not be written is lost (23,319 in this test, which went on after the first failure) |

An empty file can still be made on the full disk, so a test that adds a file does not notice it.

### The folder refuses new files

With 386 every put says that it worked, `Flush` returns 0 and nothing reaches the file. With 130 the same folder
works. A half-changed file can be finished there, but its journal stays.

### Cost

| Full run, all 287,302 texts | Flag 130 | Flag 386 |
|---|---|---|
| The writes | 4 to 5 s, once 30 s on a file copied just before | 3.5 to 4 s |
| The save | 0.3 to 5.8 s | 2.4 to 8.7 s |
| Most memory used | 76 MB | 263 MB |
| Journal on the disk | – | 162 MB for a moment |

Opening the file takes the same time with both flags.

### Three more facts about the calls

- After a delete, a read of the record returns -2 and a second delete returns -1.
- The library keeps the list of records it read first, for as long as the file is open. A list read before a
  change does not show the change.
- Putting the same bytes into a record that is still there changes nothing, with or without the delete.

### A DAT for tests

The library can make an empty DAT of 1 MB itself (`CreateDatFile`), and the same journal rules hold for it. So the
tests of `DatFileHandler` need no game file (`Tests.Infrastructure/Shared/SmallDat.cs`).

## What was not tested

A power cut, and what the launcher does with a half-changed file while the disk is full. One PC, one version of the
game.
