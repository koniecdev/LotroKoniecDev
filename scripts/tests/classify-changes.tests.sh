#!/usr/bin/env bash
#
# Offline self-test for scripts/ci/classify-changes.sh — the classifier that decides whether a PR
# runs the .NET gate, the bash guards, the image build, or nothing at all.
#
# It runs UNCONDITIONALLY in the required "Pull Request Verification" job, before the classifier is
# trusted to classify anything: a classifier that mis-classifies real source as inert would silently
# skip the build and the tests, and no other check would notice. The false-green half of the table
# below is therefore the point of this file — the "skips the right things" half only guards the CI
# bill.
#
# Most cases feed a path list on stdin through the --files seam. The last group builds a scratch git
# repo instead and runs the classifier the way pr-verify does, because the seam never runs git, and
# git can hide a changed path (#1041).
set -uo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
CLASSIFY="$SCRIPTS_DIR/ci/classify-changes.sh"

# Two steps on purpose: `cd ""` succeeds, so a failed mktemp inside one $(cd …) would point the
# cleanup below at the current directory.
TMP_ROOT="$(mktemp -d)" || exit 1
TMP_ROOT="$(cd -- "$TMP_ROOT" && pwd -P)" || exit 1
[ -d "$TMP_ROOT" ] || exit 1
trap 'rm -rf "$TMP_ROOT"' EXIT

# Git exports GIT_DIR, GIT_INDEX_FILE and the like to a hook or a `git rebase -x` command. Left in
# place, they would point every scratch repo below at the real one, and its commits would land on
# your branch.
for var in $(git rev-parse --local-env-vars); do
    unset "$var"
done

# Isolate from the developer's git config (gpg signing, hooks, defaults).
# No git maintenance in the background after a commit: its lock file can vanish under a copy (#1631).
printf '[maintenance]\n\tauto = false\n' > "$TMP_ROOT/gitconfig" || exit 1
export GIT_CONFIG_GLOBAL="$TMP_ROOT/gitconfig" GIT_CONFIG_SYSTEM=/dev/null
export GIT_AUTHOR_NAME=classify-changes-tests GIT_AUTHOR_EMAIL=tests@localhost
export GIT_COMMITTER_NAME=classify-changes-tests GIT_COMMITTER_EMAIL=tests@localhost

FIXTURE='tests/LotroKoniecDev.Tests.Unit/Fixtures/exported.txt'
SOURCE='src/Patcher/LotroKoniecDev.Domain/Result.cs'
GUARD='scripts/check-ssr-purity.sh'
DOCKERFILE='src/Frontend/LotroKoniecDev.Frontend/Dockerfile'
DOC='docs/adr/0035.md'

# In CI the classifier would append each case's verdicts to this step's real outputs.
unset GITHUB_OUTPUT

failures=0
cases=0

# expect <expected-verdicts> <description> <path>...
expect() {
    local expected="$1" description="$2"
    shift 2
    local actual
    actual="$(printf '%s\n' "$@" | "$CLASSIFY" --files 2>/dev/null | tr '\n' ' ')"
    actual="${actual% }"
    cases=$((cases + 1))
    if [ "$actual" = "$expected" ]; then
        printf 'PASS  %s\n' "$description"
    else
        printf 'FAIL  %s\n        expected: %s\n        actual:   %s\n' "$description" "$expected" "$actual"
        failures=$((failures + 1))
    fi
}

# expect_code <description> <path>  — the false-green half: this file MUST face the .NET gate.
expect_code() {
    local description="$1" path="$2"
    local actual
    actual="$(printf '%s\n' "$path" | "$CLASSIFY" --files 2>/dev/null | grep '^code=')"
    cases=$((cases + 1))
    if [ "$actual" = 'code=true' ]; then
        printf 'PASS  %s\n' "$description"
    else
        printf 'FAIL  %s\n        expected: code=true\n        actual:   %s\n' "$description" "$actual"
        failures=$((failures + 1))
    fi
}

