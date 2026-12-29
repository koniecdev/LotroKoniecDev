# ADR-0089: The version number orders the registry, and a wrong number can be corrected

**Status:** Accepted
**Date:** 2026-12-26
**Decision-makers:** Solo maintainer (the order: owner decision of 2026-12-02 on #1361; the two rules:
ticket #722)
**Related:** `TranslationSystem` GameVersion aggregate; ADR-0003 (canonical form and comparison; its last
rule about the registry's order is superseded here), ADR-0023, ADR-0030 (registration stays manual),
ADR-0040, ADR-0041, ADR-0045 §5, ADR-0047, ADR-0079; spec 0001, spec 0005; tickets #722, #1361, #721,
#624, #626, #744, #562, #85

## Context

LOTRO lets only the newest client onto its servers, so game versions only move forward. Our registry did
not know that. Its order came from the registration date (`DetectedAt`), and the number was compared only
for equality.

That left four holes:

1. `49.2` could be registered while `50` was there, and nobody was told.
2. A deleted and re-registered version went to the end of the line, because its date was new. An old
   export could then be imported into it, and that import marked really newer versions as superseded.
3. `GET /api/v1/progress` picked the newest processed version by date, so hole 2 could make it show an
   older game version as the current one.
4. A number typed wrong could never be fixed once an export was imported into that version. A `Processed`
   version cannot be deleted, and there was no way to change its number. When SSG shipped that number for
   real, it could not be registered.

What makes a correction safe is that the number is used in no calculation. The import compares hashes.
Translations point at a version by its id. The translation file and its ETag hold no game version. So one
changed column corrects every place that shows the number.

## Decision

### 1. The number orders the registry

An older version is one with a lower number (`LotroNotationVersion.CompareTo`, ADR-0003), whatever the
dates say. This decides which versions an import supersedes, which version `GET /api/v1/progress` shows,
and the default order of `GET /api/v1/game-versions`.

The registration date only says when an admin entered the version. It keeps two uses, and neither of them
asks which version is newer:

- `PrecomputedTranslationFileProjector` uses it as a moment in time, to tell which Polish was written
  before the English changed (ADR-0047).
- The check of a correction reads it as evidence (§3).

SQL cannot compare the numbers, because the column is text. So the code loads the versions and compares
them in memory. The table gets one row per game update.

### 2. A registration must move forward

`GameVersion.Create` refuses a number that is not higher than every number in the registry, whatever the
status or the date of those versions. The answer is a 422. The check for the same number comes first, so
a repeated request still gets `AlreadyTaken`.

The guard sees a number that is too low at once. A number that is too high (`50` typed for `49.2`) still
gets in, and shows itself only when the next real version is refused. That is one reason why the guard
and the correction ship together. The other: the guard alone would take away the only way out an admin
had, which was to register the right number next to the wrong one.

Entering older versions later, to complete the history, is refused by design.

### 3. A wrong number can be corrected, on a version of any status

`GameVersion.Renumber` changes the number and nothing else. The new number must be:

- free: no other version has it, in the canonical form;
- higher than the number of every version registered before this one;
- lower than the number of every version registered after this one.

The dates are the only record of the real order while a number is wrong, so this check needs them. It
compares only the new number with each other version. It does not ask whether the others are in order, so
a wrong neighbour is corrected first and then this one.

The number the version already has is accepted and changes nothing, because the website repeats a request
that got no answer.

Existing rows are not rewritten. Deleting stays the way out for a version with no import (#624).

### 4. The aggregate owns both rules, and the caller hands it the whole registry

`Create` and `Renumber` take all registered versions. They are read-only evidence: the aggregate neither
changes nor keeps them, so ADR-0079 §2 (no stored navigation to another aggregate) holds. An empty list
means there is nothing to compare with, so the rule has no effect. A caller that is not a test passes
everything the repository has.

### 5. The endpoint and its link

`PUT /api/v1/game-versions/{id}/version`, for an admin, answers 200 with the version. The link is
`renumber`, on each version, for an admin, on every status: no status refuses a correction, so the link
has no state rule (ADR-0040). The name is frozen once it ships (ADR-0041).

### 6. Writes at the same time: no lock

- **The same number twice.** The unique index refuses the second write with a 500, as before. The website
  repeats the request and then gets the 422.
- **A correction and a delete.** A correction that loses to a delete gets the existing 409. A delete that
  comes after a correction still removes the version. Only a version with no import can be deleted, so
  nothing is lost.
- **A correction while an import is being saved.** The correction waits until the import commits. The
  import's rows point at the version, and the number has a unique index, so PostgreSQL takes a stronger
  row lock for the change. When the website gives up first, the API cancels the waiting change, so
  usually nothing changes. If the import ends at that same moment, the number can still be saved although
  the page said there was no answer. The page loads the list again after a failure, so the admin sees the
  stored number, and sending the same number again succeeds.
- **Two different numbers.** They can leave two versions out of order. There is one admin, and the higher
  number still wins everywhere. The way back is to correct the wrong version, or to delete it when nothing
  was imported into it. Delete an `Unprocessed` version that ends up below a `Processed` one: the import
  refuses only `Superseded`, so an old export could still go into it.

### 7. ADR-0045 §5 still holds

That section bans a silent filter that drops an automatic detection, and asks for a loud refusal of a
version that is not higher. This guard is that: a 422 to the person who just typed the number. Its other
argument, that string order drops real versions (`48.10` after `48.9`), ended with #721.

## Consequences

### Positive

- A number that is too low is refused at the moment it is typed.
- No version with a lower number can be registered after an import, so an old export has no new row to go
  into.
- A wrong number is one form away from the right one, also after an import, with no SQL on production.
- #626 can return the highest number and be right, because the number now means the order.

### Negative / Accepted Trade-offs

- A number that is too high is still accepted in silence until the next registration.
- Older versions cannot be added to complete the history.
- `GET /api/v1/progress` shows a corrected number a few seconds late: a correction schedules a rebuild of the
  translation file, and the API counts its public numbers after it (#1954, ADR-0021 amendment of 2026-12-29).
- `?sort=version` still sorts by the stored text.
- The three conditions of §3 trust the dates. A registry that was out of order before this change could
  hold two `Processed` versions that block each other's correction, or an `Unprocessed` one below a
  `Processed` one. No such rows exist: production (48.7, 50.3) and staging (48.7, 49.1, 49.2, 49.4, 50.3)
  were in the same order by number and by date on 2026-12-26, and §2 keeps it that way, except for the race
  in §6. #744 (open) plans to refuse an export from an older game state by what is in the file, whatever
  version it goes into.
- **If #562 lands, a correction has to change the translation file.** From then on the file carries the
  version, so the number stops being local to us. The rebuild is already scheduled since #1954; today it
  writes the same bytes.

## Alternatives Considered

### A. Only the guard, no correction

Rejected. It leaves hole 4 and takes away the only way out for a `Processed` version.

### B. Delete and register again as the only way back

Rejected. A `Processed` version cannot be deleted, because translations point at it.

### C. Limit a correction by the neighbours' numbers instead of their dates

The same result while the registry is in order. But it freezes a wrong order: a `50` typed before `49.2`
could never become `49.1`. Rejected.

### D. Only a unique number on a correction, no check of the order

Rejected. A correction could then repeat the mistake it is there to fix.

### E. An unchecked internal `Create` for tests, and a checked public `Register`

It saves an empty list in the tests. Rejected. The reader has to learn that one factory skips the rule and
why, both API test projects would see every internal of the domain, and `Register` with an empty list
skips the rule just the same.

### F. A rule method that the handler must call, as `EnsureCanBeDeleted`

Rejected. Every new writer would have to remember it, and a forgotten call would create a version past the
rule with no error.

### G. A domain service or a registry object that holds the rules

Rejected. The number changes only inside the aggregate, so a check outside it would need a setter that
checks nothing.

### H. A stored sort key, so that SQL can order by number

Rejected. It needs a migration and a second column that must stay in step, for a handful of rows a year.
ADR-0003 weighed it too.

### I. A lock, or a serializable transaction, around the registry's writes

Rejected. It would close the race of §6 for one admin, and cost transaction code in two handlers.

### J. Refuse an import into a version lower than the newest processed one

Rejected here. The wiki says that an import takes every version except a superseded one.

### K. Refuse a number that is implausibly high

ADR-0045 §5 wants that for the forum watcher. Rejected here. `49.1` to `50` is a normal step, so no limit
would catch the mistake this ticket is about.

### L. Nobody types the number: read it from the release notes (#85)

It would make a typing mistake impossible. #85 is post-MVP, and a wrong detection would need the
correction too. Rejected for now.

## Implementation Notes

- `Domain/Aggregates/GameVersionAggregate/Entities/GameVersion.cs`: `Create`, `Renumber`.
- `Domain/Core/Errors/GameVersionAggregateDomainErrors.cs`: `NotHigherThanEarlierVersions`,
  `NotLowerThanLaterVersions`, both 422.
- `IGameVersionRepository`: `GetAllAsync`, and `GetUnprocessedOlderThanAsync` for the import.
- `API/Features/GameVersions/RegisterGameVersion.cs`, `RenumberGameVersion.cs`, `ListGameVersions.cs`;
  `API/Features/Progress/GetPublicProgress.cs`; `API/Features/Import/ImportExportedTexts.cs`.
- `Contracts/Hateoas/Rels.cs`: `renumber`.
- `Frontend/Components/Pages/GameVersions/GameVersions.razor`: "Popraw numer".
- No migration. The column and its unique index are already there.

## References

- Wiki "Wersja gry" (the order of versions)
- Spec 0001 (the update lifecycle), spec 0005 (the versions page)
- ADR-0003, ADR-0040, ADR-0041, ADR-0045, ADR-0047, ADR-0079
- #722, #1361 (the owner's decision), #721 (the comparison), #624 (the same trap for skipped versions)
