#!/usr/bin/env bash
# Test suite for scripts/release-changes.sh (#1440): the change list and the proposed number that
# scripts/release.sh shows. The files a PR changed decide whether it counts for the number.
#
# Each case builds a small fixture repo with tags, and a stub `gh` serves the pull request of each
# commit and the closing issues of each pull request from JSON files. The stub runs the script's own
# --jq expressions through the real jq, so a wrong expression fails here, not on GitHub.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).
set -euo pipefail

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
RELEASE_CHANGES_SH="$SCRIPTS_DIR/release-changes.sh"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

for var in $(git rev-parse --local-env-vars); do
    unset "$var"
done
# maintenance.auto = false: a commit's background maintenance would hold a lock file in .git (#1631).
printf '[maintenance]\n\tauto = false\n' > "$TMP_ROOT/gitconfig"
export GIT_CONFIG_GLOBAL="$TMP_ROOT/gitconfig" GIT_CONFIG_SYSTEM=/dev/null
export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@test.invalid
export GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@test.invalid

command -v jq >/dev/null || { echo 'release-changes.tests.sh needs jq' >&2; exit 2; }

REPO='koniecdev/LotroKoniecDev'
cases=0
CASE=""
LAST_OUTPUT=""
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- release-changes.sh output ---\n%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    if [ -f "$OUT/changes.md" ]; then
        printf '  --- changes.md ---\n' && sed 's/^/    /' "$OUT/changes.md"
    fi
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Stub gh ------------------------------------------------------------------------------------
#   $STUB/pulls/<sha>.json       the commits/<sha>/pulls answer (default: no pull request)
#   $STUB/graphql/<pr>.json      the closing issues of pull request <pr>
#   $STUB/graphql/<pr>.fail      graphql for <pr> exits 1 with a raw error body: "always", or the
#                                number of calls that fail before it works
#   $STUB/rest.fail              every REST call fails
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[ "${1-}" = api ] || { echo "stub gh: unexpected '$*'" >&2; exit 1; }
shift
path="$1"
shift
jq_expr=""
number=""
while [ "$#" -gt 0 ]; do
    case "$1" in
        --jq) jq_expr="$2"; shift 2 ;;
        -F) case "$2" in number=*) number="${2#number=}" ;; esac; shift 2 ;;
        -f) shift 2 ;;
        *) echo "stub gh: unexpected argument '$1'" >&2; exit 1 ;;
    esac
done
case "$path" in
    graphql)
        fail_file="$STUB/graphql/${number}.fail"
        if [ -f "$fail_file" ]; then
            left="$(cat "$fail_file")"
            if [ "$left" = always ] || [ "$left" -gt 0 ]; then
                [ "$left" = always ] || echo $((left - 1)) > "$fail_file"
                echo '{"data":{"repository":{"pullRequest":{"closingIssuesReferences":{"nodes":[null]}}}},"errors":[{"type":"FORBIDDEN","message":"Resource not accessible by integration"}]}'
                echo 'gh: Resource not accessible by integration' >&2
                exit 1
            fi
        fi
        json="$(cat "$STUB/graphql/${number}.json" 2>/dev/null || echo '{"data":{"repository":{"pullRequest":{"closingIssuesReferences":{"nodes":[]}}}}}')"
        ;;
    repos/*/commits/*/pulls)
        [ ! -f "$STUB/rest.fail" ] || { echo 'gh: HTTP 502' >&2; exit 1; }
        sha="${path#*/commits/}"
        sha="${sha%/pulls}"
        json="$(cat "$STUB/pulls/${sha}.json" 2>/dev/null || echo '[]')"
        ;;
    *) echo "stub gh: unexpected path '$path'" >&2; exit 1 ;;
esac
if [ -n "$jq_expr" ]; then
    jq -r "$jq_expr" <<< "$json"
else
    printf '%s\n' "$json"
fi
STUB
chmod +x "$BIN/gh"
export PATH="$BIN:$PATH"