# expect_guards <description> <path>  — this file MUST face the bash guards, whatever its other verdicts.
expect_guards() {
    local description="$1" path="$2"
    local actual
    actual="$(printf '%s\n' "$path" | "$CLASSIFY" --files 2>/dev/null | grep '^guards=')"
    cases=$((cases + 1))
    if [ "$actual" = 'guards=true' ]; then
        printf 'PASS  %s\n' "$description"
    else
        printf 'FAIL  %s\n        expected: guards=true\n        actual:   %s\n' "$description" "$actual"
        failures=$((failures + 1))
    fi
}

# The base commit every git case starts from, built once and copied per case. It holds the files
# named at the top of this script.
BASE_REPO="$TMP_ROOT/base"
build_base_repo() (
    mkdir -p "$BASE_REPO" || exit 1
    cd -- "$BASE_REPO" || exit 1
    git init -q -b main || exit 1
    mkdir -p "$(dirname "$FIXTURE")" "$(dirname "$SOURCE")" "$(dirname "$GUARD")" \
        "$(dirname "$DOCKERFILE")" "$(dirname "$DOC")" || exit 1
    printf '1||2||Hello||NULL||1||NULL||0123456789abcdef\n' > "$FIXTURE"
    printf 'namespace LotroKoniecDev.Domain;\n\npublic sealed class Result\n{\n}\n' > "$SOURCE"
    printf '#!/usr/bin/env bash\necho "SSR purity"\n' > "$GUARD"
    printf 'FROM mcr.microsoft.com/dotnet/aspnet:10.0\n' > "$DOCKERFILE"
    printf '# ADR-0035\n\nThe decision.\n' > "$DOC"
    git add -A && git commit -qm 'base'
)

# expect_git <expected-verdicts> <description> <change> [<folder>] [<base-ref>]
# Copies the base repo, makes the PR commit by running the shell snippet <change> in it, and runs
# the classifier from <folder> (the repo root by default) as pr-verify does:
# `classify-changes.sh HEAD^1`, or <base-ref> in place of HEAD^1.
expect_git() {
    local expected="$1" description="$2" change="$3" folder="${4-.}" base="${5-HEAD^1}"
    local repo log actual
    cases=$((cases + 1))
    if ! repo="$(mktemp -d "$TMP_ROOT/repo.XXXXXX")"; then
        printf 'FAIL  %s\n        mktemp failed\n' "$description"
        failures=$((failures + 1))
        return
    fi
    log="$repo.log"
    if ! (
        cp -R "$BASE_REPO/." "$repo" && cd -- "$repo" && eval "$change" \
            && git add -A && git commit -qm 'the PR'
    ) > "$log" 2>&1; then
        printf 'FAIL  %s\n        could not make the PR commit:\n' "$description"
        sed 's/^/          /' "$log"
        failures=$((failures + 1))
        return
    fi
    actual="$(cd -- "$repo/$folder" && "$CLASSIFY" "$base" 2>> "$log" | tr '\n' ' ')"
    actual="${actual% }"
    if [ "$actual" = "$expected" ]; then
        printf 'PASS  %s\n' "$description"
    else
        printf 'FAIL  %s\n        expected: %s\n        actual:   %s\n' "$description" "$expected" "$actual"
        sed 's/^/          /' "$log"
        failures=$((failures + 1))
    fi
}

