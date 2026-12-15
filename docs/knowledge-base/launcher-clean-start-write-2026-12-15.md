# How the launcher writes a missing text file, and what a cut write leaves (2026-12-15)

**Question (#1733):** the desktop app's clean start renames `client_local_English.dat` aside, and the
launcher makes a new one. Does the launcher write that file under its real name, or under another name
that it renames at the end? What does a write cut short leave behind, and does the launcher repair it?

**Answer:** the launcher writes the file **in place, under its real name**. A launcher stopped in the
first seconds of that write leaves a short file, and at its next start the launcher says "No data patching
necessary" and **does not repair it**. The DAT header records the size the file should have, so a short
file is easy to spot: its length is under the size in its header.

## Setup

- Windows 11 (build 26300), the sandbox copy of the game in the player's profile
  ([lotro-sandbox note](update-50/BASELINE.md), "The sandbox install"), game version 50.3, launcher
  `PatchClient 3.0.3.3`.
- Each run renamed the game's text file aside, started `LotroLauncher.exe` from the game folder, and
  watched the game folder, `%TEMP%` and the launcher's log folder with a file system watcher, plus a check
  of the file's length every 50 ms. A run that had to stop the launcher killed its process.

## Results

**The write, with nothing stopped (run 1):**

| Time from start | What the launcher did |
|---|---|
| 2 s – 29 s | Downloaded 1,822 parts of 1 MB into `downloading\client_local_English.dat.partNNNNNN` |
| 29 s – 33 s | Wrote `client_local_English.dat` from 0 up to 1,910,505,472 bytes, in place, and deleted the parts as it went |
| 38 s – 50 s | Downloaded 777 forward iterations into `forward\` and applied them with a journal (`client_local_English.dat.jrnl`); the file grew in 10 MB steps to 1,989,173,552 bytes |

No file was renamed into `client_local_English.dat`. The launcher then went quiet.

**A write cut short:**

| Stopped at | What stayed under the real name | The DAT header's file size | The launcher's next start |
|---|---|---|---|
| 52 %, while writing the downloaded parts | 1,043,334,114 bytes, the first bytes of the whole file | 1,910,505,472 | "No file patching necessary", "No data patching necessary": **the short file stays** |
| 98 %, while applying forward iterations | 1,956,667,696 bytes | 1,956,667,696 | Applied the rest: 1,989,173,552 bytes, as with nothing stopped |

**The DAT header:** offset 0x140 holds the magic `0x5442`, 0x144 the block size (0x100), and **0x148 the
file size** (uint32, little-endian), as [RUSSIAN_PROJECT_RESEARCH.md](../RUSSIAN_PROJECT_RESEARCH.md) §4.1
says. In every whole file of these runs the size in the header equals the length on disk (1,989,165,432 for
the old file, 1,989,173,552 for the new one, 1,956,667,696 for the file stopped at 98 %). While the launcher
writes the downloaded parts, the header already holds the size of the whole download, so a file cut in that
stage is shorter than its header says.

More findings from the same runs:

- **A renamed text file counts as missing** for the launcher, as a deleted one does: it made a new file
  next to the one set aside and never touched the renamed one.
- **A whole file has zero bytes near its end** (free blocks): the last 64 KB before the old file's length
  were zero in the new file. A check for zeros at the end would refuse good files.
- **The root of the file's directory sits at about 79 % of the file** (offset 0x160 holds 1,566,592,228).
  So a file cut below that cannot even be listed. In review, files cut at 90 % and 99 % still listed
  enough text subfiles to pass a check of the subfile count, while files cut at 75 % and below failed it.
- `datexport.dll` fails cleanly on a damaged file, or lists fewer subfiles; it never crashed the app in
  these tests (#1733 review, round 5).

## A launcher stopped while it applies updates (later the same day)

Measured in the Windows check of PR #1746, through the app's own „Graj” with the translation off, on the
same copy of the game and launcher. The launcher's process was killed in its forward-iteration stage.

- The launcher applies the iterations in batches. Its journal `client_local_English.dat.jrnl` exists only
  while a batch runs, and goes away between batches.
- **Killed between two batches:** no journal stayed. The game file was 1,925,210,416 bytes, the same as
  the size in its header, and 431 downloaded iterations waited in `forward\`. The app's next „Graj” kept the
  file. The launcher's next start said "Data patching complete. 478 iterations applied" and grew the file
  to 1,989,173,552 bytes.
- **Killed while a batch ran:** a journal of 10,605,484 bytes stayed next to a game file of 1,925,210,416
  bytes, the same as its header. The app's next „Graj” kept the file and did not read the journal. The
  launcher deleted the journal 2.6 s after its start, applied 478 iterations and ended at 1,989,173,552
  bytes. Its log does not mention the journal.
- In both cases the export of the finished file is the same, row for row, as the export of a file the
  launcher downloaded from zero.

So a stopped update leaves a file that its header calls whole, with or without a journal, and the
launcher's next start finishes it.

One game version, one PC, one connection. The app builds on these results: spec 0022, rule R4(c).