# --- Fixture helpers ----------------------------------------------------------------------------
new_case() {
    CASE="$1"
    FIXTURE="$TMP_ROOT/repo-$cases"
    STUB="$TMP_ROOT/stub-$cases"
    OUT="$TMP_ROOT/out-$cases"
    rm -rf "$FIXTURE" "$STUB" "$OUT"
    mkdir -p "$FIXTURE" "$STUB/pulls" "$STUB/graphql"
    git -C "$FIXTURE" init --quiet --initial-branch=main
    commit_file 'C0: init' >/dev/null
    export STUB
}

# commit_file <message> [file]... — a commit that changes the files (default: a server file).
SERVER_FILE='src/Frontend/log.txt'
commit_file() {
    local file message="$1"
    shift
    [ "$#" -gt 0 ] || set -- "$SERVER_FILE"
    for file in "$@"; do
        mkdir -p "$(dirname "$FIXTURE/$file")"
        printf '%s\n' "$message" >> "$FIXTURE/$file"
    done
    set -- "$message"
    git -C "$FIXTURE" add -A
    git -C "$FIXTURE" commit --quiet -m "$1"
    git -C "$FIXTURE" rev-parse HEAD
}

tag() {
    git -C "$FIXTURE" tag -a "$1" -m "$1" "${2:-HEAD}"
}

# pr <commit sha> <pr number> <pr title>
pr() {
    jq -n --arg sha "$1" --argjson number "$2" --arg title "$3" \
        '[{number: $number, title: $title, merged_at: "2026-11-20T10:00:00Z", merge_commit_sha: $sha}]' \
        > "$STUB/pulls/$1.json"
}

# issue <number> <title> <labels, comma-separated> <body> [repository]
issue() {
    jq -n --argjson number "$1" --arg title "$2" --arg labels "$3" --arg body "$4" \
        --arg repo "${5:-$REPO}" \
        '{number: $number, title: $title, body: $body, repository: {nameWithOwner: $repo},
          labels: {nodes: ($labels | split(",") | map(select(. != "")) | map({name: .}))}}'
}

# closes <pr number> <issue json>...
closes() {
    local pr_number="$1"
    shift
    printf '%s\n' "$@" | jq -s '{data: {repository: {pullRequest: {closingIssuesReferences: {nodes: .}}}}}' \
        > "$STUB/graphql/${pr_number}.json"
}

run_changes() {
    LAST_STATUS=0
    LAST_OUTPUT="$( (cd "$FIXTURE" && env GITHUB_REPOSITORY="$REPO" "$RELEASE_CHANGES_SH" "$@") 2>&1 )" \
        || LAST_STATUS=$?
}

has() { grep -qxF -- "$1" <<< "$LAST_OUTPUT"; }
changes_has() { grep -qF -- "$1" "$OUT/changes.md"; }
input_has() { grep -qF -- "$1" "$OUT/notes-input.md"; }
# expect_usage <argument>... — the call must print the usage, exit 2 and write nothing.
expect_usage() {
    run_changes "$@"
    [ "$LAST_STATUS" -eq 2 ] || fail "bad arguments ($*) must exit 2, got $LAST_STATUS"
    has 'usage: release-changes.sh --out-dir <dir> <commit>' || fail "bad arguments ($*) must print the usage"
    [ ! -e "$OUT" ] || fail "bad arguments ($*) must write nothing"
}

BODY_FEATURE=$'## Problem\n\nTranslators cannot see who changed a row.\n\n## Why\n\nNothing stores it.\n\n## Fix\n\nThe editor shows the last author.\n\n## What you get\n\n- A line with a name under the row.\n\n## Tasks\n\n- [ ] do it'

# --- Cases --------------------------------------------------------------------------------------

