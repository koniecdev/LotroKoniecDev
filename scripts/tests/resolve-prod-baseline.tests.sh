#!/usr/bin/env bash
# Test suite for the prod-promotion N-1 gate's baseline & span resolution
# (scripts/ci/resolve-prod-baseline.sh — #534).
#
# The script's real inputs — the GitHub deployments API and the prod box's .env — exist nowhere in
# CI, so each case runs it inside a throwaway fixture repo with STUB `gh` and `ssh` binaries first
# on PATH, steered by env vars. Five properties carry the safety story and get the most cases:
#
#   * Only forward — a candidate older than the commit the box runs is refused (ADR-0091 §3).
#   * Fail CLOSED — an unresolvable baseline (API dead + box unreadable, a tag that is no commit,
#     a recorded sha outside history) must block the promotion, never wave it through.
#   * The `inactive` trap — GitHub re-marks a deployment's `success` status `inactive` once a newer
#     deployment succeeds, so a resolver that only reads the LATEST status would find no success on
#     a mature environment and false-bootstrap: the one skip that must stay reserved for a genuinely
#     empty history would fire on every promotion.
#   * The bootstrap skip is the ONLY fail-open verdict, so it takes TWO agreeing signals: the API
#     positively establishing that nothing here ever reached `success`, AND a box pinning no tag.
#     An API window listing deployments without a `success` is what a promotion pause longer than
#     that window looks like on a mature environment; a silent box can be a .env that lost its line
#     while the containers keep serving. Either signal alone resolves or fails closed, never skips.
#   * The span must never be NARROWER than reality. The API records the sha of the workflow RUN, so
#     a manual `image_tag` deploy leaves a record naming a commit the box never served; when the
#     box disagrees, the resolver takes the OLDER of the two (the wider span) and an unorderable
#     pair fails closed.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
RESOLVE_SH="$SCRIPTS_DIR/ci/resolve-prod-baseline.sh"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

# Git exports GIT_DIR, GIT_INDEX_FILE and the like to a hook or a `git rebase -x` command. Left in
# place, they would point the fixture repo below at the real one, and its commits would land on your
# branch.
for var in $(git rev-parse --local-env-vars); do
    unset "$var"
done

# Isolate from the developer's git config (gpg signing, hooks, defaults).
# No git maintenance in the background after a commit: its lock file can vanish under a copy (#1631).
printf '[maintenance]\n\tauto = false\n' > "$TMP_ROOT/gitconfig" || exit 1
export GIT_CONFIG_GLOBAL="$TMP_ROOT/gitconfig" GIT_CONFIG_SYSTEM=/dev/null

cases=0
CASE=""
LAST_OUTPUT=""
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    if [ -n "${2:-}" ]; then
        printf '%s\n' "$2" | sed 's/^/    /'
    fi
    printf '  --- resolve-prod-baseline.sh output ---\n%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Fixture repo: a linear history whose migration-free commits sit between the schema ones ---
