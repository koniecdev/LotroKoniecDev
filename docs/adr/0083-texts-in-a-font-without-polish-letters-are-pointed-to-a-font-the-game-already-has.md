# ADR-0083: Texts in a font without Polish letters are pointed to a font the game already has

**Status:** Accepted. Nobody has seen the result in the game yet. That look is the first task of the fix
ticket, before any code (§7)
**Date:** 2026-12-23
**Decision-makers:** Solo maintainer (the owner decisions in the body of #1584, 2026-11-27, and the
"Owner decision" comment there, 2026-12-23)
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
  (`PatchIfNeededService`, the `else` branch). A font change tied to the text patch would never reach a player
  whose game is already patched.
- A write that stops between its delete and its put loses the whole record. The launcher does not bring it
  back. `22000002` holds the shared styles of the whole interface.

## Decision

### 1. The font number is changed in the player's own file

The patcher changes the number that names the font. We ship no font, no layout and no picture of the game
makers, only our own rule with a few numbers in our code. The way with drawn letters (way 2 of #1584) is not
needed for any text we know of, so no legal check is due.

### 2. The rule covers every place that names a font

| Font without Polish letters | Replaced with | Why this one |
|---|---|---|
| VerdanaBold16 `420000FD` | Verdana16 `42000018` | owner decision of 2026-12-23: same height and baseline, not bold |
| LucidaConsole12 `42000028` | Arial12 `42000029` | same height and baseline |
| FixedSys15 `42000027` | Verdana14 `42000001` | same baseline, 1 pixel lower. No layout uses it today |

- **In every record of type `0x22`:** a number from the first column that stands right after the property id
  `0x6E9` (`E9 06 00 00`) or `0x47A` (`7A 04 00 00`) is replaced. The property id is part of the search,
  because a bare number also turns up by chance.
- **In `58000000`:** a number from the first column is replaced when the record holds exactly one. With none
  or more than one, the record is left alone.
- **A number is replaced only when the file also lists the replacement font.** So the step never writes the
  number of a font that is gone.
- **The search uses no byte position and no list of layouts.** SSG moves the values inside a record in normal
  updates, and a new layout is then covered too.
- Each record keeps its size, version and iteration.

The numbers are fixed in the code. They never come from the translation file or from the network, so the
`||` format does not change.

### 3. The record itself says if there is work to do

The font step runs in every „Graj” that reaches the text patch and does not fail there, whether or not the
translation file changed. A „Graj” that only starts the launcher, for a clean start or with the translation
off, does not run it.

The step opens the file read-only, searches, and opens it for writing only when it found a number to replace.
Before a write it reads the record again through the write handle and changes those bytes, so it never puts
back something older than what the file holds. It writes a layout only when the first four bytes it read are
the layout's own id. That is true for all 303, and it catches a read that failed without saying so.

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

### 5. A failed font write never stops the game, and a lost record is never silent

- A font step that fails is logged, and the run goes on to the launcher. The next „Graj” tries again. This
  includes a player who chose „Nie teraz” when the app asked for the right to change the game folder.
- When the write of one record fails, its old bytes are still in memory and are written back once. That write
  must leave out the delete, because the delete of a record that is already gone fails
  (`DatFileHandler.PutSubfileData` always deletes first). A native result of 0 or less counts as a failure.
  When this fails too, the same run tells the player.
- #1800 needs the same way to put old bytes back. The ticket that lands first builds it in `DatFileHandler`,
  and the other one uses it.
- The step changes three records today: `22000002`, `22000045` and `58000000`. All three are in every file we
  have, from 49.8 to today. When the file lists its records and one of these is missing, the step treats the
  file as damaged, not as "nothing to do": it writes nothing, and the app tells the player to use „Napraw
  teksty”. An empty list, or a file that does not open, is a failed step and not damage. If SSG ever removes
  one of the three, the message is wrong until the next version of the app. We accept that.
- That button gives the game a whole new English file (spec 0022), so it repairs this damage too.
- A program that is killed inside the write of one record still loses it. The dangerous moment is about 1 ms,
  once per change, so no copy of the old records is kept on disk. A power cut and a system crash were not
  tested. Windows may write to the disk later, so there the moment can be longer. The same gap in the text
  patch is longer too, and has its own ticket (#1800).

### 6. Undoing needs nothing new

Turning „Spolszczenie” off, „Napraw teksty” and the answer „Tak” in the uninstaller all replace the whole
English file (spec 0022), and the fonts go with it. After the answer „Nie” the game stays Polish, with the
changed fonts. A game in another language uses another file, which we never touch.

### 7. The look in the game comes first

The first task of the fix ticket is a look at a prepared copy of the game, before any code, in two starts. In
the first one only the shared style is changed. It shows whether the game accepts the change and draws the
letters, and whether the deed log and the default-font places really show "?" today. In the second one all the
numbers are changed, so the owner sees the deed log and the new default font too. If the game refuses the
change, this ADR is amended, and alternative C is the next one to try.

## Consequences

### Positive

- One rule removes every "?" we know of, also in places nobody has reported yet, and in new layouts.
- It uses the file, the rights and the way back that the app already has.
- Nothing of the game makers' work is shipped.

### Negative / Accepted Trade-offs

- The repaired texts are no longer bold. The game has no bold Verdana with Polish letters.
- Every „Graj” reads the layouts, about 0.3 s together with opening and listing the file on the test PC. A
  slow disk needs longer.
- The patcher writes records that are not text for the first time. Several documents say that it never does
  (Implementation Notes).
- A plugin that picks one of the three fonts itself still shows "?".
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
are. Nobody has shown that. No font and no layout is in both files today, only four service records
(`FFFFxxxx`) are. It also puts a record where the launcher does not expect one. Not chosen. It is the next one
to try if the look of §7 fails.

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
- `DatFileHandler` and `IDatFileHandler`: a write without the delete, for a record that is missing.
- The comment on `PurgeSubfileData` in `DatExportNative.cs` says that the entry of the subfile stays. It does
  not.
- Texts to change in the PR of the fix: spec 0012 (the note "Built 2026-10-21"), spec 0022 (rule R7, the run
  with the translation on), the comment on `SubFileIterationSnapshot`, `.claude/agents/dat-format-expert.md`
  ("does not write them yet"), and the row of `CLAUDE.md` about a new DAT write path. That row says that every
  write goes through the source guard of ADR-0047. It must say every write of a text (§4).
- Wiki texts to change when the desktop release with the fix is out, not earlier: `Zasady-tłumaczenia`
  ("Ekrany bez polskich liter") and `Wersje-systemu` (condition 5). Until then players still see "?".
- Tests: the search over made-up records (both property ids, a bare number, no hit and two hits in `58000000`,
  a missing record, a missing replacement font, an empty list, a layout that does not start with its own id),
  and a Windows test on a copy of the real file.

## References

- `docs/knowledge-base/game-fonts-2026-12-23.md`: the measurements
- `docs/knowledge-base/launcher-clean-start-write-2026-12-15.md`: how a clean start makes a new file
- ADR-0047, ADR-0069; specs 0011, 0012, 0016, 0022
- #1584 (this research), #1346 (epic of 1.0), #1784 (the command-line tool keeps only `export`), #1800 (texts
  lost in a stopped patch), #1711 (case F4.7, a write that fails)
