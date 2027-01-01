# Quality attributes

A quality attribute says how well the system works, not what it does: how fast, how safe, how cheap.
This page sets a limit for six of them, and says which quality wins when two conflict.

The limits, the order and the lines marked **(owner)** are the owner's decisions of 2026-12-29
(#1927), and only he changes them. The rest, such as how we measure and what counts as a break, is
our own working rule. The limits are targets for us, not a promise to users. When the system misses
one, the gap is in the system, not on this page.

| Quality | Limit | Today | What is missing |
|---|---|---|---|
| **Unplanned outage** | up to 24 hours | Met so far. The apps' own health checks had no gap of 5 minutes (Prometheus), and the daily check from outside was green every day, 15 to 28 December 2026 | Nobody has timed a new server built from zero. #1696 sets up a new staging server, a chance to time it. The database copies restored into a test database in 23 seconds (2026-11-15, #688) |
| **Deploy** | No number. People see the "we are back in a moment" page while the apps restart | Not met yet. The site is away for about 20 seconds (three deploys, December 2026, ADR-0034), and production (v0.17.1, 29 December 2026) does not show the page | It shows from the second deploy after v0.17.1 (#1349) |
| **Lost work**, worst case: the database vendor is gone | up to 6 hours | Not met. Up to 1 day (ADR-0071) | #1928, which waits for #1357 |
| **Speed** | 95% of page views in under 1 second, the home page too | Not met on the home page: 52%. Translation list 98%, editor 99% (15 to 29 December 2026, Prometheus) | #1924 and #1954. Measure again after their production deploy |
| **Capacity** | 100 translators a month and 2,000 players a day, on today's design | Players: holds, in a test on a copy of the system (1 January 2027, a 7 MB file with 65,000 approved texts; production had 32,165). Translators: not certain. With an approval every 10 seconds, far more than today, the slowest 5% of the editor pages would take 1.4 to 1.8 seconds on the server, and over 1 second without players too. 8 translators saved a text in 30 days (2026-12-29, production database) | #1980, then the test again (`scripts/load-test/README.md`). Before the whole game is translated: #1981. The test gives an estimate, and ADR-0064 says how sure it is |
| **Hosting cost** | up to 35 dollars a month | Not shown: the bill is private | The only warning mail watches the database bill alone (runbook → "Neon plan"). The servers come on top, so it can come too late |

## How to read the limits

- **Outage.** Planned stops do not count: a deploy, and the restart at night after a system update.
- **Deploy.** A deploy that also replaces Caddy, the program in front of our apps, shows no page.
  ADR-0034 lists this as a known limit, so one such deploy is not a break.
- **Lost work.** After a normal mistake we can go back to any second of the last 7 days (ADR-0071).
- **Speed.** A page view is a GET that answered 200, robots included. The answer to a form, such as
  a sign-in or a save, is not one, and neither are the import and downloads. Each page counts on its
  own, over the last 14 days, when it has 100 views or more. We measure on the server until the whole
  answer is sent, so the visitor's own connection is not in it. Redirects are not counted either, so
  a returning visitor whom the website signs in silently can wait longer than the number shows.
- **The home page.** The database still sleeps after 5 quiet minutes, and the API keeps the progress
  numbers in memory, so a visitor does not wake it (#1954). **(owner)** They are counted again after every
  write that changes one of them, while the database is awake, and after a start.
- **Cost.** The limit counts the servers and databases of everything the maintainer runs
  **(owner)**. Domains, mail, storage for copies and tax are not in it, and nobody has asked him
  about them. Only he sees the bill, so ask him before a plan adds a paid service, adds a new or
  bigger server, or keeps the database awake for much longer, unless he has already chosen it.
- **Capacity against cost.** Ask the owner when the bill comes close to the limit. **(owner)** No session
  sees the bill. The servers cost the same every month, so the sign is the warning mail about the
  database bill, once the owner sets it to a lower number. A click on „Graj” no longer asks the database
  whether the file has changed (#1941), so 2,000 players a day do not keep it awake by themselves. The
  first download of a new file, or after a restart, still wakes it (ADR-0064 lists every case). Nobody
  has measured the bill with that many players.

## When a plan breaks a limit

A plan breaks a limit when, after the change:

- we would miss a limit that we meet today, or
- we would be clearly further from a limit that we do not meet, or have not tested.

Then ask the owner before any code, unless an `Owner decision` in this ticket or another one already
accepts it.

Work near a missed or untested limit is not a break by itself, and neither is a fix that helps but
does not reach the limit yet. A doubt with no number and no clear reason is an assumption in the
plan, not a question.

A ticket that changes one of today's values updates its row after the deploy, once the new value is
measured.

## When two qualities conflict

The first one in this list wins. `CLAUDE.md` repeats the order, so change both.

1. security of accounts and personal data
2. the translators' work and the player's game file
3. simplicity for one maintainer
4. speed
5. uptime
6. cost

The order is for new choices and reopens no older decision. Cost is last, but its limit is hard: a
faster design that goes over it is a question for the owner. **(owner)**

## The speed query

Run it in Grafana → Explore as an instant query. It gives the share of views under 1 second for each
page. Rows of the sign-in server for `/` and `/connect/…` are calls from programs, not pages.

```promql
sum by (service_name, http_route) (increase(http_server_request_duration_seconds_bucket{
  deployment_environment="production", service_name=~"LotroKoniecDev.(Frontend|AuthSystem.API)",
  http_request_method="GET", http_response_status_code="200",
  http_route!~"/health.*|.*[.].*|", le=~"1|1.0"}[14d]))
/
(sum by (service_name, http_route) (increase(http_server_request_duration_seconds_count{
  deployment_environment="production", service_name=~"LotroKoniecDev.(Frontend|AuthSystem.API)",
  http_request_method="GET", http_response_status_code="200",
  http_route!~"/health.*|.*[.].*|"}[14d])) >= 100)
```