#   C1 adds src/App/Migrations/..._Init.cs   (expand)
#   C2 adds src/App/Feature.cs               (no schema change)
#   C3 adds src/App/Migrations/..._Drop.cs   (contract)
#   C4 adds src/App/Other.cs                 (no schema change — so C3..C4 is a migration-free span
#                                             while C2..C4 is not: the difference between trusting a
#                                             lying API record and taking the wider span)
#   C5 moves the C3 migration into docs/     (a schema change git reports as a rename — #1041)
FIXTURE="$TMP_ROOT/repo"
mkdir -p "$FIXTURE"
git -C "$FIXTURE" init --quiet --initial-branch=main
git_commit() {
    git -C "$FIXTURE" add -A
    git -C "$FIXTURE" -c user.name=test -c user.email=test@test.invalid commit --quiet -m "$1"
    git -C "$FIXTURE" rev-parse HEAD
}
mkdir -p "$FIXTURE/src/App/Migrations"
echo 'readme' > "$FIXTURE/README.md"
git_commit 'C0: init' >/dev/null
echo 'expand' > "$FIXTURE/src/App/Migrations/20260101000000_Init.cs"
C1="$(git_commit 'C1: expand migration')"
echo 'feature' > "$FIXTURE/src/App/Feature.cs"
C2="$(git_commit 'C2: feature only')"
echo 'contract' > "$FIXTURE/src/App/Migrations/20260102000000_Drop.cs"
C3="$(git_commit 'C3: contract migration')"
echo 'other' > "$FIXTURE/src/App/Other.cs"
C4="$(git_commit 'C4: feature only')"
mkdir -p "$FIXTURE/docs"
git -C "$FIXTURE" mv src/App/Migrations/20260102000000_Drop.cs docs/20260102000000_Drop.cs
C5="$(git_commit 'C5: migration moved out')"
# A parentless commit: a baseline sharing no history with the candidate cannot be ordered against
# it, and an unorderable pair must fail closed instead of picking a span at random.
UNRELATED="$(git -C "$FIXTURE" -c user.name=test -c user.email=test@test.invalid \
    commit-tree "$(git -C "$FIXTURE" rev-parse 'HEAD^{tree}')" -m 'unrelated root')"
# What the box would pin for each of them — deploy.sh writes IMAGE_TAG=sha-<short> after a roll.
short_c1="$(git -C "$FIXTURE" rev-parse --short=7 "$C1")"
short_c2="$(git -C "$FIXTURE" rev-parse --short=7 "$C2")"
short_c3="$(git -C "$FIXTURE" rev-parse --short=7 "$C3")"
short_c4="$(git -C "$FIXTURE" rev-parse --short=7 "$C4")"

# --- Stubs: `gh` serves JSON fixtures, `ssh` plays the box ------------------------------------
# STUB_GH_FAIL       — every `gh api` call dies (API unusable → box fallback)
# STUB_DEPLOYMENTS   — JSON file served for the deployments list
# STUB_STATUSES_DIR  — dir of <deployment-id>.json files served for each statuses call
# STUB_SSH_FAIL      — the ssh transport dies (fallback must fail CLOSED)
# STUB_BOX_TAG       — what the box .env pins as IMAGE_TAG ('' = nothing pinned yet)
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
[ -z "${STUB_GH_FAIL:-}" ] || { echo 'stub: gh api failed' >&2; exit 1; }
url=""
for arg in "$@"; do
    case "$arg" in
        repos/*) url="$arg" ;;
    esac
done
case "$url" in
    */deployments/*/statuses*)
        id="${url#*/deployments/}"
        id="${id%%/*}"
        cat "$STUB_STATUSES_DIR/$id.json"
        ;;
    */deployments\?*)
        cat "$STUB_DEPLOYMENTS"
        ;;
    *)
        echo "stub gh: unexpected url '$url'" >&2
        exit 1
        ;;
esac
STUB
cat > "$BIN/ssh" <<'STUB'
#!/usr/bin/env bash
[ -z "${STUB_SSH_FAIL:-}" ] || { echo 'stub: ssh transport failed' >&2; exit 255; }
[ -z "${STUB_BOX_TAG:-}" ] || printf '%s\n' "$STUB_BOX_TAG"
exit 0
STUB
chmod +x "$BIN/gh" "$BIN/ssh"
PATH="$BIN:$PATH"
export PATH

deployments_json() {
    printf '%s' "$1" > "$TMP_ROOT/deployments.json"
}
statuses_json() {
    mkdir -p "$TMP_ROOT/statuses"
    printf '%s' "$2" > "$TMP_ROOT/statuses/$1.json"
}

