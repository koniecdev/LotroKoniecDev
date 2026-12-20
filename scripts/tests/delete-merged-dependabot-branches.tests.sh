#!/usr/bin/env bash
# Test suite for scripts/ci/delete-merged-dependabot-branches.sh (#1763), which deletes the branches
# of merged Dependabot pull requests.
#
# The script deletes branches on GitHub, and most of its endings happen only when something is off.
# So each case runs it with a STUB `gh` first on PATH, which answers from files the case writes, and
# checks which calls the script made, in which order, and what it reported. The stub answers a 404
# as the real gh 2.102 does: the JSON body on stdout, `gh: Not Found (HTTP 404)` on stderr, exit 1.
# The script is started directly, not through bash, so a missing executable bit fails here as it
# would in the workflow. pr-verify and CI run this with the other self-tests, all at the same time
# (#1622).

set -euo pipefail
export LC_ALL=C

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
SCRIPT="$SCRIPTS_DIR/ci/delete-merged-dependabot-branches.sh"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

REPO='koniecdev/LotroKoniecDev'
SHA_A='aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
SHA_B='bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
SHA_REAL='15d2b26b9953f0c7e8a1d4b6c2e9f0a3b5d7c8e1'
MERGED_AT='2026-12-15T17:49:13Z'
BRANCH='dependabot/docker_compose/postgres-18-alpine'
OTHER='dependabot/nuget/nuget-2a9fa21e3f'
LIST_CALL="gh api --paginate repos/$REPO/git/matching-refs/heads/dependabot/"

cases=0
CASE=""
LAST_STATUS=0
OUT="$TMP_ROOT/stdout"
ERR="$TMP_ROOT/stderr"
CALLS="$TMP_ROOT/calls"
SUMMARY="$TMP_ROOT/summary"
DATA="$TMP_ROOT/data"

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- stdout ---\n%s\n  --- stderr ---\n%s\n  --- calls ---\n%s\n  --- summary ---\n%s\n' \
        "$(cat "$OUT")" "$(cat "$ERR")" "$(cat "$CALLS" 2>/dev/null)" "$(cat "$SUMMARY" 2>/dev/null)" \
        | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Stub ---------------------------------------------------------------------------------------
# Each answer is a file under $STUB_DATA whose first line is its kind and the rest its body:
#   ok    — print the body, exit 0
#   404   — the real gh's 404
#   fail  — print the body on stderr, exit 1
# refs                 — the branch list
# pulls/<key>          — the pull requests of a branch
# ref/<key>.<n>        — the n-th read of a branch
# delete/<key>         — the delete of a branch (no file: it succeeds with no output)
# <key> is the branch name with every / written as __.
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
printf 'gh %s\n' "$*" >> "$STUB_CALLS"
key() { printf '%s' "${1//\//__}"; }
answer() {
    local kind body
    [ -f "$1" ] || { echo "stub gh: no answer in $1" >&2; exit 97; }
    kind="$(head -n 1 "$1")"
    body="$(tail -n +2 "$1")"
    case "$kind" in
        ok) printf '%s\n' "$body" ;;
        404)
            printf '%s\n' '{"message":"Not Found","documentation_url":"https://docs.github.com/rest","status":"404"}'
            echo 'gh: Not Found (HTTP 404)' >&2
            exit 1
            ;;
        fail) printf '%s\n' "$body" >&2; exit 1 ;;
        *) echo "stub gh: unknown answer kind '$kind' in $1" >&2; exit 98 ;;
    esac
}
if [ "$*" = "api --paginate repos/$STUB_REPO/git/matching-refs/heads/dependabot/" ]; then
    answer "$STUB_DATA/refs"
