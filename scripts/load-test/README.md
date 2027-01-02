# Load test: every player downloads a new file on the same day

This kit answers one question: does today's design hold **2,000 players a day and 100 translators a
month** (`docs/quality-attributes.md`, the Capacity row)? The results of each run, and what we decided
from them, are in ADR-0064 ("Amendment: what the load test showed").

> **Never point this kit at staging or production.** Staging's server also runs production's monitoring,
> and its database costs money for every hour it is awake. The addresses in `crowd.js` are constants, and
> the network of the test stack has no way out, which `run.sh` checks before it sends anybody. So a mistake
> cannot reach a real server. Keep it that way.

## How to run it

```bash
scripts/load-test/run.sh small   # 65,000 approved texts, about 7 MB, with ten translators: about an hour
scripts/load-test/run.sh full    # all 824,000 texts approved, about 92 MB, without translators
```

It needs Linux, Docker, openssl, python3, flock and about 20 GB of free disk. Run nothing else meanwhile: no
build, no tests, no backlog loop. They take the CPU from the crowd or from the server, and the numbers
are wrong. It starts its own stack under the name `lotro-load`, touches no other one, and removes it at
the end.

| File | Job |
|---|---|
| `run.sh` | Starts the stack, fills it, runs every phase, writes the numbers, cleans up |
| `compose.load-test.yaml` | Changes `compose.prod.yaml` for the test: no open ports, a closed network, the limits of the server |
| `seed.sql` | The made-up texts, proposals and catalog |
| `crowd.js` | The players and the translators, for k6 |

`scripts/tests/load-test.tests.sh` and `load-test-crowd.tests.sh` test the two scripts without Docker.

## What it does

1. Builds the images of this checkout, loads the rows, and lets the API build the file itself. It stops when
   that file is not like the real one (100 to 140 bytes a row, 20 to 40% of its size when compressed).
2. Gives the database 0.25 CPU and 1 GB, like production's.
3. **Rebuild:** starts the API again with an empty disk and times the new file.
4. **Ladder:** 25, 50, 100, 200, 400, 800 and 2,000 players start at once. Each one is an address of its
   own, asks for compression like the app, and downloads the whole file. It stops at the first step where
   more than 1% of the players fail.
5. **Unchanged** (small only): 50, 500 and 2,000 players who have the file already and get a 304. The API and
   Caddy start again before this phase and before the next one, because they keep the memory of a crowd for
   minutes.
