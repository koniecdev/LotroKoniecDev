# ADR-0090: A glossary entry writes its own history, and its terms travel with the row

**Status:** Accepted
**Date:** 2026-12-26 (§1 and §2 rewritten on 2026-12-28, before the merge)
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-13, 2026-12-09 and 2026-12-23 on #1369, and of
2026-12-28 on PR #1913 for the direction of the key); the rest of the shape of the data is this ADR's
**Related:** spec 0024 (the rules); ADR-0079 (amended for `NewChanges`); ADR-0032 (amended: the export lists
glossary changes); ADR-0004, ADR-0023, ADR-0040, ADR-0074, ADR-0078, ADR-0086; tickets #1369, #385, #1571,
#1607

## Context

The website gets a glossary (spec 0024). Four questions about its shape have more than one answer:

- **Who writes the history?** Every change must leave a row with the author, the time and both texts. Today
  four handlers write entries, and #385 will add another writer.
- **How does a change find its entry?** An entry and its history are one thing, so by ADR-0079 the history is
  an entity inside the aggregate, and a history is not a navigation (§5).
- **Where are the terms of a text found?** The editor needs them on every open and before every save. The
  owner ruled that the check adds no request there (#1571), and a plain translator has 100 requests a minute.
- **What happens to a removed entry?** The history must still name it.

## Decision

### 1. The entry writes its history

`GlossaryEntry` is an aggregate. `Create`, `Change` and `Remove` each build a new `GlossaryChange` and add it to
`NewChanges`, and only the entry can build one. So a handler that saves the entry saves the history, and none
can forget it.

`NewChanges` holds only the changes made on that object. A load leaves it empty, so it is not the history, and
no rule reads it as one (ADR-0079, amendment of 2026-12-28). It is empty too when a call changed nothing, such as
the same text again. Then the handler has nothing to save. The list is temporary: #1917 replaces it with a domain
event.

### 2. A change names its entry with a foreign key, and the entry has a version

`GlossaryChange.EntryId` is a foreign key. The database refuses a history row with no entry, and refuses to
delete an entry that has a history.

The entry holds no pointer to its history. A pointer to the latest change needs a second key, and with keys in
both directions EF Core refuses to insert a new entry with its first change ("a circular dependency was
detected"). Nothing needs the pointer: the entry holds its own current text, and the latest change is the newest
row that names it.

`Version` is a number that goes up by one on every write, in the one method that adds the history row. A form
sends back the version it saw, and `Change` refuses another one with a conflict. The same text again is a success
that writes nothing. That check comes first, because the website sends a PUT again when the first answer got
lost.

`xmin` still catches two writes at the same moment. The handler then loads the entry again and asks it once more,
so the second click of a double click is a success, not "somebody else changed this".

### 3. The entry stores what a text must hold

The English term is stored as `GlossaryTermText.Flatten` writes it, and `MatchText` is that text in lower case
and without an outer `…`. It is a column, so PostgreSQL can look for it in the text
(`strpos(@text, "MatchText") > 0`), and the same column gives the unique index and the order of the list. The
game's text goes through the same `Flatten`, so the two sides cannot be read differently. The columns are
copies of one rule, `GlossaryTermText.LiteralOf` and the `Flatten` in it, so **a change of that rule needs a
backfill of both columns in the same release.**

The unique index covers `MatchText` and the Polish, for entries that are not removed.

### 4. The terms travel in the row's detail answer

`TranslationDetailReader` is the one way to read a row's detail, for the read, the save and the copy into
identical rows. It looks the terms up and puts them into the answer, so no slice can answer "no terms" by
mistake. The website checks the Polish from that answer alone.

### 5. A removed entry keeps its row

`IsRemoved` marks it. Each query that shows entries leaves it out by itself, as the translation queries do
with `RemovedInVersion`.

## Consequences

### Positive

- No writer can skip the history, and #385 gets it for free.
- A new term shows in the editor at once, and the check costs the editor no request and the list's good save
  none either.
- One rule for the English lives in one class that the API and the website share.

### Negative / Accepted Trade-offs

- `NewChanges` is a list of history rows on the entry, and only its name and ADR-0079 say that it is not the
  history.
- Every read of a row's detail runs one more query. With 20,000 entries and the longest game text it takes
  about 34 ms (spec 0024).
- A query that forgets `IsRemoved` would show a removed entry. An integration test covers the list, the
  search and the lookup.
- The Polish is required today. #385 plans English names with no Polish yet, so it will have to make the
  column optional.

## Alternatives Considered

**A. The whole history as a collection of the entry, with `AutoInclude`.** Rejected by the owner decision that a
history is not a navigation (#1607, ADR-0079 §5): every load would bring a list that only grows.

**B. The handlers write the history row.** The simplest tables. Rejected: every writer must remember it, and
that is the kind of rule a later writer forgets.

**C. The key the other way: the entry points at its latest change, and a change names its entry in a plain
column.** This was the first version of this PR. It works, but the database accepts a history row with no entry,
and every load brings a change that no code reads.

**D. The history as its own aggregate.** The keys are the same as in §2. Rejected for the reason of B: each
handler has to add the second aggregate. It has no rules of its own either.

**E. A domain event that a subscriber writes down in the same transaction.** No handler can forget it, and the
entry needs no `NewChanges`. The owner chose it (2026-12-28), as a ticket of its own after this one (#1917),
because it needs an in-house dispatcher and its own ADR (ADR-0002 §5). The tables stay the same, so it needs no
migration.

**F. The terms from their own endpoint and link, like the rows with the same text.** Rejected: one more
request on each editor open and one before each save.

**G. The website keeps the whole glossary in memory.** One container makes every write, so it could clear its
copy. Rejected: the copy goes stale when the answer to a write is lost, and #385 would put about 20,000 terms
in it.

Rejected in one line each:

- **The entry row deleted for good, with only the history left:** a handler could then delete with no history
  row.
- **The history as JSON inside the entry:** no foreign key to the author.
- **Only the text after a change:** each history page would need a window query, and the owner asked for both
  texts.
- **`UpdatedAt` as the version a form saw:** it needs exact microseconds and a guard for the clock.
- **The id of the latest change as the version:** the same strength as a number, but it reads like a key to the
  history.
- **A hash of the entry's texts as the version, as #1589 plans for a translation row:** no column, but it takes
  an old text that somebody put back for the text the form saw. A PUT that the website sends again would then
  silently undo that person's change.
- **`xmin` as the version:** the entry cannot see it, so each handler would have to remember the check.
- **The rule for `…` inside the SQL:** the same rule in two languages.
- **All entries read and matched in C#:** fine for 342 entries, poor for 20,000.
- **A global query filter for removed entries:** the first in the repo, and the unit tests' fake context does
  not apply it.
- **A script against the API for the first terms:** no supported way for a script to act as a person on
  production (ADR-0074), so an entry would have no author.
- **A migration that inserts the first terms:** no author, and it skips the entry's own rules.
- **A refusal instead of a warning:** the owner ruled a warning only.

## References

Spec 0024; `GlossaryEntryConfiguration.cs`, `GlossaryChangeConfiguration.cs`, `TranslationDetailReader.cs`,
`GlossaryTermMatcher.cs`, `GlossaryTermChecker.cs`.