elif [ "$1 $2 $3 $4" = "api -X GET repos/$STUB_REPO/pulls" ]; then
    answer "$STUB_DATA/pulls/$(key "${8#head=*:}")"
elif [ "$1 $2 $3" = "api -X DELETE" ]; then
    file="$STUB_DATA/delete/$(key "${4#repos/"$STUB_REPO"/git/refs/heads/}")"
    if [ -f "$file" ]; then
        answer "$file"
    fi
elif [ "$1" = api ] && [ "$#" -eq 2 ] && [[ "$2" == "repos/$STUB_REPO/git/ref/heads/"* ]]; then
    name="$(key "${2#repos/"$STUB_REPO"/git/ref/heads/}")"
    counter="$STUB_DATA/ref/$name.count"
    n=$(( $(cat "$counter" 2>/dev/null || echo 0) + 1 ))
    echo "$n" > "$counter"
    answer "$STUB_DATA/ref/$name.$n"
else
    echo "stub gh: unexpected call '$*'" >&2
    exit 1
fi
STUB
chmod +x "$BIN/gh"

key() { printf '%s' "${1//\//__}"; }

reset_data() {
    rm -rf "$DATA"
    mkdir -p "$DATA/pulls" "$DATA/ref" "$DATA/delete"
}

# refs_answer <kind> <body>
refs_answer() {
    printf '%s\n%s\n' "$1" "$2" > "$DATA/refs"
}

# refs_of <branch>... — the list answer for these branches
refs_of() {
    local branch out='' sep=''
    for branch in "$@"; do
        out="$out$sep{\"ref\":\"refs/heads/$branch\",\"object\":{\"sha\":\"$SHA_A\",\"type\":\"commit\"}}"
        sep=','
    done
    printf '[%s]' "$out"
}

# pulls_answer <branch> <kind> <body>
pulls_answer() {
    printf '%s\n%s\n' "$2" "$3" > "$DATA/pulls/$(key "$1")"
}

# pr <number> <state> <login> <merged_at or null> <head sha>
pr() {
    local merged=null
    [ "$4" = null ] || merged="\"$4\""
    printf '{"number":%s,"state":"%s","user":{"login":"%s"},"merged_at":%s,"head":{"sha":"%s"}}' \
        "$1" "$2" "$3" "$merged" "$5"
}

# ref_answers <branch> <kind> <body> [<kind> <body>]... — the answers to its reads, in order
ref_answers() {
    local name n=0
    name="$(key "$1")"
    shift
    while [ "$#" -gt 0 ]; do
        n=$((n + 1))
        printf '%s\n%s\n' "$1" "$2" > "$DATA/ref/$name.$n"
        shift 2
    done
}

ref_of() {
    printf '{"ref":"refs/heads/%s","object":{"sha":"%s","type":"commit"}}' "$1" "$2"
}

# delete_answer <branch> <kind> <body>
delete_answer() {
    printf '%s\n%s\n' "$2" "$3" > "$DATA/delete/$(key "$1")"
}

pulls_call() {
    printf 'gh api -X GET repos/%s/pulls -f state=all -f head=koniecdev:%s -f sort=created -f direction=desc -f per_page=100' "$REPO" "$1"
}

ref_call() {
    printf 'gh api repos/%s/git/ref/heads/%s' "$REPO" "$1"
}

delete_call() {
    printf 'gh api -X DELETE repos/%s/git/refs/heads/%s' "$REPO" "$1"
}

# A merged Dependabot branch: one merged pull request #1750 at SHA_A.
merged_branch() {
    refs_answer ok "$(refs_of "$BRANCH")"
    pulls_answer "$BRANCH" ok "[$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A")]"
}

# Runs the script; `VAR=value` arguments win.
run_sweep() {
    : > "$CALLS"
    rm -f "$SUMMARY"
    LAST_STATUS=0
    env PATH="$BIN:$PATH" \
        STUB_CALLS="$CALLS" \
        STUB_DATA="$DATA" \
        STUB_REPO="$REPO" \
        GH_REPO="$REPO" \
        GITHUB_STEP_SUMMARY="$SUMMARY" \
        "$@" \
        "$SCRIPT" > "$OUT" 2> "$ERR" || LAST_STATUS=$?
}

expect_status() {
    [ "$LAST_STATUS" -eq "$1" ] || fail "expected exit $1, got $LAST_STATUS"
}

expect_calls() {
    local expected
    expected="$(printf '%s\n' "$@")"
    [ "$(cat "$CALLS")" = "$expected" ] || fail "expected the calls:
$expected"
}

expect_out() {
    grep -qxF -- "$1" "$OUT" || fail "expected the line: $1"
}

expect_summary() {
    grep -qxF -- "$1" "$SUMMARY" || fail "expected the summary line: $1"
}

expect_no_warning() {
    if grep -qF -- '::warning::' "$OUT"; then
        fail 'expected no warning'
    fi
}

# --- the branch goes ----------------------------------------------------------------------------

CASE='delete'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")" "$(delete_call "$BRANCH")" "$(ref_call "$BRANCH")"
expect_out "DELETED $BRANCH: #1750 was merged"
expect_summary '## Merged Dependabot branches'
expect_summary "- DELETED \`$BRANCH\`: #1750 was merged"
pass 'a merged Dependabot branch at its pull request head is deleted, and the read after it finds 404'

CASE='older pull requests'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok "[$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A"),$(pr 1286 closed 'dependabot[bot]' '2026-10-28T10:00:00Z' "$SHA_B")]"
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
run_sweep
expect_status 0
expect_out "DELETED $BRANCH: #1750 was merged"
pass 'only the newest pull request decides'

