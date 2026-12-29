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
- The TMS deliberately duplicates the few tiny building blocks it needs from the patcher
  (Result/Maybe/Error shapes, messaging interfaces, in the SharedKernel); consolidating that is an
  opt-in cleanup, not a mandate.
- **A validator names a problem of a list once** (#1369), with one `Must` over the whole list. `RuleForEach`
  makes a problem for every element, and a request can hold millions of them. So it goes only on a list
  whose length an earlier rule already stopped at (`CascadeMode.Stop`).
- **Who wrote a row.** `Translation.SubmittedById` and `ApprovedById` describe the text in
  `TranslatedText`: the live text, or the waiting text on a row with nothing live (ADR-0078).
- **A write of a row's Polish that a person sends names the text its page showed** (`If-Match`, #1589).
  `TranslationSaveBudgetGate.CheckShownText` is the one check, before the save permit. The tag
  (`TranslatedTextETag`) is a hash of the shown text and of nothing else, so an approval or an import never
  refuses a translator. Its shape is a contract with the website (`docs/API.md`).
- **The domain model stays whole** (#1600, ADR-0079). No load brings a translation's older
  proposals (ADR-0078 §2): only the restore reads one, by its id, as read-only input
  (`GetProposalAsync`, #50). "The table will grow" or "it loads 5,000 rows at
  a time" is a guess, not a measurement. The rule is not retroactive: a shortcut that an ADR or an
  owner decision took before it stays, such as the import's `COPY` of new rows (a full import took
  about 3 minutes through EF; ADR-0011, spec 0004) and the set-based bulk paths of ADR-0078 §5. One came
  later, with its reason and its numbers: the catalog import deletes a whole kind with one statement
  (ADR-0086, amendment of 2026-12-29).
  Data backfills in migrations (ADR-0023) are not domain writes.
- **A request body holds at most 1 MB** (`TranslationSystemApiLimits.MaxRequestBodyBytes`). An endpoint that
  takes a file raises the limit for itself with `RequestSizeLimitAttribute`, as the text import and the catalog
  import do. It also sets its own form limit with `WithFormOptions`, because the global one is the setting of the
  text import. The website
  refuses a longer JSON body before it sends it (`JsonBodyLimitDelegatingHandler`), so a JSON endpoint that
  needs more changes both.
