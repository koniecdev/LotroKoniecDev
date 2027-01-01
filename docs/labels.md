# Issue labels

One taxonomy, **shared with the maintainer's other repository**: same names, same colours, same
descriptions. Only the `area-*` values and the release-gate label differ, because the codebases
differ. A label change in one repo is ported to the other in the same session.

Five axes. A well-formed ticket carries **one `priority-*`**, **one `type-*`**, and
**zero or more `area-*`**. `type-*` has no exception: a decision ticket carries the type of the
work it will produce plus `question`. A bug **found in production** (`escaped-to-prod`) also
carries **one `severity-*`**.

## `priority-*` — how urgent (the loop reads this)

| Label | Meaning |
|---|---|
| `priority-critical` | Priority 0: blocks production, the deploy pipeline or the backlog loop |
| `priority-high` | Priority 1: worked before anything medium or low; the loop picks these first |
| `priority-medium` | Priority 2: the default for planned backlog work |
| `priority-low` | Priority 3: worth doing, nothing depends on it |

`scripts/claude/next-ticket.sh` sorts by these four, then by issue number. An unlabelled ticket
sorts last.

## `severity-*` — how bad it is for the user

Priority says how urgent a bug is **for us**. Severity says how much damage it does **to the user**.
The two drift apart: a typo on the landing page can be `priority-critical` (embarrassing in front of
users) and `severity-trivial` (nobody loses anything) at the same time. A data-loss bug in a panel
five people use is the reverse.

| Label | Meaning |
|---|---|
| `severity-critical` | Data loss, security hole, or the app is unusable for the user |
| `severity-major` | A main function is broken for the user, no workaround |
| `severity-minor` | Works but wrongly; the user has a workaround — the default choice |
| `severity-trivial` | The user loses nothing: cosmetics, typo, visual detail |