6. **Mix** (small only): ten translators work, each on their own session. Nine of them open the list, open
   the editor or save, one action every 10 to 20 seconds. The tenth approves a text every 10 seconds. They
   ask for each page as a browser on our own site does, so the pages come compressed (#1568). The runs of
   #716 had uncompressed pages, so do not compare page times with them one to one. Four
   parts of 8 minutes: no players, twice the peak, four times the peak, no players. An approval every 10
   seconds is far more than real work, so pages that are slow at this pace never mean "does not hold". Set
   `LOAD_TEST_SECONDS_BETWEEN_APPROVALS` for another pace, 7 or more. The mix stops before them when
   half of 15 editor pages need over 200 ms with nobody else on the site. On production half of them open in
   under 90 ms, so the made-up texts would then be too hard for the database.

**The peak** is our own model, because nobody has data on players yet. All 2,000 players of a day come in
one hour, and 500 of them in the first 5 minutes. That is 100 downloads a minute. Ten of the 100
translators work at the same moment.

**The server** is played by the two threads of one CPU core. The real one (2 vCPU, 4 GB) is 2 to 4 times
slower than the PC of the first run (a Ryzen 5 7600X). So twice the peak here keeps the CPU as busy as the
peak does on a server that is 2 times slower, and four times the peak stands for one that is 4 times slower.
The crowd and the database get no thread of the server's cores. On a computer with one thread per core, name
two CPUs in `LOAD_TEST_SERVER_CPUS`, such as `0,1`.

## The results

They land in `logs/load-test/<date>-<size>/`, which git ignores.

| File | What is in it |
|---|---|
| `settings.tsv` | The size, the CPUs and the pace of the approvals of this run |
| `file.tsv` | The size of the file, and of one compressed download |
| `rebuild.tsv` | Seconds and memory of the rebuild (2 of the seconds are the planned pause before it), its memory together with the first download, and the first answer of that download |
| `ladder.tsv`, `unchanged.tsv` | One line per step: good, unclear and bad downloads, times in ms, peak memory, CPU seconds |
| `mix.players.tsv` | The same for the players of the mix, without memory and CPU |
| `mix.pages.tsv` | Per part and action: how many got an answer, how many failed, and min, p50, p95, p99, max in ms |
| `mix.containers.tsv` | Peak memory and CPU seconds per part of the mix |
| `samples.txt` | The raw samples: the time, then the memory and the CPU time of each container |

Times come in groups of five: min, p50, p95, p99, max. `first` is the time to the first byte, with the
connection. `whole` is the time to the last byte.

## The rules

They were written before the first run, so nobody could fit them to the numbers. `f` is how many times
slower the server's CPU is: 1 in the ladder, 2 and 4 in the mix.

**0. Classes of a download.** The app gives up after 10 s with no first answer, after 10 s of silence in the
body, and after 10 minutes in all.

- **Good:** the whole file came, and `first` × `f` and the time of the body × `f` are at most 10 s each.
- **Unclear:** the whole file came, `first` is at most 10 s, and the body × `f` is at most 600 s. A silence
  of 10 s is possible in such a body, and k6 cannot see it.
- **Bad:** everything else, and every player that k6 could not start.

**1. Where it degrades and fails.** It degrades at the first step with less than 99% good, and fails at the
first step with more than 1% bad. When it degrades only because of unclear downloads, say "a download takes
longer than 10 s", not "players lose the file". Divide the number of players by 2 and by 4 for the server.

**2. Memory per player.** `mem` is the larger of two numbers, each the added peak memory ÷ the added players:
from the 25 step to the largest step with no bad downloads, and between the last two such steps. A negative
one counts as 0. With only the 25 step, it is (its peak − idle) ÷ 25. The API's memory is **flat** when its
own `mem` is at most 0.1 MB. Rules 5 and 8 take `mem` of the API and Caddy together (`both_mb`).

**3. Time to serve the 500 players of the first 5 minutes.** `cpu` is the CPU seconds of the API and Caddy per
download, at the largest step with no bad downloads.

- Careful CPU time = 500 × `cpu` × `f` ÷ 0.82. The 0.82 is what the busiest minute of December 2026 left
  free of the two CPUs (59% used).
- Kind CPU time = 500 × `cpu` × `f` ÷ 2.
- Link time = 500 × the file in MB × 0.275 × 8 ÷ the link in Mbit/s. The real file compresses to 27.5%. The
  link gives 300 to 1,000 Mbit/s. The hosting company says to expect 300 to 500 and promises nothing, and public
  tests of this server type were faster.

**4. Pages** (the list and the editor). `b` is the higher p95 of the two parts without players, `low` the
lower one, and `c` the fastest view in both. On the server the p95 is `b` + (`f` − 1) × `c` + `f` × max(0,
p95 of the part − `low`). It passes under 1 second. Saves and approvals count only when they fail.

**5. Memory on the server.** 1.6 GB is what the server had free.

- Careful: 500 × `mem` + (the highest peak of the rebuild, the first download and the parts without players −
  idle) + 0.4 GB for sockets is at most 1.6 GB.
- Kind: the same with the players of rule 9 (on 3 Mbit/s lines) instead of 500, and at most 3.6 GB, which
  counts the swap too.

**6. Does it hold?** One answer for players and one for translators, at each size. Check in this order.

- **Does not hold** when the rebuild fails, the kind CPU time at `f` = 2 or the link time at 1,000 Mbit/s is
  over 600 s, the kind memory line fails, more than 1% of downloads are bad at twice the peak (players), or
  more than 1% of actions fail at twice the peak and at most 1% without players (translators).
- **Holds** when all of these are true at four times the peak and 300 Mbit/s: the careful memory line passes;
  at least 99% of downloads are good (players); both pages pass rule 4 and at most 1% of actions fail
  (translators); the careful CPU time and the link time are each at most 600 s (players) or 240 s
  (translators).
- **Not certain** in every other case. Name each check that missed. A page that is over 1 second with no
  players belongs here: the database is slow, not the crowd.
- The full size has no mix, so it can never say "holds".
- **What fails first:** work out at how many players in 5 minutes each missed check reaches its limit. The
  smallest number fails first. CPU and link: 500 × limit ÷ value. Memory: (1.6 GB − everything but
  500 × `mem`) ÷ `mem`. Pages: 500 × (1 s − `b` − (`f` − 1) × `c`) ÷ the last part of rule 4. Downloads and
  actions: take the CPU's number. A failed rebuild counts as 0.

**7. A cap on downloads at once.** For bandwidth only when the link time at 300 Mbit/s is over 600 s: below
that every player still gets the file, and a queue makes players lose it after 10 s. For pages or memory,
first do what rule 8 says and run the kit again.

**8. A ready-compressed copy on the disk.** Yes when one of these is true at `f` = 3 and 300 Mbit/s: the
careful CPU time or the link time is over 240 s; a page whose `b` is under 1 s goes over it (take the middle
of `f` = 2 and `f` = 4); the careful memory line fails, but passes without 500 × `mem`. Otherwise no, and the
size to look again is the file × 240 ÷ the larger of the two times.

**9. Downloads at once at the peak** = 1.67 × the file in MB × 0.275 × 8 ÷ the player's line in Mbit/s. Work it out for
lines of 3 and 10 Mbit/s.

**10. The 304 answers** are the control. From 50 to 2,000 players, the API's memory grows by at most 0.1 MB a
player, and the CPU seconds per player grow at most 1.5 times. Longer times alone are no fault: they come
from the handshakes of everybody at the same moment.
