#!/usr/bin/env bash
# Test suite for scripts/ci/cd-gate.sh (audit 0001 C2, #1336), CD's CI-success gate.
#
# The GitHub API exists nowhere in CI, so each case runs the gate with a STUB `gh` first on PATH,
# steered by env vars; the stub logs its argv. The property that matters: a workflow_run goes on only
# for a green CI run that a push in this repository started, for a commit that is on main. A fork's
# branch and a tag can both be called `main`, so each of those checks gets its own refusal case, and
# a failed API call refuses too.
#
# A request for production (workflow_dispatch from main, ADR-0091) gets the same two checks on the
# commit it names, or on the newest green commit. The last part reads cd.yml: only a request may reach
# production, and the gate must get the request's inputs.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
SCRIPT="$SCRIPTS_DIR/ci/cd-gate.sh"
CD_YML="$SCRIPTS_DIR/../.github/workflows/cd.yml"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

cases=0
CASE=""
LAST_STATUS=0
OUT="$TMP_ROOT/stdout"
ERR="$TMP_ROOT/stderr"
CALLS="$TMP_ROOT/calls"
GH_OUT="$TMP_ROOT/github_output"
SUMMARY="$TMP_ROOT/summary"

TESTED_SHA='1111111111111111111111111111111111111111'
MAIN_SHA='2222222222222222222222222222222222222222'
TIP_SHA='3333333333333333333333333333333333333333'
GREEN_SHA='4444444444444444444444444444444444444444'
API='gh api repos/koniecdev/LotroKoniecDev'

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- stdout ---\n%s\n  --- stderr ---\n%s\n  --- summary ---\n%s\n  --- calls ---\n%s\n' \
        "$(cat "$OUT")" "$(cat "$ERR")" "$(cat "$SUMMARY" 2>/dev/null)" "$(cat "$CALLS" 2>/dev/null)" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Stub ---------------------------------------------------------------------------------------
# STUB_GH_FAIL           — every gh call exits 1
# STUB_MAIN_SHA          — what the branches API names as main's head (default: MAIN_SHA)
# STUB_COMPARE_STATUS    — what the compare API answers (default: ahead)
# STUB_CI_RUN            — the newest CI run of a commit (default: a green one; empty = none)
# STUB_GREEN_SHA         — the commit of the newest green CI run on main (default: GREEN_SHA)
# STUB_RUNS_FAIL         — the calls about CI runs exit 1
# STUB_GREEN_FAIL        — only the call for the newest green commit exits 1
GREEN_RUN='{"status": "completed", "conclusion": "success", "html_url": "https://ci/1"}'
command -v jq >/dev/null || { echo 'cd-gate.tests.sh needs jq' >&2; exit 2; }
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
printf 'gh %s\n' "$*" >> "$STUB_CALLS"
[ -z "${STUB_GH_FAIL:-}" ] || { echo 'stub: gh api failed' >&2; exit 1; }
case "$2" in
    repos/*/branches/main) printf '%s\n' "${STUB_MAIN_SHA-$MAIN_SHA}" ;;
    repos/*/compare/*) printf '%s\n' "${STUB_COMPARE_STATUS-ahead}" ;;
    repos/*/actions/workflows/ci.yml/runs\?*)
        [ -z "${STUB_RUNS_FAIL:-}" ] || { echo 'stub: gh api failed' >&2; exit 1; }
        case "$2" in
            *head_sha=*) json="${STUB_CI_RUN-$GREEN_RUN}" ;;
            *) [ -z "${STUB_GREEN_FAIL:-}" ] || { echo 'stub: gh api failed' >&2; exit 1; }
                json="$(printf '{"head_sha": "%s"}' "${STUB_GREEN_SHA-$GREEN_SHA}")"
                [ -n "${STUB_GREEN_SHA-$GREEN_SHA}" ] || json="" ;;
        esac
        # The real jq runs the script's own expression.
        jq -r "$4" <<< "{\"workflow_runs\": [${json}]}"
        ;;
    *) echo "stub gh: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
