# ADR-0064: The Translation File Is Served from a Disk Copy, Written Once per Content Hash

**Status:** Accepted (amended 2026-11-14 — see "Amendment: the download has its own rate limit"; amended
2026-12-23 — see "Amendment: the patcher asks for a compressed file and waits longer"; amended 2027-01-01 — see
"Amendment: the hash of the current file is held in memory" and "Amendment: what the load test showed")
**Date:** 2026-10-07
**Decision-makers:** Solo maintainer (ticket #715)
**Related:** TranslationSystem.API (`Features/TranslationFiles/GetTranslationFile.cs`,
`TranslationFileDiskCache.cs`, `TranslationFileDiskCacheSettings.cs`); Frontend
(`Components/Pages/ImportExport/ImportExportEndpointsExtensions.cs`,
`Infrastructure/HttpClients/HttpClientApiExtensions.cs`); ADR-0007 (read projections),
ADR-0021 (the debounced rebuild and its single-instance assumption), ADR-0041 (no gateway);
spec 0001; tickets #286 (PERF-01), #391 (AUDIT-SEC-01), #708, #715 (PERF-09), #716 (PERF-10)

## Context

When a player's copy of the translation file is out of date, the API sends the whole file again. Until
now it read the whole file from the database for every such player. At full size the file is about
82 MB, and one read briefly took about three times that in memory. On the day of a game update every
player's copy goes out of date at the same moment, so a few dozen players could take gigabytes at
once, on a box with 3.7 GiB that also runs TheKittySaver.

How it worked: `GetTranslationFile` answers a matching `If-None-Match` with a 304, and that path reads
only the hash column (PERF-01, #286). That part is cheap and stays. Every other request ran a second
query that loaded the `Content` column into a `string`. Npgsql buffers the column's ~82 MB of UTF-8
(the patcher's own estimate, `TranslationFileDownloader.MaxResponseContentBytes`), and .NET then holds
it as UTF-16, so one request held roughly 250 MB until it ended.

The rate limiter does not help. `fixed-by-ip` counts requests per address, and the update-day crowd is
many addresses with one request each.

The ticket named three tools: a concurrency limiter with a queue, a copy of the file on the box, and a
Caddy response cache keyed by the ETag. It also asked to size any limit from a measurement (#716), not
from a guess.

## Decision

### 1. A full download streams a copy on the API's own disk

`TranslationFileDiskCache` keeps the file as `<directory>/pl-<HASH>.txt`, one file per content hash.
The endpoint opens it and returns it with `Results.Stream`, so a download reads the file in small
pieces and never holds the whole body. When the copy is missing, it is written once from the
database. Nothing reads the `Content` column again until the hash changes.

### 2. One write at a time, and the others wait for it

A gate lets one write run. A request that finds no copy waits at the gate. Inside it, the cache:

1. looks for the copy again, because the request before it may have just written it;
2. reads the current hash, which is cheap, and uses that copy if it exists, because a rebuild may
   have replaced the file after the request read its hash;
3. only then loads the content, writes it to a temporary file, flushes it to disk, hashes the bytes on
   disk, closes the file and renames it to its final name;
4. opens the copy again, read-only, for the response. On Windows a reader must share write access with
   any open handle that can write, so a response served from the writer's handle would lock every
   other download out of the file.

The write runs on the host's lifetime, not on the caller's token. The CLI gives up after 10 seconds
(`InfrastructureDependencyInjection.CreateHttpClient`), and waking a suspended Neon database alone can
take about 30. A write tied to its caller would be thrown away, and every waiter after it would load
the whole file again. The token is `ApplicationStopped`, not `ApplicationStopping`: a deploy first
lets running requests finish, and a write cut at the start of that drain would turn each waiting
download into a 500.

### 3. A file name is a promise

A copy gets its final name only after the SHA-256 of the bytes on disk equals the stored hash. So a
file with that name always holds exactly the bytes the ETag promises. The comparison ignores case, as
the patcher's does. If the stored hash does not match the stored content, or is not a hex SHA-256 at
all, the request fails with a 500 and an error log, instead of serving a file the patcher would refuse.

The contract with the patcher does not change: the ETag is still the strong, hex SHA-256 of the UTF-8
body with no BOM (AUDIT-SEC-01, #391). The `Content-Type` is still `text/plain; charset=utf-8`.

### 4. The ETag names the copy that is sent

If a rebuild lands between the hash lookup and the copy, the cache hands out the newer copy, and the
endpoint tags the response with the newer hash. Body and tag always match.

### 5. One folder per process, fixed in the containers, and old copies are removed

By default each API process makes its own folder in the temp folder with
`Directory.CreateTempSubdirectory`, on its first write, and deletes it when the host stops. The name
is random and, on Linux and macOS, only the owner can enter the folder. A fixed name in a shared
`/tmp` would let another local user create the folder first and place a file there, or a link to the
API's own secrets, under the public ETag, and the API would serve it to anyone. It also keeps two API
processes on one machine (the main checkout and a worktree, for example) from deleting each other's
files. In a container the folder lives in the container's own writable layer. It is not a volume on
purpose: the copy can always be written again, and the database stays the only source.

`TranslationFileDiskCache:Directory` can name a folder instead. It is used as it is, so it must belong
to one API process alone. Both container stacks (`compose.hetzner.yaml`, `compose.prod.yaml`) set it
to `/tmp/lotro-translation-files`. A container runs one process as one user, so nobody else can place
a file there. And Docker restarts a crashed container with its disk intact, so a fixed folder is
reused and swept, where a new private folder per start would leave one full-size copy behind per
crash, and a crash loop would fill the disk the whole box shares. It also lets a restarted API serve
the copy from before the restart without loading it again: a file only ever gets its final name once
its bytes match the hash (§3). The integration tests set their own folder so they can look inside.

After each write, the cache deletes every other file for that language in its folder, including a
temporary file a failed write left behind. A download still reading an old copy keeps it until it
ends: the files are opened with `FileShare.Delete`, and an open handle outlives its name. This is the
same single-instance assumption the rebuild already makes (ADR-0021 §5).

### 6. No separate concurrency limiter, and no guessed number

The ticket wanted a limiter so that the next caller waits "instead of everyone allocating at once".
The gate in §2 does that for the only large allocation left: one load from the database per content
hash, while everyone else waits. After the copy exists, a download allocates nothing that grows with
the file, so there is no per-request memory left to size a limit by.

A cap on the number of downloads running at once could still matter for bandwidth. That is a
different question, and the load test in #716 answers it. This ADR does not pick a number for it.

Two costs per download remain, and neither is memory that grows with the file. Response compression
is on for `text/plain`, so a client that sends `Accept-Encoding` (a browser) gets the file compressed
on the fly, which costs CPU per download. The CLI sends no `Accept-Encoding`, so the update-day crowd
does not pay it. And the rebuild and the first load after it use separate gates, so the worst peak is
one rebuild plus one load, about 500 MB at full size. That is bounded and does not grow with the crowd.
*(2027-01-01, #716: this section is out of date. A download holds memory now, and one rebuild plus one load at full size
took 1.6 GB. See "Amendment: what the load test showed".)*

### 7. The frontend's public download streams the file too

Players can also download `polish.txt` from the landing page. That route, `/download/polish.txt` in the
frontend, is public. *(2026-11-25, #1575: the landing page no longer links it; the Import / Eksport
page does, and the route stays public.)* It fetched the whole file from the TMS API, decoded it into a string and encoded
it into a byte array again, so it held about three copies of the file for every request, in a
container on the same box. That is the same fault in a second place, so it is fixed here as well.

The route now asks the TMS client for the body as a stream (`GetBodyStreamAsync`, which waits only
for the headers) and passes it to the browser with `Results.Stream`. The bytes reach the browser
exactly as the TMS sent them, which are the bytes its ETag hashes, so the old decode-and-encode step
that dropped a BOM is gone: the TMS sends none, and its tests pin that. The TMS's `Content-Length` is
passed on, so the browser still shows its progress, and Kestrel aborts a body that ends short of it.

One thing changes for the visitor. If the TMS breaks off in the middle of the body, the headers have
already gone out, so the browser shows a failed download instead of the Polish error page it got when
the whole file was read first. Once a body is streamed, that cannot be avoided.

## Rejected alternatives

- **A Caddy response cache keyed by the ETag.** The stock Caddy image has no HTTP cache. It would need
  a custom build with a third-party module, on the one ingress the box shares with TheKittySaver. It
  would also put a component between the client and the API, which ADR-0041 §1 rules out, and its key
  would be the ETag, which is the patcher's integrity hash and so an application contract, not a
  transport detail. The disk copy gives the same result inside the API, with no amendment.
- **One shared copy in memory.** Simple, but it keeps about 82 MB on the managed heap for as long as
  the process lives, on a box with no memory to spare. The kernel also keeps the disk copy in its page
  cache, but it can drop that cache under pressure.
- **The rebuild worker writes the file.** A new container starts with an empty disk, so the endpoint
  would still need its own way to write the copy, and the same file would have two writers. The write
  on first use covers rebuilds, restarts and deploys alike. Writing the copy at rebuild time stays
  open as a small later step if the first download after a rebuild turns out to be slow.
- **ASP.NET's `ConcurrencyLimiter` with a queue.** It needs a number nobody has measured yet (#716). An
  endpoint's own rate limit policy also replaces its group's, so it would silently drop `fixed-by-ip`
  for this endpoint unless both were chained into one policy.
- **Streaming the column out of Npgsql** (`CommandBehavior.SequentialAccess` with `GetStream`). That
  would make even the one load per hash small, but it needs raw ADO.NET on the read side with table
  and column names written by hand. The one load is bounded, runs alone, and costs less than the
  rebuild that ran in the same process just before it.

## Consequences

### Good

- Memory for a full download no longer grows with the file, so a crowd of players costs about the
  same as one.
- While the disk accepts the write, the database sends the content once per content hash per
  process, not once per player.
- The 304 path is unchanged: it still reads only the hash.
- The patcher's integrity check and the CLI's decoding see exactly the same bytes and headers.

### Bad, and accepted

- The first full download after a rebuild or a restart waits for the write: one load, one write and
  one hash of the whole file. Requests behind it wait too. A CLI that gives up uses its local file, as
  it already does when the server is slow (spec 0001).
- The container keeps one copy on disk, about 82 MB at full size, and briefly a second one during a
  write. If the disk is full, the write fails and full downloads answer 500 until there is space; the
  304 path keeps working. Before this change a full disk did not stop downloads.
- Nothing remembers a failed write. While writes keep failing, every full download loads the content
  from the database again, one at a time behind the gate, and then answers 500. Memory stays bounded,
  and the database does the same work per download as before this change. A waiting client that gives
  up leaves the queue. A memory of recent failures was left out: it is one more piece of state for a
  fault that needs an operator anyway.
- Outside a container, a process that crashes leaves its private folder in the temp folder, for the
  OS to clear.
- The one load per hash still holds the whole content in memory once, about 250 MB at full size. It is
  bounded and never runs twice at the same time.
- A second API process in the same container would need its own directory, since the stacks set one.

### Follow-up

- #716 measures the update-day crowd on the local parity stack. It should run once more on top of this
  change, and it decides whether downloads also need a cap for bandwidth.

## Amendment: the download has its own rate limit (2026-11-14, #697)

The endpoint is anonymous, and its answer is the whole file. Its only limit was `fixed-by-ip`: 100
calls a minute per address, the same budget as a small JSON list. A client that never sends
`If-None-Match` could pull 100 full files a minute, and the box's bandwidth is a monthly allowance.
§6 left a cap on downloads running at the same time to #716. This amendment limits how often one
address may ask, which is a different question.

- **The endpoint has its own policy, `translation-file-download`: 5 calls a minute per address.** It
  is a fixed window with no queue, keyed through `RateLimitPartitionKeyResolver` like `fixed-by-ip`
  (ADR-0054). A real client asks once per launch. The 6th call in a minute gets 429 with
  `Retry-After` from the limiter's shared rejection code, and a refused call reads no hash and opens
  no file.
- **It replaces `fixed-by-ip` on this route, on purpose.** The rejected alternative above says an
  endpoint's own policy "would silently drop `fixed-by-ip`". That was about a concurrency limiter,
  which limits no rate. This policy has the same key and is 20 times stricter, so nothing is lost.
  Downloads no longer spend the shared bucket.
- **Every call counts, a 304 included.** The ticket asked for a budget "in bodies". But the limiter
  decides before the endpoint, and only the endpoint knows whether the answer is a 304. A budget that
  counts only bodies would need its own permit inside the endpoint, its own on/off switch, a new
  error code and a hand-set `Retry-After`. Counting every call gives the same cap of 5 bodies a
  minute with the limiter the API already has. The cost: when several players behind one shared
  address start the game in the same minute, the 6th is refused. A returning player goes on with the
  local file, as in an outage (spec 0001 Q5). A first-time player with no local file cannot start,
  and can try again after a minute. Once the patcher has a default TMS address (#1281), every launch
  spends one call.
- **The ceiling.** An address is an IPv4 address or an IPv6 /64 (ADR-0054). Per address, the limit
  allows 7,200 full downloads a day: about 340 MB a day at today's file of about 47 KB, and about
  590 GB a day (about 55 Mbit/s) at the full size of about 82 MB. That is far from full speed, but it
  is not small. A longer window would be stricter, but the buckets live in memory and every deploy
  starts with empty ones, so a window of a day would reset several times a day (the argument of
  ADR-0072 §3). A token bucket of 5, refilled by one a minute, would cut the ceiling to 1,440 a day,
  but after the first burst a shared address would get only one launch a minute, and the ticket asks
  for "a handful per minute".
- **A leaked frontend key** lets its holder pick a fresh download bucket for each address they
  invent, as it already does on `fixed-by-ip`. Rotating the key ends it (ADR-0054, the TMS
  amendment).
- **No proxy cache.** A cache in Caddy with a public validator would save work in the API and the
  database. The disk copy (§1) already removed most of that work, and the 304 path reads only the
  hash. It would not cut the bytes that leave the box, which is the cost here. The stock Caddy image
  has no cache anyway (the rejected alternative above).
- **A counter shows the pattern.** `lotro.translation_file.download.uncompressed_size` (meter
  `LotroKoniecDev.TranslationSystem.TranslationFiles`, unit bytes) adds the file's length when a full
  download starts. It is not egress: a compressed or an aborted download counts in full. It has no
  client tag. The services dashboard shows it next to this route's answers by status (200, 304, 429).
- **§6's question stays open.** The update-day crowd comes from many addresses, and a limit per
  address does not cap it.

Follow-up: #716's load test sends many clients from one machine to the parity stack, which runs in
Production, so after this change every call after the 5th in a minute is a 429. Each simulated client
must send its own `X-LOTRO-Client-Address` next to the parity stack's `FRONTEND_CALLER_KEY` in
`X-LOTRO-Frontend-Key`.

Tests: `TranslationSystem.API.Tests.Integration` — `TranslationFileDownloadRateLimitingTests` (the 6th
call is refused with `Retry-After`, other endpoints stay open for the same caller, another address and
another visitor behind the frontend keep their own budget) and two `GetTranslationFileTests` for the
counter; `Tests.Infrastructure` — a 429 ends as `NetworkError` in `TranslationFileDownloaderTests` and
`TranslationSystemDiscoveryClientTests`; `Frontend.Tests.Unit` — the landing-page download answers a
TMS 429 with the Polish status text (`ImportExportEndpointsExtensionsTests`).

## Amendment: the patcher asks for a compressed file and waits longer (2026-12-23, #1381)

The patcher gave the whole request 10 seconds and asked for no compression. On 2026-12-23 the file on prod
was 3,810,790 bytes, so a line under about 3 Mbit/s never got it. Two statements above change:

- **§2, "The CLI gives up after 10 seconds".** The 10 seconds now cover the connection with the first answer,
  and then each silence inside the body. The whole download may take 10 minutes (spec 0001, "Distribution —
  the cacheable translation file"). The reason for §2 stays: a caller still leaves before a suspended database wakes up,
  because no byte of the answer comes until then, so the write still runs on the host's lifetime.
- **§6, "The CLI sends no `Accept-Encoding`, so the update-day crowd does not pay it".** The patcher (the CLI
  and the desktop app) now asks for gzip and brotli, so that crowd does pay the CPU of the compression. It is
  small next to what it saves: the same file goes out as 1,047,506 bytes with brotli, about a quarter, and
  the bytes that leave the box are its scarce part. Compressing 3.8 MB at the fastest brotli level took about
  8 ms on a desktop PC, so about 0.25 seconds for a full file. The server is slower, and nobody measured it
  there: #716's clients must ask for compression too, or the test measures the wrong thing.

The contract does not change. The ETag stays strong and stays the hash of the decoded text, and a 304 works
as before. A test on each side pins it (`GetTranslationFileTests`, `TranslationServerHttpClientTests`).

**Not chosen: a ready-compressed copy on the disk, next to the plain one.** It would take the CPU cost away
and make the answer smaller: 756,644 bytes at brotli's optimal level (69 ms once) or 611,946 at its smallest
(5.3 seconds once). It would also need a second file per hash and a choice of file by header. At milliseconds
per download that is not worth it today. #716 can reopen it.

## Amendment: the hash of the current file is held in memory (2027-01-01, #1941)

Each click on „Graj” asks the API whether the file has changed, and each answer, a 304 too, read the file's hash
from the database. The database sleeps after 5 quiet minutes. So one such question woke it, and with many players it
would never sleep.

The rebuild runs in the same process as the endpoint, and it knows the hash, because it makes it. Now the process
keeps it:

- `CurrentTranslationFileHash`, a singleton, holds one hash per language with no time limit.
- The rebuild sets it right after the save of the file, inside the one-rebuild-at-a-time gate. A rebuild that fails
  sets nothing, so the hash of the file that is still stored stays. When the save worked but its answer got lost, the
  old hash stays too, until the repeat of that rebuild (ADR-0021 §2) or the download in the last point below.
- A request uses the held hash. With nothing held, which is the case between a start and the rebuild of that start,
  it reads the stored hash and holds it, unless a rebuild has set one in the meantime. So a slow read can never
  replace a newer hash.
- A full download that finds a newer file in the database than the held hash also moves the held hash on, unless a
  rebuild has done it in the meantime. Else a player who has the newer file would get all of it again on every
  click, and each click would read the database.

Two statements above change:

- **Consequences, "The 304 path is unchanged: it still reads only the hash".** It reads nothing from the database now.
- **The first amendment, "No proxy cache", "the 304 path reads only the hash".** The same. The reasons against a
  cache in Caddy stay.

**When the file still wakes the database**

- The first full download of each new file, and the first one after a deploy, because the copy on the disk is not
  there yet (§2). A 304 before it asks nothing.
- A request between a start and the rebuild of that start.
- Every request while no file is stored at all. "No file yet" is not held, because it ends with the first approval.
- Every full download while the disk refuses the copy ("Bad, and accepted" above).

**Between the save and the new hash** a request still finds the old hash. It gets the old copy under the old tag, or,
when that copy is not on the disk, the new file under its own tag (§4). Body and tag match in both cases.

**A change from outside the process is not noticed.** SQL by hand on the stored row, or a restore of the database,
leaves the old hash in memory until the next rebuild, a restart, or a full download that does not find the old copy on
the disk. Any check would be a query, and so a wake-up. So such a change needs a restart of `tms-api`. Both restore
procedures in the runbook stop and start it already. A second API process would never hear about the first one's new
file (ADR-0021 §5).

**Not chosen**

- **The rebuild also writes the copy on the disk.** Then no download would read the database, apart from a start and a
  failed write. It saves at most one wake-up per group of approvals, and it changes the projector, the disk cache and
  its interface. The read on demand must stay anyway. It stays open: the sign to build it is that the first downloads
  of new files wake the database often. Each one logs event 1600, "Wrote the disk copy of the translation file".
- **Keeping the file in S3-like storage.** Installed apps refuse a file address on another host and follow no
  redirect. The patcher checks the file against our ETag, which is its SHA-256, so the storage would have to send
  exactly that tag, and nobody has checked that it can. The players' addresses would go to one more company. It becomes
  a real option when #716 shows that the server cannot send the file to enough players.
- **`max-age` on the answer.** The patcher has no HTTP cache, so nothing would change for „Graj”.
- **`HeldSnapshot`, as for the home page numbers (ADR-0021).** It fills itself by reading the database. The rebuild
  already has the value, and a read after the save could fail. It also holds one value, not one per language.
- **`HybridCache`.** With an expiry, somebody wakes the database each time it ends. With none, a slow first read can
  replace a newer hash (ADR-0021, amendment of 2026-12-29).
- **The copy on the disk as the source of the current hash.** The folder can outlive a restart, so after a restore of
  the database it could name an old file as the current one.

## Amendment: what the load test showed (2027-01-01, #716)

§6 left one question open: do downloads need a cap on how many run at once? The amendment of 2026-12-23 left another
one: is a ready-compressed copy on the disk worth it? The owner added a third on 2026-12-29: does today's design hold
2,000 players a day and 100 translators a month? `scripts/load-test/` now measures this on a closed copy of the
production stack. Its README has the setup, the model of the peak and the rules that turn numbers into answers. The
rules were written before the first run.

**The peak is our own model.** Nobody has data on players yet. 2,000 players come in one hour, 500 of them in the first
5 minutes, and each one downloads the whole file. Ten translators work meanwhile.

### The numbers

Two threads of one core of a Ryzen 5 7600X played the server. The real one is 2 to 4 times slower, so divide the
number of players by 2 to 4. The database had 0.25 CPU and 1 GB, like the one on production.

All players at the same moment, each with a full compressed download:

| Players at once | 7.2 MB file: slowest 5% take | API memory | 91.7 MB file: slowest 5% take | API memory |
|---|---|---|---|---|
| 25 | 0.5 s | 196 MB | 5.8 s | 1,635 MB |
| 100 | 2.3 s | 233 MB | 22 s | 1,780 MB |
| 400 | 7.3 s | 373 MB | 87 s | 1,909 MB |
| 800 | 16 s | 608 MB | 183 s | 1,984 MB |
| 2,000 | 40 s | 1,222 MB | 477 s | 1,658 MB |

- **No download failed**, not even with 2,000 at once. The first step where a download takes longer than 10 s is 800
  players with the small file, so 200 to 400 on the server, and 50 with the big one, so about 12 to 25.
- **Memory is not flat.** With the small file the API holds about 0.5 MB for each open download, and Caddy about
  0.2 MB. By the memory rule of the README, which also counts the sockets, a rebuild and the translators, the 1.6 GB
  that the server has free are full at about 1,260 downloads at once. Our peak has 3 to 9 of them, for players with
  lines of 10 to 3 Mbit/s. With the big file the API already held 1.6 GB from the rebuild and the first download. It
  still grew by about 0.45 MB for each download up to 800 players. With 2,000 it was lower, because .NET had cleaned up.
- One download costs 0.038 s of CPU with the small file and 0.45 s with the big one, the API and Caddy together.
- **Without compression** the API holds about 0.3 MB for each download of the small file, and the API and Caddy need
  0.017 s of CPU. So compression is behind about half of both. This comes from one extra run with a changed copy of
  `crowd.js`, which is not in the repo.
- **The 304 answers are flat:** the API holds at most 0.03 MB for each player and Caddy about 0.12 MB, and a player
  costs no more CPU with 2,000 than with 50.
- **A rebuild** took 3.5 s with a peak of 177 MB for the small file. For the big one it took 17 s with 1,388 MB in one
  run, and 21 s with 1,359 MB in another. In each of these times, 2 s are the planned pause before the work. The first download after it loads the new file from the database. With it the
  peak was 186 MB for the small file, and 1,609 and 1,632 MB for the big one. That player waited 0.7 s, and 2.6 and 3.4 s.
- **At two and four times the peak**, with the translators at work, all 19,200 downloads of the four runs were good.

### Does today's design hold?

| | 7 MB file: 65,000 approved texts | 92 MB file: the whole game |
|---|---|---|
| **Players** | **Holds.** On a server 4 times slower, serving the first 500 takes 92 s of CPU time and 26 s on a 300 Mbit/s link, and the app waits up to 600 s. Memory needs 1.1 of 1.6 GB | **Not certain.** A rebuild and the first download after it take all free memory (#1981). CPU time is 227 to 1,105 s, and the link time 101 to 336 s |
| **Translators** | **Not certain**, and not because of the players | **Not certain.** There was no run with translators, because the CPU alone is too slow for a yes |

The small file stands for version 1.0. Production had 32,165 approved texts on 29 December 2026, and we expect fewer than
65,000 when the starting zones are done. That is our estimate.

**What holds the translators back is the database after each approval.** After an approval the worker builds the file
(about 1 s) and counts the whole catalog (about 2 s), and about every third editor page opened during that count took more
than 1 second. There were four runs with translators, two for each pace. The table has the time of the slowest 5% on the
server, worked out with rule 4 for a server 2 and 4 times slower:

| | An approval every 10 s | An approval every 60 s, a pace we added after the first results |
|---|---|---|
| Editor | 1.4 and 1.4 s, then 1.4 and 1.8 s | 0.83 and 0.86 s, then 1.02 and 1.05 s |
| List | 0.7 and 0.9 s | 0.5 and 0.6 s |

Players are not the reason: without a single one, the slowest 5% of the editor pages took 1.2 to 1.4 s here with an
approval every 10 seconds. The list has only the second run of each pace. In the two first runs all translators opened
it in the same second, a fault of the kit that is fixed, and it missed the limit there (1.8 to 2.4 s). Real work is
calmer: the busiest 10 minutes on production between 18 December and 1 January had 4 rebuilds. The test made 60 with an
approval every 10 seconds, and 10 with one every 60 seconds.
So the next step is #1980, and then the small run again. A test on a rented server would not help, because the
database does not run there.

### Decisions

- **The expected crowd needs no cap on downloads at once.** For bandwidth it pays only when the first 500 players need more than 600 s on the
  link, and even the largest file the app accepts (128 MiB) needs 492 s at 300 Mbit/s. That is arithmetic, not a
  measurement. Below that line a cap only makes players wait, and one who waits 10 s for the first byte goes on
  without the new file.
- **No ready-compressed copy now.** It would save about half of the CPU and of the API's memory of each download, and
  neither is short. Look again when the file reaches about 25 MB: from there the CPU time at the peak is over 240 s on
  a server 3 times slower. At full size the answer is already yes.
- **No bigger server.** Nothing at the size of version 1.0 asks for one.

### Statements above that change

- **§6, "After the copy exists, a download allocates nothing that grows with the file, so there is no per-request
  memory left to size a limit by".** Each open download holds its own memory, with and without compression. It
  was about the same for the small and the big file.
- **§6, one rebuild plus one load, "about 500 MB at full size".** 1.6 GB. Since ADR-0047's amendment for #1728 the rebuild also loads every
  approved text a second time. #1981 is the ticket.
- **"Good", "a crowd of players costs about the same as one".** It costs about 0.7 MB for each download that is open.

### How sure this is

- The CPU factor of 2 to 4 comes from public Geekbench 6 results for one core: 740 to 1,373 for the server's type, and
  about 2,800 to 2,900 for the PC's processor. Nobody ran it on our server.
- The hosting company says to expect 300 to 500 Mbit/s and promises nothing. Public tests of this server type were
  faster, so we took 300 to 1,000.
- "0.5 MB for each open download" is how the highest point grew. .NET had memory to spare and no reason to clean up, so
  the real need can be smaller.
- The database was a local PostgreSQL held at 0.25 CPU. The real one runs in another place, with a network between it and
  the API and with slower storage, and the translators' answer rests on it.
- In the ladder, a download that took longer than 10 s came whole, and that is all we know: k6 cannot see 10 s of
  silence in the middle of one, and the app gives up on that. This is about the steps from 800 players on with the small
  file, and from 50 on with the big one. The answer for players does not need them: at two and four times the peak,
  every download was too short for such a gap.
- The made-up texts compress to 35%, the real file to 27.5%, so the CPU numbers are a little too high.
- All ten translators used the one admin account, each with a session of their own.
- Visits to the home page are not in the crowd.

**Not chosen**

- **A test on staging.** Its server also runs production's monitoring (ADR-0050), and its database costs money for
  every hour it is awake.
- **S3-like storage, or a CDN in front of the same address.** They remove the link limit, and the link did not fail.
  Storage also needs a new app version (see the amendment above), and a CDN puts a part between the client and the API,
  which ADR-0041 §1 rules out.
- **A bigger database.** Its size is a setting, and a bigger one would make the count and the pages faster. It costs more
  for every hour it is awake, so it is a question for the owner. #1980 comes first, because it costs nothing. Look at
  the size when the run after #1980 still misses the limit.
- **A longer pause between two rebuilds.** It would help the translators, but every approval would reach the players
  later. #1980 removes two thirds of the work instead.
