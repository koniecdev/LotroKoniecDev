# ADR-0060: The Loop Stops at the Pull Request, and the Owner Approves by Assigning Themselves

**Status:** Accepted
**Date:** 2026-09-27
**Decision-makers:** Solo maintainer
**Related:** `scripts/claude/backlog-loop.sh`, `scripts/claude/work-ticket.sh`,
`scripts/claude/next-ticket.sh`, `.claude/commands/work-ticket.md`, `.claude/commands/backlog.md`,
`scripts/claude/LOOP.md`, `docs/claude-loop.md`, `.github/dependabot.yml`, the maintainer's
`merge-train` skill (outside this repo); ADR-0026 (its §D is reversed here); ticket #884 / PR #895
(per-worktree E2E images); ticket #1317 (the loop's code becomes a copy of the shared engine);
ticket #1763 (Dependabot's branches are deleted), `.github/workflows/delete-merged-dependabot-branches.yml`,
`scripts/ci/delete-merged-dependabot-branches.sh`; ticket #1923 (GitHub deletes every merged branch),
`.claude/commands/ticket.md` (step 0)

## Amendment (2027-01-02): GitHub deletes the branch of every merged pull request

**Replaces the house rule "branches are never deleted", which §5 leans on, and the "our own branches
stay" part of the 2026-12-19 amendment (owner decision of 2026-12-28, #1923).** The repository
setting "Automatically delete head branches" is on. GitHub deletes the branch of a merged pull
request within seconds of the merge, ours and Dependabot's alike, and "Restore branch" on the pull
request brings it back. A branch with no merged pull request stays, so parked work is safe, and the
local branch in a clone stays too. Nobody deletes a branch by hand, except a stuck Dependabot branch
as the runbook says. The train still passes no `--delete-branch`: the setting does that work.

**Why.** On 2026-12-28 the repository had 765 branches, and 719 of them belonged to merged pull
requests. The owner had those 719 deleted and no longer wants to keep our merged branches. Keeping
them was the first reason to turn this setting down on 2026-12-19. No command or script here needs
such a branch: GitHub keeps a pull request's commits under `refs/pull/<n>/head`, and the loop and
`/ticket` read them there.

**One cost: the off-site copy holds less.** The nightly copy of the repository takes branches and
tags only, and leaves `refs/pull` out on purpose (ADR-0071, point 10). So it no longer holds the
separate commits of a merged pull request, only its one squash commit on `main`. Should GitHub be
lost, all the code is there, but not the steps inside each pull request.

**A ticket's pull requests prove that its work shipped, never its branches.** `/ticket` step 0
looked for the ticket's branch and then for that branch's pull requests. With the branch gone it
found nothing, and a new run could do the same work again (#443 and #362 were in that state). It now
asks for the branches and for the pull requests, both every time.

**The Dependabot sweep stays, as a precaution.** None of the 35 pull requests merged from
2026-12-28 16:00 UTC to 2027-01-02 11:01 UTC kept its branch, so nobody has seen the setting miss
one. Only one of the 35 was Dependabot's. The other reasons of 2026-12-19 still hold: the setting
lives outside the code, and it does not catch a missed delete, which stops Dependabot's next pull
request with no error. The sweep's run after each merge stays too, because the daily run comes too
late for that morning: from 2026-12-20 to 2027-01-01 GitHub started it between 10:48 and 14:14 UTC,
after Dependabot's runs of about 06:00 UTC.

**Alternatives weighed.**
- *Keep the setting off, and let the sweep delete our merged branches too.* The rule would live in
  the repository. But the owner chose the setting, and a missed branch of ours blocks nobody.
- *Remove the sweep, or only its run after a merge.* One missed branch would then cost at least
  Dependabot's next pull request with that name, with no error to tell us.
- *Find a ticket's pull requests with `gh pr list --search "head:<n>-"`.* It is faster (under a
  second against about five) and gave the right answer every time we compared. But `gh` cannot tell
  that a search answer is partial, so a miss would look like "no pull request". The full list with a
  filter on the branch name fails with an error instead, and the loop already uses the same filter.
- *`gh issue develop --list`, or the pull requests that close the issue.* GitHub drops a branch from
  the first when a pull request opens, and the second misses a "Part of #n" pull request such as
  #446.