# Neutralize the real $GITHUB_OUTPUT / $GITHUB_STEP_SUMMARY (both exist when CI runs this suite)
# with per-case scratch files, so the script under test never pollutes the job's own outputs.
run_resolve() {
    GH_OUT="$TMP_ROOT/github_output"
    : > "$GH_OUT"
    : > "$TMP_ROOT/step_summary"
    LAST_STATUS=0
    LAST_OUTPUT="$( (cd "$FIXTURE" && env \
        GITHUB_REPOSITORY='koniecdev/LotroKoniecDev' \
        GITHUB_OUTPUT="$GH_OUT" \
        GITHUB_STEP_SUMMARY="$TMP_ROOT/step_summary" \
        STUB_DEPLOYMENTS="$TMP_ROOT/deployments.json" \
        STUB_STATUSES_DIR="$TMP_ROOT/statuses" \
        "$@" "$RESOLVE_SH") 2>&1 )" || LAST_STATUS=$?
}

verdict() { grep -qx "$1" <<<"$LAST_OUTPUT"; }

# A stop that judged nothing: exit 2, no verdict, and the run page says so.
unjudged() {
    [ "$LAST_STATUS" -eq 2 ] || fail 'a baseline that nothing confirms must fail CLOSED' "got $LAST_STATUS"
    if grep -q '^mode=' <<<"$LAST_OUTPUT"; then fail 'a stop must give no verdict'; fi
    [ ! -s "$GH_OUT" ] || fail 'a stop must write no output'
    grep -qF 'the proof COULD NOT RUN' "$TMP_ROOT/step_summary" || fail 'the run page must say that the check could not run'
    grep -qF 'run this job again' "$TMP_ROOT/step_summary" || fail 'the run page must say what to do'
    grep -qF 'nothing was deployed to production' "$TMP_ROOT/step_summary" || fail 'the run page must say that only staging was deployed'
    grep -q '^::error::N-1 promotion gate: the proof COULD NOT RUN' <<<"$LAST_OUTPUT" || fail 'the run must show the stop as an error'
}

# --- Usage errors fail closed ------------------------------------------------------------------