echo '── the .NET gate is never skipped for a real build input ─────────────────────────────────────'
expect_code 'a C# source file'          'src/TranslationSystem/LotroKoniecDev.TranslationSystem.API/Features/Translations/Approve.cs'
expect_code 'a Razor component'         'src/Frontend/LotroKoniecDev.Frontend/Components/Pages/Editor.razor'
expect_code 'a project file'            'src/Patcher/LotroKoniecDev.Cli/LotroKoniecDev.Cli.csproj'
expect_code 'the solution file'         'LotroKoniecDev.slnx'
expect_code 'central package versions'  'Directory.Packages.props'
expect_code 'repo-wide build props'     'Directory.Build.props'
expect_code 'the SDK pin'               'global.json'
expect_code 'the NuGet config'          'nuget.config'
expect_code 'the analyzer config'       '.editorconfig'
expect_code 'a test source file'        'tests/LotroKoniecDev.Tests.Unit/FragmentTests.cs'
expect_code 'a golden test fixture'     'tests/LotroKoniecDev.Tests.Unit/Fixtures/exported.txt'
expect_code 'an EF migration'           'src/TranslationSystem/LotroKoniecDev.TranslationSystem.Persistence/Migrations/20260713_Add.cs'
expect_code 'appsettings'               'src/TranslationSystem/LotroKoniecDev.TranslationSystem.API/appsettings.json'
expect_code 'an unrecognized new path'  'tools/whatever/Program.cs'
# The INERT Dockerfile rule used to match any name that starts with "Dockerfile" (#1163).
expect_code 'a C# file whose name starts with Dockerfile'       'src/App/DockerfileParser.cs'
expect_code 'a C# file named Dockerfile.cs'                     'src/App/Dockerfile.cs'
expect_code 'a project file whose name starts with Dockerfile'  'tools/Dockerfile.Tools/Dockerfile.Tools.csproj'
expect_code 'a Razor component whose name starts with Dockerfile' 'src/Frontend/LotroKoniecDev.Frontend/Components/DockerfileView.razor'
expect_code 'a Razor page whose name starts with Dockerfile'    'src/AuthSystem/LotroKoniecDev.AuthSystem.API/Pages/DockerfileView.cshtml'
expect_code 'scoped CSS whose name starts with Dockerfile'      'src/Frontend/LotroKoniecDev.Frontend/Components/DockerfileView.razor.css'
expect_code 'an MSBuild file whose name starts with Dockerfile' 'src/App/Dockerfile.targets'
expect_code 'MSBuild props whose name starts with Dockerfile'   'src/App/Dockerfile.props'
expect_code 'a test fixture whose name starts with Dockerfile'  'tests/LotroKoniecDev.TranslationSystem.API.Tests.Unit/TestData/Dockerfile-sample.txt'
# The bare `dotnet restore` and `dotnet build` in pr-verify and ci fail with two project files at the root.
expect_code 'a root project file whose name starts with Dockerfile' 'Dockerfile.Tools.csproj'
expect_code 'a root solution file whose name starts with Dockerfile' 'Dockerfile.slnx'
# Every other INERT rule names its places too, so the same kind of file in src/ or tests/ is code.
expect_code 'a Markdown template in a project folder'           'src/AuthSystem/LotroKoniecDev.AuthSystem.API/Templates/welcome.md'
expect_code 'a Markdown test fixture'                           'tests/LotroKoniecDev.Tests.Unit/TestData/notes.md'
expect_code 'a shell script test fixture'                       'tests/LotroKoniecDev.Tests.Unit/TestData/sample.sh'
expect_code 'a PowerShell file in a project folder'             'src/Patcher/LotroKoniecDev.Cli/tools/install.ps1'
expect_code 'an env example in a test folder'                   'tests/LotroKoniecDev.Tests.Unit/TestData/.env.sample.example'
# git applies it to the bytes of every fixture at checkout: line endings, binary files.
expect_code 'the git attributes'                                '.gitattributes'
# The loop rules name one folder and two files, never a prefix of a name.
expect_code 'a folder next to the loop copy, not in it'         'scripts/claude-tools/settings.json'
expect_code 'a file named like the loop settings'               'scripts/claude-loop.conf.bak'
expect_code 'a file named like the rules of the daily report'   'scripts/watch/daily-report.conf.bak'
expect_code 'such a C# file in a path git printed in quotes'    '"src/we\"ird/DockerfileParser.cs"'

