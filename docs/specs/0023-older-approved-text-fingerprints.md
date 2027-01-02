# Spec 0023: The players' file names the older approved texts of each row

- **Status:** Implemented
- **Date:** 2026-12-19
- **Author:** Claude (ticket session), from the owner decisions on #1728
- **Ticket:** #1728 (M4-27)
- **Related:** ADR-0047 (amendment of 2026-12-19), ADR-0039, ADR-0042, ADR-0078, spec 0001, spec 0012,
  wiki `Opóźniony-import`, `Import-do-TMS`, `Import-eksportu-z-gry-(exported.txt)`

## Business context

A player who patched the game with one copy of our patcher (the command-line patcher, a copy in
another folder, a game folder that was moved) and then patches with another copy (the desktop app)
keeps some old Polish texts. The newer approved texts never arrive, and the app says that all went
well. The patcher writes a row only over the English it was made for, over its own new text, or over
a text it remembers writing; each copy remembers only its own writes (ADR-0047 §3 and §4). Every
player who moves from the command-line patcher to the app meets this (2026-12-13: 134 rows on one
player's game).

## Goal

A game patched by any copy of our patcher gets every newer approved text made for the English the
game holds, at the next patch, with no step for the player.

## In scope

- The players' file carries, after a row, the fingerprints of that row's older approved texts.
- The patcher writes a row over a fragment that holds one of those texts.
- The stored file gets the fingerprints at the first API start after the deploy.

## Out of scope

- Reading another copy's ledger, or a ledger shared by all copies (owner decision 2026-12-13).
- Texts replaced before the history of approved texts starts (2026-11-29), and a player's own
  hand-edited texts: „Napraw teksty” stays their way out.
- Waiting texts: they never reach a game file.
- A change to how a released CLI reads the file: it must patch the same rows as today.

## Business rules & edge cases

- **The line.** `#older||<file_id>||<gossip_id>||<digest>[||<digest>…]`, right after its row, only
  when the row has at least one older digest. Each digest is 16 lower-case hex characters. The line
  starts with `#`, so every released reader skips it as a comment.
- **Which texts.** The proposals of the row with outcome Approved, except the live text and a text
  equal to the row's English, both compared in the line's export form (the patcher already admits
  both).
- **The cutoff** (owner decision 2026-12-19). A row whose English never changed keeps all of them. A
  row whose English changed keeps only the texts decided at or after the registration time
  (`DetectedAt`) of the game version in its `LastSourceChangeInVersion`. A text written for an older
  English does not open a fragment that now holds a newer English, except a text approved between
  registering that version and importing it (see Assumptions). The cutoff belongs to this file only: the
  import compares with every older approved text, on purpose (#1901, ADR-0047).
- **The digest** is the patcher's export form of the Polish text: identity args `1-2-…-n`, where `n`
  is the number of positions in the row's own English `args_order`, never the file's column (#1532).
- **Order.** Digests sorted ordinally, no duplicates, so the same data always gives the same file and
  the same ETag.
- **The patcher.** A row is admitted when the fragment's digest equals one of its older digests
  (ADR-0047 §3, clause (d)), and the write is recorded in the ledger as any other write.
- **A broken line** (wrong field count, a bad id, a digest that is not 16 hex characters) is ignored
  whole. It never rejects or drops a row and never counts as a rejected line. It is reported in the
  patch summary after the row warnings, at most 100 such warnings plus one "… and N more" line.
- **A line before its row, several lines for one row, a line with no row:** the patcher attaches by
  ids after reading the whole file, merges several lines, and ignores a line with no row.
- **Every API start** schedules one rebuild of each language that already has a stored file. With
  no change since the last rebuild, the file and its ETag stay byte for byte the same. With no stored
  file, nothing is scheduled.

## Contract

- **Trigger:** `GET /api/v1/translation-files/{language}` (unchanged route and rel), CLI
  `patch`/`launch`, the desktop app's „Graj”.
- **Input:** the stored players' file; the patcher's `TranslationFileParser`.
- **Output:** `Translation.OlderDigests` on each parsed row; `TranslationParseResult.OlderDigestWarnings`;
  clause (d) in `PatchingService.ApplyTranslations`.
- **Errors:** none new. A broken line is a warning.
- **Files touched:** the stored `polish.txt` artifact (server), the patcher's ledger (unchanged rules).

## Acceptance criteria

- [ ] A game patched by another copy of our patcher (an empty ledger) with any players' file made
  after 2026-11-29 gets, at the next patch, every newer approved text made for the English the game
  holds.
- [ ] A row whose English changed is still left alone and reported as `source moved`, also when it
  carries older digests.
- [ ] A CLI released before this change patches the new file with the same rows as today.
- [ ] Every existing patcher test stays green with no changed assertion.
- [ ] The stored file carries the fingerprints after the first API start that follows the deploy;
  a restart with no data change keeps the ETag; with no stored file the start builds nothing.
- [ ] A row approved twice with different texts and no English change in between carries the older
  digest; a row approved once carries none; a text equal to the live text or the current English
  carries none; a text decided before the cutoff carries none; a removed or NeedsReview row has no
  line.
- [ ] A broken line never rejects or drops a row and shows in the patch summary.

## Open questions

None. The owner decided the direction (2026-12-13) and the rare case and the cutoff (2026-12-19);
the wiki says both.

## Assumptions

- The cutoff uses `GameVersion.DetectedAt`, the time the version was registered. No later time is
  stored without a migration, so texts approved between registering a version and importing it count
  as approved after the change (the owner was told this window stays open).
- Backfilled texts (2026-11-29) carry as their decision time the row's last update before the
  backfill.
- The desktop release with the patcher half ships before, or soon after, the server change: the app
  re-patches only when the players' file changes.