chmod +x "$BIN/gh"

# Runs the gate as a green workflow_run for a push to main in this repository; extra `VAR=value`
# arguments win.
run_gate() {
    : > "$CALLS"
    : > "$GH_OUT"
    : > "$SUMMARY"
    LAST_STATUS=0
    env PATH="$BIN:$PATH" \
        STUB_CALLS="$CALLS" MAIN_SHA="$MAIN_SHA" GREEN_SHA="$GREEN_SHA" GREEN_RUN="$GREEN_RUN" \
        GITHUB_OUTPUT="$GH_OUT" GITHUB_STEP_SUMMARY="$SUMMARY" \
        GITHUB_REPOSITORY='koniecdev/LotroKoniecDev' \
        EVENT_NAME='workflow_run' \
        FALLBACK_SHA="$TIP_SHA" \
        WR_CONCLUSION='success' \
        WR_BRANCH='main' \
        WR_EVENT='push' \
        WR_HEAD_REPO='koniecdev/LotroKoniecDev' \
        WR_SHA="$TESTED_SHA" \
        WR_ID='42' \
        WR_URL='https://github.com/koniecdev/LotroKoniecDev/actions/runs/42' \
        "$@" \
        "$SCRIPT" > "$OUT" 2> "$ERR" || LAST_STATUS=$?
}

output_is() {
    grep -qx "$1" "$OUT" || fail "stdout is missing '$1'"
    grep -qx "$1" "$GH_OUT" || fail "GITHUB_OUTPUT is missing '$1'"
}

expect_refused() {
    [ "$LAST_STATUS" -eq 0 ] || fail "a refusal is a verdict (exit 0), got $LAST_STATUS"
    output_is 'proceed=false'
    grep -q 'Deploy skipped' "$SUMMARY" || fail 'the summary must say the deploy was skipped'
}

# --- workflow_run that goes on ------------------------------------------------------------------

CASE='commit behind main'
run_gate
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
output_is 'proceed=true'
output_is "deploy_sha=$TESTED_SHA"
output_is "short_sha=${TESTED_SHA:0:7}"
grep -qxF "gh api repos/koniecdev/LotroKoniecDev/branches/main --jq .commit.sha" "$CALLS" || fail 'main must be resolved through the branches API'
grep -qxF "gh api repos/koniecdev/LotroKoniecDev/compare/${TESTED_SHA}...${MAIN_SHA} --jq .status" "$CALLS" || fail 'the tested commit must be compared with main by sha'
grep -q 'CI gate passed' "$SUMMARY" || fail 'the summary must say the gate passed'
grep -q 'deploys staging only' "$SUMMARY" || fail 'the summary must say that a merge does not reach production'
pass 'a green push to main whose commit main contains goes on, pinned to the tested commit'

CASE='commit is main'
run_gate STUB_COMPARE_STATUS=identical
output_is 'proceed=true'
pass 'a tested commit that is main itself goes on'

# --- workflow_run refusals ----------------------------------------------------------------------

CASE='tag named main'
run_gate STUB_COMPARE_STATUS=diverged
expect_refused
grep -q 'not on main' "$SUMMARY" || fail 'the summary must say the commit is not on main'
pass 'a commit main does not contain (a tag named main) is refused'

CASE='commit ahead of main'
run_gate STUB_COMPARE_STATUS=behind
expect_refused
pass 'a commit newer than main is refused'

CASE='API fails'
run_gate STUB_GH_FAIL=1
expect_refused
pass 'a failed API call refuses: the gate never guesses'

CASE='main sha malformed'
run_gate STUB_MAIN_SHA='main'
expect_refused
if grep -q 'compare/' "$CALLS"; then fail 'a malformed main sha must never reach the compare call'; fi
pass 'a branches answer that is not a full sha refuses before the compare call'

