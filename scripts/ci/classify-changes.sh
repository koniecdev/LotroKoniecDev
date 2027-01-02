#!/usr/bin/env bash
#
# Decide WHICH gates a change must face. One classifier, three independent verdicts:
#
#   code=…    the .NET gate — restore + Release build (the repo-wide zero-warning gate)
#             + unit tests + integration tests (every *.Tests.Integration project). Minutes.
#   guards=…  the cheap bash gates CI EXECUTES — SSR purity, client hypermedia, Dockerfile restore
#             graph, the compose files and both Caddyfiles (each with its self-test) and the box
#             scripts' self-tests. Seconds.
#   images=…  the four shipped OCI images — build + Trivy scan.
#
# The backlog-loop copy check (scripts/claude/verify-copy.sh) needs no verdict: it takes a second
# and runs on every change, so the copy of the loop engine, its stamp and the loop settings are
# inert here.
#
# Why three and not one: a change to a script that CI executes (say scripts/check-ssr-purity.sh)
# must re-run the guard that executes it — but it cannot break `dotnet build`, the test suites or
# the SSR guard. Collapsing the two into a single "run everything" verdict is what made a PR that
# only touched .claude/ + docs + two scripts pay for a full .NET build + both test suites.
#
# Verdict rules:
#   * A file is INERT unless it can affect one of the three gates. Everything under docs/, .claude/,
#     .github/, .idea/, .run/, .vscode/, .docker/; Markdown at the root and in scripts/; every
#     README.md and CLAUDE.md; *.sh / *.ps1 under scripts/; the prompt of the release
#     notes, scripts/release-notes-prompt.txt; the loop engine copy scripts/claude/
#     (every file in it) with scripts/claude-loop.conf and .engine beside it; the rules of the daily
#     report (scripts/watch/daily-report.conf); the root LICENSE, .gitignore, compose files,
#     .dockerignore and env examples; the Dockerfiles where they sit today. Each rule names the
#     places, so the same kind of file somewhere else (a fixture in tests/, a template in src/) counts
#     as code.
#   * code    = any NON-inert file (fail-safe default: an unrecognized path IS a build input).
#               CODE_INPUTS adds files that match INERT but still feed the .NET gate: pr-verify.yml,
#               ci.yml, and the files it lists that a unit or integration test reads.
#   * guards  = anything the guard steps execute or read, plus everything `code` implies (a .NET PR
#               faces the guards too).
#   * images  = any Dockerfile flavor, .dockerignore, and pr-verify.yml (it defines the image job).
#
# NEVER add a build input (.editorconfig, Directory.*.props/.targets, global.json, nuget.config,
# a test fixture) to the inert list — that is a false green, the one failure mode that matters here.
# A file a unit or integration test reads is a build input too, wherever it lives. When an INERT
# rule also catches one (a script under scripts/, say), that file goes into CODE_INPUTS (#1163).
# The reverse mistake (a redundant build) only costs minutes. `scripts/tests/classify-changes.tests.sh`
# pins both directions and runs UNCONDITIONALLY in the required pr-verify job, so a classifier that
# starts skipping real builds goes red before it is ever trusted.
#
# Every changed path must reach the rules above, both ends of a move included (#1041). With rename
# detection on (git's default, or `diff.renames` in a config), `--name-only` prints only where a
# moved file went. A test fixture moved into docs/ then looked inert, and the PR skipped the build.
# `--no-renames` lists a move as a delete of the old path plus an add of the new one, whatever the
# config says. Copy detection hides nothing: the source of a copy is listed whenever it changed.
# `--no-relative` stops `diff.relative` from dropping every path outside the current folder, and
# `--ignore-submodules=none` stops an `ignore = all` from dropping a submodule's new commit.
# `core.quotePath=true` makes git print a name that holds a non-ASCII byte (a Polish letter, say), a
# `"`, a `\` or a control character in quotes, whatever the config says, and the quotes make the
# rules fail safe (see IMAGE_INPUTS). Never turn it off to save that extra build: GNU grep in a UTF-8
# locale drops a line that is not valid UTF-8, so a raw Latin-1 name would reach no rule at all.
# The `--` keeps a file named HEAD from making the call ambiguous.
#
# Usage:
#   classify-changes.sh <base-ref>   # classify `git diff --name-only <base-ref> HEAD`, with the flags above
#   classify-changes.sh --files      # classify the newline-separated paths on stdin (test seam)
#
# Prints `key=value` lines to stdout (and appends them to $GITHUB_OUTPUT when set); the human
# breakdown goes to stderr. Fails OPEN — every verdict true — when the diff cannot be computed.
#
# CI-only (Linux runners), so unlike the check-*.sh guards this one has no .ps1 twin.
set -euo pipefail