NUGET='dependabot/nuget/Microsoft.OpenApi-2.0.1'
CASE='upper-case name with dots, commit id with digits'
reset_data
refs_answer ok "$(refs_of "$NUGET")"
pulls_answer "$NUGET" ok "[$(pr 1800 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_REAL")]"
ref_answers "$NUGET" ok "$(ref_of "$NUGET" "$SHA_REAL")" 404 ''
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$NUGET")" "$(ref_call "$NUGET")" "$(delete_call "$NUGET")" "$(ref_call "$NUGET")"
expect_out "DELETED $NUGET: #1800 was merged"
pass 'a branch name with upper-case letters and dots, at a commit id with digits, is deleted'

CASE='no summary file'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
run_sweep GITHUB_STEP_SUMMARY=
expect_status 0
expect_out "DELETED $BRANCH: #1750 was merged"
[ ! -e "$SUMMARY" ] || fail 'no summary file must be written without GITHUB_STEP_SUMMARY'
pass 'outside a workflow it writes no summary'

CASE='one array per page'
reset_data
refs_answer ok "$(refs_of "$BRANCH")$(refs_of "$OTHER")"
pulls_answer "$BRANCH" ok "[$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A")]"
pulls_answer "$OTHER" ok "[$(pr 1704 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_B")]"
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
ref_answers "$OTHER" ok "$(ref_of "$OTHER" "$SHA_B")" 404 ''
run_sweep
expect_status 0
expect_out "DELETED $BRANCH: #1750 was merged"
expect_out "DELETED $OTHER: #1704 was merged"
pass 'a list answer of one array per page is read whole'

# --- the branch was already gone ----------------------------------------------------------------

CASE='gone before the delete'
reset_data
merged_branch
ref_answers "$BRANCH" 404 ''
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")"
expect_out "GONE $BRANCH: #1750 was merged, and the branch was already deleted"
expect_summary "- GONE \`$BRANCH\`: #1750 was merged, and the branch was already deleted"
expect_no_warning
pass 'a branch Dependabot deleted after the list is not deleted again'

CASE='delete fails, branch gone'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
delete_answer "$BRANCH" fail 'gh: Reference does not exist (HTTP 422)'
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")" "$(delete_call "$BRANCH")" "$(ref_call "$BRANCH")"
expect_out "GONE $BRANCH: #1750 was merged, and the branch was deleted before this run could"
expect_no_warning
pass 'a failed delete of a branch someone else deleted first is green'

# --- the branch stays, green --------------------------------------------------------------------

CASE='open pull request'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok "[$(pr 1770 open 'dependabot[bot]' null "$SHA_B"),$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A")]"
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
expect_out "KEPT $BRANCH: a pull request is open on it: #1770"
expect_summary "- KEPT \`$BRANCH\`: a pull request is open on it: #1770"
expect_no_warning
pass 'a branch with an open pull request stays'

# GitHub allows a second pull request from one branch to another base, so an open one can be older
# than a merged one. The read answers are there so that a script which goes on would delete it.
CASE='older pull request open'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok "[$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A"),$(pr 1700 open 'dependabot[bot]' null "$SHA_B"),$(pr 1690 open 'dependabot[bot]' null "$SHA_B")]"
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
expect_out "KEPT $BRANCH: a pull request is open on it: #1700, #1690"
expect_no_warning
pass 'any open pull request keeps the branch, not only the newest one'

