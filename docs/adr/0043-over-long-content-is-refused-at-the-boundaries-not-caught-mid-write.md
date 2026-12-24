# ADR-0043: Over-long content is refused at both boundaries, never caught mid-write

**Status:** Accepted (amended 2026-11-22: #1437 adds the placeholder count to both boundaries; amended 2026-12-13: a character no text of the game uses; amended 2026-12-23: ADR-0085 replaces the reasons of §4 against staging; amended 2026-12-24: #1524 makes the approve refuse a wrong placeholder count; see the amendments at the end)
**Date:** 2026-08-06
**Decision-makers:** Solo maintainer
**Related:** #598 (the defect), #569 (the hostile-string coverage that found it), ADR-0023 (forward-only, N-1-compatible migrations), ADR-0042 (the sibling parser defect), CLAUDE.md "Translation file format — THE inter-context contract", `PatchingService`, `Fragment`, `UpsertTranslation`

## Context

A fragment's text pieces are written into the DAT behind a variable-length length prefix whose
two-byte form tops out at `0x7FFF` — 32767 UTF-16 code units. `VarLenEncoder.Write` guards that:

```csharp
ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxTwoByteValue);
```

Throwing is right. A truncated prefix would desynchronise the reader for **every following fragment
in the subfile**, so a writer that cannot express the length has no correct output to produce.

Nothing upstream stopped an over-long value from getting there. `UpsertTranslation.Validator` checked
only `NotEmpty()`, `Translation.ProvideTranslation` stored verbatim, and the column was unbounded
`text` — so a 40000-character translation was accepted, approved, published into the artifact, and
became a crash on someone else's machine hours later. `PatchingService.ApplyTranslations` is
`try { … } finally { Flush; Close }` with no `catch`, and `ApplyPatchCommandHandler` has none either.

Two claims in the defect report needed checking against the code, and one of them was wrong:

- **`patch` does not leave a partially patched DAT.** `PatchCommand` takes a backup before patching
  and its `catch (Exception)` restores it, returning exit code 3. The DAT is repaired; what the user
  gets is a stack trace instead of an error message.
- **`launch` does.** `LaunchCommand` has the same `catch` but **no backup and no restore**, and
  `SimplifiedGameLaunchingStrategy` calls the same `ApplyTranslations`. Because `PutSubfileData` is
  called per subfile as the loop advances, every subfile processed before the throw is already
  committed, and `finally` flushes. That is the path that actually corrupts, and it is the default
  one users run.

The exposure is real but narrow: the artifact is machine-generated from validated rows, so an
over-long piece can only arrive through a hand-edited or hostile `polish.txt` — or through the TMS,
once the missing cap let one in.

## Decision

### 1. The TMS refuses over-long text at the API, and again at the column

`UpsertTranslation.Validator` gains `MaximumLength(DatFormatConstants.MaxTranslatedTextLength)`, so
the translator gets a 400 while editing instead of the patcher getting an exception. The constant
lives in `TranslationSystem.Primitives/Constants/`, mirroring where the patcher keeps
`DatFileConstants` — the two contexts share a data contract, not code, so each states the format
fact in its own layer.

The TMS caps the **whole text**; the DAT caps a **piece**. That is deliberate. The patcher cuts
pieces on `<--DO_NOT_TOUCH!-->`, and teaching the TMS that rule would duplicate patcher logic across
the context boundary for no gain. A whole-text cap is the strictest bound expressible without it and
can never be wrong in the unsafe direction — a text within 32767 cannot produce a piece above it.
It is theoretically over-strict for a multi-piece text summing past the limit. Measured on the
shipped corpus (`data/exported.txt`, 792,500 rows): the longest English source is **5,959**
characters, the average is **66**, and **zero** rows are above 32767 — so nothing real is within
5.5× of the cap and the extra strictness costs nothing.

`Translation.ProvideTranslation` gains a matching guard. Like the `ThrowIfNullOrWhiteSpace` beside
it, this is a **programmer-error assertion, not a per-row validation failure**: the boundary that
turns it into a message is the validator, and the domain merely refuses to hold a value it knows is
unusable.

The editor's textareas carry a matching `maxlength` so a translator is stopped while typing rather
than on submit. It is a nicety, not enforcement — and it is deliberately *not* exact: HTML form
submission normalizes textarea newlines to CRLF, so a draft of exactly 32767 characters containing
line breaks arrives one byte longer per break and still earns its 400. That only bites within a
handful of characters of a cap nothing real comes within 5.5× of, so tightening the client bound to
compensate would trade a real invariant for a hypothetical one.

### 2. The database backstop is a CHECK constraint, not `varchar(n)`

`HasMaxLength(32767)` was the obvious move and is the wrong one. Narrowing `text` → `varchar(32767)`
rewrites the whole table and rebuilds its trigram GIN index while holding `ACCESS EXCLUSIVE`.
`Translations` carries the ~780k-row corpus (spec 0001), and under ADR-0023 the previous revision
keeps serving throughout every migration — so that lock is exactly the deploy-window outage the ADR
exists to prevent.

The same guarantee ships as `ADD CONSTRAINT … NOT VALID` followed by a separate `VALIDATE
CONSTRAINT`: the first takes `ACCESS EXCLUSIVE` only for the catalog write — it reads no rows — and
the second takes `SHARE UPDATE EXCLUSIVE`, which lets reads and writes through for the scan. No
rewrite, no index rebuild.

**The two statements must live in two migrations, and that is the whole point.** PostgreSQL holds
every lock until its transaction commits, and EF applies each migration in one transaction, so
putting both statements in one file would hold the `ACCESS EXCLUSIVE` from the `ADD` across the
`VALIDATE` scan — reproducing exactly the lock profile this form exists to avoid. Two migrations are
two transactions: the lock is released after the declare and reacquired at the weaker level for the
validate. It also makes the failure mode safe — the NOT VALID constraint is already committed, so it
binds every new write even if the scan then fails on legacy data, and a re-run retries only the
validate. (In one migration, a failed `VALIDATE` would roll the `ADD` back with it and leave nothing
behind.) The scan itself is sub-second at this table size; the split is cheap insurance and, more
importantly, the only version of this design whose stated properties are actually true.

The bound is PostgreSQL `length()` — code points — while the DAT counts UTF-16 code units, so a text
made entirely of astral-plane characters could pass the constraint and still be refused above it.
Accepted: the exact measure belongs in C#, where `string.Length` already *is* that unit, and a
backstop that over-rejected legitimate Polish would be the worse error.

### 3. The patcher screens each row before it can touch a subfile

`Fragment.IsWritablePiece` states `Write`'s precondition as a predicate. `PatchingService` evaluates
it per row alongside the existing `not found in DAT` / `not a text file` checks — **before** a
subfile is loaded, and well before one is mutated — and turns a failure into a warning plus a skip,
the same shape every other unapplicable row already gets.

Placement is the whole point. Screening before mutation means a bad row costs exactly one row: the
run continues, the remaining rows apply, and nothing is committed on its account.

### 4. `PatchingService` does not catch, and does not stage the file

The defect report asked whether the service should catch, or stage every modified subfile and commit
at the end. Both are rejected.

**No catch.** With §3 in place, `Serialize()` is total over anything the parser can produce: pieces
come either from the DAT — writable by construction, since they were read from a length prefix that
could express them — or from a screened translation. Argument strings and group counts round-trip
from the DAT untouched and are bounded the same way. A blanket `catch` would therefore catch nothing
real, while converting genuine programmer errors into user-facing failures and hiding them from the
tests. Errors are values here, not exceptions (CLAUDE.md); the invariant is enforced at the one
mutation point rather than mopped up afterwards.

**No staging.** *(Replaced by ADR-0085, see the amendment of 2026-12-23.)* Buffering every modified subfile to commit at the end would hold a large fraction of
the game's text corpus in memory to protect against a failure mode §3 removes, and the native DAT
API offers no transaction to commit into anyway — `PutSubfileData` is the commit. It also would not
achieve atomicity, only move the partial-write window from "some subfiles" to "the flush".

What remains worth fixing is separate and out of scope here: **`launch` patches without a backup**,
so any future unhandled failure on that path still leaves a half-patched DAT where `patch` would
self-repair. A partially patched DAT is recoverable — it is a valid DAT, and a re-patch applies the
rest (`docs/knowledge-base/`) — but the asymmetry between the two commands is not deliberate.

## Consequences

### Good

- An over-long translation is refused where a human is looking at it, with a validation message,
  instead of becoming an exception on a player's machine after the artifact ships.
- One unwritable row in a hand-edited `polish.txt` costs one warning, not the patch run — and the
  `launch` path can no longer be aborted mid-write by content.
- Three independent layers (validator, domain guard, CHECK constraint), each meaningful on its own,
  and none of them a `catch`.
- The database gains the constraint without a table rewrite, so the migration is N-1 safe under
  ADR-0023 rather than an outage.

### Neutral

- `Fragment.Write` still throws for an over-long piece. It is now a deliberate last resort behind a
  public predicate rather than a reachable failure mode, and `FragmentNaughtyStringTests` pins both
  halves — that the predicate refuses the piece, and that `Write` never degrades to truncation.
- `PatchingService` computes `GetPieces()` once per row and reuses it at the assignment, so the
  screen costs no extra split.

### The limit of this fix

The cap is on what the TMS and the patcher will *accept*, not on what the DAT can hold — a fragment
whose original English already exceeds the ceiling would be unpatchable in Polish too. No such
fragment exists in the corpus, and one appearing would be a game-side change worth a knowledge-base
entry rather than a code path.

## Amendment 2026-11-22 (#1437): the placeholder count is refused at both boundaries too

**Why.** A translator could save Polish with more or fewer `<--DO_NOT_TOUCH!-->` placeholders than
the English. The editor only warned, the row could be approved, and the patcher wrote it into the
game file as it was. The patcher cuts the text on the placeholder and the game puts an argument
into each cut, so no other count can work in the game. The owner ruled on 2026-11-21 that the save
refuses it and the patcher skips it, the same way as an over-long piece.

**TMS.** §1 says that teaching the TMS the patcher's cut rule would duplicate patcher logic. The
TMS still does not learn how the patcher cuts. It compares the marker count in two texts it already
holds, the Polish and the row's current English (never `PreviousSourceText`):
`TranslationSource.CheckPlaceholderCountOf`. `UpsertTranslation` calls it next to its other
refusals, before it takes a save permit, which commits on its own (ADR-0072 §4), so a refused save
changes nothing and spends nothing. A mismatch is a 400 with its own code,
`TranslationEntity.TranslatedText.PlaceholderCountMismatch`, and its own Polish copy (ADR-0044). The
validator cannot do it, because it sees only the request. `Translation.ProvideTranslation` asserts
the same rule as a programmer-error guard, like the length guard of §1. The marker gets a TMS copy,
`DatFormatConstants.Placeholder`; `ParserContractParityTests` keeps it equal to the patcher's
`PieceSeparator`, and the TMS count + 1 equal to the patcher's `GetPieces().Length`.

**No database CHECK.** Unlike the length of §2, an import may rightly put new English under
existing Polish (`Translation.ApplySourceChange` parks the row as NeedsReview), so a constraint over
the two columns would fail that import.

**Patcher.** The shape of §3: a warning and a skip, never a mid-write failure.
`Fragment.FitsPieceCount` requires the row's piece count to be the fragment's argument count + 1.
It compares with the arguments, not with the pieces the fragment holds now: our writes replace the
pieces but never change the argument count, so the arguments are the English shape on every path of
the ADR-0047 source guard. The check runs after that guard admits the row, because it needs the
fragment, so it cannot sit with the §3 screen before the subfile load. It still runs before the
fragment is changed, so a bad row costs one row, and a row whose English moved is still reported as
"source moved".

**Measured** (read-only on prod, 2026-11-22): on all 792,500 live rows the English placeholder count
equals the `ArgsOrder` length, and none of the 4,736 rows with Polish has a different count than its
English.

**Limits.**
- This amendment left the approve unchecked. The amendment of 2026-12-24 (#1524) closes that gap.
- A future game version could add a fragment whose pieces are not its arguments + 1. Then the TMS
  accepts a save the patcher refuses. That fails safe: nothing is written, and the warning names the
  row.

## Amendment 2026-12-13: a character no text of the game uses stays out of the saved text and the DAT

**Why.** A Polish text could hold a control character, for example one that came along with a paste.
The game's own texts hold none, and nobody knows what the game client does with one.

**The characters.** Every control character (Unicode category Cc) except a tab, CR and LF, and the two
separators U+2028 and U+2029. Measured on prod (read-only, 2026-12-13): none of the 824,599 English
texts holds one (7 hold a tab), and neither does any of the 23,974 Polish texts or 24,390 proposals.

**The save removes them** (owner decision of 2026-12-13), silently, as it removes the Enter at the end
of a text (#1476). A character that breaks a line (U+000B, U+000C, U+0085, U+2028, U+2029) becomes a
space, and U+001E, which a paste from Word can hold in place of a hyphen, becomes a hyphen, so the
words around them stay apart. The rule is `UnsupportedCharacters.RemoveFrom`. The save and
the copy into identical rows call it **before every check**: without these characters a text can turn
blank, and a cut `<--DO_NOT_TOUCH!-->` can turn whole. Every new path that stores Polish does the same.
`TranslationProposalText.Create` refuses a text that still holds one, as the programmer-error guard
behind it. The editor's warnings and its "unchanged" check read the text in this stored form.

**The patcher skips such a row** before a subfile is loaded, next to the screen of §3
(`Translation.FindUnsupportedCharacter`), because a player's own translation file never meets the
server. It reports a count and at most 100 examples, with the code point and never the character. The
rule reads only the row. A comparison with the fragment would not work, because after a patch the
fragment holds our Polish, not the English. `ParserContractParityTests` keeps the two copies of the
rule equal.

**Why the editor does not only warn, as it does for a format character (#1580).** The patcher writes a
format character (category Cf), so a warning is enough there. It does not write these, so a text saved
with one would be an approved row that no player ever sees, and the list that approves many rows at
once shows no warnings.

**No database CHECK.** The previous revision can still save such a text during a deploy (ADR-0023).
Such a row fails safe: the patcher skips it, and the next save of the row cleans it.

**Limit.** If a later game version uses such a character in its English, the Polish cannot copy it
until this rule changes.

## Amendment 2026-12-23: the library can save the whole patch at once (ADR-0085)

§4 rejected staging for three reasons, and two of them are false:

- "The native DAT API offers no transaction to commit into." It does. With one more open flag the library
  keeps all writes in memory and saves them through a journal.
- "It also would not achieve atomicity." It does for a killed program: the file then has all the old texts or
  all the new ones.

The end of §4 is wrong too. It says that a re-patch applies the rest of a partly patched file. A text that was
lost in the middle of its write did not come back (#1800).

The third reason, the memory, was measured: about 190 MB more when every text of the game changes. ADR-0085
accepts that. "No catch" stays as it is.

## Amendment 2026-12-24 (#1524): the approve refuses a wrong placeholder count too

**Why.** The save checks the Polish against the English of that moment. An import can change the
English later, and it keeps the Polish. A reviewer could then approve a text with the old placeholder
count: the row said "Zatwierdzone", the patcher skipped it, and players saw English. Nobody on the
website learned why. The owner ruled on 2026-12-22 that approve and bulk approve refuse such a text.

**Decision.** `Translation.Approve` compares the text of the proposal the reviewer named with the
row's current English (`TranslationSource.CheckPlaceholderCountOf`). The check stands once, before
the branches for a waiting and a live proposal, so every text that becomes live passes it, a later
restore (#50) included. It comes after the older refusals and after the repeat rule: a retry of an
approve that took effect is still a 204 (spec 0014, "Retries"). The answer is the save's 400 with the
save's code. Bulk approve skips the row and counts it.

**No database CHECK, the narrow form included.** "No database CHECK" above weighs a constraint for
every row. One for `Approved` rows only would not fail an import, because the same update moves the
row to `NeedsReview`. It is still refused. It would hold a third copy of the marker, in SQL. It would
tighten a constraint while the previous revision can still approve such a row during a deploy
(ADR-0023). And no handler maps its violation, so one row would fail a whole bulk batch with a 500.
The aggregate is the only writer of a live text, so the check there is enough.

**The `approve` link stays on such a proposal.** Spec 0014 ("Links follow ADR-0040") gives the two
reasons.

**Measured** (read-only on prod, 2026-12-24): no live row has Polish, live or waiting, with another
placeholder count than its English, so there is no data to repair.