new_case 'features only'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 101 'Translators cannot see who changed a row'
closes 101 "$(issue 11 'Translators cannot see who changed a row' 'type-feature,priority-medium' "$BODY_FEATURE")"
run_changes --out-dir "$OUT" HEAD
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
has 'bump=minor' || fail 'a server feature must propose the next minor'
has 'version=v0.3.0' || fail 'v0.2.1 plus a feature must be v0.3.0'
has 'base_tag=v0.2.1' || fail 'the base must be the newest tag'
has 'features=1' || fail 'one feature PR expected'
grep -qxF 'bump=minor' "$OUT/proposal" || fail 'the proposal file must hold the same lines'
changes_has '### Features' || fail 'the Features group is missing'
changes_has '- #101 Translators cannot see who changed a row (closes #11)' || fail 'the PR line is missing'
input_has 'Closes #11 (type-feature): Translators cannot see who changed a row' || fail 'the notes input must name the issue and its type'
input_has 'Translators cannot see who changed a row.' || fail 'the notes input must carry the Problem section'
input_has 'The editor shows the last author.' || fail 'the notes input must carry the Fix section'
input_has '- A line with a name under the row.' || fail 'the notes input must carry the What you get section'
[ "$(grep -A 1 -xF 'Problem:' "$OUT/notes-input.md" | tail -n 1)" = 'Translators cannot see who changed a row.' ] \
    || fail 'a section must come without the blank lines around it'
[ "$(grep -c '^### ' "$OUT/changes.md")" -eq 1 ] || fail 'a group with no change must not be printed'
if input_has 'Nothing stores it.' || input_has '- [ ] do it'; then
    fail 'the other sections must stay out of the notes input'
fi
pass 'a server feature proposes the next minor and lists the PR with what changed'

new_case 'fixes only'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 102 'The export drops the last row'
closes 102 "$(issue 12 'The export drops the last row' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
has 'bump=patch' || fail 'a server bug must propose the next patch'
has 'version=v0.2.2' || fail 'v0.2.1 plus a fix must be v0.2.2'
changes_has '### Fixes' || fail 'the Fixes group is missing'
pass 'a server fix proposes the next patch'

new_case 'features and fixes'
tag v0.2.1
c1="$(commit_file 'C1')"
c2="$(commit_file 'C2')"
pr "$c1" 103 'A bug'
closes 103 "$(issue 13 'A bug' 'type-bug' '')"
pr "$c2" 104 'A feature'
closes 104 "$(issue 14 'A feature' 'type-feature' '')"
run_changes --out-dir "$OUT" HEAD
has 'bump=minor' || fail 'a feature next to a fix must propose the minor'
has 'version=v0.3.0' || fail 'expected v0.3.0'
has 'features=1' || fail 'the feature PR must be counted'
has 'fixes=1' || fail 'the fix PR must be counted'
pass 'a feature next to a fix proposes the minor'

new_case 'neither'
tag v0.2.1
c1="$(commit_file 'C1')"
c2="$(commit_file 'C2')"
c3="$(commit_file 'C3')"
c4="$(commit_file 'C4')"
pr "$c1" 105 'Refactor'
closes 105 "$(issue 15 'Refactor' 'type-refactor' '')"
pr "$c2" 106 'Tests'
closes 106 "$(issue 16 'Tests' 'type-test' '')"
pr "$c3" 107 'CI'
closes 107 "$(issue 17 'CI' 'type-infra' '')"
pr "$c4" 108 'Docs'
closes 108 "$(issue 18 'Docs' 'type-docs' '')"
run_changes --out-dir "$OUT" HEAD
has 'bump=none' || fail 'refactor, test, infra and docs must never raise the number'
has 'version=' || fail 'no version is proposed'
has 'server_other=4' || fail 'all four are other server changes'
changes_has '### Other server changes' || fail 'the group heading is missing'
pass 'refactor, test, infra and docs changes propose nothing'

new_case 'PR without a closing issue'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 109 'Part of #50: first half'
run_changes --out-dir "$OUT" HEAD
has 'bump=none' || fail 'a PR with no closing issue must never raise the number'
has 'server_no_issue=1' || fail 'it belongs to the no-closing-issue group'
changes_has '### Server changes with no closing issue' || fail 'the group heading is missing'
grep -qxF -- '- #109 Part of #50: first half' "$OUT/changes.md" || fail 'the PR line must stand there with no list of issues'
pass 'a PR with no closing issue is listed on its own and raises nothing'

