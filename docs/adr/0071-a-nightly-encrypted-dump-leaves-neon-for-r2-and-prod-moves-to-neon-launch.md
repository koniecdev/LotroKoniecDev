# ADR-0071: A nightly encrypted dump leaves Neon for R2, and prod moves to Neon Launch

**Status:** Accepted
**Date:** 2026-11-12
**Decision-makers:** Solo maintainer (owner decision recorded in #688, 2026-11-12)
**Related:** [ADR-0014](0014-production-database-on-neon.md) (Neon is the database),
[ADR-0023](0023-forward-only-n-1-backward-compatible-migrations.md) (restore is the safety valve),
[ADR-0034](0034-hetzner-vps-instead-of-azure-container-apps.md) (the boxes; its alternative E),
[ADR-0050](0050-the-observability-backend-runs-on-the-staging-box.md) (where the alert runs),
[ADR-0065](0065-an-account-erasure-reaches-the-outbox-and-the-translation-system.md) (erasure);
tickets #688 (SEC-10), #336 (MIGR-01), #339 (MIGR-04), #50 (per-row history), #1332

## Context

Until now the only way back for the databases was Neon itself: point-in-time restore over a
6-hour window (the Free plan's limit) and one snapshot branch that each deploy makes before the
migrator runs. The runbook accepted that because the data could be re-created by hand, and named
the trigger to revisit it: the first real translators. That trigger fired on 2026-11-11, when an
outside translator started working on prod (#1332). His work cannot be typed in again.

Three kinds of loss are not covered by a 6-hour window:

- damage noticed late: a hijacked translator account that changes rows quietly for days;
- a bad migration older than the latest deploy (the snapshot covers only the latest one);
- losing Neon itself: the account, the project, or the vendor.

Facts that shape the decision:

- The Free plan gives each project 5 GB of network transfer a month, and a `pg_dump` from outside
  counts in full; compression does not help, it happens after the data left. Past 5 GB Neon stops
  the project's database until the next billing period. The translation database holds about 800,000
  rows, so one dump moves about 0.2 GB: a nightly dump alone is about 6 GB a month.
- The Free plan also stops the database after 100 CU-hours a month. Anyone who keeps it awake
  (traffic every few minutes) stops prod in about 16 days. On a paid plan the same load costs money
  instead.
- Neon's Launch plan has no minimum fee: $0.106 per CU-hour, $0.35 per GB-month of storage,
  $0.20 per GB-month of restore history, 500 GB of transfer included, and a history window of up
  to 7 days. Plans apply to a whole Neon organization.
- The database connection strings live in the prod box's `.env` and nowhere else. GitHub holds no
  database secret.
- The wiki says a restore of the whole database is no answer to a mistake, because it would also
  undo what happened since, an account deletion included (`Import-do-TMS`, "Ponowny import").

## Decision

### 1. Prod moves to Neon Launch; staging stays free

The production projects stay in the current Neon organization, and that organization moves to
the Launch plan. The staging projects move first to a new free organization: a transfer keeps the
connection string, so nothing goes down, and Neon does not move a project from a paid organization
to a free one. Settings on each production project: autoscaling with a maximum of 0.25 CU, scale
to zero on, a history window of 7 days (Launch starts at 1 day). The organization gets a spending
notification at $25 a month.

Why: the nightly dump needs more than 5 GB of transfer, and Launch gives 500 GB. It also turns two
ways to stop prod (too much transfer, a database kept awake) into a bounded cost: at 0.25 CU the
compute of one project costs at most about $19 a month even when it never sleeps. A normal month
is a few dollars. The 7-day history becomes the first step of every restore that it can reach.

### 2. A nightly encrypted `pg_dump`, run from the box's crontab

`scripts/hetzner/backup.sh` runs on the prod box as `deploy`, from its crontab, at 01:00 UTC. CD
copies it next to `deploy.sh` on every deploy, but it is not part of the rollback unit: it never
touches the running stack. For each database, auth first, it:

1. checks that a table which is never empty on prod has rows (`authsystem."Users"`,
   `translation."Translations"`), so a connection string that names an empty database fails
   instead of filling the bucket with empty dumps;
2. runs `pg_dump --format=custom` in a `postgres` container pinned by digest (it gets the prod
   password) against the direct host (a pooled `-pooler` host is turned into the direct one);
3. has `pg_restore` read the whole dump, so a file that is not a complete archive never counts;
4. encrypts it with `openssl enc -aes-256-cbc -pbkdf2 -iter 600000` under `BACKUP_ENCRYPTION_KEY`,
   then decrypts it again and compares the bytes;
5. uploads it with `curl --aws-sigv4`, then reads the object's size and ETag (the MD5 of a
   single-part upload) back. The read-back decides, not the upload's exit code: a retry after a
   lost answer is refused by the bucket lock (§3) even though the object landed.

Only when every database landed does it write `lotro_backup_last_success_timestamp_seconds` into
a Prometheus text file. Auth goes first, so the auth dump is never newer than the translation dump.
An account erased between the two dumps is then still present in the auth dump, still waiting for
its deletion, and the erasure is done again after a restore (§6). The other order could restore an
erased account's translator profile with nothing left in auth to erase it again.

Why the box and not a scheduled GitHub workflow: the box already holds the connection strings, a
workflow would need a second copy of prod secrets in GitHub, and the `production` environment asks
for a reviewer, which a scheduled job cannot pass. Docker gives the box `pg_dump` without
installing anything.

### 3. A dedicated R2 bucket per environment, with its own token

The dumps go to Cloudflare R2, EU jurisdiction, in a bucket that holds nothing but dumps
(`lotro-backups-prod`), with an API token that can read and write that bucket only. A bucket lock
keeps every object for 29 days, so that token cannot delete a recent dump: whoever takes over the
box cannot wipe the backups along with the database. A third vendor means that losing the Neon
account or the Hetzner account does not take the backups with it.

### 4. Every object is ciphertext; the key lives on the box and in the password manager

AES-256 under one key per environment. Cloudflare holds only ciphertext. The key is on the box,
which already holds the database credentials, so a key there does not widen what a box compromise
exposes. A second copy sits in the owner's password manager: it is the one secret in the box `.env`
that cannot be minted again, because without it every dump is unreadable.

### 5. Retention: 30 days, as a lifecycle rule on the whole bucket

"Delete objects 30 days after upload" on the bucket: no script deletes anything, and with a bucket
that holds only dumps there is no prefix filter to get wrong. The privacy policy states the period.
An erased account's data therefore stays in encrypted dumps for up to 30 days after its erasure.

The terms keep their sentence that personal data are anonymised for good once an account is
deleted (owner, 2026-11-13). That holds in the service. The privacy policy, which the terms point
to, describes the encrypted copies, their 30 days, and the erasure a restore does again. So the
terms do not change, and their § 9 notice 14 days ahead does not apply. Users hear about the
privacy policy change in one e-mail, sent after the new policy is live and before the first dump.

### 6. Restore copies rows back; it never replaces the prod database

Recovering from damage is: find the state before the damage in a scratch database (a Neon branch
at the minute before it while the 7-day history reaches; otherwise the last dump before it,
decrypted and restored into a scratch database), then copy back only the damaged translation rows
whose source has not changed since (the English text and its argument columns, everything an
import compares), then rebuild the translation file. A row the damaging account only approved keeps
its text and its author and loses only the approval, so honest work done after the copy survives.
The scratch database is removed afterwards, with its data volume. `Translators` and every auth
table stay as they are, so no erasure is undone.
A whole-database restore is for one case only, the loss of the Neon project. Then every erasure
done after the dump is done again, and every sign-in session is ended, before the site opens
(runbook → Database backups).

### 7. The alert reads the metric through the agent that is already there

The agent on each box exports `*.prom` files from `/opt/lotro/backups/metrics` through the
read-only root mount it already has. A Grafana rule pages when the last good run is older than
26 hours. It arms itself on the first good run, like the silent-box rule, so it can ship before
the bucket exists. When the metric disappears (the agent stops reading the folder), the rule pages
for 14 days, as far back as Prometheus keeps samples, and then goes quiet.

## Consequences

### Positive

- Damage noticed up to 7 days late is undone to the second; up to 30 days late, to the night
  before. Losing Neon costs at most one day of work.
- A failed night cannot pass as a good one: the metric is written last and only on full success,
  and the alert treats an old metric as red.
- Prod no longer stops at the end of a free allowance.
- No new secret in GitHub, and nothing installed on the box.

### Negative / accepted trade-offs

- **A bill.** A few dollars a month, about $19 per production project in a month where something
  keeps the database awake all the time. The spending notification only warns; it does not stop
  anything.
- **A night with the box down is a night without a backup.** The silent-box alert already fires.
- **A metric that disappears pages for two weeks, not for ever.** Arming that outlives Prometheus'
  15 days would need state outside Prometheus. Two weeks of pages is long enough to be seen.
- **A prod deploy during the dump can stall the site.** `pg_dump` holds a shared lock on every
  table until it ends, so a migration that needs an exclusive lock waits for it, and every query on
  that table waits behind the migration. The dump runs at 01:00 UTC and takes minutes; the runbook
  says not to approve a prod deploy in that window. A migration that waits for a lock without a
  limit is older than this ADR; #1357 gives it a limit and then removes this window.
- **When the staging box is down, nothing alerts**, this rule included. That gap is the runbook's
  "Not done yet" item, not new.
- **Retention is a dashboard setting** nothing in the code can see. The wiring step reads it back.
- **CBC has no integrity check of its own.** Changing an object needs the bucket's write token, the
  upload is read back, and a changed object fails at `pg_restore`.
- **One day of steps between dumps.** Rows written after the last dump and outside the history
  window are gone in a Neon loss.

## Alternatives considered

- **A nightly dump on the Free plan.** About 6 GB a month against a 5 GB limit: the dump itself would
  stop prod. Rejected.
- **A weekly dump on the Free plan.** Fits the limit, but losing Neon costs up to a week of work,
  and a database kept awake still stops prod. Rejected by the owner.
- **Dumping only rows changed since the last night, plus a weekly full dump.** Fits the Free plan,
  but a restore becomes a merge of many files that relies on every write moving `UpdatedAt`, and
  nobody has run it. Rejected.
- **Logical replication to another provider.** It counts as transfer, keeps the compute awake, and
  copies the damage along with everything else. Rejected.
- **Per-row history (#50).** It removes the late-noticed vandalism case properly and stays planned;
  it does not cover losing Neon or a bad migration. A complement, not a replacement.
- **Postgres on the box.** No allowance to run out of and no cold starts, but the box stops being
  disposable, point-in-time restore becomes our own WAL archive, and two prod databases share 4 GB
  with both app stacks. ADR-0034 (alternative E) rejected it while the backups would have shared the
  apps' failure domain; with dumps in R2 that half of the argument is gone. It is a separate
  decision, with real Neon numbers in hand, and is not needed for this one.
- **Hetzner Object Storage.** Hetzner is already a listed recipient, but the backups would sit in the
  same account as the boxes, for about €5 a month. Rejected for R2's independence.
- **`age` or a public-key scheme, so the box cannot decrypt.** The box already holds the live
  database credentials; it would add a tool and a second key to the restore. Rejected.
- **Streaming `pg_dump | openssl | curl` with no file on disk.** The read-back needs the size and MD5
  of what was sent, and a broken pipe would leave a partial object. The files live in
  `/opt/lotro/backups/work` (on disk; `/tmp` is RAM on these boxes) for seconds. Rejected.

## Implementation notes

- `scripts/hetzner/backup.sh`, its suite `scripts/tests/hetzner-backup.tests.sh` (pr-verify and
  ci), the classifier's guard inputs, and `deploy.yml`, which copies the script and creates the
  metrics folder on every box.
- `.docker/observability/alloy/config.alloy` (the `textfile` block) and
  `.docker/observability/grafana/provisioning/alerting/lotrokoniecdev-alerts.yaml`
  (`lotro-backup-missing`). Both were deployed by hand; since #1910 CD deploys them (ADR-0050).
- `.env.hetzner.example`: `BACKUP_ENCRYPTION_KEY`, `BACKUP_R2_ACCOUNT_ID`, `BACKUP_R2_BUCKET`,
  `BACKUP_R2_ACCESS_KEY_ID`, `BACKUP_R2_SECRET_ACCESS_KEY`.
- The privacy policy, sections 04 and 07, pinned by `PrivacyPolicyPageTests`.
- `docs/deployment/runbook.md` → "Database backups": the Neon plan, the wiring, the restore drill and
  the procedures. The Neon plan change and the crontab line are owner steps on the live systems.

## Amendment (2026-11-16, #1378): a bad-migration restore replaces the prod branch too

§6 says that a restore never replaces the prod database, and that a whole-database restore is for
the loss of the Neon project only. There is a second case: a Neon branch restore after a bad
migration (ADR-0023 §5) rewinds the whole prod branch, auth included. Its procedure saves auth before
the restore and puts it back afterwards (ADR-0023, amendment of 2026-11-16), so no deletion or
cancellation made after the restore point is undone, and it sends every erasure to the translation
system again.

The redo after the loss of the Neon project changes too:

- A cancellation made after the dump is redone even when the restored row has no deletion waiting,
  and an e-mail change undone after the dump is redone with it.
- Three sources name what happened after the dump, in this order: Brevo's mail log (kept with no
  time limit unless a retention rule shortens it; Brevo's help names no limit per plan, so for the
  Free plan this is inferred, not stated), Loki (14 days, best effort), and, when neither
  reaches back to the dump, one e-mail by hand to every account, asking anyone who deleted their
  account since the dump to do it again (owner decision, 2026-11-15).
- Every erasure message is sent again, because the translation dump may still hold a name that was
  erased after it.
- A cancellation that no source shows any more stays a known gap, listed in the runbook under
  "Still not covered".

## Amendment (2026-12-07, #1595): a second copy that its own account cannot delete, and a copy of the code

### Why

Someone who takes over the maintainer's computer controls every account the backups depend on. An
admin of the Cloudflare account can remove the R2 bucket lock rule and then delete the dumps
([Cloudflare: bucket locks](https://developers.cloudflare.com/r2/buckets/bucket-locks/)). The same
person can delete the Neon project and the servers. §3 protects the dumps from the box's token,
but not from the storage account itself. Its alternatives never weighed that threat, nor storage
that even its own account owner cannot delete from. Also, the encryption key had no copy outside
the maintainer's own systems, and the code and the wiki lived only on GitHub and on his disk.

### Decision

1. **A second place: Backblaze B2.** A private bucket in the EU Central region (Amsterdam), with
   Object Lock in compliance mode and a default retention of 29 days. In compliance mode no user,
   and not even the account owner, can remove the lock or delete a version before the lock ends
   ([Backblaze: Object Lock](https://www.backblaze.com/docs/cloud-storage-object-lock)). Every dump
   goes to R2 and to B2 under the same name. A lifecycle rule hides a file 29 days after upload and
   deletes it one day later. Lifecycle rules run once a day, so a dump is gone 30 to 32 days after
   upload; the privacy policy says "within two days" after the 30.
2. **What the lock does not cover: closing the account.** Backblaze names closing the account as the
   only way out of a compliance lock, and closing it deletes every file. So the B2 account is kept
   apart from the accounts it protects: it signs in with its own password and second factor, never
   through another provider's sign-in; its e-mail and recovery codes are not reachable from any of
   the other accounts; its sign-in is used only from a device that is not the maintainer's main
   computer; and it is never on the paper sheet (item 11). This is the one hole left, and only
   someone signed in to that account can use it.
3. **The box key cannot delete.** It has `listFiles`, `readFiles` and `writeFiles` on that bucket
   only, made with `b2_create_key`. The console's ready-made key types do not document their
   rights, and "Read and Write" includes deleting. Without `writeFileRetentions` and
   `writeFileLegalHolds` the key also cannot lock a dump for years, past the 30 days the privacy
   policy states. A key limited to one bucket cannot change bucket settings at all
   ([Backblaze: application key capabilities](https://www.backblaze.com/docs/cloud-storage-application-key-capabilities)).
4. **What a holder of the box can still do.** Add new versions under a dump's name (validly
   encrypted, because the box holds the key), hide files, upload old dumps again so they live past
   30 days, fill the bucket, use up the day's free download, and write the success metric without
   uploading anything. Nothing on the box can delete a version or shorten its lock. The answers: the
   restore picks a version by its upload time, never "the newest" (runbook → "Restore with nothing
   but the paper sheet"), the owner's check (item 5), and the free tier as the cap (item 6).
5. **The owner checks B2 by hand every two weeks** (Owner decision on #1595, 2026-12-07), from a
   device that is not his main computer: the newest dump of each database must be from the last
   night and about its usual size. The alert cannot do this, because the box writes its metric.
   When someone stops or hides the uploads, the owner therefore learns of it at least about two weeks
   (29 − 14 − 1 days) before the last good copy is gone. The check does not catch a forged dump of
   the usual size.
6. **The free tier is the spending cap.** The account has no payment card while the data fits in
   B2's free 10 GB (about 3 GB today). The console then shows the free limits as caps: 10 GB stored,
   1 GB of download a day, 2,500 Class B and 2,500 Class C calls a day, with alerts to the account's
   own e-mail. A hostile box can fill at most 10 GB, after which every upload fails and the alert
   pages. A cap on a paid account needs a card, and a hostile box could then run up a bill nobody
   can delete.
7. **Every read-back is a download.** In both places the run downloads the object it just sent and
   compares the bytes. B2 encrypts every upload on its side (SSE-B2, which cannot be turned off for
   new uploads since 2026-09-14) and documents no ETag for that case, and one path for both places
   is simpler than two. This replaces step 5 of §2. A B2 upload also sends its `Content-MD5`.
8. **Dumps first, then uploads.** Both databases are dumped, auth first as §2 says, before the first
   upload starts, so slow uploads to two places never push the second dump and its table locks later
   into the night. The encrypted files now stay
   in the work folder until both uploads end: minutes, not the "seconds" that the alternatives
   above name.
9. **A box without its B2 keys stops before any dump, R2 included** (#1595). A night with one place
   is a failed night, and a run that skipped B2 in silence would hide that.
10. **The repository and the wiki are copied too.** After the database lock is released, under a
    lock of its own, the run clones the branches and tags of both public repositories, packs each
    into a git bundle, verifies it inside its clone and sends it to B2 under `repo/` and `wiki/`. Not
    encrypted: both are public. Not a `--mirror` clone: GitHub adds a ref under `refs/pull` for every
    pull request, from any fork, so anyone could grow a bundle that B2 locks for 29 days until the
    free 10 GB are full and the dumps fail too. The wiki stays editable by collaborators only, a
    GitHub setting the wiring reads back, for the same reason. `git bundle verify` checks only the
    header, and it needs a repository; a clone of the bundle and `git fsck` are the real proof,
    which the paper drill runs. git runs in
    `alpine/git` pinned by digest (ADR-0076, amendment of 2026-12-07), as `deploy`'s user, with no
    capabilities and only its work folder mounted: it never sees `.env`, while it reads data that
    anyone who can push to the repository controls. A stalled transfer stops after a minute below
    1 kB/s. The copy has its own metric and alert, it runs on a night a database failed too, and
    neither part can change the other's metric.
11. **The paper sheet.** It holds the encryption key, the B2 endpoint and bucket, a read-only "paper
    key" (`listFiles`, `readFiles` on that bucket) and the first commands. The runbook's "Restore
    with nothing but the paper sheet" runs on a clean computer that has none of the maintainer's
    accounts, and streams the decrypted dump, so nothing plain is written to disk.

### Consequences

- A takeover of every other account cannot delete the dumps already in B2 for 29 days, and the code
  and the wiki survive the loss of the GitHub account.
- New owner work: the two-weekly check, and a paper drill after the wiring and every few months.
- A restore from B2 is limited to 1 GB of download a day while the account has no card. A day's
  dumps are about 40 MB.
- The B2 wiring is in the console and in one-off key commands; nothing in the code can see it. The
  wiring steps read it back.
- CD copies `backup.sh` to the box before each rollout, also when the rollout then fails, and the
  rollback does not take it back (§2: it is not part of the rollback unit). With the B2 keys on the
  box, a red deploy of this change would start the uploads to B2 while the old privacy policy is
  still live, so that one deploy keeps a copy of the old script and puts it back when it ends red
  (runbook → B2 wiring, step 8).

### Alternatives considered

- **Storage that no single person can delete from, the account owner included.** It needs a second
  party: a second person with an account of their own, or a machine outside all of the maintainer's
  accounts that pulls the copies. There is none today, so an account kept apart with a compliance
  lock is the closest design.
- **B2 only, R2 dropped.** Less code and one recipient fewer, but R2 still covers the loss of the B2
  account or a Backblaze outage. Rejected.
- **git installed on the box instead of a container.** git already ships in the server image, but
  the container keeps `.env` and the rest of the box away from a clone of data an attacker may
  control. Rejected.
- **A separate script and crontab line for the repository copy.** It needs a `deploy.yml` change and
  another owner step. Releasing the database lock inside the same run gives the copy its own lock,
  so a slow GitHub never costs a dump. The one case it does not separate: a database part that hangs
  keeps its lock, so the next night copies no repository either; both alerts page then. Rejected.
- **The console's "Read and Write" key for the box.** It can delete. Rejected.
- **R2 still uploads when the B2 keys are missing.** One more copy on such a night, but the ticket
  chose refusal (item 9).
- **A spending cap set in the console.** It needs a payment card, which item 6 avoids.

Implementation: `scripts/hetzner/backup.sh` and its suite, `scripts/ci/list-third-party-images.sh`
and its self-test, the alert rule `lotro-repo-backup-missing` (ADR-0050), the privacy
policy sections 04 and 07 with `PrivacyPolicyPageTests`, `.env.hetzner.example`, and the runbook →
"Database backups".