echo
echo '── inert: nothing runs ───────────────────────────────────────────────────────────────────────'
expect 'code=false guards=false images=false' 'agent config under .claude/'   '.claude/agents/code-reviewer.md' '.claude/settings.json'
expect 'code=false guards=false images=false' 'project memory + docs'         'CLAUDE.md' 'docs/claude-loop.md'
expect 'code=false guards=false images=false' 'another workflow'              '.github/workflows/codeql.yml'
expect 'code=false guards=false images=false' 'docs inside tests/ and scripts/' 'tests/CLAUDE.md' 'tests/LotroKoniecDev.Tests.E2E/README.md' 'scripts/claude/README.md'
expect 'code=false guards=false images=false' 'a CLAUDE.md in a project folder' 'src/Patcher/LotroKoniecDev.Cli/CLAUDE.md'
expect 'code=false guards=false images=false' 'a script CI does not run'      'scripts/up.sh' 'scripts/up.ps1'
# The copy check runs on every change, so the loop engine copy needs no verdict, whatever the file.
expect 'code=false guards=false images=false' 'the loop engine copy, every kind of file' 'scripts/claude/work-ticket.sh' 'scripts/claude/verify-copy.ps1' 'scripts/claude/LOOP.md' 'scripts/claude/.gitattributes'
expect 'code=false guards=false images=false' 'the loop settings and the copy stamp' 'scripts/claude-loop.conf' 'scripts/claude-loop.engine'

