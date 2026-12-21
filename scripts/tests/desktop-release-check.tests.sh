#!/usr/bin/env bash
# Test suite for scripts/ci/desktop-release-check.sh (spec 0016, #45), the checks a desktop release
# passes before anything is built.
#
# The GitHub API exists nowhere in CI, so each case runs the check with a STUB `gh` first on PATH that
# prints the tag list and main's head a case sets. Every refusal gets its own case, because most of
# them never run on a normal release: they run on the day someone makes a mistake.
#
# CI sets GITHUB_RUN_ATTEMPT and GITHUB_SHA itself, and this suite may run in a re-run, so every case
# sets them (or removes them with `env -u`), never taking the runner's own values.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail
export LC_ALL=C

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
SCRIPT="$SCRIPTS_DIR/ci/desktop-release-check.sh"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

cases=0
CASE=""
LAST_STATUS=0
OUT="$TMP_ROOT/stdout"
ERR="$TMP_ROOT/stderr"
CALLS="$TMP_ROOT/calls"

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- stdout ---\n%s\n  --- stderr ---\n%s\n  --- calls ---\n%s\n' \
        "$(cat "$OUT")" "$(cat "$ERR")" "$(cat "$CALLS" 2>/dev/null)" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Stub ---------------------------------------------------------------------------------------
# STUB_REFS       — the refs the matching-refs call prints, one per line (default: none)
# STUB_MAIN_HEAD  — the commit the call for main's head prints (default: none)
# STUB_MAIN_FAIL  — only the call for main's head exits 1
# STUB_GH_FAIL    — every gh call exits 1
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
printf 'gh %s\n' "$*" >> "$STUB_CALLS"
[ -z "${STUB_GH_FAIL:-}" ] || { echo 'stub: gh api failed' >&2; exit 1; }
case "$2" in
    repos/koniecdev/LotroKoniecDev/git/matching-refs/tags/desktop-v) printf '%s' "${STUB_REFS:-}" ;;
    repos/koniecdev/LotroKoniecDev/git/ref/heads/main)
        [ -z "${STUB_MAIN_FAIL:-}" ] || { echo 'stub: main could not be read' >&2; exit 1; }
        printf '%s\n' "${STUB_MAIN_HEAD:-}" ;;
    *) echo "stub gh: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
chmod +x "$BIN/gh"

RUN_SHA='1111111111111111111111111111111111111111'
OTHER_SHA='2222222222222222222222222222222222222222'
# Names run_check removes from the environment for one case (`env -u`); reset after every call.
UNSET=()

# Runs the check for version 0.2.0 from main, attempt 1 of the build job's rule, with two earlier
# desktop tags; `VAR=value` arguments win.
run_check() {
    : > "$CALLS"
    LAST_STATUS=0
    local defaults=(
        GITHUB_REPOSITORY='koniecdev/LotroKoniecDev'
        GITHUB_REF='refs/heads/main'
        GITHUB_RUN_ATTEMPT=1
        GITHUB_SHA="$RUN_SHA"
        RERUN_RULE=never
        VERSION='0.2.0'
        STUB_REFS=$'refs/tags/desktop-v0.1.0\nrefs/tags/desktop-v0.1.1\n'
        STUB_MAIN_HEAD="$RUN_SHA"
    )
    local unset_args=() kept=() assignment name
    for name in "${UNSET[@]}"; do
        unset_args+=(-u "$name")
    done
    for assignment in "${defaults[@]}"; do
        name="${assignment%%=*}"
        [[ " ${UNSET[*]} " == *" ${name} "* ]] || kept+=("$assignment")
    done
    env "${unset_args[@]}" PATH="$BIN:$PATH" STUB_CALLS="$CALLS" "${kept[@]}" "$@" \
        bash "$SCRIPT" > "$OUT" 2> "$ERR" || LAST_STATUS=$?
    UNSET=()
}

expect_usage_error() {
    [ "$LAST_STATUS" -eq 2 ] || fail "expected exit 2, got $LAST_STATUS"
    grep -qF -- "$1" "$ERR" || fail "expected the reason: $1"
}

