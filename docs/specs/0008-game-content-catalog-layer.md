# Spec 0008: Game-content catalog — catalog entries as translation units (LOTRO Companion import)

- **Status:** Agreed (drafted and agreed same day — all five extracted decisions resolved by the user;
  naming amended same day: **CatalogEntry, never "entity"** — the term collides with DDD's Entity.
  Amended 2026-12-24: the catalog is a part of the domain model, ADR-0086. Amended 2026-12-25: two more
  quest roles, and when an import warns, #364, and a slot
  carries the whole item of the translation list, because a bulk approve needs the proposal and the time of
  the last change (ADR-0078), and memberships need a translator's login, #368. Amended 2026-12-28: where the
  lore texts of a deed stand, and how a category gets its name, #365. Amended 2026-12-29: an entry also shows
  and counts the texts of its own file that Companion does not name, #1895, and the list and its categories
  are for signed-in people only, with their order and their progress filter written out, #367. Amended
  2026-12-30: the progress filter and sort are made fast in #1968, before the first import on production, and the
  catalog page does not wait for the upload page, #369, how the page of one entry orders its texts and approves
  them, #370, and the upload page with warnings that a client can translate, #1952. Amended 2026-12-31: the catalog
  starts with the zones and the groups, the list filters by a zone, and an upload without the lists of the category
  names is refused, #1974. Amended 2027-01-01: „Panel” shows the sums of the start page, with no address of their own
  in the API, and every level range and group of that page has an address, #372. Amended 2027-01-02: the items are in
  the catalog, each with its name, which the import finds by its key, #374)
- **Date:** 2026-07-06
- **Author:** Artur Koniec (vision) — researched & structured by Claude
- **Ticket:** epic **#362** (M7-00) + #363–#375 (M7-01…M7-13), #1895 (M7-14), #1952 (M7-16), #1968
  (M7-18) and #1974 (M7-19), milestone "M7: Game-content catalog (LOTRO Companion)"; supersedes #30 (M2-08 — closed) and the quest-browser half of #38
  (M3-07 — re-scoped to glossary)
- **Related:** `docs/knowledge-base/lotro-companion-data-model.md` (the empirical foundation —
  read it first), spec 0001 (update lifecycle — untouched by this spec), ADR-0002 (bounded
  contexts), ADR-0007 (projections are not aggregates), **ADR-0086** (a catalog
  entry is an aggregate with its texts; keys, DID range, tables), ADR-0011 + spec 0006 (COPY/streaming
  import idiom), ADR-0021 (artifact rebuild — explicitly NOT triggered here), ADR-0023
  (forward-only migrations)

## Business context

The TMS holds ~792k flat translation rows keyed `(FileId, GossipId)` — spec 0001 §Identity is
explicit that the DAT is "one undifferentiated bag of texts" with no category or grouping. A
translator therefore cannot work the way translation actually happens: pick *a quest*, translate
its name, description, objectives, dialogs and progress texts as one coherent unit, and move to
the next. Both prior-art projects solved this the same way — LOTRO Companion (and the Russian
platform built on its data) organizes game texts per game object. Companion's published XML
preserves our exact row identity as literal `key:<FileId>:<GossipId>` tokens on the
translatable fields it writes, with semantic roles derivable from XML structure — a **deterministic,
zero-heuristic join** (verified in code, in their published data, and against our live 48.7
export; see the knowledge-base doc). This spec imports that structure as a **catalog** over the
flat rows.

## Goal

A translator can browse the game-content catalog (quests, deeds, …), see
per-entry and per-category translation progress, open one entry, and translate/approve **all of
its texts as a unit**, also the ones that Companion does not name (#1895) — while the flat
`/translations` list keeps serving search and the rows no
catalog entry covers.

## Ubiquitous language

| Term | Meaning |
|---|---|
| **CatalogEntry** | One game object a player recognizes: a quest, deed, item, NPC, skill, trait, title, emote, faction, … Its row has our own key. The game's **DID** (`1879xxxxxx`, an int) is an ordinary column, unique together with the kind (ADR-0086). An aggregate that owns its text slots: it has at least one, and their order never repeats. It comes from an import, and nobody edits it. **Named deliberately: not "entity"** (collides with DDD's Entity). |
| **Kind** | The entry's type. The domain uses the enum `CatalogKind`, the database keeps the name as text, and every page and API read keeps the text (ADR-0086 §7). **Every Companion lore file that carries `key:` tokens is a kind** (decided Q1), except the four files whose records have no id of their own (decided 2026-12-24); quests + deeds ship first, the rest follow via the harvester registry within the same epic. |
| **TextSlot** | One translatable position within an entry: `(Role, ObjectiveIndex?, SortOrder)` → `(FileId, GossipId)`. The join to the Translation row is **logical by key**, never an FK — the row may not exist (dangling). The list of slots in an answer also holds the entry's **other texts**, which are not stored slots. |
| **Other text** | A live row in the own text file of a quest or a deed that the entry does not name (#1895). The own file is the file of its `Name` text: the game keeps all texts of one quest together in one file. An entry of another kind has no other texts, and neither has an entry with no `Name` text. They are worked out on every read and never stored. |
| **Found name** | The text that holds the name of an item (#374). Companion gives the name only as plain words, so the import finds the text by its key and stores it as the first slot, with the role `FoundName` ("The name of an item" below). Companion does not name it, so without a live row it is not missing: no page shows it or counts it. |
| **Role** | The slot's semantic function. **Curated taxonomy for quests/deeds** (derived from XML structure): `Name`, `Description`, `Bestowal`, `Objective`, `ObjectiveDialog`, `ObjectiveProgress`, `Billboard`, `EndDialog` (the line said when the player leaves the instance), `CompletionComment` (what an NPC says about the finished quest), `LoreInfo` (only in deeds: the story text of an objective, on the objective itself or on an element inside it, such as one page of a book); **attribute-derived for registry kinds** (e.g. `title`; items have `description`, `pluralName`, `descriptionOverride` for the text of a stat, and `label` for the text of a special effect). Our own words start with a capital letter and the names of attributes with a small one. Stored as a bounded string. A text inside an objective carries the number of that objective. A progress text can stand outside all of them, for a condition that fails the whole quest, and then it has no number. A lore text there is read the same way, but no deed has one today. An answer has one more role, `Other`, for the entry's other texts. The catalog never stores it. |
| **Zone** | A land of the game, such as Moria. It is no row of ours: we work it out on every read from the names of the categories ("The start page" below). It joins its quests and its deeds, and it can have **parts**, such as "The Great Delving". |
| **Group** | Where a category stands on the start page: „Krainy” for the zones, or one of nine others, such as „Fabuła”. |
| **Harvester registry** | Code-side (static) per-file config for the long-tail kinds: file name → kind, record element, id/name/category attributes, category list, the number that means no category, and the key of the name when the file has none. One registry row, one line in the `CatalogKind` enum and one fixture per kind — no per-kind parser code. That holds for a file with the shape of `items.xml`: one record element, a name and a category list (#374). A file with several record elements, no names or no categories needs more (#375). |
| **Companion dataset** | One uploaded snapshot of LOTRO Companion's `lore/*.xml` files (e.g. "Update 48.5"). Replace-per-kind on import; carries a freeform label + import stats. |
| **Dangling slot** | A slot whose `(FileId, GossipId)` matches no live Translation row (version skew or our soft-removal). Kept, counted, hidden from progress denominators. A found name with no live row is counted only in the answer of an upload. |
| **Membership** | The reverse view: the catalog entries (+roles) a given translation row belongs to, as a named text or as an other text. One row can belong to many entries; most rows belong to none ("uncategorized"). |
| **Entry progress** | Per-entry counters over its non-dangling slots and its other texts: `Total / Approved / Draft / NeedsReview / Untranslated`. "Complete" = all Approved. A slot whose row is `NothingToTranslate` (#1421) is in no counter, `Total` included, as in every other progress number. |

## In scope

- **The catalog model** (new tables, additive migration): `CatalogEntries` (own Id PK, Did, Kind,
  Name, Category?, Level?; unique on Did + Kind) + `CatalogTextSlots` (own Id PK, EntryId, Role,
  ObjectiveIndex?, SortOrder, FileId, GossipId) + `CompanionDatasets` (own Id PK; import audit: label,
  counts per kind as JSON, ImportedAt, ImportedById).
  Two aggregates in the Domain project: `CatalogEntry` with its text slots, and `CompanionDataset`
  (owner decision of 2026-12-24, ADR-0086).
- **Import slice** `POST /api/v1/catalog-entries/import` (Admin): multipart **zip** upload
  containing any subset of Companion's `lore/*.xml` files, each with the two files of its category list
  (`enums/*.xml` and `labels/en/enum-*.xml`, required since #1974). Streaming parse (`XmlReader`), all-or-nothing
  **replace per imported kind** in one transaction, summary with dangling/matched counts per kind. EF writes
  the entries in groups of at most 2,000 rows. There is no `COPY`: #366 measured both, and the time it saves is
  no bottleneck (ADR-0086, amendment of 2026-12-29).
- **Two-tier parsing (decided Q1 — "everything with tokens"):** tier 1 = curated mappers for
  `quests.xml` and `deeds.xml` (rich role taxonomy, objective structure); tier 2 = the
  **harvester registry** for every other token-bearing lore file (items, NPCs, skills, traits,
  titles, emotes, factions, effects, sets, …): entry = the registry's
  record element (DID + inline name), slots = the `key:` token attributes of the record and of the
  elements inside it, with attribute-derived roles. In consumables, relics, traitTrees and legacies no
  record has a token of its own (the table in `docs/knowledge-base/lotro-companion-data-model.md`).
  Files with no tokens (e.g. `geoAreas.xml` — inline names) are not kinds, and neither are the four
  files whose records have no id of their own.
- **Read surface** (for signed-in people, #1955):
  `GET /api/v1/catalog-entries` (kind/zone/category/search/progress filters, paged, per-entry progress
  counters), `GET /api/v1/catalog-entries/{kind}/{did}` (ordered slots joined to translation rows, then the other
  texts of the entry's own file),
  `GET /api/v1/catalog-entries/categories` (the start page: the groups and the zones with their numbers, #1974, which
  „Panel” adds up, #372). Entry **memberships are on `GET /api/v1/translations/{id}`**, which needs a translator's
  login, as before the catalog.
- **Frontend (Blazor SSR, purity-gated):** catalog browser page (`/catalog` — the start page with the zones and the
  groups, #1974, and behind it the list, with a kind dropdown and not tabs: the kind list is registry-sized), catalog
  entry page (`/catalog/{kind}/{did}`: slots in their order under a heading per step, with a role label and status
  badges, links into the existing editor, **entry-scoped bulk approve** posting to the existing bulk endpoint), editor
  gains catalog context (breadcrumb + prev/next slot + "next untranslated in this entry"), and „Panel” (`/dashboard`)
  gains the progress of each level range and group (#372).
- **Attribution (decided Q4):** a visible credit in the frontend footer/about — "catalog
  structure data: LOTRO Companion" with a link; reaching out to the maintainer (Discord/forum) is
  an epic-level human checklist item for Artur, not a code ticket.
- **Tests:** golden Companion XML fixtures (trimmed real quests/deeds incl. an argful text and a
  multi-objective quest), parser unit tests, import/list/detail/membership integration tests
  against real PostgreSQL, one E2E browser scenario (import → browse → translate a quest
  atomically → bulk approve → artifact contains the rows).

**Known gaps of „Zaznacz gotowe” (#370, found by the plan's check, not a decision of the user):**

- Two rare cases have no mark, so the button ticks them although their Polish was written for an older English: a
  correction left waiting after the old text was approved again or an older one was put back, and a save from an
  editor page opened before an import. The translation list marks them no better (#1906).
- No action of an admin takes an approved text out of the game, so a wrong press can publish a text for good when the
  row had no approved version before. A row that had one gets it back from its history (spec 0014). Only an import
  takes a text out, when the English changed or disappeared.
- One form can approve at most 511 texts, because a form takes 1,024 fields. With more, the admin gets the bad
  request page. The longest quest has 243 texts, and an item has at most 13 (#374).

**Known gap of the items (#374, counted on Update 50.4, not a decision of the user):** 2,695 items have 3,584 more texts
in their game files that Companion does not name, 2,779 of them with letters. The catalog does not show them, so such an
item can stand at 100% with some English left. They stay in the normal translation list.

## Out of scope

- **Finding a name by comparing texts.** Quests and deeds emit `rawName` (`key:T:K`). Some kinds (observed: items) give
  the name only as an inline string, with no `(FileId, GossipId)`. There is **no text-matching fallback** (join on keys,
  never text). For items a source with a key was found, so their name is in the catalog (owner decision of 2027-01-02,
  #374). Each kind of #375 is checked for the same.
- **Auto-fetch from the `lotro-data` GitHub repo** — decided (Q2): the epic ships
  admin-uploads-a-zip, same trust and offline model as `exported.txt`. A "fetch latest from
  GitHub" button is a named fast-follow after the epic.
- **Wiki features** — rewards, prerequisites, quest chains/arcs, maps, icons, NPC pages.
  We import *text structure*, not the game encyclopedia.
- **Glossary** (#31) — unchanged, separate backlog item. The old #38 bundled it; this spec
  supersedes only the quest-browser half of #38.
- **`labels/pl` reverse export to Companion** — strategically sweet (their RU/ES precedent shows
  the mechanism), explicitly post-MVP; noted in the knowledge-base doc.
- **Per-game-version catalog history** — one current dataset, replace-per-kind; no snapshots
  (anti-bloat, mirrors spec 0001 §Storage).
- **No change** to the `||` contract, the patcher, the import/diff of `exported.txt`, statuses,
  approve/upsert semantics, or the distribution artifact. The catalog is a **lens**: it never
  mutates translations. Catalog import does **not** trigger an artifact rebuild (ADR-0021's
  triggers are unchanged — the distributed set is untouched).

## Business rules & edge cases

### Import & dataset lifecycle

- Upload is a zip; the importer locates known file names at any depth (`quests.xml`, `deeds.xml`,
  every registered harvester file, enum/category files), without regard to letter case. One exception: a data
  file under a folder named `labels` is a translated copy, such as `labels/de/quests.xml`, so it is neither
  read nor a duplicate. A category file has to match the whole end of its path, because
  `enum-QuestCategory.xml` is there once for each language. Unknown zip entries are ignored. The same known
  file twice → 422, because nothing says which one to read. A zip
  containing **no** known token-bearing file → 422 (nothing to import). Present kinds are
  imported; absent kinds keep their current data (**replace-per-kind**, so a quests+deeds-only
  zip never wipes items and vice versa).
- All-or-nothing: each of these rejects the whole upload (422, ProblemDetails with collected errors capped
  like the text import), and there are no partial datasets:
  - any XML parse failure;
  - a known text place of a quest or a deed whose value is neither blank nor a well-formed token
    (`key:<int>:<long>`, ASCII digits only). A blank value means that the game has no text there. In a registry kind a
    value that does not start with `key:` is no text and refuses nothing, because 331 values in `items.xml` are "-" or
    a note of the game's developers. A value that starts with `key:` and is broken refuses the upload there too;
  - an objective with no readable number, or a level that is not a number;
  - a DID that is missing or outside 1879048192 to 2147483647 (ADR-0086);
  - a name longer than 256 characters or a category longer than 100. The English name of a category counts
    too, when a code of its list uses it. An error in a category file names that file, because a category
    needs two files;
  - an element whose path inside its record is longer than 200 characters (the longest real one has 75);
  - an element more than 128 levels deep (the deepest real one is on level 7);
  - a record with more than 1,000 texts (the largest real one has 163);
  - a file with more than 500,000 entries and texts together (`quests.xml` has 196,897);
  - the same DID in two entries of one file;
  - a file that is not a zip, or a zip whose files cannot be unpacked;
  - a kind whose category list lacks one or both of its files (#1974);
  - files that have more than 128 MB together when they are unpacked. Only the files we read count (113 MB in
    Update 50.3, 73 MB of them `items.xml`).
- The answer to a refused upload names the number of errors and shows the first 10, from all files together,
  each with its file, its line and its DID. A message is cut at 300 characters, because it can repeat a value
  of the file.
- Re-upload of the same zip gives the same data with new row ids, so nothing outside the catalog
  stores a `CatalogEntryId` (ADR-0086). Concurrent import requests: the last commit wins; imports are
  admin-only and rare (per game update). The unique index on Did + Kind refuses the second of two
  imports of one kind that run at the same time, so the import makes the second one wait (ADR-0086 §2).
  One lock covers all kinds, so an import of deeds waits for one of quests too.
- Unknown *attributes/elements inside known files* are skipped silently (their schema evolves —
  e.g. new reward types must not break us). In quests and deeds only the whitelisted role-bearing
  attributes are read. One thing is not silent: a token in an attribute that is not on that list gives a
  warning, one per place with a count (at most 100 places), because the catalog would lose its role and its
  place without a trace. A text of the entry's own file still shows, as an other text. A text of another file
  would be lost completely. A registry kind reads a token in every attribute of the record and of the elements inside
  it, so a new attribute needs no change of ours. If one attribute lost its tokens one day, the only sign would be a
  lower number of texts in the answer of the upload.
  `questArc` gives none: it names a story line, not a text of the quest, and arcs are out of scope (#386).
  A file yielding **zero** entries is treated as malformed (422), not as "delete all". This is about files
  with records, such as quests and deeds. A category file is not one of them: when both files of a category
  list are there but give no names, the codes stay and the import warns.
- Only a record with texts becomes an entry. A record with none is skipped, and so is a quest, a deed or an item
  with no name. Each of the two reasons gives one warning with a count. The order of the texts in the
  file is the order of the slots, and the name of an item stands before them.
- Entry fields: `Name` = inline English `name=` attribute (display convenience; its *translation*
  lives in the `Name` slot via `rawName`'s token, or in the found name of an item). `Name` is never blank; ADR-0086
  says what a mapper does with a record that has no name. `Category` = the English label of its code, or the code as text when the list
  gives it no name. Quests and deeds have a list each
  (`QuestCategory`, `DeedCategory`), and the same number means different things in them: 9 is "Hoarhallow"
  for quests and "Class" for deeds. So each kind names its list (owner decision on #365, 2026-12-28), and a
  category name comes only from that list. A list needs both of its files, `enums/<list>.xml` and
  `labels/en/enum-<list>.xml`. When a kind in the zip lacks one of them, the whole upload is refused (422), and the
  answer names every missing file of every kind (owner decision of 2026-12-31, #1974): without the names every row of
  the start page would be a number. A zip with only the deeds needs only the list of the deeds. A code that the list
  gives no name keeps its number, and the import gives one warning with a count. The category of an item is its
  item class (`class=`, with the list `ItemClass`), such as "Armour: Head". Class 0 has no name in that list, so it
  means no category, and only for items: in other lists 0 is a real category. `Level` = `level=` when
  present, for an item the level of the item and not the level a character needs. Two values are codes, not levels:
  `-1` means the level of the character and `-2` the level of the skirmish (`ChallengeLevel` in LOTRO Companion). 2,280 of 15,489 quests carry one (Update 50.3), so a sort
  and a page must not treat them as low levels.
- **Two notices about the start page** (#1974). One names the categories that no rule places, so somebody can add
  their lines. It leaves out a bare number, which has the warning above. The other one names the zones that the
  catalog did not have before this import. A catalog that had no zone at all gives none, or it would list every one.
  Both name only what the uploaded files bring, and both stand under the data file that brought it. Both are about
  quests and deeds only: an item class such as "Armour: Head" would read as the zone "Armour".
- The dataset row records: freeform label (admin-entered, e.g. "24.9 / U48.5"), counts
  (entries, slots, matched, dangling, per kind), `ImportedAt`, `ImportedById`. History appends;
  the newest row is "current" (display-only metadata — slots/entries themselves are the truth).
- **No GameVersion coupling.** Companion data lags or leads our export by design (their 48.5/48.8
  vs our 48.7 — both observed). Version skew materializes as dangling slots, which is normal
  operation, not an error. The dangling fraction in the summary is the admin's health signal.

### The join & the lens invariant

- Slot → row join is **by `(FileId, GossipId)`** against the existing unique index — never by
  text (their argument rendering differs: `${PLAYER}` vs `<--DO_NOT_TOUCH!-->`), never by FK.
- Dangling slots (no live row, or the row is soft-removed `RemovedInVersion != null`): rendered
  greyed-out in the entry view, **excluded from progress denominators**, counted in the import
  summary and the entry payload (`MissingSlots`).
- **The other texts** of a quest or a deed (#1895) come after its named texts, in the order of their
  `GossipId`, with no objective number: we do not know where the game shows them. The entry names a row only
  when both numbers match, because four deeds name a text of another file. A row that an import removed is
  not an other text, and it is not dangling either, because nobody names it. Two entries can share one file
  (three pairs today), and then each one shows here the texts that only the other one names. An entry's own
  `Name` text says which file is its own, also when that text has no live row.
- **The name of an item** (owner decision of 2027-01-02, #374). The game keeps it in the same file as the item's
  description, always under the GossipId 228870261. The import stores it as the first slot of the item, with the role
  `FoundName`:
  - an item with no description takes the file of its first text. No item has texts in two files;
  - an item whose record already names that text gets no second one. No item does that today;
  - the name is used only when all items of that file have one name. The names are compared with each other, never with
    a text of the game. In a file with different names no item gets one;
  - while that text has no live row, no page shows the slot, and it counts neither in the total nor in `MissingSlots`.
    When an export brings the text, the name shows with no new catalog import. The editor does not lead from a removed
    name text to the item either;
  - items that share the file and the name share the text, so one approval counts for all of them (at most 41).

  Of the 65,886 items of Update 50.3, 65,565 show a name, 311 stand in a file with different names, and for 10 the file
  has no such text. In five items the game's own name differs from Companion's word, and the game's one is shown.
- One row may appear in many entries (shared strings) — memberships are a list. Rows with no
  membership remain exactly where they are today: the flat list. **Nothing about the flat
  workflow regresses.**
- The layer never writes to `Translations`. Upsert/approve/bulk-approve flows are reused as-is
  (entry bulk approve posts each row's id, its proposal and its last change time to the existing endpoint
  (ADR-0078), all three from the slot's `Translation`. The endpoint takes at most 100 ids, and
  82 quests and 3 deeds have more texts than that (Update 50.3, at most 243), so the frontend loader posts in
  batches — no endpoint change).

### The start page: zones and groups (#1974)

- **`/catalog` starts with the zones and the groups, not with a list.** Each zone stands there once, with its quests
  and its deeds: the level, the number of entries and the share of approved texts, with a bar for each kind. The
  links „Wszystkie zadania”, „Wszystkie czyny” and „Wszystkie przedmioty” open the whole lists.
- **We keep the groups in code** (`CatalogCategoryLines`), because no data says which name is a zone. The first rule
  that fits decides, and it reads the name only:
  1. a line by hand for this name, such as the deeds "Southern Mirkwood", which belong to Mirkwood;
  2. a known beginning of a group that is no zone, such as `Epic - ` or `Mission`. The text before a colon is such a
     beginning too, when that text alone stands in such a group: "Harvest Festival: X" goes to „Festyny”;
  3. a name with ": " is a part of the zone before the colon, also when nobody knows this zone yet;
  4. the name of a zone, or of a part that only one zone has, belongs to that zone;
  5. everything else stands in „Pozostałe”.
- **Names are compared without accents, letter case and "The" at the start.** The page shows the game's own spelling
  of a zone, and the one of our line only where no category has the zone's name before a colon.
- **A category that has only a number has a row for each kind**, because the same number is another category for quests
  than for deeds (INV-13.11).
- **A place is worked out on every read and never stored** (ADR-0086). It depends on the names of the other kind too,
  and an import can replace one kind alone.
- **Levels** come from the quests of a row, and from its deeds only when it has no quest. A level below 1 is a code and
  does not count. The page shows the 10th to the 90th percentile, because a few entries far from the rest would make
  Trollshaws 35 to 65 and not 35 to 39.
- **The order of the zones:** by level range (up to 50, 65, 95, 105, 129, 139, and the rest), which the median level
  gives. Inside a range by the median and then by the name, and a zone with only deeds last. A zone with no level
  stands after all ranges. The parts of a zone go the same way.
- **„Fabuła” goes by volume and book**: the prologue, the books by their number, then the rest of that volume, then
  the next volume. The other stories stand after them. The other groups go by name.
- **A zone opens** when its quests or its deeds are in more than one category. Otherwise its parts would only repeat
  its own numbers.
- **The start page shows quests and deeds only.** Another kind (#374, #375) gets its own link to its whole list, and
  the list's kind dropdown has it.
- **The address decides.** `/catalog` with no option of the list, or with blank ones, is the start page. Any option
  opens the list, also one that cannot be read, so every old link still works. The list always writes its kind into
  its addresses.
- **On the list the chosen zone or category stands in the form** as „Shire · zmień”, and the link leads back to the
  start page. The other filters keep it. „Wyczyść” clears them and keeps the kind and the chosen name. After a change
  of the kind, a name that the other kind lacks gives an empty list.
- **A kind that is not on the start page has its categories in its own list** (#374). Each category in the table links
  to the list of that category, and „zmień” leads from there back to the whole list of the kind. On the whole list there
  is no „zmień”.
- **The search box** looks for quests by name on Enter. A small script also hides the names that do not match while
  the reader types; without it every name stays there. It also finds a part by its whole name, as the list writes it
  ("Moria: The Great Delving"), and it closes again only the zones and groups that it opened itself.
- The progress is the held count of the list's filter (ADR-0021), so it can be a few seconds behind an approval. After
  an import a new name shows its entries and no bar until the next count.
- **Every level range and every group has an address** (#372), such as `/catalog#range-UpTo50` and
  `/catalog#group-Story`. It is made from the key of the API and not from the Polish name: Blazor's script looks for
  the text after `#` as it stands in the address, where a Polish letter is encoded. The address of a closed group
  leads to its header, and the reader opens it with one click.

### „Panel”: the sums of the start page (#372)

- **„Postęp w katalogu” stands under „Postęp zatwierdzania”**: one row for each level range of the zones, then one for
  each other group, with the names and the order of the start page. A row has a bar and a per cent of approved texts,
  and one number for its quests and deeds together. A click opens the start page at the place of that row.
- **That click loads the whole page**, not only its content as Blazor does by itself. So the next Tab goes on from the
  place of the row and not from the top, and the place survives a website session that ended meanwhile. Only a sign-in
  with the password loses it: then the start page opens at its top.
- **The website adds up the numbers of the start page.** It adds the entries and the texts, never the per cents, and
  only the top rows, because the numbers of a zone already hold its parts. The per cent follows the rule of the
  catalog's bars: never 0 when one text is approved, and never 100 when one is missing. The one number for the whole
  game above it still rounds in the usual way.
- **With an empty catalog the section is not there.** When the numbers do not load, one sentence says so and the rest
  of „Panel” stays. A row that nobody counted yet has its number and no bar.
- **The four numbers at the top never wait for it.** The section loads after them, and nothing stands in its place
  until then, because a line that says "loading" would vanish on an empty catalog. When the four numbers themselves
  fail, „Panel” shows only that error.

### Browsing & progress

- Catalog list default sort: `Category, Level, Name` with `Did` tiebreaker (total order — the
  AUDIT-EF-03 lesson); sortable by name/level/category/progress; offset pagination mirroring
  `ListTranslations` (`PageSize` clamp 1..100). The keys a caller names go first, and the default ones stay
  behind them.
- **The level codes and a missing level are one group after the real levels**, in both directions. The next
  keys order it, so inside a category it goes by name (#367). An entry with no category comes after every
  category in the same way.
- `progress` sorts by Approved / total. An entry with no text to translate counts as 0.
- Filters: `kind` (single-select dropdown, default `Quest` — the kind list is registry-sized, so no tabs), `category`
  (the whole name), `zone` (the name of a zone, which can have up to 12 categories of quests; it matches as the names
  above do, and an unknown one gives an empty list, #1974), `search` (entry **name**, trigram ILIKE), `progress`
  (`Untouched | InProgress | Complete`). An unknown kind gives an empty list, because kinds are data.
- **`progress` counts Approved only**, like the bar: `Untouched` = none approved, also when drafts wait,
  `InProgress` = some but not all, `Complete` = all. An entry with no text to translate is in none of the
  three. 3 of 5,535 deeds are like that, and no quest (measured 2026-12-29, Update 50.3).
- **Progress bar = Approved / total live slots (decided Q3)** — "done" means shippable in the
  distributed artifact. Draft and NeedsReview appear as secondary counters, never in the bar.
  The other texts of an entry count here like its named ones (#1895).
- Progress counters are computed on read, and every one of them counts the other texts too, from the one shared query
  `CatalogEntryTexts.OthersIn` (ADR-0086). Every page counts only its own entries, so its cost is bounded by page size
  × slots/entry. **A `progress` filter or sort, and the start page (#1974), read counts that the API holds in memory**
  (#1968, ADR-0021). They are counted again in the background after an approval, a text import, a catalog import and a
  start, never after a save. So the filter can be a few seconds behind an approval, and an entry can stand under
  `InProgress` for a moment with a full bar. A new entry is in none of the three filters until the first count after
  its import. „Panel” (#372) adds up the numbers of the start page, so it is as far behind.
- Only signed-in people browse the catalog (Q5 as replaced below). A link appears only for a caller who may
  follow it (ADR-0040).

### Editor integration

- **`?entry=<kind>/<did>` opens the editor from a catalog entry** (#371). Under the page head the editor shows
  „Katalog → Zadanie: The Bird and Baby → Krok 1: Dialog” and three links: previous text, next text and next
  untranslated text of this entry, in the order of the entry's page. A link with no text to open is greyed. The
  way back leads to the entry's page.
- **A stop** is a text the caller may save (its `upsert` link). A text that the entry uses twice is one stop, at
  its first place, or a walk from the second one would never end. A text with nothing to translate is no stop, but it
  keeps its place in the quest, although the page folds it at its end: an import can leave the open text with nothing
  to translate, and the walk goes on from there. "Next untranslated" looks after this text first
  and then from the start. The links drop a typed text without a warning, as „← Wróć do listy” does (#1585).
- **„Zapisz i następny” and „Następny” go on inside the entry.** After the last text they open the entry's page
  with „Tłumaczenie zapisano. To był ostatni tekst tego zadania.”, or only the second sentence when nothing was
  saved. The other rules of these buttons are in spec 0018. The head links stand next to the „Następny” button that
  the owner chose on #1585, because this spec asks for them; that ruling was about the translation list.
- **The state of the catalog list goes along** (#371): category, zone, search, progress, sort, page and page size stay in
  the address from the list to the entry, to the editor and back, under the names the list itself uses. `entry`
  says that they belong to the catalog; without it, `search`, `page` and `pageSize` are the translation list's.
- When the entry cannot be read, the place stays on the page and a notice stands instead of the links. A press of a
  button that goes on then says that the next text did not open. So does a press after an import took the text out of
  the entry, and one whose session ended meanwhile. A text is never called the last one when the entry was not read
  or no longer has it.
- When an import dropped the whole entry before its page could open after a save, the page still says that the text was
  saved, next to the reason why the entry did not load.
- An `entry` that is not a kind of letters and digits, one `/` and a number counts as absent. An entry that does
  not use the text gives only the way back.
- **The panel „W katalogu”** lists every place of the text: kind, name, role and step, one line per entry, with a
  link to the entry's page. With `?entry=` it shows only when the text has more places than the one the page
  already names. Without the param, this panel is the only thing the editor has more than before. One text can stand in
  171 items, so the panel shows the first 10 entries and folds the rest under „Pokaż pozostałe (N)” (#374).

## Contract

- **Kinds:** `Kind` is plain text in every request and answer, never the `CatalogKind` enum. A client
  shows a kind it does not know as its raw text (ADR-0086 §7).
- **Import:** `POST /api/v1/catalog-entries/import` — multipart zip + form field `datasetLabel`
  (Admin; `DisableAntiforgery` like the text import; size cap via settings, default 256 MB
  compressed, because a zip of the whole `lotro-data` repo has 110 MB). Response `CatalogImportSummary {
  DatasetLabel, PerKind: [{ Kind, Entries, Slots, MatchedSlots, DanglingSlots }], Warnings: [{ Code, Message,
  File, Count?, FirstDid?, Details }] }`. It counts the stored texts: the ones the files name and the found names. A
  found name with no live row is in `DanglingSlots`, although no page calls it missing (10 items today). A warning
  carries its data and not only an English sentence, because the website shows every one of them in Polish (#1952). ADR-0044 §4 took no such fields for the
  errors of the text import, whose English stands in a drawer under a Polish headline. Errors: 400 no file, or a missing, blank or too long
  label / 401 / 403 / 413 over the size cap / 422 malformed-or-empty (ProblemDetails). The service document
  carries the link, rel `catalog-import`, for an admin.
- **List:** `GET /api/v1/catalog-entries?kind=Quest&category=&zone=&search=&progress=&sort=&page=&pageSize=`
  → `PaginationResponse<CatalogEntryListItemResponse>` where the item =
  `{ Did, Kind, Name, Category, Level, Progress { TotalSlots, Approved, Draft, NeedsReview,
  Untranslated, MissingSlots } }` + HATEOAS links: `self` on each item, and the page links. `Progress` is the one
  of the detail, other texts included. 400 for an unknown `progress`, 401 with no token, 403 for a service token.
- **Detail:** `GET /api/v1/catalog-entries/{kind}/{did:int}` → `CatalogEntryDetailResponse { Did, Kind,
  Name, Category, Level, Progress, Slots: [ { SortOrder, Role, ObjectiveIndex?, FileId, GossipId,
  Translation?: TranslationListItemResponse } ] }` (`Translation: null` = dangling). `Translation` is the
  item the translation list returns for the same row to the same caller, links included, with `Place: null`.
  The entry has `self`, and `bulk-approve` for an admin. 401 with no token, 403 for a service token, 404
  when no entry has this kind and DID. The other texts stand at the end of `Slots` with the role `Other`, no
  `ObjectiveIndex` and a `SortOrder` that goes on, so a client needs no second list.
- **Progress** counts slots, the `Other` ones too, so a row that two slots of one entry share counts twice.
  `TotalSlots` is the sum of the four status counters. It can be 0, for example when every live row of the entry has nothing to
  translate.
- **Categories:** `GET /api/v1/catalog-entries/categories` → `{ Items: [{ Group, Rows: [{ Name, LevelRange?,
  LowestLevel?, HighestLevel?, Kinds: [{ Kind, Category?, Entries, Approved, TotalSlots }], Parts: [row] }] }] }`, the
  start page in its order, for the same callers as the list. `Group` and `LevelRange` are keys, and the website has
  their Polish names. A zone has no `Category`: the list is then asked with `zone` and the name of the row. An entry
  with no category is not in it.
- **Stats:** no address of their own. „Panel” adds up the numbers above (#372).
- **Membership:** `GetTranslation` response gains
  `Memberships: [{ Did, Kind, Name, Role, ObjectiveIndex? }]` (empty list for uncategorized), each with a
  `catalog-entry` link to the entry. One item per slot, so an entry can be there twice. A quest or a deed
  that does not name the text but has it in its own file is there once, with the role `Other`. The name text of items
  lists each of them with the role `FoundName`, and none of them once an import removed that text. The answers of a save
  and of a fill of identical rows carry the same list without links, as they carry no links at all.
- **Upload form:** a second panel on `/import-export`, drawn only when the service document has the link
  `catalog-import`, also when there is no game version or the version list fails. The answer stands in that panel, with
  no redirect. The text import redirects because its page loads the version list again (owner decision of
  2026-10-11 on #933). After a catalog import the page loads nothing again, and the warnings can be too long for an
  address.
- **Frontend routes:** `/catalog` (the start page and the list), `/catalog/{kind}/{did}` (entry incl. the bulk-approve
  form), editor `?entry=` context, and a section on `/dashboard`. All SSR-pure (forms + GET links only).
- **Files touched:** none outside the TMS. No `||` format change, no patcher change, no artifact
  schema change. New EF migration is **additive only** (three new tables + indexes) — trivially
  N-1 compatible (ADR-0023).

## Acceptance criteria

- [x] Importing the golden fixture zip creates the expected entries + slots with correct roles,
      objective indexes, document order, and category names; the summary's matched/dangling
      counts equal the fixture's designed truth.
- [x] The Bird & Baby fixture quest's slots resolve — via pure key join — to seeded translation
      rows (name, description, bestowal, objective, dialog, progress), proving the end-to-end
      join in an integration test.
- [x] Re-importing the identical zip leaves the same data (only the row ids are new); importing a
      quests-only zip leaves deeds untouched (replace-per-kind).
- [x] Malformed XML, malformed token, or zero-entry file → 422, database state intact
      (all-or-nothing).
- [ ] Catalog list: filters (kind/category/search/progress) and sorts return correct, totally
      ordered pages; progress counters match the seeded row statuses; a dangling slot never
      inflates a denominator.
- [ ] The start page of Update 50.3: each of the 423 categories of quests and 78 of deeds stands in exactly one place;
      Angmar stands once, under „Poziom 1–50”, with 209 quests and 127 deeds; its first zones are Ered Luin, Shire,
      Swanfleet and Bree-land; Book 9 stands before Book 10; the quests of Moria are the same 438 on the start page
      and in their list; and with our script blocked every zone, every group and the search still work (#1974).
- [x] „Panel” has one row for each level range and each group of the start page, in its order, and every row adds up the
      rows that stand there. With an empty catalog the section is not there, and when its numbers fail the rest of
      „Panel” still shows (#372).
- [ ] Catalog entry detail: slots in document order, dangling slots flagged, translation snippets
      and statuses correct; a kind and DID that no entry has → 404.
- [ ] "The Bird and Baby" shows all 9 texts of its file: the 7 that Companion names, then the other 2 with the
      role `Other`, and all 9 count in its progress (#1895).
- [ ] A zip without a category list of a kind it brings is refused, the page names the missing files, and the catalog
      keeps its data. An unknown category passes, stands in „Pozostałe” and is named in the notice (#1974).
- [ ] Translation detail lists correct memberships; an uncategorized row returns an empty list.
- [ ] Entry-scoped bulk approve approves exactly the slots the admin ticked (existing endpoint
      semantics: skips report as skipped) and the artifact converges to include them
      (poll-with-timeout per ADR-0021 test idiom). Nothing is ticked when the page opens, and „Zaznacz gotowe”
      ticks every approvable slot that is not in "Do ponownego sprawdzenia" (#370).
- [x] Catalog import alone never schedules an artifact rebuild and never mutates any
      `Translations` row (byte-identical rows incl. timestamps).
- [x] A registry-kind fixture (items) harvests exactly its token-bearing attributes as slots
      (description/pluralName and the ones inside the record), finds the name only where every item of the game file has
      the same one, and lands under its own kind without touching quest/deed data (replace-per-kind proof across tiers,
      #374).
- [x] The frontend shows the LOTRO Companion credit (footer/about) once catalog pages ship.
- [ ] Authorization: import is Admin-only (403 for translator — the wrong-role matrix extends per
      AUDIT-TEST-02); reads need a signed-in user (#1955); SSR purity gate stays green with the new pages.
- [x] E2E: upload fixture → browse `/catalog` → open the quest → translate two slots via the
      editor (with breadcrumb/next-slot nav) → bulk approve on the entry page → downloaded
      artifact contains the rows.

## Open questions

### Empirical — answered (sources: `docs/knowledge-base/lotro-companion-data-model.md`)

- *Can our rows be deterministically grouped into game objects?* **Yes.** Companion's XML
  carries `key:<FileId>:<GossipId>` on every translatable field it writes; verified in their generator code
  (`I18nUtils.getKey`), in published data, and against our live 792,509-row export (Bird & Baby
  probe). Roles derive from XML structure. The XML does not name every text of a quest: almost a third of
  the texts in the quests' own text files are missing from it (counted 2026-12-25). An entry shows and
  counts them too (#1895, below).
- *Do we need their label files / their DAT parser?* **Only the labels of the category names.** English source
  comes from our own export; structure comes from the lore XML alone; their `lotro-dat-utils` is closed-source and
  irrelevant to us.
- *How fresh is their data and how do we get it?* The `lotro-data` GitHub repo is the live
  dataset, updated within days of each LOTRO patch (48.8 on 2026-07-01); raw-file fetch or repo
  zip. Items live in `lotro-items-db`.
- *What breaks on version skew?* Nothing — skew manifests as dangling slots (both directions),
  tolerated by design. `[needs live test]` only in the mild sense that each future game update
  re-confirms the dangling fraction stays small; the import summary surfaces it.
- *Token width?* Their tokens are Java `int`; our `GossipId` is `long` — superset, safe.
- *Is a DID unique?* Only inside one file (checked 2026-12-24, ADR-0086). In the source files 2,505
  ids are in two lists: every bird and every consumable is also an item. Counting only records with
  texts, which is what becomes an entry, 947 ids name two entries (470 birds, 477 consumables). A
  kind and a DID together always name one entry.
- *Which files carry tokens?* 29 of the 87 files directly in `lore/`, and `items.xml` (checked
  2026-12-24). `dungeons.xml`, `mobs.xml` and `recipes.xml` carry none.
- *Does every record with texts have an id and a name?* No. In `nationalities.xml`,
  `travelsMap.xml`, `pvp.xml` and `non_imbued_legacies.xml` the records with texts have no id of their
  own, so they are not kinds (decided 2026-12-24). 1,036 records with an id and texts have no name,
  none of them a quest or a deed.

### Business decisions — resolved by the user, 2027-01-02 (#374)

- **The page of an item also shows its name as a text to translate, and the name counts in the progress.** It is found
  by its key and never by comparing texts: the text with GossipId 228870261 in the same game file as the item's
  description, used only when all items of that file have one name. An item with no such text, or from a file with
  different names, shows no name. The accepted cost: an item reaches 100% only when its name is approved too.

Not a decision of the user, but our working rule: the first upload of `items.xml` on production waits for #1980, because
every approval counts the whole catalog again, and with the items that count reads almost twice as many stored texts.

### Business decisions — resolved by the user, 2026-12-31 (#1974)

- **The catalog starts with groups**, with levels, numbers and progress. The list opens after a click.
- **A zone stands in one place**, with its quests and its deeds together.
- **The zones are divided by level** and stand in the order of their level, as on lotro-wiki. Enedwaith goes by its
  level too, so it stands next to Mirkwood and not with Dunland, where the wiki puts it by the story.
- **We keep the groups ourselves, in code.** A new name goes to „Pozostałe”, and the import names it.
- **The import refuses a zip that has no category list for a kind it brings.** Until then the numbers stayed and the
  import only warned.
- **The page stays static SSR.** A small script does only the search. No interactive Blazor.

### Business decisions — resolved by the user, 2026-12-30

- **The progress filter and sort are made fast in a ticket of their own** (#1968, asked in #369). The server
  holds the finished counts in memory and counts them again in the background after an approval and after an
  import, so the filter can be a few seconds behind an approval. That ticket is done before the first import on
  production.
- **The catalog page does not wait for the upload page** (#369, #1952). Until the first import on production, the
  page says that the catalog has no data yet.
- **The admin ticks what an entry's page approves** (#370). Nothing is ticked when the page opens. „Zaznacz gotowe”
  ticks every text that can be approved, except the ones in "Do ponownego sprawdzenia". It loads the page again
  with no script of ours, keeps the ticks made by hand, and never ticks a text that changed after the page was
  drawn.
- **The first import on production also waits for #1345** (#370). Until a text can be sent back with a reason, a
  text held back after a review looks like any other draft, and „Zaznacz gotowe” ticks it.

### Business decisions — resolved by the user, 2026-12-26

- **The texts that Companion does not name** (#1895): an entry also shows the other texts of its own text
  file, in a group of their own at the end, and they count in its progress like every other text. The same
  for deeds. The accepted cost: some of these texts may be leftovers that the game never shows, and a quest
  needs them in Polish too before it shows 100%.

### Business decisions — resolved by the user, 2026-12-24

- **An address carries the kind and the DID** (#368): `/catalog/{kind}/{did}`,
  `GET /api/v1/catalog-entries/{kind}/{did}`, and the editor's `?entry=` carries both. Two kinds can
  share a DID, but a kind and a DID together always name one entry.
- **Four files stay out of the catalog** (#375): `nationalities.xml`, `travelsMap.xml`, `pvp.xml` and
  `non_imbued_legacies.xml`. Their records with texts have no id of their own. Their 552 texts stay in
  the normal translation list.
- **The catalog is a part of the domain model** (#363). `CatalogEntry` is an aggregate, and its text slots
  are a part of it. The first version of this spec said "not a DDD aggregate", and that point was not one
  of the questions the user answered.

### Business decisions — resolved by the user, 2026-07-06

- **Q1 — Kinds: everything with tokens.** Every token-bearing Companion lore file becomes a
  kind. Realized as two tiers: curated quest/deed mappers first (the epic's core loop + DoD),
  then the harvester-registry long tail (items, NPCs, skills, traits, titles, emotes, factions,
  dungeons, mobs, effects, recipes, sets, …) as dedicated tickets **inside the same epic**.
  Schema and API are kind-generic from day 1; adding a kind is a registry row + fixture (plus one line
  in the `CatalogKind` enum, ADR-0086 §7, 2026-12-24). The files for dungeons, mobs and recipes hold no
  tokens, so they are not kinds (checked 2026-12-24).
- **Q2 — Acquisition: admin uploads a zip** (same trust/offline model as `exported.txt`).
  "Fetch latest from GitHub `lotro-data`" = named fast-follow after the epic.
- **Q3 — Progress: the bar counts Approved only** ("done" = shippable in the artifact);
  Draft/NeedsReview are secondary counters.
- **Q4 — Attribution: visible UI credit + contact the maintainer.** Footer/about credit ships
  with the frontend tickets; reaching out (Discord/forum — also seeding the future `labels/pl`
  contribution) is Artur's checklist item on the epic issue.
- **Q5 — Anonymous browsing: replaced on 2026-12-29 (owner decision, #1955).** The answer of July 2026 was
  "yes". Now only signed-in people see the texts and the catalog, because the texts belong to the maker of the
  game. The list, its categories (#367) and the address of one entry (#1955) follow it, and so does „Panel” (#372).
  Writes stay role-gated.
- **Naming (amendment, same day):** the layer's concept is **CatalogEntry** (tables
  `CatalogEntries`/`CatalogTextSlots`, routes `/api/v1/catalog-entries` + `/catalog`) — the word
  "entity" is banned for the concept to avoid the DDD-Entity misconception (ADR-0086 §9).

## Assumptions

- One current Companion dataset at a time (per kind); no per-version catalog snapshots.
- Import cadence ≈ once per game update, admin-driven, one at a time. Volumes: ≈20k entries / ≈220k slots
  for quests+deeds; ≈120k entries / ≈375k slots at full registry coverage (counted 2026-12-24). The real quests
  and deeds import in one request in 14 s on a PC, and in 48 s with the database on a quarter of a CPU (#366). With
  the items the catalog has 86,910 entries and 391,816 slots, and all three kinds import in 81 s there (#374).
- Companion's XML schema evolves additively in practice; the importer does not break on something new
  inside a known file. "Import & dataset lifecycle" says what it reads and what it skips.
- The existing editor, upsert, approve, bulk-approve, artifact and distribution slices remain the
  single write path for translation content.
- DIDs are accepted from 1879048192 (0x70000000) to 2147483647 (`int.MaxValue`). A high byte of 0x70
  ends at 0x70FFFFFF; the accepted range is wider on purpose (ADR-0086).

## Impact on existing docs & backlog (applied 2026-07-06)

- **Tickets:** epic **M7** cut (#362 tracking + #363–#375, dependency-ordered); #30 closed as
  superseded-by-M7 (its `key:{file_id}:{gossip_id}` premise is now proven and absorbed); #38
  re-scoped to its glossary half (quest browser moved to M7).
- **CLAUDE.md:** Roadmap gains M7 (game-content catalog); read-first routing points at spec 0008
  + the knowledge-base doc for anything touching the catalog layer.
- **ADR:** ADR-0086 — "A catalog entry is an aggregate with its texts", with the per-kind-replace
  decision and the no-"entity" naming rule.
- **Knowledge base:** `lotro-companion-data-model.md` committed (2026-07-06).

## Epic cut (M7 — GitHub issues #362–#375, #1895, #1952, #1968 and #1974)

| # | Issue | Ticket | Depends on | Scope |
|---|---|---|---|---|
| M7-00 | #362 | [Epic] tracking issue | — | DoD = the E2E criterion of this spec |
| M7-01 | #363 | ADR + catalog model: aggregates, tables, migration, read models, indexes | — | `CatalogEntries`, `CatalogTextSlots` (+ `(FileId, GossipId)` index), `CompanionDatasets` |
| M7-02 | #364 | Companion parsing core + quest mapper + golden fixtures | #363 | token parser, streaming `XmlReader` walker, role taxonomy, Bird & Baby + argful + multi-objective fixtures |
| M7-03 | #365 | Deed mapper + enum/category resolution | #364 | deeds.xml, `QuestCategory`/`DeedCategory` enum + label files, category fallback |
| M7-04 | #366 | Import slice: zip intake → replace-per-kind → write in groups → summary | #364, #365 | guards (422s), idempotence, dangling stats, integration tests, wrong-role 403 |
| M7-05 | #367 | Catalog list + categories endpoints (filters, paging, progress) | #363, #1895 | read models, aggregation, HATEOAS, integration tests |
| M7-06 | #368 | Catalog entry detail + translation memberships | #363 | ordered slots, dangling flags, `GetTranslation.Memberships`, tests |
| M7-07 | #369 | FE: catalog browser `/catalog` + Companion credit | #367 | SSR list, filters, progress bars |
| M7-08 | #370 | FE: catalog entry `/catalog/{kind}/{did}` + entry bulk approve | #367, #368, #369, #1895 | slots by step with a role label, status badges, editor links, bulk-approve form |
| M7-09 | #371 | FE: editor catalog context | #368, #1895 | breadcrumb, prev/next, next-untranslated |
| M7-10 | #372 | FE: the progress of each level range and group on „Panel” | #367, #1974 | sums of the numbers of the start page, no new endpoint; an address for each range and group |
| M7-11 | #373 | E2E: atomic quest translation loop | #366, #369–#371, #1952 | Playwright scenario per the E2E acceptance criterion |
| M7-12 | #374 | Harvester registry + items kind | #366 | generic token harvester over registry config; `items.xml` (152,208 records in Update 50.3, 65,896 with texts — descriptions, plural names, texts of stats and effects, and the name found by its key); fixture + integration tests |
| M7-13 | #375 | Long-tail kinds via registry | #374 | NPCs, skills, traits, titles, emotes, factions, effects, sets, … — one registry row + one `CatalogKind` line + one fixture each; kind dropdown fed from data |
| M7-14 | #1895 | The texts of a quest's own file that Companion does not name | #368 | role `Other` in the detail and in the memberships, counted in the progress; one shared query for the list and the page of an entry |
| M7-16 | #1952 | FE: the upload page for the catalog zip | #366 | a form on `/import-export`, admin only |
| M7-18 | #1968 | Fast progress filter and sort of the list: the counts held in memory | #366, #367, #1954 | under 1 second on a quarter of a CPU, the same answers as before; done before the first import on production |
| M7-19 | #1974 | The start page: zones and groups with levels, numbers, progress and a search box | #1968 | the rules that place a category, the `zone` filter, two notices and one refusal of the import |