CASE='no branch'
reset_data
refs_answer ok '[]'
run_sweep
expect_status 0
expect_calls "$LIST_CALL"
expect_out 'No Dependabot branch is left.'
expect_summary '- No Dependabot branch is left.'
pass 'with no Dependabot branch the run is green'

# --- the branch stays, with a warning -----------------------------------------------------------

CASE='no pull request'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok '[]'
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
expect_out "::warning::KEPT $BRANCH: no pull request ever used it"
pass 'a branch no pull request used stays, with a warning'

CASE='another author'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok "[$(pr 1771 closed 'koniecdev' "$MERGED_AT" "$SHA_A"),$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A")]"
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
expect_out "::warning::KEPT $BRANCH: its newest pull request #1771 was opened by koniecdev, not Dependabot"
pass 'a branch whose newest pull request someone else opened stays, with a warning'

CASE='closed without a merge'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok "[$(pr 642 closed 'dependabot[bot]' null "$SHA_A")]"
run_sweep
expect_status 0
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
expect_out "::warning::KEPT $BRANCH: its newest pull request #642 was closed without a merge"
expect_summary "- KEPT \`$BRANCH\`: its newest pull request #642 was closed without a merge"
pass 'a branch whose newest pull request was closed without a merge stays, with a warning'

# --- the branch fails the run -------------------------------------------------------------------

CASE='branch moved'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_B")"
run_sweep
expect_status 1
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")"
expect_out "::error::FAIL $BRANCH: #1750 was merged at aaaaaaaaaa, but the branch now points at bbbbbbbbbb; check it by hand"
expect_summary "- FAIL \`$BRANCH\`: #1750 was merged at aaaaaaaaaa, but the branch now points at bbbbbbbbbb; check it by hand"
pass 'a merged branch that points at another commit is not deleted, and fails the run'

for answer in 'fail|gh: Server Error (HTTP 502)' 'fail|error connecting to api.github.com' \
              'ok|not json' 'ok|[]' 'ok|{"ref":"x","object":{"sha":"short"}}' 'ok|{"ref":"x","object":"text"}' \
              "ok|$(ref_of "$BRANCH" "$SHA_A") not json"; do
    CASE="read fails: '${answer#*|}'"
    reset_data
    merged_branch
    ref_answers "$BRANCH" "${answer%%|*}" "${answer#*|}"
    run_sweep
    expect_status 1
    expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")"
    expect_out "::error::FAIL $BRANCH: could not read the branch"
    pass 'a read of the branch that is neither its commit nor a 404 fails it, with no delete'
done

CASE='delete fails, branch still there'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" ok "$(ref_of "$BRANCH" "$SHA_A")"
delete_answer "$BRANCH" fail 'gh: Resource not accessible by integration (HTTP 403)'
run_sweep
expect_status 1
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")" "$(delete_call "$BRANCH")" "$(ref_call "$BRANCH")"
expect_out "::error::FAIL $BRANCH: the delete failed, and the branch is still there"
expect_out 'gh: Resource not accessible by integration (HTTP 403)'
pass "a refused delete fails the run and shows GitHub's answer"

CASE='delete OK, branch still there'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" ok "$(ref_of "$BRANCH" "$SHA_A")"
run_sweep
expect_status 1
expect_out "::error::FAIL $BRANCH: the delete answered OK, but the branch is still there"
pass 'a delete that answers OK but leaves the branch fails the run'

CASE='read after the delete fails'
reset_data
merged_branch
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" fail 'gh: Server Error (HTTP 502)'
run_sweep
expect_status 1
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(ref_call "$BRANCH")" "$(delete_call "$BRANCH")" "$(ref_call "$BRANCH")"
expect_out "::error::FAIL $BRANCH: could not read the branch after the delete"
pass 'a delete that cannot be checked fails the run'

CASE='pull requests fail'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" fail 'gh: Server Error (HTTP 502)'
run_sweep
expect_status 1
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
expect_out "::error::FAIL $BRANCH: could not read its pull requests"
expect_out 'gh: Server Error (HTTP 502)'
pass 'a failed read of the pull requests fails the branch, with no read of the branch'