## Amendment (2026-12-19): Dependabot's branches are deleted, and only Dependabot's

**Narrows §5 and the house rule "branches are never deleted" (owner decision on #1762, #1763).**
Our own branches stay, as before, and the train still never passes `--delete-branch`. A workflow
now deletes the branch of a merged pull request that `dependabot[bot]` opened. (Replaced 2027-01-02,
see the amendment above: GitHub now deletes our merged branches too.)

**Why.** Dependabot names its branch after what it updates: the image or group and the target
version, never the digest. It uses the same name for the next update of the same image or group,
so every new build of the .NET 10.0 images gets the name of the last one. While a branch with that
name exists, the next pull request is lost with no error: the job log says `created`, the call that
creates the pull request answers 204, and no pull request appears. Every lost create since
2026-10-04 was aimed at a name whose branch still existed, and every create aimed at a free name
opened a pull request. Dependabot used to delete its own branch after a merge, but not any more:
it deleted the branch after all 38 merges before 2026-10-21, and after only 18 of the 33 since,
with no reason we could find (merges seconds apart got different results). The branch of #1286 was
kept, and the .NET base images got no new build from 2026-11-09 until #1762 moved their pins by
hand, after every deploy had stopped at the image scan. postgres and RabbitMQ lost theirs every day
from 2026-12-16.

**What runs.** `delete-merged-dependabot-branches.yml` runs `delete-merged-dependabot-branches.sh`
on three triggers: a merged Dependabot pull request, every day at 05:17 UTC (corrected 2027-01-02:
GitHub started that run hours late on every day measured, after Dependabot's own runs of about 06:00
UTC; the amendment above has the times), and by hand. Every run checks every branch under
`dependabot/` and deletes one only when no pull request is open on it, its newest pull request was
opened by `dependabot[bot]` and merged, and the branch still points at that pull request's head commit
when it is read right before the delete. A merged one that points at another commit fails the run, because it blocks
Dependabot like the others and only a person can tell why it moved. A branch with no pull request,
or whose newest pull request was closed without a merge, stays with a warning. The branches that
existed on 2026-12-19 go once, before the merge, in one run of the workflow from #1763's branch:
the sweep deletes the 15 merged ones, and a temporary step deletes the branch of #642, which
Dependabot closed itself without a merge, so the daily run does not warn about it every day.

**Alternatives weighed.**
- *GitHub's "Automatically delete head branches" setting.* It deletes every head branch, ours too.
  A repository rule against deleting branches other than `dependabot/**` could keep ours, but both
  are settings outside the code that only the owner can change, neither catches a missed delete,
  and the ruling asked for a small workflow. (Chosen on 2026-12-28 after all, beside the workflow:
  see the amendment above.)
- *Delete only on the merge event.* A run that is missed or fails, or a merge before the workflow
  landed, would leave a branch that blocks its image or group for good, which is the bug itself.
- *Delete only once a day.* Up to a day late; a Dependabot run right after a merge would still lose
  its pull request. The merge trigger costs one `if:`.
- *A separate merge-event path that deletes the one merged branch from the event's payload.*
  GitHub's docs say that payload can be empty for a merged pull request, and a second path needs its
  own checks and tests. The same full sweep on every trigger reads the payload only to decide
  whether to run.
- *`--delete-branch` in `/merge-train` for Dependabot pull requests.* It misses a merge in the
  browser, and the train lives outside this repo.
- *Also delete the branch of a Dependabot pull request closed without a merge.* The ruling covers
  merged ones only. Dependabot deleted 12 of the 13 such branches itself, and the 13th (#642) is
  the one the temporary step deletes once, above.
- *A branch name unique to each run.* Dependabot has no such option: its branch name template has
  no value that changes from run to run.

## Amendment (2026-11-11): the loop's code is a copy of the shared loop engine

**Keeps §1's rule that the loop runs only reviewed code, for the copy (#1317).** `scripts/claude/`
is now a byte-for-byte copy of the maintainer's shared loop engine, with the stamp
`scripts/claude-loop.engine` (which engine commit) and this repo's settings
`scripts/claude-loop.conf` beside it. The conductor refuses to start when `scripts/claude/`, the
stamp or the settings differ from `origin/main` (`LOOP_ALLOW_LOCAL_SCRIPTS=1` is still the explicit
way round it). A new engine version reaches `origin/main` only in a reviewed PR of this repo,
worked by hand, never by the loop, so the code that runs is still the code the owner reviewed. The
rest of this ADR stands: the loop stops at the PR, and the owner approves by assigning
themselves. The manual moved to `scripts/claude/LOOP.md`, where the two sections the amendments
below cite keep their names; `docs/claude-loop.md` explains this repo's settings.

## Amendment (2026-10-11): a PR merged before its session ends counts as done

**Narrows §1 and the Implementation Notes.** The PR a worker reports no longer has to be open. A
session opens its PR about 15 minutes before it ends, and the PR looks finished in that time, so
the owner may merge it. The loop used to count such a ticket as failed, and two of them in a row
would have stopped the run (#1082). Now a merged PR from the ticket's own branch, opened after
the session started, is a success with its own outcome, `merged`: no resume, no failure count,
and the worktree goes as for an open PR. A PR closed without a merge, or merged before the
session started, is still an error. The loop never merges, as before. Details:
`scripts/claude/LOOP.md`, "Outcomes & triage".

## Amendment (2026-10-05): the merge train fixes conflicts itself, and its fix keeps the approval

**Narrows §4 and the 2026-09-28 amendment.** The owner's rule: the merge train always rebases a
branch and fixes its conflicts itself. It no longer leaves a PR in conflict for a person. In the
owner's words: "ufam że zrobi to dobrze, nie potrzebuję re-review robić" (I trust it to do this
well, and I do not need to review it again).

Until now a conflict stopped the train. On 2026-10-05, PR #979 was approved but could not merge
after #967 and #968 landed. Its conflict fix would have counted as new code, so the PR would have
gone back to the owner for a second review of work that was not part of the change they had read.

What changes:

- An approved PR in conflict, a PR GitHub cannot rebase, and a branch that holds a merge commit go
  on a "to resolve" list. The session that runs the train rebases each one in its own worktree and
  fixes the conflicts. It then runs the full gate from `CLAUDE.md`: the Release build, the whole
  test suite and the guard scripts. Only a green result is pushed, with `--force-with-lease` pinned
  to the head the fix started from.
- A rebase can break the code without a conflict marker. In #979, main got the same test helper
  in #968, so the rebase left two copies of it and the tests stopped compiling. The session looks
  for this kind of break, and puts each such fix in its own commit, so the PR shows what the train
  changed.
- After the push, the train writes the fix to a ledger on the maintainer's machine. It writes it
  only when all of these hold:
  - the PR head is the pushed fix;
  - the branch's push log shows the fix pushed straight over the head before it, at or after the
    owner's assignment;
  - the fix holds no merge commit;
  - the head before the fix held the owner's approval.

  So code someone else pushed in between can never be recorded.
- The approval gate also accepts a head that is the recorded fix, or the recorded fix rebased
  cleanly onto `main`, but only while the push log still shows that fix pushed over the head
  before it. A conflict fix the train did not record, or anything pushed on top of a recorded fix,
  still voids the approval.
- A PR the owner has not approved is not fixed. The train skips it, as before.
- Dependabot fixes its own branch. The train asks it to rebase, or to recreate the branch when a
  merge commit shows someone edited it, and merges the PR in a later run.

The cost: the owner merges conflict fixes they did not read. The full gate runs on every fix before
the push, and the fix stays visible in the PR. Like the rest of the approval rule, the ledger lives
outside this repo. If it is lost, the gate refuses the fixed PR, and the owner assigns again. The
ledger is a plain local file, and the rule "record only your own fix" lives in the merge train's
instructions, not in code. A session that writes a false line still needs the push it names in the
push log, but it is the same kind of trust as the assignee, which any session holding the owner's
token could set.

## Amendment (2026-09-29): a worktree kept after a usage limit is resumed, not skipped

**Narrows §2 and §3.** When a worker hits the usage limit, it now keeps the ticket's worktree exactly as
the session left it and records the session in a marker inside that worktree's git folder (#934).
The next run of the ticket resumes that session there instead of skipping the ticket as "already in
flight", and the picker no longer hides such a ticket. Any other worktree still means a session is
on the ticket, and an open PR still means the ticket waits for review, with one exception: an open
PR from the kept worktree's own branch belongs to the session that is resumed. So the salvage and
removal in §2 now happen when the resumed session ends, not at the limit. Nothing here merges or
assigns. Details: `scripts/claude/LOOP.md`, "A session stopped by a usage limit, or DONE without a
PR".

## Amendment (2026-09-28): rebase only, and the push log decides what the owner read

**Supersedes §4's "a merge commit, never a rebase" and its push-time rules.** The owner's rule: a
feature branch is brought up to date by a rebase only, whatever tool does it. A merge of `main`
into a branch never happens.

The merge-commit update had a cost nobody saw on 2026-09-27. Once a branch holds a merge of `main`,
GitHub's rebase button can no longer update it: a rebase replays each commit on its own and meets
again the conflict that the merge had already resolved. PR #904 got stuck exactly like that.
Sessions copied the idea too, and "fixed" a conflict with a local `git merge origin/main`.

A rebase is a force push, and until now any force push after the assignment voided the approval.
The review of this change also found two older holes in the gate:

- The push time of a commit was its first check suite. That is the first time GitHub saw the
  commit anywhere, not the time it reached this PR. A commit dropped before the review and pushed
  back after it passed as "old".
- Any two-parent commit made by GitHub counted as "brings in `main` and nothing else". A conflict
  resolved in GitHub's web editor makes exactly such a commit, and it holds new code.

So the gate now works from GitHub's push log for the branch (the Activity API). It lists every
push and force push, with the commit before and after it:

- The approved commit is the head after the last push before the owner's latest assignment. A
  push in the same second as the assignment counts as after it, so a tie refuses.
- If nothing was pushed after the assignment, the PR head must be the approved commit.
- If something was, the train fetches the approved commit, the head and `main` into a cache repo.
  Then it merges the approved commit into the `main` commit that the head sits on
  (`git merge-tree`). The approval holds only when that merge is clean and its tree is exactly the
  head's tree. A conflict resolution, extra code, or a rebase onto another branch is code the owner
  has not read. The owner reads it and assigns again.
- A branch that holds a merge commit is refused, in every repo, whatever made it.
- The branch must live in this repo. The push log of a fork's branch cannot be read, so such a PR
  is refused.

The train updates a branch that is behind with `gh pr update-branch --rebase`. When GitHub cannot
rebase it (a conflict), the train leaves the PR for a person and never falls back to a merge
commit. The fix is a local `git rebase origin/main` and a `--force-with-lease` push. The same check
applies to that push, so a clean local rebase keeps the approval too.

(Narrowed 2026-10-05, see the amendment above: a conflict is now the train's own job, and its
recorded fix keeps the approval. A branch that holds a merge commit, or one in conflict, goes on
the train's "to resolve" list instead of being refused.)

## Context

Until now the backlog loop merged its own work. `work-ticket.sh` waited for `pr-verify`, checked
the CodeQL alerts and ran `gh pr merge --squash`, one ticket after another. ADR-0026 §D rejected a
human approval step on purpose: the loop was built for overnight runs that nobody read.

That is no longer how the owner works. Since the PR and issue texts became readable (September
2026), the owner reads every PR. The flow that grew around it is:

1. A recon session lists independent tickets (for example every open `type-bug` + `area-auth`).
2. Three to five sessions each run `/ticket <n>` in their own worktree cut from `main`.
3. The owner reads each PR, then merges the reviewed batch with the `merge-train` skill.

The loop fit none of this. It merged before anyone read the PR. It ran one ticket at a time. And it
worked in the main checkout: it checked out `main`, pulled, and refused to start on a dirty tree,
so nobody could work there while it ran.

Three more facts shape the decision:

- **GitHub does not let an author approve their own PR.** Every PR here is opened with the owner's
  token, so the "Approve" review is not available. The owner already marks a reviewed PR by
  assigning themselves: #888, #895, #897 and #901 were each assigned on 2026-09-27, hours after
  their last commit.
- **`merge-train` merged every green PR from a trusted author**, reviewed or not, and it passed
  `--delete-branch`, which breaks this repo's rule that branches are never deleted.
- **Parallel worktrees break the E2E suites until PR #895 lands.** Each suite tags its Docker
  images with one fixed name per machine, so two worktrees can test each other's build (#884).
  PR #895 tags the images per worktree.

## Decision

### 1. The loop never merges

`work-ticket.sh` ends when the worker's PR exists (an open PR in this repo whose branch belongs
to the ticket; or one merged before the session ended — amended 2026-10-11). It does not wait for
`pr-verify` and does not touch the merge button. The conductor ends with a table of the PRs it
opened (checks and open CodeQL alerts as they stand at that moment). That table is the owner's
review queue.

Old loop code merged PRs, and the loop scripts run from whichever checkout starts them. So from
this change on, the conductor refuses to start when `scripts/claude/` there differs from
`origin/main` (`LOOP_ALLOW_LOCAL_SCRIPTS=1` is the explicit way round it, for work on the loop
itself). A branch cut before this change has no such guard and still runs the old conductor, so
the checkout that starts the loop must be brought up to date with `main` once.

### 2. One worktree per ticket, up to three at once

Each ticket runs in `.claude/worktrees/ticket-<n>`, cut from `origin/main` (the name a manual
`/ticket` session uses). The main checkout is never touched. The conductor runs up to three
tickets at once (`-j`, default 3). Three is the global cap on parallel sessions, and it is what the
owner already runs by hand; `-j 1` keeps the old serial behavior, and it is the setting to use
until PR #895 lands. Once a ticket ends, the loop commits any leftovers to a salvage branch (and
gives one to commits made on no branch, since removing a worktree drops its reflog), removes the
worktree, and removes the E2E images tagged for it. A rebase or merge left half done is never
committed over: that worktree stays as it is, for the owner. The branch always stays. Stopping the
loop stops each session and every process group it started (Claude Code runs each Bash command
in a group of its own), then salvages and cleans up the same way. (Narrowed 2026-09-29, see the
amendment above: a worktree whose session hit the usage limit is kept for its resume.)

### 3. A ticket already in flight is never started again

A ticket whose branch (`<n>-…`) has an open PR waits for the owner's review, so the picker does not
treat it as ready, and `work-ticket.sh` skips it even when it is named explicitly. An existing
`ticket-<n>` worktree means a session is already on the ticket, so that is skipped too. (Narrowed
2026-09-29, see the amendment above: a worktree the loop kept after a usage limit is resumed.)

### 4. The owner's assignment is the approval

No session and no script ever sets an assignee. The owner assigns themselves after reading a PR.
In this repo, `merge-train` merges a PR written by a person only when:

- the owner is an assignee, and the owner is the one who assigned them;
- the branch's push log shows which head the owner read: the one left by the last push before the
  owner's latest assignment;
- nothing was pushed after that, or everything pushed after it adds up to that head rebased onto
  `main` and nothing more, or to the train's own recorded conflict fix of it (amended 2026-10-05);
- the branch holds no merge commit, and it lives in this repo, not in a fork.

(Amended 2026-09-28, see the amendment above. The first version took each commit's push time from
its first check suite and let GitHub's own two-parent merge through.) The train brings a branch up
to date with a rebase, never a merge commit. It checks the approval before that update and again
right before the merge, and the merge call passes `--match-head-commit`, so a push that lands after
the last check makes the merge fail instead of merging unread code. To approve again after a push,
the owner unassigns and assigns again.

Bots keep the old rule. Dependabot is trusted by login and needs no assignee: its PRs are version
bumps that CI proves, and the owner never reviewed them one by one.

(Added 2026-10-04, #1001.) That reason holds only where a CI check tests what the PR changes. A
bot PR whose files no check tests is not proven by CI, so its Dependabot entry adds the `on-hold`
label, which the train skips. The owner reads the PR and removes the label, and the next train
merges it. Today this is the Caddy entry for the compose files: no check tests a compose file before
the merge, so a new Caddy first runs on staging, after it. (Since #1349 a CI test starts the new Caddy
with the servers' Caddyfile. The hold stays: the test sends only a few small calls, and the crash of
#988 came under real traffic.) An unread Caddy release took the staging box down once (#988). (Workflow files are parsed by actionlint before the merge, #404, so the
github-actions entry stays without a hold.) The train itself is unchanged. It cannot know which
files this repo's CI tests, so the entry that opens such a PR carries the hold.

(Added 2026-12-26, #1005.) A required check now reads these files before the merge:
`scripts/ci/check-stack-files.sh` renders every compose file and validates both Caddyfiles with the
pinned Caddy. The hold stays: the check sends no traffic, and the crash of #988 came under traffic.

(Added 2026-10-18, #1006.) This one changes the train: a hold counts until the merge call. The
train used to read the labels only when it picked the PRs, so a hold the owner added while the
train waited for that PR's checks did not stop the merge. Now it checks the labels and the draft
state on every poll while it waits, and once more on a fresh read right before the merge call,
after all the other checks. That fresh read also stops the merge when a push landed or the owner
unassigned themselves during those checks. If the train cannot read the PR there, it does not
merge. Label names match in any letter case, as on GitHub. The session that fixes conflicts checks
the hold and the approval again before it starts on a PR and before it pushes.

(Added 2026-10-22, #1191.) The train also reads on every poll whether the PR is still open. GitHub
reports the merge state of a closed or merged PR as unknown, and the train used to wait for such a
PR until its 30-minute timeout, with every PR behind it waiting too. Now a PR closed during the run
is skipped at the next poll as "closed without a merge", and a PR merged by hand is listed as
"merged by hand during the run", not as a skip. The same check runs when the train picks the PRs,
where a merged PR is skipped as "already merged", and on the fresh read right before the merge
call. While the train runs, it also reads a PR once more before it reports it as to resolve or as a
failed merge. The session that fixes conflicts also leaves a PR alone when it was closed or merged
after the roll-up, and the train does not record a conflict fix for such a PR. This changes no
approval rule: GitHub never merges a closed PR anyway.

### 5. The train never deletes a branch here

`merge-train` merges without `--delete-branch` in this repo, as the house rule requires. Other
repos keep their own setting. (Amended 2026-12-19, see the amendment above: a workflow, not the
train, deletes the branches of merged Dependabot pull requests. Amended 2027-01-02, see the amendment
above: GitHub's own setting, not the train, deletes the branch of every merged pull request.)

### 6. The provenance gate stays

The owner's review is a second line of defence, not a reason to drop the first. `issue-trust.sh`
(ADR-0026) still refuses any ticket with text from someone without write access, in front of every
session.

## Consequences

### Positive

- Nothing reaches `main` before the owner has read it, except the train's own conflict fixes
  (amended 2026-10-05).
- Several tickets run at once, so a batch takes the time of its slowest ticket, not the sum.
- The main checkout stays free while the loop runs.
- There is one merge path, and it is the same for PRs from the loop and from manual sessions.
- An approval does not survive a later push, so the owner never merges code they did not see.
  The one exception is the train's own conflict fix (amended 2026-10-05).

### Negative / Accepted Trade-offs

- Merges wait for the owner. The loop's throughput is now bounded by review time.
- PRs cut from the same `main` can conflict. After the first one merges, the second may need a
  rebase. When that rebase needs a conflict resolution, the train makes it, and the approval
  stays (amended 2026-10-05). Picking tickets that touch different areas still keeps this rare.
- GitHub does not enforce the assignee. Any session holding the owner's token could set it. The
  rule "no session sets an assignee" lives in the worker and `/ticket` prompts, and the staleness
  check limits the damage to code that was on GitHub when the owner assigned themselves. Since
  2026-10-05 the train's ledger is a second way in, with the same kind of trust (see that
  amendment).
- The gate knows when the owner clicked, not what the owner saw. A push that lands while the owner
  reads, before the click, counts as read. So the owner reloads the PR right before assigning.
- The gate trusts GitHub's push log (the Activity API). A branch whose log is missing, or does not
  reach the PR head yet, is refused until it does (amended 2026-09-28).
- The approval rule lives in the maintainer's `merge-train` script, outside this repo.
- The `on-hold` label of §4 is not tied to the code the owner read. When the train asks Dependabot
  to rebase a PR after the label is gone, Dependabot builds the change again and can pin a newer
  digest of the same tag, a rebuild the owner has not seen. The version stays the same. An owner
  who wants to see that digest first adds the label again (added 2026-10-04, #1001). This also
  works when the train is already waiting for that PR (#1006).

## Alternatives Considered

### A. Keep the auto-merge and review after the merge

Rejected. By then the change is on `main` and on staging. A bad change costs a revert PR instead
of a comment, and the review turns into a hunt through history.

### B. A second account opens the PRs, so the owner can use GitHub's "Approve"

Rejected for now. A required review would be enforced by GitHub itself. But it means a second
identity, its token on this machine, and a different git author for every commit, for one
maintainer. The assignee does the same job with no setup. Revisit when a second maintainer joins.

### C. An `approved` label instead of the assignee

Rejected. It is exactly as strong, and the owner already uses the assignee, which every PR list
shows by default.

### D. A required status check that enforces the approval inside GitHub

Rejected for now. A workflow on `assigned` and `synchronize` events could turn the approval into a
check that even a manual `gh pr merge` cannot skip. It costs a workflow run on every assignment and
push, and it would have to tell the train's own branch update apart from a real push. Revisit if a
PR ever merges without approval.

### E. Keep the loop serial

Rejected. With a worktree per ticket the tickets share no files, and the token cost per ticket is
the same either way, so serial only costs wall-clock time. `-j 1` stays available.

## Implementation Notes

- `scripts/claude/work-ticket.sh`: worktree from `origin/main`; skip (exit 12) on an open PR or an
  existing worktree; the session runs inside the worktree in its own process group, and a stop
  or a SIGKILL of the worker ends its whole process tree (the loop has no timeout: amended
  2026-11-22, #1503); no checks
  wait, no merge; the PR it reports must be open and belong to the ticket (or be merged during the
  session — amended 2026-10-11); salvage, then the
  worktree and its E2E images are removed; every exit writes its outcome to the `.meta` file.
- `scripts/claude/backlog-loop.sh`: up to `-j` workers; refuses loop scripts that differ from
  `origin/main`; a usage limit starts nothing new, waits for the running tickets, naps and retries
  the limited ones; a worktree failure (exit 10) or two failures in a row stop new starts; TERM
  stops every worker at once, even mid-nap; the roll-up table lists the PRs.
- `scripts/claude/next-ticket.sh`: a ticket with an open PR or a worktree is not ready (except a
  worktree kept after a usage limit — see the 2026-09-29 amendment).
- `scripts/tests/claude-loop-conductor.tests.sh` (new, in `pr-verify` and `ci`) pins the conductor;
  `scripts/tests/claude-loop-provenance.tests.sh` gains the in-flight cases.
- `.claude/commands/work-ticket.md`, `ticket.md`: never set an assignee; the wiki path works from a
  worktree. `.claude/commands/backlog.md`, `docs/claude-loop.md`, `CLAUDE.md` (Loop mode) follow.
- The maintainer's `~/.claude-account1/skills/merge-train/merge-train.sh`: the approval check
  (the push log and the tree check since 2026-09-28), a rebase-only branch update, the merge-commit
  refusal, `--match-head-commit`, and no `--delete-branch` for this repo, with its own offline
  self-test `merge-train.tests.sh` next to it. Since 2026-10-05 also the "to resolve" list, the
  `--record-resolution` call and the ledger of the train's own conflict fixes
  (`~/.local/state/merge-train/`). Since 2026-10-18 the skip labels and the draft state are read
  again on every poll and on a fresh read right before the merge call; that fresh read also
  refuses a moved head or a missing assignee, and the conflict-fix steps check the hold and the
  approval again (#1006). Since 2026-10-22 the first pass, every poll and that fresh read also
  check that the PR is still open, and so do the conflict-fix steps and `--record-resolution`
  (#1191).

## References

- ADR-0026 — the provenance gate; its §D ("require human approval before every loop merge") is
  reversed by this ADR.
- #884 / PR #895 — per-worktree E2E image tags, the precondition for parallel runs.
- `scripts/claude/LOOP.md` — the loop manual; `docs/claude-loop.md` — this repo's settings.
