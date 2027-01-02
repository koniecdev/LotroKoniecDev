# ADR-0086: A catalog entry is an aggregate with its texts

**Status:** Accepted (amended 2026-12-29, #1895 and #366; 2026-12-30, #1966; 2026-12-31, #1974; 2027-01-02, #374)
**Date:** 2026-12-24
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-16 and 2026-12-24 on #363, of
2026-12-24 on #368 and #375, of 2026-12-26 and 2026-12-29 on #1895, and of 2027-01-02 on #374)
**Related:** spec 0008 (the catalog; this ADR amends its model, its key, its DID range, its re-import
rule and the type of a kind); ADR-0079 (how an aggregate loads its parts, amended for this ADR);
ADR-0007 (what is not an aggregate); ADR-0011 (COPY); ADR-0023; ADR-0043; tickets #362 (epic),
#363–#375, #1425, #1600

## Amendment (2027-01-02, #374): the name of an item is found at the import and stored under a role of its own

LOTRO Companion gives the name of an item only as plain words. Without a text for it, an item could show 100% with its
name still in English. The game keeps that name in the file of the item's description, always under the GossipId
228870261, so it can be found by a key and with no comparing of texts. The owner decided that the page of an item shows
it and that it counts (2027-01-02). The rule is in spec 0008, "The name of an item".

**The import stores it as the first slot of the item.** Everything the rule needs is in `items.xml`, and an import
replaces all items together (§2), so the stored answer cannot become old. That is why the reason against stored "other"
texts (amendment of 2026-12-29 for #1895) does not hold here: their keys come from our export, this key comes from
Companion's file and a fixed number. The entry is built once, after the whole file is read, because the rule compares
the names of all items of one game file.

**The role is `FoundName`, not `Name`.** Companion does not name this text, so without a live row nothing is missing.
With a role of its own every slot says that by itself. All three reads of stored slots leave such a slot out while it
has no live row: the entry, the counts of the list and the memberships of a translation.

**What it costs**

- A new read of stored slots can forget that condition, and the compiler does not notice. So it needs a test that
  compares its answer with the read of the entry, as for the "other" texts.
- A change of the rule, or of the word, needs a new import of the items.
- The answer of an upload counts a found name with no live row under `DanglingSlots`, although no page calls it
  missing. There are 10 today.

**Rejected**

- **Work the name out on every read**, like the "other" texts: the same result, with a second rule in the SQL of three
  reads and in the count after every approval.
- **Store it only when our export has the text:** when Companion's files come first, a new item would have no name
  until the next upload, and it could show 100% by mistake.
- **The role `Name` and a list of the kinds that find it:** every read would need that list, and the query for the
  "other" texts starts from all `Name` slots, which would be four times as many.
- **Show it as missing when the game has no such text:** the owner decided that such an item shows no name.

**A kind of the registry reads every value that starts with `key:`**, and its role is the name of the attribute. The
maps of quests and deeds list every place instead, because their roles need the place. For `items.xml` such a list would
refuse the real file: 331 of its values are plain words.

## Amendment (2026-12-31, #1974): the zone of an entry is worked out on every read, not stored

The catalog starts with the zones of the game and a few other groups (spec 0008, "The start page"). Nothing in the
files says which category is a zone, so five rules and about 200 lines of ours place each name.

**`CatalogCategoryPlaces` gives the places from the names alone.** It is a pure function in the Domain project. The
start page, the `zone` filter of the list and the notices of an import all ask it, over one small query of the
categories we have (about 1,500 rows).

**Why nothing is stored.** The place of a name depends on the other names. "Khûd Zagin" is a category of deeds, and
only the quests "Ikorbân Valley: Khûd Zagin" say which zone it is in. An import can replace the quests alone or the
deeds alone (§2), so a stored zone would be wrong after it, on rows that the import did not touch. And a new line of
ours works at once, with no new import and no backfill.

**The group is an enum in Primitives.** §7 keeps the kind out of every answer as an enum, because a stored kind can
be unknown after a rollback. A group is never stored, so that reason does not hold here. In Primitives, the domain and
the contracts share one copy, and a test checks that every value has a Polish name. The cost: a website that is older
than the API cannot read the answer when a new group is in it, for the seconds of a deploy. The page then shows its
error box, and the search and the links to the whole lists still work.

**What it costs**

- A new name of the game that no rule places stands in „Pozostałe” until somebody adds a line. The import names it.
- A new zone whose name already stands in another group goes to that group with no notice ("Umbar: X" to the
  instances). A false zone among the lands would be the worse mistake, and the game names festivals and instances with
  a colon too.

**Rejected**

- **The files of LOTRO Companion as the source.** `geoAreas.xml` lacks 18 of our 86 zones by name and has dungeons and
  PvP places in it. The map of a quest would put "Festival" into the Shire.
- **The group and the zone in columns, written by the import.** See "Why nothing is stored".
- **The percentiles of the levels in SQL** (`percentile_disc`). The percentiles of single categories cannot be joined
  into the one of a zone, and only our code knows which categories form one.
- **The finished page held in memory.** The query takes 4 to 80 ms on a quarter of a CPU, so there is nothing to save,
  and a held page would show old names after an import.
- **A list of all 86 zones by hand.** 26 of them have categories with a colon, so rule 3 finds them. The lines would
  help only a catalog that has deeds and no quests.

## Amendment (2026-12-29, #1895): the texts that an entry does not name are read, not stored

The Companion files do not name every text of a quest. The game keeps all texts of one quest in one file, and
almost a third of the texts in those files are not in the catalog. The owner decided that a quest or a deed
shows them too, after its named texts, and that they count in its progress (2026-12-26).

**One query holds the rule.** `CatalogEntryTexts.OthersIn` gives the live rows of an entry's own file that the
entry does not name. The own file is the file of the entry's `Name` text. "Does not name" compares both
numbers of the key, because four deeds name a text of another file. The read of an entry and the memberships of
a translation both use this query, and so does every later read that shows or counts the texts of an entry. In
an answer such a text has the role `Other`. The catalog never stores that word.

**Two statements for one entry.** §3 says that our ids change on every import. So the entry, its named texts
and their rows stay one statement. The other texts are a second one, and it looks up by the kind and the DID, so
an import in between cannot empty the group. When that import changed what the entry names, the read drops an
other text that the first statement already named, so no text shows twice. That one answer can still miss a text
that only the new version names. Nothing stores the answer.

**What it costs**

- A reader can forget the shared query, and nothing in the compiler stops it. So each new read of an entry's
  texts needs a test that compares its answer with the read of the entry.
- The group depends on the stored word `Name`. After a rename of that role the group is empty until the next
  import. A test pins the word.

**Rejected**

- **Store these texts as slots at the import.** No reader could forget them then. But the Companion files can be
  newer than our `exported.txt` (spec 0008). A new quest would have no other texts until the next upload, and it
  could show 100% by mistake.
- **A second shared query for all texts of an entry.** It would have one user today, and it does not carry the
  category that the stats need (owner decision of 2026-12-29).
- **The rule in each read.** The first plan had it twice, and the two copies already differed.
- **A column with the number of the own file.** It gives no new answer today. It can come later, filled from the
  `Name` slots, and then only this one query changes. It is cheapest to add while the tables are empty.
- **A view or raw SQL.** Fast and correct, but the rule would sit in SQL text, and the repo maps no view.
- **Both lists in one statement.** The database repeats every named text for every other text: 101 ms against
  3 ms for the biggest quest.

## Amendment (2026-12-29, #366): how an import writes

Three points were left to #366. This settles them.

**The write (§2).** An import runs in one transaction, in this order:

1. It locks the table of the import records with `LOCK TABLE … IN SHARE ROW EXCLUSIVE MODE`. Only the import
   writes that table, so nothing but another import waits. One lock covers all kinds, so two imports can
   never each wait for the other. A wait ends after 5 minutes, and the retrying strategy waits up to four times, so
   an import behind a lock that never opens fails after about 20 minutes.
2. On a second attempt after a lost connection, it asks whether its own import record is there. If it is, the
   first commit landed, and nothing is written again. The question comes after the lock, because only then has
   the first transaction surely ended.
3. It takes the time of the import. After the lock too: otherwise an import that waited would get an older time
   than the one it replaced, and the newest record is the current one.
4. For each kind of the upload it deletes the whole kind with one statement, inserts whole `CatalogEntry`
   aggregates through EF, at most 2,000 rows per save, and counts the texts that match a live row.
5. It runs `ANALYZE` on the entries and their texts (#1966, 2026-12-30).
6. It inserts the import record.

**`ANALYZE` is a part of the import.** PostgreSQL plans a query from statistics about each table, and it updates them
by itself only about a minute after a big change. In a trial on the real files, the list of quests was up to 10
times slower until then, and after an import that brought a new kind one request for the list failed after 124 s.
Inside the transaction, nobody ever reads the new rows without their statistics.

**A failed import runs `ANALYZE` once more, on the data that stayed.** Not all statistics wait for the commit. The
ones about the values appear with it, together with the rows. The number of rows in a table is written at once, and
a rollback does not take it back. So a failed import can leave its own number behind. In a trial, an import of one
quest and one deed failed at its last save. Then the list of 15,489 quests gave no answer in 32 s, and with the right
number it took 0.4 to 1.6 s. PostgreSQL repairs the number by itself in about a minute, but not when the failed
import wrote fewer than about 60 rows to a table.

This second `ANALYZE` is a best effort. If it fails too, the API logs a warning, and the caller still gets the error
of the import. When the database is gone or the process is killed at that moment, nothing repairs the number before
the next import.

The step takes a lock on both tables that stops no read and no write. It is held only from this step to the commit.
A running autovacuum gives way after about a second. A `VACUUM` that somebody runs by hand does not, and neither does
the one that PostgreSQL forces against transaction id wraparound. The import then waits, 5 minutes at most per try.
An index built with `CONCURRENTLY` on these tables during an import can end in a deadlock. PostgreSQL then stops one
of the two: the import, which runs again, or the index build, which fails and leaves an invalid index.

In trials at this size the step took 0.04 s on a PC and 0.3 s on a database held to a quarter of a CPU.

A database user that may not analyze a table gets only a warning, and the import still succeeds. Today the API uses
the same user as the migrations, and that user owns the tables.

**EF inserts the entries. There is no `COPY`.** The measurement that #1600 asks for, on the real files (15,489
quests and 5,535 deeds with 218,179 texts, one run each, both kinds replaced):

| Replace both kinds | Local database | Database held to a quarter of a CPU |
|---|---|---|
| delete + EF insert, 1,000 entries per save | 11.3 s | 32.5 s |
| delete + `COPY` | 3.5 s | 14.8 s |
| the import as built before #1966, so with no `ANALYZE`, 2,000 rows per save, 798,155 translation rows in the database | 12.7 s | 47.1 s |

`COPY` is two to three times faster, but it saves seconds once per game update, and the website's upload may take
5 minutes. For that it needs a writer and two column lists that follow the mapping by hand. ADR-0011 chose `COPY`
for about 790,000 rows, which is another size. A bigger group is not faster: 100, 250 and 1,000 entries per save
take the same time, and a bigger one takes more memory.

Memory, with the garbage collector and the two CPUs of the server: the process grew by at most 260 MB in one
import.

**Limits on an upload.** Only an admin sends one, but the files come from another project, and a very small zip can
hold a very big file. Before there was a limit, one record with 200,000 texts, in a zip of 40 KB, made the process
grow by 844 MB. So:

- a record has at most 1,000 texts (the largest real one has 163). `GET /catalog-entries/{kind}/{did}` shows all
  texts of an entry to everybody, so this limit protects that read too;
- a file has at most 500,000 rows, where an entry is one row and so is each of its texts (`quests.xml` has 196,897).
  All of them stay in memory until the import ends. A found name does not count, because the file does not hold it;
- a save has at most 2,000 rows. A number of entries is no limit, because an entry can have 1 or 1,000 texts;
- the files that are read have at most 128 MB together when they are unpacked (41 MB today, and 113 MB with the items
  of #374).

Two files at the limit of rows made the process grow by 214 to 450 MB. That depends on the size of the records and on
how much memory the process already held. A file with 4.4 million texts is refused in half a second.
Measured again for #374, which builds the entries of a file after the whole file is read: all three real files
together, the items included, made the process grow by about 325 MB, and the import took 81 s on a quarter of a CPU.
With the smallest records (250,000 entries with one text in each file) two files at the limit made it grow by 658 MB,
549 MB before #374, and three files by 920 MB.
An import that waits for another one already holds its files, so several uploads at once add up.

**These limits are for records and texts, not for every possible file.** A file that looks like nothing Companion
writes can still take more. We measured one element with 5 million attributes (1.4 GB, in a zip of 11 MB), one value
of 125 MB (768 MB, in a zip of 124 KB) and a huge category list (661 MB, in a zip of 18 MB). The list of files in the
zip has no limit either. We accept that: a check for each shape is code to keep, and there is always one shape more.
At worst the server runs out of memory while an admin imports, stops the API, and Docker starts it again. Simplicity
ranks above uptime (`docs/quality-attributes.md`).

**The saves of the entries leave no traces.** Npgsql writes the whole SQL text of a command into its trace, and one
import has 44 million characters of it. The collector takes a message of at most 4 MB, so it refused those messages,
together with the traces of every other request in them, and the process grew by up to 366 MB. So the import records
no trace for these saves. Its log line has the times, and its other commands are traced as before.

**The delete stays one statement.** Deleting through EF would load every entry first, and such a load fails on a
row that this release does not accept (see "Negative" below). The import is the only way to replace such a row, so
it must not have to load it. It is also faster (0.3 s, against 12 to 15 s and about 240 MB).

**The repositories (§1).** `ICatalogEntryRepository` and `ICompanionDatasetRepository` offer only what the import
needs. They do not extend `IRepository`, because that base offers two loads that this ADR forbids. The
architecture test for query handlers counts them as the write side all the same.

**The export of a person's data (§6)** lists the imports the person made, each with its id and time (ADR-0032). The
label stays out, like the glossary terms.

Not taken:

- **Catch the refused pair and try once more,** as the glossary's file upload does: it writes everything twice, and a
  third import can break the second try.
- **A lock on `CatalogEntries`:** it would also wait for the cleanup that PostgreSQL runs on that large table, or
  block it, for the whole import. The lock of `ANALYZE` does the same, but only at the end.
- **`ANALYZE` after the commit** (#1966): a failed import would then leave the statistics alone, and a failed
  `ANALYZE` would not fail the import. But the new rows would be there for a moment without their statistics, and a
  request in that moment can still fail.
- **An advisory lock:** the same effect, but its number says nothing to a reader.
- **Refuse a second import while one runs:** spec 0008 says the last commit wins.
- **A limit on the length of every trace attribute** (`OTEL_ATTRIBUTE_VALUE_LENGTH_LIMIT`): the collector then takes
  the messages, but the full texts stay in memory until they are sent (307 MB), and it cuts the SQL of every other
  query too.
- **`MaxCharactersInDocument` of the XML reader for the unpacked size:** it needs no setting, but it stops only after
  it read up to the limit, it limits each file and not the whole upload, and its message is not ours.

## Context

Spec 0008 adds a catalog over the flat translation rows: quests, deeds, items and more, each with the
texts that belong to it. The data comes from the files of the LOTRO Companion project. An admin
uploads them after a game update. An import replaces everything, and nobody edits an entry by hand.

**The catalog has rules.** The texts of one entry have an order that must not repeat. Only a record with
texts becomes an entry, and 86,327 of the 152,275 items have none. An import can have only one set of
counts for a kind.

**An import is big.** 15,499 quests have 183,238 texts.

**The check: is a DID unique?** The game gives each quest, deed and item an id number, the DID. The
owner asked for a check on the real data (2026-11-16). Counted: the 87 files directly in `lore/` of
`LotroCompanion/lotro-data` at `b843503d2f66153d7a20493a2e45c0e8b94f8556`, plus `items.xml` of
`LotroCompanion/lotro-items-db` at `be343c5ae17d455fa8c0bec74ab2a570fd5522a4`. Inside one file no DID
repeats. Across files 2,505 ids are in two lists: every bird and every consumable is also an item. So a
DID alone is not unique, and a kind and a DID together always name one entry. The counts per file are in
`docs/knowledge-base/lotro-companion-data-model.md` → "DID uniqueness and token coverage".

## Decision

### 1. A catalog entry is an aggregate with its texts, and an import record is a small one of its own

Both live in `TranslationSystem.Domain/Aggregates/` (owner decision, 2026-12-24).

- **`CatalogEntry`** owns its `CatalogTextSlot`s. `Create` takes the texts as a list and refuses an
  empty one. The position in that list is the order, so an order cannot repeat, and a slot cannot belong
  to another entry. `TextSlots` returns the texts in that order. It sorts them, because a database load
  has no order.
- **`CompanionDataset`** is the record of one import. Nobody can add to its counts after `Create`.
- **Value objects** hold every limit: the DID, the name, the category, the role and the label. Each text
  is cleaned first, by the same rule as a save of Polish (`UnsupportedCharacters`, ADR-0043), because
  PostgreSQL refuses U+0000. A name or a category goes onto one line, because a page shows it that way
  and a search has to find it that way. Then a blank or too long text is a `Result` failure. Through
  `COPY` it would be a database error, and the API would answer 500 instead of refusing the upload.
- **The mapping.** The DID, the name and the category map through a value converter, because their
  columns share an index with other columns (ADR-0079, amendment of 2026-12-24). A read goes through
  `Create` too, because the constructors are private.
- **No repository that loads.** Nothing loads an entry to change it. The amendment of 2026-12-29 adds two that
  only write.

### 2. An import replaces a whole kind

An import removes every entry of a kind and adds the new ones, in one transaction. A kind that the
upload does not hold keeps its data (spec 0008). The slots go away with their entry, through the cascade
on the foreign key.

Two imports of one kind must not run at the same time: the second would insert the pairs that the first
one just committed, and the unique index of §3 refuses that. Spec 0008 says the last commit wins, so
#366 makes the second import wait for the first.

How the import writes and deletes was left to #366, and the amendment of 2026-12-29 settles it. A bulk write and a
delete by kind go around the aggregate, so the house rule of #1600 asks for a measurement first.

### 3. Our own key. The DID is a column, unique together with the kind

- `CatalogEntries.Id` is a GUIDv7, and so are the keys of the slots and the datasets.
- The DID is an ordinary column with a unique index on `(Did, Kind)`. The DID comes first, so the same
  index also serves a lookup by DID alone.
- Our ids change on every import of a kind. So anything that must survive a re-import uses the kind and
  the DID, never `CatalogEntryId` (the owner's note of 2026-11-16 on #363). An address carries both:
  `/catalog/{kind}/{did}` and `GET /api/v1/catalog-entries/{kind}/{did}` (owner decision of 2026-12-24
  on #368).
- In four files the records with texts have no id of their own: `nationalities.xml`, `travelsMap.xml`,
  `pvp.xml` and `non_imbued_legacies.xml` (552 tokens). They are not kinds, and their texts stay in the
  normal translation list (owner decision of 2026-12-24 on #375). So `Did` is never NULL.

### 4. The accepted DID range is 1879048192 to 2147483647

That is `0x70000000 <= value <= int.MaxValue`. The ids we saw run from 0x70000001 to 0x7007811B, and a
high byte of 0x70 ends at 0x70FFFFFF (1895825407). The range is wider on purpose (owner decision,
2026-11-16). `CatalogEntryDid` is the one place that knows it. The database has no CHECK.

### 5. The counts of an import are one JSON column

`CompanionDatasets.PerKind` holds one object per kind: `Kind`, `Entries`, `Slots`, `MatchedSlots`,
`DanglingSlots`. It is the first JSON column in the translation system, by owner decision (2026-11-16),
and it fits: the counts are written once, no query asks for a part of them, and the list of kinds grows.

An import has at least one kind, a kind has at least one entry, and an entry has at least one text (spec
0008 refuses a file that breaks this). `DanglingSlots` is worked out from the other two, so the three
slot counts always add up. A kind can be there only once.

The property names are the keys of the stored JSON, so they are part of the schema. A rename follows the
rules of ADR-0023, like a column. The migration guard does not see such a rename, so a test pins the keys.

### 6. A slot points at a text by the game's key, with no foreign key

`CatalogTextSlots` holds `(FileId, GossipId)` with an index that is not unique. The row may be missing,
because the Companion files and our export can come from different game versions, and many entries may
share one text (spec 0008; ADR-0079 §2).

`CompanionDatasets.ImportedById` is a foreign key to the translator profile, with no navigation. The import
creates the profile itself before it writes this row, as every save does (INV-8.4), because the middleware
gives no guarantee. The key refuses to delete the profile, because an audit row keeps its author. An erased
account keeps its profile row (ADR-0065). The export of a person's data (ADR-0032) shows these rows, without the
label (amendment of 2026-12-29).

### 7. A role is text. A kind is an enum to write and text to read

Quests and deeds use a fixed list of roles from spec 0008. The other kinds use the name of the XML
attribute, and our own `FoundName` for a name that the import found. LOTRO Companion decides when a new name
appears, so an enum would need a change of ours each time.

The list of kinds is ours. A Companion file becomes a kind only when our code learns to read it. So the
domain uses the enum `CatalogKind`, and a misspelled kind does not compile. The database keeps the name
as text, such as `Quest`. The enum is in the Domain project, which the read models, the contracts and the
website do not reference.

The list of kinds grows, and a rollback moves only the code, not the data (ADR-0023). So a release can
meet a kind it does not know. The rules:

- Page and API reads keep the text: the read models, the query options and the answers. They never parse
  a stored kind, or one from an address, into the enum. The API uses `nameof(CatalogKind.Quest)` for a
  kind it knows. A kind from an address matches the stored kinds without regard to letter case.
- The website shows the Polish label of a kind it knows, and the raw text of any other (#369).
- The write context turns the stored text into the enum when it loads an entry or a dataset, so an
  unknown kind makes that load fail. See "Consequences".
- Renaming a member follows the rules of ADR-0023, like a column. The stored text is in
  `CatalogEntries.Kind` and in `CompanionDatasets.PerKind`, and the release before still looks for the old
  name. The migration guard does not see such a rename.

### 8. A name is never missing

`Name` is never NULL and never blank, and one refused record rejects the whole upload (spec 0008). So a
mapper gives a record with no name a fallback name, or leaves it out, before it builds the entry. 1,036
records with texts have no name. Every quest and every deed has one. The items with no name (14 in
this file, 10 in Update 50.3) are left out (#374): nobody would recognise them, and their texts stay in the translation
list.

In four files no record with texts has a name: emotes, houses, trait trees and legacies. To leave those
records out would drop the whole kind, against Q1 of spec 0008, so they need a fallback name (#375). In
`races.xml` the `name` is not a name but a text token, and the English name is in `legacyLabel`. The
domain cannot tell the two apart, so the mapper has to.

### 9. Never the word "entity" for the concept

The concept is **CatalogEntry**, in tables, types, error codes and routes (owner decision in spec 0008).
In this repo "entity" already names the base class of every part of an aggregate, so a second meaning
would only confuse.

## Consequences

### Positive

- An entry with no texts, two texts with one order, and a changed import record cannot be built.
- A change in the game's ids changes a column and an index of ours, never a key.
- Birds, consumables and items can all be imported, each as its own kind.
- The aggregate costs the import almost nothing: building all 15,499 quests with 183,238 made-up texts
  took 0.3 s on a busy PC, against about 3 s for the `COPY`.

### Negative / Accepted Trade-offs

- A load through the write context fails when a row holds a kind this release does not know, or a DID, a name
  or a category its rules refuse. So nothing may load entries or datasets there when they can hold one.
  Today nothing does, and a delete by kind loads nothing.
- Our ids change on every import, so nothing outside the catalog may store a `CatalogEntryId`. Nothing in
  the database stops a later table from doing it. This ADR and review do.
- Every access to `TextSlots` sorts again, so a caller reads it once per entry.
- Allowing a missing name later is not free. The migration guard flags the change, and the previous
  release cannot read a NULL name.
- The API can see the enum, so nothing in the compiler stops a query there from parsing a kind into it.

## Alternatives Considered

**A. Plain models in the Persistence project,** as spec 0008 first had it ("no behavior, no user
mutation"). Rejected. They allow a repeated order, an entry with no texts and a changed list of counts.
The save ledger lives there too, but it is plumbing, and the catalog is a concept of the product.

**B. The texts as value objects in an owned table.** Works, and needs no `AutoInclude`. Rejected. EF Core
10 gives an owned type no `ComplexProperty`, so the role would need a converter too, and the row's own id
would be hidden. The gain is one id type.

Rejected in one line each:

- **The DID as the key, or unique alone:** the data breaks it, and an outside id is never our key (#1425).
- **Birds and consumables as a part of their item:** an upload with only `birds.xml` could not replace its
  own kind.
- **The index on `(Kind, Did)`:** the same rule, but a lookup by DID alone needs one search per kind.
- **Stable ids, by updating what exists:** pays only when something stores an entry's id, and nothing does.
- **A key computed from the kind and the DID:** our key would depend on an outside id again.
- **The `Projections` project (ADR-0007):** it holds a cache built from our own rows.
- **A child table or fixed columns for the counts:** the owner chose JSON (§5).
- **The texts as JSON inside the entry:** the way back from a text to its entries (#368) needs an index.
- **A kind as a value object that holds text:** it accepts any word, so `Qest` would be a new kind.
- **The enum in the read models and the answers too:** each new kind would need two releases.
- **An `Unknown` enum value:** a value that must never be saved, and all unknown kinds would look the same.
- **A closed set of instances for the kind:** more code, and every other closed list we store is an enum.
- **The enum in Primitives:** the read models and the contracts could take it as a type too.
- **The kind and the DID as one value object:** the second index joins the kind with the category, the
  level and the name, so the column would need a second, hidden property.
- **Private raw fields, with the value objects worked out from them:** field names as text in the
  configuration, a new object on every access, and no typed filters.

## References

Spec 0008, `docs/knowledge-base/lotro-companion-data-model.md`, and in `CLAUDE.md` "An id that another
system owns is never our primary key", "VO persistence mapping" and "The domain model stays whole".
