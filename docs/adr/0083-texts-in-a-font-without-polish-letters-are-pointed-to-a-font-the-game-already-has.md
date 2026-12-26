# ADR-0083: Texts in a font without Polish letters are pointed to a font the game already has

**Status:** Accepted, built in #1810. Amended 2026-12-23: §5 uses the safe write of ADR-0085 (#1800). Amended
2026-12-25 (#1810), after the look in the game (§7): the default font becomes Verdana14 instead of Arial12 (§2),
alternative C is refuted, and §3 and §5 say in detail what the step does
**Date:** 2026-12-23
**Decision-makers:** Solo maintainer (the owner decisions in the body of #1584, 2026-11-27, the "Owner decision"
comment there, 2026-12-23, and the one on #1810, 2026-12-25)
**Related:** Patcher (`Features/Patching/PatchIfNeededService`, `Features/Patching/PatchingService`,
`Infrastructure.Windows/DatFile/DatFileHandler`), the desktop app; ADR-0047 (guarded text writes); ADR-0069
(the game launcher); specs 0011 (legal risk), 0012 (update resilience), 0016 (rights to the game folder),
0022 (clean start); wiki `Wersje-systemu`, condition 5 of 1.0; tickets #1584, #1346, #1784, #1800

## Context

A few texts of the game show "?" instead of the Polish letters. A new player meets them on the character
creation screen, before the game starts. The wiki makes Polish letters on every game screen a condition of
1.0, and it sets the order: first another font that the game already has, and drawn letters only where that
does not help.

The research is in `docs/knowledge-base/game-fonts-2026-12-23.md`. The facts that decide:

- Three of the game's 48 fonts have no Polish letters except "ó" and "Ó": `420000FD` (VerdanaBold16),
  `42000028` (LucidaConsole12) and `42000027` (FixedSys15). The other 45 have all of them.
- A text gets its font in two ways. A layout record (type `0x22`) names it by number, or, when nothing names
  one, the game takes the default font from record `58000000`. Both kinds of record are in
  `client_local_English.dat`, the one file the patcher changes. Today three layout values and the default
  font name a font without Polish letters.
- The patcher's library writes both kinds of record like text, the change can be undone, and one measured
  game update left it alone. SSG replaces a record only when it changed that record itself.
- Reading and searching all 303 layouts takes about 0.05 s, and listing the file up to 0.25 s.
- The launch flow writes nothing when the translation file did not change and no text was reverted
  (`PatchIfNeededService`, the `else` branch). A font change tied to the text patch would wait until some text
  has to be written again. So would a number that a game update brings back.
- A write that stops between its delete and its put loses the whole record. The launcher does not bring it
  back. `22000002` holds the shared styles of the whole interface.

## Decision

### 1. The font number is changed in the player's own file

The patcher changes the number that names the font. We ship no font, no layout and no picture of the game
makers, only our own rule with a few numbers in our code. The way with drawn letters (way 2 of #1584) is not
needed for any text we know of, so no legal check is due.

### 2. The rule covers every place in the English file that names a font

| Font without Polish letters | Replaced with | Why this one |
|---|---|---|
| VerdanaBold16 `420000FD` | Verdana16 `42000018` | owner decision of 2026-12-23: same height and baseline, not bold |
| LucidaConsole12 `42000028` | Verdana14 `42000001` | owner decision of 2026-12-25, after he saw both in the game. Arial12 `42000029` has the same height and baseline, but its letters are much narrower, and he found it too small. The letters of Verdana14 are as wide as the old ones. The font is 2 pixels taller, and its baseline is at 12 instead of 9 |
| FixedSys15 `42000027` | Verdana14 `42000001` | same baseline, 1 pixel lower. No layout uses it today |

- **In every record of type `0x22`:** a number from the first column that stands right after the property id
  `0x6E9` (`E9 06 00 00`) or `0x47A` (`7A 04 00 00`) is replaced. The property id is part of the search,
  because a bare number also turns up by chance.
- **In `58000000`:** a number from the first column is replaced when the record holds exactly one. With none
  or more than one, the record is left alone. All three numbers count here, also one whose new font is missing.
- **A number is replaced only when the file also lists the replacement font.** So the step never writes the
  number of a font that is gone.
- **The search uses no byte position and no list of layouts.** SSG moves the values inside a record in normal
  updates, and a new layout is then covered too.
- Each record keeps its size, version and iteration.

The numbers are fixed in the code. They never come from the translation file or from the network, so the
`||` format does not change.

### 3. The record itself says if there is work to do

The font step runs in every „Graj” whose text part goes on to the launcher: after a patch that worked, after a
repair of texts (also one that failed), and when no text had to be written. When the patch fails, „Graj” stops
there, as today. A „Graj” that only starts the launcher, for a clean start or with the translation off, does
not run the step.

The step opens the file read-only, searches, and opens it for writing only when it found a number to replace. A
number that §2 leaves alone opens nothing. An open for writing changes the file even when nothing is written after
it, so without this order every „Graj” would write.

The step closes the read handle before it opens the file for writing. The library refuses a second open of a file
that is still open, and the file then stays locked for the launcher until our process ends.

Before a write the step runs the whole search again through the write handle, from the list of records on, and
changes those bytes. So it never puts back something older than what the file holds. The list is read again
because the library copies a record into our buffer with no check of the buffer's length: a size from the first
open could be too small for a record that the launcher replaced in between.

It trusts a read only when the library reports as many bytes as
the list of subfiles says. That was true for all 318,567 subfiles, and a read of a missing record reports a
negative number. `DatFileHandler.GetSubfileData` fails when the numbers differ (#1800).

So:

- players who are already patched get the fix at their next „Graj”;
- when an update brings an old number back, the next „Graj” replaces it again;
- a run with nothing to do writes nothing;
- no ledger, no snapshot and no new state file is needed. `SubFileIterationSnapshot` stays a list of text
  subfiles.

### 4. The source guard of ADR-0047 does not apply

That guard stops old Polish from hiding changed English. A font number carries no text, so there is nothing
to hide. The guard here is the search: the step replaces only the three numbers of §2. When SSG picks another
font for a text, the step finds nothing and SSG's choice stays.

### 5. A failed font write never stops the game, and the app says when an important record is gone

- A font step that fails is logged, and the run goes on to the launcher. The next „Graj” tries again. This
  includes a player who chose „Nie teraz” when the app asked for the right to change the game folder and whose
  texts are up to date. A new translation that cannot be written still stops „Graj” before the launcher, as
  today (spec 0016), and then the font step does not run at all.
- **Why a failed save of the fonts goes on, and a failed save of new texts stops.** The texts are already written,
  saved and recorded when the font step starts, so a stop would only keep the player out of the game because of a
  few letters. A failed repair of texts goes on for the same reason (spec 0012). The next open of the file, ours or
  the launcher's, finishes a save that stopped half way (ADR-0085).
- **What this leaves open.** The launcher finished a half-done save of ours in the one test we made. What it does
  with such a file on a full disk was not measured. And when somebody deletes the journal of a half-done save, no
  program can finish it: every „Graj” then says only that the launcher started, and only „Napraw teksty” helps. A
  text patch has the same limits.
- An exception from the library is caught and logged too. Without that, it would stop „Graj” after the texts were
  written.
- A record that cannot be read is left alone, and the others are still changed. One bad record would otherwise keep
  every "?" for good.
- When the write of one record fails, its old bytes are put back once, with
  `DatFileHandlerExtensions.ReplaceSubFile` (ADR-0085 §5). Only after a refused delete is the record left alone,
  because it is still there. The step does not look for it in the list of records: the library shows the old list
  for as long as the file is open. After a write that failed with no harm the step goes on with the next record, as
  the text patch does. When the put back fails too, the step stops there, and the same run tells the player.
- **When the message is not shown.** While a repair already waits („Napraw teksty” was clicked, and the clean start
  could not happen yet), the settings hide that button, so the status says only how to finish the repair. And when
  the launcher does not start, the status says only that. The next „Graj” finds the missing record again.
- The changes are saved once, after the last record, also when some of them failed.
- The step changes three records today: `22000002`, `22000045` and `58000000`. All three are in every file we
  have, from 49.8 to today. `22000045` stays in this list although its two numbers belong to a window that the game
  does not show (§7): the same record holds the deed log that the game does show. When the file lists its records and one of these is missing, the step treats the
  file as damaged, not as "nothing to do": it writes nothing, and the app tells the player to use „Napraw
  teksty”. The game still starts. An empty list, or a file that does not
  open, is a failed step and not damage. If SSG ever removes one of the three, the message is wrong until the
  next version of the app. We accept that.
- That button gives the game a whole new English file (spec 0022), so it repairs this damage too.
- A program that is killed loses no record, because the file is written through the library's journal (ADR-0085).
  The one exception is a folder that refuses new files, where the old way of writing stays. The dangerous moment
  there is about 1 ms, once per change. A power cut and a system crash were not tested.

### 6. Undoing needs nothing new

Turning „Spolszczenie” off, „Napraw teksty” and the answer „Tak” in the uninstaller all replace the whole
English file (spec 0022), and the fonts go with it. After the answer „Nie” the game stays Polish, with the
changed fonts. A game in another language uses another file, which we never touch.

### 7. The look in the game comes first

**Result, 2026-12-25 (#1810).** The owner looked at four prepared copies of the game.

- Starts 1 and 2: the letters are right on character creation and in the search field at a neighbourhood gate, which
  uses the default font. With the game's own fonts both places show "?". So §2 was built.
- The deed log showed no "?" in start 1. The owner saw a requirement, the labels, the tabs and the filter menu, not
  the text of a reward. `22000045` holds two versions of that window, and the bad numbers are in the version that
  the game does not show. The rule of §2 is general and still changes them.
- Start 3: the letters stayed "?". So C is out.
- A fourth copy had Verdana14 as the default font, because Arial12 was too small. The owner chose it.

The plan of the look was this. The first task of the fix ticket is a look at a prepared copy of the game, before any code. In every place that
is judged, the copy holds a test text with all 18 Polish letters: the texts of character creation, the deed log
rows and the default-font rows. A word without Polish letters looks right in every font, so it would prove
nothing. There are three starts:

1. Only the shared style is changed. It shows whether the game accepts the change and draws the letters, and
   whether the deed log and the default-font places really show "?" today.
2. All the numbers are changed. The owner sees the deed log and the new default font too.
3. The numbers are SSG's own again, and the file holds a copy of the good font under each of the three bad
   numbers (alternative C). A font record starts with its own number, so the first four bytes of each copy are
   changed to the number it is stored under. Otherwise a wrong copy could rule C out.

What follows from it:

| What the look shows | What happens |
|---|---|
| The letters are right in starts 1 and 2 | §2 can be built |
| The letters are wrong there, or the game does not start | this ADR is amended before any code. Start 3 has already shown if C is the way |
| No "?" in start 1 in the deed log or in the default-font places | our reading of the files is wrong for that place. The reason is found, or its rule leaves §2, before any code |
| The letters are right in start 3 | the session measures if a game update leaves the added records alone. If it does, this ADR is amended to C before any code: C never writes the shared styles, and it needs almost nothing of §5 |

## Consequences

### Positive

- One rule removes every "?" we know of, also in places nobody has reported yet, and in new layouts.
- It uses the file, the rights and the way back that the app already has.
- Nothing of the game makers' work is shipped.

### Negative / Accepted Trade-offs

- The repaired texts are no longer bold. The game has no bold Verdana with Polish letters.
- Texts with the default font are 2 pixels taller. The lowest box of such a text that a player meets is 16 pixels
  high. Two elements have no real size in their layout: the amount of a second currency at a vendor, and
  `ColorNameText` in `22000002`. Nobody has looked at them.
- Every „Graj” reads the layouts, about 0.3 s together with opening and listing the file on the test PC. A
  slow disk needs longer.
- The patcher writes records that are not text for the first time.
- A plugin that picks one of the three fonts itself still shows "?".
- The game's list of named font slots (`2800000B` in `client_general.dat`) keeps two slots with such a font. The
  game uses one for debug drawings. For the other one no use was found.
- The check for a lost record knows three fixed numbers. Another layout that a later update gives a bad number,
  and that is lost inside its one write, goes unnoticed. Since ADR-0085 that can happen only in a folder that
  refuses new files. And if SSG removes one of the three, the message is wrong. No layout was removed from
  Update 50 to today.
- The list of three fonts is fixed. If SSG adds a new font without Polish letters, somebody has to notice the
  "?" and add it.
- The staff tools inside the game lose their equal-width letters. Players never see them.

## Alternatives Considered

### A. The rule of §2

Chosen.

### B. Change only the known style and the two values of the deed log

Fixes what has been seen. It leaves the texts with the default font broken, and it needs a new look after
each update that moves or adds a layout. Rejected. The rule costs the same code.

### C. Put a copy of a good font into the English file under the three bad numbers

One write per font would then cover every place, plugins included, and no layout would change. A cut write
would leave only today's "?", and the next „Graj” would heal it, because the good font is in the same file. It
works only if the game looks for a font in the English file before `client_general.dat`, where the bad fonts
are. Nobody had shown that when this was written. **The look of 2026-12-25 refuted it: the letters stayed "?" (§7).** No font and no layout is in both files today, only four service records
(`FFFFxxxx`) are. It also puts a record where the launcher does not expect one, and nobody has measured what an
update does to it. Rejected.

### D. Overwrite the three fonts in `client_general.dat`

Covers every place too. It needs a second game file of 800 MB, the right to the whole folder, and a new way
back, because a clean start replaces only the English file. Rejected.

### E. Add the missing letters to the fonts

Keeps the bold look. Letters taken from the game's other fonts would still need new glyph pictures in a third
game file. Drawn letters would ship a changed copy of the game makers' font and need the legal check first.
Rejected. No text needs it.

### F. Keep the translators' rule to write without Polish letters

Leaves broken Polish in the first screen of the game and a condition of 1.0 open. Rejected as an end state.
It stays only until the fix (wiki `Zasady-tłumaczenia`).

## Implementation Notes

- The step belongs to the shared run flow, in `PatchIfNeededService`, after the text patch or repair, and
  behind a port like the other DAT work. The command-line `launch` gets it through the same code. `patch` does
  not, because it calls the patching service directly. #1784 removes both, so neither gets anything of its own.
- The write goes through `ReplaceSubFile`, which has the put back (built in #1800).
- A read that does not return the expected size is a failure (§3). `DatFileHandler.GetSubfileData` has this since
  #1800. The library returns the number of bytes, and -2 for a missing record.
- The rule is `GameFontRule` in the patcher's Domain, and the step is `GameFontService`, behind `IGameFontService`.
  The step answers with one yes or no: is the file damaged? The app needs nothing else from it, and the log has the
  rest.
- Wiki texts to change when the desktop release with the fix is out, not earlier: `Zasady-tłumaczenia`
  ("Ekrany bez polskich liter") and `Wersje-systemu` (condition 5). Until then players still see "?".
- Tests of the search, over made-up records: both property ids, a bare number, no hit and two hits in
  `58000000`, a missing replacement font, an empty list, a read that brings another number of bytes than the
  list says (for a layout and for `58000000`), and a record that changed between the two reads.
- Tests of §5: one of the three records is missing (no write, the message, and the launcher starts), a failed
  write (the old bytes are back), a refused delete (nothing is put back), a put back that fails too (the message), and a failed step with texts that are
  up to date (the launcher starts).
- A Windows test on a copy of the real file. It skips when the game file is not in the folder of the E2E suite.

## References

- `docs/knowledge-base/game-fonts-2026-12-23.md`: the measurements
- `docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`: how a clean start makes a new file
- ADR-0047, ADR-0069; specs 0011, 0012, 0016, 0022
- #1584 (this research), #1810 (the fix and the look), #1346 (epic of 1.0), #1784 (the command-line tool keeps only `export`), #1800 (texts
  lost in a stopped patch) with ADR-0085, #1711 (case F4.7, a write that fails)