CASE='no CANDIDATE_SHA'
run_resolve
[ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 without CANDIDATE_SHA' "got $LAST_STATUS"
pass 'a missing CANDIDATE_SHA is a usage error (exit 2)'

CASE='candidate outside history'
run_resolve CANDIDATE_SHA=0000000000000000000000000000000000000000
[ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 for a candidate sha not in history' "got $LAST_STATUS"
pass 'a candidate sha outside the checkout history is refused (exit 2)'

# --- The API leg -------------------------------------------------------------------------------

CASE='API happy path'
deployments_json "[{\"id\": 11, \"sha\": \"$C3\"}, {\"id\": 10, \"sha\": \"$C2\"}]"
statuses_json 11 '[{"state": "in_progress"}]'
statuses_json 10 '[{"state": "success"}, {"state": "in_progress"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c2"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
if grep -qF 'COULD NOT RUN' "$TMP_ROOT/step_summary"; then fail 'a gate that judged must not say that it could not'; fi
verdict 'mode=proof' || fail 'a span with a migration must demand the proof'
verdict "baseline=$C2" || fail "expected baseline=$C2 (the last SUCCESSFUL deployment, not the in-flight one)"
grep -qx 'mode=proof' "$GH_OUT" || fail 'mode was not written to GITHUB_OUTPUT'
grep -qx "baseline=$C2" "$GH_OUT" || fail 'baseline was not written to GITHUB_OUTPUT'
pass 'skips the in-flight record, picks the last success, demands the proof for a migration span'

CASE='the inactive trap'
# The LATEST status of the old success IS `inactive` (GitHub re-marks it when a newer deployment
# succeeds); only the full history still contains the `success`. A latest-status-only resolver
# would false-bootstrap here.
deployments_json "[{\"id\": 21, \"sha\": \"$C3\"}, {\"id\": 20, \"sha\": \"$C2\"}]"
statuses_json 21 '[{"state": "in_progress"}]'
statuses_json 20 '[{"state": "inactive"}, {"state": "success"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c2"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict "baseline=$C2" || fail 'a deployment whose success was re-marked inactive must still be the baseline'
verdict 'mode=proof' || fail 'the migration span must still demand the proof'
pass 'a success re-marked inactive still resolves (no false bootstrap on a mature environment)'

CASE='rolled-back run skipped'
deployments_json "[{\"id\": 31, \"sha\": \"$C2\"}, {\"id\": 30, \"sha\": \"$C1\"}]"
statuses_json 31 '[{"state": "failure"}, {"state": "in_progress"}]'
statuses_json 30 '[{"state": "inactive"}, {"state": "success"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c1"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict "baseline=$C1" || fail 'a deployment that never reached success must be skipped (the box was rolled back)'
pass 'a failed/rolled-back deployment is not the baseline — the one before it is'

CASE='no migrations in span'
deployments_json "[{\"id\": 40, \"sha\": \"$C1\"}]"
statuses_json 40 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C2" STUB_BOX_TAG="sha-$short_c1"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict 'mode=skip' || fail 'a migration-free span must skip the proof'
verdict "baseline=$C1" || fail 'the skip verdict should still name the baseline'
pass 'a migration-free promotion span skips the proof (fast path)'

CASE='a migration moved out of Migrations/'
deployments_json "[{\"id\": 45, \"sha\": \"$C4\"}]"
statuses_json 45 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C5" STUB_BOX_TAG="sha-$short_c4"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict 'mode=proof' || fail 'a migration that leaves Migrations/ is a schema change and must demand the proof'
pass 'a migration moved out of Migrations/ still demands the proof (the old path counts)'

CASE='re-promotion of the serving sha'
deployments_json "[{\"id\": 50, \"sha\": \"$C3\"}]"
statuses_json 50 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c3"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict 'mode=skip' || fail 'baseline == candidate must skip (empty span)'
pass 're-promoting the sha already serving is an empty span — skip'

CASE='bootstrap: no deployments, box pins nothing'
deployments_json '[]'
run_resolve CANDIDATE_SHA="$C3"
[ "$LAST_STATUS" -eq 0 ] || fail 'the first-ever prod deploy must NOT fail' "status $LAST_STATUS"
verdict 'mode=skip' || fail 'expected the bootstrap skip'
grep -q 'BOOTSTRAP' <<<"$LAST_OUTPUT" || fail 'the bootstrap skip must be loud'
pass 'an empty history plus a box pinning nothing is a loud bootstrap skip, never a failure'

CASE='no deployment record, but the box is serving'
# A stack rolled by hand on the box (runbook territory) leaves no record here. The empty history
# alone would bootstrap-skip a box that is very much serving, so the box gets asked first.
deployments_json '[]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c1"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected the box to answer' "status $LAST_STATUS"
verdict "baseline=$C1" || fail 'a box pinning a tag outranks an empty deployment history'
if grep -q 'BOOTSTRAP' <<<"$LAST_OUTPUT"; then fail 'a serving box must never read as bootstrap'; fi
pass 'an empty history with a serving box resolves from the box, not bootstrap'

CASE='bootstrap: no success yet, box pins nothing'
deployments_json "[{\"id\": 60, \"sha\": \"$C2\"}]"
statuses_json 60 '[{"state": "failure"}]'
run_resolve CANDIDATE_SHA="$C3"
[ "$LAST_STATUS" -eq 0 ] || fail 'a history with no success yet must NOT fail' "status $LAST_STATUS"
verdict 'mode=skip' || fail 'expected the bootstrap skip'
grep -q 'BOOTSTRAP' <<<"$LAST_OUTPUT" || fail 'the bootstrap skip must be loud'
pass 'deployments that never succeeded AND a box pinning nothing is still a bootstrap skip'

CASE='window without a success, but the box knows'
# The fail-open trap this routing closes: on a mature environment every superseded candidate lands
# as `error`, so a promotion pause longer than the API window (measured on this repo: 100 records ≈
# 25 days) leaves a page with no `success` at all — indistinguishable from an empty history to a
# resolver that reads one page. Skipping there waves through the exact batch the gate exists to
# stop, so a non-empty history without a success must resolve from the box instead.
deployments_json "[{\"id\": 61, \"sha\": \"$C3\"}]"
statuses_json 61 '[{"state": "error"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c1"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected the box to answer' "status $LAST_STATUS"
verdict "baseline=$C1" || fail 'a window without a success must resolve from the box, not bootstrap'
verdict 'mode=proof' || fail 'the migration span must demand the proof'
if grep -q 'BOOTSTRAP' <<<"$LAST_OUTPUT"; then fail 'a box that pins a tag must never read as bootstrap'; fi
pass 'a window listing only unsuccessful deployments resolves from the box (no false bootstrap)'

CASE='window without a success and no box either'
run_resolve CANDIDATE_SHA="$C3" STUB_SSH_FAIL=1
unjudged
pass 'a window without a success and a dead box fails closed (exit 2)'

CASE='malformed API body'
# `gh api` exits 0 on a body that is not the expected array (an object, a truncated page). That is
# an unusable API, not an empty history — it must route to the box, never to the bootstrap skip.
deployments_json '{"message": "Not Found"}'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c1"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected the box to answer' "status $LAST_STATUS"
verdict "baseline=$C1" || fail 'a malformed API body must fall back to the box'
pass 'a malformed API body falls back to the box instead of bootstrapping'

# --- The cross-check: the API record vs what the box actually serves ---------------------------
# A deployment record carries the sha of the workflow RUN, not of the artifact that was rolled, so
# it can name a commit the box never served. The box `.env` is the ground truth (deploy.sh pins it
# after every successful roll), so when the two disagree the resolver takes the OLDER commit — the
# wider span — and never the narrower one.

CASE='cross-check: box agrees'
deployments_json "[{\"id\": 80, \"sha\": \"$C2\"}]"
statuses_json 80 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c2"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict "baseline=$C2" || fail 'agreement must keep the API baseline'
grep -q 'agrees' <<<"$LAST_OUTPUT" || fail 'a successful cross-check should say so'
pass 'the box agreeing with the record keeps the baseline and logs the cross-check'

CASE='cross-check: the box serves an OLDER release than the record claims'
# The manual image_tag path: `sha-<older>` was rolled onto the box, but the deployment record — and
# its `success` — names the run's sha (C3). Trusting the record computes the span C3..C4, which is
# migration-free, and green-lights a batch whose C3 Drop migration the serving release (C2) cannot
# survive. Taking the older commit puts that migration back inside the span.
deployments_json "[{\"id\": 90, \"sha\": \"$C3\"}]"
statuses_json 90 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C4" STUB_BOX_TAG="sha-$short_c2"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict "baseline=$C2" || fail 'the older (box) commit must win — the wider span'
verdict 'mode=proof' || fail 'the widened span contains a migration and must demand the proof'
pass 'a record newer than the served artifact is widened to what the box actually serves'

CASE='cross-check: the record alone, the box pins nothing'
# Same inputs, box silent. The record names C3, the tip of main when its run started, and the span
# C3..C4 is migration-free. Trusting it would skip the proof of C3's migration (#1930).
run_resolve CANDIDATE_SHA="$C4"
unjudged
grep -qF 'the box pins no IMAGE_TAG, so nothing confirms the recorded baseline' <<<"$LAST_OUTPUT" || fail 'the stop must say why'
grep -qF '/opt/lotro/.env' <<<"$LAST_OUTPUT" || fail 'the stop must say where to put the line back'
pass 'a box that pins no tag stops the deploy instead of trusting the record'

CASE='cross-check: the box serves a NEWER commit than the record'
deployments_json "[{\"id\": 100, \"sha\": \"$C2\"}]"
statuses_json 100 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C4" STUB_BOX_TAG="sha-$short_c3"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean resolution' "status $LAST_STATUS"
verdict "baseline=$C2" || fail 'the older of the two must win regardless of which source it came from'
pass 'a box newer than the record still resolves to the older commit (wider span)'

CASE='cross-check: unorderable pair'
deployments_json "[{\"id\": 110, \"sha\": \"$C2\"}]"
statuses_json 110 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C4" STUB_BOX_TAG="sha-$UNRELATED"
[ "$LAST_STATUS" -eq 2 ] || fail 'two baselines with no ancestry must fail CLOSED' "got $LAST_STATUS"
pass 'a record and a box tag on unrelated histories fail closed (exit 2)'

CASE='cross-check: an unreadable box'
deployments_json "[{\"id\": 120, \"sha\": \"$C3\"}]"
statuses_json 120 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C4" STUB_SSH_FAIL=1
unjudged
grep -qF 'Run this job again when the box answers.' <<<"$LAST_OUTPUT" || fail 'the stop must say what to do'
pass 'a box that does not answer stops the deploy instead of trusting the record'

for box_tag in latest sha-deadbee v0.17.1 'sha-abc; rm x'; do
    CASE="cross-check: the box pins '${box_tag}'"
    deployments_json "[{\"id\": 121, \"sha\": \"$C3\"}]"
    statuses_json 121 '[{"state": "success"}]'
    run_resolve CANDIDATE_SHA="$C4" STUB_BOX_TAG="$box_tag"
    unjudged
    grep -qF 'the tag that the box pins names no commit' <<<"$LAST_OUTPUT" || fail 'the stop must say what is wrong'
    if grep -qF 'when the box answers' <<<"$LAST_OUTPUT"; then fail 'the box did answer, so a new run alone would not help'; fi
    pass 'a tag that names no commit stops the deploy and says what to fix'
done

# --- Only forward (ADR-0091 §3) -----------------------------------------------------------------

# A refusal: exit 1, no verdict, and the run page names both commits and the way to roll back.
refused() {
    [ "$LAST_STATUS" -eq 1 ] || fail 'a commit older than production must be refused' "got $LAST_STATUS"
    if grep -q '^mode=' <<<"$LAST_OUTPUT"; then fail 'a refusal must give no verdict'; fi
    grep -qF "REFUSED — production already runs $1, which is newer than the requested commit $2." "$TMP_ROOT/step_summary" || fail 'the run page must name both commits'
    grep -qF 'Nothing was deployed to production' "$TMP_ROOT/step_summary" || fail 'the run page must say that only staging was deployed'
    grep -qF 'start CD with image_tag' "$TMP_ROOT/step_summary" || fail 'the run page must say how to roll back'
    grep -q '^::error::N-1 promotion gate: REFUSED' <<<"$LAST_OUTPUT" || fail 'the run must show the refusal as an error'
    if grep -qF 'COULD NOT RUN' "$TMP_ROOT/step_summary"; then fail 'a refusal is no failed check'; fi
}

CASE='only forward: the box runs a newer commit'
# The record names the newer commit too: the usual case, a newer request went out first.
deployments_json "[{\"id\": 130, \"sha\": \"$C4\"}]"
statuses_json 130 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C2" STUB_BOX_TAG="sha-$short_c4"
refused "$C4" "$C2"
pass 'a request for a commit older than production is refused'

CASE='only forward: the box is newer, the record is not'
# A deploy whose monitoring step was red leaves the new release on the box and no success on record.
deployments_json "[{\"id\": 131, \"sha\": \"$C1\"}]"
statuses_json 131 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C2" STUB_BOX_TAG="sha-$short_c3"
refused "$C3" "$C2"
pass 'the box decides, not the record'

CASE='only forward: the record is newer, the box is not'
# The record names the tip of main when its run started. The box still runs an older commit.
deployments_json "[{\"id\": 132, \"sha\": \"$C4\"}]"
statuses_json 132 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C2" STUB_BOX_TAG="sha-$short_c1"
[ "$LAST_STATUS" -eq 0 ] || fail 'a commit newer than the box goes forward' "status $LAST_STATUS"
verdict "baseline=$C1" || fail 'the box commit is the baseline'
pass 'a record that names a newer commit refuses nothing'

CASE='only forward: the API is down'
run_resolve CANDIDATE_SHA="$C2" STUB_GH_FAIL=1 STUB_BOX_TAG="sha-$short_c4"
refused "$C4" "$C2"
pass 'the box alone is enough to refuse'

CASE='recorded sha outside history'
deployments_json '[{"id": 70, "sha": "1111111111111111111111111111111111111111"}]'
statuses_json 70 '[{"state": "success"}]'
run_resolve CANDIDATE_SHA="$C3" STUB_BOX_TAG="sha-$short_c2"
[ "$LAST_STATUS" -eq 2 ] || fail 'a baseline sha outside the checkout history must fail CLOSED' "got $LAST_STATUS"
pass 'a recorded baseline the checkout cannot see fails closed (exit 2)'

# --- The box fallback (API unusable) -----------------------------------------------------------

CASE='fallback: box tag resolves'
run_resolve CANDIDATE_SHA="$C3" STUB_GH_FAIL=1 STUB_BOX_TAG="sha-$short_c2"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected the box fallback to resolve' "status $LAST_STATUS"
verdict "baseline=$C2" || fail "expected the box-pinned sha-$short_c2 to resolve to $C2"
verdict 'mode=proof' || fail 'the migration span must demand the proof'
pass "a dead API falls back to the box IMAGE_TAG (sha-$short_c2 → baseline)"

CASE='fallback: nothing pinned and the API cannot confirm it'
# A silent box is strong evidence that nothing ever rolled (deploy.sh writes IMAGE_TAG last and only
# on success) — but not proof: a .env restored without the line looks identical while the containers
# keep serving. With the API unreadable nothing corroborates it, so this must NOT take the one
# fail-open verdict.
run_resolve CANDIDATE_SHA="$C3" STUB_GH_FAIL=1
[ "$LAST_STATUS" -eq 2 ] || fail 'an uncorroborated silent box must fail closed, not bootstrap' "got $LAST_STATUS"
if grep -q 'BOOTSTRAP' <<<"$LAST_OUTPUT"; then fail 'bootstrap needs the API to confirm the history is empty'; fi
pass 'a silent box with an unreadable API fails closed — bootstrap needs two agreeing signals'

CASE='fallback: unresolvable tag'
run_resolve CANDIDATE_SHA="$C3" STUB_GH_FAIL=1 STUB_BOX_TAG='sha-deadbee'
[ "$LAST_STATUS" -eq 2 ] || fail 'a box tag that is no commit must fail CLOSED' "got $LAST_STATUS"
pass 'a box tag that resolves to no commit fails closed (exit 2)'

CASE='fallback: a tag that is not sha-<short>'
# `main` resolves in the fixture repo, so only an explicit refusal keeps it from naming a commit.
for box_tag in 'main' 'sha-main' 'sha-12345'; do
    run_resolve CANDIDATE_SHA="$C3" STUB_GH_FAIL=1 STUB_BOX_TAG="$box_tag"
    [ "$LAST_STATUS" -eq 2 ] || fail "box tag '$box_tag' is not sha-<short> and must fail CLOSED" "got $LAST_STATUS"
    grep -q 'not a sha-<short> tag' <<<"$LAST_OUTPUT" || fail "expected the not-a-sha-tag message for '$box_tag'"
done
pass 'a box tag that is not sha- plus hex fails closed (exit 2), even when git could resolve it'

CASE='fallback: hostile tag'
run_resolve CANDIDATE_SHA="$C3" STUB_GH_FAIL=1 STUB_BOX_TAG='sha-abc; rm -rf /'
[ "$LAST_STATUS" -eq 2 ] || fail 'a tag outside [A-Za-z0-9._-] must be rejected' "got $LAST_STATUS"
pass 'a hostile box tag is rejected before it reaches git (exit 2)'

CASE='fallback: ssh dead too'
run_resolve CANDIDATE_SHA="$C3" STUB_GH_FAIL=1 STUB_SSH_FAIL=1
[ "$LAST_STATUS" -eq 2 ] || fail 'API dead + box unreadable must fail CLOSED, not wave the batch through' "got $LAST_STATUS"
pass 'both sources dead fails closed (exit 2) — the gate never guesses'

printf '\nAll %d resolve-prod-baseline case(s) passed.\n' "$cases"