new_case 'commit without a PR'
tag v0.2.1
commit_file 'C1: pushed straight to main' >/dev/null
run_changes --out-dir "$OUT" HEAD
has 'server_no_issue=1' || fail 'a commit with no PR belongs to the no-closing-issue group'
changes_has 'C1: pushed straight to main (no pull request)' || fail 'the commit must be listed by its subject'
pass 'a commit with no pull request is listed by its subject'

new_case 'a commit in several pull requests'
tag v0.2.1
c1="$(commit_file 'C1')"
c2="$(commit_file 'C2: rebased')"
c3="$(commit_file 'C3: pushed straight to main')"
other='1111111111111111111111111111111111111111'
jq -n --arg sha "$c1" --arg other "$other" \
    '[{number: 90, title: "Another PR", merged_at: "2026-11-20T10:00:00Z", merge_commit_sha: $other},
      {number: 122, title: "The PR of this commit", merged_at: "2026-11-20T10:00:00Z", merge_commit_sha: $sha}]' > "$STUB/pulls/$c1.json"
jq -n --arg other "$other" \
    '[{number: 91, title: "An open PR", merged_at: null, merge_commit_sha: $other},
      {number: 123, title: "A merged PR", merged_at: "2026-11-20T10:00:00Z", merge_commit_sha: $other}]' > "$STUB/pulls/$c2.json"
jq -n --arg other "$other" \
    '[{number: 92, title: "An open PR", merged_at: null, merge_commit_sha: $other}]' > "$STUB/pulls/$c3.json"
run_changes --out-dir "$OUT" HEAD
changes_has '- #122 The PR of this commit' || fail 'the PR whose merge commit it is wins over another merged one'
changes_has '- #123 A merged PR' || fail 'without such a PR, a merged one counts'
changes_has 'C3: pushed straight to main (no pull request)' || fail 'an open PR that holds the commit did not bring it to main'
pass 'the pull request that brought the commit to main is listed, never an open one'

new_case 'a PR that closes a bug and a feature'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 124 'A fix with a new button'
closes 124 "$(issue 61 'A bug' 'type-bug' '')" "$(issue 62 'A feature' 'type-feature' '')"
run_changes --out-dir "$OUT" HEAD
has 'features=1' || fail 'one feature among the closed issues makes the PR a feature'
has 'fixes=0' || fail 'a PR goes into one group'
has 'version=v0.3.0' || fail 'expected v0.3.0'
changes_has '- #124 A fix with a new button (closes #61, #62)' || fail 'every closed issue must be named'
input_has 'Closes #61 (type-bug): A bug' || fail 'the notes input must hold the first issue'
input_has 'Closes #62 (type-feature): A feature' || fail 'the notes input must hold the second issue'
pass 'a PR that closes a bug and a feature counts as a feature and names both'

new_case 'no tag yet'
c1="$(commit_file 'C1')"
pr "$c1" 110 'A feature'
closes 110 "$(issue 20 'A feature' 'type-feature' '')"
run_changes --out-dir "$OUT" HEAD
has 'base_tag=' || fail 'there is no base tag'
has 'version=v0.1.0' || fail 'with no tag, a feature must propose v0.1.0'
has 'changes=2' || fail 'with no tag, every commit counts (C0 and C1)'
pass 'with no v* tag the whole history counts'

new_case 'rollback inside the newest tag'
c1="$(commit_file 'C1')"
pr "$c1" 111 'A feature'
closes 111 "$(issue 21 'A feature' 'type-feature' '')"
commit_file 'C2' >/dev/null
tag v0.2.1
run_changes --out-dir "$OUT" "$c1"
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
has 'changes=0' || fail 'a commit inside the newest tag has nothing unreleased'
has 'bump=none' || fail 'a rollback proposes nothing'
changes_has 'No changes since v0.2.1.' || fail 'the list must say there is nothing new'
pass 'a commit already inside the newest tag proposes nothing'

