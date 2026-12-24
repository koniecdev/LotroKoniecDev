# ADR-0086: The game-content catalog is imported reference data, not an aggregate

**Status:** Accepted
**Date:** 2026-12-24
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-16 on #363 and of 2026-12-24 on #368
and #375; the plan of #363)
**Related:** spec 0008 (the catalog; this ADR amends its key, its DID range, its re-import rule and the
type of a kind); ADR-0002 (CQRS amendment); ADR-0007 (not everything is an aggregate); ADR-0011 (COPY);
ADR-0079 §2 (a reference to an aggregate is an id); tickets #362 (epic), #363–#375, #1425

## Context

Spec 0008 adds a catalog over the flat translation rows: quests, deeds, items and more, each with the
texts that belong to it. The data comes from the files of the LOTRO Companion project. An admin
uploads them after a game update, and nobody edits a single entry by hand.

These facts shape the choice:

- The catalog has no rule of its own to protect. It is written by one import and only read after that.
- An import is big: 15,499 quests with 183,238 texts, and 65,948 items with texts. The import of the
  game's own texts already uses `COPY` for that reason (ADR-0011).
- The game gives each quest, deed and item an id number, the **DID**. The first owner decision on #363
  made it the primary key when it is unique in the Companion data. The second one replaced that: our
  primary key must not depend on a third party's key (#1425). A check on the real data now decides
  only the unique index.
- ADR-0079 leaves the catalog's shape to this ADR. Its §2 still covers every reference from the
  catalog to an aggregate.

### The check: is a DID unique?

Counted: the 87 files directly in `lore/` of `LotroCompanion/lotro-data` at
`b843503d2f66153d7a20493a2e45c0e8b94f8556`, plus `items.xml` of `LotroCompanion/lotro-items-db` at
`be343c5ae17d455fa8c0bec74ab2a570fd5522a4`. 30 of these files hold text tokens, 375,290 in total.
Files in `lore/enums/` hold tokens too, but they serve only as category names (spec 0008). Inside one
file no DID repeats.

In the source files 2,505 ids are in two lists: every bird and every consumable is also an item.
Counting only records with texts, which is what becomes an entry, 947 ids name two entries (470 birds,
477 consumables). A kind and a DID together always name one entry.

So a DID alone is not unique, and birds alone already show it. The counts per file are in
`docs/knowledge-base/lotro-companion-data-model.md` → "DID uniqueness and token coverage".

## Decision

### 1. Persistence models, read models and a COPY port. No aggregate and no repository

