# ADR-0021: Debounced background artifact rebuild — writes schedule, a worker projects

**Status:** Accepted (amended 2026-12-29 — see "Amendment: the worker also counts the home page numbers", and
2026-12-31 — see "Amendment: the worker also counts the progress of the catalog", with the start page of #1974)
**Date:** 2026-07-02
**Decision-makers:** Solo maintainer
**Related:** TranslationSystem.API (TranslationFiles/Translations/Import slices), Persistence store, ticket #289 (PERF-04), performance audit 2026-07-02 finding P1-2, ADR-0007 (amended by this ADR), spec 0001

## Context

Spec 0001 distributes the Polish translation file as a precomputed row (`TranslationArtifacts`):
`GET /translation-files/{lang}` streams stored content + hash-ETag and never builds per-request
(ADR-0007). The write side kept that row fresh **inline**: `ApproveTranslation.Handler` (always),
`UpsertTranslation.Handler` (when editing an Approved row) and `ImportExportedTexts.Handler`
(always) awaited `IPrecomputedTranslationFileProjector.RebuildAsync(...)` right after
`SaveChangesAsync`, passing the **request** `CancellationToken`.

Code facts that make that a problem (audit finding P1-2):

- A rebuild is O(N) in the catalog: scan the whole Approved set, serialize a multi-MB `||`
  string, SHA-256 it, and UPDATE a multi-MB row — on every single approve click.
- `PrecomputedTranslationFileProjector` serializes rebuilds behind a process-wide
  `SemaphoreSlim(1,1)`. A reviewer burst of k approves paid k serialized rebuilds — the k-th
  response waited k × rebuild — plus k rounds of MVCC/TOAST/WAL churn on the same row.
- The awaited rebuild ran on the request token: a client disconnect after the domain commit but
  before the rebuild finished cancelled the projection and left the artifact **silently stale**
  until some later write. A rebuild failure after a successful commit also surfaced as a 5xx for
  a write that had, in fact, committed.
- `PrecomputedTranslationFileStore.GetByLanguageAsync` materialized the entire existing row —
  including the previous multi-MB `Content` — only for `Refresh(...)` to overwrite every field.
- ADR-0007 recorded the old contract explicitly: "refreshed in a separate transaction …
  **awaited before the response (so no client-visible staleness)**". This ADR amends that
  consequence.

The artifact is a derived, regenerable projection — never a source of truth — and its consumers
are the CLI/player download (ETag revalidation loop), the Frontend Import/Export page's export
download (M3-07, `ImportExportLoader` — a user-clicked re-serve of the same endpoint) and the
future WPF auto-download. None reads it synchronously after a write: the editor UI reads the read
models, and an export click follows the triggering write by far more than the debounce window.

## Decision

### 1. Write handlers signal; they never await the rebuild

Approve/upsert-of-approved/import call `ITranslationFileRebuildScheduler.Schedule(language)`
**after** `SaveChangesAsync` instead of awaiting `RebuildAsync`. `Schedule` is synchronous and
non-blocking (an unbounded-channel `TryWrite`), so the response returns at commit cost and — with
no await between commit and signal — a client disconnect can no longer strand a committed write
without its rebuild.

### 2. A debounced BackgroundService performs the rebuilds on the host lifetime

`TranslationFileRebuildWorker : BackgroundService` waits for the first dirty signal, sleeps one
`TranslationFileRebuildSettings.DebounceWindow` (default 2 s; config
`TranslationFileRebuild:DebounceWindow`, set short in test environments), drains everything queued
meanwhile, and runs **one** rebuild per distinct language through the existing projector — with
the worker's stopping token, i.e. the application lifetime, never a request token. A reviewer
burst therefore collapses from k × O(N) to ~O(N). A failed rebuild is logged and re-scheduled, so
the artifact converges even across transient DB faults, paced by the debounce window.

### 3. Fixed coalescing window, not a sliding debounce

The window starts at the first signal and is never extended by later ones: a sustained write
stream cannot starve the rebuild, and artifact staleness is bounded by
`DebounceWindow + one rebuild`. Signals arriving during a rebuild simply start the next cycle —
rebuilds read a full snapshot, so a redundant cycle is idempotent (same content ⇒ same ETag).

### 4. The store refresh is a set-based UPDATE

`IPrecomputedTranslationFileStore.GetByLanguageAsync` + entity `Refresh(...)` are replaced by
`TryRefreshAsync(language, content, contentHash, generatedAt)` — a single `ExecuteUpdateAsync`
returning whether a row was hit; the projector inserts (change tracker + save) only when it
returns false, i.e. the first build per language. The previous multi-MB content is never loaded
again, and `PrecomputedTranslationFile` becomes immutable (create-only; EF maps its now get-only
properties explicitly — no model/schema change).

### 5. The single-replica assumption is explicit, and stays

The dirty-signal channel is in-process and the projector's single-flight gate is per-process —
both assume **one API replica**, which the infrastructure already pins
(`iac/azure-container-apps.tf`: `max_replicas = 1`; `iac/vars.tf` validation says as much). The
brief two-revision overlap during a rolling deploy stays safe: each process rebuilds from a full
DB snapshot on its own writes. What is *not* safe is steady-state N > 1 — two replicas' rebuilds
can finish out of order and the last committer may have started from the older snapshot, parking
the artifact stale until the next write. Raising `max_replicas` above 1 therefore requires
re-opening this decision (durable/db-backed scheduling — see Alternatives B) in a new ADR.
Staging additionally runs `min_replicas = 0` (ADR-0018): its scale-to-zero shutdown is exactly the
dropped-pending-signals trade-off recorded below, accepted there for the same regenerable-artifact
reasons.
*(2027-01-01, #1941: the hash of the current file is held in memory too (ADR-0064). A second replica would never hear
about a file the first one built, and would answer 304 for the old file until a rebuild of its own or a restart.)*

### 6. Bootstrap keeps its synchronous rebuild

`TranslationsBootstrapExtensions` still awaits the projector inline after the polish seed: it runs
before the app serves traffic, where "respond fast" is meaningless and "artifact ready at first
request" is the point.

### 7. The consistency contract is now convergence, not read-your-write

The distribution endpoint may briefly serve the previous artifact after a commit. Integration
tests assert convergence by polling the download with a timeout instead of downloading once right
after the write; the suite quiesces on the scheduler's pending-signal count before truncating
tables between test classes.

## Consequences

### Positive

- Approve/upsert/import respond at commit cost; the O(N) scan + multi-MB serialize/hash/UPDATE
  leave the request path entirely.
- Reviewer bursts coalesce: k clicks ⇒ one rebuild (was k serialized rebuilds behind the gate),
  cutting MVCC/TOAST/WAL churn on the artifact row by the same factor.
- A disconnect or post-commit failure can no longer leave the artifact silently stale — the
  worker owns the rebuild on the host lifetime and retries failures until it converges.
- A rebuild failure no longer turns a committed write into a 5xx response.
- Each refresh is one UPDATE; the old read-modify-write (fetch multi-MB TOASTed content, then
  overwrite it) is gone.

### Negative / Accepted Trade-offs

- Eventual consistency for the artifact: a download immediately after an approve can be one
  debounce window behind. Acceptable — the CLI's ETag loop re-fetches on its next check, and the
  editor UI never reads the artifact.
- Signals pending at process shutdown are dropped; the artifact stays stale until the next write
  (or bootstrap). Accepted for a regenerable projection on a single always-on replica.
- The in-process queue hard-codes the single-replica topology (previously implicit in the gate);
  scaling out now has a named blocker with a defined re-opening path (§5).
- Tests trade "download right after write" for poll-with-timeout, and the integration suite needs
  a quiesce point between classes — more moving parts in test infrastructure.

## Alternatives Considered

### A. Fire-and-forget `Task.Run(RebuildAsync)` per write

Removes the wait but keeps k rebuilds for k clicks, loses failure observability (unobserved
exceptions), and still needs a lifetime token story. Rejected.

### B. Transactional outbox / DB-backed job queue

Durable across restarts and multi-replica-safe — the correct shape once `max_replicas > 1` or an
event-driven read store appears. Rejected **for now**: infrastructure weight (table, poller,
dedupe) against a regenerable artifact on an infra-pinned single replica; named as the explicit
re-opening path in §5.

### C. Rebuild lazily on `GET` when stale

Reintroduces the per-request build spec 0001 forbids, and moves the O(N) cost onto the CLI
download path's tail latency. Rejected.

### D. Sliding debounce (each signal restarts the window)

Marginally better coalescing under sustained bursts, but a steady write stream can defer the
rebuild indefinitely — unbounded staleness. Rejected for the fixed window (§3).

### E. Quartz/Hangfire scheduler dependency

A framework for one loop. The repo precedent (`OpenIddictPruneService`, PERF-02) is a plain
`BackgroundService`; mirrored here. Rejected.

## Implementation Notes

- New: `TranslationSystem.API/Features/TranslationFiles/{ITranslationFileRebuildScheduler,
  TranslationFileRebuildScheduler,TranslationFileRebuildWorker,TranslationFileRebuildSettings}.cs`
- Changed: `ApproveTranslation`, `UpsertTranslation`, `ImportExportedTexts` (inject the scheduler,
  signal after save), `PrecomputedTranslationFileProjector` (TryRefresh-else-Insert; doc),
  `IPrecomputedTranslationFileStore` + `PrecomputedTranslationFileStore` (`TryRefreshAsync` via
  `ExecuteUpdateAsync`), `PrecomputedTranslationFile` (immutable, `Refresh` deleted),
  `PrecomputedTranslationFileConfiguration` (explicit get-only property mappings; no migration),
  `ApiDependencyInjection` (options + scheduler + hosted worker), `EventIds` (1400/1401)
- Tests: worker/scheduler unit tests; handler unit tests swap the projector fake for a scheduler
  fake and pin the commit-then-signal ordering; integration tests poll the download for
  convergence and reset shared DB state through the factory's fused quiesce-then-truncate
  `ResetDatabaseAsync` (drains `TranslationFileRebuildScheduler.PendingCount` first); E2E fixtures
  set a short debounce via env
- ADR-0007's "awaited before the response" consequence is amended to point here

## References

- Ticket #289 (PERF-04) — performance audit 2026-07-02, finding P1-2
- ADR-0007 — precomputed artifact modelling (projection, store, projector) — amended by this ADR
- Spec 0001 — translation-file distribution (download never builds per-request; unchanged)
- PERF-01 (#286/#294) — the read-side half: hash-only 304 revalidation
- `OpenIddictPruneService` (PERF-02, #297) — the BackgroundService house pattern mirrored here
- `iac/azure-container-apps.tf` / `iac/vars.tf` — `max_replicas = 1` (the single-replica pin)

## Amendment: the worker also counts the home page numbers (2026-12-29, #1954)

The home page shows how many texts are translated. The API kept these numbers for 30 seconds, and the database
sleeps after 5 quiet minutes. So after a quiet time the next visitor woke the database and waited: 44 of its 56
wake-ups a day (requests of 22 to 29 December 2026). The owner decided that the numbers always come from
memory, that work in the system refreshes them, and that a visitor never does.

**What changes**

- `PublicProgressSnapshot`, a singleton, holds the answer of `GET /api/v1/progress` with no time limit.
- The queue takes a second kind of signal, one that names no language: only the numbers changed.
  `IPublicProgressRefreshScheduler` exposes that signal alone, so a save cannot schedule a rebuild through it
  (spec 0014, INV-8.5). The save, the copy into identical rows and the corrected version number send it right
  after their commit.
- `TranslationFileRebuildWorker` drains the queue, rebuilds the files that were asked for, and then counts
  once. So many saves in one debounce window cost one count, and an approval or an import needs no second
  signal. A rebuild that fails does not hold the count back.
- `PendingCount` at zero now means that every signal is finished: the rebuilds and the count after them.

**Every write that changes a number refreshes it.** The page rounds „32 165” down to „32 100+”, which stays
true while the number grows. Under 100 it says „mniej niż 100”, and that is an upper limit: after 150 saves
that no count follows it would be false. A count costs little next to a rebuild: about 780 pages and 125 ms on
staging (#1924), at a moment when the save has just used the database.

**One count at a time.** A visitor's count that began before a commit must never replace the numbers counted
after it. All counts go through one gate, so the last one to begin is also the last one stored. A visitor who
finds numbers never waits at that gate. With nothing held, right after a start, one visitor counts and the
others wait for that answer. When that count fails, the next visitor in the line tries.

**Two tokens.** The worker's count runs on the worker's token, so it does not hold up a shutdown. A visitor's
token stops only the wait: the count runs until the host has stopped, as the disk copy's write does (ADR-0064).

**A failed count.** No rebuild is repeated. The last good numbers stay, a Warning (event 1405) says so, and the
count is scheduled again for the next debounce window, as a failed rebuild is (§2). So an outage right after an
import cannot leave the old game version on the page for days. A count that waits on a connection that hangs
holds back the next rebuild, for as long as its tries take; that rebuild would wait on the same connection.

**When the numbers can still be old:** after a write from outside the API's process (the step of #1822, SQL by
hand), until the next count; and when a commit landed but its handler threw before the signal, until the next
write. A repeat of the same save or copy sends the signal too, so it repairs that. A second API process (§5)
would keep its own numbers and never hear about the other one's writes. A new write that
changes a number has to send a signal, as #1422 will. #1918 can replace these calls with an event.

**Not chosen**

- **`HybridCache` with no expiry, written by the worker.** A count that ends late overwrites a newer `SetAsync`
  (checked with 10.11.1). It would need the same gate, and then the cache adds nothing.
- **A longer expiry.** The next visitor would still wake the database.
- **Dropping the numbers when the count fails.** The next visitor would count, which the owner ruled out.
- **`Schedule` for a save and a corrected number.** It needs no second signal, but each save would write the
  whole file to the database again with the same bytes.
- **A background service of its own for the count.** A second queue and a second wait in the tests, and an
  approval would have to send two signals.
- **An EF Core interceptor that signals after every commit.** It fires for every write, and it misses a
  statement that EF runs without a transaction of its own.
- **Domain events (#1917, #1918).** The better shape once they exist, because no action could then forget the
  refresh.

## Amendment: the worker also counts the progress of the catalog (2026-12-31, #1968)

The list of quests and deeds can be filtered and sorted by progress. To pick one page, the server must know the
progress of every entry, and it counted all their texts in every request: 2.6 to 3.3 s for the quests on a quarter
of a CPU, the size of the production database. The owner decided on 2026-12-30 (#369) that the finished counts stay
in memory, are counted again in the background after an approval and after an import, and may be a few seconds old.

**What changes**

- `CatalogProgressSnapshot`, a singleton, holds the approved count and the total of every entry, by kind and DID.
  Its rules are the ones of the home page numbers (one count at a time, the two tokens, only a good count replaces
  the numbers), so both share the base class `HeldSnapshot`.
- The progress filter, the progress sort and, since #1974, the start page of the catalog read it. „Panel” adds up the
  numbers of the start page (#372). For the list, the
  database still puts the entries in order, with the progress left out, and the server adds the progress in memory:
  inside each group of entries that are equal in every sort key before it. So no code of ours decides which of two
  names comes first. The bars of the list are counted live.
- **The start page needs the sum of each kind and category** (#1974), so one count gives both: the numbers per entry
  and those sums (`CatalogProgressNumbers`). No text is counted twice, and the start page can be as far behind an
  approval as the filter. After an import a new category has no sum until the next count, and the page then shows its
  entries with no bar.
- A signal to the worker now says two things: the language whose file to rebuild, or none, and whether to count the
  catalog. The home page numbers are counted in every round, as before.

| Write | File | Catalog |
|---|---|---|
| an approval, a bulk approval, a text import, a start with a stored file (`Schedule`) | yes | yes |
| a catalog import (`ICatalogProgressRefreshScheduler.ScheduleCatalogCount`) | no | yes |
| a save, a copy into identical rows, a corrected version number (`ScheduleRefresh`) | no | no |

- The catalog count is the last step of a round. A failed one logs a Warning (event 1406) and keeps the last good
  numbers. It is tried again alone: first with the next debounce window, then after 30 s, and then after twice as
  long each time, up to an hour. A write that asks for a count never waits for that pause, and a good count of the
  worker ends it. A good count that a page view began does not, so one more count can follow it.
- A failed rebuild is scheduled again without the catalog, so a file that never builds does not repeat this count
  every window.
- Every good count writes one line with its time (event 1407), also the one a page view begins.
- A catalog import asks for a count after a failure too. Its commit can have landed, and only the answer was lost.

**What it costs.** This count is much heavier than the home page one: it reads the whole `Translations` table and
all texts of the catalog, about 28,700 pages. Measured on a quarter of a CPU with 843,509 rows, 21,024 entries and
all data in the database's memory:

- One count takes 3 to 6 s while pages are opened beside it. The filter follows an approval, a bulk approval or an
  import after about 7 s: the 2 s window, the rebuild of the file and the count.
- With one approval per second, so with a count running most of the time, the slowest of 100 views of the
  translation list with a status filter took 981 ms. The plain list stayed under 700 ms and the editor under
  800 ms.
- The first progress view right after a restart waits for the count: 5.6 to 5.8 s.
- With the items in the catalog (86,910 entries with 391,816 stored texts, #374) one count took 5.2 to 10.8 s, next to
  4.3 to 5.7 s without them in the same run. The first view of the start page after a restart waited 11.5 s once. So
  the first upload of the items on production waits for #1980. The progress filter and sort of the 65,886 items took
  0.4 to 0.6 s for the whole page.
- Nobody has measured how long the same count takes on the production database, whose storage is slower. Event 1407
  shows it.

**The next file can wait for it.** The count runs in the worker that builds the players' file, so a file that is
asked for during a count is built a few seconds later. A count that keeps reaching the 30 s limit of a statement is
tried four times, so one failed count can hold the file back for about 2 minutes. The home page amendment above says
that such a rebuild would wait on the same connection anyway. That is not true for a count that is only slow, so this
is an accepted cost. The growing pause keeps it rare: without it, a count that never succeeds would start again 2 s
after each failure, hold back every new file and never let the database sleep. With it, only a round with an approval
or an import still pays for such a count, and in the end it wakes a sleeping database once an hour. Right after a start the wait can be longer, because page views count too while
nothing is held, one after another, and the worker waits for its turn.

**Not chosen**

- **The same retry as the home page count, every window.** That count takes 125 ms. This one can take 2 minutes when it
  fails.
- **A count of the changed entries only, after an approval.** It takes a few milliseconds instead of seconds, but
  the signal must carry the approved rows and the result must be merged into the held numbers. The rule was to
  build it when a view reached 1 second while the full count runs, and none did. It is the first thing to try when
  event 1407 shows long counts on production. *(2027-01-01, #716: with ten translators at work the editor did reach it,
  so #1980 builds this count.)*
- **The held numbers sent into the SQL query as arrays.** EF Core can translate it, and the order was the same. But
  PostgreSQL knows nothing about the values in an array and picks a slow plan: 15.6 s for
  `category,progress:desc` at row 10,000 on a quarter of a CPU.
- **The counts in a table or in columns.** The same speed, but it needs a migration and a second place that must
  follow every write.
- **A background service of its own.** Judged again, because this count takes seconds and not 125 ms. The file is
  already built before the count, both would share the same quarter of a CPU, an approval would need two signals,
  and the tests a second wait.
- **An index with the status, or a count of only the entries with an approved text.** 1.8 s, and 0.5 to 4.1 s that
  grows with every approval (#1968).
- **A cache with an expiry, or a count on a timer.** Somebody waits after each expiry, and a timer wakes the
  sleeping database.