for body in '{"message":"x"}' 'not json' '"text"'; do
    CASE="pull requests not a list: '$body'"
    reset_data
    refs_answer ok "$(refs_of "$BRANCH")"
    pulls_answer "$BRANCH" ok "$body"
    run_sweep
    expect_status 1
    expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
    expect_out "::error::FAIL $BRANCH: the list of its pull requests is not a JSON array"
    pass 'an answer that is not a list fails the branch'
done

CASE='pull request list holds a non-object'
reset_data
refs_answer ok "$(refs_of "$BRANCH")"
pulls_answer "$BRANCH" ok '["text"]'
run_sweep
expect_status 1
expect_out "::error::FAIL $BRANCH: the list of its pull requests could not be read"
pass 'a list item that is not a pull request fails the branch'

for newest in "{\"number\":1750,\"state\":\"closed\",\"user\":null,\"merged_at\":\"$MERGED_AT\",\"head\":{\"sha\":\"$SHA_A\"}}" \
              "{\"number\":1750,\"state\":\"closed\",\"user\":{\"login\":\"dependabot[bot]\"},\"merged_at\":\"$MERGED_AT\",\"head\":null}" \
              "{\"state\":\"closed\",\"user\":{\"login\":\"dependabot[bot]\"},\"merged_at\":\"$MERGED_AT\",\"head\":{\"sha\":\"$SHA_A\"}}" \
              "{\"number\":1750,\"state\":\"closed\",\"user\":{\"login\":\"\"},\"merged_at\":null,\"head\":{\"sha\":\"$SHA_A\"}}" \
              "{\"number\":1750,\"state\":\"closed\",\"user\":\"dependabot[bot]\",\"merged_at\":\"$MERGED_AT\",\"head\":{\"sha\":\"$SHA_A\"}}"; do
    CASE="newest pull request incomplete: $newest"
    reset_data
    refs_answer ok "$(refs_of "$BRANCH")"
    pulls_answer "$BRANCH" ok "[$newest]"
    run_sweep
    expect_status 1
    expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
    expect_out "::error::FAIL $BRANCH: its newest pull request has no number, author or head commit in the answer"
    pass 'a newest pull request with a missing field fails the branch, never a green skip'
done

# The read answers 404, so a script that went on would report GONE and exit 0.
for newest in "{\"number\":1750,\"state\":\"closed\",\"user\":{\"login\":\"dependabot[bot]\"},\"merged_at\":\"$MERGED_AT\",\"head\":{\"sha\":\"short\"}}" \
              "{\"number\":\"x\",\"state\":\"closed\",\"user\":{\"login\":\"dependabot[bot]\"},\"merged_at\":\"$MERGED_AT\",\"head\":{\"sha\":\"$SHA_A\"}}"; do
    CASE="newest pull request malformed: $newest"
    reset_data
    refs_answer ok "$(refs_of "$BRANCH")"
    pulls_answer "$BRANCH" ok "[$newest]"
    ref_answers "$BRANCH" 404 ''
    run_sweep
    expect_status 1
    expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")"
    expect_out "::error::FAIL $BRANCH: its newest pull request has no number, author or head commit in the answer"
    pass 'a head commit that is not 40 hex characters, or a number that is not digits, fails the branch'
done

for name in 'dependabot/x y' 'dependabot/a?b' 'dependabot/' 'feature/x'; do
    CASE="odd name: '$name'"
    reset_data
    refs_answer ok "[{\"ref\":\"refs/heads/$name\",\"object\":{\"sha\":\"$SHA_A\"}}]"
    run_sweep
    expect_status 1
    expect_calls "$LIST_CALL"
    expect_out "::error::FAIL $name: the name has a character this script does not accept; check it by hand"
    pass 'a name outside dependabot/ or with an odd character fails, with no call for it'
done

# The line under a FAIL is GitHub's answer for that branch, so an odd name, which makes no call,
# must not show the answer left over from the branch before it.
ODD='dependabot/nuget/x(y)'
CASE='odd name after a deleted branch'
reset_data
refs_answer ok "$(refs_of "$BRANCH" "$ODD")"
pulls_answer "$BRANCH" ok "[$(pr 1750 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_A")]"
ref_answers "$BRANCH" ok "$(ref_of "$BRANCH" "$SHA_A")" 404 ''
run_sweep
expect_status 1
expect_out "DELETED $BRANCH: #1750 was merged"
expect_out "::error::FAIL $ODD: the name has a character this script does not accept; check it by hand"
if grep -qF -- 'HTTP 404' "$OUT"; then
    fail 'the 404 of the read after the delete must not show under the odd name'