`CatalogEntry`, `CatalogTextSlot` and `CompanionDataset` live in `TranslationSystem.Persistence/Catalog/`
as plain models with a `Create` factory. Each has a read model of its own on the read context. The
import writes them through a COPY port (#366). There is no `AggregateRoot`, no repository, and no rule
beyond the shape of one row.

`Create` takes the value objects `CatalogEntryDid` and `FragmentKey`, and the kind as the enum
`CatalogKind` (§7). It cleans every text of the characters no text of the game uses, by the same rule as
a save of Polish: most are removed, one that breaks a line becomes a space, and U+001E becomes a hyphen
(`UnsupportedCharacters`, ADR-0043). It has to, because PostgreSQL refuses one of them, U+0000. Then a
text that is blank or longer than its column is a `Result` failure. Through `COPY` it would be a database
error, and the API would answer 500 instead of refusing the upload. A name or a category with a line
break inside goes onto one line, because a page shows it that way and a search has to find it that way.

`CatalogEntryDid` lives in `TranslationSystem.Domain/Catalog/ValueObjects/`, because all value objects
and their errors live in that project. `CatalogKind` lives beside the models that take it, and not in
Primitives with the other enums. The read models, the contracts and the website do not reference the
Persistence project, and they are the ones that must not use the enum (§7).

### 2. An import replaces a whole kind

An import deletes every entry of a kind and inserts the new ones, in one transaction. A kind that the
upload does not hold keeps its data (spec 0008). The slots go away with their entry, through the
cascade on the foreign key.

Two imports of one kind must not run at the same time: the second would insert the pairs that the first
one just committed, and the unique index of §3 refuses that. Spec 0008 says the last commit wins, so
#366 makes the second import wait for the first.

### 3. Our own key. The DID is a column, unique together with the kind

- `CatalogEntries.Id` is a GUIDv7, `CatalogEntryId`. Slots and datasets have a plain GUIDv7 key.
- The DID is an ordinary column with a unique index on `(Did, Kind)`. The DID comes first, so the same
  index also serves a lookup by DID alone.
- Our ids change on every import of a kind. So anything that must survive a re-import, such as a page
  address, uses the game's DID and never `CatalogEntryId` (the owner's note of 2026-11-16 on #363).

A DID alone can name two entries, so an address carries the kind too: `/catalog/{kind}/{did}` and
`GET /api/v1/catalog-entries/{kind}/{did}` (owner decision of 2026-12-24 on #368).

### 4. The accepted DID range is 1879048192 to 2147483647

That is `0x70000000 <= value <= int.MaxValue`. The ids we saw run from 0x70000001 to 0x7007811B. A
high byte of 0x70 ends at 0x70FFFFFF (1895825407). The accepted range is wider on purpose (owner
decision, 2026-11-16).

There is no CHECK constraint in the database. `CatalogEntryDid` is the one place that knows the range.

### 5. The counts of an import are one JSON column

`CompanionDatasets.PerKind` holds one object per kind: `Kind`, `Entries`, `Slots`, `MatchedSlots`,
`DanglingSlots`. It is the first JSON column in the translation system, by owner decision, and it fits:
the counts are written once, no query asks for a part of them, and the list of kinds grows. A table of
their own would bring a join and a second key for numbers that are only shown.

`DanglingSlots` is worked out from the other two, so the three slot counts always add up. A kind can be
there only once.

The property names are the keys of the stored JSON, so they are part of the schema. A rename follows
the rules of ADR-0023, like a column. The migration guard does not see such a rename, so a test pins
the keys.

### 6. A slot points at a text by the game's key, with no foreign key

`CatalogTextSlots` holds `(FileId, GossipId)` with an index that is not unique. The row may be missing,
because the Companion files and our export can come from different game versions, and many entries may
share one text (spec 0008; ADR-0079 §2).

`CompanionDatasets.ImportedById` points at the translator profile, which always exists. So it is a
foreign key with no navigation (ADR-0079 §2). It refuses to delete the profile, because an audit row
keeps its author. An erased account keeps its profile row (ADR-0065).

### 7. A role is text. A kind is an enum to write and text to read

Quests and deeds use a fixed list of roles from spec 0008. The other kinds use the name of the XML
attribute. LOTRO Companion decides when a new name appears, so an enum would need a change of ours each
time.

The list of kinds is ours. A Companion file becomes a kind only when our code learns to read it. So the
code that writes a row takes the enum `CatalogKind`, and a misspelled kind does not compile. The database
keeps the name as text, such as `Quest`.

Every read keeps that text: the read models, the query options, the API answers and the website. The list
of kinds grows, and a rollback moves only the code, not the data (ADR-0023). So a release can meet a kind
it does not know, and an enum would make that read fail (ADR-0078 §1). The rules:

- Never parse a stored kind, or one from an address, into the enum. Compare text with text. The API uses
  `nameof(CatalogKind.Quest)` for a kind it knows.
- The website knows a kind by its text. It shows the Polish label of a kind it knows, and the raw text of
  any other (#369).
- Renaming a member follows the rules of ADR-0023, like a column. The stored text is in
  `CatalogEntries.Kind` and in `CompanionDatasets.PerKind`, and the release before still looks for the old
  name. An import deletes only its own kind, so the rows with the old name would stay. The migration guard
  does not see such a rename.

### 8. A name is never missing

`Name` is never NULL and never blank. `CatalogEntry.Create` refuses a blank name, and one refused
record rejects the whole upload (spec 0008). So a mapper gives a record with no name a fallback name, or
leaves it out, before it calls `Create`. 1,036 records with texts have no name: 14 items carry an empty
`name`, and the others lack the attribute. Every quest and every deed has one.

In four files no record with texts has a name: emotes, houses, trait trees and legacies. To leave those
records out would drop the whole kind, against Q1 of spec 0008, so they need a fallback name (#375). In
`races.xml` the `name` is not a name but a text token, and the English name is in `legacyLabel`. `Create`
cannot tell the two apart, so the mapper has to.

### 9. Never the word "entity" in this layer

The concept is **CatalogEntry**, in tables, types, error codes and routes. "Entity" already means
something else in this repo, a part of the domain model, and this data is not that (owner decision in
spec 0008).

### Files with no id of their own

In four files the records with texts have no id of their own: `nationalities.xml`, `travelsMap.xml`,
`pvp.xml` and `non_imbued_legacies.xml` (552 tokens together). Some carry another object's id: 351 of
396 `travelsMap` records name an NPC, and 28 of 29 nationalities name a title. These four files are not
kinds, and their texts stay in the normal translation list (owner decision of 2026-12-24 on #375). So
`Did` is never NULL.

## Consequences

### Positive

- A change in the game's ids changes a column and an index of ours, never a key.
- Birds, consumables and items can all be imported, each as its own kind.
- An import is one delete and one bulk insert. Nothing has to be compared row by row.
- The domain project stays free of data that has no rules.
- A misspelled kind does not compile, and a kind that a release does not know breaks no read.

### Negative / Accepted Trade-offs

- Our ids change on every import, so nothing outside the catalog may store a `CatalogEntryId`.
  Nothing in the database stops a later table from doing it. This ADR and review do.
- A DID alone can name two entries, so every reader has to know that.
- Allowing a missing name later is not free. The migration guard flags the change, and the previous
  release cannot read a NULL name.
- SQL written by hand could store a DID outside the range.
- A new kind needs one line in the enum besides its registry row. The compiler asks for it.
- The API can see the enum, so nothing in the compiler stops a handler there from parsing a kind into it.
  This ADR and review do.

## Alternatives Considered

### A. The DID as the primary key, or unique on the DID alone

Rejected. The data breaks it: all 470 birds have the DID of an item. An id that another system owns is
never our key in any case (#1425).

### B. Birds and consumables become a part of their item

A DID would be unique again. Rejected. One entry would then come from three files, so an upload with
only `birds.xml` could no longer replace its own kind. The chosen index does not block this later.

### C. The unique index on `(Kind, Did)`

It enforces the same rule. Rejected. It serves a lookup by DID alone worse, with one search per kind,
and an import that replaces a kind already has the index on `(Kind, Category, Level, Name)`.

### D. Keep our ids stable: update what exists and delete what is gone

Rejected. It pays only when something stores an entry's id, and nothing does. It needs a staging table
and a second delete, against one delete and one insert.

### E. A key computed from the kind and the DID

Stable without an update. Rejected. Our key would depend on an outside id again.

### F. The models in the `Projections` project (ADR-0007)

Rejected. That project holds a cache built from our own rows, and it does not know the Domain, whose
value objects `Create` takes. `SaveBudget/TranslationSave` already shows a table of the Persistence
project that is not an aggregate.

### G. Value objects as properties, through value converters

It works, a test program proved it. Rejected. `COPY` writes plain values, the rows have no behaviour,
and the repo keeps one way to map a value object (`CLAUDE.md`, "VO persistence mapping"). `Create`
gives the same protection.

### H. A child table or fixed columns for the counts

Rejected by the owner in favour of JSON. §5 gives the reasons.

### I. The slots as JSON inside the entry

One table fewer. Rejected. The way back, from a text to its entries (#368), needs an index on
`(FileId, GossipId)`.

### J. A domain aggregate

Rejected. There is no rule to protect and no user edit (spec 0008, ADR-0007).

### K. A kind as a value object that holds text

Rejected. It accepts any word, so `Qest` would be a new kind. Safe reads need text only in the read
models.

### L. The enum in the read models and the API answers too

Rejected. Each new kind would need two releases, as the new translation status does (#1421, #1822).

### M. An enum with an `Unknown` value

Rejected. It needs a converter of our own and a value that must never be saved, and all unknown kinds
would look the same.

### N. The enum as the stored property, with EF's text conversion

It would give the import a typed delete. Rejected. It adds a read that can throw, and the JSON counts
would need a conversion of their own.

### O. A closed set of instances on a value object

Sound: it has no `Unset`, and a rename in C# would not change the stored text. Rejected. Every other
closed list we store is an enum, enum values work in a `switch` and in test data, and a closed set is
more code.

### P. The enum in Primitives, like the other stored enums

The website could then name a kind with `nameof`. Rejected. The read models and the contracts could take
the enum as a type too, which §7 forbids, and only review would notice.

## Implementation Notes

- `TranslationSystem.Primitives/Catalog/CatalogEntryId.cs`, registered in
  `Persistence/Converters/StronglyTypedIdsConverters.cs`.
- `TranslationSystem.Domain/Catalog/ValueObjects/CatalogEntryDid.cs` and
  `Domain/Core/Errors/CatalogDomainErrors.cs`. The Domain cannot see the Persistence models, so the
  caller passes a maximum length that lives there.
- `TranslationSystem.Persistence/Catalog/`: `CatalogEntry`, `CatalogTextSlot`, `CompanionDataset`,
  `CompanionKindCounts` and `CatalogKind`. Their configurations are in `Persistence/Configurations/`, and
  the migration is `AddGameContentCatalog`.
- `TranslationSystem.ReadModels/Catalog/` and `ReadModels.EntityFramework/Catalog/`. The counts have a
  read record of their own, because the read models cannot see the Persistence project.
- A list that EF stores as JSON must be a `List<T>`: a read-only list type fails, and so does a list
  that is a constructor parameter.
- `CatalogMigrationTests` pins the indexes from the migrations. EF compares its model only with the
  snapshot, so it does not notice an index that a migration lacks. `CatalogPersistenceTests` pins the
  JSON keys, what the database refuses, and that a kind this release does not know reads back as text.
- For #366: the import handler calls the translator provisioner itself, because the middleware does it
  on a best-effort basis (ADR-0004, 2026-06-24 amendment). It looks for the same kind and DID twice in
  one upload before it writes, because `COPY` would fail on the unique index. And a dataset row names the
  admin who imported it, so the ticket decides whether the export of a person's data (ADR-0032) shows it.

## References

- Spec 0008 (`docs/specs/0008-game-content-catalog-layer.md`)
- `docs/knowledge-base/lotro-companion-data-model.md`
- ADR-0002, ADR-0004, ADR-0007, ADR-0010, ADR-0011, ADR-0023, ADR-0024, ADR-0065, ADR-0078, ADR-0079
- `CLAUDE.md`: "An id that another system owns is never our primary key", "VO persistence mapping"
- Tickets #362, #363, #364, #365, #366, #367, #368, #369, #374, #375, #1421, #1425, #1822