# Each rule names the places where such files sit today, never a file kind in every folder. The one
# rule for every folder is a name rule: README.md and CLAUDE.md are docs wherever they sit. A rule
# that matches anywhere can hide a file the build or a test reads (#1163). `(^|/)Dockerfile[^/]*$`
# would catch a DockerfileParser.cs, a test fixture named Dockerfile-sample.txt, and a root
# Dockerfile.Tools.csproj that breaks the bare `dotnet restore`. `\.md$` would catch a Markdown
# template that a project embeds. A new file in a place no rule names only costs a redundant build.
# GUARD_INPUTS and IMAGE_INPUTS keep their broad rules, because broad is the safe side there.
# .gitattributes is not here: it decides the bytes of every fixture at checkout (eol, binary). The
# one in scripts/claude/ is: it covers only that folder, which no build or test reads.
INERT='^[^/]*\.md$|(^|/)(README|CLAUDE)\.md$|^scripts/.*\.(md|sh|ps1)$|^scripts/release-notes-prompt\.txt$|^scripts/claude/|^scripts/claude-loop\.(conf|engine)$|^scripts/watch/daily-report\.conf$|^docs/|^LICENSE$|^\.gitignore$|^Dockerfile(\.migrator|\.migrator\.prod|\.tests)?$|^src/[^/]+/[^/]+/Dockerfile$|^\.dockerignore$|^compose[^/]*\.ya?ml$|^\.docker/|^\.github/|^\.claude/|^\.run/|^\.vscode/|^\.idea/|^\.env[^/]*\.example$'

