# ADR-0091: Production is deployed on request

**Status:** Accepted
**Date:** 2026-12-29
**Decision-makers:** Solo maintainer (the `Owner decision` comments on #1440 of 2026-12-02, 2026-12-22 and
2026-12-29)
**Related:** `.github/workflows/cd.yml`, `.github/workflows/deploy.yml`, `scripts/ci/cd-gate.sh`,
`scripts/release.sh`; ADR-0012 §3 and ADR-0018 §1 (amended here), ADR-0023, ADR-0024 (its amendment of
2026-07-27), ADR-0034, ADR-0070, ADR-0082 §4; tickets #1440, #527, #592, #534, #1424, #1434, #1521, #1930

## Context

Every merge to `main` with a green CI did two things: it deployed staging, and it asked for a production
deploy. The run then waited at the `production` gate until the owner approved it (ADR-0012 §3).

Production is deployed in batches, so almost nobody answered. From v0.1.0 (2026-11-16) to 2026-12-28, 102
merges asked for a production deploy and 21 were deployed. The rest piled up, and that cost something:

- A waiting run holds production's lock (`prod-mutation`). Every newer run stays `pending` behind it, and
  GitHub keeps only the newest pending one and cancels the others. So each release started with cancelling
  the run in front of it.
- A waiting run also blocks a rollback by hand, at the moment when it matters most.
- An old run could be approved by mistake, and it deployed old code. A nightly job
  (`cd-janitor.yml`, #527) cancelled runs older than 24 hours.

#1440 first planned a release script that rejects the older runs through the API. The owner then ruled
that no token on a computer may approve or reject a deploy (2026-12-02), so the script would cancel them
instead. #527 had named the other way out, a production deploy only on request, and nobody compared the
two.

## Decision

### 1. A merge deploys staging and ends

`deploy-prod` in `cd.yml` runs only for `workflow_dispatch`. A run that a merge started has no production
job, waits for nothing and leaves no production deployment record.

### 2. Production is deployed when somebody asks for it

*Run workflow* on `cd.yml`, or `scripts/release.sh`, starts a run from `main` that deploys the commit to
staging again and then waits at the `production` gate. The owner approves it in the browser, as before.
So a run waits at the gate only because somebody asked for it.

A request names what it deploys:

| Input | Deploys | Checked before anything is built |
|---|---|---|
| nothing | the newest commit on `main` whose CI passed | the commit is on `main` |
| `commit` (a full SHA) | that commit | it is on `main`, and its newest CI run is green |
| `image_tag` | that image, with the config of the tip of `main` | nothing: it is the way out in an emergency |

`scripts/ci/cd-gate.sh` makes these checks. A refused request is a red run that says why, and it builds
and deploys nothing. The on-main check also covers the empty request, because a tag can be called `main`
too (#1336).

An empty request does not mean the tip of `main`. The tip can be a commit that changed only docs, which
has no CI run and no images, or one whose CI still runs.

### 3. `commit` goes forward, `image_tag` goes back

`commit` is not a way to roll back, and the production deploy refuses it. After the approval, and before it
touches anything, it asks the server which commit runs, and it ends red when that one is newer
(`scripts/ci/resolve-prod-baseline.sh`). At that moment the run holds production's lock, so no other deploy
can get in between, however fast the approval came. A commit from before this ADR does not have the check,
because a run uses the scripts of the commit it deploys. The reasons for the rule:

- The run uses today's workflow with the scripts of that commit. A commit from before 46353222c
  (2026-12-28) lacks a script that today's workflow calls, so its deploy ends red, after staging already
  took the old release.
- The N-1 gate tests the release that production runs against the schema of the requested commit. For an
  older commit with a migration in between, that is newer code on an older schema, and the gate can be red
  although nothing is wrong.

A rollback stays `image_tag`, or `deploy.sh` on the box (runbook, "Deploy or roll back by hand").

### 4. Staging goes to the requested commit too

A request for a commit older than the one staging runs moves staging back. Staging stays there until the
next merge, or until an empty request whose production step is rejected.

That is not free of risk for staging. The migrator never reverts anything, but older code then runs on a
newer schema, and the proof on each pull request covers only one merge back. Two cases are known: a
RabbitMQ from before a newer minor version does not start on the newer data, and a release without #1421
cannot read a row with the status `NothingToTranslate` (runbook, "What `deploy.yml` does" and "New broker
versions and their feature flags"). In the normal case, a request for the newest green commit, staging
gets the version it has already.

### 5. The names say what is deployed

A deployment record names the commit at the tip of `main` when the run started, not the deployed one. So
the run and its deploy jobs carry it in their names: `Production: <sha>`, and
`Deploy sha-<short> to production (Hetzner)` or `Deploy image <tag> to production (Hetzner)`. A merge's run is
`Staging: <sha>`. Two kinds of run have their own names, because they deploy nothing or not from `main`:
`Nothing to deploy: CI of <sha> is not green` (a red or cancelled CI starts a run too, and it ends green) and
`Not from main: <branch> (<sha>)`.
`scripts/release.sh` reads these names, and `scripts/tests/release.tests.sh` pins them.

### 6. The nightly clean-up job is gone

`cd-janitor.yml` is deleted. Every run that waits was asked for, and a rollback that waits must never be
cancelled by a clock. A forgotten request holds the lock until the owner rejects it in the browser, and
the release script names it. GitHub ends it after 30 days.

## Consequences

### Positive

- Nothing waits in front of a release or a rollback.
- An old candidate cannot be approved by mistake, because there is none.
- The release script cancels, rejects and repeats nothing. It needs no right to approve.

### Negative

- A deploy without the script takes two steps: *Run workflow*, then the approval.
- Staging rolls once more at every request. That takes about two minutes, and the website on staging is
  away for some seconds.
- The deployment records that a request leaves, of staging and of production, name the tip of `main`. The
  daily image scan reads those records. When that tip has images, the scan checks those and not the deployed
  ones. When it has none, because it changed only docs, the scan is red every day: for staging until the
  next merge, for production until the next production deploy.
  #1521 fixes this: the scan has to read the name of the deploy job. The N-1 gate
  compares the record with the tag on the box and takes the older commit. The record alone is no longer
  enough, so the gate now stops the deploy when the box does not answer or pins no tag (#1930).

### Neutral

- A run that waited when this was merged keeps its old workflow. The owner rejects each run that still
  waits, one after the other: when the first is gone, the one behind it starts to wait.
- `scripts/release.sh` learns what production runs from GitHub's records only. A deploy by hand on the server
  leaves none, and the script says so when it skips the deploy.
- Re-running a CD run from before this change still asks for production, for 30 days.

## Alternatives considered

- **Keep the waiting runs, and let the release script cancel the older ones** (the decision of
  2026-12-02). It works, and it changes no workflow. Rejected by the owner on the numbers above. The
  script would also have to tell an old candidate from a waiting rollback, and handle runs that replace
  each other while it waits.
- **Let CD cancel older candidates by itself, or run the clean-up more often.** Rejected: it races with the
  owner's click, and it can cancel a waiting rollback.
- **A queue that keeps every pending run** (`queue: max` on the lock). Rejected: first in, first out, so the
  oldest candidates would go first.
- **An approval before the lock.** Rejected: it needs a second approval per deploy, or production's secrets
  outside the approved job.
- **Check that the commit passed staging, and do not roll staging again.** It saves about two minutes, and
  staging never goes back. Not adopted now: `needs: deploy-staging` gives the same guarantee with no new
  code. The check needs a search from a commit to its staging deploy.
- **A separate workflow for production.** Rejected: a second gate and a second way to the images, next to a
  dispatch that exists.
- **A yes/no input that asks for production.** Rejected: an empty request whose production step is rejected
  covers the one case that wants staging only (runbook, "One-time setup per environment").
- **A tag or a release starts the production deploy.** Rejected: ADR-0070 §3 forbids it, and a failed deploy
  would leave a release that never ran.
- **CD tags and publishes after a green production deploy**, with the version and the notes given as inputs,
  the way the desktop release works. It would remove the wait and the half-published state from the script.
  Not adopted: the owner ruled that the script waits and publishes after his yes (2026-11-22, 2026-12-02),
  it would put `contents: write` into the deploy workflow, and the notes would have to be ready before the
  deploy.

## Implementation notes

- Tests: `scripts/tests/cd-gate.tests.sh` (the checks of a request, and that only a request reaches
  `deploy-prod`), `scripts/tests/commit-image.tests.sh` (the build lock follows the deployed commit),
  `scripts/tests/release.tests.sh` (the names), `scripts/tests/resolve-prod-baseline.tests.sh` (a commit
  older than production is refused, and the record alone is never enough).
- The first production request after the merge is the live proof. CI cannot try the gate.