for pair in 'WR_CONCLUSION=failure:CI concluded' 'WR_CONCLUSION=cancelled:CI concluded' \
            'WR_BRANCH=release:not on main' 'WR_EVENT=pull_request:not a push' \
            'WR_HEAD_REPO=someone/LotroKoniecDev:not from this repository'; do
    setting="${pair%%:*}"
    words="${pair#*:}"
    CASE="$setting"
    run_gate "$setting"
    expect_refused
    grep -q "$words" "$SUMMARY" || fail "the summary must give the reason ('$words')"
    [ ! -s "$CALLS" ] || fail 'a run refused on its own fields must not call the API'
    pass "refused with its reason, before any API call"
done

for bad in '' 'abc' "${TESTED_SHA}0" "1111111111111111111111111111111111111111;x" 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA'; do
    CASE="tested sha '${bad}'"
    run_gate WR_SHA="$bad"
    expect_refused
    output_is "deploy_sha=$TIP_SHA"
    [ ! -s "$CALLS" ] || fail 'a malformed sha must never reach the API'
    pass 'a tested sha that is not 40 hex is refused, and never reaches the outputs or the API'
done

# --- a request for production (ADR-0091) ---------------------------------------------------------

# Runs the gate as a dispatch from main; extra `VAR=value` arguments win.
run_request() {
    run_gate EVENT_NAME=workflow_dispatch GITHUB_REF=refs/heads/main \
        WR_CONCLUSION= WR_BRANCH= WR_EVENT= WR_HEAD_REPO= WR_SHA= "$@"
}

