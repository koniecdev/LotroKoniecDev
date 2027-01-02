# ADR-0076: Third-Party Server Images Are Scanned Daily, and Every Exception Expires

**Status:** Accepted (amended 2026-11-24: Grafana gets patches only; amended 2026-12-07: a tenth
image, and the backup reader reads every image line; amended 2026-12-15: Dependabot moves every
server pin, and its pull request is scanned; amended 2026-12-24: a new Grafana minor needs more than
a clean scan; amended 2026-12-26: CD deploys the observability stack; see the amendments below)
**Date:** 2026-11-24
**Decision-makers:** Solo maintainer (ticket #1325, owner decision of 2026-11-24 on the issue)
**Related:** `.github/workflows/image-scan.yml`, `scripts/ci/list-third-party-images.sh`,
`scripts/tests/list-third-party-images.tests.sh`, `.github/trivy/`, `.github/dependabot.yml`,
`compose.hetzner.yaml`, `compose.prod.yaml`, `compose.observability.yaml`, `compose.backup.yaml`,
`scripts/hetzner/backup.sh`, `tests/Shared/RabbitMqImage.cs`; ADR-0012 (H1), ADR-0015 §3–4,
ADR-0050 §2, ADR-0060 §4, ADR-0067 §7, ADR-0070, ADR-0071; tickets #1325, #1326, #1001, #1521, #1739,
#1742, #1557, #1863, #1910

## Context

Our own four images are scanned when CD builds them (`cd.yml`) and again every day
(`image-scan.yml`, #1326). The images we take from other projects were never scanned. Dependabot
proposed new versions of Caddy only (#1001). On 2026-11-11 Trivy found fixable HIGH and CRITICAL
findings in all seven images #1325 lists, and nobody had been told.

Nine third-party images run on the servers:

- `compose.hetzner.yaml`: Caddy and RabbitMQ, deployed by CD on every merge.
- `scripts/hetzner/backup.sh`: `postgres`, which runs `pg_dump` every night with the prod password.
- `compose.observability.yaml`: Alloy, Loki, Prometheus, Tempo, Grafana and an `alpine` preflight
  check, deployed by hand (ADR-0050 §2).

On 2026-11-24, even the newest releases left fixable findings in five of the nine: `x/net` in Caddy,
Tempo and Prometheus, an old built-in Tempo in Grafana, and in `postgres` one `libxml2` package plus
26 Go standard library findings in `gosu`. So a scan that fails on every finding is red from its
first day, and stays red with nothing to do.

Trivy cannot tie an ignore entry to one image. An entry has `id`, `paths`, `purls`, `expired_at` and
`statement`. For a finding in a binary, `paths` is the path inside the image, and the same
`x/net` finding sits in Caddy and in Tempo. `trivy-action` takes one ignore file per step. Trivy also
drops a key it does not know without a word, drops an expired entry without a word, and never
expires an entry that has no `expired_at`.

## Decision

### 1. The daily scan covers every third-party server image and fails on a fixable finding

`image-scan.yml` gets a second half, next to our own images: one leg per third-party image, with
the same Trivy gate as `cd.yml` (`HIGH,CRITICAL`, `--ignore-unfixed`, exit code 1). A red run sends
the same e-mail as today. The legs scan for vulnerabilities only (`scanners: vuln`): a secret inside
a vendor's image is nothing we can rotate. They give Trivy no registry credentials, because these
are public Docker Hub images and the token would go to Docker Hub (ADR-0067 §7).

### 2. It reads what each environment deployed

`scripts/ci/list-third-party-images.sh --matrix` reads `compose.hetzner.yaml` at each environment's
deployed commit, the same commit the own-image half uses, and `scripts/hetzner/backup.sh` at prod's
only, because every box gets the file but only prod's crontab runs it. It reads
`compose.observability.yaml` on the run's ref, because that stack leaves no deployment record. A deployed commit that is not a full SHA, or a file that cannot be read, becomes a leg that
fails with the reason, so the other images are still scanned. An empty commit is never read: `git
show :<path>` would read today's files and pass in silence.

### 3. One exception file per image, each entry with a class and an expiry

A finding that no vendor release fixes yet goes into `.github/trivy/<repository>.trivyignore.yaml`,
with `/` in the repository written as `-` (`grafana-grafana.trivyignore.yaml`). Only that image's leg
reads it, and our own images never read any of them. The file is JSON, which Trivy reads as YAML, so
`jq` can check it. Every entry has:

- `id`: one CVE, GHSA or Go (`GO-…`) id, the one Trivy reports;
- `purls`: exactly one package, with no qualifiers (`pkg:golang/golang.org/x/net`), and `paths`
  only to narrow it to one binary. A false positive names the package version too
  (`pkg:golang/stdlib@v1.24.6`): its proof holds for that version only, so a new pin with another
  version gets its finding back;
- `expired_at`: a real date at midnight UTC (`2026-12-24T00:00:00Z`);
- `statement`: one of two classes, then the reason.
  - `Waiting for a vendor fix: ` expires at most **30 days** after the day it was written.
  - `False positive: ` expires at most **180 days** after. A finding counts as one when its
    version label is wrong, or when `govulncheck` shows that the binary never calls the code.

`scripts/tests/list-third-party-images.tests.sh` checks every file on every PR, in `pr-verify` and
`ci`. It has no "already expired" rule on purpose: a date passing must never turn an unrelated PR
red, or stop CD through a red `ci` on `main`. The limit only gets easier as days pass. When an entry
expires, Trivy reports the finding again, so the daily scan turns red and someone renews or removes
it. A change to `.github/trivy/` alone ships nothing, so `ci.yml` ignores it (`paths-ignore`) and a
renewal starts no rollout.

### 4. Every server image is pinned by digest

RabbitMQ in `compose.hetzner.yaml` and `compose.prod.yaml`, and every image in
`compose.observability.yaml`, carry `tag@sha256:<digest>`, as Caddy and the backup image already
did. With a tag alone, the box keeps the bytes it pulled on deploy day, while the scan reads what
the tag points to on scan day. The self-test fails when a server image has no digest, or when the
list of nine changes, so a new image comes with a line in this ADR.

### 5. Dependabot proposes the observability images; RabbitMQ and postgres stay manual

The docker-compose Dependabot entry also proposes Grafana, Loki, Tempo, Alloy, Prometheus and
`alpine`, in one grouped pull request with the `on-hold` label (ADR-0060 §4), majors ignored. Caddy
keeps its own pull request. RabbitMQ and `postgres` stay manual, because each has a second pin that
Dependabot cannot move (`tests/Shared/RabbitMqImage.cs`, `scripts/hetzner/backup.sh`); the scan
says when they must move.

### 6. The observability stack stays deployed by hand

ADR-0050 §2 is unchanged. A merged observability pin reaches a box only with the next hand deploy
(runbook, "The observability stack").

> **Superseded 2026-12-26 (#1910).** CD deploys it. See the amendment of that day.

## Consequences

### Positive

- A new fixable finding in any server image reaches the owner within a day.
- The reason each known finding stays is written in a file the scan reads, with a date by which
  someone looks again.
- One image's exception cannot hide the same finding in another image.

### Negative / Accepted Trade-offs

- **`gosu` turns the run red about once a month.** The `postgres` image ships `gosu` 1.20, built
  with go1.24.6, and `gosu` does not rebuild for Go fixes in code it never calls (its
  `SECURITY.md`). Almost every Go point release publishes new standard library findings, and each
  one needs a `govulncheck` run (runbook) and a new entry. Alternative E removes this cost.
- **One e-mail per run.** A red leg left standing hides the next finding. Fix it or add an
  exception within the week. After this change, prod's RabbitMQ 4.3.4 leg stays red until prod is
  promoted.
- **Two gaps.** The deployed commit comes from the deployment record, which can name another commit
  than the box runs (#1521). The observability half reads the pins on `main`, so a box that missed a
  hand deploy still runs older images while the scan is green. (Since #1910: so does prod until the
  next release.)
- **Renewals cost a pull request**, at most every 30 days for each finding that waits for a vendor.

## Alternatives Considered

### A. Report only, never fail

Rejected by the owner. GitHub sends e-mail only for a failed run, so a green run that lists
findings tells nobody, which is the problem #1325 describes.

### B. Fail on every finding, with no exceptions

Rejected by the owner. Red from the first day on five images, with nothing to do, and it hides a
real red in our own images in the same run.

### C. Open or update an issue instead of failing

Rejected by the owner. It needs issue write access and de-duplication for the same signal the
failure e-mail already gives.

### D. Fail on CRITICAL only

Still red on the first day (the `gosu` CVE-2025-68121), and it breaks the `HIGH,CRITICAL` rule that
`cd.yml` uses.

### E. Our own backup image without `gosu`

An Alpine image with only `postgresql18-client`, built in CD, removes the 26 `gosu` entries and the
monthly renewals. Not now: it adds a fifth signed image to the build-once CD of ADR-0070 and changes
the restore drill, and the owner kept `postgres` a manual pin. Worth doing if the renewals become a
burden.

### F. One shared exception file with path rules

It works for an operating system package, whose Trivy target names the image. For a finding in a
binary, the scope would rest on the path inside each image being different, which nothing checks.
One file per image makes the scope structural.

### G. OpenVEX

A VEX statement can name an image, but it has no expiry and no status for "waiting for a vendor
fix".

### H. `--skip-files` for `gosu`

No expiry, and it would hide every future `gosu` finding too.

### I. YAML exception files, checked with `yq` inside the workflow

`yq` is not on the PC or in the guard check image, the check would have no test, and a broken entry
would show only in the daily run after the merge. JSON checked by `jq` in the tested script fixes all
three.

### J. The self-test also refuses an expired entry

A date passing would turn every PR red and stop CD through a red `ci` on `main`. The daily scan
already turns red when an entry expires.

### K. Scan the pins on `main` for every file

It contradicts #1326's reason for scanning what each environment deployed, and it would have missed
#1325's own case: `main` pinned Caddy 2.11.9 from 2026-11-10 while the boxes still ran 2.11.7.

### L. CD deploys the observability stack

It would remove the second gap. ADR-0050 §2 stands, by owner decision. (Reversed by the owner on
2026-12-26, #1910.)

### M. Dependabot or Renovate for RabbitMQ and `postgres`

Each has a second pin Dependabot cannot move, and a parity test would not run on a pull request that
changes only compose files, which the change classifier calls inert.

### N. A scan on every pull request that moves a pin

Not needed now. For the observability group, `gh workflow run image-scan.yml --ref <branch>` scans
the proposal on demand, because that half reads the branch's own file. Caddy, RabbitMQ and
`postgres` are read at the deployed commits, so a new pin of theirs is scanned locally before the
merge (runbook, "The daily image scan"), and the daily run follows within a day of the deploy.

## Amendment (2026-11-24): Grafana gets patches only

**Supersedes:** in §5, "majors ignored" as the whole rule for Grafana.

The first `observability` pull request (#1553) moved Grafana from 13.0.13 to 13.3.1 and was merged.
The scan of its branch found 20 fixable HIGH findings in 13.3.1. From 13.2 on, most of Grafana's
data sources are separate programs built with older Go libraries, so a higher minor is not safer.
Trivy 0.70.0 with the exception file of 2026-11-24 left 0 findings in 13.0.14 and 13.1.11, 14 in
13.2.7 and 15 in 13.3.2. A higher patch is safer: 13.0.14 came out the same day with three
security fixes. Dependabot offers only the newest version, so with minors allowed it would never
offer a 13.0.x patch, and each week's group pull request would carry a Grafana that fails the scan.

Dependabot now ignores Grafana minors as well as majors, so it proposes only patches of the pinned
minor. It never proposes Grafana's `X.Y.Z-security-NN` tags either, because their form differs
from the pin; the renewal of a Grafana exception includes a look for one (runbook). A move to a new
minor is a pull request of our own, after the scan of that version is clean.

Two things start that move. First, the pinned minor is about to lose its patches: 13.0, the minor
pinned on 2026-11-24, gets them until 2027-01-09 (Grafana's "When to upgrade" table), and after that
day Dependabot has nothing left to propose. #1557 tracks that move, so it does not depend on an
exception that may go away. Second, a higher minor fixes a finding that waits for a vendor fix in
the pinned minor, and passes the scan. On 2026-11-24 the scan showed the two Tempo findings in every
minor: in Grafana's own program in 13.0.14 and 13.1.11, and in the Tempo data source in 13.2.7 and
13.3.2. In 13.1.11 both were false positives, because the Tempo commit it builds in already holds
the fixes. The Tempo builds of 13.2.7 and 13.3.2 were not checked (corrected 2026-12-24, #1557).

The pin stayed on 13.0 that day, although 13.1.11 also passed the scan: the staging box already ran
13.0, and a minor move needs a changelog read and a local boot first. The other observability
images keep the rule of §5.

## Amendment (2026-12-07, #1595): a tenth image, and the backup reader reads every image line

`scripts/hetzner/backup.sh` now also runs `alpine/git`, pinned by digest, to copy the public
repository and wiki into the second backup place (ADR-0071, amendment of 2026-12-07). So ten
third-party images run on the servers, and §4's self-test counts ten.

The lister read exactly one `POSTGRES_IMAGE=` line from `backup.sh`. A second image there would
never have reached the scan, and every test would have stayed green. It now reads every line that
starts with `<NAME>_IMAGE=`, and stops the list (exit 2) when one is not written as
`<NAME>_IMAGE="${<NAME>_IMAGE:-<ref>}"` or a name is set twice. An image set any other way (an
indented line, a ref written into a `docker run` line) is not read by the lister. So the backup's
own suite checks the other direction: every container a test run of `backup.sh` starts must run an
image the lister prints.

The git image clones only public data and never sees `.env`, but what it reads is whatever anyone
who can push to the repository put there, so it is pinned and scanned like the `postgres` one. Like
`postgres` it stays manual under §5: its pin is in `backup.sh`, which Dependabot does not read. On
2026-12-07 Trivy found no HIGH or CRITICAL finding in it, so it has no exception file.

## Amendment (2026-12-15, #1739): Dependabot moves every server pin, and its pull request is scanned

**Supersedes:** in §5, "RabbitMQ and `postgres` stay manual"; in the amendment of 2026-12-07, "Like
`postgres` it stays manual under §5"; the rejection of alternatives M and N. It reverses §2 of the
owner decision on #1325.

**What went wrong.** From 2026-11-27 the scan was red on RabbitMQ and on the backup's `postgres`,
and fixed builds of both were out. Nobody moved either pin, because the plan was "the scan says
when, and a person moves it", and the scan's e-mail looked the same every day. An alarm is not an
update mechanism. The owner ruled on #1739: "To ma być automatyczne wszystko i tyle", meaning every
update comes on its own up to the pull request, and the merge stays his.

**One source per pin.** Each image now has one pin that the servers, the tests and Dependabot all
read, so a bump can never leave a copy behind:

- RabbitMQ: `compose.hetzner.yaml`. Every test broker reads that line at run time
  (`tests/Shared/RabbitMqImage.cs`), so the suites run on the servers' exact image, management UI
  and digest included (ADR-0015 §4: derive the value from the pin a bot manages, never copy it).
  The classifier counts `compose.hetzner.yaml` as a code input, so a pull request that moves only
  that pin runs the integration suites on the new broker, and `e2e.yml` runs the browser stack on a
  Dependabot one. Its copies in `compose.yaml` (tag only) and `compose.prod.yaml` stay, because
  compose cannot read an image from another file without `extends`, and that breaks the dev stack.
  The same Dependabot pull request moves all three, as it moves Caddy's two copies.
- The backup's `postgres` and `alpine/git`: `compose.backup.yaml`, a compose file that nobody runs
  and that only holds the two pins. CD copies it next to `backup.sh` on every box, before
  `backup.sh`, and outside the rollback unit, as `backup.sh` is (ADR-0071). `backup.sh` reads
  exactly one `image: <name>:<tag>@sha256:<digest>` line per image, with bash alone, and stops the
  night (exit 2, before any dump) on a missing file, a missing or doubled pin, or a pin without a
  digest. The lister reads the file at prod's deployed commit, and `backup.sh` at a commit from
  before it, so the scan still finds prod's backup images while prod runs a commit from before this
  change.

**Dependabot.** The docker-compose entry allows `rabbitmq`, `postgres` and `alpine/git` besides
Caddy and the observability images, each in a pull request of its own. It ignores majors of
`rabbitmq` (its feature flags move first) and `postgres` (it must be Neon's major or newer), not of
`alpine/git`: the backup only clones and bundles, so a git major needs no data step, and an ignore
would leave the pin on a line that stops being patched. The entry checks every day at 06:00 UTC,
weekends included (`daily` skips them), with `cooldown.default-days: 0` (the default waits 3 days
after a release). Dependabot allows one entry per ecosystem, folder and branch, so the schedule and
the labels cover Caddy and the observability images too. Every pull request of the entry keeps
`on-hold`: the owner reads it, removes the label and runs `/merge-train`. A Dependabot pull request
needs no self-assign (ADR-0060 §4). `on-hold` stays on RabbitMQ although CI now runs its image: CI
starts a fresh broker, never the servers' broker with its data, and a CD rollback after a minor
update would start the older broker on that data, which RabbitMQ does not support.

**The scan on the pull request (alternative N, adopted).** `image-scan.yml` also runs on a pull
request that changes `compose.hetzner.yaml`, `compose.backup.yaml` or `compose.observability.yaml`.
Only the third-party half runs: `list-third-party-images.sh --proposed <base>` lists the refs the
pull request adds, compared with every server file at its base, and each gets a leg with the same
Trivy gate and that image's exception file. A new digest under the same tag is a new ref; a comment,
a removed pin or a pin moved between server files is not. With no new ref, the scan job is skipped
and the run is green. It is not a required check, so its paths filter breaks no rule. It still
stops the merge: `/merge-train` waits for every check of a pull request, required or not, and skips
one with a failed check. A red leg means: keep `on-hold` and wait for the next build. A finding that no build will fix gets its §3
exception through its own pull request to `main`, which also clears the daily scan of the old pin;
then `@dependabot rebase` scans the Dependabot pull request again (a re-run keeps the old merge
commit, and a commit pushed into a Dependabot pull request stops Dependabot from rebasing it).

**What this rests on** (corrected 2026-12-19, #1763). A same-tag rebuild reaches us only while
Dependabot opens its digest-only pull requests. Two things stop them, and the Dependabot job's log
tells them apart (`gh run list --workflow "Dependabot Updates"`, then `gh run view <id> --log`):
- The log says `created`, and the call that creates the pull request answers 204, but no pull
  request appears. A branch with the same name still exists, and Dependabot loses the pull request
  with no error. `gh api repos/{owner}/{repo}/git/matching-refs/heads/dependabot/` lists them.
  GitHub deletes the branch of a merged pull request by itself, and
  `delete-merged-dependabot-branches.yml` catches a Dependabot branch it missed, right after the
  merge and once a day (corrected 2027-01-02, #1923; ADR-0060, amendments of 2026-12-19 and
  2027-01-02); a red run of it names the branch it could not delete. This is what stopped the
  postgres and RabbitMQ pull requests from 2026-12-16 and the .NET base images' from 2026-11-09.
- The log says there is no update and makes no create call, although the registry has a newer
  build under the tag. Then dependabot-core's experiment `docker_digest_only_update_suppression`
  (PR #15103), which acts inside the update check, is on. It was off on 2026-11-16 (#1445). File a
  ticket for an automatic replacement (such as our own workflow that opens the pull request).

The fix is never a pin moved by hand.

**RabbitMQ minors.** The first one, 4.3 to 4.4, is safe: the broker on the servers was created on
4.3.4 (#575), and a new node turns on every stable feature flag. After an update the new version's
flags stay off, and RabbitMQ asks for every stable flag to be on before the next minor. Nothing
turned them on yet, so Dependabot ignored RabbitMQ 4.5 and later. Without that, a 4.4 pull request
left on hold would have turned into a 4.5 one, because Dependabot proposes only the newest version.

**The deploy turns the flags on** (2026-12-24, #1742). `deploy.sh` runs `rabbitmqctl
enable_feature_flag all` twice: before `up -d`, when a broker is running, and after it. Both calls
follow the policy step's rules (ADR-0036 §6): the same user, time limit and retries, and a broker that
does not answer only causes a warning. The call before `up -d` is the one that protects the update,
because one prod deploy can carry several of them. The call after it turns on the new version's flags
at once instead of at the next deploy.

- **The ignore of 4.5 and later is gone.** Majors stay ignored, by the owner's decision on #1739
  (point 1). The reason given above, "its feature flags move first", is now the deploy's job.
- **One check stays by hand.** A deploy that jumps over a whole minor never turns on that minor's
  flags. So a new minor, or our own pull request for a major, is merged only when both boxes run the
  last minor before it with its flags on. The runbook has the list ("New broker versions and their
  feature flags"), and what a rollback past a minor does.
- **Rejected: let the broker do it.** RabbitMQ has no setting for it. `RABBITMQ_FEATURE_FLAGS` and
  `forced_feature_flags_on_init` count only at the first start of a new node.
- **Rejected: a compose `post_start` hook on the broker.** Its output is not in the output of `up -d`,
  and it does not run again on a container that did not change. So the deploy log would say nothing,
  and no later deploy would try again. A hook that fails also makes `up -d` exit 1, which fails the
  deploy over a broker problem (seen on Compose 2.40.3).
- **Rejected: fail the deploy when the flags do not land.** A broker problem would then block an app
  deploy, against ADR-0036 §6.
- **Rejected: keep the broker on its old version when they do not land.** The box would then run
  another broker than its compose file names, and it would need a way back. That is too much for a
  case that needs a broker which refused every deploy since its last update.

## Amendment (2026-12-24, #1557): a new Grafana minor needs more than a clean scan

**Supersedes:** in the amendment of 2026-11-24, "after the scan of that version is clean" as the
whole condition for a move to a new minor, and "passes the scan" in its second trigger. Both now
mean the rule below.

**The rule.** A move to a new Grafana minor is a pull request of our own, to an image that holds the
Prometheus, Loki and Tempo data sources and whose scan is clean: 0 findings left, with no new
`Waiting for a vendor fix` entry. It takes the newest minor that meets this and gets patches for at
least two more months. From 13.2 on, that pull request also sets
`GF_PLUGINS_PREINSTALL_AUTO_UPDATE: "false"` in the compose file, because otherwise Grafana replaces
the scanned data sources at start with newer builds the scan never saw. It also adds every other
server program that Grafana installs at start and the image lacks to `GF_PLUGINS_DISABLE_PLUGINS`,
because Grafana downloads a missing one. When the pinned minor is about to lose its patches and no
supported minor meets this, take the minor with the fewest distinct findings (one CVE in one
package) whose image holds the three data sources, and give each finding its dated entry (§3).

**How to check that an image holds them.** Boot it on a fresh volume with
`GF_PLUGINS_PREINSTALL_DISABLED: "true"` on the `grafana` service in a compose override file: all
three must be healthy, and `/var/lib/grafana/plugins` must be empty. A line in `.env` does nothing,
because the service passes only the variables it lists. Grafana then downloads what is missing, and
the check passes for a wrong image.

**Why a clean scan is not enough.** From 13.2 on, the three data sources are separate programs, no
longer part of Grafana's own. The `-distroless-slim` images of 13.2.9 and 13.4.1 scan clean only
because these programs are missing. Grafana then downloads them at start, so an ordinary boot looks
healthy and the scan never sees what runs. A full image has the other half of the problem:
13.3.2-distroless replaced all three at a normal start.

**Where the last resort comes from.** The owner decided on #1325 (point 1) that a finding no vendor
release fixes yet gets a dated exception. When every supported minor has findings, no release is
free of them. The owner was not asked about this exact case, so a pull request that uses the last
resort says so and lists the findings, and the owner decides when approving it.

**This move.** Grafana is pinned to `13.1.13-distroless-slim`, which meets the rule. 13.1 gets
patches until 2027-03-20, and #1863 tracks the next move. This is the first time we compared the
variants of the image. With Trivy 0.70.0 and no exceptions, 13.1.13 had:

| Variant | Findings |
|---|---|
| standard | 21: 13 in Alpine packages, 6 in the bundled zipkin program, 2 in Tempo |
| `-slim` | 15: 13 in Alpine packages, 2 in Tempo |
| `-ubuntu` | 10: 2 in Ubuntu packages, 6 in zipkin, 2 in Tempo |
| `-distroless` | 8: 6 in zipkin, 2 in Tempo |
| `-ubuntu-slim` | 4: 2 in Ubuntu packages, 2 in Tempo |
| `-distroless-slim` | 2, both in Tempo |

- The two Tempo findings are false positives: Grafana 13.1 builds in a Tempo commit that already
  holds both fixes, and Trivy misreads its version label.
- 13.1 still has the three data sources inside its own program, so the slim image has them. It
  leaves out the `elasticsearch` and `zipkin` programs, which we do not use.
- Grafana 13.1 downloads those two at start when they are missing, so
  `GF_PLUGINS_DISABLE_PLUGINS` in the compose file switches them off. A volume from 13.0 may still
  hold an `elasticsearch` folder. Grafana does not load it, but it would load again without that
  setting.
- Grafana also downloads four Drilldown apps at start, as 13.0 did. They run only in the browser,
  and the image scan does not cover them.
- The image has no shell and no `wget`. The runbook shows how to query Grafana from the box itself.
  (Corrected on 2026-12-24, #1692: `wget` in `obs-prometheus` does not find the other containers by
  name.)
- Going back is the old pin: 13.0.15 also started on a volume that 13.1.13 had already changed. The
  runbook copies the volume first anyway.
- The two exceptions run for 180 days, not 30, so the look for an `X.Y.Z-security-NN` tag that comes
  with a renewal is now rare. We accept that. Since August 2026 Grafana has released a patch about
  every two weeks, no 13.1 release has had such a tag, and Dependabot proposes each patch.

**Not taken.** Our own image with the three data source programs does not help from 13.2 on today:
the newest builds of these programs on grafana.com carry the same findings (the Loki one, 13.2.6, has
6; the Prometheus one, 13.3.2, has 6; the Tempo one, 13.5.1, has 8).
`GF_PLUGINS_PREINSTALL_DISABLED` in the real compose file would make what runs always equal to what
was scanned, but on 13.1 only the Drilldown apps are left to download, and a fresh volume would lose
those pages.

## Amendment (2026-12-26, #1910): CD deploys the observability stack

**Supersedes:** §6 and alternative L, by owner decision on #1910. How it works: ADR-0050, amendment of
the same day. §2 gives a reason that no longer holds: the stack now goes out under the same deployment
record as the app. The scan reads `main` for it all the same (below).

A merged observability pin now reaches staging right after the merge and prod with the next release.
The scan still reads the pins on `main`. So the second gap is smaller on staging, where nobody can
forget a deploy any more, and it changes on prod: before, both boxes got a new pin on the same day,
and now prod waits for a release while the scan is already green. It affects only the two images prod
runs, Alloy and the `alpine` check.

We accept that. To close it, the scan would read `compose.observability.yaml` at each environment's
deployed commit, and it would need a list of which images each environment runs, because prod runs two
of the six. That is a change of its own, for when a finding in Alloy waits too long for a release.

A new gap: a deploy whose monitoring step is red leaves no successful record, although the app runs the
new commit. Until the next green deploy, both halves of the scan read the commit before it.

## References

- #1325 (this decision and the owner's answers), #1326 (the daily scan of our own images), #1001
  (Dependabot for Caddy), #1521 (the deployed-commit gap), #1739 (Dependabot for every server pin,
  and the owner's answers), #1742 (the deploy turns on RabbitMQ's feature flags), #1557 (Grafana
  13.1), #1863 (the move after it)
- Grafana docs, "When to upgrade" and "Configure a Grafana Docker image" (the image variants);
  grafana/grafana v13.1.13 `pkg/setting/setting_plugins.go` (the plugins it installs at start)
- GitHub Docs, "Dependabot options reference" (`cooldown`, `schedule.interval: cron`); dependabot-core
  PR #15103; RabbitMQ docs, "Feature Flags" and "Upgrading RabbitMQ"
- Trivy v0.70.0 `pkg/result/ignore.go`, `filter.go`; `aquasecurity/trivy-action` v0.36.0
  `entrypoint.sh`
- `tianon/gosu` `SECURITY.md`; `golang.org/x/vuln/cmd/govulncheck`
- Runbook, "Observability & monitoring" → "The daily image scan"