new_case 'closing issue in another repository'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 112 'Bump Stryker from 4.0 to 4.1'
closes 112 "$(issue 900 'Mutants survive' 'type-feature' '' 'stryker-mutator/stryker-net')"
run_changes --out-dir "$OUT" HEAD
has 'bump=none' || fail 'an issue of another repository must never raise the number'
has 'server_no_issue=1' || fail 'the PR has no closing issue of this repository'
pass 'a closing issue in another repository is ignored'

new_case 'closing issues cannot be read'
tag v0.2.1
c1="$(commit_file 'C1')"
c2="$(commit_file 'C2')"
pr "$c1" 113 'Bump Stryker'
echo always > "$STUB/graphql/113.fail"
pr "$c2" 114 'A fix'
closes 114 "$(issue 24 'A fix' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
[ "$LAST_STATUS" -eq 0 ] || fail "an unreadable PR must not stop the script (got $LAST_STATUS)"
has 'unreadable=1' || fail 'the PR belongs to the unreadable group'
has 'bump=patch' || fail 'the number must come from the other PRs'
grep -qF 'WARNING: release-changes.sh: the closing issues of #113 could not be read' <<< "$LAST_OUTPUT" || fail 'a warning must be printed'
changes_has '### Server changes whose issues could not be read' || fail 'the group heading is missing'
changes_has '- #113 Bump Stryker' || fail 'the PR line is missing'
pass 'a PR whose closing issues cannot be read gets its own group and a warning'

new_case 'closing issues readable on the second try'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 115 'A feature'
closes 115 "$(issue 25 'A feature' 'type-feature' '')"
echo 1 > "$STUB/graphql/115.fail"
run_changes --out-dir "$OUT" HEAD
has 'unreadable=0' || fail 'one failure must be retried'
has 'bump=minor' || fail 'the retry must classify the PR normally'
pass 'one failed read is retried'

new_case 'an app feature only'
tag v0.2.1
c1="$(commit_file 'C1' src/Player/App/Window.cs tests/App.Tests/WindowTests.cs docs/spec.md)"
c2="$(commit_file 'C2' src/Patcher/Cli/Program.cs)"
c3="$(commit_file 'C3' installer/setup.iss)"
c4="$(commit_file 'C4' patch.bat)"
number=116
for c in "$c1" "$c2" "$c3" "$c4"; do
    pr "$c" "$number" "The app finds the game, part ${number}"
    closes "$number" "$(issue $((number - 70)) 'The app finds the game' 'type-feature' "$BODY_FEATURE")"
    number=$((number + 1))
done
run_changes --out-dir "$OUT" HEAD
has 'bump=none' || fail 'a change of the app or the patcher must never raise the server number'
has 'app=4' || fail 'the app, the patcher, the installer and the .bat files belong to the app group'
changes_has '### Desktop app and patcher (released on their own as desktop-vX.Y.Z)' || fail 'the app group heading is missing'
changes_has '- #116 The app finds the game, part 116 (closes #46)' || fail 'the PR line is missing'
input_has 'The editor shows the last author.' || fail 'the notes input must say what changed in the app too'
pass 'a feature of the app or the patcher is listed in its own group and raises nothing'

new_case 'an M4- title on a server change'
tag v0.2.1
c1="$(commit_file 'C1' src/Player/App/Window.cs src/Frontend/Install.razor)"
pr "$c1" 117 'M4-18: Players have no page that says how to install the app'
closes 117 "$(issue 50 'M4-18: Players have no page that says how to install the app' 'type-feature' '')"
run_changes --out-dir "$OUT" HEAD
has 'bump=minor' || fail 'a PR that changes the website counts, whatever its title says'
has 'features=1' || fail 'the PR belongs to Features'
has 'app=0' || fail 'a PR goes into one group: server wins over app'
pass 'a PR that changes a server file counts for the server, with app files and an M4- title too'

new_case 'every server path counts'
tag v0.2.1
number=130
for file in src/Frontend/a.razor src/TranslationSystem/a.cs src/AuthSystem/a.cs src/SharedKernel/a.cs \
    src/Utilities/a.cs compose.hetzner.yaml .docker/hetzner/Caddyfile Dockerfile.migrator.prod; do
    c="$(commit_file "change ${file}" "$file")"
    pr "$c" "$number" "Fix ${file}"
    closes "$number" "$(issue $((number + 100)) "Fix ${file}" 'type-bug' '')"
    number=$((number + 1))