expect_request() {
    [ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
    output_is 'proceed=true'
    output_is "deploy_sha=$1"
    output_is "short_sha=${1:0:7}"
}

# $1 = the words the reason must hold.
expect_request_refused() {
    [ "$LAST_STATUS" -eq 1 ] || fail "a refused request must make the run red (exit 1), got $LAST_STATUS"
    output_is 'proceed=false'
    output_is "deploy_sha=$TIP_SHA"
    grep -qF 'Request refused' "$SUMMARY" || fail 'the summary must say the request was refused'
    grep -qF -- "$1" "$SUMMARY" || fail "the summary must give the reason ('$1')"
    grep -qF '::error::Request refused' "$ERR" || fail 'the run must show the refusal as an error'
}

CASE='request with a commit'
run_request INPUT_COMMIT="$TESTED_SHA"
expect_request "$TESTED_SHA"
grep -qF "${API}/compare/${TESTED_SHA}...${MAIN_SHA} " "$CALLS" || fail 'the commit must be compared with main'
grep -qF "${API}/actions/workflows/ci.yml/runs?head_sha=${TESTED_SHA}&event=push&per_page=1 " "$CALLS" || fail 'the CI run of the commit must be read'
grep -qF 'Production requested' "$SUMMARY" || fail 'the summary must say that production was requested'
pass 'a green commit on main goes on, pinned to that commit and not to the tip'

CASE='request with a commit that is not on main'
run_request INPUT_COMMIT="$TESTED_SHA" STUB_COMPARE_STATUS=diverged
expect_request_refused 'is not on main'
pass 'refused'

for bad in 'abc1234' "${TESTED_SHA}0" 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' 'main' "x\`id\`"; do
    CASE="request with the commit '${bad}'"
    run_request INPUT_COMMIT="$bad"
    expect_request_refused 'must be a full commit SHA'
    if grep -qF -- "$bad" "$SUMMARY" "$GH_OUT"; then fail 'free text must never be repeated'; fi
    [ ! -s "$CALLS" ] || fail 'a malformed commit must never reach the API'
    pass 'refused before any API call, and the text is not repeated'
done

for pair in 'failure:concluded **failure**' 'cancelled:concluded **cancelled**'; do
    CASE="request with a commit whose CI is ${pair%%:*}"
    run_request INPUT_COMMIT="$TESTED_SHA" \
        STUB_CI_RUN='{"status": "completed", "conclusion": "'"${pair%%:*}"'", "html_url": "https://ci/7"}'
    expect_request_refused "${pair#*:}"
    grep -qF 'https://ci/7' "$SUMMARY" || fail 'the summary must link the CI run'
    pass 'refused, with a link to the CI run'
done

CASE='request with a commit whose CI still runs'
run_request INPUT_COMMIT="$TESTED_SHA" STUB_CI_RUN='{"status": "in_progress", "conclusion": null, "html_url": "https://ci/7"}'
expect_request_refused 'has not finished: **in_progress**'
pass 'refused until CI is green'

CASE='request with a commit that has no CI run'
run_request INPUT_COMMIT="$TESTED_SHA" STUB_CI_RUN=
expect_request_refused 'has no CI run'
grep -qF "$GREEN_SHA" "$SUMMARY" || fail 'the refusal must name the newest green commit'
pass 'refused, and the newest green commit is named'

for setting in STUB_GREEN_SHA= STUB_GREEN_FAIL=1; do
    CASE="request with a commit that has no CI run, ${setting}"
    run_request INPUT_COMMIT="$TESTED_SHA" STUB_CI_RUN= "$setting"
    expect_request_refused 'has no CI run'
    grep -q 'The newest commit with a green CI is .unknown.\.' "$SUMMARY" || fail 'the refusal must say that no green commit is known'
    pass 'refused with its reason, although no green commit can be named'
done

CASE='request while GitHub does not answer about CI'
run_request INPUT_COMMIT="$TESTED_SHA" STUB_RUNS_FAIL=1
expect_request_refused 'GitHub did not answer about the CI run'
pass 'refused: the gate never guesses'

CASE='request without inputs'
run_request
expect_request "$GREEN_SHA"
grep -qF "${API}/actions/workflows/ci.yml/runs?branch=main&event=push&status=success&per_page=1 " "$CALLS" || fail 'the newest green CI run of a push to main must be read'
grep -qF "${API}/compare/${GREEN_SHA}...${MAIN_SHA} " "$CALLS" || fail 'the newest green commit must be compared with main too'
pass 'takes the newest green commit on main, not the tip'

CASE='request without inputs, a green run of a tag named main'
run_request STUB_COMPARE_STATUS=diverged
expect_request_refused 'which is not on main'
pass 'an unmerged commit is refused, although its CI run says main'

CASE='request without inputs, no green run'
run_request STUB_GREEN_SHA=
expect_request_refused 'No commit on main has a green CI run'
pass 'refused'

CASE='request without inputs while GitHub does not answer'
run_request STUB_RUNS_FAIL=1
expect_request_refused 'GitHub did not say which commit passed CI last'
pass 'refused'

CASE='request with an image tag'
run_request INPUT_IMAGE_TAG=sha-abc1234
expect_request "$TIP_SHA"
[ ! -s "$CALLS" ] || fail 'an image tag must not call the API: a rollback must work while GitHub has problems'
grep -qF 'not CI-gated' "$SUMMARY" || fail 'the summary must say the run is not CI-gated'
pass 'passes ungated, pinned to the dispatched commit'

CASE='request with both inputs'
run_request INPUT_COMMIT="$TESTED_SHA" INPUT_IMAGE_TAG=sha-abc1234
expect_request_refused 'not both'
pass 'refused'

for ref in refs/heads/my-branch refs/tags/main; do
    CASE="dispatch from ${ref}"
    run_request GITHUB_REF="$ref"
    expect_request "$TIP_SHA"
    [ ! -s "$CALLS" ] || fail 'a dispatch that can deploy nothing must not call the API'
    pass 'passes ungated, pinned to its own commit (its deploy jobs are refused by the environments)'

    CASE="request with a commit from ${ref}"
    run_request GITHUB_REF="$ref" INPUT_COMMIT="$TESTED_SHA"
    expect_request_refused 'started from the branch main'
    pass 'refused'
done

CASE='dispatch without a ref'
run_request GITHUB_REF=
[ "$LAST_STATUS" -eq 2 ] || fail "expected exit 2, got $LAST_STATUS"
[ ! -s "$GH_OUT" ] || fail 'a usage error must write no output'
pass 'an empty GITHUB_REF is a usage error (exit 2) with no output'

# --- cd.yml ---------------------------------------------------------------------------------------

# Prints what is wrong with the way cd.yml ($1) reaches production; nothing when it is right.
production_problems() {
    awk '
        /^  [a-z][a-z-]*:$/ { job = $1; next }
        job == "gate:" { gate = gate "\n" $0 }
        job == "deploy-prod:" && /^    if: / { in_if = 1; next }
        job == "deploy-prod:" && in_if && /^      / { cond = cond "\n" $0; next }
        { in_if = 0 }
        job == "deploy-prod:" && /^    needs: / { needs = $0 }
        END {
            if (cond !~ /\n      && github\.event_name == .workflow_dispatch.(\n|$)/) print "deploy-prod does not ask for a workflow_dispatch"
            if (cond ~ /workflow_run/) print "deploy-prod names workflow_run"
            if (cond ~ /\|\|[^)]*event_name|event_name[^)]*\|\|/) print "deploy-prod has a way around the event check"
            if (needs !~ /deploy-staging/) print "deploy-prod does not wait for staging"
            if (gate !~ /\n          INPUT_COMMIT: \$\{\{ inputs\.commit \}\}/) print "the gate does not get inputs.commit"
            if (gate !~ /\n          INPUT_IMAGE_TAG: \$\{\{ inputs\.image_tag \}\}/) print "the gate does not get inputs.image_tag"
            if (gate !~ /\n      actions: read/) print "the gate may not read the CI runs"
        }
    ' "$1"
}

