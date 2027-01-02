---
paths:
  - "src/TranslationSystem/**"
  - "src/SharedKernel/**"
  - "tests/LotroKoniecDev.TranslationSystem.*/**"
  - "tests/LotroKoniecDev.SharedKernel.*/**"
---

# Translation system (TMS) — detail

The rules are in the root `CLAUDE.md` → "Project house rules" and "Anatomy of a feature slice".
This file holds the detail a session needs when it changes the translation system.

- `TranslationSystem.Projections` is the in-house precomputed translation-file store behind the
  distribution endpoint.
- **Only the rebuild writes the stored translation file** (#1941, ADR-0064). `PrecomputedTranslationFileProjector`
  also sets the file's hash in memory (`CurrentTranslationFileHash`), and every download reads it there. Any other
  writer would leave players on the old file until the next rebuild or a restart. A new field of the download's
  answer comes from memory too, or each click on „Graj” wakes the database again.
- The TMS deliberately duplicates the few tiny building blocks it needs from the patcher
  (Result/Maybe/Error shapes, messaging interfaces, in the SharedKernel); consolidating that is an
  opt-in cleanup, not a mandate.
- **A validator names a problem of a list once** (#1369), with one `Must` over the whole list. `RuleForEach`
  makes a problem for every element, and a request can hold millions of them. So it goes only on a list
  whose length an earlier rule already stopped at (`CascadeMode.Stop`).
- **A write that changes a home page number asks for a new count** (#1954, ADR-0021 amendment of 2026-12-29):
  a row's status, a new, removed or restored row, or the number or status of a processed game version. The
  handler calls `IPublicProgressRefreshScheduler.ScheduleRefresh()` right after its commit, with no `await` in
  between. One that already schedules a rebuild needs nothing more. No visitor counts again, so a forgotten
  call leaves the page old until the next write. #1918 can replace these calls with an event.
- **A write that changes the approved count or the total of a catalog entry asks for a new count of the catalog**
  (#1968, ADR-0021 amendment of 2026-12-31). The progress filter and sort of the catalog list, the start page of
  the catalog (#1974) and its sums on „Panel” (#372) read held numbers. A handler that schedules a rebuild asks for
  this count too. Any other one calls `ICatalogProgressRefreshScheduler.ScheduleCatalogCount()` right after its
  commit, with no `await` in between, as the catalog import does. #1422 needs it when it changes a total by hand. A
  save changes neither number, so it never asks: this count takes 3 to 6 seconds on a quarter of a CPU, and 5 to 11
  with the items in the catalog (#374).
- **A new category name of the game that stands in „Pozostałe” gets one line in `CatalogCategoryLines`** (spec 0008,
  #1974). The notice of the catalog import names it. A name with a colon mostly needs none. The zone of a category is
  never stored: every reader asks `CatalogCategoryPlaces` with the names of the quests and the deeds together
  (ADR-0086, amendment of 2026-12-31).
- **A stored slot with the role `FoundName` shows and counts only while it has a live row** (#374, ADR-0086, amendment of
  2027-01-02). It is the name of an item, which LOTRO Companion does not name, so it is never a missing text. A new
  read of stored slots leaves it out too, and a test compares its answer with the read of the entry.
- **Who wrote a row.** `Translation.SubmittedById` and `ApprovedById` describe the text in
  `TranslatedText`: the live text, or the waiting text on a row with nothing live (ADR-0078).
- **A write of a row's Polish that a person sends names the text its page showed** (`If-Match`, #1589).
  `TranslationSaveBudgetGate.CheckShownText` is the one check, before the save permit. The tag
  (`TranslatedTextETag`) is a hash of the shown text and of nothing else, so an approval or an import never
  refuses a translator. Its shape is a contract with the website (`docs/API.md`).
- **The domain model stays whole** (#1600, ADR-0079). No load brings a translation's older
  proposals (ADR-0078 §2). The restore reads one by its id, as read-only input (`GetProposalAsync`, #50),
  and the import's diff reads the approved ones as hashes (`StreamSourceDigestsAsync`, #1901). "The table
  will grow" or "it loads 5,000 rows at a time" is a guess, not a measurement. The rule is not retroactive: a
  shortcut that an ADR or an owner decision took before it stays, such as the import's `COPY` of new rows (a
  full import took about 3 minutes through EF; ADR-0011, spec 0004) and the set-based bulk paths of ADR-0078 §5. One came
  later, with its reason and its numbers: the catalog import deletes a whole kind with one statement
  (ADR-0086, amendment of 2026-12-29).
  Data backfills in migrations (ADR-0023) are not domain writes.
- **Which older texts count as ours differs between the import and the players' file, on purpose** (#1901,
  ADR-0047). The import counts every approved text the row ever had. The `#older` line of the file holds only
  those approved since the row's last English change. Never align the two: a miss in the import stores our
  Polish as the English, and a wrong match in the patcher writes Polish over a new English.
- **A read query follows a foreign key through a navigation of the read model** (#1921).
  `TranslationReadModel.SubmittedBy` and its configuration are the template. A read model that lacks the
  navigation gets it in the same change. That needs no migration, because only the write context has
  migrations. Older queries are not swept. The catalog queries join by hand until #1921 changes them, so do
  not copy that part of them.
  - When both sides have a navigation, map the pair once:
    `HasMany(entry => entry.TextSlots).WithOne(slot => slot.Entry).HasForeignKey(slot => slot.EntryId)`.
    With two separate mappings, EF Core looks for a column that does not exist.
  - Use it inside the query (`Where`, `OrderBy`, `Select`). Nothing loads it, so on a returned read model it
    is null.
  - A collection navigation is a nullable `ICollection<T>` with no default value. Read models are records, and
    two records that each hold their own empty list are not equal, so a test that compares them fails.
  - Where the database has no foreign key, there is no navigation. A catalog text points at its translation
    row by `(FileId, GossipId)`, and that row may be missing (ADR-0086 §6). Read it with a subquery, as
    `GetCatalogEntry` does, or with a `LeftJoin`. A `Join` drops a text with no row, and spec 0008 shows such
    a text and counts it as missing. So use a `Join` only for a query that wants only the rows that exist, as
    `CatalogEntryTexts.OthersIn` does with `Translations`.
  - ADR-0079 §2 and §5 limit navigations in the write model only. Its §3 holds here too: no `AutoInclude` on
    a read model.
- **A request body holds at most 1 MB** (`TranslationSystemApiLimits.MaxRequestBodyBytes`). An endpoint that
  takes a file raises the limit for itself with `RequestSizeLimitAttribute`, as the text import and the catalog
  import do. It also sets its own form limit with `WithFormOptions`, because the global one is the setting of the
  text import. The website
  refuses a longer JSON body before it sends it (`JsonBodyLimitDelegatingHandler`), so a JSON endpoint that
  needs more changes both.