echo
echo '── guards only: the bash gates re-run, the .NET gate does not ────────────────────────────────'
expect 'code=false guards=true images=false' 'the SSR-purity guard'                      'scripts/check-ssr-purity.sh'
expect 'code=false guards=true images=false' 'the post-deploy smoke test'                 'scripts/smoke.sh'
expect 'code=false guards=true images=false' 'the smoke test PowerShell twin'             'scripts/smoke.ps1'
expect 'code=false guards=true images=false' 'the smoke test self-test'                   'scripts/tests/smoke.tests.sh'
expect 'code=false guards=true images=false' 'the hypermedia guard'                       'scripts/check-client-hypermedia.sh'
expect 'code=false guards=true images=false' 'the hypermedia guard PowerShell twin'       'scripts/check-client-hypermedia.ps1'
expect 'code=false guards=true images=false' 'the hypermedia guard self-test'             'scripts/tests/check-client-hypermedia.tests.sh'
expect 'code=false guards=true images=false' 'the restore-graph guard'                    'scripts/check-dockerfile-restore-graph.sh'
expect 'code=false guards=true images=false' 'the restore-graph guard PowerShell twin'    'scripts/check-dockerfile-restore-graph.ps1'
expect 'code=false guards=true images=false' 'the restore-graph guard self-test'          'scripts/tests/check-dockerfile-restore-graph.tests.sh'
expect 'code=false guards=true images=false' 'the rollout self-test'                      'scripts/tests/hetzner-deploy.tests.sh'
expect 'code=false guards=true images=false' 'the box bootstrap script'                   'scripts/hetzner/bootstrap.sh'
expect 'code=false guards=true images=false' 'the bootstrap swap self-test'               'scripts/tests/hetzner-bootstrap-swap.tests.sh'
expect 'code=false guards=true images=false' 'the bootstrap DOCKER-USER self-test'        'scripts/tests/hetzner-bootstrap-docker-user.tests.sh'
expect 'code=false guards=true images=false' 'the bootstrap reboot self-test'             'scripts/tests/hetzner-bootstrap-reboot.tests.sh'
expect 'code=false guards=true images=false' 'the bootstrap stack folders self-test'      'scripts/tests/hetzner-bootstrap-stack-dirs.tests.sh'
expect 'code=false guards=true images=false' 'the bootstrap log retention self-test'      'scripts/tests/hetzner-bootstrap-log-retention.tests.sh'
expect 'code=false guards=true images=false' 'the nightly backup script'                 'scripts/hetzner/backup.sh'
expect 'code=false guards=true images=false' 'the script that deploys the monitoring'    'scripts/hetzner/deploy-observability.sh'
expect 'code=false guards=true images=false' 'the load test'                              'scripts/load-test/run.sh'
expect 'code=false guards=true images=false' 'the nightly backup self-test'               'scripts/tests/hetzner-backup.tests.sh'
expect 'code=false guards=true images=false' 'the backup image pins backup.sh reads'      'compose.backup.yaml'
expect 'code=false guards=true images=false' 'the prod N-1 promotion gate resolver'       'scripts/ci/resolve-prod-baseline.sh'
expect 'code=false guards=true images=false' 'the resolver self-test'                     'scripts/tests/resolve-prod-baseline.tests.sh'
expect 'code=false guards=true images=false' 'the promotion gate verdict mapping'         'scripts/ci/n1-promotion-gate.sh'
expect 'code=false guards=true images=false' 'the verdict-mapping self-test'              'scripts/tests/n1-promotion-gate.tests.sh'
expect 'code=false guards=true images=false' 'the N-1 proof the gate calls'               'scripts/n1-compat.sh'
expect 'code=false guards=true images=false' 'the N-1 proof classification self-test'     'scripts/tests/n1-compat.tests.sh'
expect 'code=false guards=true images=false' 'the image provenance check'                 'scripts/ci/resolve-verified-digests.sh'
expect 'code=false guards=true images=false' 'the image provenance check self-test'       'scripts/tests/resolve-verified-digests.tests.sh'
expect 'code=false guards=true images=false' 'the automatic rollback'                     'scripts/ci/rollback-to-previous-tag.sh'
expect 'code=false guards=true images=false' 'the automatic rollback self-test'           'scripts/tests/rollback-to-previous-tag.tests.sh'
expect 'code=false guards=true images=false' 'the CD gate'                                'scripts/ci/cd-gate.sh'
expect 'code=false guards=true images=false' 'the CD gate self-test'                      'scripts/tests/cd-gate.tests.sh'
expect 'code=false guards=true images=false' 'the desktop release check'                  'scripts/ci/desktop-release-check.sh'
expect 'code=false guards=true images=false' 'the desktop release check self-test'        'scripts/tests/desktop-release-check.tests.sh'
expect 'code=false guards=true images=false' 'the desktop release clean-up'                'scripts/ci/desktop-release-cleanup.sh'
expect 'code=false guards=true images=false' 'the desktop release clean-up self-test'      'scripts/tests/desktop-release-cleanup.tests.sh'
expect 'code=false guards=true images=false' 'the Dependabot branch sweep'                'scripts/ci/delete-merged-dependabot-branches.sh'
expect 'code=false guards=true images=false' 'the Dependabot branch sweep self-test'      'scripts/tests/delete-merged-dependabot-branches.tests.sh'
expect 'code=false guards=true images=false' 'the desktop release signing'                'scripts/sign-desktop-release.sh'
expect 'code=false guards=true images=false' 'the desktop release signing self-test'      'scripts/tests/sign-desktop-release.tests.sh'
expect 'code=true guards=true images=false' 'the pinned desktop release signers'         'src/Patcher/LotroKoniecDev.Application/Features/AppUpdating/desktop-release-signers.pub'
expect 'code=false guards=true images=false' 'the image lister the backup self-test runs' 'scripts/ci/list-third-party-images.sh'
expect 'code=false guards=true images=false' 'the script-check runner'                    'scripts/run-script-checks.sh'
expect 'code=false guards=true images=false' 'the script-check runner self-test'          'scripts/tests/run-script-checks.tests.sh'
# The self-test step runs every scripts/tests/*.tests.sh, so the whole folder is a guard input (#1622):
# a new self-test runs on its own PR, and so do one with a step of its own and a file a self-test reads.
expect 'code=false guards=true images=false' 'a self-test that also has a step of its own' 'scripts/tests/commit-image.tests.sh'
expect 'code=false guards=true images=false' 'the classifier self-test'                   'scripts/tests/classify-changes.tests.sh'
expect 'code=false guards=true images=false' 'a self-test no workflow names'              'scripts/tests/brand-new.tests.sh'
expect 'code=false guards=true images=false' 'a helper beside the self-tests'             'scripts/tests/helper.sh'
expect 'code=false guards=true images=false' 'a helper in a subfolder of the self-tests'  'scripts/tests/lib/helpers.sh'
expect 'code=true guards=true images=false'   'the desktop installer script (unknown path)' 'installer/LotroPoPolsku.iss'
expect 'code=false guards=true images=false' 'the desktop release workflow'               '.github/workflows/desktop-release.yml'
expect 'code=false guards=true images=false' 'the deploy workflow (a self-test runs one of its steps)' '.github/workflows/deploy.yml'
expect 'code=false guards=true images=false' 'the CD workflow (three self-tests read it)'  '.github/workflows/cd.yml'
expect 'code=false guards=true images=false' 'the gitleaks workflow (the release script reads its runs)' '.github/workflows/gitleaks.yml'
expect 'code=false guards=true images=false' 'the release script'                         'scripts/release.sh'
expect 'code=false guards=true images=false' 'the change list of a release'               'scripts/release-changes.sh'
expect 'code=false guards=true images=false' 'the prompt of the release notes'            'scripts/release-notes-prompt.txt'
expect 'code=true guards=true images=false'  'another text file in scripts/'              'scripts/other-prompt.txt'
# check-stack-files.sh renders every root compose file with its env template and validates both
# Caddyfiles (#1005).
expect 'code=false guards=true images=false' 'the compose and Caddyfile check'            'scripts/ci/check-stack-files.sh'
expect 'code=false guards=true images=false' 'the dev compose stack'                      'compose.yaml'
expect 'code=false guards=true images=false' 'the parity stack'                           'compose.prod.yaml'
expect 'code=false guards=true images=false' 'the observability stack'                    'compose.observability.yaml'
expect 'code=false guards=true images=false' 'a new compose file'                         'compose.brand-new.yml'
expect 'code=false guards=true images=false' 'the dev env template'                       '.env.example'
expect 'code=false guards=true images=false' 'the server env template'                    '.env.hetzner.example'
expect 'code=false guards=true images=false' 'the parity env template'                    '.env.prod.example'
expect 'code=false guards=true images=false' 'the observability env template'             '.env.observability.example'
expect 'code=false guards=true images=false' 'an observability config (the self-test of its deploy reads it)' '.docker/observability/loki/loki.yaml'
expect_guards 'the server Caddyfile' '.docker/hetzner/Caddyfile'
expect_guards 'the parity Caddyfile' '.docker/caddy/Caddyfile'
expect_guards 'a Caddyfile in a new folder' '.docker/brand-new/Caddyfile'