# Executed or read by the guard steps of pr-verify/ci. The .ps1 twins are here because the
# self-tests of the guards and of the smoke test run a pwsh leg; the Dockerfiles because the
# restore-graph guard parses their COPY lists — a Dockerfile-only PR that drops a COPY ["…csproj"]
# line must still face the guard that catches it (and the image job, which actually builds it).
# scripts/hetzner/deploy.sh is here because it is the script CD runs on a PROD box and its self-test is the only
# check of the rollout before it gets there (HETZ-04; CODE_INPUTS has a test that reads one of its
# policies); bootstrap.sh because its swap leg edits state that can stop a box from booting
# (/etc/fstab) and its DOCKER-USER leg is the firewall in front of every published container port,
# and their self-tests are the only things that see those edits before a box does (OBS-01, #808);
# backup.sh because the prod box runs it every night, and its self-test is the only check that a
# failed or half-uploaded dump never passes as a good one (#688); deploy-observability.sh because CD
# runs it on both boxes, and its self-test is the only check of its way back to the old monitoring;
# the files in .docker/observability/ because that self-test reads them, and CD puts them on staging
# right after the merge (#1910); list-third-party-images.sh
# because that self-test also runs it, to check that every container backup.sh starts is on the
# daily scan's list (#1595); every root compose file, the Caddyfiles and the root env templates because
# check-stack-files.sh reads them, and nothing else checks them all before the merge (#1005).
# compose.backup.yaml has a second reason: backup.sh reads its image pins from it, and the backup's
# self-test runs the real file (#1739);
# the two scripts/ci/ halves of the N-1 promotion gate because CD's prod leg runs them (#534) and
# their self-tests are the only pre-deploy check they face; resolve-verified-digests.sh,
# rollback-to-previous-tag.sh and cd-gate.sh because CD runs them as its provenance gate, its
# automatic rollback and its CI-success gate (#1336); desktop-release-check.sh because a desktop
# release runs it before it builds and tags, and desktop-release-cleanup.sh because a failed one runs
# it to delete its tag (#45); delete-merged-dependabot-branches.sh because a workflow runs it every
# day to delete branches on GitHub, and its self-test is the only check of its keep and fail paths
# (#1763); scripts/sign-desktop-release.sh because it is the last check before the
# maintainer's key signs a release that every installed app then installs with no question, and its self-test is
# the only check of it before a real signing (ADR-0080); and scripts/n1-compat.sh, the proof
# those halves call, whose verdict classification decides whether a blocked promotion reads as
# "your migrations break prod" or as "the proof never ran" (#679). scripts/run-script-checks.sh is
# here because pr-verify and CI run every self-test through it, and sessions run every check above
# through it on their PCs; its self-test is the only check of its Windows leg (#1473). The whole of
# scripts/tests/ is here by one rule: the self-test step runs every scripts/tests/*.tests.sh, so a new
# self-test runs on its own PR without an entry of its own, and so does anything a self-test reads
# from that folder (#1622). The script a self-test checks still needs an entry of its own.
# .github/workflows/desktop-release.yml is here because desktop-release-check.tests.sh reads its re-run
# rules and where its write token goes, and the release job that uses them runs only on release day (#1709).
# .github/workflows/deploy.yml is here because hetzner-bootstrap-log-retention.tests.sh runs its step
# that copies the stack files (#1072), deploy-config-swap.tests.sh that step, the tag check and the
# rollout (#1205), hetzner-deploy-observability.tests.sh its step for the monitoring and
# deploy-neon-snapshot.tests.sh its step for the database snapshot (#1910), and only a real deploy runs
# those steps otherwise.
# scripts/release.sh, scripts/release-changes.sh and the prompt of the release notes are here because the
# owner runs them on his PC, and their self-tests are the only check before a real release (#1440).
# .github/workflows/cd.yml is here because cd-gate.tests.sh checks that only a request reaches production,
# commit-image.tests.sh reads its build job, and release.tests.sh reads the names of its runs and jobs;
# gitleaks.yml because release.sh takes its run as the sign that GitHub has seen a commit (ADR-0091).
# scripts/watch/ and .docker/observability/report/ are here because the daily report runs them on the
# maintainer's computer and on the monitoring server, and their self-tests are the only check before
# that. One of them reads the shipped rules, daily-report.conf (ADR-0088).
# scripts/load-test/ is here because a run takes an hour and a real Docker, so its two self-tests are the
# only check that its numbers are right (#716).
GUARD_INPUTS='^scripts/tests/|^scripts/run-script-checks\.sh$|^scripts/check-ssr-purity\.(sh|ps1)$|^scripts/smoke\.(sh|ps1)$|^scripts/check-client-hypermedia\.(sh|ps1)$|^scripts/check-dockerfile-restore-graph\.(sh|ps1)$|^scripts/hetzner/(deploy|deploy-observability|bootstrap|backup)\.sh$|^\.docker/observability/|^compose[^/]*\.ya?ml$|^\.docker/[^/]+/Caddyfile$|^\.env[^/]*\.example$|^scripts/ci/(check-stack-files|resolve-prod-baseline|n1-promotion-gate|resolve-verified-digests|rollback-to-previous-tag|cd-gate|desktop-release-check|desktop-release-cleanup|delete-merged-dependabot-branches|list-third-party-images)\.sh$|^scripts/sign-desktop-release\.sh$|^scripts/release(-changes)?\.sh$|^scripts/release-notes-prompt\.txt$|^scripts/n1-compat\.sh$|^scripts/watch/|^scripts/load-test/|(^|/)Dockerfile[^/]*$|^\.github/workflows/(pr-verify|ci|desktop-release|deploy|cd|gitleaks)\.yml$'