expect_no_main_call() {
    ! grep -qF -- 'git/ref/heads/main' "$CALLS" || fail 'expected no call for the head of main'
}

expect_accepted() {
    [ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
    grep -qF -- "$1" "$OUT" || fail "expected stdout to contain: $1"
}

expect_refused() {
    [ "$LAST_STATUS" -eq 1 ] || fail "expected exit 1, got $LAST_STATUS"
    grep -qF -- "::error::$1" "$ERR" || fail "expected the reason: $1"
}

# --- accepted -----------------------------------------------------------------------------------

CASE='next version'
run_check
expect_accepted 'Releasing desktop-v0.2.0 (highest so far: 0.1.1).'
pass 'a version above the highest tag goes on'

CASE='first release'
run_check VERSION=0.1.0 STUB_REFS=
expect_accepted 'Releasing desktop-v0.1.0 (highest so far: none).'
pass 'with no desktop tag yet, any valid version goes on'

CASE='version order'
run_check VERSION=0.10.0 STUB_REFS=$'refs/tags/desktop-v0.9.0\nrefs/tags/desktop-v0.2.0\n'
expect_accepted 'Releasing desktop-v0.10.0 (highest so far: 0.9.0).'
pass '0.10.0 is above 0.9.0, as numbers, not as text'

CASE='other tags'
run_check VERSION=0.2.0 STUB_REFS=$'refs/tags/desktop-v0.1.0\nrefs/tags/desktop-v9.0.0-rc1\nrefs/tags/desktop-v09.0.0\nrefs/tags/desktop-vbroken\n'
expect_accepted 'Releasing desktop-v0.2.0 (highest so far: 0.1.0).'
pass 'tags off the grammar are not counted as the highest'

CASE='largest parts'
run_check VERSION=999999999.999999999.999999999
expect_accepted 'Releasing desktop-v999999999.999999999.999999999'
pass 'nine digits a part are allowed'

CASE='first attempt, build rule'
run_check
expect_accepted 'Releasing desktop-v0.2.0'
expect_no_main_call
pass 'the first attempt goes on under the build rule, with no call for the head of main'

CASE='first attempt, release rule'
run_check RERUN_RULE=main-head STUB_MAIN_HEAD="$OTHER_SHA"
expect_accepted 'Releasing desktop-v0.2.0'
expect_no_main_call
pass 'the first attempt goes on under the release rule even when main moved since'

CASE='re-run at the head of main'
run_check RERUN_RULE=main-head GITHUB_RUN_ATTEMPT=2
expect_accepted 'Releasing desktop-v0.2.0'
grep -qF -- 'gh api repos/koniecdev/LotroKoniecDev/git/ref/heads/main' "$CALLS" \
    || fail 'expected the call for the head of main'
pass 'the release rule lets a re-run go on while its commit is the head of main'

# --- refused ------------------------------------------------------------------------------------

for ref in refs/heads/feature refs/tags/main refs/heads/main-2 main refs/pull/1/merge; do
    CASE="ref ${ref}"
    run_check GITHUB_REF="$ref"
    expect_refused "A desktop release runs only from main, not from ${ref}."
    [ ! -s "$CALLS" ] || fail 'a refused ref must not call the API'
    pass 'only refs/heads/main may release'
done

for version in '' ' ' '1' '1.2' '1.2.3.4' '01.2.3' '1.02.3' '1.2.03' '1.2.3-rc1' 'v1.2.3' 'desktop-v1.2.3' \
               ' 1.2.3' '1.2.3 ' $'1.2.3\n' '1..3' '-1.2.3' '1.2.x' '1000000000.0.0'; do
    CASE="version '${version}'"
    run_check VERSION="$version"
    expect_refused 'The version must be three plain numbers such as 0.1.0, without a prefix.'
    [ ! -s "$CALLS" ] || fail 'a refused version must not call the API'
    pass 'a version off the grammar is refused before any API call'
done

CASE='no version input'
run_check VERSION=
expect_refused 'The version must be three plain numbers'
pass 'an empty version is refused'

CASE='developer build'
run_check VERSION=0.0.0
expect_refused '0.0.0 is the developer build number and is never released.'
[ ! -s "$CALLS" ] || fail '0.0.0 must not call the API'
pass '0.0.0 is never released, before any API call'

CASE='tag exists'
run_check VERSION=0.1.1
expect_refused 'The tag desktop-v0.1.1 exists already.'
pass 'an existing tag is refused'

CASE='only tag exists'
run_check VERSION=0.3.0 STUB_REFS=$'refs/tags/desktop-v0.3.0\n'
expect_refused 'The tag desktop-v0.3.0 exists already.'
pass 'an existing tag is refused even when it is the only one'

CASE='lower than highest'
run_check VERSION=0.1.5 STUB_REFS=$'refs/tags/desktop-v0.2.0\nrefs/tags/desktop-v0.1.0\n'
expect_refused '0.1.5 is not above the highest desktop release, 0.2.0.'
pass 'a version below the highest tag is refused'

CASE='lower by version order'
run_check VERSION=0.9.0 STUB_REFS=$'refs/tags/desktop-v0.10.0\n'
expect_refused '0.9.0 is not above the highest desktop release, 0.10.0.'
pass '0.9.0 is below 0.10.0'

for attempt in 2 17; do
    CASE="build re-run, attempt ${attempt}"
    run_check GITHUB_RUN_ATTEMPT="$attempt"
    expect_refused "This is attempt ${attempt} of the run. A re-run never builds: start a new run with Run workflow, and sign that one."
    [ ! -s "$CALLS" ] || fail 'the build rule must refuse a re-run before any API call'
    pass 'the build rule refuses every re-run, before any API call'
done

CASE='release re-run after main moved'
run_check RERUN_RULE=main-head GITHUB_RUN_ATTEMPT=3 STUB_MAIN_HEAD="$OTHER_SHA"
expect_refused "This is attempt 3 of a run of ${RUN_SHA}, but main is at ${OTHER_SHA} now."
grep -qF -- 'start a new run with Run workflow, and sign that one.' "$ERR" || fail 'expected the way out'
! grep -qF -- 'matching-refs' "$CALLS" || fail 'a refused re-run must not read the tag list'
pass 'the release rule refuses a re-run whose commit is no longer the head of main'

# --- errors -------------------------------------------------------------------------------------

CASE='API failure'
run_check STUB_GH_FAIL=1
[ "$LAST_STATUS" -eq 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -qF -- 'the list of desktop-v tags could not be read' "$ERR" || fail 'expected the API failure reason'
pass 'a tag list that cannot be read stops the release (exit 2)'

CASE='main cannot be read'
run_check RERUN_RULE=main-head GITHUB_RUN_ATTEMPT=2 STUB_MAIN_FAIL=1
expect_usage_error 'the head of main could not be read.'
pass 'a head of main that cannot be read stops a re-run (exit 2)'

CASE='main answer not a commit'
run_check RERUN_RULE=main-head GITHUB_RUN_ATTEMPT=2 STUB_MAIN_HEAD=
expect_usage_error 'the head of main could not be read.'
pass 'an empty answer for the head of main stops a re-run (exit 2)'

for name in GITHUB_REF GITHUB_REPOSITORY GITHUB_RUN_ATTEMPT GITHUB_SHA RERUN_RULE; do
    CASE="empty ${name}"
    run_check "${name}="
    expect_usage_error "${name} is not set."
    [ ! -s "$CALLS" ] || fail 'a usage error must not call the API'
    pass "an empty ${name} is a usage error (exit 2)"

    CASE="no ${name}"
    UNSET=("$name")
    run_check
    expect_usage_error "${name} is not set."
    pass "a missing ${name} is a usage error (exit 2)"
done

for attempt in 0 01 x -1 ' 2' '2 ' 1234567890; do
    CASE="attempt '${attempt}'"
    run_check GITHUB_RUN_ATTEMPT="$attempt"
    expect_usage_error 'GITHUB_RUN_ATTEMPT is not a run attempt'
    pass 'a run attempt that is not a plain number from 1 is a usage error'
done

for sha in abc "${RUN_SHA}1" 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' 'g111111111111111111111111111111111111111'; do
    CASE="commit '${sha}'"
    run_check GITHUB_SHA="$sha"
    expect_usage_error 'GITHUB_SHA is not a commit'
    pass 'a commit that is not 40 lowercase hex characters is a usage error'
done

for rule in sometimes Never 'main-head ' always; do
    CASE="rule '${rule}'"
    run_check RERUN_RULE="$rule"
    expect_usage_error 'RERUN_RULE must be never or main-head'
    pass 'a re-run rule other than never or main-head is a usage error'
done

# --- the workflow -------------------------------------------------------------------------------
# Each of the two steps that run this check sets its own rule, and nothing else would show the two
# swapped: the build job must never build a re-run, and the release job keeps "Re-run failed jobs".
WORKFLOW="$SCRIPTS_DIR/../.github/workflows/desktop-release.yml"
step_of() {
    awk -v name="      - name: $1" '
        $0 == name { inside = 1; print; next }
        inside && /^      - name: / { exit }
        inside && /^  [a-z-]+:$/ { exit }
        inside { print }' "$WORKFLOW"
}
: > "$OUT"; : > "$ERR"; : > "$CALLS"
CASE='the workflow sets each rule'
[ -r "$WORKFLOW" ] || fail "cannot read ${WORKFLOW}"
build_step="$(step_of 'Check the version before any build')"
release_step="$(step_of 'Check the version again before the tag')"
grep -qxF -- '        run: ./scripts/ci/desktop-release-check.sh' <<< "$build_step" || fail 'the build step no longer runs the check'
grep -qxF -- '        run: ./scripts/ci/desktop-release-check.sh' <<< "$release_step" || fail 'the release step no longer runs the check'
grep -qxF -- '          RERUN_RULE: never' <<< "$build_step" || fail 'the build step must set RERUN_RULE: never'
grep -qxF -- '          RERUN_RULE: main-head' <<< "$release_step" || fail 'the release step must set RERUN_RULE: main-head'
pass 'the build step refuses every re-run, and the release step takes one only at the head of main'

# The release job runs only on release day, after the owner signed, so a gh step that lost its token
# would show only then. The token sits on the steps that call gh and nowhere else in the job (#1709).
CASE='the release job hands its write token only to the gh steps'
release_env="$(awk '
    /^  release:$/ { job = 1; next }
    job && /^  [a-z-]+:$/ { exit }
    job && /^    env:$/ { inside = 1; next }
    job && /^    steps:$/ { exit }
    inside { print }' "$WORKFLOW")"
grep -qF -- 'GH_REPO: ${{ github.repository }}' <<< "$release_env" || fail 'expected the release job to keep GH_REPO'
! grep -qF -- 'GH_TOKEN' <<< "$release_env" || fail 'the release job must not set GH_TOKEN for all its steps'
for step in 'Check the version again before the tag' 'Create the tag on this commit' 'Publish the release' 'Remove the tag of a failed release'; do
    grep -qxF -- '          GH_TOKEN: ${{ github.token }}' <<< "$(step_of "$step")" || fail "the step '${step}' must set GH_TOKEN"
done
pass 'GH_TOKEN reaches the four steps that call gh, and no other step of the release job'

CASE='no other step of the release job gets the write token'
release_job="$(awk '
    /^  release:$/ { job = 1; next }
    job && /^  [a-z-]+:$/ { exit }
    job { print }' "$WORKFLOW")"
[ "$(grep -cE '^ +GH_TOKEN: ' <<< "$release_job")" -eq 4 ] || fail 'only the four gh steps may set GH_TOKEN'
pass 'the release job sets GH_TOKEN exactly four times, on the four gh steps'

printf '\nAll %d desktop-release-check case(s) passed.\n' "$cases"
