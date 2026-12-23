# Which game fonts have Polish letters, and how a font can be changed (2026-12-23)

**Question (#1584):** on the character creation screen the Polish letters show as "?". Where does the
game keep its fonts, which of them have Polish letters, how does a screen pick its font, and can the
patcher change that safely? What does a game update do to such a change?

**Answer:**

- The game has 48 fonts. **45 have every Polish letter. Three have only "ó" and "Ó"**, and a letter the
  font does not have is drawn as "?".
- A screen names its font by a number, and that number is in `client_local_English.dat`, the file the
  patcher already changes. **Three such numbers name a font without Polish letters.** Five kinds of text
  on the character creation screen and some texts of the deed log use them.
- A text that names no font gets the game's **default font, which has no Polish letters either**. It
  covers a few texts in crafting, the auction house, housing and the legendary item panel.
- **The patcher's library can change these numbers, and the change can be undone.** An update of the game
  left the change alone.
- **One danger:** a write that stops in the middle can lose the whole record. The game's launcher does not
  bring it back.

The decision that follows from this is ADR-0083.

How sure each finding is:

| Mark | Meaning |
|---|---|
| **seen** | seen in the game by translators in November 2026 |
| **read** | read from the game files or the game program, not seen in the game |
| **measured** | tested on a copy of the game file |

## Setup

- Windows 11, the sandbox copy of the game ([update-50/BASELINE.md](update-50/BASELINE.md), "The sandbox
  install"), game version 50.3. The live install was not touched.
- Reads used the read-only open flag. Every write went to a copy, through the patcher's own
  `DatFileHandler`. The test program was a one-off and is not in the repo.
- This page holds no game text, no picture of a letter and no part of the game program (spec 0011).

## The fonts (read)

A font is a subfile of type `0x42`. Its glyphs, the drawn letters, are in pictures of type `0x41` in
`client_surface.dat`.

| Part of a font subfile | Content |
|---|---|
| Header, 16 bytes | four uint32: the font's id, height, width, number of glyphs |
| Glyph, 11 bytes each | width and height (2 bytes), three signed offsets (3 bytes), the letter as UTF-16 (2 bytes), its x and y in the picture (2 + 2 bytes) |
| End, 20 bytes | five uint32: two not decoded, then the baseline, the id of the letter picture, the id of the outline picture |

The library returns a picture as its unpacked size (uint32) and zlib data. Unpacked, it is a 24-byte header
(id, one value not decoded, width, height, pixel format, data size) and then one byte per pixel.

"File" below is `client_local_English.dat` (English) or `client_general.dat` (general).

| Id | Name in the game | File | Height | Baseline | Glyphs | All 18 Polish letters |
|---|---|---|---|---|---|---|
| `42000000` | TrajanPro20 | English | 20 | 16 | 497 | yes |
| `42000001` | Verdana14 | English | 14 | 12 | 680 | yes |
| `42000002` | TrajanPro13 | English | 13 | 10 | 497 | yes |
| `42000007` | TrajanPro15 | English | 15 | 12 | 497 | yes |
| `42000008` | Verdana12 | English | 12 | 10 | 680 | yes |
| `42000009` | TrajanPro18 | English | 18 | 14 | 497 | yes |
| `4200000A` | TrajanPro21 | English | 21 | 17 | 497 | yes |
| `4200000B` | TrajanPro16 | English | 16 | 13 | 497 | yes |
| `4200000C` | TrajanPro14 | English | 14 | 11 | 497 | yes |
| `4200000D` | TrajanPro23 | English | 23 | 18 | 497 | yes |
| `4200000E` | BookAntiqua20 | English | 20 | 16 | 671 | yes |
| `4200000F` | BookAntiquaBold22 | English | 22 | 17 | 671 | yes |
| `42000010` | BookAntiquaBold24 | English | 24 | 19 | 671 | yes |
| `42000011` | TrajanProBold30 | English | 30 | 23 | 497 | yes |
| `42000012` | TrajanProBold25 | English | 25 | 19 | 497 | yes |
| `42000013` | TrajanProBold22 | English | 22 | 17 | 497 | yes |
| `42000014` | TrajanProBold36 | English | 36 | 28 | 497 | yes |
| `42000015` | TrajanPro24 | English | 24 | 19 | 497 | yes |
| `42000016` | Verdana20 | English | 20 | 17 | 680 | yes |
| `42000017` | Verdana10 | English | 10 | 8 | 680 | yes |
| `42000018` | Verdana16 | English | 16 | 13 | 680 | yes |
| `42000019` | Verdana18 | English | 18 | 15 | 680 | yes |
| `4200001A` | Verdana22 | English | 22 | 18 | 680 | yes |
| `4200001B` | Verdana23 | English | 23 | 19 | 680 | yes |
| `42000024` | TrajanProBold24 | English | 24 | 19 | 497 | yes |
| `42000025` | TrajanPro26 | English | 26 | 21 | 497 | yes |
| `42000026` | TrajanPro28 | English | 28 | 22 | 497 | yes |
| `42000027` | FixedSys15 | **general** | 15 | 12 | 224 | **only Ó ó** |
| `42000028` | LucidaConsole12 | **general** | 12 | 9 | 191 | **only Ó ó** |
| `42000029` | Arial12 | English | 12 | 9 | 1419 | yes |
| `4200002A` | TrajanProBold16 | English | 16 | 12 | 497 | yes |
| `42000035` | TrajanPro19 | English | 19 | 15 | 497 | yes |
| `420000F0` | BookAntiquaBold14 | English | 14 | 10 | 671 | yes |
| `420000F1` | BookAntiqua22 | English | 22 | 17 | 671 | yes |
| `420000F2` | BookAntiquaBold18 | English | 18 | 14 | 671 | yes |
| `420000F3` | BookAntiquaBold12 | English | 12 | 9 | 671 | yes |
| `420000F4` | BookAntiqua24 | English | 24 | 19 | 671 | yes |
| `420000F5` | BookAntiquaBold19 | English | 19 | 15 | 671 | yes |
| `420000F6` | BookAntiqua12 | English | 12 | 9 | 671 | yes |
| `420000F7` | TrajanPro25 | English | 25 | 20 | 497 | yes |
| `420000F8` | BookAntiqua16 | English | 16 | 13 | 671 | yes |
| `420000F9` | BookAntiqua14 | English | 14 | 11 | 671 | yes |
| `420000FA` | BookAntiqua18 | English | 18 | 14 | 671 | yes |
| `420000FD` | VerdanaBold16 | **general** | 16 | 13 | 191 | **only Ó ó** |
| `42000168` | BookAntiqua28 | English | 28 | 22 | 671 | yes |
| `42000169` | BookAntiqua26 | English | 26 | 20 | 671 | yes |
| `4200016A` | BookAntiqua32 | English | 32 | 25 | 671 | yes |
| `4200016B` | BookAntiqua36 | English | 36 | 28 | 671 | yes |

All 18 letters were also drawn from the pictures of the 45 fonts and looked at: none is empty and none is a "?".
No subfile of any type is compressed in this file.

## How a text gets its font (read)

The screens are described by 303 layout subfiles of type `0x22`, all in `client_local_English.dat`.
A font number is always stored right after the number of its property:

| Source of the font | Bytes | Names a font without Polish letters today |
|---|---|---|
| The font of a text element, property `0x6E9` | `E9 06 00 00` + font id | 3 of 1,238 |
| The font of a marked part of a text, property `0x47A`, only in `220008EA` | `7A 04 00 00` + font id | 0 of 2 |
| The default font, in the locale subfile `58000000` | the font id alone, at byte 89 today | yes: `42000028` |

- An element with no font of its own takes the font of the style it is based on. The shared styles are in
  layout `22000002`.
- An element with no font anywhere gets the default font.
- **Do not trust byte positions.** The two numbers in `22000045` moved by about 1,000 bytes in Update 50.
- A search for a bare font id, without the property before it, gives false hits in other files: about 170
  in `client_gamelogic.dat`.
- `client_general.dat` also holds a list of named font slots (`2800000B`). Two of them name fonts without
  Polish letters. The program uses one for debug drawings. For the other one no use was found.

The three bad numbers:

| Layout | What it is | Uses |
|---|---|---|
| `22000002` | the shared style `verdana16_bold` | 9 text elements: 5 on character creation, 4 labels of the deed log |
| `22000045` | the deed log, two numbers | the requirements and the rewards of a deed |

## Which texts show "?"

**Character creation.** The race description, the class description and the trait names are **seen**. The
origin description and the naming hints are **read**: they use the same style.

| Text | Rows |
|---|---|
| Race description | GossipId 133532190 in 620775236, 620775269, 620775298, 620775325, 620953824, 620994010, 621021244, 621078964 |
| Class description | GossipId 209557171 in 620768662, 620768705, 620768726, 620768749, 620768766, 620768787, 620768801, 620802471, 620803743, 620948417, 621035448, 621072108 |
| Origin description (29 rows) and naming hints (52 rows) | FileId 620757446, 81 of its 110 rows. The other 29 are the origin names, which show well |
| Race trait name | GossipId 228870261 in 620775263–620775267, 620775294–620775297, 620775321–620775324, 620775349–620775352, 620954711–620954714, 621004534–621004537, 621022685–621022688, 621080320, 621080325, 621080327, 621080329 |

GossipId 228870261 is the general key of a name, with about 237,000 rows, so it says nothing without the
FileId. The trait list comes from the race records. A picture from the game confirms it for one race. Two
weapon traits (620768664, 620768669) may be on the screen too.

**The deed log (read).** The requirements and the rewards of each deed, and four labels: 620757003 with
GossipId 45113564, 180697260, 42451756 and 66506812.

**The default font (read).** At least 84 text elements in 26 layouts, and 7 buttons of the in-game browser.
Most of the 84 are tools of the game's staff. A player can meet these:

| Place | Rows with a fixed text |
|---|---|
| Crafting panel and its store button | 620757465/172799572, 620842785/108950347 |
| Profession trainer | 620757465/22596789 |
| Auction house | the length of an auction, filled in by the game |
| Housing: price, neighbourhood gate, house search | 620757435/217720162 |
| Old legendary item panel | 620757423/152144290, 620757423/109399634, 620757423/159243388, 620803327/23484756 |
| In-game browser buttons | 620996208 with GossipId 1719205, 27717525, 261102111, 1722379, 26269988, 71601480 |
| Filter menu of the deed log, PvP rank, vendor amount | filled in by the game |

**Not affected.** The headings, buttons, sliders and the names of races, classes and origins on the
character creation screen (seen for most of them), and every label of the character selection screen
(read). The start screen was named in #1584 by mistake: its problem in November was a text too long for
its button.

## Can the patcher write these records? (measured)

On a copy of the clean 50.3 file, the test changed the three bad numbers, the default font and one byte of
a font subfile (`42000018`), all with the old version and iteration.

| Check | Result |
|---|---|
| Subfiles that differ afterwards, out of 318,567 | exactly the 4 that were written, and only in their bytes. Size, version and iteration are the same |
| The same change again | nothing to write |
| The old bytes written back | no subfile differs from the clean file |
| Text subfiles that still parse and build back to the same bytes | all 287,199, before and after |
| Size of the file | the same all the time |
| Time, on one PC with a file copied just before | listing the file 0.1–0.25 s, reading and searching all layouts 0.03–0.05 s, the writes about 1 ms |

Compare subfiles, never the hash of the whole file: after the undo, 568 bytes of the file's directory and
free space differ.

So types `0x22`, `0x58` and `0x42` can be written like text. The three fonts without Polish letters are in
`client_general.dat`, and nothing was written to that file.

## A write that stops in the middle (measured)

`DatFileHandler.PutSubfileData` first deletes the old record (`PurgeSubfileData`) and then writes the new
one. The test stopped it at different moments.

| Stopped | What is left |
|---|---|
| After the delete, before the write; the program closes the file or is killed | **the record is gone from the file.** Everything else is whole, the file opens, and its size matches its header |
| After the write, before the flush; the program is killed | the new record is complete |

- **The delete works at once**, also when the program is killed right after it, and it removes the record from
  the list of subfiles. The comment on `PurgeSubfileData` in `DatExportNative.cs` says that the entry stays,
  and that is wrong.
- **The launcher does not bring the record back.** Started on a file without `22000002`, it said that no
  update was needed, and the record was still missing.
- The only sign is the missing id in the list of subfiles. A program sees it only when it knows which id
  to expect.
- **A lost record can be written back, but not with today's code.** The library's own write, with no delete
  before it, brought back `22000002`, `58000000` and a text subfile with no difference from the clean file.
  `DatFileHandler.PutSubfileData` cannot do it: it deletes first, the delete of a missing record fails, and
  it stops there. The old bytes are needed too, and nothing keeps them once the program is gone.
- **Leaving out the delete does not make a write safe.** The library's write takes the record out and puts it
  in again by itself. A program that did nothing but write `22000002` was killed at random moments, 110 times
  for each way: the record was gone 73 times with the delete and 74 times without it. The content was never a
  mix of old and new, and no other record was hurt.
- In real use the dangerous moment is short: about 1 ms for all the font changes together. A full text patch
  writes thousands of records, so there it adds up to a few seconds (an estimate).
- **A lost text goes unnoticed today.** Text goes through the same code. The next patch only logs "not found in
  DAT archive" for each of its rows, and later starts see nothing wrong (#1800).
- A power cut and a full disk were not tested.

## What a game update does to the change (measured, one update)

A copy of the clean Update 50 file got the same changes, plus one changed font number in `22000033`. SSG
changed that layout after Update 50, so it is the control. The sandbox launcher then updated the file to
the current version: 47 iterations.

| Subfile | After the update |
|---|---|
| `22000002`, `22000045`, `58000000` and the font `42000018` | **our bytes are still there**, with the same iteration |
| `22000033` (the control) | SSG's new version, with a new iteration |
| The other layouts and fonts | 5 more replaced by SSG, as expected from the version list. Nothing else changed |

A second launcher start changed no subfile at all.

So layouts behave like text subfiles: the launcher replaces a subfile only when SSG changed it, and then
our change in it is gone. Saved files show that `22000002` and `58000000` did not change from 49.8 to 50.3,
and `22000045` changed once, in Update 50. No font subfile changed between Update 50 and now, so what an
update does to a changed font was measured only for "SSG did not touch it".

## Which font can replace which (read)

| Without Polish letters | Best match | Why |
|---|---|---|
| VerdanaBold16 `420000FD` | Verdana16 `42000018`, not bold | same height and baseline, narrower. The game has no bold Verdana with Polish letters. BookAntiquaBold18 `420000F2` and TrajanProBold16 `4200002A` are bold, but look different |
| LucidaConsole12 `42000028` | Arial12 `42000029` | same height and baseline. The game uses it as its default for Korean and Japanese |
| FixedSys15 `42000027` | Verdana14 `42000001` | same baseline, 1 pixel lower. The only exact match, TrajanPro15, has small capitals instead of small letters. No layout uses FixedSys15 today |

## Not proven

- That the game accepts the changed numbers and draws the letters. Nobody has seen it yet. It is the first
  task of the fix ticket.
- That the deed log and the default-font places show "?" today.
- That the change survives more than one update.