done
run_changes --out-dir "$OUT" HEAD
has 'fixes=8' || fail 'each server path must count as a server change'
has 'version=v0.2.2' || fail 'expected v0.2.2'
pass 'the server folders and the server configuration count'

new_case 'neither the server nor the app'
tag v0.2.1
number=140
for file in docs/adr/0001.md tests/Frontend.Tests/a.cs scripts/ci/cd-gate.sh .github/workflows/cd.yml \
    compose.prod.yaml compose.observability.yaml Directory.Packages.props docs/src/Frontend/a.md scripts/lotro.bat; do
    c="$(commit_file "change ${file}" "$file")"
    pr "$c" "$number" "Change ${file}"
    closes "$number" "$(issue $((number + 100)) "Change ${file}" 'type-feature' '')"
    number=$((number + 1))
done
run_changes --out-dir "$OUT" HEAD
has 'bump=none' || fail 'docs, tests, packages and tooling must never raise the number'
has 'other=9' || fail 'all of them belong to the last group'
changes_has '### Everything else (docs, tests, packages, tooling)' || fail 'the group heading is missing'
changes_has '- #140 Change docs/adr/0001.md (closes #240)' || fail 'the PR line is missing'
pass 'docs, tests, packages and tooling have their own group and raise nothing'

new_case 'a file moved out of a server folder'
commit_file 'C1' src/Frontend/Moved.cs >/dev/null
tag v0.2.1
mkdir -p "$FIXTURE/src/Player"
git -C "$FIXTURE" mv src/Frontend/Moved.cs src/Player/Moved.cs
git -C "$FIXTURE" commit --quiet -m 'C2: move'
c2="$(git -C "$FIXTURE" rev-parse HEAD)"
pr "$c2" 150 'Move a file to the app'
closes 150 "$(issue 250 'Move a file to the app' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
has 'fixes=1' || fail 'the old path of a moved file is a server change'
pass 'a move out of a server folder counts for the server'

new_case 'a server file with a Polish letter in its name'
tag v0.2.1
c1="$(commit_file 'C1' 'src/Frontend/Zażółć.razor')"
pr "$c1" 151 'A page'
closes 151 "$(issue 251 'A page' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
has 'fixes=1' || fail 'git quotes such a path by default, and the quote must not hide the folder'
pass 'a non-ASCII file name does not hide its folder'

new_case 'an unreadable app PR'
tag v0.2.1
c1="$(commit_file 'C1' src/Player/a.cs)"
pr "$c1" 152 'An app change'
echo always > "$STUB/graphql/152.fail"
run_changes --out-dir "$OUT" HEAD
has 'app=1' || fail 'the files alone put it in the app group'
has 'unreadable=0' || fail 'an app PR cannot raise the number, so there is nothing to warn about'
changes_has '- #152 An app change' || fail 'the PR line is missing'
pass 'an app PR whose issues cannot be read stays in the app group'

new_case 'the app changed since its last release'
commit_file 'C1' src/Player/a.cs >/dev/null
tag desktop-v0.9.0
tag desktop-v0.10.0
tag v0.2.1
run_changes --out-dir "$OUT" HEAD
has 'desktop_tag=desktop-v0.10.0' || fail 'the newest desktop tag must be found by its number'
has 'app_changed=no' || fail 'nothing changed since that tag'
commit_file 'C2' >/dev/null
run_changes --out-dir "$OUT" HEAD
has 'app_changed=no' || fail 'a server file is no app change'
commit_file 'C3' src/Patcher/a.cs >/dev/null
run_changes --out-dir "$OUT" HEAD
has 'app_changed=yes' || fail 'a patcher file is an app change'
pass 'the proposal says whether the app changed since the newest desktop-v tag'

