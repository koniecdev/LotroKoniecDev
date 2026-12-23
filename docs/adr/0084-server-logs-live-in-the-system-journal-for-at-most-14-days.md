# ADR-0084: Server Logs Live in the System Journal for at Most 14 Days

**Status:** Accepted
**Date:** 2026-12-23
**Decision-makers:** Solo maintainer (ticket #1072, owner decision of 2026-12-23 on the issue)
**Related:** `compose.hetzner.yaml`, `scripts/hetzner/bootstrap.sh` (`ensure_log_retention`),
`.github/workflows/deploy.yml`, `scripts/tests/hetzner-bootstrap-log-retention.tests.sh`,
`scripts/tests/hetzner-deploy.tests.sh`, `PrivacyPolicy.cshtml` section 07; ADR-0034, ADR-0050 §7–8;
tickets #1072, #1534 (this ADR replaces its owner decision of 2026-11-23), #1205

## Context

The privacy policy says that technical logs, IP addresses included, are kept for at most 30 days.
On 2026-12-22 both servers broke that promise:

- **Containers.** Docker's default log driver (`json-file`) keeps a container's log until the
  container is replaced. A deploy only reloads Caddy, so its log went back to 2026-11-17. `auth-api`,
  `tms-api` and `frontend` log addresses too, on purpose: wrong passwords, refused tokens and data
  exports need them.
- **The server itself.** The firewall writes every blocked packet to the system journal, and ssh
  writes every login attempt. Prod's journal went back to July. `rsyslog` copied the journal into
  text files under `/var/log`, which it keeps by count, not by age. Some of the blocked packets come
  from real visitors: until #1801 the site offered HTTP/3, whose port is closed.

`json-file` and Docker's `local` driver limit size, never age. Caddy writes about 43 KB a day, so the
usual limit of 3 files of 10 MB would hold almost two years.

Loki already deletes after 14 days (ADR-0050 §8). Prod's server backups keep a copy of the disk for
about 7 more days.

## Decision

### 1. Every log on a server goes to the system journal

- All services of `compose.hetzner.yaml` use Docker's `journald` driver, the one-shot ones too.
- fail2ban logs to the journal.
- rsyslog is removed, with the text copies it left in `/var/log`. Its package also writes the
  `/var/log/dmesg*` files.

One store with one age limit is easier to keep right than a limit per file. `docker logs` and Alloy
read the journal through Docker, so Loki gets the logs as before.

### 2. The journal keeps at most 14 days and 1 GB

`MaxRetentionSec=14day`, `MaxFileSec=1day`, `SystemMaxUse=1G`. With the backups, the oldest copy of a
line is about 22 days old, so a missed backup rotation still fits into 30. 14 days of logs need about
350 MB per server today. 1 GB replaces the 500 MB of #1534, because the containers' logs now share
the space, and a full journal shortens the history without a warning.

`SplitMode=none` puts every user's lines into the one system file. journald rotates only the file it is
writing, so with a file per user, the old lines of a user who went quiet would never be deleted. The
cost is that only root can read the journal, `deploy`'s own lines included.

### 3. CD refuses a server that does not have the limit

`bootstrap.sh` sets the limit, and a person runs it. Without it, the containers' logs would go into a
journal with no age limit, and nothing would show it. So before its first change on the server,
`deploy.yml` looks for the 14-day limit in the file `bootstrap.sh` writes, and stops when it is not
there. A refused deploy leaves the server as it was and adds no new case of #1205.

The step in `bootstrap.sh` writes that file last, so it proves the whole step. With rsyslog still on the
server, the containers' lines would also go into its text files, which it keeps for weeks.

### 4. Two exceptions

- **The guest stack's containers** on the same servers. Their logs are set up in that stack's own
  repo.
- **The system's list of logins** (`wtmp`, `lastlog`). Only people with an ssh key are on it, never
  visitors. The list of failed logins (`btmp`) is empty on both servers: this version of sshd does not
  write it.

The monitoring containers keep their size limits and stay out of the journal. They log no visitor's
address.

## Consequences

### Positive

- The promise no longer depends on how often we deploy or how much a service logs.
- One command reads everything: `journalctl`, with `CONTAINER_NAME=…` for one container.
- None of our logs can fill the disk.

### Negative / Accepted Trade-offs

- ssh logins, bans, firewall lines, backup runs, crashes and restarts older than 14 days are gone. The
  journal is not sent to Loki, so there is no other copy.
- All logs share 1 GB, so a flood of web requests can push out older ssh history.
- journald takes about 10,000 to 35,000 lines per 30 seconds from all containers together (it depends
  on the free disk space) and drops the rest, so they reach neither `docker logs` nor Loki, and an
  alert that counts them can miss them. The busiest measured 30 seconds on prod had about 700 lines, so
  the default limit stays.
- Everything Caddy logs has the priority "error" in the journal, because Caddy writes to stderr only.
- The first deploy with this change recreates every container, Caddy too, so all sites on the server
  are down for about 20 seconds. A rollback of that deploy does it once more and brings back
  `json-file` until the next good deploy.

## Alternatives Considered

### A. A size limit per container

The ticket's first idea. The limit could be small enough to hold less than 14 days today (300 KB for
Caddy). But the age would then depend on how much a service logs, and nobody would notice when that
changes. It also leaves the server's own logs. Rejected.

### B. Delete old log files on a schedule

Docker's documentation says that no other tool should touch the files of `json-file`. Rejected.

### C. Take the address out of Caddy's log lines

The address is also in the `X-Forwarded-For` header and inside error texts, and the apps' and the
server's own logs stay as they are. Rejected.

### D. Never log an address

It would remove the problem. But the lines about wrong passwords, lockouts and refused tokens are
worth little without the address. Rejected.

### E. Make `journald` Docker's default on the server

No service could forget the line. But it needs a restart of Docker, which stops every container, it
changes the guest stack from our side, and it does not change containers that already exist. A test
over the compose file does the same job. Rejected.

### F. One central journal with a limit of 21 days or more

More history, but one missed backup rotation would break the 30 days. Rejected.

## Implementation Notes

- `ensure_log_retention` can run alone on a live server and changes nothing on a second run. The
  runbook (Gotchas) has the commands, the checks and how to undo it.
- When journald does not restart or rotate, or the run is cut off, the leg removes its file again,
  because CD takes the file as the proof that the whole leg is done.
- A new service in `compose.hetzner.yaml` needs the line `logging: *journald-logging`.
  `hetzner-deploy.tests.sh` fails without it.
- `compose.prod.yaml` stays on Docker's default driver. It runs on developers' computers, and Docker
  Desktop has no journal.

## References

- ADR-0034 (the servers), ADR-0050 §7 (one path from the apps to Loki) and §8 (14 days in Loki).
- #1072, #1534, #1205.
- [Docker: journald logging driver](https://docs.docker.com/engine/logging/drivers/journald/),
  [Docker: json-file logging driver](https://docs.docker.com/engine/logging/drivers/json-file/),
  [journald.conf(5)](https://www.freedesktop.org/software/systemd/man/latest/journald.conf.html).
