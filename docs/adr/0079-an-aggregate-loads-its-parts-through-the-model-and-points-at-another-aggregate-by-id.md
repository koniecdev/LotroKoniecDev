# ADR-0079: An aggregate loads its parts through the model and points at another aggregate by id

**Status:** Accepted (amended 2026-12-24, #363; 2026-12-28, #1369; 2027-01-01, #1345, a part kept as an id in §1)
**Date:** 2026-11-29
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-29, written in #1607)
**Related:** ADR-0078 (§1, §2, §3, §6, alternatives A, D, E, H); ADR-0004 (local translator
profile); ADR-0007 (not everything is an aggregate); ADR-0002 (CQRS amendment); spec 0008 (game
content catalog); `TranslationSystem.Persistence/Configurations/`,
`AuthSystem.Persistence/Configurations/SignInSessionConfiguration.cs`; tickets #1600, #1607, #1608,
#363; `CLAUDE.md` ("The domain model stays whole", "VO persistence mapping")

## Amendment (2026-12-24, #363): two catalog aggregates, and a third mapping for a value object

**The game-content catalog is a part of the domain model** (owner decision on #363; ADR-0086).
`CatalogEntry` and `CompanionDataset` are aggregates, so there are five now, and §1 to §5 cover them. This
replaces the last line of "Scope" and every sentence below that counts three aggregates.

**A third mapping for a value object, beside the two of §1.** A value object that holds one value, and
whose column shares an index with another column of the row, maps as a plain property with a value converter
(`HasConversion`). Neither a complex type nor an owned type can be a part of such an index in EF Core 10.
It loads with the row like any other column. First case: the DID, the name and the category of
`CatalogEntry`.

**The first lists.** §1 and the Negative consequences say that no aggregate has one. Now:

- `CatalogEntry.TextSlots` is a collection part. It loads through `AutoInclude`, and the entry returns it
  sorted, because a load has no order. It is the only collection part of its aggregate, so no load
  multiplies rows.
- `CompanionDataset.PerKind` is a list of value objects in one JSON column: a complex collection, mapped by
  its private field. EF Core 10 needs a list that it can fill there, and a public one could be changed.

`CatalogAggregateLoadTests` pins both.

## Amendment (2026-12-28, #1369): a temporary list of unsaved history rows

`GlossaryEntry` is the sixth aggregate (ADR-0090), and §1 to §5 cover it. Its history rows (`GlossaryChange`)
name the entry with a foreign key, as §2 asks.

There is one temporary exception to §5. EF Core saves a new history row only when it can reach it, so the entry
has a collection navigation, `NewChanges`, with only the changes made on that object. The owner decided on
2026-12-28 that a domain event replaces it. #1917 does that and ends the exception.

Until then the reasons of §5 do not apply to this list. No load fills it, so it does not grow, and after a load
it is empty because nothing new was made, not because data is missing. That holds under four conditions:

- The name says that the list holds only new rows.
- It has no `AutoInclude`, and no query includes it.
- No rule reads it as the history. The history is read through the read models.
- The key says `Restrict`, and nothing leaves the list. With EF's default for this key, `Cascade`, EF deletes a
  row that leaves the list.

EF also puts a history row into the list when the same write context tracks one. No production code loads
history rows there.

## Context

The code follows one rule for loading aggregates, but only part of it is written down, and only for
one aggregate:

- ADR-0078 §3 says that a translation's two proposals come with every load through `AutoInclude`,
  and that no repository lists the includes. It says this for `Translation` only. A session that
  builds a new aggregate has no reason to open an ADR about proposals.
- `docs/tms-handbook.md` says "Aggregates reference each other only by ID", with no reason and no
  EF mapping. A comment in `TranslationConfiguration` calls them "Id-only references (AUDIT-EF-05)".
- Nothing says that `AutoInclude` stays out of the read side. The house rule "The domain model
  stays whole" says a load that leaves a part out needs a measured bottleneck, but not that
  `IgnoreAutoIncludes()` is such a load, or that tests may use it.

What the code does on 2026-11-29:

- `src/` has no `Include`, `ThenInclude`, `IgnoreAutoIncludes()` or explicit
  `Reference(…).LoadAsync()` outside migrations. The only `AutoInclude`s are on
  `Translation.WaitingProposal` and `Translation.LiveProposal`, in `TranslationConfiguration`.
- The three aggregate roots (`Translation`, `GameVersion`, `Translator`) point at each other only by
  key. Every foreign key to another aggregate is `HasOne<T>().WithMany().HasForeignKey(…)` with no
  navigation property: in `TranslationConfiguration`, `TranslationProposalConfiguration`,
  `TranslationSaveConfiguration`, and in the sign-in server's `SignInSessionConfiguration` (to
  `ApplicationUser`).
- `Translator.IdentityId` points at the sign-in server's account as a plain column with a unique
  index and no foreign key, because the account lives in another bounded context (ADR-0004). Spec
  0008 plans the catalog's text slots to point at a translation row by `(FileId, GossipId)`, never by
  a foreign key, because the row may be missing.
- Value objects map as complex types (`ComplexProperty`), and as owned types (`OwnsOne`) only where
  they need an index (`FragmentKey`, `Source`, `LotroNotationVersion`), as CLAUDE.md's "VO
  persistence mapping" rule says.
- The read context (`ApplicationReadDbContext`) applies only the read-model configurations, so it
  never sees an `AutoInclude`. Read models map navigations of their own, for projections.
- Only test code leaves parts out: one helper in `TranslationConcurrencyTokenTests` reads a row
  with `IgnoreAutoIncludes()`. Each of the two tests that use it then lets another write land, and
  only after that loads the proposals explicitly (`TranslationProposalSeeding.LoadProposalsAsync`).
  The write between the two reads is the race the tests stage.

The game-content catalog (M7) is the next feature that adds write-model types. M7-01's own ADR decides
its shape (see the amendment above). Its references to an aggregate (the translator who imported a
dataset, the row a text slot names) still need the id rule.

## Decision

### Scope

- An **aggregate** is a type that derives from `AggregateRoot<TId>`: today `Translation`,
  `GameVersion` and `Translator`. Its **parts** are what its rules read (`CLAUDE.md`, "The domain
  model stays whole"): its value objects and the `Entity<>` types under it. A history row is an
  entity of the aggregate (ADR-0078 §1), but no load brings it (§5 below; ADR-0078 §2).
- §1, §3, §4 and §5 cover the translation system's aggregates. Only the translation system has a
  write context, repositories and a read/write split.
- §2 covers a reference from any of our own write-model types to an aggregate, in both systems. For
  §2 only, the sign-in server's `ApplicationUser` and `ApplicationRole` count as aggregates. How the
  sign-in server loads and writes them (through `UserManager` and `AuthDbContext`) is outside this
  ADR.
- Identity's tables among themselves and OpenIddict's tables keep the library's mapping,
  navigations included, as `CLAUDE.md` lets tables that a library shapes keep the library's keys
  (#1425).
- `PrecomputedTranslationFile` (ADR-0007) and `TranslationSave` are not aggregates. §1 and §4 do
  not apply to them, and §2 governs their keys.
- Read models map their own joins for projections, so §1 and §2 do not govern them. §3 does: no
  read-model configuration uses `AutoInclude`.
- The catalog's own shape belongs to M7-01's ADR (spec 0008). Only its references to an aggregate
  follow §2.

### 1. The parts of an aggregate load through the write context's model

- A value object maps as a complex type (`ComplexProperty`) by default, or as an owned type
  (`OwnsOne`) when it needs an index. Both load with the row by EF's own rules, and so does a list
  of value objects, as an owned collection (`OwnsMany`) or a complex collection. This ADR does not
  pick that mapping; no aggregate has such a list today. A list mapped to its own table is a
  collection part (see the Negative consequences).
- A child entity with its own id gets `AutoInclude()` on its navigation, in the EF configuration of
  the type that declares the navigation. It is never mapped as an owned type: an owned reference
  shares its owner's key (ADR-0078 alternative H), and an owned type is reached only through its
  owner.
- A repository method never lists an `Include` for a part. ADR-0078 §3 and its alternatives D and E
  give the reasons: a new load would forget the include, and a load without it would return half an
  aggregate. So no model mixes the two ways: no part loads through the model while another loads
  through an `Include`.
- A part that no rule of the aggregate reads can stay an id, with its foreign key and no navigation. The first case
  is `Translation.RejectedProposalId` (#1345, ADR-0078 amendment of 2027-01-01). The moment a rule needs more than
  the id, the part gets its navigation and `AutoInclude()`.

### 2. Another aggregate is referenced by its id, never by a navigation

- The target is in the same `DbContext` and always exists: a foreign key mapped with
  `HasOne<T>().WithMany().HasForeignKey(…)`, with no navigation property on either side.
- The id belongs to another bounded context (`Translator.IdentityId`, ADR-0004): a plain column
  with an index and no foreign key.
- The row may be missing: a plain key with an index and no foreign key. The catalog's text slots
  name a translation row by the game's own key `(FileId, GossipId)`, which identifies the row as
  uniquely as its id (a unique index, #1425), not by its `TranslationId`, because the row may not
  exist yet (spec 0008).
- A part points at its own root by a key, with no navigation back
  (`TranslationProposal.TranslationId`). A reference to a part that may sit inside another aggregate
  is a key too (`TranslationProposal.CopiedFromProposalId`).

The reason: each aggregate is loaded and changed through its own entry point. In the translation
system that is its own repository and its own methods. A navigation to another aggregate has no safe
way to load:

- With `AutoInclude`, every load drags the other aggregate in, and that one may drag in more.
- Without it, the navigation is null or filled depending on what the same `DbContext` already
  tracks (EF's relationship fix-up). So null never reliably means "none".
- Once it is filled, a call through it changes a second aggregate. EF then saves that change in the
  same `SaveChanges`, past that aggregate's own repository.

A key has none of these problems. A handler that needs the other aggregate loads it through that
aggregate's own repository.

### 3. `AutoInclude` lives only in the write context

The read context applies only the read-model configurations, so no list, page or export pays for the
write model's joins. Queries read the read models (ADR-0002 amendment).

### 4. A load that leaves a part out is a shortcut

`IgnoreAutoIncludes()` in production code leaves part of an aggregate out. Under the house rule "The
domain model stays whole" it needs a bottleneck measured on realistic data, with the numbers in the
ticket or ADR that takes it. Test code may use it, with explicit loading, to stage a race. Today one
helper does, for two tests.

### 5. A child that only grows is not a navigation

A history, a list that only grows such as a translation's older proposals, is not a navigation of
the aggregate. ADR-0078 alternative A gives the reason: a collection would load the whole history on
every load, or leave the aggregate half loaded with no way to tell. Add one only when a write rule
must read the whole history in one transaction. One temporary exception: the amendment of
2026-12-28.

## Consequences

### Positive

- A new aggregate has one rule to follow, written in one place.
- No load can return half an aggregate, because the parts load from the model, not from each query.
- One aggregate per load. Another aggregate never comes along by accident and is never saved through
  a navigation. A handler that must change two aggregates together loads each one through its own
  repository, as the import does with the rows and their game version (spec 0001).
- Lists and pages never pay for the write model's joins.

### Negative / Accepted Trade-offs

- The joins are not visible in the repository. A reader learns about them from this ADR and from
  the comment next to the `AutoInclude`s in `TranslationConfiguration` (owner decision 6 in #1607).
  A new `AutoInclude` should carry the same short pointer to this ADR.
- Every load pays for every part, also when the caller needs only one field.
- Two or more collection parts in one statement multiply the rows the database returns. A split
  query (`AsSplitQuery` or a context-wide setting) avoids that, but it is no longer one consistent
  read, which ADR-0078 §6 and INV-1.13 rely on. So a split query needs its own ADR. No aggregate has
  a collection part today.
- Only `Translation` is checked by tests: `TranslationAggregateLoadTests` proves that every load
  brings both proposals. Nothing checks §1 for a new aggregate, or §2 at all. Today that is this ADR,
  `CLAUDE.md` and review; #1608 adds a test over the EF model.

## Alternatives Considered

### A. Amend ADR-0078

ADR-0078 is about the proposal. Someone who builds a new aggregate has no reason to open it, which is
the gap this ADR closes. Rejected (owner decision 6 in #1607).

### B. Write the rule only in `CLAUDE.md`

`CLAUDE.md` is in every session's context, but it is a digest. The scope and the reason for §2 need
more than a sentence. Rejected: `CLAUDE.md` gets one sentence that points here.

### C. A test that reads the EF model and fails on a broken rule

It would fail on a navigation to another aggregate, and on a part of an aggregate that does not load
with it. That turns most of §1 and §2 into a failing test (`CLAUDE.md`: "The structural house rules
are a TEST, not review memory"). It cannot see query code, such as an `IgnoreAutoIncludes()` call or
an extra `Include`. Not taken in this docs-only change; #1608 adds it.

### D. A model convention that marks every navigation of an aggregate `AutoInclude`

It removes the need to remember §1. Rejected: it hides mistakes instead of showing them. If a
session adds a navigation to another aggregate (against §2) or a history (against §5), the
convention loads that aggregate or the whole history on every load, and nothing fails. It would also
hide the joins even more. A convention or a model check that fails on a broken rule is a different
tool: it is a way to write the check of alternative C, and #1608 decides where that check lives.

### E. Lazy loading

Rejected. The first touch of a navigation runs a second statement, so another write can land between
the two reads (ADR-0078 §6). The database call is synchronous and hidden in a property. The domain
types would need loading code (`ILazyLoader` from an EF package, or an injected delegate), and
proxies would also need unsealed types, which the sealed rule forbids.

### F. An `Include` in each load, or named loads with and without the parts

Rejected in ADR-0078 alternatives D and E: a new load forgets the include, and the other loads
return half an aggregate.

## Implementation Notes

- No code changes with this ADR: the code already follows it.
- `TranslationSystem.Persistence/Configurations/TranslationConfiguration.cs`: the two
  `AutoInclude`s and the foreign keys to `Translator` and `GameVersion`.
- `TranslationProposalConfiguration.cs`, `TranslationSaveConfiguration.cs` and
  `TranslatorConfiguration.cs` (`IdentityId`) in the same folder: the three forms of §2.
- `AuthSystem.Persistence/Configurations/SignInSessionConfiguration.cs`: the key to
  `ApplicationUser`.
- `TranslationSystem.Persistence/DbContexts/ReadDbContexts/ApplicationReadDbContext.cs`: applies
  only the read-model configurations (§3).
- `tests/LotroKoniecDev.TranslationSystem.API.Tests.Integration/Tests/Persistence/TranslationAggregateLoadTests.cs`:
  the load tests that pin §1 for `Translation`.
- `tests/LotroKoniecDev.TranslationSystem.API.Tests.Integration/Tests/Concurrency/TranslationConcurrencyTokenTests.cs`
  and `tests/LotroKoniecDev.TranslationSystem.API.Tests.Integration/TranslationProposalSeeding.cs`:
  the test-only shortcut (§4).

## References

- ADR-0078 §1, §2, §3, §6 and alternatives A, D, E, H
- ADR-0004 (local translator profile; `IdentityId` across contexts)
- ADR-0007 (not everything is an aggregate)
- ADR-0002 (CQRS amendment)
- Spec 0008 (catalog: text slots join a row by key)
- `docs/INVARIANTS.md`, INV-1.13
- `CLAUDE.md`: "The domain model stays whole", "VO persistence mapping", "An id that another system
  owns is never our primary key"
- Tickets #1600, #1607, #1608, #363
- Vaughn Vernon, "Effective Aggregate Design", part II: reference other aggregates by identity