echo
echo '── read by an integration test: the .NET gate runs too (#1163) ──────────────────────────────'
expect 'code=true guards=true images=false'  'the script CD runs on a prod box (DeadLetterExpiryTests reads it)' 'scripts/hetzner/deploy.sh'
expect 'code=true guards=true images=false'  'the server stack (every test broker runs its RabbitMQ pin)' 'compose.hetzner.yaml'
expect 'code=true guards=true images=false'  'the server Caddyfile (UnavailablePageTests runs it)' '.docker/hetzner/Caddyfile'
expect 'code=true guards=true images=false'  'the parity Caddyfile (UnavailablePageTests compares it)' '.docker/caddy/Caddyfile'
expect 'code=true guards=true images=false'  'the LOTRO alert rules (the unit rule tests read them)' '.docker/observability/grafana/provisioning/alerting/lotrokoniecdev-alerts.yaml'
expect 'code=true guards=true images=false'  'the fleet alert rules (FleetAlertRuleLevelTests reads them)' '.docker/observability/grafana/provisioning/alerting/fleet-alerts.yaml'
expect 'code=true guards=true images=false'  'the alert mail routing (AlertRoutingTests reads it)' '.docker/observability/grafana/provisioning/alerting/notification-policies.yaml'
expect 'code=false guards=true images=false'  'the daily report on the computer'              'scripts/watch/daily-report.sh'
expect 'code=false guards=true images=false'  'the rules of the daily report'                 'scripts/watch/daily-report.conf'
expect 'code=false guards=true images=false'  'the daily report on the server'                '.docker/observability/report/day-numbers.sh'

