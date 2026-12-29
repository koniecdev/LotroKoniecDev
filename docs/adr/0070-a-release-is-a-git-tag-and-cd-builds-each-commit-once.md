# ADR-0070: A release is a git tag, and CD builds each commit once

**Status:** Accepted (amended 2026-11-16 for desktop releases, #45, 2026-11-25 for the website,
#1575, 2026-12-07 for the owner's approval of a desktop release, #1637, 2026-12-13 for the code
signing, #1443, 2026-12-14 for signing on the owner's computer, #1731, 2026-12-21 for re-runs and the
`desktop-v` tags, #1709, and 2026-12-29 for the script that cuts a server release, #1440: see the
amendments below)
**Date:** 2026-11-12
**Decision-makers:** Solo maintainer (owner decisions recorded in #1344, 2026-11-12)
**Amends:** [ADR-0012](0012-continuous-deployment-pipeline.md) §1 and Alternative D (semver images
on `v*`), [ADR-0008](0008-cloud-agnostic-deployment-and-environment-strategy.md) §6 ("SHA +
semver"), [ADR-0024](0024-n1-backward-compat-ci-proof.md) Decision 1 and Alternative F (revisited,
unchanged)
**Related:** wiki page `Wersje-systemu` (what a release number means), epic #1346 (v1.0), #1344,
`.github/workflows/cd.yml`, `scripts/ci/resolve-prod-baseline.sh`, runbook "Cutting a release"

## Context

Until 2026-11-12 the project had no versions. No git tag ever existed. CD deploys every green commit
on `main` to staging, and prod takes them in batches after an approval.

On 2026-11-11 the first outside translator started working on prod. The owner decided to number
releases: 0.x now, and 1.0 for the release to players. The wiki page `Wersje-systemu` defines the
numbers and what 1.0 needs. It outranks this ADR.

`cd.yml` already listened to `v*` tags (ADR-0012 §1, ADR-0008 §6). A tag push built all four images
again, without the CI gate, and pushed them as `sha-<short>`, `X.Y.Z` and `X.Y`. A second build never
gives the same digest: the provenance attestation differs on every run, and the `apt-get` layer is
not pinned. So the first release tag would have moved `sha-<short>` of the commit prod runs to bytes
that no CI run and no staging deploy had seen.

It could be worse. The image is pushed before Trivy scans it, so a new CVE would leave the tag on an
image with no signature and no provenance. A CD deploy refuses such an image. The automatic rollback
and a hand-run `deploy.sh` check no provenance, so they would run it.

A manual `workflow_dispatch` had the same cause: it built the dispatched commit again.

Nothing reads version image tags. Deploy, rollback, the image scan and the runbook all use
`sha-<short>`. The only code that knew about them was a fallback in the prod baseline resolver.

## Decision

### 1. A release is a git tag plus a GitHub Release

This section covers the server's releases. Desktop releases (`desktop-vX.Y.Z`) follow the
2026-11-16 amendment at the end of this ADR.

- A release is an annotated tag `vX.Y.Z` on a commit that already runs on prod, plus a GitHub Release
  with notes for translators and players. The numbers follow the wiki page `Wersje-systemu`. They are
  not strict SemVer: X changes once, from 0 to 1, at the release to players.
- No workflow listens to the tag or the release. A release builds nothing and deploys nothing.
- The images of a release are the `sha-<short>` images of its commit. To roll back to a release,
  dispatch CD from `main` with that `sha-<short>` as `image_tag`. (Since ADR-0091 a deploy that goes
  forward names the commit instead, in the input `commit`.)
- Images get no version names (owner decision 1 in #1344). When something needs them (a retention
  policy, a pull by version), they are added by retagging the existing digest, never by a build.

### 2. CD builds each commit once

**The tag comes last.** The build pushes the image by digest only, with no tag. Trivy, cosign and
the attestation work on that digest, and only then does the last step add `sha-<short>` (and
`latest` on the main tip). So a tag CD wrote always names a checked image. A build that stops half
way (a Trivy finding, a signing or attestation error, a cancel, a timeout) leaves only an untagged
digest, and the next run builds the commit again. The naming step never moves an existing
`sha-<short>` and reads it back afterwards. `--prefer-index=false` makes the copy keep the digest, so
the tag names the very digest that was signed.

**Before it builds**, `build-and-push` looks up the commit's `sha-<short>`:

- The registry reports it as not found: build, push, scan, sign, attest and name it.
- It exists, and this repo's `cd.yml` built and attested it from this run's own ref: reuse it.
  Nothing is built or pushed, and the deploy takes that image. The check is
  `gh attestation verify --repo <repo> --signer-workflow <repo>/.github/workflows/cd.yml
  --source-ref "$GITHUB_REF"`.
- It exists, but that check fails: stop the job. Either the check failed for a moment, or the image
  was built from another ref (a run on a branch whose head is this commit), by another workflow or
  repo, or the tag was written by hand, or before this ADR by a build that came before signing began
  or failed after its push. CD never builds over a tag.
- Any other registry answer stops the job. That includes a refusal (a token refused for a moment may
  still be able to write, and a write could move a tag) and a missing child manifest of the image
  index, whose error line also ends in ": not found". Only the registry's own line for the tag,
  `ERROR: <ref>: not found`, means "missing".

The ref is the run's own, not a fixed `refs/heads/main`. A run started by CI, and a hand run from
`main`, both have `refs/heads/main`, so on `main` the two give the same answer. The run's own ref
also lets a second run on one branch head reuse that branch's images, and it is the ref the rollout
check reads in the same run once #1336 adds `--signer-workflow` and `--source-ref` there. So the
lookup reuses only what the deploy after it accepts.

Both decisions live in `scripts/ci/commit-image.sh`, and `scripts/tests/commit-image.tests.sh` tests
them with stubs and pins the job's shape. A second build of the same commit and image waits for the
running one instead of cancelling it, then reuses its image when both run from the same ref, and
stops when they do not. GitHub keeps one running and one waiting job per group, so a third run
cancels the waiting one. The group also keeps two runs of one commit from naming it at once.

### 3. Only the server images

Rule 2 covers the four server images. The desktop app (M4, #45) ships as an installer attached to
its own GitHub Release, so its release does build something on purpose. How it does that is in the
2026-11-16 amendment below: the trigger check in `scripts/tests/commit-image.tests.sh` stays as it
is, with no exception.

### 4. ADR-0024's "previous release" stays `HEAD^1`

ADR-0024 Decision 1 asked to revisit its definition once release tags arrive. Revisited: it does not
change. The N-1 proof needs the release that runs while a migration lands, which is the commit
deployed before it. A version tag is a bookmark on a commit, not a deploy unit: prod promotion is
batched and runs many times between two tags.

### 5. 0.x keeps breaking changes free

Owner decision 2 in #1344: in 0.x, breaking changes in the API and the code stay free, because every
client (website, CLI) ships from this repo and deploys with it. The database keeps the ADR-0023
rules, and the nightly off-platform backup (ADR-0071, live since 2026-11-15) protects the
translators' data.

## Consequences

### Positive

- The bytes behind `sha-<short>` never change after the first good build, so staging, prod and a
  rollback run the same image.
- Cutting a release cannot break a deploy, because it touches no image.
- A CI re-run, or a second run from the same ref, of a commit that was already built costs no build.
- A build that fails half way leaves nothing to clean up: only an untagged digest stays behind.

### Negative / Accepted Trade-offs

- A commit whose `sha-<short>` has no provenance (written by hand, or before this ADR by a build that
  came before signing began or failed after its push) cannot be built again until someone deletes
  that package version in GHCR or merges a new commit. This only matters for re-running CD on such a
  commit.
- A run stops when the commit's `sha-<short>` was built from another ref. A branch run whose head is
  a `main` commit, made before `main`'s CD built that commit, blocks it the same way: `main`'s run
  stops until someone deletes that package version or merges a new commit. Such a branch run has to
  be started by a writer, and before this ADR it would have moved the tag instead.
- A hand run with `image_tag` still builds the commit it runs on first, when that commit has no
  images yet. That is common after a commit that only changed docs, which starts no CI and so no CD.
  A failed build there stops the deploy, a rollback included (#1424).
- `sha-<short>` (seven hex digits) is now the key for "already built". If two commits shared those
  seven digits, the second would reuse the first one's image. The odds are about one in 400,000 per
  commit at today's size, and they grow slowly with the history; before, the second commit would have
  moved the first one's tag instead.
- When a commit's images are reused, `latest` does not move. It is only a convenience for people.
- A reused image is not scanned again. A CVE published after its build is caught by the daily
  `image-scan.yml` of what runs on the boxes, not by the CD run that reuses it. Scanning on reuse
  would block a rollback to an image that prod may already run.
- GHCR shows no `:0.1.0`. To find the images of a release, look up the tag's commit first.
- A tag push runs the `cd.yml` of the tagged commit. A tag on a commit from before this change still
  builds again, so a release tag goes only on a commit that contains this change.

## Alternatives Considered

### A. Version names on images, added by retagging the digest

A `release.yml` on `v*` that adds `X.Y.Z` to the digest prod runs, with no build. Not chosen for now
(owner decision 1): nothing reads those names, and it is one more workflow with `packages: write`
that needs its own checks (provenance, never move an existing version, no moving `X.Y`). It stays
the way to add version names later.

### B. Keep the tag build, but do not push `sha-<short>` from a tag

Rejected: `X.Y.Z` would then name a fresh build that nobody ran, and a Trivy failure would leave it
unsigned.

### C. The box pins digests instead of tags

The strongest guard: a moved tag could never reach a box, even after a hand push to GHCR. Not chosen
now: the compose file, the box `.env`, the baseline resolver, the image scan, the hand procedure and
the box tests all work by tag. Rule 2 removes the ways a `cd.yml` with this change moves a tag. A tag
can still move by:

- a hand push to GHCR, or any workflow on any branch with `packages: write`;
- a `v*` tag on a commit from before this ADR, which starts that commit's old tag trigger;
- a hand run of CD from a ref whose head is from before this ADR, which runs that ref's old `cd.yml`;
- a re-run of the build job of a CD run from before this ADR, which uses that run's old `cd.yml`
  (GitHub allows re-runs for 30 days);
- a registry that wrongly answers "not found" for a tag that exists, because CD trusts that answer;
- the runbook's own recovery for a stuck commit: delete its tagged version, then re-run, which gives
  the name new bytes. The runbook allows it only for an image no box runs.

The runbook forbids the third to fifth. The first is the reason this option stays open.

### D. Build again over an existing image that has no provenance

Rejected: inside the job, "this image has no provenance" looks the same as "the provenance check
failed for a moment", and building over a good image is the bug this ADR removes.

### E. Keep the tagged push, and only reuse a tag that exists

The first version of this change. The tag then sits on the image while Trivy, cosign and the
attestation still run, so any failure after the push left a tag on an unchecked image, and the commit
stayed blocked until someone deleted it by hand. The rollback and a hand-run `deploy.sh` check no
provenance, so they would also run such an image. Naming the image last removes both.

### F. Pin the lookup to the built commit (`--source-digest`)

Rejected. The attestation names the run's `github.sha` (the certificate of `sha-d9ec0f9` shows it).
For a run started by CI, `github.sha` is the tip of `main` when the run started, and CD builds the
commit CI tested, `workflow_run.head_sha`. The two can differ: CD run 43486613717 had `head_sha`
`d5d2077` and `github.sha` `a67f27e` (its gate stopped, so it built nothing). For such a build the
check would refuse a good image.

### G. Pin the lookup to a fixed `refs/heads/main`

Rejected. On every run from `main` it gives the same answer as `$GITHUB_REF`. It would stop every
second run on one branch head, the proof route of #1336 included, and it would differ from the ref
the rollout check reads.

### H. Only runs from `main` build or name `sha-<short>`

The only option that keeps an honest branch run from blocking a `main` commit. It is not a security
control: a branch can change its own `cd.yml`. It would break proving a build change from a branch,
and the branch deploys #1336 keeps for its proof route. Deferred: worth looking at again once #1336
lets only `main` use the environments.

### I. One "built by us" check shared by the lookup, the deploy and the rollback

The best end state: one definition of "ours". It needs the script #1336 adds to the deploy. Until
both are on `main`, the exact-command tests on both sides keep the two copies in step, and the change
that lands second can move the lookup onto the shared script.

## Implementation Notes

- `cd.yml`: no `push: tags` trigger and no `type=semver` tags. In `build-and-push`, no step before
  "Look up this commit's existing image" (`commit-image.sh find`, pinned to `cd.yml` and
  `$GITHUB_REF`) writes to the registry, and every later step runs only when it reports
  `exists=false`. The build pushes by digest (`push-by-digest=true`, no `tags`), and the last step,
  "Name the checked image" (`commit-image.sh name`), adds the tags. Its concurrency group no longer
  cancels a running build.
- `scripts/tests/commit-image.tests.sh` runs in pr-verify on every PR and in ci on main. Besides
  the script, it checks that no workflow starts on a tag, a release or a new ref.
- `scripts/ci/resolve-prod-baseline.sh` no longer tries `v<tag>` for a box-pinned tag, because the
  box can only pin `sha-<short>`.
- Runbook: "Cutting a release" and "An image that failed its checks".
- `commit-image.sh` reads digests with `--format '{{printf "%s" .Manifest.Digest}}'`: some buildx
  versions print the whole manifest view for a bare `{{.Manifest.Digest}}`.

## Amendment (2026-11-16): desktop releases

**Ticket:** #45 (M4-05). **Owner decisions:** the two `Owner decision` comments on #45, 2026-11-16.
**Spec:** [0016](../specs/0016-desktop-app-update-and-installer.md).

### What changes

**§1 now covers the server's releases only.** A server release stays an annotated `vX.Y.Z` tag on a
commit prod runs, with a release that builds nothing. The desktop app has releases of its own:

- A desktop release is the tag `desktop-vX.Y.Z` plus a GitHub Release with the installer and its
  SHA-256 file. Its numbers are separate from the server's (wiki `Wersje-systemu`).
- It comes from "Run workflow" on `main` (`.github/workflows/desktop-release.yml`, a
  `workflow_dispatch` with the version as input). The workflow checks the version, builds the exe and
  the Inno Setup installer, and installs, re-installs and uninstalls it on a Windows runner.
- **The tag comes last**, as an image name does in §2. Only after that smoke test does a job with
  `contents: write` create `refs/tags/desktop-vX.Y.Z` on the dispatched commit (a lightweight tag,
  made through the git refs API) and publish the release. A run that fails before that leaves no tag
  and no release, so a broken build never uses up a version number.
- A desktop release is never marked Latest. The server's release step passes `--latest`, so GitHub's
  "Latest" keeps pointing at a server release. The app finds its releases by the `desktop-v` prefix
  and never reads "Latest".

**§3: no workflow starts on a tag, still.** The rule and its test in
`scripts/tests/commit-image.tests.sh` stay without an exception. A release made with the workflow's
`GITHUB_TOKEN` starts no other workflow (GitHub does not start runs for events that token makes), and
no workflow listens to tags or releases anyway. The desktop workflow builds no image and has no
`packages: write`, so §2 is untouched.

### Alternatives considered for this amendment

- **A tag push starts the build (the owner's first wording, `push: tags: desktop-v*`).** Rejected by
  the owner's second decision. A failed build would leave a used-up tag, the trigger test would need
  an exception for one file and one pattern, and the run would use the workflow file of the tagged
  commit, not `main`'s.
- **A draft release the owner checks by hand.** Rejected by the owner: "No draft for a manual check"
  (#45). Since #1637 the owner approves each run instead (the 2026-12-07 amendment). That is better
  than a draft: a draft needs the tag first (the refs API rule below), so a rejected draft leaves a
  tag and a draft to delete by hand, while the approval comes before anything is created.
- **A separate repository for desktop releases**, so `/releases/latest` would mean the desktop app.
  Rejected: it needs a write credential for another repo, and splits the code from its releases.
- **The translation server as the update source.** Rejected: every desktop release would need a
  server change, and an update would depend on the server being up.
- **`gh release create --target` creates the tag.** Rejected for the git refs API: `gh` does not fail
  when the tag already exists (it only refuses an existing published release) and then attaches the
  release to that tag's commit, so a race could publish an installer built from another commit. The
  refs API refuses an existing ref.
- **Require a green `ci.yml` run on the commit first.** Not adopted: `ci.yml` skips docs-only
  commits and cancels older runs, so the tip of `main` often has no run of its own and the check
  would block good releases. The runbook asks the owner to look at `main`'s CI before the dispatch.

## Amendment (2026-11-25): no release version on the website

**Ticket:** #1575. **Owner decision:** the "Owner decisions (2026-11-25)" section of #1575.

The website shows no release version and no commit hash, in its footer or anywhere else. §2 builds
each commit's image once, before any tag exists, so the image cannot know the release number it
later ships as. A commit hash in its place gives players nothing. A ticket that asks for a version
line on the website needs a new owner decision first.

## Amendment (2026-12-07): the owner approves each desktop release

**Ticket:** #1637 (M4-17). **Owner decisions:** the "Owner decisions (2026-12-02)" section of
#1637, and the owner's comment there of 2026-12-06 (the environments are set up).

### What changes

- The job that creates the `desktop-v` tag and publishes the release runs under the GitHub
  environment `desktop-release`, and waits there until the owner approves the run. The build and the
  Windows install test still run at once; only the publish waits. A rejected run creates no tag and
  no release, so its version number stays free.
- The environment's settings: the owner is the only required reviewer, "Prevent self-review" is off
  (the owner both starts and approves each run), only `main` may use it, and administrators cannot
  skip it. Administrator bypass is off on `production` and `staging` too (ADR-0012 §3, ADR-0018).
- This replaces one part of #45's second decision: the workflow no longer publishes by itself once
  the install test is green. "No draft" stays.
- **The rule to keep:** every job that creates a `desktop-v` tag or its release runs under
  `environment: desktop-release`. Signing (#1443) will change this job, and keeps the rule.
  `scripts/tests/commit-image.tests.sh` checks the rule on every PR. The hardware-key signature
  (ADR-0080) changes no job: the owner signs after the release is published. A tag or a release can
  be made in many ways, so the test treats every job that names a `desktop-v` tag as one that may
  publish: it fails when such a job has no `environment: desktop-release` line, or when no such job
  is left. Nothing else would turn red if the line went missing. A job that only reads such a tag is
  held to the rule too; no such job exists, so the PR that first needs one changes the rule.

### What it does not do

The environment holds no secret (until the 2026-12-13 amendment below), unlike `production`, whose
deploy cannot run without that environment's keys. So the approval is the owner's check on this workflow's path, not a lock. It
stops a run started by mistake, and a credential that can only start workflows. A credential with
write access can still publish a release without this workflow. ADR-0080 closes that: the app
installs only an update signed with a hardware key that GitHub never holds.

### Alternatives considered for this amendment

- **Gate the build job, or the whole workflow.** Rejected: the owner would approve before the
  install test ran, and every pull-request run would be refused, because only `main` may use the
  environment.
- **"Prevent self-review" on.** Rejected: the owner is the only reviewer and also starts each run,
  so nobody could approve it.
- **A ruleset on `desktop-v` tags whose only bypass is a deploy key kept in the environment**, so
  the tag would fail closed the way a production deploy does. Not adopted: it adds a long-lived
  secret, a push over ssh inside the job and a key to rotate, and the hardware-key signature
  (ADR-0080) protects more.

## Amendment (2026-12-13): the release is signed, and the owner approves it twice

**Ticket:** #1443 (M4-10). **Owner decisions:** the "Owner decision" comments on #1443 of 2026-12-11
and 2026-12-13. **The signing itself:** ADR-0082.

### What changes

- The workflow now has four jobs: `build`, `sign`, `install-test` and `release`. `sign` and `release`
  both name the `desktop-release` environment, so the owner approves a release twice: once before the
  signing and once before the publish. The second approval still comes after the install test, which now
  installs the signed file. The rule of the 2026-12-07 amendment stays as it is: every job that creates a
  `desktop-v` tag or its release runs under that environment.
- **The environment now holds a secret**: the login that signs in the owner's name. So for `sign` the
  approval is a real lock on that login. For `release` it stays what the 2026-12-07 amendment says: a
  check on this workflow's path, because a write credential can publish without this workflow.
- The owner approves only in the browser, and no stored access token may have the right to approve
  (ADR-0082 §4).
- A rejected second approval still creates no tag and no release, and the version number stays free. But
  the signed installer stays on the run page for 14 days.

## Amendment (2026-12-14): the owner signs on his own computer

**Ticket:** #1731 (M4-29). **Owner decisions:** the "Owner decision" comments on #1731 of 2026-12-14.
**The signing itself:** ADR-0082, amendment of 2026-12-14.

- A release run's jobs are now `build`, `signed-installer`, `install-test` and `release`; a pull request
  runs `sign` in place of `signed-installer`. `signed-installer` and `release` name the `desktop-release`
  environment, so the owner still approves a release twice, and the second approval still comes after
  the install test of the signed file.
- **The environment holds no secret again.** It holds one variable, the thumbprint of the owner's
  certificate. The first approval now says that the owner signed the installer on his computer and that
  the run may take it. Like the second, it is a check on this workflow's path, not a lock: the pinned
  thumbprint guards the signature, and the hardware-key signature guards every update (ADR-0080).

## Amendment (2026-12-21): a re-run never builds, and `desktop-v` tags are kept

**Ticket:** #1709. **Owner decision:** the "Owner decision" comment on #1709 of 2026-12-21 (points 2
and 3), which answers point 3 of the "Owner decision" on #1456 of 2026-12-13.

### What changes

- **A re-run never builds and is never signed.** A re-run builds or publishes the commit of its first
  attempt, with that attempt's workflow. GitHub allows one for 30 days, and it comes back with the old
  run number and title. So a rejected or failed release run could publish old code under a version that
  is still free. `scripts/ci/desktop-release-check.sh` now reads the run attempt: the build job refuses
  every attempt above 1, and the release job refuses one whose commit is no longer the head of `main`.
  The take job (`signed-installer`) refuses an attempt above 1 too, because "Re-run failed jobs" can
  start there without the build job. The owner's Certum script refuses to sign an attempt above 1, at
  its start and again before `MATCH`. The paths this closes: a copy of the owner-signed installer, from a
  draft or from the public `desktop-installer` artifact, put into a re-run's draft (the take job accepts
  any file stamped for that run and signed with the pinned certificate); and the owner's own re-run by
  mistake. The one re-run left
  is "Re-run failed jobs" after an install test that failed for a passing reason, while nothing has
  merged to `main` since: it builds nothing and signs nothing. A run started before this amendment runs
  its own older checks, so the runbook says never to re-run one.
- **`desktop-v` tags cannot be moved or deleted without the admin bypass.** A tag ruleset on
  `refs/tags/desktop-v*` blocks updates and deletions, not creation, and the repository admin role is its
  only bypass. The release job still creates its tag with the job's own token, which is never a bypass,
  because any branch's workflow can get one. So no deploy key is needed, unlike the rule the 2026-12-07
  amendment rejected. The job's clean-up can no longer delete the tag of a failed release: the owner
  deletes it by hand. The owner sets the ruleset in the browser after the merge (runbook, "One-time setup
  per environment"), because no stored token may write rules.
- **Which part closes which path**, together with ADR-0080's amendment of 2026-12-21. The hardware-key
  script takes as the previous release only one that its key signed, so an **added** tag cannot start its
  lists. It also checks that the previous release's tag points at the commit of a release run the owner
  approved, so a **moved** tag cannot start them either, also one moved before the ruleset existed or
  through the admin bypass. The ruleset stops a writer from moving or deleting a tag at all, from the day
  it is set. A deleted tag would also hide a release from the script's key check (ADR-0080 §5) and free
  its version number, which the checks alone do not stop.

### Alternatives considered for this amendment

- **Refuse every re-run in both jobs.** Not adopted: it also refuses "Re-run failed jobs" after an
  install test that failed for a passing reason, which builds and signs nothing.
- **The head of `main` in both jobs.** As safe, but it keeps a build path for a re-run that no runbook
  text uses any more, and the build job's own check needs no API call.
- **Refuse only a re-run that someone else started**, as the owner's Certum script already does. Not
  adopted: it misses the owner's own re-run by mistake.
- **The head of `main` on the first attempt too.** Not adopted: it refuses a good release whenever
  anything merges during the wait for approval, which can last up to 14 days.
- **The ruleset alone, or the signature and approval checks alone.** Not adopted: the ruleset does not
  catch a move made before it existed or through the bypass, and the checks do not stop a delete.

## References

- #1344 (the bug and both owner decisions), epic #1346, wiki page `Wersje-systemu`
- #45 and spec 0016 (desktop releases, the 2026-11-16 amendment)
- #1575 (no release version on the website, the 2026-11-25 amendment)
- #1637 (the owner approves each desktop release, the 2026-12-07 amendment)
- #1443 and ADR-0082 (the code signing and the two approvals, the 2026-12-13 amendment)
- #1731 and ADR-0082 (signing on the owner's computer, the 2026-12-14 amendment)
- #1709 and ADR-0080 (re-runs and the `desktop-v` tag ruleset, the 2026-12-21 amendment)
- ADR-0012 §1, ADR-0008 §6, ADR-0024 Decision 1, ADR-0023, ADR-0071 (the backup)
- #1336 (which refs may deploy, and the rollout's provenance check), #1424 (a hand run with
  `image_tag` still builds first)
- [docker buildx imagetools create](https://docs.docker.com/reference/cli/docker/buildx/imagetools/create/)
  ("If only one source is specified and that source is a manifest list or image index, create
  performs a carbon copy")
- [Image and registry exporters](https://docs.docker.com/build/exporters/image-registry/)
  (`push-by-digest`)

## Amendment (2026-12-29): one script cuts a server release

**Ticket:** #1440. **Owner decisions:** the "Owner decision" sections and comments on #1440 of 2026-11-22,
2026-12-02, 2026-12-22 and 2026-12-29. **The deploy itself:** ADR-0091.

### What changes

- `scripts/release.sh`, run by the owner in a terminal, does a whole server release from the newest
  deployable commit on `main`: it waits for CI, shows the change list and the proposed number, asks for
  production, waits for the owner's approval in the browser and for the deploy, and tags and publishes
  after one `y`. §1 stays as it is: the release is a tag plus a GitHub Release on the commit production
  runs, and it builds nothing. §3 stays too: no workflow starts on the tag.
- **The script never approves, rejects, cancels or repeats a run.** The approval of a live deploy needs the
  owner's own sign-in, because a token kept on a computer can leak. So the script works with a login that
  may not approve.
- **`scripts/release.sh --list`** shows what is on `main` but not released, and the proposed number. It
  starts nothing.
- **The changed files decide what counts for the server's number**, not the title of the issue. A PR counts
  when it changes the website, the translation API, the sign-in server, the code they share, or their
  configuration on the server (`scripts/release-changes.sh`, `SERVER_PATHS`). Then the labels of its closing
  issues decide, by the wiki page `Wersje-systemu`: a feature gives the next minor, otherwise a bug the next
  patch. A PR that changes only the app or the patcher is listed in its own group, because the app has its
  own numbers. The script never proposes 1.0.0.
- **AI writes the notes, and never blocks a release.** One headless `claude` call with no tools turns the
  change list into text. When it fails, the notes are the raw list. The owner reads and can edit the notes
  before anything is published. The list holds texts from public issues, and the CLI adds the content of a
  file to the prompt for every `@path` in it, even with no tools. So the script takes every `@` out and
  denies the call every read.

Replayed over the 19 releases from v0.2.0 to v0.17.1, the file rule proposes the number that was really
used 17 times. It proposes nothing for v0.12.0, which had only app features, and for v0.17.1, whose one
server PR closed no issue. When nothing is proposed, the script asks for a number before the deploy. The
owner can also change the number at the last prompt.

### Alternatives considered for this amendment

- **A "Next release" issue that CD keeps up to date** (the first decision, 2026-11-16). Dropped by the
  owner: 20 of the 22 good production deploys became a release within minutes, so the issue would open and
  close at once. `--list` gives the same facts when somebody asks.
- **The `M4-` prefix of an issue's title marks an app change** (2026-11-22). Dropped by the owner: #1650 had
  the prefix and added a page to the website, so the rule would have proposed no release for v0.16.0. It
  gave the right number for 15 of the 19 releases.
- **No split between the server and the app.** Right for 16 of the 19, and the least code. Rejected: a
  feature of the app would raise the server's number.
- **A release from *Run workflow* in the browser, like the desktop app.** Rejected: the notes call would
  need a long-lived Claude login in the Actions of a public repo.
- **A draft release that the owner publishes by hand, or raw issue titles as the notes.** Rejected by the
  owner. The titles describe problems, not what changed, so they are only the fallback.
