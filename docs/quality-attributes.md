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
| **Speed** | 95% of page views in under 1 second, the home page too | Not met on the home page: 52%. Translation list 98%, editor 99% (15 to 29 December 2026, Prometheus) | #1924 |
| **Capacity** | 100 translators a month and 2,000 players a day, on today's design | Not tested. 8 translators saved a text in 30 days (2026-12-29, production database) | #716. It runs on a local copy, so it gives an estimate |
| **Hosting cost** | up to 35 dollars a month | Not shown: the bill is private | The only warning mail watches the database bill alone, and it can come too late (runbook → "Neon plan") |

## How to read the limits

- **Outage.** Planned stops do not count: a deploy, and the restart at night after a system update.
- **Deploy.** A deploy that also replaces Caddy, the program in front of our apps, shows no page.
  ADR-0034 lists this as a known limit, so one such deploy is not a break.
- **Lost work.** After a normal mistake we can go back to any second of the last 7 days (ADR-0071).
- **Speed.** Each page counts on its own: its views of the last 14 days, robots included, with 100
  views or more. We measure on the server until the whole answer is sent, so the visitor's own
  connection is not in it. Saves, the import and downloads are not page views.
- **The home page.** The database still sleeps after 5 quiet minutes. If the home page is still too
  slow after #1924, the API keeps the progress numbers in memory. That gets its own ticket then.
  **(owner)**
- **Cost.** The limit counts the servers and databases of everything the maintainer runs
  **(owner)**. Domains, mail, storage for copies and tax are not in it, and nobody has asked him
  about them. Only he sees the bill, so ask him before a plan adds a paid service, or a new or bigger
  server, unless he has already chosen it.
- **Capacity against cost.** With 2,000 players a day the database hardly sleeps, and the bill goes
  over the limit. Nothing is built for that now. Ask the owner when the bill comes close to the
  limit. **(owner)**

## When a plan breaks a limit

A plan breaks a limit when, after the change:

- we would miss a limit that we meet today, or
- we would be clearly further from a limit that we do not meet, or have not tested.

Then ask the owner before any code, unless he has already accepted it in this ticket or another one.

Work near a missed or untested limit is not a break by itself, and neither is a fix that helps but
does not reach the limit yet. A doubt with no number and no clear reason is an assumption in the
plan, not a question.

A ticket that changes one of today's values updates its row.

## When two qualities conflict

The first one in this list wins:

1. security of accounts and personal data
2. the translators' work and the player's game file
3. simplicity for one maintainer
4. speed
5. uptime
6. cost

The order is for new choices and reopens no older decision. Cost is last, but its limit is hard: a
faster design that goes over it is a question for the owner. **(owner)**

## The speed query

Run it in Grafana → Explore. It gives the share of views under 1 second for each page, without files,
health checks and answers other than 200.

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
