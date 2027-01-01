# Claude backlog loop — this repository's part

The autonomous ticket loop runs every ticket in its own fresh headless `claude -p` process and its
own git worktree, and stops at the pull request (ADR-0060). It is maintainer-only: it needs write
access to this repository.

**The loop's code is not edited here.** `scripts/claude/` is a byte-for-byte copy of the
maintainer's shared loop engine, the same in every repository that runs the loop. The full manual,
with every outcome, setting and error message, is in the copy:

- [`scripts/claude/LOOP.md`](../scripts/claude/LOOP.md): the manual;
- [`scripts/claude/CONTRACT.md`](../scripts/claude/CONTRACT.md): what the engine reads from this
  repository (the settings, the prompts) and what this repository's prompts read from the engine;
- [`scripts/claude/README.md`](../scripts/claude/README.md): what each file does, and why the
  provenance gate exists.

This page holds only what this repository decides for itself.

## The normal flow

1. In an ordinary session, pick the tickets, for example every open `type-bug` + `area-auth`
   ticket that touches different files. `/preflight` helps.
2. Start the loop **in a plain terminal**, never from a Claude Code session (#969):
   `scripts/claude/start-loop.sh 812 830 842`, by its full path from another folder.
   `/backlog 812 830 842` prints that line for you. To let the running tickets finish and start
   nothing new, `touch .claude/backlog-loop.lock/stop-after-running` in the main checkout (#1050).
3. Read each PR. When you are happy with one, **assign yourself**: that is the approval, because
   GitHub does not let you approve your own PR (ADR-0060).
4. When the batch is read, run **`/merge-train`**. `/backlog` with no arguments reads the run's
   table back from the saved console.

The session's task is `.claude/commands/work-ticket.md`; an interactive run of one ticket is
`/ticket`, which uses the same worktree folder, so the loop skips a ticket an interactive run holds.

## This repository's settings

They live in [`scripts/claude-loop.conf`](../scripts/claude-loop.conf), and CI checks that they fit
the engine version of the copy. A one-run environment variable can override some of them
(`LOOP.md`, "Knobs").

| Setting | Value here | Why |
|---|---|---|
| `provenance_gate` | `on` | The repository is public, so issue text from anyone outside the writers never becomes a session's task (ADR-0026). |
| `trusted_associations` | `OWNER,MEMBER,COLLABORATOR` | The associations that carry write access (ADR-0026 §1). Widen it only with an ADR. |
| `trusted_logins` | empty | No second maintainer account or bot yet. |
| `require_private` | `off` | The repository is public; the gate above protects it instead. |
| `red_main_workflow` | empty | The worker's own gates stop on a red build; `ci.yml` going red on `main` does not stop a run. |
| `code_scanning` | `on` | CodeQL runs on every PR, and `/merge-train` refuses a PR with an open alert, so the table shows the alerts. |
| `e2e_image_label` | `lotrokoniecdev.e2e` | The E2E suites tag their images per worktree (`tests/Shared/E2EWorktree.cs`), so the worker removes them with the worktree. |
| `skip_labels` | `loop-blocked,epic,question,wontfix,invalid,duplicate,audit,post-mvp,collective` | Not decided work, a tracking parent, an audit finding a human triages first (ADR-0026 §4; name the ticket to work it), work cut from the MVP, and a collective ticket, which only collects cases until the owner names it. |
| `skip_titles` | `^M4-` | The desktop app milestone (ADR-0033) targets the Windows patcher runtime, and its E2E criterion cannot run off Windows. |
| `skip_issues` | `85` | The forum watcher, cut to post-MVP (ADR-0030); work it only by naming it. |
| `gh_user` | `koniecdev` | The machine's active `gh` account may be one that cannot write here. |
| `claude_config_dir` | `.claude-account1` | The Claude account the sessions run on. |

## No invented limits (#1503, #1507, #1556)

The loop adds no limit the maintainer did not ask for (owner decisions 2026-11-22 and 2026-11-24).
A review finding or a plan that adds one is already decided. When a limit of our own causes trouble,
it goes; nobody works around it with a budget.

- **No ticket clock.** No time limit, no ceiling and no stuck-session watchdog on a ticket's run.
- **No cut on the BLOCKED comment.** The worker's whole final message goes on the issue: the old
  4,000-character cut ended #1377's questions mid-sentence, and it made #1507 choose between asking
  every question and fitting the cut. If GitHub refuses the comment, the issue gets a short note
  instead, and the questions stay in the run's `ticket-<n>.json` (`scripts/claude/LOOP.md`). If
  GitHub refuses the note too, nothing is posted, and the worker's line says so.
- **No review round limit.** The review runs until it ends as `/ticket` step 7 says: no round count,
  and no round that ends it whatever it finds (#1556). The Fable round after an Opus APPROVE (#1786)
  is no limit, because its findings send the review back to the rounds. #1493 ended without a PR
  after three review rounds, with the build, the whole suite and every guard green on its last
  commit, and the gate audit (#1501)
  found that every review round still finds a real Critical or Major in about half its runs. A run
  that stops on a finding only the maintainer can settle (`design-choice` or `business-questions`)
  first fixes the round's other findings and leaves its branch pushed; the next run goes on from
  that branch. A run that stops because Fable is not available (`fable-unavailable`, owner decision
  of 2026-12-26, #1899) leaves its branch pushed too, and the next run that names the ticket goes
  on at the review. After such a stop in `/ticket`, that run is `/ticket <n>`: its worktree stays,
  and the loop skips a ticket that has one.

Why there is no clock: a clock measures how long a ticket takes, not whether it is stuck. Every
ticket the old clock stopped (240 minutes, then 360 for one day) was still working. #1494 and
#1376 ended before their PR, with the work unpushed on a local branch, no PR, no note on the
ticket, and a session that cannot be resumed. #687 and #905 already had PRs open and were waiting
for CodeQL. #1488 and #695 stopped themselves early, at 208 and 191 minutes, to beat the clock. A
stuck session was never seen.

If a worker does get stuck, the other tickets keep running, but the nap after a usage limit, a stop
request, the table and the end of the run all wait for it. End it as `scripts/claude/LOOP.md` →
"Troubleshooting" says (`kill` the worker, not its watchdog): the worker saves its work on a
branch, and the conductor counts the ticket as failed. `/ticket` treats an unfinished worker's
`.meta` as the loop's only for 24 hours after the file last changed, which is the worker's start or
its last resume (#1309). So stop a worker that is still running 24 hours after that before you run
`/ticket` on its ticket. A `LOOP_TICKET_TIMEOUT_MIN` left in a shell or an old launcher line
changes nothing.

## A new engine version

A change to the loop is made in the engine, never in `scripts/claude/`. It reaches this repository
in a pull request of its own, worked by hand with `/ticket`, never by the loop (the loop must not
rebuild itself):

1. In a fresh worktree of this repository, the engine's sync tool replaces `scripts/claude/` with
   one engine commit whose CI run ended green, and writes the stamp `scripts/claude-loop.engine`
   (that commit and the git tree id of the copy).
2. When the engine's contract version changed, the same PR updates `contract=` in the settings and
   the prompts that `CONTRACT.md` names (`work-ticket.md`, `ticket.md`, `backlog.md`).
3. The PR runs this repository's gates like any other.

Nothing here brings a new engine version by itself: the maintainer runs the sync.
`scripts/claude/verify-copy.sh --engine <engine checkout>` prints how many engine commits the copy
is behind. `pr-verify` runs `scripts/claude/verify-copy.sh` on every PR: it fails when the copy is not
exactly the tree its stamp names, or when the settings do not fit that engine version. It stops a
hand edit of the copy. It cannot stop an edit of the copy made together with the stamp's `tree=`
line, because it trusts the stamp: the PR's review does, as for any other change, and no session
ever edits the stamp by hand.
