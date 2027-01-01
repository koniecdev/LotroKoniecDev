# ADR-0078: A translation proposal is an entity inside the translation aggregate

**Status:** Accepted (amended 2026-11-30, #1497, 2026-12-26, #50, and 2027-01-01, #1345)
**Date:** 2026-11-29
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-29, written in #1600)
**Supersedes:** ADR-0073. Its §1, §2 (except "the handler loads the proposals"), §4 and §5 and the
Consequences that still hold are restated here, so nobody needs to read ADR-0073 for a rule that is
still in force.
**Related:** spec 0014 (translation review flow); spec 0006 (streaming import); spec 0007 (bulk
approve); spec 0019 (copy into identical rows);
`TranslationSystem.Domain/Aggregates/TranslationAggregate/`,
`TranslationSystem.Persistence/DomainRepositories/TranslationRepository.cs`,
`TranslationSystem.API/Features/Translations/` (`UpsertTranslation`, `ApproveTranslation`,
`BulkApproveTranslations`, `FillIdenticalTranslations`),
`TranslationSystem.API/Features/Import/ImportExportedTexts.cs`;
tickets #1600, #1384, #1388, #1497, #50, #1345, #1385, #1368, #1372, #1373, #1421, #1422, #378;
ADR-0023, ADR-0024, ADR-0040, ADR-0043, ADR-0047, ADR-0072

## Amendment (2026-11-30): the deploy-window freeze is gone

**#1497 removed the freeze of spec 0014's deploy window.** No row was ever written the old way (0 rows
out of step on prod and on staging, 2026-11-30), so its reconcile, #1388, was closed as not needed.
`Translation` no longer writes or tests the stamp: save, approve and fill take every row that is not
removed, and the model no longer maps `ProposalStampAt` and `ProposalStampNeedsReview`. Both columns
stay in the database for the release before #1497 (ADR-0023 §3), and #1625 drops them. A model-only
migration moved the snapshot, which also rewrote the proposal type names it held under their old
namespace.