fi
pass 'no GitHub answer of the branch before shows under an odd name'

CASE='odd name after a failed branch'
reset_data
refs_answer ok "$(refs_of "$BRANCH" "$ODD")"
pulls_answer "$BRANCH" fail 'gh: Server Error (HTTP 502)'
run_sweep
expect_status 1
[ "$(grep -cF -- 'gh: Server Error (HTTP 502)' "$OUT")" -eq 1 ] \
    || fail "expected GitHub's answer once, under the branch it belongs to"
pass "GitHub's answer shows once, under its own branch"

CASE='two branches, one fails'
reset_data
refs_answer ok "$(refs_of "$BRANCH" "$OTHER")"
pulls_answer "$BRANCH" fail 'gh: Server Error (HTTP 502)'
pulls_answer "$OTHER" ok "[$(pr 1704 closed 'dependabot[bot]' "$MERGED_AT" "$SHA_B")]"
ref_answers "$OTHER" ok "$(ref_of "$OTHER" "$SHA_B")" 404 ''
run_sweep
expect_status 1
expect_calls "$LIST_CALL" "$(pulls_call "$BRANCH")" "$(pulls_call "$OTHER")" "$(ref_call "$OTHER")" "$(delete_call "$OTHER")" "$(ref_call "$OTHER")"
expect_out "::error::FAIL $BRANCH: could not read its pull requests"
expect_out "DELETED $OTHER: #1704 was merged"
pass 'a failed branch does not stop the others, and the run fails at the end'

# --- the list fails -----------------------------------------------------------------------------

CASE='list fails'
reset_data
refs_answer fail 'gh: Server Error (HTTP 502)'
run_sweep
expect_status 1
expect_calls "$LIST_CALL"
expect_out '::error::Could not list the Dependabot branches.'
expect_out 'gh: Server Error (HTTP 502)'
expect_summary '- FAIL: could not list the Dependabot branches'
pass 'a failed list fails the run'

for body in '{"message":"x"}' 'not json' '' ' ' '[] {}' 'null' '{"page":{"ref":"refs/heads/dependabot/x"}}'; do
    CASE="list not an array: '$body'"
    reset_data
    refs_answer ok "$body"
    run_sweep
    expect_status 1
    expect_calls "$LIST_CALL"
    expect_out '::error::The list of the Dependabot branches is not a JSON array.'
    expect_summary '- FAIL: the list of the Dependabot branches is not a JSON array'
    pass 'a list answer that is not a JSON array, or empty, fails the run'
done

# --- usage --------------------------------------------------------------------------------------

for repo in '' 'koniecdev' 'koniecdev/LotroKoniecDev/x' 'koniec dev/x'; do
    CASE="GH_REPO '$repo'"
    reset_data
    run_sweep GH_REPO="$repo"
    expect_status 2
    [ ! -s "$CALLS" ] || fail 'a usage error must not call gh'
    grep -qF -- '::error::delete-merged-dependabot-branches.sh: GH_REPO' "$ERR" || fail 'expected the usage reason'
    pass 'an empty or malformed GH_REPO is a usage error (exit 2), before any call'
done

CASE='GH_REPO unset'
reset_data
: > "$CALLS"
rm -f "$SUMMARY"
LAST_STATUS=0
env -u GH_REPO PATH="$BIN:$PATH" STUB_CALLS="$CALLS" STUB_DATA="$DATA" STUB_REPO="$REPO" \
    GITHUB_STEP_SUMMARY="$SUMMARY" "$SCRIPT" > "$OUT" 2> "$ERR" || LAST_STATUS=$?
expect_status 2
[ ! -s "$CALLS" ] || fail 'a usage error must not call gh'
grep -qxF -- '::error::delete-merged-dependabot-branches.sh: GH_REPO is not set.' "$ERR" \
    || fail 'expected the reason: GH_REPO is not set'
pass 'an unset GH_REPO is a usage error (exit 2) with its own reason, before any call'

printf '\nAll %d delete-merged-dependabot-branches case(s) passed.\n' "$cases"