# Build-relevant despite matching INERT:
#   * the two workflows that DEFINE the .NET gate;
#   * scripts/hetzner/deploy.sh, because DeadLetterExpiryTests (AuthSystem.API.Tests.Integration)
#     reads its dead-letter expiry policy and sets it on a real RabbitMQ broker (#1163), and
#     StableFeatureFlagsTests there runs its feature flag command (#1742). Its bash self-test pins
#     both calls only as text, so it cannot tell whether a broker accepts them;
#   * compose.hetzner.yaml, because every test broker runs the RabbitMQ image it pins
#     (tests/Shared/RabbitMqImage.cs, #1739). A Dependabot pull request that moves only that pin
#     must run the integration suites on the new broker before the merge. UnavailablePageTests
#     (AuthSystem.API.Tests.Integration) runs the Caddy image it pins (#1349);
#   * the two Caddyfiles, because UnavailablePageTests starts Caddy with the servers' file, checks the
#     page a browser gets while an app is away, and compares that page with the parity stack's copy
#     (#1349). The deploy's own check reads only the syntax;
#   * the LotroKoniecDev Grafana alert rules, because TranslationSystem.API.Tests.Unit and
#     AuthSystem.API.Tests.Unit copy them into their output, and the *RuleTests classes there check
#     that they still match the log text and the metric names of tms-api and auth-api (#687, #1510,
#     #1087). A rule edit that broke that tie would otherwise skip the test;
#   * the fleet alert rules and the notification policies, because TranslationSystem.API.Tests.Unit
#     checks which alerts mail and which show only in the daily report (#1693).
# When a unit or integration test reads a file that an INERT rule matches (a script under scripts/,
# say), that file goes here. The E2E suites read Dockerfiles and scripts too, but they are not on
# the PR gate, so their reads need no entry. windows-tests.yml reads the code verdict too, so a file
# a Tests.Infrastructure test reads goes here as well.
CODE_INPUTS='^\.github/workflows/(pr-verify|ci)\.yml$|^scripts/hetzner/deploy\.sh$|^compose\.hetzner\.yaml$|^\.docker/(caddy|hetzner)/Caddyfile$|^\.docker/observability/grafana/provisioning/alerting/(lotrokoniecdev-alerts|fleet-alerts|notification-policies)\.yaml$'

# Image-build inputs: ANY Dockerfile flavor (a dev-only flavor costs a redundant image build, never
# a false skip), the build-context filter, and pr-verify.yml — the image job must validate its own
# new definition. A path git printed in quotes (`^"`) is here too, because the closing quote hides a
# `.dockerignore` from the rule before it. The other verdicts need no such rule: INERT matches no
# quoted path, so every quoted path counts as code.
IMAGE_INPUTS='(^|/)Dockerfile[^/]*$|(^|/)\.dockerignore$|^\.github/workflows/pr-verify\.yml$|^"'

files=''
diffable=1

case "${1-}" in
    --files)
        files="$(cat)"
        ;;
    '' | -*)
        echo "usage: $(basename "$0") <base-ref> | --files < paths" >&2
        exit 2
        ;;
    *)
        if ! files="$(git -c core.quotePath=true diff --name-only --no-renames --no-relative \
            --ignore-submodules=none "$1" HEAD --)"; then
            diffable=0
        fi
        ;;
esac

code=true
guards=true
images=true

if [ "$diffable" -eq 1 ] && [ -n "$files" ]; then
    build_relevant="$(printf '%s\n' "$files" | grep -vE "$INERT" || true)"
    forced_code="$(printf '%s\n' "$files" | grep -E "$CODE_INPUTS" || true)"
    guard_relevant="$(printf '%s\n' "$files" | grep -E "$GUARD_INPUTS" || true)"
    image_relevant="$(printf '%s\n' "$files" | grep -E "$IMAGE_INPUTS" || true)"

    if [ -z "$build_relevant" ] && [ -z "$forced_code" ]; then
        code=false
    fi
    if [ "$code" = false ] && [ -z "$guard_relevant" ]; then
        guards=false
    fi
    if [ -z "$image_relevant" ]; then
        images=false
    fi

    {
        echo 'Changed files:'
        printf '%s\n' "$files" | sed 's/^/  /'
        echo "Build-relevant files: ${build_relevant:-<none>}"
        echo "Forced-code files:    ${forced_code:-<none>}"
        echo "Guard-relevant files: ${guard_relevant:-<none>}"
        echo "Image-relevant files: ${image_relevant:-<none>}"
    } >&2
elif [ "$diffable" -eq 0 ]; then
    echo '::warning::Could not compute the diff — running every gate.' >&2
else
    echo '::warning::Empty diff — running every gate.' >&2
fi

verdicts="$(printf 'code=%s\nguards=%s\nimages=%s\n' "$code" "$guards" "$images")"
printf '%s\n' "$verdicts"
if [ -n "${GITHUB_OUTPUT-}" ]; then
    printf '%s\n' "$verdicts" >> "$GITHUB_OUTPUT"
fi
