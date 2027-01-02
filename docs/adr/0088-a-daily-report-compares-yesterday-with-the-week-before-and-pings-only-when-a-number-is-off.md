# ADR-0088: A Daily Report Compares Yesterday with the Week Before and Pings Only When a Number Is Off

**Status:** Accepted (§9 amended 2027-01-02, #1693: the split is built)
**Date:** 2026-12-24
**Decision-makers:** Solo maintainer (ticket #1692, owner decisions of 2026-12-11 in the ticket and of
2026-12-23 on the issue)
**Related:** `.docker/observability/report/day-numbers.sh`, `scripts/watch/daily-report.sh`,
`scripts/watch/daily-report.conf`, `compose.observability.yaml`, their self-tests in `scripts/tests/`,
runbook → "The daily report"; ADR-0050, ADR-0051, ADR-0072, ADR-0084; tickets #1692, #1693, #1694,
#1695, #1697

## Context

An alert rule fires when one number crosses one fixed line. It cannot see "four times more than on a
normal day". On 2026-12-17 one path of the website answered 595 requests with 400, after 6 to 65 on the
days before, and no rule saw it: the rules count only 5xx answers and error log lines. Slow pages and a
disk that fills a little every day are invisible in the same way.

More rules would mean more mails, and most alert mails already need no action (#1693).

Facts that limit the choice:

- Prometheus, Loki and Grafana run on the staging server and hold the data of both servers (ADR-0050
  §1). Loki keeps 14 days, Prometheus 15.
- Loki may use 192 MiB of memory. A query costs memory on top of taking logs in, and ADR-0051 already
  had one container killed that way.
- A Loki query that counts by path fails above 500 different paths. Scanners asked for more than that on
  5 of 13 days.

The owner decided that the report runs on his computer (Linux and Windows), that it is a file, that the
phone gets a message only when something is off, that no AI takes part, and that the message goes to a
private Discord channel.

## Decision

### 1. A command on the server gives the numbers of one day, and the computer does the rest

`day-numbers.sh` takes one date and prints that Polish calendar day as lines of text: group, name,
value. It knows no rule. `daily-report.sh` on the computer keeps those files for 14 days, compares a day
with the mean of the 7 days before it, writes the report and sends the message.

So the server reads each day once, a new rule needs no deploy on the server, and a dead server is
noticed, because the computer is the one that asks.

The output is tab-separated text, not JSON, because Git Bash on Windows has no `jq`.

### 2. A user and a key that can do only this

The command runs as `lotro-report`, a user in no group. Its `authorized_keys` line is
`restrict,command="bash /opt/obs/report/day-numbers.sh"`, so the key gets no shell, no file copy and no
port forwarding. The client sends the date as its command, and the script accepts one real date in the
last 14 days and nothing else.

It is not `deploy`, because `deploy` may use Docker, and that is the same as root. A mistake in the
script would then open the whole server.

For that user, Loki and Prometheus are published on `127.0.0.1`, as Grafana already was. This opens
nothing new: every user on the server could already reach both by their container address.

### 3. It reads Prometheus and Loki, never Grafana

Which alerts were active, and which alert mails failed, comes from Grafana's own log in Loki: the lines
`Sending alerts to local notifier` and `Notify for alerts failed`. Grafana's API would need an admin
login inside this command. Its history also misses an alert that started before midnight and kept
firing, and its counter of failed mails starts at zero with every restart.

A Grafana version that words these lines differently would leave the two rows empty with no error. The
runbook has a check for it in the steps for a new Grafana minor.

### 4. Small reads, and a Go memory limit for Loki

The command reads Loki in slices of two hours, one query at a time, and the computer waits a minute
between two days. That alone was not enough. On the live server, reading one day still took Loki from
about 60 % to as much as 85 % of its memory limit, because Go frees memory late.

`GOMEMLIMIT: 140MiB` on the Loki container makes Go free it in time. In a local test with two days of
made-up logs and the same 192 MiB limit, reading a day took Loki to 136 MiB without it and to 117 MiB
with it, and the answers were the same. Lower values for Loki's own query limits (`max_concurrent`,
`max_query_parallelism`, `tsdb_max_query_parallelism`) changed nothing (138 MiB). The live Loki holds
about 59 MiB of objects, so 140 MiB leaves enough room.

Strangers choose the paths, so their size counts too. A path can have 8,000 characters, and Loki cannot
send back an answer of more than about 6 to 10 MiB: with 1,300 such requests in two hours the day could
not be read at all. So Loki cuts every path to 200 characters before it answers. With that, 4,900
requests with 7,900 characters each are read like any other slice.

### 5. What could not be read is never a zero

- Loki or Prometheus gives no usable answer: the command prints nothing and fails. A report is complete
  or it is not there.
- The last line of a day is `end`. ssh reports success on a full disk too, so without this line a day
  that was saved only in part would count as whole.
- Prometheus answers but has no series for a server, an app or a backup: the value is `?`.
- A log source wrote less than one line in two minutes over a slice: `log-gap` counts it. The health
  checks alone write about 240 lines in two hours, so this is a break in the logs and not a quiet site.
  When every slice of the day has a break, every count from that log is `?`.
- Prometheus has no metrics of a server for a part of the day: `metric-gap` counts the minutes. It pings
  above an hour, because the peaks of that day come only from what is left.
- More lines in a slice than Loki returns: `request-lines-cut` counts it.

Each of these pings. A silent server leaves dozens of `?`, so the message puts them into one line.

An earlier day is left out of the usual value only for the numbers it did not know. A day with a break in
the log of one app still counts for the other apps. Without this, one number that stays unknown for a
week would switch off every comparison.

### 6. The rules are in a config file, one for each group of numbers

`daily-report.conf` gives every group a rule: `jump <factor> <floor>`, `above <n>`, `below <n>` or
`off`. The start values are the ticket's: more than 3 times the 7-day mean and at least 10 more, or one
of the fixed lines. They were replayed on the real days 2026-12-14 to 2026-12-23, each against the days
before it. They flag the wave of 400 answers on 14, 17 and 19 December and stay quiet on the other seven
days. On 18 December the wave was still there, with 310 answers after a mean of 109, just under three
times that mean. These differ from the ticket's rule, because it would ping on a normal day:

| Group | Rule | Why |
|---|---|---|
| Good answers and redirects for each app | `jump 3 10000`, `jump 3 2000` | on 15 December the translators worked a lot: 8,919 good answers after a mean of 1,868. A crawler that reads the whole site would still show |
| Refused requests (other 4xx), for each app and path | `jump 3 20` | the same busy day had 18 on the sign-in server after a mean of 4.5 |
| 401 and 404 for each app | `off` | scanners tripled them on 4 of the 10 replayed days |
| 401 and 404 for each path | `jump 3 200` | a scanner asked for one path up to 150 times in a day |
| Saves and overwrites for each translator | `off` | a busy day is good news, and #1693 deletes the alert about it |
| Sent mails, swap, CPU, lowest free memory, free disk | `off` | a rise is no problem, or #1693 says "report only" |

Memory of a monitoring container means its use without the file cache
(`usage - active_file - inactive_file`). The number our alert uses counts the file cache too. It
crossed 90 % on 4 of 14 days with nothing wrong, because the kernel gives that cache back when it needs
to. The resident set (RSS) would miss memory that the kernel holds for the container.

Good answers and redirects come from Prometheus, without the health checks, which are about nine of ten
good answers and would hide a real change. Error answers are counted from the log lines that the command
reads anyway. Prometheus counts them too low: its `increase()` leaves out the first value of a new
series, and every path with a new error is one. On 14 December it gave 36 for an app where one path
alone had 65.

### 7. The computer: an hourly start, and a file as the sign that a day is done

A systemd user timer, or a task in Task Scheduler, starts the script every hour from 07:10. A run with
nothing to do ends at once, so the hourly start is also the retry. A day is done when its report file is
there. Missed days are written by the next run, up to 13 of them. An earlier day that cannot be read does
not hold a report back, unless fewer than 3 are left: nothing would be compared, and a written report is
never compared again.

`install` copies the script and the rules into the report folder, and the timer runs that copy. The
checkout of this public repo can stand on any branch: on an old one that has no such script, which would
end the reports with no message, or on the branch of a stranger's pull request, whose code would then run
with the owner's rights.

A message that Discord did not take waits in a folder for the next run. Lines of several days go into
one message, the worst first, and its last line names the days that did not fit. Lines older than the
reports are dropped. When a report cannot be made, the phone gets one message a day that says why.

### 8. What may leave the computer

The report holds account ids. It stays on the computer, and nothing from it goes to an issue or a pull
request. The phone message is built apart from the report. In code, whatever the config says, a
translator's id becomes "a translator", and only plain letters, digits and a few signs pass, so a
stranger's path cannot form a link, a mention or JSON. The server already replaces IP addresses and ids
inside paths. The lines go to Discord as a code block, in which it makes no links and no invite cards.
The computer takes a day from the server only when every value is a number, a time, `?` or `-`. The report
shows every name as code, so a viewer loads no picture or link from it. The
webhook address is a secret: it is in a file outside the repo, and curl gets it on stdin.

### 9. Two kinds of alerts

This is the split that #1693 builds, from the owner's decision in that ticket. A rule that means
"someone must act now" sends a mail at once. Every other rule only shows in this report.

- **Mail at once:** a crash loop, the 5xx rate, a jump in error log lines, a missing database backup or
  repository copy, a server that went silent, less than 10 % disk, not enough memory on the live server,
  and two rules from other tickets: a program killed because memory ran out (#1393), and many wrong
  passwords or a reused sign-in token (#1695).
- **Report only:** not enough memory on the staging server, a container close to its memory limit, both
  swap rules, CPU, less than 20 % disk, a translator's save budget, a sign-in to an unconfirmed account.
- **Deleted:** more than 100 overwritten translations in 24 hours. The report shows saves and overwrites
  for each translator.

*Built on 2027-01-02 (#1693).*

- **How.** Every rule carries a level in its `severity` label: `page` mails, `warning` does not. One route
  in Grafana takes our own rules with `warning` and is always muted. A muted alert still fires, keeps its
  history in Grafana and writes the log line this report counts (§3). The route names our rule ids with the
  same pattern as the report, so nothing is muted that the report does not show: another project shares this
  Grafana, and its rules keep mailing. A rule with no level, or with an unknown one, mails.
- **Three rules are newer than the lists above (#1087), and all three mail.** For a parked message and a
  stuck account event the owner decided it on 2026-12-23. For a broker queue that nobody reads it is how
  that ticket shipped it, and it stays so; the owner was not asked about that one.
- **Not taken: a contact point that sends nothing.** Grafana cannot make one from a file: it does not start
  with an empty one.
- **Not taken: a mute for everything except `page`.** A rule with a misspelt level would then be silent.
- **What is weaker now.** When the query of a report-only rule breaks, no mail comes. The report shows the
  rule as it shows a real alert, and only Grafana's history tells them apart (runbook → "Which alerts
  mail").

### 10. Two new log lines in the apps

Two numbers were in no log. The translation API now writes one Information line for each saved
translation (event 1805, with the translator's id, as the overwrite line already does), and the sign-in
server one for each mail that the mail server took (event 3104, with the subject and no address).

The sign-in server also writes the line for a mail it gave up (2339) when the last try ends with an
exception. Before, only a try that failed in the normal way wrote it, so a mail that a database fault
stopped looked like one that was tried again. Such a mail waits in the dead-letter queue for 7 days. In a
rare case it was sent and only the note about it could not be saved.

## Consequences

### Positive

- A jump of any size is seen the next morning, with the path or the account it comes from.
- Alerts can stop mailing about things that need no action today, because they still have a place.
- A broken alert mail path is noticed, by a way that does not use mail.
- Tuning is one line in a config file and one `install`. It starts no build and no deploy.

### Negative / Accepted Trade-offs

- The report is a day late by design. Outages stay the job of the alerts.
- Nobody is told when the timer itself stops. A gap in the report folder is the only sign.
- Each computer system keeps its own files, so a computer that starts both Linux and Windows can send the
  same flagged day twice. A system that was not started for two weeks sends up to 13 old days.
- On a quiet day a missing stylesheet can stay under the 200 answers of the 401/404 line.
- Good answers and redirects come from metrics and can be a few too low.
- An alert that ends shortly after midnight can also show for the new day.
- A change to the script or to a rule works on a computer only after `install` ran there again.
- The usual value is a plain mean, so a big day makes the next 7 days a little less sensitive.

## Alternatives Considered

### A. Run the whole report on the staging server

No key, no timer on two systems and no missed days. But a dead server would then send nothing, which
looks like a normal day, the webhook address would be on that server, and the agent of #1694 runs on the
owner's computer anyway. Rejected, and the owner decided for his computer.

### B. Grafana rules that compare with the last 7 days

The least code. But each rule would read 7 days of logs on every check, a rule by path fails at 500
paths, no CI job tests the rule files, every tuning needs a deploy of the monitoring, and there is no file for
#1694 to read. Rejected.

### C. An ssh tunnel to Prometheus and Loki, with the queries on the computer

Less code on the server. But such a key can read every log line, addresses included, while the ticket
asks for a key that can run one report and nothing else. Rejected.

### D. Raise Loki's limit of 500 series

One line. But someone who asks for many made-up paths passes any limit, and that part of the report is
then empty. It would not lower the memory use either. Rejected.

### E. Saves for each translator from the database

Exact, with the full history. But it needs a login to the live database on another machine, which
ADR-0050 §3 avoids. One log line is cheaper. Rejected.

### F. Reports with holes when one source fails

It would show the disk on a day without Loki. But it adds a second way to fail, and holes in the usual
values for a week. Rejected.

## Implementation Notes

- The report user and its key are made by hand (runbook), not by `bootstrap.sh`: only one server needs
  them, and the key line has to be pasted anyway.
- The event ids the command reads are pinned to their constants in the apps by
  `scripts/tests/day-numbers.tests.sh`. A renamed property or a moved id fails there.
- `scripts/watch/daily-report.conf` is not a build input (`classify-changes.sh`), and a push that
  changes only that file starts no CI on `main`.
- CD deploys `/opt/obs` after its own smoke test (ADR-0050 §2, #1910), so a change to the command or to
  `compose.observability.yaml` works from the next staging deploy on.

## References

- ADR-0050 (where the monitoring runs), ADR-0051 (memory limits, and the container a query killed),
  ADR-0072 (the save budget and its log lines), ADR-0084 (14 days of logs).
- #1692 (this ticket), #1693 (which alerts still mail), #1694 (an agent that explains an odd number),
  #1695 (sign-in attacks), #1697 (the epic).
- [Go: a guide to the garbage collector, memory limit](https://go.dev/doc/gc-guide#Memory_limit),
  [sshd(8): `restrict` and `command`](https://man.openbsd.org/sshd.8#AUTHORIZED_KEYS_FILE_FORMAT).