new_case 'a file moved out of the app since its last release'
commit_file 'C1' src/Player/Moved.cs >/dev/null
tag desktop-v0.9.0
tag v0.2.1
mkdir -p "$FIXTURE/src/Frontend"
git -C "$FIXTURE" mv src/Player/Moved.cs src/Frontend/Moved.cs
git -C "$FIXTURE" commit --quiet -m 'C2: move'
run_changes --out-dir "$OUT" HEAD
has 'app_changed=yes' || fail 'the old path of a moved file is an app change'
pass 'a move out of an app folder is an app change'

new_case 'the shared project that the app ships'
tag desktop-v0.9.0
tag v0.2.1
c1="$(commit_file 'C1' src/Utilities/LotroKoniecDev.Hateoas/a.cs Directory.Packages.props)"
run_changes --out-dir "$OUT" HEAD
has 'app_changed=no' || fail 'the app does not ship that project, and a package version alone does not count'
c2="$(commit_file 'C2' src/Utilities/LotroKoniecDev.Hateoas.Abstractions/a.cs)"
pr "$c2" 153 'A new link name'
closes 153 "$(issue 253 'A new link name' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
has 'app_changed=yes' || fail 'the app ships that project'
has 'fixes=1' || fail 'it stays a server change: the website and the APIs use it too'
pass 'a change of the shared project is an app change and a server change'

new_case 'no desktop tag'
tag v0.2.1
commit_file 'C1' src/Player/a.cs >/dev/null
run_changes --out-dir "$OUT" HEAD
has 'desktop_tag=' || fail 'there is no desktop tag'
has 'app_changed=no' || fail 'with no app release there is nothing to compare with'
pass 'without a desktop-v tag the app line stays off'

new_case 'desktop tags are never the base'
tag v0.2.1
commit_file 'C1' >/dev/null
tag desktop-v0.9.0
c2="$(commit_file 'C2')"
pr "$c2" 118 'A fix'
closes 118 "$(issue 32 'A fix' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
has 'base_tag=v0.2.1' || fail 'a desktop-v tag must never be the base'
has 'changes=2' || fail 'both commits after v0.2.1 count'
has 'version=v0.2.2' || fail 'expected v0.2.2'
pass 'a desktop-v tag is never the base'

new_case 'a base tag after 1.0, a feature'
tag v1.2.3
c1="$(commit_file 'C1')"
pr "$c1" 201 'A feature'
closes 201 "$(issue 301 'A feature' 'type-feature' '')"
run_changes --out-dir "$OUT" HEAD
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
has 'base_tag=v1.2.3' || fail 'the base must be v1.2.3'
has 'version=v1.3.0' || fail 'v1.2.3 plus a feature must be v1.3.0'
pass 'after 1.0 a feature proposes the next minor of the same major'

new_case 'a base tag after 1.0, a fix'
tag v1.2.3
c1="$(commit_file 'C1')"
pr "$c1" 202 'A fix'
closes 202 "$(issue 302 'A fix' 'type-bug' '')"
run_changes --out-dir "$OUT" HEAD
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
has 'version=v1.2.4' || fail 'v1.2.3 plus a fix must be v1.2.4'
pass 'after 1.0 a fix proposes the next patch of the same major'

new_case 'minor after nine'
tag v0.9.3
commit_file 'C1' >/dev/null
tag v0.10.0-rc1
c2="$(commit_file 'C2')"
pr "$c2" 119 'A feature'
closes 119 "$(issue 33 'A feature' 'type-feature' '')"
run_changes --out-dir "$OUT" HEAD
has 'base_tag=v0.9.3' || fail 'a tag with a suffix is not a release'
has 'version=v0.10.0' || fail 'v0.9.3 plus a feature must be v0.10.0, never v1.0.0'
pass 'the minor after v0.9.x is v0.10.0, and a suffixed tag is ignored'

new_case 'issue without Problem or Fix'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 120 'Old ticket'
closes 120 "$(issue 34 'Old ticket' 'type-bug' 'Just a line of text.')"
run_changes --out-dir "$OUT" HEAD
input_has 'Closes #34 (type-bug): Old ticket' || fail 'the title must still be there'
if input_has 'Problem:' || input_has 'Just a line of text.'; then
    fail 'an issue with no Problem or Fix section gives its title only'
