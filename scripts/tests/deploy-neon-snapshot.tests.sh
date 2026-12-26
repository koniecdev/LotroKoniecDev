#!/usr/bin/env bash
# Test suite for the step of deploy.yml that makes the database snapshot before the migration
# (MIGR-04, #1910). It runs the real step with a stub `curl` that plays the Neon API on a JSON file.
#
# What matters most: a re-run of a deploy finds the migration already done. If it replaced the
# snapshot, no copy from before the migration would be left.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail
export LC_ALL=C

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
REPO_ROOT="$(CDPATH='' cd -- "$(dirname "$0")/../.." && pwd)"
WORKFLOW="$REPO_ROOT/.github/workflows/deploy.yml"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT
export BRANCHES="$TMP_ROOT/branches.json"
SUMMARY="$TMP_ROOT/summary.md"

cases=0
CASE=''
LAST_OUTPUT=''
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n  --- branches ---\n%s\n  --- output (exit %s) ---\n%s\n' \
        "$CASE" "$1" "$(cat "$BRANCHES")" "$LAST_STATUS" "$LAST_OUTPUT"
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# The API: list, create and delete. STUB_LIST_FAIL: the list call fails.
mkdir "$TMP_ROOT/bin"
cat > "$TMP_ROOT/bin/curl" << 'STUB'
#!/usr/bin/env bash
set -euo pipefail
method=GET data='' url=''
while [ $# -gt 0 ]; do
    case "$1" in
        -X) method="$2"; shift 2 ;;
        -d) data="$2"; shift 2 ;;
        -H | -o | --max-time) shift 2 ;;
        -*) shift ;;
        *) url="$1"; shift ;;
    esac
done
change() { jq "$@" "$BRANCHES" > "$BRANCHES.new" && mv "$BRANCHES.new" "$BRANCHES"; }
case "$method" in
    GET) [ -z "${STUB_LIST_FAIL:-}" ] || exit 22; cat "$BRANCHES" ;;
    DELETE) change --arg id "${url##*/}" '.branches |= map(select(.id != $id))' ;;
    POST)
        change --arg name "$(jq -r '.branch.name' <<< "$data")" '.branches += [{id: "br-new", name: $name}]'
        echo '{"branch": {"id": "br-new"}}'
        ;;
esac
STUB
chmod +x "$TMP_ROOT/bin/curl"

step="$(awk '
    /^      - name: / { in_step = ($0 == "      - name: Publish the pre-migration restore point (Neon snapshot)"); in_run = 0; next }
    in_step && /^        run: \|$/ { in_run = 1; next }
    in_step && in_run { sub(/^          /, ""); print }
' "$WORKFLOW")"

# Usage: run_step <id=name of a branch>…
run_step() {
    local branch
    echo '{"branches": [{"id": "br-main", "name": "main"}]}' > "$BRANCHES"
    for branch in "$@"; do
        jq --arg id "${branch%%=*}" --arg name "${branch#*=}" '.branches += [{id: $id, name: $name}]' "$BRANCHES" > "$BRANCHES.new"
        mv "$BRANCHES.new" "$BRANCHES"
    done
    : > "$SUMMARY"
    LAST_STATUS=0
    LAST_OUTPUT="$(cd "$REPO_ROOT" && PATH="$TMP_ROOT/bin:$PATH" SHORT_SHA=abc1234 NEON_API_KEY="${KEY-key}" NEON_PROJECT_ID=project \
        GITHUB_STEP_SUMMARY="$SUMMARY" bash -c "$step" 2>&1)" || LAST_STATUS=$?
    [ "$LAST_STATUS" -eq 0 ] || fail 'the step is red, and the snapshot must never stop a deploy'
}
ids() { jq -r '[.branches[].id] | join(" ")' "$BRANCHES"; }
expect_ids() { [ "$(ids)" = "$1" ] || fail "the project has other branches than $1"; }
summary_has() { grep -qF -- "$1" "$SUMMARY" || fail "the summary does not say \"$1\": $(cat "$SUMMARY")"; }

CASE='the first run of a commit'
[ -n "$step" ] || fail 'deploy.yml has no step "Publish the pre-migration restore point (Neon snapshot)" with a run block'
run_step 'br-old=migr04-pre-0000000-20261201T000000Z'
expect_ids 'br-main br-new'
summary_has 'migr04-pre-abc1234-'
pass 'replaces the snapshot of the last deploy'

CASE='a re-run of the same commit'
run_step 'br-first=migr04-pre-abc1234-20261226T100000Z'
expect_ids 'br-main br-first'
# shellcheck disable=SC2016 # the backquotes are Markdown
summary_has '`migr04-pre-abc1234-20261226T100000Z` (`br-first`), kept from an earlier run of this commit'
pass 'keeps the snapshot from before the migration'

CASE='a re-run with more than one snapshot'
run_step 'br-second=migr04-pre-abc1234-20261226T110000Z' 'br-first=migr04-pre-abc1234-20261226T100000Z' \
    'br-old=migr04-pre-0000000-20261201T000000Z'
expect_ids 'br-main br-first'
pass 'keeps only the first one of this commit'

CASE='a list that cannot be read'
STUB_LIST_FAIL=1 run_step 'br-first=migr04-pre-abc1234-20261226T100000Z'
expect_ids 'br-main br-first br-new'
pass 'deletes nothing and still makes a snapshot'

CASE='no key'
KEY='' run_step 'br-old=migr04-pre-0000000-20261201T000000Z'
expect_ids 'br-main br-old'
summary_has 'skipped (not configured)'
pass 'changes nothing'

printf '\n%d assertions passed.\n' "$cases"
