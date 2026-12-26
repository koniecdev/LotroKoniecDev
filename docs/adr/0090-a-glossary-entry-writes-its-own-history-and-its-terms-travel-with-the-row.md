# ADR-0090: A glossary entry writes its own history, and its terms travel with the row

**Status:** Accepted
**Date:** 2026-12-26
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-13, 2026-12-09 and 2026-12-23 on #1369);
the shape of the data is this ADR's
**Related:** spec 0024 (the rules); ADR-0079 (amended for `EntryId`); ADR-0032 (amended: the export lists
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

`GlossaryEntry` is an aggregate. `Create`, `Change` and `Remove` each build a new `GlossaryChange` and set it
as `LatestChange`, and only the entry can build one. So a handler that saves the entry saves the history, and
none can forget it.

Every load brings `LatestChange` through `AutoInclude`. The older changes stay out, because no rule reads
them.

`Change` takes the `LatestChangeId` the form saw, and refuses another one with a conflict. The id is new on
every write, so it needs no exact time and no guard for a clock that moves back. The same text again is a
success that writes nothing. That check comes first, because the website sends a PUT again when the first
answer got lost.

### 2. A change names its entry without a foreign key

The entry points at its latest change with a foreign key. With a second key back, EF Core refuses to insert a
new entry with its first change ("a circular dependency was detected"; tried on EF Core 10 and PostgreSQL
18). So `GlossaryChange.EntryId` is a plain indexed column, the one exception to ADR-0079 §2.

The price is that the database does not refuse a change whose entry does not exist. Only `GlossaryEntry`
builds changes, no code deletes an entry, and an integration test checks that every change names an entry.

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

- `EntryId` has no foreign key (§2).
- Every read of a row's detail runs one more query. With 20,000 entries and the longest game text it takes
  about 34 ms (spec 0024).
- A query that forgets `IsRemoved` would show a removed entry. An integration test covers the list, the
  search and the lookup.
- The Polish is required today. #385 plans English names with no Polish yet, so it will have to make the
  column optional.

## Alternatives Considered

**A. The history as a collection of the entry, with a real foreign key and `AutoInclude`.** It works, and it
needs no `LatestChangeId`. Rejected by the owner decision that a history is not a navigation (#1607,
ADR-0079 §5): every load would bring a list that only grows.

**B. The handlers write the history row.** The simplest tables. Rejected: every writer must remember it, and
that is the kind of rule a later writer forgets.

**C. The terms from their own endpoint and link, like the rows with the same text.** Rejected: one more
request on each editor open and one before each save.

**D. The website keeps the whole glossary in memory.** One container makes every write, so it could clear its
copy. Rejected: the copy goes stale when the answer to a write is lost, and #385 would put about 20,000 terms
in it.

Rejected in one line each:

- **The entry row deleted for good, with only the history left:** a handler could then delete with no history
  row.
- **The history as JSON inside the entry:** no foreign key to the author.
- **Only the text after a change:** each history page would need a window query, and the owner asked for both
  texts.
- **`UpdatedAt` as the version a form saw:** it needs exact microseconds and a guard for the clock.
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