echo
echo '── images ───────────────────────────────────────────────────────────────────────────────────'
expect 'code=false guards=true images=true'  'a shipped Dockerfile (restore-graph guard reads it)' 'src/Frontend/LotroKoniecDev.Frontend/Dockerfile'
expect 'code=false guards=true images=true'  'the migrator Dockerfile'                             'Dockerfile.migrator.prod'
expect 'code=false guards=true images=true'  'the dev migrator Dockerfile'                         'Dockerfile.migrator'
expect 'code=false guards=true images=true'  'the tests Dockerfile'                                'Dockerfile.tests'
expect 'code=true guards=true images=true'   'a new root Dockerfile flavor (a redundant build)'    'Dockerfile.frontend'
expect 'code=true guards=true images=true'   'a .dockerignore in a subfolder (a redundant build)'  'src/Frontend/LotroKoniecDev.Frontend/.dockerignore'
expect 'code=false guards=false images=true' 'the build-context filter'                            '.dockerignore'
expect 'code=true guards=true images=true'   'a .dockerignore git printed in quotes'                '"src/we\"ird/.dockerignore"'
expect 'code=true guards=true images=true'   'a Dockerfile git printed in quotes'                   '"src/we\"ird/Dockerfile"'
expect 'code=true guards=true images=true'   'a Dockerfile outside the known places (a redundant build)' 'tests/LotroKoniecDev.Tools/Dockerfile'

echo
echo '── the gate definitions validate themselves ─────────────────────────────────────────────────'
expect 'code=true guards=true images=true'  'pr-verify defines all three jobs' '.github/workflows/pr-verify.yml'
expect 'code=true guards=true images=false' 'ci defines the .NET gate on main' '.github/workflows/ci.yml'

echo
echo '── fail open ────────────────────────────────────────────────────────────────────────────────'
expect 'code=true guards=true images=true'  'an empty diff runs everything' ''
expect 'code=true guards=true images=false' 'docs + source together still build' 'docs/adr/0035.md' 'src/Patcher/LotroKoniecDev.Domain/Result.cs'

echo
echo '── git setup: a commit starts no git maintenance in the background (#1631) ───────────────────'
# The group below copies its repo right after a commit. Since git 2.55 that maintenance holds a lock
# file in .git/objects for a moment after the commit returns, and the copy fails when it goes away.
cases=$((cases + 1))
trace=''
probe="$TMP_ROOT/maintenance-probe"
if ! trace="$(git init -q -b main "$probe" 2>&1)" \
    || ! trace="$(GIT_TRACE=1 git -C "$probe" commit -q --allow-empty -m probe 2>&1 > /dev/null)"; then
    printf 'FAIL  %s\n        the probe could not make its repo or its commit:\n' 'a commit starts no git maintenance'
    sed 's/^/          /' <<< "$trace"
    failures=$((failures + 1))
elif ! grep -qF -- 'built-in: git commit' <<< "$trace"; then
    printf 'FAIL  %s\n        git traced no commit, so the probe tested nothing:\n' 'a commit starts no git maintenance'
    sed 's/^/          /' <<< "$trace"
    failures=$((failures + 1))
elif grep -qF -- 'maintenance run' <<< "$trace"; then
    printf 'FAIL  %s\n        the commit started it:\n' 'a commit starts no git maintenance'
    sed 's/^/          /' <<< "$trace"
    failures=$((failures + 1))
else
    printf 'PASS  %s\n' 'a commit starts no git maintenance'
fi

echo
echo '── real git: every changed path reaches the rules, both ends of a move included (#1041) ──────'
if ! build_base_repo > "$BASE_REPO.log" 2>&1; then
    printf 'FAIL  could not build the base repo:\n'
    sed 's/^/          /' "$BASE_REPO.log"
    printf '%d/%d cases FAILED\n' "$((failures + 1))" "$((cases + 1))"
    exit 1