fi
pass 'an issue with no Problem or Fix section gives its title only'

new_case 'issue without labels'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 121 'Unlabelled ticket'
closes 121 "$(issue 35 'Unlabelled ticket' '' "$BODY_FEATURE")"
run_changes --out-dir "$OUT" HEAD
has 'server_other=1' || fail 'an issue with no labels is another server change'
input_has 'Closes #35 (no type label): Unlabelled ticket' || fail 'the notes input must say the issue has no type label'
input_has 'The editor shows the last author.' || fail 'an empty label field must not shift the body away'
pass 'an issue with no labels keeps its body (no field shift)'

new_case 'bad input'
run_changes HEAD
[ "$LAST_STATUS" -eq 2 ] || fail "a missing --out-dir must exit 2, got $LAST_STATUS"
run_changes --out-dir "$OUT" 0000000000000000000000000000000000000000
[ "$LAST_STATUS" -eq 2 ] || fail "an unknown commit must exit 2, got $LAST_STATUS"
LAST_STATUS=0
LAST_OUTPUT="$( (cd "$FIXTURE" && env -u GITHUB_REPOSITORY "$RELEASE_CHANGES_SH" --out-dir "$OUT" HEAD) 2>&1 )" || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 2 ] || fail "a missing GITHUB_REPOSITORY must exit 2, got $LAST_STATUS"
pass 'bad input exits 2'

new_case 'headings with more words and CRLF line ends'
tag v0.2.1
c1="$(commit_file 'C1')"
pr "$c1" 125 'A ticket written in the browser'
closes 125 "$(issue 63 'A ticket written in the browser' 'type-bug' \
    $'## Problem: rows\r\n\r\nRows show no author.\r\n\r\n## Fixture\r\n\r\nNot a fix.\r\n\r\n## Fix (short)\r\n\r\nThe editor shows the last author.\r\n')"
run_changes --out-dir "$OUT" HEAD
grep -qxF 'Rows show no author.' "$OUT/notes-input.md" || fail 'a sign after the heading word is allowed, and no CR may stay in the text'
grep -qxF 'The editor shows the last author.' "$OUT/notes-input.md" || fail 'the last section must be read to its end'
if input_has 'Not a fix.'; then fail 'a longer word is another heading'; fi
pass 'a section is found by its first word, and its lines lose their CR'

new_case 'bad arguments'
expect_usage HEAD
expect_usage --out-dir
expect_usage --out-dir "$OUT"
expect_usage --out-dir "$OUT" HEAD HEAD
expect_usage --out-dir "$OUT" --list
pass 'a missing, an extra or an unknown argument prints the usage and exits 2'

new_case 'the output folder cannot be made'
run_changes --out-dir "$FIXTURE/$SERVER_FILE/out" HEAD
[ "$LAST_STATUS" -eq 2 ] || fail "a folder that cannot be made must exit 2, got $LAST_STATUS"
pass 'an output folder that cannot be made exits 2'

new_case 'the files of a commit cannot be read'
tag v0.2.1
c1="$(commit_file 'C1')"
tree="$(git -C "$FIXTURE" rev-parse "${c1}^{tree}")"
rm -f "$FIXTURE/.git/objects/${tree:0:2}/${tree:2}"
run_changes --out-dir "$OUT" HEAD
[ "$LAST_STATUS" -ne 0 ] || fail 'a commit whose files cannot be read must stop the script'
[ ! -f "$OUT/proposal" ] || fail 'no number may be proposed'
pass 'a commit whose files cannot be read never counts as "everything else"'

new_case 'GitHub cannot be read'
tag v0.2.1
commit_file 'C1' >/dev/null
touch "$STUB/rest.fail"
run_changes --out-dir "$OUT" HEAD
[ "$LAST_STATUS" -eq 3 ] || fail "a REST failure must exit 3, got $LAST_STATUS"
pass 'a pull request that cannot be read exits 3'

printf '\nrelease-changes.tests.sh: %d cases passed\n' "$cases"