CASE='cd.yml'
problems="$(production_problems "$CD_YML")"
[ -z "$problems" ] || fail "$problems"
pass 'only a request reaches production, after staging, and the gate gets its inputs'

# $1 = case, $2 = what the broken copy must report, $3 = a sed program that breaks a copy.
expect_production_problem() {
    CASE="cd.yml fires: $1"
    sed "$3" "$CD_YML" > "$TMP_ROOT/cd.yml"
    if cmp -s "$CD_YML" "$TMP_ROOT/cd.yml"; then fail 'the broken copy is not broken'; fi
    problems="$(production_problems "$TMP_ROOT/cd.yml")"
    grep -qF -- "$2" <<< "$problems" || fail "expected '$2', got '${problems}'"
    pass "reported: $2"
}

expect_production_problem 'a merge reaches production' 'deploy-prod names workflow_run' \
    "/^  deploy-prod:/,\$s/&& github.event_name == 'workflow_dispatch'/\&\& (github.event_name == 'workflow_run' || github.event_name == 'workflow_dispatch')/"
expect_production_problem 'no event check' 'deploy-prod does not ask for a workflow_dispatch' \
    "/^  deploy-prod:/,\${/&& github.event_name == 'workflow_dispatch'/d;}"
# shellcheck disable=SC2016 # a sed address, not a shell variable
expect_production_problem 'no staging first' 'deploy-prod does not wait for staging' \
    '/^  deploy-prod:/,$s/needs: \[gate, build-and-push, deploy-staging\]/needs: [gate, build-and-push]/'
expect_production_problem 'the commit is not passed' 'the gate does not get inputs.commit' '/^          INPUT_COMMIT:/d'
expect_production_problem 'the image tag is not passed' 'the gate does not get inputs.image_tag' '/^          INPUT_IMAGE_TAG:/d'
expect_production_problem 'no right to read CI runs' 'the gate may not read the CI runs' '/^      actions: read/d'

# --- usage errors -------------------------------------------------------------------------------

for name in EVENT_NAME FALLBACK_SHA GITHUB_REPOSITORY; do
    CASE="no ${name}"
    run_gate "${name}="
    [ "$LAST_STATUS" -eq 2 ] || fail "expected exit 2, got $LAST_STATUS"
    [ ! -s "$GH_OUT" ] || fail 'a usage error must write no output'
    pass "an empty ${name} is a usage error (exit 2) with no output"
done

printf '\nAll %d cd-gate case(s) passed.\n' "$cases"