**§5's paths may go ahead.** The deploy-window reason that kept every write to `Translations` going
through `Translation` is gone, so #1372 and #1373 no longer wait. This does not open other set-based
writes: any other shortcut around the aggregate still needs a measured bottleneck (`CLAUDE.md`, "The
domain model stays whole").

**A rollback now has a cost the owner accepted on #1497.** A release with #1384 and without #1497
treats every row with Polish that a newer release changed as out of step, and nothing heals those rows
except moving forward. A rollback below #1384 is never allowed once #1497 runs: nothing would catch
its writes. The runbook has the operator rules.

## Amendment (2026-12-26): how a restore reads the older proposal

**#50 brought the restore of an older approved text, the one write §2 already named as a reader of an
older proposal.**

- `ITranslationRepository.GetProposalAsync(translationId, proposalId)` reads one proposal of one row,
  not tracked. `ApproveTranslation` calls it only when the named proposal is neither the waiting nor the
  live one, and passes the result to `Translation.Approve`.
- `Translation.Approve` still decides. It takes that proposal only when it is the named one, belongs to
  this row, is approved and is not live; anything else is a stale page. Then it checks the marker count
  against the current English (owner decision on #1524) and publishes a copy with the origin
  `OlderVersionPutBack`.
- The repeat rule counts such a copy like the copy of an approval again. A copy of an identical text
  stays out of it, because it names a proposal of another row.
- Bulk approve passes no older proposal, so it skips one (spec 0014).

**Why this is no shortcut around the aggregate.** The load of a row still returns everything its other
rules read. The restore needs one more proposal, which never changes, and the row's own `xmin` guards
the write. A second domain method for the restore was weighed and not taken: the request does not say
whether it is an approve or a restore, so something outside the domain would have to decide that first.

**The import still reads no older proposal.** It takes an older Polish text of ours for a change of the
English (ADR-0047, "Poisoning can recur"). #1901 has that fix.

## Amendment (2027-01-01): the row also points at the text that was sent back

**#1345 brought the reject.** A rejected proposal leaves the waiting slot, so the row needs another way to say that
its last text was sent back: the label on the list, the filter, the editor and "Tylko moje" all ask it.

- **`Translation.RejectedProposalId`, an id with no navigation in the write model** (§2). `Reject` sets it. A new save
  and everything that goes live clear it, and so does an import after which the row has nothing to translate.
  §2's "always sets an id and its navigation together" is about the two pointers a rule reads. No rule of the row
  reads the sent-back text, only whether there is one (the step of #1822 leaves such a row alone), so a load does
  not pay a third join. The read model has the navigation, because the pages show the text and its reason.
- **The reason is a part of the proposal**, a value object that is set exactly when the outcome is `Rejected`. A
  `CHECK` says the same in the database.
- **The repeat rule reads the named proposal** with `GetProposalAsync`, as the restore does. Bulk reject reads none,
  so it skips a repeat.
- **Set-based writers (§5) clear this pointer too** when they set `WaitingProposalId` or make a text live.

**Options that were weighed.**

- *Work it out from the proposals* ("the last decision is a rejection"). The filter, the list row, the detail, and the
  membership, the sort, the "after" filter and the place of "Tylko moje" would each repeat that lookup, as §2's
  pointer to the live text was chosen to avoid (alternative K). Not taken.
- *A status value.* The previous release could not read it (ADR-0023), and the owner wants the row in
  "Nieprzetłumaczone". Not taken.
- *Keep the rejected proposal in `WaitingProposalId`.* After a rollback the older release would refuse every save of
  such a row. Not taken.
- *A rule that every reader applies against a pointer an older release left behind.* After a rollback, a save and an
  approval of the older release leave the pointer set. The rule would stand in about seven places for a state that
  only a rollback makes, so the runbook has one statement that repairs it instead.

**Three migrations**, because one over both tables can deadlock with a save of the running release in either order.
The last one locks the proposals first, as every write does.

## Context

Spec 0014 turns every save into a proposal. A proposal keeps its text and author for good, and only an
approval makes it the live text that goes into `polish.txt`.

ADR-0073 made a proposal its own aggregate root, next to its row. The reason was cost: the import loads
rows 5,000 at a time (`ImportSettings.ApplyChunkSize`), and it must not bring the whole history of each
row with it. After #1384 shipped (PR #1599), that shape cost more than it saved:

- every save, approve, bulk approve and copy into identical rows loaded the row's current proposals by
  hand and passed them in, and the row checked that it got its own;
- every one of those writes changed two aggregates in one transaction;
- the proposal repository offered `Remove`, `GetByIdAsync` and `ExistsAsync`, and nothing called them.
  The history must never lose a row.

The cost reason is true for a list of the whole history, which only grows. It is not true for the two
proposals a row works with: the waiting one and the live one. Nobody had measured it, so it was
measured on 2026-11-29: on a local PostgreSQL 18 with 800,000 rows, each with a waiting and a live
proposal of 150 characters, one chunk of 5,000 random ids takes about 8 ms and 2.3 MB for the rows
alone, and about 50 ms and 5.0 MB with both proposals. These are PostgreSQL's own run time and the
size of the rows it returns; EF's time and memory for the extra entities were not measured. On prod
1.8% of the rows have Polish, and the import loads only the rows whose English changed, that left the
export or that came back. ADR-0073's alternative A weighed only a list.

Five planned features build on this shape: the history screen and the restore (#50), sending a text
back (#1345), taking a text back (#1385), more reviewers (#1368) and texts added in bulk (#1372,
#1373).

## Decision

### 1. A proposal is an entity of the `Translation` aggregate

`TranslationProposal` derives from `Entity<TranslationProposalId>` and has no repository. It keeps
its own table. Its types live under `TranslationAggregate` in the Domain, Primitives, ReadModels and
ReadModels.EntityFramework projects, and its error codes (`TranslationProposalEntity.*`) do not
change.

A proposal holds: text, author, created at, written at, origin (a person's save, a pattern save, an AI
draft, a copy of an identical text, the backfill, a restore, an approval again after an English
change) with a link to the pattern save, the AI upload or the proposal it copies where there is one,
outcome, decided by, decided at, and the rejection reason. Every origin value and every outcome value
is defined at once, in the domain and in the contracts: EF and the frontend's JSON reader both fail on
an enum name they do not know, so a value added later would break the previous app revision.

Names in code: the origin is not called "source", because `TranslationSource` and
`Translation.Source` already mean the English text. The restore step is not called `Restore`, because
`Translation.Restore` already undoes a soft removal.

Proposals are only appended. The text never changes, and the outcome is set once: waiting →
approved, rejected, replaced or withdrawn. A restore, and an approval of the live text again after an
English change, add a new proposal that is approved at once. Its author is the author of the copied
proposal, and it is decided by the person who approved it. So every approval is one row in the
history, and the live text is always the approved proposal with the latest decision time.

### 2. `Translation` holds its waiting and its live proposal

`Translation` keeps the live text in `TranslatedText`, with the same meaning as before (the live text,
or the waiting text on a row with nothing live), and `SubmittedById` and `ApprovedById` with it. It
holds `WaitingProposalId` with the `WaitingProposal` navigation, and `LiveProposalId` with the
`LiveProposal` navigation, and it always sets an id and its navigation together.

`Translation` has no collection of all its proposals. Add one only when a write rule must see the
whole history in one transaction. No planned ticket needs that: the restore of #50 reads one older
proposal as read-only input; the reject of #1345 and the withdraw of #1385 change only the waiting
proposal, and their repeats need the named proposal after it left that slot, which is one more
read-only proposal, not a list; the author rule of #1368 is decided by the named proposal itself; and
#1372 and #1373 insert proposals set-based (§5).

It also keeps `RejectedProposalId`, the text that was sent back last, without a navigation (Amendment of
2027-01-01).

`Translation` enforces its rules on its own `xmin`:

- at most one waiting proposal (a new save replaces the waiting one, spec 0014 Q2);
- approve, reject and withdraw name a proposal they may take, and an approve also carries the row's
  `UpdatedAt` the caller saw (a row that changed since is a conflict); otherwise the request fails with
  409, except a repeat of the caller's own request that already took effect, which answers 204 (spec
  0014, "Retries");

`Approve` takes the id of the proposal the reviewer saw. Only the waiting or the live proposal can be
approved from the loaded row; an older approved one comes from its own read (the amendment of
2026-12-26), and any other id is a stale page. The repeat check
compares that id with the live proposal and the proposal it copies, because after an approval again or
a restore the named proposal is neither waiting nor live. The author rule (#1345 brings it for reject, #1368 for
approve) lives in `Translation` too: given the proposal's author and whether that text was ever live,
it refuses an author who approves or rejects their own text that has never been live. The link factory
mirrors the same rule (ADR-0040). The waiting proposal is cleared when it is approved, rejected or
withdrawn, and an approve makes the proposal it publishes the live one.

### 3. Every load brings the whole aggregate

- Both navigations are `AutoInclude`d in `TranslationConfiguration`, so every query of `Translation`
  returns the row with both proposals, in one SQL statement (two `LEFT JOIN`s; EF never splits a
  reference include). No repository method lists the includes, so a load added later cannot forget
  them, and `Translation` needs no check that its proposals were loaded.
- The import loads its chunks of 5,000 rows the same way (`GetByIdsAsync`). It calls only
  `ApplySourceChange`, `MarkRemoved` and `Restore`, which never change a proposal, so the proposals
  cost it about 40 ms per chunk in the worst case (Context) and buy it nothing. That is the price of a
  whole aggregate: a load that leaves part of it out comes back only with a bottleneck measured on a
  real import (owner decision of 2026-11-29; `CLAUDE.md`, "The domain model stays whole").
- A new proposal, the approved-again copy included, is reached only through the row. EF inserts it,
  because the database never generates a proposal key (`ValueGeneratedNever`), so EF tracks an unknown
  one as new. No handler adds a proposal by hand.

So a save, an approve, a reject and a withdraw change one aggregate in one transaction. ADR-0073 §3
(two aggregates in one transaction) is gone.

### 4. The database guards the same rules (ADR-0073 §4, unchanged)

- Foreign keys from `Translation.WaitingProposalId` and `Translation.LiveProposalId` to the proposal.
  The two navigations are mapped on these keys, with `Restrict`, and add no column, key or index. A
  plain key does not tie the proposal to the same row; `Translation` does, because it sets the columns
  only to a proposal of its own. A composite key from (`Id`, `WaitingProposalId`) to (`TranslationId`,
  `Id`) would make the database say it too; it was not taken.
- A partial unique index on the proposal table: at most one waiting proposal per translation. It is
  checked on every row change and cannot be deferred, so on every path the old proposal is marked
  "replaced" by a statement that runs before the insert of the new waiting one. A data-modifying CTE
  does not fix the order of its parts, so it never does both. The index is declared in the EF
  configuration, keyed on (`TranslationId`, `Outcome`) and filtered on the waiting outcome, so EF runs
  the "replaced" update before the insert in one `SaveChanges`; a test pins that order. Its name,
  `IX_TranslationProposals_OneWaitingPerTranslation`, lives in `TranslationProposalIndexNames`, and
  `TranslationProposalConflictExceptionHandler` answers a request that breaks it (two saves at once)
  with 409 `Db.ConcurrencyConflict`, never a 500.
- A `CHECK` constraint on the length of the proposal text, like the one on `Translations` (ADR-0043
  §2), because the set-based paths skip the validator.

The `COPY` column list in `BulkTranslationInserter` (new `Translation` rows from an import) carries
the pointer columns too. That list is not a guard, and the columns are nullable, so a list that misses
one silently writes NULL; a test checks that the list matches the model.

### 5. Bulk paths insert new proposal rows and never load a history (ADR-0073 §5, unchanged)

The bulk paths of #1372 and #1373 insert proposals as new rows, set-based (`COPY` or a batched
`INSERT`, their choice). They never load the history of a row to add to it. They come after #1497,
which removed the deploy-window stamp of spec 0014 (Amendment of 2026-11-30). In the same transaction
the bulk paths set `WaitingProposalId` and mark a replaced proposal, either through `Translation` in
chunks or with set-based SQL that keeps the same rules, the mark before the insert (§4); the partial
unique index is the backstop. Every such write moves
`UpdatedAt`, like the write methods of `Translation`, because an approve tells a page that is out of
date by it (spec 0014, "Approve and reject name the proposal").

This was decided before the rule in `CLAUDE.md` ("The domain model stays whole"), which is not
retroactive, so it stands (owner decision of 2026-11-29).

The text of every proposal they add is stored after the trailing line break rule of #1476 (when the
row's English does not end with a line break, the run of CR and LF at the end goes). The empty and the
length checks count the text as sent, as the save path does since #1476. A set-based path compares
each row with that row's own English.

### 6. A request whose row another write changed after its read gets 409 `Db.ConcurrencyConflict`

Before this change a handler read the row, then its proposals, in two statements. A write that
landed between the two reads was refused by `Translation` as 409 `TranslationEntity.ChangedMeanwhile`;
a write that landed after both was refused at the save as 409 `Db.ConcurrencyConflict`. With one
statement only the second case is left:

- a save and a copy into identical rows: 409 `Db.ConcurrencyConflict`, from the one-waiting index or
  the row's `xmin`;
- an approve: 409 `Db.ConcurrencyConflict`, from the row's `xmin`;
- a bulk approve: the whole batch fails with 409 `Db.ConcurrencyConflict`. Before, a write between the
  two reads made that one row a skip and the batch answered 200; a write a few milliseconds later
  already failed the whole batch. The skip of a row that changed after the page was loaded (spec 0007)
  does not change: that is the `UpdatedAt` and stale-proposal check, not a race inside the request.

No error code is added, removed or renamed. `ChangedMeanwhile` stays in the domain as a defensive
check that the API can no longer reach, so the previous app revision during a deploy is the only
source of it. The website shows the same sentence for both codes. These 409s log a Warning
(`DbUpdateConcurrencyExceptionHandler`, `TranslationProposalConflictExceptionHandler`), where
`ChangedMeanwhile` logged nothing. The level stays Warning, because the same line also reports a
mapping bug (an `UPDATE` that hits no row), and a line that covers both kinds is a Warning (#977).

The owner's decision on #1384 of 2026-11-28 chose 409 `Db.ConcurrencyConflict` for a break of the
one-waiting index (two saves at once). The approve answer comes from the `xmin` check that was
already there (AUDIT-EF-01). It is the consequence of the one-step load the owner asked for in #1600,
written down here, not a separate ruling.

## Consequences

### Positive

- A handler loads a row through one repository and passes an id. No handler loads proposals or checks
  that it passed the right ones.
- No code can delete a proposal through the domain: there is no repository and no domain method that
  removes one.
- One aggregate per transaction.
- Every load, the import's included, adds two joins on indexed keys and never reads the history, so
  the history can grow without slowing any load.
- No load can return half an aggregate, because the includes live in the model, not in each query.
- An approval is never lost from the history, because it is a row.

### Negative / Accepted Trade-offs

- The import loads proposals it never changes: in the worst case about 40 ms and 2.7 MB more per chunk
  of 5,000 rows (Context).
- `AutoInclude` is not visible in the repository: a reader learns about the joins from the comment in
  `TranslationConfiguration` and from §3.
- The write `DbContext` keeps `DbSet<TranslationProposal>` for EF and for test seeding. Command
  handlers get only repositories and `IUnitOfWork`, so "no delete" holds for the domain, not for raw
  persistence code.
- One race answer changes (§6), bulk approve included.
- Carried over from ADR-0073: `TranslatedText` keeps its meaning for good, so the previous app revision
  can read every row (ADR-0023). The N-1 run of ADR-0024 cannot see rows the old revision writes during
  the deploy or after a rollback. Spec 0014 ("The deploy window") froze such rows until #1497; no row
  was ever written that way, and the runbook says what a rollback costs since (Amendment of 2026-11-30).
- Carried over from ADR-0073: a row in "Do ponownego sprawdzenia" keeps that status through saves,
  rejects and withdraws while it has Polish, until an approval, so stale Polish never returns under
  changed English (ADR-0047). A row that loses its last Polish becomes `Untranslated` (spec 0014).
- Carried over from ADR-0073: a save on a row that already has Polish, live or waiting, still counts as
  an overwrite in the save budget of ADR-0072.
- Carried over from ADR-0073: the backfill mapped a row in "Do ponownego sprawdzenia" to a waiting
  proposal, because the old data could not tell whether its text was ever approved.
- Carried over from ADR-0073: a restore or an approval again adds a row instead of reusing the old
  one. Those rows are few, and they are the record #1345 asks for.

## Alternatives Considered

### A. A collection of all proposals on `Translation`

No write rule reads the whole history (§2; a restore reads the one older proposal it names), so no load
brings it. A collection would
also make every load `Include` a history that only grows, or leave the aggregate half loaded with no
way to tell: an unloaded list looks empty. Rejected (owner decision of 2026-11-29). Add a collection
only when a write rule must see the whole history in one transaction.

### B. A separate aggregate root (ADR-0073)

Hand loads of the proposals in every handler, two aggregates per transaction and a delete in the
repository. Rejected: it is the problem of #1600.

### C. A separate root whose repository offers only insert and load

It removes the delete and nothing else: the hand loads, the "caller passes the row's own proposal"
checks and the two-aggregate writes stay. Rejected.

### D. Loads without proposals by default, and named loads with them

Three new `…WithProposals` loads would sit next to loads that return half a row, and a new caller of
`GetByIdAsync` would get half a row. Rejected: every load returns the whole aggregate (§3).

### E. An `Include` in each load, and a load without proposals for the import

Every load would list both includes and a new one could forget them, and the import's load would
return half an aggregate, so every member that reads a proposal would need a check at run time that it
was loaded. The import's saving was never measured, and measured later it is about 40 ms per chunk
(Context). Rejected (owner decision of 2026-11-29: no shortcut around the aggregate without a measured
bottleneck).

### F. Ids derived from the navigations

EF maps each navigation on its foreign key column, so the columns stay anyway. Other code uses them
without the navigations: the `COPY` list in `BulkTranslationInserter` (§4), which skips EF, and the
read models, which map the columns on their own. Not taken.

### G. A composite key that ties a proposal to its own row

`Translation` already guarantees it, and a new constraint over live data is an expand, backfill and
contract change (ADR-0023) for a rule nothing breaks today. Not taken.

### H. An owned entity (`OwnsOne`)

An owned reference shares its owner's key, so it cannot hold history rows that no pointer names.
Not possible.

### I. Bulk approve turns a conflict inside the request into a skip

Saving row by row breaks spec 0007's one transaction and one rebuild, and a retry loop adds code for a
race of a few milliseconds that already got a 409 when it landed a little later. Rejected (§6).

### J. Map the concurrency answer back to `ChangedMeanwhile`

Code that keeps two codes for one race, while the website shows the same sentence for both. Rejected.

### K. No pointer to the live proposal (ADR-0073 alternative D) and a deferrable constraint for "one waiting proposal" (ADR-0073 alternative E)

Both stay rejected for the reasons ADR-0073 gave (owner decisions of 2026-11-28 in #1384): every
reader would repeat the "latest approved" query, which two approvals in the same microsecond make
ambiguous; and a deferrable constraint lives only in a migration's raw SQL, while the partial unique
index and its handler live in the EF configuration and the code. The deferrable constraint stays the
fallback if EF ever stops ordering the two statements.

## Implementation Notes

- `TranslationSystem.Domain/Aggregates/TranslationAggregate/`: `TranslationProposal` (an `Entity`),
  `TranslationProposalText`, `Translation` (the two navigations, `ShownText`),
  `TranslationApproval` (only `TookEffectBefore`).
- `TranslationSystem.Persistence`: `TranslationConfiguration` maps `HasOne(…WaitingProposal)` and
  `HasOne(…LiveProposal)` on the existing keys and `AutoInclude`s both; `TranslationRepository` has no
  include of its own. The proposal repository is gone.
- `TranslationSystem.API`: the four handlers and the import load through `ITranslationRepository`
  only.
- No migration.

## References

- Spec 0014: translation review flow. Spec 0006, spec 0007, spec 0019.
- ADR-0073 (superseded), ADR-0023 (forward-only migrations), ADR-0024 (N-1 proof), ADR-0040
  (authorization-aware links), ADR-0043 (text length), ADR-0047 (source digest), ADR-0072 (daily save
  budget).
- Tickets #1600, #1384, #1388, #1497, #50, #1345, #1385, #1368, #1372, #1373, #1421, #1422, #378,
  #977.