fi
# The blind spot the moves below guard: git's own default lists only where a moved file went. If git
# ever stops doing that, this case fails, and the move cases no longer test anything.
cases=$((cases + 1))
plain="$TMP_ROOT/plain-move"
if mkdir -p "$plain" && cp -R "$BASE_REPO/." "$plain" \
    && git -C "$plain" mv "$FIXTURE" docs/exported.txt && git -C "$plain" commit -qm 'the PR' \
    && [ "$(git -C "$plain" diff --name-only HEAD^1 HEAD)" = 'docs/exported.txt' ]; then
    printf 'PASS  %s\n' 'plain git diff --name-only hides the old path of a move'
else
    printf 'FAIL  %s\n' 'plain git diff --name-only hides the old path of a move'
    failures=$((failures + 1))
fi
expect_git 'code=true guards=true images=false'   'a golden fixture moved into docs/'            "git mv $FIXTURE docs/exported.txt"
expect_git 'code=true guards=true images=false'   'a C# source file moved into docs/ as Markdown' "git mv $SOURCE docs/Result.md"
expect_git 'code=false guards=true images=false'  'a guard script moved into docs/'              "git mv $GUARD docs/check-ssr-purity.sh"
expect_git 'code=false guards=true images=true'   'a Dockerfile moved into docs/'                "git mv $DOCKERFILE docs/frontend-image.txt"
expect_git 'code=false guards=false images=false' 'a doc moved to another inert path'            "mkdir -p docs/adr/superseded && git mv $DOC docs/adr/superseded/0035.md"
expect_git 'code=true guards=true images=false'   'a doc moved into the code'                    "git mv $DOC src/Patcher/LotroKoniecDev.Domain/0035.txt"
expect_git 'code=true guards=true images=false'   'a move, with copy detection on in the config' "git config diff.renames copies && git mv $FIXTURE docs/exported.txt"
expect_git 'code=true guards=true images=false'   'a deleted build input'                         "git rm -q $SOURCE"
expect_git 'code=false guards=false images=false' 'a build input copied into docs/, original untouched' \
    "git config diff.renames copies && cp $FIXTURE docs/exported.txt"
expect_git 'code=true guards=true images=false'   'a copy into docs/ whose original is edited too' \
    "git config diff.renames copies && cp $SOURCE docs/Result.cs && printf '// edited\n' >> $SOURCE"
expect_git 'code=true guards=true images=false'   'diff.relative on, classified from inside docs/' \
    "git config diff.relative true && printf 'edited\n' >> $DOC && printf '// edited\n' >> $SOURCE" docs
# .gitmodules goes into the base. In the PR commit it would be a build input on its own, and the case
# would pass without the flag.
expect_git 'code=true guards=true images=false'   'a submodule pointer change, with ignore = all' \
    "printf '[submodule \"lib/sub\"]\n\tpath = lib/sub\n\turl = ../sub\n\tignore = all\n' > .gitmodules && mkdir -p lib/sub \
        && git update-index --add --cacheinfo 160000,1111111111111111111111111111111111111111,lib/sub \
        && git add .gitmodules && git commit -qm 'add the submodule' \
        && git update-index --cacheinfo 160000,2222222222222222222222222222222222222222,lib/sub \
        && printf 'edited\n' >> $DOC"
# git quotes this name, so every gate runs. If it ever gives all false, someone turned
# core.quotePath off: read the comment above the classifier's git call first.
expect_git 'code=true guards=true images=true'    'a doc with Polish letters, quotePath off in the config' \
    "git config core.quotePath false && printf 'z\n' > 'docs/żółw.md'"
expect_git 'code=true guards=true images=true'    'a .dockerignore in a folder with a quote in its name' \
    "mkdir -p 'src/we\"ird' && printf 'bin/\n' > 'src/we\"ird/.dockerignore'"
expect_git 'code=true guards=true images=false'   'a new file named HEAD'                          "printf 'x\n' > HEAD"
expect_git 'code=true guards=true images=true'    'a base ref git cannot resolve runs every gate' \
    "printf 'edited\n' >> $DOC" . no-such-ref

echo
if [ "$failures" -gt 0 ]; then
    printf '%d/%d cases FAILED\n' "$failures" "$cases"
    exit 1
fi
printf 'all %d cases passed\n' "$cases"