`severity-*` is **required on any `escaped-to-prod` bug, optional everywhere else**. Any other bug
may go without one, because `priority-*` already answers the queue question. A guessed severity is
worse than a blank: `escaped-to-prod` crossed with severity is the only number that says how much
harm gets past our checks, and invented values turn it into noise. So old bugs are never backfilled
(#787). `priority-*` stays a queue decision the owner can correct later.

One more label lives next to these: `escaped-to-prod`, applied by the owner to any bug **found in
production** that CI did not catch, whoever found it. It is not an axis. It is the only signal
that says how often a defect gets past CI and the staging rollout, so it must be applied every
time, or the count means nothing.

## `type-*` — what kind of work

| Label | Meaning |
|---|---|
| `type-feature` | New user-visible capability or a new vertical slice |
| `type-bug` | Something isn't working |
| `type-refactor` | Internal restructuring, no behaviour change |
| `type-test` | Test coverage or test infrastructure |
| `type-infra` | Build, CI/CD, deployment, tooling or repo scripts |
| `type-docs` | Documentation only |

GitHub's own issue types (`Task`, `Bug`, `Feature`) do not replace these labels, and we do not set
them. `scripts/release-changes.sh` works out the next version number from the labels. A ticket has only
one issue type, and an epic's is `Epic` (**Title convention**), so the type could not also say what
kind of work the epic is. A type that somebody else set can stay, because no tool of ours reads it.

## `area-*` — which part of the system

| Label | Meaning |
|---|---|
| `area-frontend` | Blazor SSR frontend |
| `area-api` | HTTP API surface: endpoints, contracts, HATEOAS |
| `area-domain` | Domain layer: aggregates, value objects, domain services |
| `area-auth` | Authentication and identity |
| `area-patcher` | **This repo only**: the Patcher CLI (DAT export/patch/launch) |

## Title convention

A title carries only what the labels cannot say. **The rules below are the same in both repos**;
only the identifier list and the examples are per-repo (#787).

- **No `type-*`/`area-*` echo.** Drop a leading tag that is nothing but a label's own word:
  `BUG:` / `Bug:` / `[BUG]` / `[Bug / UX]`, `Perf:`, `FE:`, `API:`, `Infra:`, `CI:`, `Docs:`,
  `Domain:`, `Tests:`, `Patcher:`. The default shape is a plain sentence: capitalize the first word
  (unless it is a literal, such as the file name `patch.bat`), no trailing period.
- **A topic lead-in that is not a label synonym stays.** `Game versions:`, `Flaky test:`,
  `Search:`, `File storage:` name a subsystem, screen, endpoint or file, which no label carries.
  A named system may also go into the sentence where that reads better.
- **Keep a prefix when it is a real identifier used elsewhere**: this repo's milestone/epic codes
  `M{n}-NN:`, `TP-NN:`, `UR-NN:`, `SEC-NN:`, `PERF-NN:`, `LEGAL-NN:`, `OBS-NN:`, `WIKI-NN:`,
  `[Epic] …`. They are also this repo's release-gate tracking (see `post-mvp` below), so
  never drop them, and never invent a new one without a real cross-reference behind it.
- **An epic carries three signals and needs all three**: the `epic` label, an `[Epic] ` title
  prefix, and the GitHub issue type `Epic` (`gh issue edit <n> --type Epic`). The first two keep the
  picker off it: it skips a ticket with the `epic` label *or* a title that starts
  `[Epic]`/`[Tracking]` (`scripts/claude/next-ticket.sh`), so each one covers for the other when
  somebody forgets it. A ticket named by hand never goes through the picker, so never name an epic.
  No tool reads the type. It is for the person reading the list, who sees it beside the title and can
  filter by `type:Epic`. Epics closed before 2026-12-29 have no type and keep their old titles.

## One bug class per ticket

A small defect that is older than the diff goes into a collective ticket (**Collective tickets**,
below, which also names the few that go elsewhere). The rules here are for every other defect, and
for a case that goes to an open ordinary ticket of its class.

This section covers a defect a session finds on its own: a bug, a flaky test or a missing check
that a review turns up next to the code it reads. **These rules are the same in both repos**; only
the examples differ.

A ticket for such a defect names one **class**: one kind of wrong result in one flow. It does not
name the single case someone happened to hit.

- **Name the class, and give the case you found as its first example.** The title says what goes
  wrong in general, like "The e-mail change confirm and undo pages show the wrong result", not one
  state of it. The body gives the case you found with its failure scenario, and one task: find
  every case of this class in the flow, fix each one, and give each its own test. A class can have
  more than one cause; each cause gets its own checkbox.
- **Cases with one cause always share a ticket**, even when they show up in more than one flow.
  Otherwise, a different kind of wrong result or a different flow is a separate ticket.
- **A case of the class your own ticket names is not a follow-up.** For an older ticket that names
  only one case, the class is that case's class. Finding the other cases is that ticket's task, so
  fix it in your diff with its own test, and name it under Shipped in the report.
- **Name whose job the check is before you file.** A case that asks one of our parts for a new
  check of what another of our parts sends, for an answer that part never sends by design, is not
  a defect of the part that receives it, so it is not filed. If a real path makes our part send
  that answer, file the case against that part, with the path. What always stays a finding and
  what never is: ADR-0067 §7 and §8, and ADR-0008 §3 for startup checks. This rule sorts findings;
  it does not drop any.
- **Look for a ticket of the same class before you file.** A collective ticket does not count here.
  - **Open, and nobody has started it** (no branch, no PR, no loop worktree for it): read its body,
    add the case as a new checkbox, and write the body back with `gh issue edit --body-file`. Then
    post a comment that names the case, says where it was found and says nobody has checked it
    live. Later comments override the body and any older plan, so the comment keeps the case from
    being missed. Add any process label, such as `audit`, that a new follow-up would get.
  - **Open and already started, or closed as completed:** file a new ticket and link the old one.
    A ticket closed as not planned has already decided the case: point to it instead. One that was
    folded into another ticket (closed as a duplicate, most of the time) names that ticket in its
    last comment: look at that one. Search for both on purpose, because a keyword search over open
    tickets never shows them:
    `gh issue list --state closed --search "-reason:completed <key words>"`.
- **Never put unrelated fixes in one ticket to save sessions.** One unclear fix would block the
  other, and the review gets less sharp. The one exception is a collective ticket.
- **Never drop a finding.** This rule changes the shape of a ticket, not the number of bugs found.
  A case that does not get a new ticket goes into an existing one. A session re-reads its ticket
  before `gh pr create` (`/ticket` step 8), so a case added after it started is never closed
  unfixed.

Why: a review reads the code around a change, and the fix for one case sits right next to the next
case. Filed one case at a time, each case costs a ticket and a full session, and each session finds
the next case: eleven tickets for two classes before this rule (#1011).

## Collective tickets

A small defect that is older than the diff gets no ticket and no session of its own. It becomes one
case of a collective ticket, whoever can meet it, us included (owner decision of 2026-12-29, #1942).
`/ticket` step 7 says what "small" means. **These rules are the same in both repos**; only the parts
differ.

Each part has one open ticket that collects new cases, with the labels `collective` and
`priority-low`:

| Part | Its other labels |
|---|---|
| Docs, rule texts, code comments and env templates | `type-docs` |
| Scripts, CI and containers | `type-infra` |
| The patcher and the desktop app | `type-bug`, `area-patcher` |
| The server code: the website, the translation API, the sign-in server | `type-bug` and its `area-*` |

A defect that is only in a document, a rule text, a code comment or an env template belongs to the
first row, wherever the file is. A defect in a test belongs to the part that the test covers. Any
other defect belongs to the part whose behaviour is wrong, also when its fix changes a document.
When two parts are wrong, take the first of them in this table.

**These small old defects go elsewhere:**

- A case of a class that an open ordinary ticket names, when nobody has started that ticket: it goes
  there.
- A fix that needs the owner's choice: its own ticket with the `question` label, so it does not hold
  the others.
- A place where the wiki and the product disagree: its own ticket (`CLAUDE.md` → "Source of truth").
- A defect inside `scripts/claude/`, a serious one too: it is fixed in the loop engine (`CLAUDE.md` →
  "Loop mode"), so it gets an issue there and a comment on the one open ticket here that collects
  engine bugs (in this repo #1236; when it is closed, file a new one). A session that cannot reach
  the engine writes only the comment. A hole that stays private keeps its own route (`/ticket`
  step 7, bucket 2).

**To add a case:**

- Find the ticket with `gh issue list --label collective`, and read its list and its comments: a
  case that is already there is decided. A collective ticket for one screen or function takes the
  cases of that screen or function while it is open. New ones are made only per part.
- Among the part's open tickets that nobody has started (no branch, no PR, no loop worktree), take
  the one for its screen or function. When there is none, take the lowest number that covers the
  whole part, never a ticket for another screen. Check this right before you write. When none is
  free, file a new one for the part. Its title is "Small defects in <the part>", with no count. Its
  body has `## Problem`, `## Fix` and `## What you get` in plain words, points to this section and
  holds the case as the first `- [ ]` line under `## Cases`.
- Write **one comment per case, and never edit the body**: when two sessions edit one body at the
  same moment, one case is lost. The comment is one `- [ ]` line: the place (`file:line` and the
  member or the words there, because lines move), what is wrong, what is right, where it was found,
  and whether anyone saw it happen.

**To work one:**

- After the READY verdict, only this session edits the body. Before the branch it adds the cases
  from the comments of people with write access and takes out the ones that leave. A case that leaves
  later comes out too.
- Check each case against today's code. One that is not true, is already done, is accepted as it is
  by an older decision, is named by another open ticket, or is another part's job (ADR-0067 §8)
  needs no change: its box gets the reason.
- **A case leaves the list when it needs the owner's choice, waits for an open ticket, is a place
  where the wiki and the product disagree, needs an edit inside `scripts/claude/`, or turns out much
  bigger than it looks.** It never stops the run, at any step, the review included (a choice about a
  small finding in its fix gets its own ticket instead, and the case stays: `/ticket` step 7,
  bucket 1). Take its commits out of the diff. What stays gets the quick checks and a review round,
  as after any other fix.
- **Where a case that leaves goes:** reopen its old ticket, or file a new one, and say there in a
  comment that the case left #… and why. Only then take its line out of the body, so a run that
  stops in between loses no case. For a choice, add the question, the recommended answer, the label
  and the last line that `/ticket` step 7 asks for. For a wait, put a `Depends on #…` line in its
  body. An edit inside `scripts/claude/` reopens nothing and takes the route above.
- Each case gets its own commits, and a changed behaviour gets its own test.
- Another case of a listed case's class is fixed here too. Any other small old defect goes to the
  next collective ticket.
- The pull request names every case: fixed, no change needed and why, or moved to #…. Right before
  `gh pr create` the session ticks the boxes of the first two kinds and makes `## What you get`
  true: one line for each fixed case that a user can see, and no line for a case that left or needed
  no change. The release notes are written from the ticket's sections and never see the list. A tick
  from an earlier run proves nothing when its pull request was not merged, so check that case again.

## Epics — how children are attached

The three signals above say a ticket **is** an epic. This says what is **under** it.

**An epic's children are GitHub sub-issues, never a list in the body.** GitHub shows them as a
panel above the description (the child rows plus a progress bar) and stamps a parent link on each
child. That panel answers "which tickets are under this?" without reading prose. Wire them with
`gh issue edit <epic> --add-sub-issue 12,13,14`, in the order the series reads rather than by issue
number.

Three things to know before you wire one:

- **One parent per issue, and a second `--add-sub-issue` does not fail: it silently reparents.**
  Adding a ticket that already sits under another epic takes it from that epic, with a success
  response and no warning. Run `gh issue view <n> --json parent` first whenever a ticket could
  belong to two epics. When two epics both want one, the epic whose identifier series the ticket
  carries wins, unless the other epic's body explicitly claims it out of that series (a deliberate
  promotion beats the prefix).
- **A markdown task list creates no relationship.** `- [ ] #123` in a body renders a checkbox and
  binds nothing: the child's `trackedInIssues` stays `0` (#789).
- **An epic can nest under another epic** (GitHub allows 8 levels, 100 children per parent). That
  is the answer when a tracking parent would otherwise have to take another epic's tickets.

**Checkboxes in an epic body mean acceptance criteria for the epic itself, and nothing else.** A
child list in the body is commentary (running order, dependencies, notes), so it uses plain
bullets. Two sources of completion state, one live and one ticked by hand, drift apart.

## Process and state

| Label | Meaning |
|---|---|
| `epic` | Tracking parent that only groups child tickets; the loop never picks it. It also needs the `[Epic] ` title prefix and the issue type `Epic` (**Title convention**), and the children are sub-issues (**Epics**) |
| `collective` | Collects small old defects of one part of the system (**Collective tickets**); the loop never picks it, and the owner names it when it should be worked |
| `audit` | Finding from an autonomous audit session; triage before `/backlog` |
| `loop-blocked` | `claude-loop`: needs human input |
| `escaped-to-prod` | Found in production, not caught by CI — the escape-rate signal |
| `post-mvp` | Parked beyond the current release gate; do not work it before MVP ships |
| `on-hold` | Do not merge yet: `/merge-train` skips it until a person reads the PR and removes this label |
| `needs-windows-check` | Do not merge yet: the PR changes code that runs only on Windows, and no CI job can try it with the game file. `/merge-train` skips it until someone tries the PR on Windows, writes the result in a PR comment and removes this label |

**`needs-windows-check` is added when a PR opens (#1250).** `.github/workflows/labeler.yml` adds
it when the PR changes a path that `.github/labeler.yml` lists. The check is the full `dotnet test`
on Windows with the game file, which runs the E2E suite that no CI job runs and the one test of
`Tests.Infrastructure` that needs the file, plus the steps the PR lists under **Before merge, on Windows**. The `windows-tests` workflow runs the two adapter suites on
a Windows runner without the game file (#1450); its green run does not replace this check. Copy the
game's `client_local_English.dat` into `tests/LotroKoniecDev.Tests.E2E/TestData/` first (see
`tests/LotroKoniecDev.Tests.E2E/README.md`); without it every E2E test and
that one test skip, and the check is not done. The PR comment gives the pass and skip counts of both
suites, not just "green". A session that runs
on Windows does the check itself and puts those counts in its report; the owner removes the label
when they read the PR.

The workflow runs only when a PR opens, so some PRs get no label: a later push that brings in
Windows-only code, a file moved out of the listed paths, or a workflow run that failed or never
ran. A run that GitHub refuses to start shows only in the Actions tab, not on the PR. A PR from a
fork gets no label, whatever its run shows: its token is read-only. A PR that opens with a merge
conflict gets none either: GitHub starts no run for it, and the push that fixes the conflict is not
a trigger. When such a PR changes Windows-only code, add the label by hand. Do the same when a
change reaches Windows-only behaviour from another folder, for example a new write path into the
game file in the patcher Domain. The name lives in three places: the label on GitHub,
`.github/labeler.yml` and the train's skip list. Rename it in all three at once, or the hold stops
without a warning.

`post-mvp` is this repo's release gate. This repo tracks "required for the release" through the
`M{milestone}-{nn}` title prefix, not through `release-*` labels.

The picker skips `loop-blocked`, `epic`, `question`, `wontfix`, `invalid`, `duplicate`, `audit`,
`post-mvp` and `collective` (`skip_labels` in `scripts/claude-loop.conf`); see `docs/claude-loop.md`.

## Housekeeping

GitHub defaults: `question`, `duplicate`, `invalid`, `wontfix`, `good first issue`, `help wanted`.

Dependabot applies `dependencies`, `github_actions`, `.NET` and `docker` to its own PRs. Its PRs for
the compose files (Caddy, and the observability group) also get `on-hold`, because no CI check runs
them the way a server does (ADR-0060 §4).
Renaming or deleting `on-hold` removes that hold without a warning: Dependabot drops a label the
repo does not have, and the train then merges the PR unread.
