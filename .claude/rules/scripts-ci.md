---
paths:
  - "scripts/**"
  - ".github/**"
  - ".docker/observability/report/**"
---

# Scripts, guards and CI — detail

The rules are in the root `CLAUDE.md` → "Guard scripts and self-tests", "Required PR checks always
report" and "CI runs what the diff can break". This file holds the reasons and the detail.

## Guard scripts and self-tests

- A guard that passed on a missing folder, a folder with nothing to scan, or a file it cannot read
  would pass by accident (#1079).
- `export LC_ALL=C` (#1162): on the Linux runner GNU grep hides a matching line that is not valid
  UTF-8. That makes `[[:space:]]` ASCII only, so a pattern for a space that C#, Razor or Docker
  reads uses `[^!-~]` (any byte that is not visible ASCII). In a pattern that flags something, its
  extra matches cost only a false alarm; in one that allows a line or ends a scan, they can hide
  one, so keep `[[:space:]]` there unless nothing valid can stand in that place. macOS grep and sed
  act differently, so prove a guard change on Linux with `LANG=C.UTF-8`.
- `scripts/run-script-checks.sh <paths>` (#1473) runs the scripts directly on Linux and macOS, and
  in a Linux container on Windows: Git Bash is many times slower there, and it fails self-tests that
  pass in CI (it cannot make a symbolic link). It starts them all at the same time and prints each
  one's output as one block (#1622). `pr-verify` and `ci` run every `scripts/tests/*.tests.sh`
  through it in one step, so a new self-test needs no step of its own, unless it must run on every
  PR whatever the verdict. That is why a self-test never shares a fixed path, port or container
  name with another one.
- `scripts/ci/check-stack-files.sh` (#1005) renders every root compose file with its env template,
  with no profile on and with all of them on, and validates both Caddyfiles with the Caddy image
  each stack pins. It needs a real Docker, and the container the runner uses on Windows has none, so
  it never goes through the runner. A Windows gate writes "not run" for it and stays green, because
  `pr-verify` runs it on every PR that changes a file it reads. It exits 1 when a file does not pass
  and 2 when it cannot check (no Docker, a missing file, an image it cannot pull), and the highest
  code wins. It fills a required variable (`:?`) whose line in the env template is exactly `NAME=`,
  so a new required variable needs its line there. A plain `${NAME}` needs one too: compose only
  warns when nothing sets it, and a misspelt name looks the same.
- `GIT_CONFIG_GLOBAL` with `maintenance.auto = false` (#1631): since git 2.55, the maintenance that
  a writing git command (`commit`, `merge`, `rebase`, `am`, `fetch`) starts in the background holds
  a lock file in `.git` for a moment, and a copy of the repo, or a walk over its folder, fails when
  the lock file goes away.
- Here-strings, not `| grep -q` (#1365): write `grep -qF -- "$1" <<< "$LAST_OUTPUT"`, not
  `printf '%s' "$LAST_OUTPUT" | grep -qF -- "$1"`. `grep -q` stops reading at the first match. Under
  `pipefail`, the `printf` that still has lines to write then dies of SIGPIPE (exit 141), and the
  whole pipe fails although the text matched: a check that must find the text fails, and one that
  must not find it passes. A short text of a few lines can hit this too. Any reader that stops
  early (`head`, `grep -m`, `awk '… exit'`) does the same to a writer that is still writing: one
  that writes line by line (`printf`, `ip`), or one whose output is bigger than its buffer. When a
  command's output can be that big, capture it first and check the variable.
- **A self-test signals only a process that it knows is its own and alive** (#716): `$!` of its own
  shell, or a file where that process wrote its own `$$`. A stub may signal its `$PPID` only when the
  script under test waits for that stub. Never `kill` a `$PPID` that a background process wrote down:
  when its parent is already gone, `$PPID` is the session manager of the user (`systemd --user`), and
  the `kill` closes the whole desktop. That happened on the maintainer's PC on 2027-01-01. To see
  whether a process was left behind, look at what it writes, not at its number.
- `scripts/claude/verify-copy.sh` (+ `.ps1` twin), the backlog-loop copy check, is not one of these
  guards: it is part of the copy of the loop engine, whose own CI runs its tests and both twins.
  `pr-verify` runs it on every PR, with no verdict, and `ci` runs it too; there is no self-test of
  it here.

## Required PR checks (#791)

The `main` ruleset requires "Pull Request Verification", and GitHub counts a **skipped** job as
passed. A path-filtered required check never reports, and the PR deadlocks (#285). A required job
behind a helper job is skipped when a job in its `needs:` fails or never starts, and the PR merges
with no build and no tests. So the required job classifies the diff in its own first steps, and
every later step has no `if:` or exactly `steps.diff.outputs.<verdict> != 'false'`, so a missing or
garbled verdict runs the gate. A non-required job may take its verdict from a small classify job of
its own. A second job with the required name, skipped, would report the check as passed.
`scripts/tests/pr-verify-required-check.tests.sh` pins all of this (and the `gitleaks` job's start
checks), and runs in pr-verify, `actionlint.yml` and `ci.yml`.

## A workflow that reacts to a PR runs on `pull_request` (#1678)

GitHub blocks `pull_request_target` in public repositories by default. The refused run shows only
in the Actions tab, not on the PR, so nobody notices it. Under `pull_request`, a PR from a fork gets
a read-only token.

## Change classification (`scripts/ci/classify-changes.sh`)

Every PR gets three **independent** verdicts: `code` (restore + Release build + unit + integration
tests), `guards` (the cheap bash gates CI executes: SSR purity, client hypermedia, Dockerfile
restore graph, the compose files and both Caddyfiles, the box scripts' self-tests) and `images`. A
change to a script CI merely runs must not pay for the .NET gate. The failure that matters is the
other direction: a **build input** (`.editorconfig`, `Directory.*.props`, `global.json`, a fixture,
a script a test reads: #1163) in the inert list buys a silent false green, so
`scripts/tests/classify-changes.tests.sh` pins both directions and runs **unconditionally** in the
required job before any verdict is trusted. `ci.yml` (main) does **not** self-skip its .NET steps,
because CD triggers on CI success and "CI was green" must mean the build and both suites ran; it
filters cheap content with `paths-ignore` instead (no CI ⇒ no CD).
