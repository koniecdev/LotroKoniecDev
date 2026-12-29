#!/usr/bin/env bash
# Test suite for scripts/release.sh (#1440): the release the owner runs in a terminal.
#
# Each case builds a fixture repo with a local bare origin and a stub `gh` that plays GitHub: the runs
# of each commit, the CD runs with their jobs, the deployments, the pull requests with their closing
# issues, and the release. A CD run moves to its next state each time the script reads it, and the
# owner's approval, a rejection or a red step is just the next state in its list, so the script's
# whole wait runs here in a second. The stub runs the script's --jq expressions through the real jq. A
# stub `claude` writes the notes, fails, or hangs.
#
# The script must never approve, reject, cancel or repeat a run (owner decision of 2026-12-02), so the
# stub refuses every such call, and `pass` fails any case that made one.
#
# The real gate cannot be tried in CI: the first real run of the script is its live proof (#1440).
# The last case reads cd.yml, deploy.yml and gitleaks.yml, whose names the script reads on GitHub.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).
set -euo pipefail

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
REPO_ROOT="$(CDPATH='' cd -- "$SCRIPTS_DIR/.." && pwd)"
RELEASE_SH="$SCRIPTS_DIR/release.sh"
TMP_ROOT="$(mktemp -d)"

PTY_PID=""
stop_leftovers() {
    local pid_file pid
    [ -z "$PTY_PID" ] || kill "$PTY_PID" 2>/dev/null || true
    for pid_file in "$TMP_ROOT"/case-*/stub/claude.pid; do
        [ -f "$pid_file" ] || continue
        pid="$(cat "$pid_file")"
        kill "$pid" 2>/dev/null || true
    done
    rm -rf "$TMP_ROOT"
}
trap stop_leftovers EXIT

for var in $(git rev-parse --local-env-vars); do
    unset "$var"
done
# maintenance.auto = false: a commit's background maintenance would hold a lock file in .git (#1631).
printf '[maintenance]\n\tauto = false\n' > "$TMP_ROOT/gitconfig"
export GIT_CONFIG_GLOBAL="$TMP_ROOT/gitconfig" GIT_CONFIG_SYSTEM=/dev/null
export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@test.invalid
export GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@test.invalid
unset GIT_EDITOR VISUAL EDITOR CLAUDE_CONFIG_DIR
# No case may find the real Claude account in the real home folder.
export HOME="$TMP_ROOT/home"
mkdir -p "$HOME"

command -v jq >/dev/null || { echo 'release.tests.sh needs jq' >&2; exit 2; }
script_version="$(script --version 2>&1 || true)"
grep -qF util-linux <<< "$script_version" || { echo 'release.tests.sh needs script from util-linux (the terminal cases)' >&2; exit 2; }
TIMEOUT=()
if command -v timeout >/dev/null; then
    TIMEOUT=(timeout 60)
fi

ADR_PATH='docs/adr/0070-a-release-is-a-git-tag-and-cd-builds-each-commit-once.md'
CI='.github/workflows/ci.yml'
GITLEAKS='.github/workflows/gitleaks.yml'
SERVER_FILE='src/Frontend/log.txt'
# The states of a CD run.
CHECKING='status=in_progress'
STAGING='status=in_progress staging=in_progress'
PENDING='status=in_progress staging=success prod=pending'
WAITING='status=waiting staging=success prod=waiting'
DEPLOYING='status=in_progress staging=success prod=in_progress steps=4'
DONE='status=completed conclusion=success staging=success prod=success steps=22 deploy=1'
REJECTED='status=completed conclusion=failure staging=success prod=failure steps=0'
CANCELLED='status=completed conclusion=cancelled staging=success prod=cancelled steps=0'

cases=0
CASE=""
LAST_OUTPUT=""
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- release.sh output (exit %s) ---\n%s\n' "$LAST_STATUS" "$LAST_OUTPUT" | sed 's/^/    /'
    printf '  --- calls.log ---\n' && sed 's/^/    /' "$STUB/calls.log" 2>/dev/null || true
    exit 1
}

pass() {
    if grep -q '^FORBIDDEN' "$STUB/calls.log"; then
        fail 'the script must never approve, reject, cancel or repeat a run'
    fi
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Stub gh: GitHub as files ---------------------------------------------------------------------
#   $STUB/commit-runs/<sha>[.1 .2 …]  the push runs of a commit, one per line:
#                                     id, workflow path, status, conclusion, url (tab-separated);
#                                     numbered files are served in turn, the last one stays
#   $STUB/runs/<id>/{title,event,sha} a CD run and the commit it deploys (sha = image:<tag> for an
#                                     image_tag run)
#   $STUB/runs/<id>/state             its current state: status= conclusion= staging= prod= (a status,
#                                     or the conclusion of a finished job, or none) steps= step= (the
#                                     red step, _ for a space) deploy=1 (adds a deployment record of
#                                     this run) deploy_run=<id> (adds one of another run)
#   $STUB/runs/<id>/queue             its next states, one per line; a read of the run takes one. A line
#                                     `after=<file> …` is taken only once $STUB/<file> exists.
#   $STUB/on-request                  the states of the run that `gh workflow run` starts (run 500)
#   $STUB/request-fail, no-run-link   `gh workflow run` fails, or prints no URL
#   $STUB/get-fail                    the number of run reads that fail before they work again
#   $STUB/deployments                 production deployments, newest first: id, run id (never = it was
#                                     rejected or replaced before it started, started = it started and did
#                                     not succeed, running = it still runs, nojob = its status links no job)
#   $STUB/late-record                 the number of listings that miss the newest deployment
#   $STUB/release-fail, $STUB/crlf    `gh release create` fails; every answer ends lines with CRLF
#   $STUB/not-signed-in, $STUB/pulls-fail   those calls fail
#   $STUB/no-repo                     `gh repo view` fails
#   $STUB/fail-<kind>                 the number of calls of that kind that still work, then every one
#                                     fails: commit-runs, cd-runs, run-jobs, job, deployments, statuses
#   $STUB/release-slow                `gh release create` waits until the test stopped the script
#                                     ($STUB/killed), then fails
#   $STUB/origin-down-on-release      a failing `gh release create` also takes origin away
#   $STUB/no-release-<tag>            that tag has no GitHub Release (every other tag has one)
#   $STUB/origin-down, $STUB/uploadpack-budget   origin refuses fetch and ls-remote (always, or
#                                     after that many calls), through $BIN/uploadpack (ORIGIN_SWITCH)
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
S="$STUB"
REPO_URL='https://github.com/koniecdev/LotroKoniecDev'
jq_expr=""
emit() {
    local text="$1"
    if [ -n "$jq_expr" ]; then
        text="$(jq -r "$jq_expr" <<< "$text")"
    fi
    if [ -f "$S/crlf" ]; then
        printf '%s\n' "$text" | sed 's/$/\r/'
    else
        printf '%s\n' "$text"
    fi
}
log() { printf '%s\n' "$*" >> "$S/calls.log"; }

case "$*" in
    *pending_deployments* | *force-cancel* | */cancel* | *rerun* | "run "*)
        log "FORBIDDEN $*"
        echo 'stub gh: the script must not call this' >&2
        exit 1
        ;;
esac

read_state() {
    s_status=queued s_conclusion='' s_staging=none s_prod=none s_steps=0 s_step=''
    local kv
    for kv in $(cat "$1/state"); do
        case "$kv" in
            status=*) s_status="${kv#*=}" ;;
            conclusion=*) s_conclusion="${kv#*=}" ;;
            staging=*) s_staging="${kv#*=}" ;;
            prod=*) s_prod="${kv#*=}" ;;
            steps=*) s_steps="${kv#*=}" ;;
            step=*) s_step="${kv#*=}" ;;
        esac
    done
}
add_deployment() {
    { printf '%s\t%s\n' "$((9000 + $(grep -c . "$S/deployments" || true)))" "$1"; cat "$S/deployments"; } > "$S/deployments.new"
    mv "$S/deployments.new" "$S/deployments"
}
apply() {
    local kv
    printf '%s\n' "$2" > "$1/state"
    for kv in $2; do
        case "$kv" in
            deploy=1) add_deployment "$(basename "$1")" ;;
            deploy_run=*) add_deployment "${kv#deploy_run=}" ;;
        esac
    done
}
advance() {
    local line
    [ -s "$1/queue" ] || return 0
    line="$(head -n 1 "$1/queue")"
    if [[ "$line" == after=* ]]; then
        [ -f "$S/$(cut -d ' ' -f 1 <<< "${line#after=}")" ] || return 0
        line="${line#* }"
    fi
    tail -n +2 "$1/queue" > "$1/queue.new"
    mv "$1/queue.new" "$1/queue"
    apply "$1" "$line"
}
run_json() {
    local rd="$S/runs/$1"
    read_state "$rd"
    jq -n --argjson id "$1" --arg status "$s_status" --arg conclusion "$s_conclusion" \
        --arg title "$(cat "$rd/title")" --arg event "$(cat "$rd/event")" --arg url "$REPO_URL/actions/runs/$1" \
        '{id: $id, status: $status, conclusion: (if $conclusion == "" then null else $conclusion end),
          display_title: $title, event: $event, html_url: $url}'
}
# The name of a deploy job that has started: <job in cd.yml> / Deploy <what> to <environment> (Hetzner)
deploy_name() {
    local what
    what="$(cat "$S/runs/$1/sha")"
    case "$what" in
        image:*) what="image ${what#image:}" ;;
        *) what="sha-${what:0:7}" ;;
    esac
    printf '%s / Deploy %s to %s (Hetzner)' "$2" "$what" "$3"
}
jobs_json() {
    read_state "$S/runs/$1"
    jq -n --arg staging "$s_staging" --arg prod "$s_prod" --argjson steps "$s_steps" --arg step "${s_step//_/ }" \
        --arg staging_name "$(deploy_name "$1" 'Deploy to staging' staging)" \
        --arg prod_name "$(deploy_name "$1" 'Deploy to prod' production)" --arg status "$s_status" '
        def finished: . == "success" or . == "failure" or . == "cancelled" or . == "skipped";
        def job($name; $short; $state; $steps):
            if $state == "none" then empty
            else {name: (if $state == "skipped" then $short else $name end),
                  status: (if ($state | finished) then "completed" else $state end),
                  conclusion: (if ($state | finished) then $state else null end),
                  steps: ([range($steps) | {name: "Step \(.)", conclusion: "success"}]
                          + (if $step != "" and $steps > 0 and ($state | finished) and $state != "success"
                             then [{name: $step, conclusion: (if $state == "cancelled" then $state else "failure" end)},
                                   {name: "Roll back", conclusion: "success"}] else [] end))} end;
        [ {name: "CI gate (deploy candidate)", status: "completed",
           conclusion: (if $staging == "none" and $status == "completed" then "failure" else "success" end),
           steps: [{name: "Evaluate trigger & CI conclusion", conclusion: (if $staging == "none" and $status == "completed" then "failure" else "success" end)}]},
          job($staging_name; "Deploy to staging"; $staging; if $prod == "skipped" then 9 else 0 end),
          job($prod_name; "Deploy to prod"; $prod; if $prod == "skipped" then 0 else $steps end) ] | {jobs: .}'
}

case "${1-}" in
    repo)
        [ ! -f "$S/no-repo" ] || { echo 'none of the git remotes point to a known GitHub host' >&2; exit 1; }
        jq_expr='.nameWithOwner'
        emit '{"nameWithOwner": "koniecdev/LotroKoniecDev"}'
        exit 0
        ;;
    workflow)
        if [ "$*" != "workflow run cd.yml --repo koniecdev/LotroKoniecDev --ref main -f ${*: -1}" ] || [[ "${*: -1}" != commit=* ]]; then
            echo "stub gh: unexpected '$*'" >&2
            exit 1
        fi
        if [ -f "$S/request-fail" ]; then
            echo 'HTTP 403: Resource not accessible by personal access token' >&2
            exit 1
        fi
        commit="${*: -1}"
        commit="${commit#commit=}"
        log "request ${commit}"
        rd="$S/runs/500"
        rm -rf "$rd"
        mkdir -p "$rd"
        printf 'Production: %s' "$commit" > "$rd/title"
        printf 'workflow_dispatch' > "$rd/event"
        printf '%s' "$commit" > "$rd/sha"
        apply "$rd" "$(head -n 1 "$S/on-request")"
        tail -n +2 "$S/on-request" > "$rd/queue"
        [ -f "$S/no-run-link" ] || emit "$REPO_URL/actions/runs/500"
        exit 0
        ;;
    release)
        tag="$3"
        notes=""
        while [ "$#" -gt 0 ]; do
            [ "$1" = --notes-file ] && notes="$2"
            shift
        done
        if [ -f "$S/release-slow" ]; then
            touch "$S/release-started"
            for _ in $(seq 1 100); do
                [ ! -f "$S/killed" ] || break
                sleep 0.1
            done
            echo 'HTTP 502' >&2
            exit 1
        fi
        if [ -f "$S/release-fail" ]; then
            [ ! -f "$S/origin-down-on-release" ] || touch "$S/origin-down"
            echo 'HTTP 422: Validation Failed' >&2
            exit 1
        fi
        log "release ${tag}"
        cp "$notes" "$S/release-notes.md"
        emit "$REPO_URL/releases/tag/${tag}"
        exit 0
        ;;
    api) shift ;;
    *) echo "stub gh: unexpected '$*'" >&2; exit 1 ;;
esac

path="" number=""
while [ "$#" -gt 0 ]; do
    case "$1" in
        --jq) jq_expr="$2"; shift 2 ;;
        --paginate) shift ;;
        -f | -F)
            case "$2" in number=*) number="${2#number=}" ;; esac
            shift 2
            ;;
        -*) log "FORBIDDEN api $*"; echo "stub gh: unexpected flag '$1'" >&2; exit 1 ;;
        *) path="$1"; shift ;;
    esac
done

kind=""
case "$path" in
    repos/*/actions/runs\?head_sha=*) kind=commit-runs ;;
    repos/*/actions/workflows/cd.yml/runs\?*) kind=cd-runs ;;
    repos/*/actions/runs/*/jobs*) kind=run-jobs ;;
    repos/*/actions/jobs/*) kind=job ;;
    repos/*/deployments\?*) kind=deployments ;;
    repos/*/deployments/*/statuses*) kind=statuses ;;
esac
if [ -n "$kind" ] && [ -f "$S/fail-$kind" ]; then
    left="$(cat "$S/fail-$kind")"
    if [ "$left" -le 0 ]; then
        echo 'gh: HTTP 502' >&2
        exit 1
    fi
    echo $((left - 1)) > "$S/fail-$kind"
fi

case "$path" in
    user)
        if [ -f "$S/not-signed-in" ]; then
            echo 'gh: To get started with GitHub CLI, please run:  gh auth login' >&2
            exit 4
        fi
        emit '{"login": "koniecdev"}'
        ;;
    repos/*/actions/runs\?head_sha=*)
        sha="${path#*head_sha=}"
        sha="${sha%%&*}"
        base="$S/commit-runs/$sha"
        file="$base"
        numbered="$(find "$S/commit-runs" -name "${sha}.[0-9]*" | sort -t . -k 2,2n)"
        if [ -n "$numbered" ]; then
            file="$(head -n 1 <<< "$numbered")"
            if [ "$(grep -c . <<< "$numbered")" -gt 1 ]; then
                mv "$file" "$S/served-${sha}"
                file="$S/served-${sha}"
            fi
        fi
        rows="$(cat "$file" 2>/dev/null || true)"
        emit "$(jq -R -s 'split("\n") | map(select(. != "") | split("\t")
            | {id: (.[0] | tonumber), path: .[1], status: .[2], conclusion: (if .[3] == "" then null else .[3] end),
               html_url: .[4]}) | {workflow_runs: .}' <<< "$rows")"
        ;;
    repos/*/actions/workflows/cd.yml/runs\?*)
        want_status="" want_event=""
        IFS='&' read -r -a params <<< "${path#*\?}"
        for p in "${params[@]}"; do
            case "$p" in
                status=*) want_status="${p#status=}" ;;
                event=*) want_event="${p#event=}" ;;
            esac
        done
        all="[]"
        for rd in "$S"/runs/*/; do
            [ -d "$rd" ] || continue
            all="$(jq --argjson run "$(run_json "$(basename "$rd")")" '. + [$run]' <<< "$all")"
        done
        emit "$(jq --arg status "$want_status" --arg event "$want_event" '
            map(select(($status == "" or .status == $status) and ($event == "" or .event == $event)))
            | sort_by(-.id) | {workflow_runs: .}' <<< "$all")"
        ;;
    repos/*/actions/runs/*/jobs*)
        id="${path#*/actions/runs/}"
        emit "$(jobs_json "${id%%/*}")"
        ;;
    repos/*/actions/runs/*)
        id="${path##*/}"
        if [ -f "$S/get-fail" ] && [ "$(cat "$S/get-fail")" -gt 0 ]; then
            echo $(($(cat "$S/get-fail") - 1)) > "$S/get-fail"
            echo 'gh: HTTP 502' >&2
            exit 1
        fi
        advance "$S/runs/$id"
        emit "$(run_json "$id")"
        ;;
    repos/*/actions/jobs/*)
        # The id of a run's production job is the run's id here.
        emit "$(jq -n --arg name "$(deploy_name "${path##*/}" 'Deploy to prod' production)" '{name: $name}')"
        ;;
    repos/*/deployments\?*)
        rows="$(cat "$S/deployments")"
        if [ -f "$S/late-record" ] && [ "$(cat "$S/late-record")" -gt 0 ] && [ -f "$S/runs/500/state" ]; then
            echo $(($(cat "$S/late-record") - 1)) > "$S/late-record"
            rows="$(tail -n +2 <<< "$rows")"
        fi
        # The record names main's tip, never the deployed commit.
        emit "$(jq -R -s 'split("\n") | map(select(. != "") | split("\t") | {id: (.[0] | tonumber), sha: "the-tip"})' <<< "$rows")"
        ;;
    repos/*/deployments/*/statuses*)
        dep="${path#*/deployments/}"
        dep="${dep%%/*}"
        run="$(awk -F '\t' -v d="$dep" '$1 == d { print $2 }' "$S/deployments")"
        if [ "$run" = nojob ]; then
            emit '[{"state": "success", "target_url": "https://deploy.example.invalid/1"}]'
        elif [ "$run" = started ]; then
            emit "[{\"state\": \"failure\", \"target_url\": \"$REPO_URL/actions/runs/300/job/300\"}, {\"state\": \"in_progress\", \"target_url\": \"$REPO_URL/actions/runs/300/job/300\"}, {\"state\": \"waiting\", \"target_url\": \"\"}]"
        elif [ "$run" = running ]; then
            emit "[{\"state\": \"in_progress\", \"target_url\": \"$REPO_URL/actions/runs/300/job/300\"}, {\"state\": \"waiting\", \"target_url\": \"\"}]"
        elif [ "$run" = never ]; then
            emit "[{\"state\": \"error\", \"target_url\": \"$REPO_URL/actions/runs/1/job/1\"}, {\"state\": \"waiting\", \"target_url\": \"\"}]"
        else
            emit "[{\"state\": \"inactive\", \"target_url\": \"$REPO_URL/actions/runs/${run}/job/${run}\"}, {\"state\": \"success\", \"target_url\": \"$REPO_URL/actions/runs/${run}/job/${run}\"}, {\"state\": \"in_progress\", \"target_url\": \"$REPO_URL/actions/runs/${run}/job/${run}\"}]"
        fi
        ;;
    repos/*/releases/tags/*)
        tag="${path##*/}"
        if [ -f "$S/no-release-${tag}" ]; then
            echo 'gh: Not Found (HTTP 404)' >&2
            exit 1
        fi
        emit "{\"tag_name\": \"${tag}\"}"
        ;;
    repos/*/commits/*/pulls)
        [ ! -f "$S/pulls-fail" ] || { echo 'gh: HTTP 502' >&2; exit 1; }
        sha="${path#*/commits/}"
        emit "$(cat "$S/pulls/${sha%/pulls}.json" 2>/dev/null || echo '[]')"
        ;;
    graphql)
        emit "$(cat "$S/graphql/${number}.json" 2>/dev/null || echo '{"data":{"repository":{"pullRequest":{"closingIssuesReferences":{"nodes":[]}}}}}')"
        ;;
    *)
        echo "stub gh: unexpected call '$path'" >&2
        exit 1
        ;;
esac
STUB

cat > "$BIN/claude" <<'STUB'
#!/usr/bin/env bash
cat > "$STUB/claude-stdin.txt"
printf '[%s]' "$@" > "$STUB/claude-args.txt"
pwd > "$STUB/claude-cwd.txt"
case "$(cat "$STUB/claude-mode" 2>/dev/null || echo ok)" in
    ok) printf '%s\n' '{"type":"result","is_error":false,"result":"A release.\r\n\r\n## For translators\r\n\r\n- **AI NOTES** (#11)"}' ;;
    error)
        echo 'claude: a warning' >&2
        printf '%s\n' '{"type":"result","is_error":true,"result":"Claude AI usage limit reached"}'
        ;;
    empty) printf '%s\n' '{"type":"result","is_error":false,"result":""}' ;;
    raw) cat "$STUB/claude-raw" ;;
    noheading) printf '%s\n' '{"type":"result","is_error":false,"result":"Jestem Arwena, nie Rin."}' ;;
    exit1) echo 'claude: not signed in' >&2; exit 1 ;;
    sleep) echo "$$" > "$STUB/claude.pid"; exec sleep 30 ;;
    waitfile)
        for _ in $(seq 1 200); do
            [ ! -f "$STUB/notes-go" ] || break
            sleep 0.1
        done
        printf '%s\n' '{"type":"result","is_error":false,"result":"A release.\n\n## For translators\n\n- **AI NOTES** (#11)"}'
        ;;
esac
STUB

cat > "$BIN/editor" <<'STUB'
#!/usr/bin/env bash
echo 'EDITED BY THE TEST' >> "$1"
[ ! -f "$STUB/editor-fail" ] || exit 1
STUB
cat > "$BIN/uploadpack" <<'STUB'
#!/bin/sh
if [ -f "$STUB/origin-down" ]; then
    echo 'fatal: the test took origin away' >&2
    exit 1
fi
if [ -f "$STUB/uploadpack-budget" ]; then
    left="$(cat "$STUB/uploadpack-budget")"
    if [ "$left" -le 0 ]; then
        echo 'fatal: the test took origin away' >&2
        exit 1
    fi
    echo $((left - 1)) > "$STUB/uploadpack-budget"
fi
exec git upload-pack "$@"
STUB
chmod +x "$BIN/gh" "$BIN/claude" "$BIN/editor" "$BIN/uploadpack"
# Extra arguments for run_release that send origin's fetch and ls-remote through $BIN/uploadpack.
ORIGIN_SWITCH=(GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=remote.origin.uploadpack "GIT_CONFIG_VALUE_0=$BIN/uploadpack")
export PATH="$BIN:$PATH"

# --- Fixture helpers ------------------------------------------------------------------------------
new_case() {
    CASE="$1"
    T="$TMP_ROOT/case-$cases"
    ORIGIN="$T/origin.git"
    CLONE="$T/clone"
    STUB="$T/stub"
    mkdir -p "$STUB/runs" "$STUB/commit-runs" "$STUB/pulls" "$STUB/graphql"
    : > "$STUB/calls.log"
    : > "$STUB/deployments"
    git init --quiet --bare --initial-branch=main "$ORIGIN"
    git clone --quiet "$ORIGIN" "$CLONE" 2>/dev/null
    export STUB
}

# commit <message> [file] — prints the new commit. The default file is a server file.
commit() {
    local file="${2:-$SERVER_FILE}"
    mkdir -p "$(dirname "$CLONE/$file")"
    printf '%s\n' "$1" >> "$CLONE/$file"
    git -C "$CLONE" add -A
    git -C "$CLONE" commit --quiet -m "$1"
    git -C "$CLONE" rev-parse HEAD
}

push() { git -C "$CLONE" push --quiet origin main --tags 2>/dev/null; }

# pr <commit> <pr number> <title> <issue number> <labels>
pr() {
    jq -n --arg sha "$1" --argjson number "$2" --arg title "$3" \
        '[{number: $number, title: $title, merged_at: "2026-11-22T09:00:00Z", merge_commit_sha: $sha}]' > "$STUB/pulls/$1.json"
    jq -n --argjson number "$4" --arg title "$3" --arg labels "$5" \
        '{data: {repository: {pullRequest: {closingIssuesReferences: {nodes: [{number: $number, title: $title,
          body: "## Problem\n\nRows show no author.\n\n## Fix\n\nThe editor shows the last author.",
          repository: {nameWithOwner: "koniecdev/LotroKoniecDev"},
          labels: {nodes: ($labels | split(",") | map({name: .}))}}]}}}}}' > "$STUB/graphql/$2.json"
}

# runs_of <commit> <rows file suffix or ''> <row>... — the push runs of a commit.
runs_of() {
    local sha="$1" suffix="$2"
    shift 2
    printf '%s\n' "$@" > "$STUB/commit-runs/${sha}${suffix}"
}
ci_row() { printf '%s\t%s\t%s\t%s\thttps://ci/%s' "$1" "$CI" "$2" "$3" "$1"; }
gitleaks_row() { printf '%s\t%s\tcompleted\tsuccess\thttps://gl/%s' "$1" "$GITLEAKS" "$1"; }

# cd_run <id> <title> <event> <commit it deploys, or image:<tag>> <state>...
cd_run() {
    local rd="$STUB/runs/$1"
    mkdir -p "$rd"
    printf '%s' "$2" > "$rd/title"
    printf '%s' "$3" > "$rd/event"
    printf '%s' "$4" > "$rd/sha"
    printf '%s\n' "$5" > "$rd/state"
    shift 5
    if [ "$#" -gt 0 ]; then
        printf '%s\n' "$@" > "$rd/queue"
    fi
}
# on_request <state>... — the states of the run that the script's request starts (run 500).
on_request() { printf '%s\n' "$@" > "$STUB/on-request"; }
on_prod() { printf '%s\t%s\n' "$((8000 + $(grep -c . "$STUB/deployments" || true)))" "$1" >> "$STUB/deployments"; }

# The common start: C0 (with ADR-0070) tagged v0.2.1 and on production through run 400; C1, a feature PR
# with a green CI run, is the release commit. A request passes staging, gets the approval and deploys.
base() {
    C0="$(commit 'C0: init' "$ADR_PATH")"
    git -C "$CLONE" tag -a v0.2.1 -m v0.2.1
    C1="$(commit 'C1: feature')"
    pr "$C1" 101 'Show who changed a row' 11 "${1:-type-feature}"
    runs_of "$C1" '' "$(ci_row 7001 completed success)" "$(gitleaks_row 7002)"
    cd_run 400 "Production: ${C0}" workflow_dispatch "$C0" "$DONE"
    on_prod 400
    on_request "$CHECKING" "$STAGING" "$PENDING" "$WAITING" "$WAITING" "$DEPLOYING" "$DONE"
}

# base with production already on C1 (run 490), so no deploy runs.
base_on_prod() {
    base "$@"
    cd_run 490 "Production: ${C1}" workflow_dispatch "$C1" "$DONE"
    : > "$STUB/deployments"
    on_prod 490
}

# A repo with no v* tag: C1, a server change with a green CI run, is on production.
base_untagged() {
    commit 'C0: init' "$ADR_PATH" >/dev/null
    C1="$(commit 'C1: feature')"
    pr "$C1" 101 'Show who changed a row' 11 "${1:-type-feature}"
    runs_of "$C1" '' "$(ci_row 7001 completed success)"
    cd_run 490 "Production: ${C1}" workflow_dispatch "$C1" "$DONE"
    on_prod 490
}

run_release() {
    local answers="$1"
    shift
    LAST_STATUS=0
    LAST_OUTPUT="$(cd "$CLONE" && printf '%b' "$answers" | "${TIMEOUT[@]}" env RELEASE_POLL_SECONDS=0 \
        RELEASE_NOTES_GRACE_SECONDS=5 "$@" "$RELEASE_SH" 2>&1)" || LAST_STATUS=$?
}

run_list() {
    LAST_STATUS=0
    LAST_OUTPUT="$(cd "$CLONE" && "${TIMEOUT[@]}" env RELEASE_POLL_SECONDS=0 "$RELEASE_SH" --list 2>&1 < /dev/null)" || LAST_STATUS=$?
}

# A run on a terminal (util-linux script), driven by what it prints, never by the clock:
# pty_start <command for /bin/sh>, then pty_wait_for <text> and pty_send <input>, then pty_end.
pty_start() {
    PTY_OUT="$T/pty.out"
    mkfifo "$T/pty.in"
    (cd "$CLONE" && SHELL=/bin/sh exec script -qfec "$1" "$PTY_OUT" < "$T/pty.in" > /dev/null 2>&1) &
    PTY_PID=$!
    exec 7> "$T/pty.in"
}
pty_wait_for() {
    local _
    for _ in $(seq 1 600); do
        if [ -f "$PTY_OUT" ] && grep -qF -- "$1" "$PTY_OUT"; then
            return 0
        fi
        sleep 0.1
    done
    LAST_OUTPUT="$(cat "$PTY_OUT" 2>/dev/null || true)"
    return 1
}
# A script that has ended already must not end this suite with SIGPIPE: the case then says what is wrong.
pty_send() { (trap '' PIPE; printf '%b' "$1" >&7) 2>/dev/null || true; }
pty_end() {
    exec 7>&-
    LAST_STATUS=0
    wait "$PTY_PID" || LAST_STATUS=$?
    PTY_PID=""
    LAST_OUTPUT="$(cat "$PTY_OUT")"
}

wait_for_file() {
    local _
    for _ in $(seq 1 300); do
        [ ! -f "$1" ] || return 0
        sleep 0.1
    done
    return 1
}

# run_in_background <answers> [env...] — release.sh with $! as its own process id, for a signal.
run_in_background() {
    printf '%b' "$1" > "$T/answers"
    shift
    (cd "$CLONE" && exec env RELEASE_POLL_SECONDS=0 RELEASE_NOTES_GRACE_SECONDS=5 "$@" "$RELEASE_SH" < "$T/answers" > "$T/out" 2>&1) &
    BG_PID=$!
}

# The pre-receive hook of a stopped push: it says it started, waits until the test stopped the
# script (at most 10 s), then refuses. $1 = yes also takes origin away.
slow_push_hook() {
    {
        printf '#!/bin/sh\ntouch "%s"\n' "$T/hook-started"
        [ "${1:-}" != yes ] || printf 'touch "%s"\n' "$STUB/origin-down"
        # shellcheck disable=SC2016 # the hook's own shell code, not this script's
        printf 'for _ in $(seq 1 100); do [ ! -f "%s" ] || break; sleep 0.1; done\nexit 1\n' "$STUB/killed"
    } > "$ORIGIN/hooks/pre-receive"
    chmod +x "$ORIGIN/hooks/pre-receive"
}

out_has() { grep -qF -- "$1" <<< "$LAST_OUTPUT"; }
out_line() { grep -n -m 1 -F -- "$1" <<< "$LAST_OUTPUT" | cut -d : -f 1; }
logged() { grep -qF -- "$1" "$STUB/calls.log"; }
log_count() { grep -c -- "$1" "$STUB/calls.log" || true; }
tag_of() { git -C "$ORIGIN" rev-parse --verify --quiet "$1^{commit}" || true; }
no_release() {
    [ "$(git -C "$ORIGIN" tag | grep -c .)" -eq 1 ] || fail 'no tag must be pushed'
    if logged 'release v'; then fail 'no release must be created'; fi
}
stopped() {
    [ "$LAST_STATUS" -eq 1 ] || fail "the script must stop with exit 1, got $LAST_STATUS"
    out_has "$1" || fail "the stop must say: $1"
    no_release
}
released() {
    [ "$LAST_STATUS" -eq 0 ] || fail "expected a release (exit 0), got exit $LAST_STATUS"
    [ "$(tag_of "$1")" = "$2" ] || fail "the tag $1 must point at $2"
    logged "release $1" || fail "the GitHub Release $1 must be created"
}

# --- Cases: the whole release -----------------------------------------------------------------------

new_case 'happy path behind a docs-only tip'
base
C2="$(commit 'C2: docs' docs/readme.md)"
runs_of "$C2" '' "$(gitleaks_row 7003)"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'no CI run (it changed only files CI ignores)' || fail 'the docs-only tip must be explained'
out_has "Release commit: $(git -C "$CLONE" rev-parse --short "$C1")" || fail 'the commit before the docs tip is the release commit'
[ "$(log_count request)" -eq 1 ] || fail 'production must be asked for once'
logged "request ${C1}" || fail 'the request must name the release commit, not the tip'
out_has 'https://github.com/koniecdev/LotroKoniecDev/actions/runs/500 → Review deployments → production → Approve and deploy' \
    || fail 'the owner must be told where to approve'
[ "$(grep -cF 'Now approve production in the browser' <<< "$LAST_OUTPUT")" -eq 1 ] || fail 'the approval must be asked for once'
out_has 'Ctrl-C stops only this script, not the run on GitHub' || fail 'the Ctrl-C note is missing'
out_has 'Releasing koniecdev/LotroKoniecDev as koniecdev.' || fail 'the repository and the login must be named'
out_has 'deploying to staging.' || fail 'the staging deploy must be shown'
[ "$(grep -cF 'Waiting for your approval.' <<< "$LAST_OUTPUT")" -eq 1 ] || fail 'a status that did not change must be printed once'
out_has 'deploying to production.' || fail 'the production deploy must be shown'
out_has "Production runs ${C1}." || fail 'production must be checked after the deploy'
for text in '- #101 Show who changed a row (closes #11)' 'Proposed version: v0.3.0 (minor; newest release: v0.2.1).' 'Writing the release notes in the background.'; do
    [ "$(out_line "$text")" -lt "$(out_line 'Asked for production')" ] || fail "this must come before the request: $text"
done
[ "$(git -C "$ORIGIN" cat-file -t v0.3.0)" = tag ] || fail 'the tag must be annotated'
[ "$(git -C "$ORIGIN" tag -l --format='%(contents:subject)' v0.3.0)" = v0.3.0 ] || fail 'the tag message must be v0.3.0'
grep -qF '**AI NOTES**' "$STUB/release-notes.md" || fail 'the AI notes must be published'
if out_has 'its release is not published' || out_has 'did not reach GitHub'; then
    fail 'a good release must not print the lines of a stopped publish'
fi
grep -qF 'You write the release notes' "$STUB/claude-stdin.txt" || fail 'the prompt file must reach claude on stdin'
if grep -qF '0.3.0' "$STUB/claude-stdin.txt"; then fail 'the notes must not learn the version: the owner can still change it'; fi
grep -qxF "Server images: sha-${C1:0:7}" "$STUB/claude-stdin.txt" || fail 'the input must name the images as CD names them'
grep -qF 'Closes #11 (type-feature): Show who changed a row' "$STUB/claude-stdin.txt" || fail 'the input must hold the change list'
grep -qF 'The editor shows the last author.' "$STUB/claude-stdin.txt" || fail 'the input must hold the Fix section'
[ "$(cat "$STUB/claude-args.txt")" = '[-p][--safe-mode][--tools][][--strict-mcp-config][--settings][{"permissions":{"deny":["Read"]}}][--no-session-persistence][--output-format][json]' ] \
    || fail "claude must run with exactly the planned flags, got $(cat "$STUB/claude-args.txt")"
[[ "$(cat "$STUB/claude-cwd.txt")" == */notes-cwd ]] || fail 'claude must start in its own empty folder'
pass 'a docs-only tip is skipped, production asked for and approved by the owner, the tag annotated, the release published'

new_case 'production already runs the release commit'
base_on_prod
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has "GitHub's newest good production deploy is of ${C1}, so no new deploy is asked for: https://github.com/koniecdev/LotroKoniecDev/actions/runs/490/job/490" \
    || fail 'the skip must be said, with what the script knows it from'
out_has 'A deploy by hand on the server leaves no record on GitHub.' || fail 'the limit of that knowledge must be said'
if logged request; then fail 'production must not be asked for'; fi
pass 'production already on the release commit: straight to the release'

new_case 'an image_tag run of the release commit on production'
base
cd_run 480 "Production: image sha-${C1:0:7}" workflow_dispatch "image:sha-${C1:0:7}" "$DONE"
: > "$STUB/deployments"
on_prod 480
push
run_release 'y\n'
released v0.3.0 "$C1"
logged "request ${C1}" || fail 'a rollback run puts the images next to another config, so it never counts as the release'
pass 'an image_tag run never counts as the release on production'

new_case 'a deploy that never started is newer than the good one'
base_on_prod
printf '8500\tnever\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
push
run_release 'y\n'
released v0.3.0 "$C1"
if logged request; then fail 'a rejected or replaced deploy changed nothing on the server'; fi
pass 'a rejected or replaced deploy says nothing about production'

new_case 'a deploy that started and failed is newer than the good one'
base_on_prod
printf '8500\tstarted\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
cd_run 300 'Production: image sha-abc1234' workflow_dispatch image:sha-abc1234 'status=completed conclusion=failure staging=success prod=failure steps=22 step=Deploy_the_monitoring'
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'The newest production deploy: Deploy to prod / Deploy image sha-abc1234 to production (Hetzner) (https://github.com/koniecdev/LotroKoniecDev/actions/runs/300/job/300), which started and has not succeeded, so GitHub does not say what production runs.' \
    || fail 'the unknown state must be said, with its run'
logged "request ${C1}" || fail 'a rollback with a red last step may have replaced the release, so a new deploy is needed'
pass 'a deploy that reached the server and did not succeed leaves production unknown'

new_case 'a deploy that still runs is newer than the good one'
base_on_prod
printf '8500\trunning\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
cd_run 300 'Production: image sha-abc1234' workflow_dispatch image:sha-abc1234 "$DEPLOYING"
push
run_release 'y\n'
released v0.3.0 "$C1"
logged "request ${C1}" || fail 'the deploy that runs can still replace the release, so the older record proves nothing'
pass 'a deploy that still runs leaves production unknown'

new_case 'production runs a newer commit'
base type-refactor
C2="$(commit 'C2: deployed while the script waited')"
git -C "$CLONE" push --quiet origin main:refs/heads/later 2>/dev/null
git -C "$CLONE" reset --quiet --hard "$C1"
push
cd_run 300 "Production: ${C2}" workflow_dispatch "$C2" "$DONE"
: > "$STUB/deployments"
on_prod 300
run_release '0.2.2\ny\n'
stopped "the newest production deploy is of ${C2}, which is newer than the release commit ${C1}"
if logged request; then fail 'a release must never take production back'; fi
if out_has 'First reject the run'; then fail 'nothing was asked for yet, so there is no run to reject'; fi
pass 'the script never moves production back to an older commit'

new_case 'production runs a newer commit through an image_tag run'
base
C2="$(commit 'C2: deployed while the script waited')"
git -C "$CLONE" push --quiet origin main:refs/heads/later 2>/dev/null
git -C "$CLONE" reset --quiet --hard "$C1"
push
cd_run 300 "Production: image sha-${C2:0:7}" workflow_dispatch "image:sha-${C2:0:7}" "$DONE"
: > "$STUB/deployments"
on_prod 300
run_release 'y\n'
stopped "the newest production deploy is of ${C2}, which is newer than the release commit ${C1}"
if logged request; then fail 'a release must never take production back'; fi
pass 'the script does not replace a newer commit that was deployed by its image tag'

new_case 'production runs a newer commit that came to GitHub after the start'
base
push
git clone --quiet "$ORIGIN" "$T/other" 2>/dev/null
git -C "$T/other" commit --quiet --allow-empty -m 'C2: merged while the script waited'
C2="$(git -C "$T/other" rev-parse HEAD)"
git -C "$T/other" push --quiet origin HEAD:refs/waiting/C2 2>/dev/null
cd_run 300 "Production: ${C2}" workflow_dispatch "$C2" "$DONE"
: > "$STUB/deployments"
on_prod 300
mkdir -p "$T/bin"
# C2 gets to main when the script reads production, which is after its first fetch.
cat > "$T/bin/gh" <<'STUB'
#!/usr/bin/env bash
[[ "$*" != *'/deployments?'* ]] || git -C "$ORIGIN_DIR" update-ref refs/heads/main refs/waiting/C2
exec "$STUB_GH" "$@"
STUB
chmod +x "$T/bin/gh"
run_release 'y\n' PATH="$T/bin:$PATH" STUB_GH="$BIN/gh" ORIGIN_DIR="$ORIGIN"
stopped "the newest production deploy is of ${C2}, which is newer than the release commit ${C1}"
if logged request; then fail 'a release must never take production back'; fi
pass 'the script fetches before it looks at the commit on production'

new_case 'a newer commit whose production deploy ended red'
base
C2="$(commit 'C2: deployed while the script waited')"
git -C "$CLONE" push --quiet origin main:refs/heads/later 2>/dev/null
git -C "$CLONE" reset --quiet --hard "$C1"
push
cd_run 300 "Production: ${C2}" workflow_dispatch "$C2" "$DONE"
printf '8500\tstarted\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
run_release 'y\n'
stopped "the newest production deploy is of ${C2}, which is newer than the release commit ${C1}"
if logged request; then fail 'a release must never take production back'; fi
pass 'a newer commit that may run on production is not replaced by an older one'

new_case 'the release commit itself whose production deploy ended red'
base
cd_run 300 "Production: ${C1}" workflow_dispatch "$C1" 'status=completed conclusion=failure staging=success prod=failure steps=22 step=Deploy_the_monitoring'
printf '8500\tstarted\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
push
run_release 'y\n'
released v0.3.0 "$C1"
logged "request ${C1}" || fail 'a red deploy of the release commit is no deploy of it'
pass 'a red deploy of the release commit is asked for again'

new_case 'a newer commit whose production deploy still runs'
base
C2="$(commit 'C2: deployed while the script waited')"
git -C "$CLONE" push --quiet origin main:refs/heads/later 2>/dev/null
git -C "$CLONE" reset --quiet --hard "$C1"
push
cd_run 300 "Production: ${C2}" workflow_dispatch "$C2" "$DEPLOYING"
printf '8500\trunning\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
run_release 'y\n'
stopped "the newest production deploy is of ${C2}, which is newer than the release commit ${C1}"
if logged request; then fail 'a release must never take production back'; fi
pass 'a newer commit that is going out is not replaced by an older one'

new_case 'a request for a newer commit goes out first'
base type-refactor
C2="$(commit 'C2: merged while the version question was open')"
git -C "$CLONE" push --quiet origin main:refs/heads/later 2>/dev/null
git -C "$CLONE" reset --quiet --hard "$C1"
push
cd_run 471 "Production: ${C2}" workflow_dispatch "$C2" "$WAITING"
# The owner lets the newer one go first (deploy_run=471), and then the script's own run reaches the gate.
on_request "$STAGING" "$PENDING" "$PENDING deploy_run=471" "$WAITING" "$DEPLOYING" "$DONE"
run_release '0.2.2\ny\n'
stopped "the newest production deploy is of ${C2}, which is newer than the release commit ${C1}"
out_has 'First reject the run that this script follows, because it could take production back: https://github.com/koniecdev/LotroKoniecDev/actions/runs/500 → Review deployments → Reject.' \
    || fail 'the request that still waits must be rejected, and the owner must be told'
if out_has 'Now approve production in the browser'; then fail 'the owner must never be asked to take production back'; fi
pass 'a newer commit that went out in front stops the script before the approval'

new_case 'the approval came before the script looked again'
base type-refactor
C2="$(commit 'C2: merged while the version question was open')"
git -C "$CLONE" push --quiet origin main:refs/heads/later 2>/dev/null
git -C "$CLONE" reset --quiet --hard "$C1"
push
cd_run 471 "Production: ${C2}" workflow_dispatch "$C2" "$WAITING"
# No read of the run ever sees it wait. The deploy itself then refuses the older commit, after the approval.
on_request "$STAGING" "$PENDING" "$PENDING deploy_run=471" "$DEPLOYING" \
    'status=completed conclusion=failure staging=success prod=failure steps=4 step=Resolve_the_serving_release'
run_release '0.2.2\ny\n'
stopped "the production deploy ended 'failure' at the step 'Resolve the serving release'"
pass 'an approval that is faster than the script cannot publish the older commit'

new_case 'a request that is followed while production deploys it'
base
cd_run 470 "Production: ${C1}" workflow_dispatch "$C1" "$DEPLOYING" "$DEPLOYING" "$DONE"
printf '8500\tstarted\n%s\n' "$(cat "$STUB/deployments")" > "$STUB/deployments.new"
mv "$STUB/deployments.new" "$STUB/deployments"
cd_run 300 "Production: ${C1}" workflow_dispatch "$C1" "$DEPLOYING"
push
run_release 'y\n'
released v0.3.0 "$C1"
if logged request; then fail 'the deploy that runs must be followed'; fi
if out_has 'does not say what production runs'; then fail 'a deploy that this script follows is no alarm'; fi
pass 'a new start during the deploy follows it without an alarm'

new_case 'two lost git fetches'
base
push
mkdir -p "$T/bin"
cat > "$T/bin/git" <<'STUB'
#!/usr/bin/env bash
if [ "$1" = fetch ]; then
    echo fetch >> "$STUB/fetches"
    if [ "$(($(grep -c . "$STUB/fetches") % 3))" -ne 0 ]; then
        echo 'fatal: the test lost this answer' >&2
        exit 1
    fi
fi
exec "$REAL_GIT" "$@"
STUB
chmod +x "$T/bin/git"
run_release 'y\n' PATH="$T/bin:$PATH" REAL_GIT="$(command -v git)"
released v0.3.0 "$C1"
if out_has 'the test lost this answer'; then fail 'a lost answer that a retry fixes is no news'; fi
pass 'two lost git fetches in a row do not stop the release'

new_case 'production cannot be read before the approval'
base
on_request "$STAGING" "$WAITING" "$DEPLOYING" "$DONE"
echo 1 > "$STUB/fail-deployments"
push
run_release 'y\n'
stopped 'the production deployments could not be read.'
if out_has 'Now approve production in the browser'; then fail 'without that answer a newer commit on production would go unseen'; fi
pass 'an unknown production is never approved over'

new_case 'production runs a commit this clone does not know'
base
cd_run 300 'Production: image sha-abc1234' workflow_dispatch image:sha-abc1234 "$DONE"
: > "$STUB/deployments"
on_prod 300
push
run_release 'y\n'
released v0.3.0 "$C1"
logged "request ${C1}" || fail 'production must be asked for'
pass 'an unknown commit on production does not stop the release'

new_case 'GitHub cannot be asked for the newest commits before the deploy'
base
push
echo 2 > "$STUB/uploadpack-budget"
run_release 'y\n' "${ORIGIN_SWITCH[@]}"
stopped 'git fetch failed.'
if logged request; then fail 'without the fetch a newer commit on production would go unseen'; fi
pass 'a failed fetch stops the script before it asks for production'

new_case 'the newest tag is already on the tip'
base
git -C "$CLONE" tag -a v0.2.2 -m v0.2.2 "$C1"
C2="$(commit 'C2: docs' docs/readme.md)"
runs_of "$C2" '' "$(gitleaks_row 7003)"
push
run_release 'y\n'
[ "$LAST_STATUS" -eq 0 ] || fail "nothing new must exit 0, got $LAST_STATUS"
out_has 'Nothing new to release' || fail 'it must say there is nothing new'
[ ! -f "$STUB/claude-stdin.txt" ] || fail 'no notes call when there is nothing to release'
[ "$(log_count .)" -eq 0 ] || fail 'nothing must be written'
pass 'with the newest tag on the last deployable commit, nothing is done'

# --- Cases: --list -----------------------------------------------------------------------------------

new_case '--list'
base
C2="$(commit 'C2: the app' src/Player/App.cs)"
pr "$C2" 102 'M4-20: The app has a new button' 12 type-feature
runs_of "$C2" '' "$(ci_row 7005 in_progress '')"
git -C "$CLONE" tag -a desktop-v0.4.0 -m desktop-v0.4.0 "$C1"
push
run_list
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
out_has '- #101 Show who changed a row (closes #11)' || fail 'the server change must be listed'
out_has '- #102 M4-20: The app has a new button (closes #12)' || fail 'the list goes up to the tip, whatever its CI says'
out_has 'Proposed version: v0.3.0 (minor; newest release: v0.2.1).' || fail 'the number must be shown'
out_has 'The desktop app or the patcher changed since desktop-v0.4.0.' || fail 'the app line must be shown'
if out_has 'Releasing '; then fail '--list releases nothing, so it must not say so'; fi
[ "$(log_count .)" -eq 0 ] || fail 'nothing may be started, tagged or published'
[ ! -f "$STUB/claude-stdin.txt" ] || fail 'claude must not be called'
[ -z "$(git -C "$ORIGIN" tag --list 'v0.3*')" ] || fail 'no tag must be made'
pass 'the list, the number and the app line are shown, and nothing else happens'

new_case '--list with nothing new'
base
git -C "$CLONE" tag -a v0.2.2 -m v0.2.2 "$C1"
push
run_list
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
out_has 'No changes since v0.2.2.' || fail 'it must say there is nothing new'
out_has 'no release is proposed (newest release: v0.2.2)' || fail 'no number must be proposed'
if out_has 'The desktop app or the patcher changed'; then fail 'there is no app release to compare with'; fi
pass 'an empty list says so'

# --- Cases: CI and the release commit ------------------------------------------------------------------

new_case 'red CI'
base
runs_of "$C1" '' "$(ci_row 7001 completed failure)" "$(gitleaks_row 7002)"
push
run_release 'y\n'
stopped "CI of ${C1} ended 'failure': https://ci/7001"
if logged request; then fail 'production must not be asked for'; fi
pass 'red CI stops before any deploy, with the run URL'

new_case 'CI cancelled by a newer push'
base
runs_of "$C1" '' "$(ci_row 7001 completed cancelled)" "$(gitleaks_row 7002)"
push
run_release 'y\n'
stopped 'A newer push to main does that. Start this script again'
if logged request; then fail 'production must not be asked for'; fi
pass 'a cancelled CI stops the release and says why'

new_case 'CI still running'
base
runs_of "$C1" .1 "$(ci_row 7001 in_progress '')" "$(gitleaks_row 7002)"
runs_of "$C1" .2 "$(ci_row 7001 in_progress '')" "$(gitleaks_row 7002)"
runs_of "$C1" .3 "$(ci_row 7001 completed success)" "$(gitleaks_row 7002)"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has ': in_progress (https://ci/7001).' || fail 'the wait for CI must be shown'
pass 'the script waits for the release commit CI to finish'

new_case 'CI passed on the second run'
base
runs_of "$C1" '' "$(ci_row 7009 completed success)" "$(ci_row 7001 completed failure)" "$(gitleaks_row 7002)"
push
run_release 'y\n'
released v0.3.0 "$C1"
pass 'the newest CI run of the commit counts'

new_case 'a code tip whose CI run appears on the second read'
base
C2="$(commit 'C2: code')"
pr "$C2" 102 'Another feature' 12 type-feature
runs_of "$C2" .1 "$(gitleaks_row 7004)"
runs_of "$C2" .2 "$(gitleaks_row 7004)" "$(ci_row 7005 completed success)"
push
run_release 'y\n'
released v0.3.0 "$C2"
pass 'a commit with only a gitleaks run is read twice before it counts as docs-only'

new_case 'no runs yet'
base
C2="$(commit 'C2: code')"
pr "$C2" 102 'Another feature' 12 type-feature
runs_of "$C2" .1
runs_of "$C2" .2
runs_of "$C2" .3 "$(gitleaks_row 7004)" "$(ci_row 7005 completed success)"
push
run_release 'y\n'
released v0.3.0 "$C2"
out_has 'no CI or gitleaks run yet, waiting for GitHub.' || fail 'the wait must be shown'
pass 'a commit with no runs yet is waited for'

new_case 'a commit that skips Actions'
base_on_prod
C2="$(commit 'C2: notes [skip ci]')"
runs_of "$C2" ''
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'its message skips GitHub Actions' || fail 'the skip marker must be named'
pass 'a commit whose message skips Actions is stepped over'

new_case 'a commit that only speaks of the skip-checks trailer'
base
C2="$(commit $'C2: code\n\nskip-checks: true is a trailer.\nGitHub also knows skip-checks: true')"
pr "$C2" 102 'Another feature' 12 type-feature
runs_of "$C2" .1
runs_of "$C2" .2 "$(gitleaks_row 7004)" "$(ci_row 7005 completed success)"
push
run_release 'y\n'
released v0.3.0 "$C2"
pass 'a commit is stepped over only when the trailer is a line of its own'

new_case 'a release commit without ADR-0070'
commit 'C0: init' >/dev/null
git -C "$CLONE" tag -a v0.0.9 -m v0.0.9
C1="$(commit 'C1: old')"
runs_of "$C1" '' "$(ci_row 7001 completed success)" "$(gitleaks_row 7002)"
push
run_release 'y\n'
stopped 'does not contain ADR-0070'
[ "$(log_count .)" -eq 0 ] || fail 'nothing must be written'
pass 'a release commit without ADR-0070 is never tagged'

new_case 'each marker that skips Actions'
base_on_prod
for marker in '[ci skip]' '[no ci]' '[skip actions]' '[actions skip]' '[Skip CI]' $'\n\nskip-checks: true' $'\n\nskip-checks:true'; do
    c="$(commit "Notes ${marker}")"
    runs_of "$c" ''
done
push
run_release 'y\n'
released v0.3.0 "$C1"
[ "$(grep -cF 'its message skips GitHub Actions' <<< "$LAST_OUTPUT")" -eq 7 ] || fail 'every marker must be named'
pass 'a commit is stepped over for every marker GitHub knows'

new_case 'the newest tag is on the tip itself'
base
git -C "$CLONE" tag -a v0.2.2 -m v0.2.2 "$C1"
push
run_release 'y\n'
[ "$LAST_STATUS" -eq 0 ] || fail "nothing new must exit 0, got $LAST_STATUS"
out_has 'Nothing new to release: no deployable commit on main since v0.2.2.' || fail 'it must say there is nothing new'
pass 'with no commit after the newest tag, nothing is done'

for works in 0 1; do
    new_case "the runs of the release commit cannot be read after ${works} answer(s)"
    base
    echo "$works" > "$STUB/fail-commit-runs"
    push
    run_release 'y\n'
    stopped "the runs of ${C1} could not be read."
    if logged request; then fail 'nothing must be deployed'; fi
    pass 'an unknown CI result stops the release'
done

new_case 'the first release'
base_untagged
push
run_release 'y\n'
released v0.1.0 "$C1"
out_has 'Proposed version: v0.1.0 (minor; newest release: none).' || fail 'the proposal must say that there is no release yet'
grep -qxF 'Previous release: none' "$STUB/claude-stdin.txt" || fail 'the notes must know that there is no release yet'
pass 'with no v* tag the whole history is the release'

new_case 'a typed first version'
base_untagged type-refactor
push
run_release '0.0.1\ny\n'
released v0.0.1 "$C1"
out_has 'so no release is proposed (newest release: none).' || fail 'the script must say that there is no release yet'
out_has '(the next patch is 0.0.1, the next minor 0.1.0)' || fail 'with no tag the numbers start at 0.0.0'
pass 'with no v* tag a typed version is taken'

new_case 'only docs and no v* tag'
C0="$(commit 'C0: init' "$ADR_PATH")"
runs_of "$C0" '' "$(gitleaks_row 7000)"
push
run_release 'y\n'
[ "$LAST_STATUS" -eq 0 ] || fail "nothing new must exit 0, got $LAST_STATUS"
out_has 'no deployable commit on main since the start of the history.' || fail 'it must say where it looked'
pass 'with no v* tag and no CI run there is nothing to release'

# --- Cases: production ---------------------------------------------------------------------------------

new_case 'a request that is not finished'
base
cd_run 470 "Production: ${C1}" workflow_dispatch "$C1" "$WAITING" "$WAITING" "$DEPLOYING" "$DONE"
push
run_release 'y\n'
released v0.3.0 "$C1"
if logged request; then fail 'the unfinished request must be followed, not repeated'; fi
out_has 'actions/runs/470 → Review deployments' || fail 'the approval must point at that run'
pass 'an unfinished request for the commit is followed'

new_case 'a request without a commit, for the release commit'
base
cd_run 470 'Production: the newest green commit on main' workflow_dispatch "$C1" "$CHECKING" "$CHECKING" "$STAGING" "$WAITING" "$DEPLOYING" "$DONE"
push
run_release 'y\n'
released v0.3.0 "$C1"
if logged request; then fail 'the request the owner made in the browser must be followed'; fi
out_has 'waiting to see which commit this request deploys.' || fail 'the wait for its commit must be shown'
pass 'a browser request that named no commit is followed when it deploys the release commit'

new_case 'a request without a commit, for another commit'
base
cd_run 470 'Production: the newest green commit on main' workflow_dispatch "$C0" "$WAITING"
push
run_release 'y\n'
released v0.3.0 "$C1"
logged "request ${C1}" || fail 'a request for another commit must not be taken for this one'
out_has 'Another run holds production. Reject it in the browser (Review deployments → Reject), or approve it to let it go first: https://github.com/koniecdev/LotroKoniecDev/actions/runs/470' \
    || fail 'the run that holds production must be named'
pass 'a request for another commit is not followed, and the run that holds production is named'

new_case 'a request without a commit that was refused'
base
cd_run 470 'Production: the newest green commit on main' workflow_dispatch "$C1" "$CHECKING" 'status=completed conclusion=failure'
push
run_release 'y\n'
released v0.3.0 "$C1"
logged "request ${C1}" || fail 'a refused request deploys nothing, so a new one is needed'
pass 'a browser request that ended without a deploy is not followed'

new_case 'a rollback waits at the gate'
base
cd_run 471 'Production: image sha-abc1234' workflow_dispatch image:sha-abc1234 "$WAITING"
on_request "$STAGING" "$PENDING" "$PENDING" "$WAITING" "$DEPLOYING" "$DONE"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'let it go first: https://github.com/koniecdev/LotroKoniecDev/actions/runs/471' || fail 'the waiting rollback must be named'
[ "$(cat "$STUB/runs/471/state")" = "$WAITING" ] || fail 'the rollback must be left alone'
pass 'a rollback that waits is named and left to the owner'

new_case 'another deploy is running'
base
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'actions/runs/500: another production deploy is running.' || fail 'a pending job with nobody at the gate waits for a running deploy'
pass 'a pending production job is explained'

new_case 'the request is refused'
base
touch "$STUB/request-fail"
push
run_release 'y\n'
stopped 'GitHub refused to start the deploy'
out_has "Run workflow → branch main, commit ${C1}" || fail 'the browser steps must give the full commit'
pass 'a refused request stops with the browser steps'

new_case 'no link to the run'
base
touch "$STUB/no-run-link"
push
run_release 'y\n'
stopped 'GitHub took the request but returned no link to its run. Start this script again'
run_release 'y\n'
released v0.3.0 "$C1"
[ "$(log_count request)" -eq 1 ] || fail 'the second start must find the first request'
pass 'a request with no link stops, and a new start follows it'

new_case 'the owner rejects'
base
on_request "$STAGING" "$WAITING" "$REJECTED"
push
run_release 'y\n'
stopped 'the production deploy was rejected, or it never started'
out_has 'Start this script again to ask for a new deploy.' || fail 'the way on must be said'
on_request "$WAITING" "$DEPLOYING" "$DONE"
run_release 'y\n'
released v0.3.0 "$C1"
[ "$(log_count request)" -eq 2 ] || fail 'a new start must ask for a new deploy'
pass 'a rejection stops with no tag, and a new start asks again'

new_case 'the run is cancelled at the gate'
base
on_request "$STAGING" "$WAITING" "$CANCELLED"
push
run_release 'y\n'
stopped 'the production deploy was cancelled before it started'
pass 'a cancelled request stops with no tag'

new_case 'a red staging deploy'
base
on_request "$STAGING" 'status=completed conclusion=failure staging=failure prod=skipped step=Smoke_the_public_origins'
push
run_release 'y\n'
stopped "ended before production: the job 'Deploy to staging / Deploy sha-${C1:0:7} to staging (Hetzner)' ended 'failure' (step: Smoke the public origins)."
if out_has 'rejected'; then fail 'a red staging deploy is no rejection'; fi
pass 'a red staging deploy names the staging job and its step'

new_case 'a newer merge replaced the staging deploy'
base
on_request "$CHECKING" 'status=completed conclusion=cancelled staging=cancelled prod=skipped'
push
run_release 'y\n'
stopped "to staging (Hetzner)' ended 'cancelled' (step: none)."
pass 'a cancelled staging deploy stops and names the job'

new_case 'the gate refuses the request'
base
on_request "$CHECKING" 'status=completed conclusion=failure'
push
run_release 'y\n'
stopped "the job 'CI gate (deploy candidate)' ended 'failure' (step: Evaluate trigger & CI conclusion)."
pass 'a refused request names the gate'

new_case 'a red rollout'
base
on_request "$WAITING" "$DEPLOYING" 'status=completed conclusion=failure staging=success prod=failure steps=14 step=Smoke_the_public_origins'
echo sleep > "$STUB/claude-mode"
push
run_release 'y\n'
stopped "the production deploy ended 'failure' at the step 'Smoke the public origins'"
wait_for_file "$STUB/claude.pid" || fail 'the notes call must have started'
pid="$(cat "$STUB/claude.pid")"
sleep 0.5
if kill -0 "$pid" 2>/dev/null; then
    fail 'the background notes call must be stopped when the script exits'
fi
echo ok > "$STUB/claude-mode"
on_request "$WAITING" "$DEPLOYING" "$DONE"
run_release 'y\n'
released v0.3.0 "$C1"
[ "$(log_count request)" -eq 2 ] || fail 'a new start after a red deploy must ask again, not stop at the old run'
pass 'a red rollout names its step and stops the notes call, and a new start asks again'

new_case 'a red monitoring step'
base
on_request "$WAITING" "$DEPLOYING" 'status=completed conclusion=failure staging=success prod=failure steps=22 step=Deploy_the_monitoring'
push
run_release 'y\n'
stopped "at the step 'Deploy the monitoring'"
if out_has 'rolled back'; then fail 'the app was not rolled back, so the script must not say so'; fi
pass 'a red monitoring step is named, with no word about a rollback'

new_case 'a rollout cancelled half-way'
base
on_request "$WAITING" "$DEPLOYING" 'status=completed conclusion=cancelled staging=success prod=cancelled steps=6'
push
run_release 'y\n'
stopped "the production deploy ended 'cancelled' at the step 'unknown':"
pass 'a rollout that ran steps and was cancelled is not called "before it started"'

new_case 'a rollout cancelled inside a step'
base
on_request "$WAITING" "$DEPLOYING" 'status=completed conclusion=cancelled staging=success prod=cancelled steps=6 step=Smoke_the_public_origins'
push
run_release 'y\n'
stopped "the production deploy ended 'cancelled' at the step 'Smoke the public origins':"
pass 'a cancelled step is named'

new_case 'the time before staging'
base
on_request "$CHECKING" "$CHECKING" "$STAGING" "$WAITING" "$DEPLOYING" "$DONE"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'checking the commit and its images.' || fail 'the time before staging must be shown'
[ "$(out_line 'checking the commit and its images.')" -lt "$(out_line 'deploying to staging.')" ] || fail 'staging comes after the images'
pass 'the wait before staging says what the run does'

new_case 'production skipped while the run goes on'
base
on_request "$CHECKING" 'status=in_progress staging=failure prod=skipped step=Smoke_the_public_origins'
push
run_release 'y\n'
stopped "ended before production: the job 'Deploy to staging / Deploy sha-${C1:0:7} to staging (Hetzner)' ended 'failure'"
pass 'a skipped production job ends the wait at once'

new_case 'production skipped with no red job'
base
on_request "$CHECKING" 'status=completed conclusion=success staging=success prod=skipped'
push
run_release 'y\n'
stopped "ended before production: the job 'unknown' ended 'unknown' (step: none)."
pass 'a production job skipped by its own condition stops the script'

new_case 'a production job in a state the script does not know'
base
on_request "$STAGING" 'status=in_progress staging=success prod=queued' "$WAITING" "$DEPLOYING" "$DONE"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'actions/runs/500: the production job is queued.' || fail 'the state must be shown'
pass 'any other state is shown and waited for'

new_case 'the followed run itself waits'
base
on_request "$STAGING" 'status=waiting staging=success prod=pending' "$WAITING" "$DEPLOYING" "$DONE"
push
run_release 'y\n'
released v0.3.0 "$C1"
if out_has 'Another run holds production'; then fail 'the run the script follows is not another run'; fi
pass 'the script never tells the owner to reject the run it follows'

new_case 'nobody can say which run holds production'
base
echo 1 > "$STUB/fail-cd-runs"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'actions/runs/500: another production deploy is running.' || fail 'the wait must be shown'
pass 'a lost answer about the holder does not end the wait'

new_case 'production never had a deploy'
base
: > "$STUB/deployments"
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'The newest production deploy: nothing (no production deployment ever reached the server).' || fail 'an empty production must be named, with no empty link'
logged "request ${C1}" || fail 'production must be asked for'
pass 'the first production deploy is asked for'

new_case 'the deployments listing asks for production only'
base
push
mkdir -p "$T/bin"
cat > "$T/bin/gh" <<'STUB'
#!/usr/bin/env bash
if [[ "$*" == *'/deployments?'* ]] && [[ "$*" != *'/deployments?environment=production&'* ]]; then
    echo 'the listing holds the deployments of staging too' >&2
    exit 1
fi
exec "$STUB_GH" "$@"
STUB
chmod +x "$T/bin/gh"
run_release 'y\n' PATH="$T/bin:$PATH" STUB_GH="$BIN/gh"
released v0.3.0 "$C1"
pass 'a staging deploy never counts as what production runs'

new_case 'the record of the first deploy never comes'
base
: > "$STUB/deployments"
echo 99 > "$STUB/late-record"
push
run_release 'y\n'
stopped 'the newest production deploy is nothing (no production deployment ever reached the server). Nothing is tagged.'
pass 'a deploy with no record is not tagged'

new_case 'a production deployment that links no job'
base
: > "$STUB/deployments"
on_prod nojob
push
run_release 'y\n'
released v0.3.0 "$C1"
out_has 'The newest production deploy: deployment 8000, which names no job (https://deploy.example.invalid/1).' || fail 'such a deployment must be named'
logged "request ${C1}" || fail 'it never counts as the release commit'
pass 'a deployment that links no job never counts as the release'

for kind in deployments statuses job; do
    new_case "production cannot be read (${kind})"
    base
    echo 0 > "$STUB/fail-${kind}"
    push
    run_release 'y\n'
    [ "$LAST_STATUS" -eq 1 ] || fail "the script must stop with exit 1, got $LAST_STATUS"
    case "$kind" in
        deployments) out_has 'the production deployments could not be read.' || fail 'the stop must say why' ;;
        statuses) out_has 'the statuses of deployment 8000 could not be read.' || fail 'the stop must say why' ;;
        job) out_has 'the deploy job of the newest production deployment could not be read' || fail 'the stop must say why' ;;
    esac
    if logged request; then fail 'an unknown production must never be deployed over'; fi
    no_release
    pass 'an unknown production stops the script before any deploy'
done

new_case 'the CD runs cannot be read'
base
echo 0 > "$STUB/fail-cd-runs"
push
run_release 'y\n'
stopped 'the CD runs could not be read.'
if logged request; then fail 'a second request could be made next to an unfinished one'; fi
pass 'an unknown list of requests stops the script'

for kind in run-jobs run; do
    new_case "a request that named no commit cannot be read (${kind})"
    base
    cd_run 470 'Production: the newest green commit on main' workflow_dispatch "$C1" "$CHECKING"
    if [ "$kind" = run ]; then echo 99 > "$STUB/get-fail"; else echo 0 > "$STUB/fail-run-jobs"; fi
    push
    run_release 'y\n'
    if [ "$kind" = run ]; then stopped 'CD run 470 could not be read.'; else stopped 'the jobs of CD run 470 could not be read.'; fi
    if logged request; then fail 'a second request could be made next to an unfinished one'; fi
    pass 'an unknown request stops the script'
done

new_case 'the jobs of the followed run cannot be read'
base
echo 0 > "$STUB/fail-run-jobs"
push
run_release 'y\n'
stopped 'the jobs of CD run 500 could not be read.'
pass 'jobs that cannot be read stop the script'

new_case 'the pause between two status checks'
base
push
mkdir -p "$T/bin"
cat > "$T/bin/sleep" <<'STUB'
#!/usr/bin/env bash
echo "$1" >> "$STUB/sleeps"
[ "$1" = 7 ] || exec "$REAL_SLEEP" "$@"
STUB
chmod +x "$T/bin/sleep"
run_release 'y\n' RELEASE_POLL_SECONDS=7 PATH="$T/bin:$PATH" REAL_SLEEP="$(command -v sleep)"
released v0.3.0 "$C1"
grep -qxF 7 "$STUB/sleeps" || fail 'the script must pause RELEASE_POLL_SECONDS between two status checks'
pass 'the script waits between two status checks'

new_case 'the deployment record comes late'
base
echo 1 > "$STUB/late-record"
push
run_release 'y\n'
released v0.3.0 "$C1"
[ "$(cat "$STUB/late-record")" -eq 0 ] || fail 'the first read must have missed the record'
pass 'production is read again when the record is a moment late'

new_case 'a later deploy replaced the release'
base
cd_run 300 'Production: image sha-abc1234' workflow_dispatch image:sha-abc1234 "$DONE"
on_request "$WAITING" "$DEPLOYING" "$DONE deploy_run=300"
push
run_release 'y\n'
stopped 'but GitHub does not say that production runs it now: the newest production deploy is Deploy to prod / Deploy image sha-abc1234 to production (Hetzner) (https://github.com/koniecdev/LotroKoniecDev/actions/runs/300/job/300). Nothing is tagged.'
pass 'the release is not tagged when production no longer runs it'

new_case 'GitHub does not answer twice in a row'
base
echo 2 > "$STUB/get-fail"
push
run_release 'y\n'
released v0.3.0 "$C1"
pass 'two lost answers do not end the wait'

new_case 'GitHub does not answer at all'
base
echo 99 > "$STUB/get-fail"
push
run_release 'y\n'
stopped 'CD run 500 could not be read.'
pass 'a read that fails three times stops the script'

# --- Cases: the number -----------------------------------------------------------------------------------

new_case 'nothing raises the number'
base type-refactor
push
run_release '\n'
[ "$LAST_STATUS" -eq 0 ] || fail "Enter at the version question must stop with exit 0, got $LAST_STATUS"
out_has 'No change raises the version number, so no release is proposed (newest release: v0.2.1).' || fail 'the script must say no release is proposed'
out_has '(the next patch is 0.2.2, the next minor 0.3.0)' || fail 'the question must show the next numbers'
out_has 'Stopped. Nothing was deployed or tagged.' || fail 'the stop must say that nothing happened'
if logged request; then fail 'Enter must stop before any deploy'; fi
[ ! -f "$STUB/claude-stdin.txt" ] || fail 'no notes call before a version is known'
no_release
run_release '0.2.2\ny\n'
released v0.2.2 "$C1"
logged "request ${C1}" || fail 'a typed version releases as usual'
pass 'when nothing raises the number, Enter stops before any deploy, and a typed version releases'

new_case 'a typed version that is not higher'
base_on_prod type-refactor
push
run_release '0.2.1\nabc\n0.1.9\n\n'
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
out_has '0.2.1 is not above the newest release, v0.2.1.' || fail 'the same version must be refused'
out_has "'abc' is not a version like 0.3.0." || fail 'a non-version must be refused'
out_has '0.1.9 is not above the newest release' || fail 'a lower version must be refused'
no_release
pass 'a typed version that is not above the newest tag is refused'

new_case 'no answer at the version question'
base type-refactor
push
run_release ''
[ "$LAST_STATUS" -eq 0 ] || fail "no answer at the version question must exit 0, got $LAST_STATUS"
out_has 'Stopped. Nothing was deployed or tagged.' || fail 'it must stop'
if logged request; then fail 'nothing must be deployed'; fi
no_release
pass 'a closed input at the version question stops with no deploy and no tag'

new_case 'an Enter typed while CI runs, before the version question'
base type-refactor
for i in 1 2 3 4; do
    runs_of "$C1" ".$i" "$(ci_row 7001 in_progress '')" "$(gitleaks_row 7002)"
done
runs_of "$C1" .5 "$(ci_row 7001 completed success)" "$(gitleaks_row 7002)"
push
pty_start "env PATH='$PATH' HOME='$HOME' RELEASE_POLL_SECONDS=1 RELEASE_NOTES_GRACE_SECONDS=5 '$RELEASE_SH'"
pty_wait_for ': in_progress (https://ci/7001).' || fail 'the wait for CI must start'
pty_send '\n'
pty_wait_for 'or press Enter to stop:' || fail 'the version question must be reached'
pty_send '0.2.2\n'
pty_wait_for 'y = publish' || { pty_end; fail 'an Enter typed before the question must not answer it'; }
pty_send 'q\n'
pty_end
logged "request ${C1}" || fail 'the version typed at the question must be taken'
no_release
pass 'an Enter typed before the version question does not stop the release'

new_case 'change the version'
base_on_prod
push
run_release 'v\n0.2.0\nv\n1.0.0\ny\n'
released v1.0.0 "$C1"
out_has '0.2.0 is not above the newest release' || fail 'a lower version must be refused'
pass 'v refuses a lower version and accepts a typed 1.0.0'

new_case 'a typed version with a part above nine'
base_on_prod type-refactor
git -C "$CLONE" tag -a v0.9.3 -m v0.9.3 "$C0"
push
run_release '0.10.0\ny\n'
[ "$LAST_STATUS" -eq 0 ] || fail "0.10.0 is above 0.9.3, so it must be released, got exit $LAST_STATUS"
[ "$(tag_of v0.10.0)" = "$C1" ] || fail 'the tag v0.10.0 must point at the release commit'
pass 'versions are compared as numbers'

new_case 'a typed patch above nine'
base_on_prod type-refactor
git -C "$CLONE" tag -a v0.2.9 -m v0.2.9 "$C0"
push
run_release '0.2.10\ny\n'
[ "$LAST_STATUS" -eq 0 ] || fail "0.2.10 is above 0.2.9, so it must be released, got exit $LAST_STATUS"
[ "$(tag_of v0.2.10)" = "$C1" ] || fail 'the tag v0.2.10 must point at the release commit'
pass 'the patch part is compared as a number too'

new_case 'a version typed with its v'
base_on_prod type-refactor
push
run_release 'v0.2.2\ny\n'
released v0.2.2 "$C1"
pass 'v0.2.2 is taken as 0.2.2'

new_case 'a typed version with a leading zero or two parts'
base_on_prod type-refactor
push
run_release '0.03.0\n01.0.0\n0.3\n\n'
[ "$LAST_STATUS" -eq 0 ] || fail "expected exit 0, got $LAST_STATUS"
for answer in 0.03.0 01.0.0 0.3; do
    out_has "'${answer}' is not a version like 0.3.0." || fail "${answer} must be refused: a tag of that form is never found as a release again"
done
no_release
pass 'a version that the script would not find again as a tag is refused'

new_case 'the newest tag is found by its number'
base_on_prod type-refactor
git -C "$CLONE" tag -a v0.9.0 -m v0.9.0 "$C0"
git -C "$CLONE" tag -a v0.10.0 -m v0.10.0 "$C0"
push
run_release '\n'
out_has 'no release is proposed (newest release: v0.10.0).' || fail 'v0.10.0 is newer than v0.9.0'
pass 'v0.10.0 is newer than v0.9.0'

new_case 'the next numbers after 1.0'
base type-refactor
git -C "$CLONE" tag -a v1.2.3 -m v1.2.3 "$C0"
push
run_release '\n'
[ "$LAST_STATUS" -eq 0 ] || fail "Enter at the version question must stop with exit 0, got $LAST_STATUS"
out_has 'no release is proposed (newest release: v1.2.3)' || fail 'the newest release must be v1.2.3'
out_has '(the next patch is 1.2.4, the next minor 1.3.0)' || fail 'the next numbers must keep the major number'
pass 'after 1.0 the version question shows the next numbers of the same major'

new_case 'the change list cannot be built'
base
touch "$STUB/pulls-fail"
push
run_release 'y\n'
stopped 'the change list could not be built'
if logged request; then fail 'nothing must be deployed before the change list exists'; fi
pass 'a change list that cannot be built stops before any deploy'

# --- Cases: the last prompt --------------------------------------------------------------------------------

new_case 'only y publishes'
base_on_prod
push
run_release '\nn\nyes\nY\nq\n'
[ "$LAST_STATUS" -eq 0 ] || fail "q must exit 0, got $LAST_STATUS"
out_has 'Type y to publish.' || fail 'an empty line must ask again'
for answer in n yes Y; do
    out_has "Unknown answer '${answer}'." || fail "${answer} must be an unknown answer"
done
out_has 'Stopped. Nothing was tagged or published.' || fail 'q must say nothing was done'
no_release
pass 'an empty line, n, yes and Y ask again; q stops with no tag'

new_case 'no answer at the prompt'
base_on_prod
push
run_release ''
stopped 'No answer: stopping. Nothing was tagged or published.'
pass 'no answer at all publishes nothing'

new_case 'a y typed twice while the script waits for the approval'
base
on_request "$WAITING" "after=typed ${DEPLOYING}" "$DONE"
push
pty_start "env PATH='$PATH' HOME='$HOME' RELEASE_POLL_SECONDS=1 RELEASE_NOTES_GRACE_SECONDS=5 '$RELEASE_SH'"
pty_wait_for 'Waiting for your approval.' || fail 'the wait for the approval must start'
pty_send 'y\ny\n'
touch "$STUB/typed"
pty_wait_for 'y = publish' || fail 'the last prompt must be reached'
pty_send 'q\n'
pty_end
if logged 'release v'; then fail 'every line typed before the notes are shown must be thrown away, not only the first'; fi
out_has '**AI NOTES**' || fail 'the stub claude must write the notes: a test must never reach the real one'
out_has 'Stopped. Nothing was tagged or published.' || fail 'the q typed after the prompt must stop it'
no_release
pass 'a y typed before the notes are shown never publishes'

new_case 'no answer at the new version'
base_on_prod
push
run_release 'v\n'
stopped 'No answer: stopping. Nothing was tagged or published.'
pass 'a closed input at the new version leads back to the last prompt, which stops'

new_case 'Ctrl-D and a y typed while the script waits for the approval'
base
on_request "$WAITING" "after=typed ${DEPLOYING}" "$DONE"
push
pty_start "env PATH='$PATH' HOME='$HOME' RELEASE_POLL_SECONDS=1 RELEASE_NOTES_GRACE_SECONDS=5 '$RELEASE_SH'"
pty_wait_for 'Waiting for your approval.' || fail 'the wait for the approval must start'
pty_send '\004y\n'
touch "$STUB/typed"
pty_wait_for 'y = publish' || fail 'the last prompt must be reached'
pty_send 'q\n'
pty_end
if logged 'release v'; then fail 'a y typed before the notes are shown must never publish, a Ctrl-D before it included'; fi
out_has 'Stopped. Nothing was tagged or published.' || fail 'the q typed after the prompt must stop it'
no_release
pass 'a y typed after a Ctrl-D never publishes either'

new_case 'a y with no Enter typed while the script waits for the approval'
base
on_request "$WAITING" "after=typed ${DEPLOYING}" "$DONE"
push
pty_start "env PATH='$PATH' HOME='$HOME' RELEASE_POLL_SECONDS=1 RELEASE_NOTES_GRACE_SECONDS=5 '$RELEASE_SH'"
pty_wait_for 'Waiting for your approval.' || fail 'the wait for the approval must start'
pty_send 'y'
touch "$STUB/typed"
pty_wait_for 'y = publish' || fail 'the last prompt must be reached'
pty_send '\nq\n'
pty_end
if logged 'release v'; then fail 'the terminal keeps a line that has no Enter yet, and it must not join the answer to the prompt'; fi
out_has 'Type y to publish.' || fail 'the Enter alone must ask again'
no_release
pass 'a y typed with no Enter does not join the answer to the prompt'

# --- Cases: the notes ----------------------------------------------------------------------------------------

new_case 'the claude call fails'
base_on_prod
push
echo exit1 > "$STUB/claude-mode"
run_release 'y\n'
released v0.3.0 "$C1"
grep -qF '> The AI release notes failed (the claude call exited with 1)' "$STUB/release-notes.md" || fail 'the raw notes must say why'
out_has 'The claude call said: claude: not signed in' || fail 'the terminal must show what went wrong'
if grep -qF 'not signed in' "$STUB/release-notes.md"; then fail 'what the call said must never be published: it can name the account'; fi
grep -qF -- '- #101 Show who changed a row (closes #11)' "$STUB/release-notes.md" || fail 'the raw list must be the notes'
pass 'a failed claude call gives the raw list and the release goes on'

new_case 'an answer with no heading'
base_on_prod
push
echo noheading > "$STUB/claude-mode"
run_release 'y\n'
released v0.3.0 "$C1"
grep -qF 'the answer has no ## heading' "$STUB/release-notes.md" || fail 'an off-topic answer must give the raw list'
if out_has 'The claude call said:'; then fail 'an answer that is no error must not be quoted as one'; fi
pass 'an AI answer with no heading gives the raw list'

new_case 'an error answer'
base_on_prod
push
echo error > "$STUB/claude-mode"
run_release 'y\n'
released v0.3.0 "$C1"
grep -qF 'returned no notes: an error or a usage limit' "$STUB/release-notes.md" || fail 'is_error must give the raw list'
out_has 'The claude call said: Claude AI usage limit reached' || fail 'the terminal must show the text of the error answer'
pass 'an is_error answer gives the raw list'

new_case 'an empty answer'
base_on_prod
push
echo empty > "$STUB/claude-mode"
run_release 'y\n'
released v0.3.0 "$C1"
grep -qF 'returned no notes' "$STUB/release-notes.md" || fail 'an empty answer must give the raw list'
if out_has 'The claude call said:'; then fail 'a call that said nothing must not be quoted'; fi
pass 'an empty answer gives the raw list'

for answer in 'Not logged in' '{"type":"result"}'; do
    new_case "a claude answer with no result: ${answer}"
    base_on_prod
    push
    echo raw > "$STUB/claude-mode"
    printf '%s\n' "$answer" > "$STUB/claude-raw"
    run_release 'y\n'
    released v0.3.0 "$C1"
    grep -qF 'the claude call returned no notes' "$STUB/release-notes.md" || fail 'the raw list must say why'
    pass 'an answer with no result gives the raw list'
done

new_case 'no jq'
base_on_prod
push
run_release 'y\n' RELEASE_JQ=jq-is-not-installed-here
released v0.3.0 "$C1"
out_has 'AI notes are off (jq is not installed)' || fail 'the start must say the AI notes are off'
[ ! -f "$STUB/claude-stdin.txt" ] || fail 'claude must never be called without jq'
grep -qF 'The AI release notes are off (jq is not installed)' "$STUB/release-notes.md" || fail 'the raw list must say why'
pass 'without jq the AI notes are off and the raw list is used'

new_case 'no claude'
base_on_prod
push
run_release 'y\n' RELEASE_CLAUDE=claude-is-not-installed-here
released v0.3.0 "$C1"
grep -qF '(the claude CLI is not installed)' "$STUB/release-notes.md" || fail 'the raw list must say why'
pass 'without the claude CLI the raw list is used'

new_case 'the notes are still being written'
base_on_prod
push
echo sleep > "$STUB/claude-mode"
run_release 'r\ny\n' RELEASE_NOTES_GRACE_SECONDS=1
released v0.3.0 "$C1"
out_has 'The AI notes are still being written.' || fail 'the wait must be offered'
grep -qF 'These notes are the raw change list: the AI notes were not ready.' "$STUB/release-notes.md" || fail 'r must give the raw list'
pid="$(cat "$STUB/claude.pid")"
if kill -0 "$pid" 2>/dev/null; then
    fail 'the notes call must be stopped after r'
fi
pass 'r at the wait gives the raw list and stops the notes call'

new_case 'no more input while the notes are written'
base_on_prod
push
echo waitfile > "$STUB/claude-mode"
mkdir -p "$T/bin"
# The pause of the script, sleep 1, is what lets the notes end.
cat > "$T/bin/sleep" <<'STUB'
#!/usr/bin/env bash
[ "$1" != 1 ] || touch "$STUB/notes-go"
exec "$REAL_SLEEP" "$@"
STUB
chmod +x "$T/bin/sleep"
run_release 'x\n' RELEASE_NOTES_GRACE_SECONDS=1 PATH="$T/bin:$PATH" REAL_SLEEP="$(command -v sleep)"
out_has 'The AI notes are still being written.' || fail 'the wait must be offered'
out_has '**AI NOTES**' || fail 'only r gives the raw list; any other answer goes on waiting'
[ -f "$STUB/notes-go" ] || fail 'with no more input the script must pause between two looks at the notes'
stopped 'No answer: stopping. Nothing was tagged or published.'
pass 'an answer that is not r is ignored, and a closed input waits for the notes with a pause'

new_case 'an r typed before the raw list is offered'
base
on_request "$WAITING" "after=typed ${DEPLOYING}" "$DONE"
echo waitfile > "$STUB/claude-mode"
push
pty_start "env PATH='$PATH' HOME='$HOME' RELEASE_POLL_SECONDS=1 RELEASE_NOTES_GRACE_SECONDS=1 '$RELEASE_SH'"
pty_wait_for 'Waiting for your approval.' || fail 'the wait for the approval must start'
pty_send 'r\n'
touch "$STUB/typed"
pty_wait_for 'The AI notes are still being written.' || fail 'the raw list must be offered'
touch "$STUB/notes-go"
pty_wait_for 'y = publish' || fail 'the last prompt must be reached'
pty_send 'y\n'
pty_end
released v0.3.0 "$C1"
grep -qF '**AI NOTES**' "$STUB/release-notes.md" || fail 'an r typed before the offer must not throw the AI notes away'
pass 'an r typed before the raw list is offered does not choose it'

new_case 'an r typed at the offer of the raw list, on a terminal'
base_on_prod
echo sleep > "$STUB/claude-mode"
push
pty_start "env PATH='$PATH' HOME='$HOME' RELEASE_POLL_SECONDS=1 RELEASE_NOTES_GRACE_SECONDS=1 '$RELEASE_SH'"
pty_wait_for 'The AI notes are still being written.' || fail 'the raw list must be offered'
pty_send 'r\n'
pty_wait_for 'y = publish' || fail 'the last prompt must be reached'
pty_send 'y\n'
pty_end
released v0.3.0 "$C1"
grep -qF 'These notes are the raw change list: the AI notes were not ready.' "$STUB/release-notes.md" \
    || fail 'an r typed right after the offer must choose the raw list, not be thrown away'
pass 'an r typed after the offer chooses the raw list'

new_case 'edit the notes with GIT_EDITOR'
base_on_prod
push
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor"
released v0.3.0 "$C1"
grep -qF 'EDITED BY THE TEST' "$STUB/release-notes.md" || fail 'the edited notes must be published'
pass 'e opens the notes in GIT_EDITOR'

new_case 'edit the notes with EDITOR'
base_on_prod
push
run_release 'e\ny\n' EDITOR="$BIN/editor"
released v0.3.0 "$C1"
grep -qF 'EDITED BY THE TEST' "$STUB/release-notes.md" || fail 'EDITOR must be used when GIT_EDITOR is not set'
pass 'e falls back to EDITOR'

new_case 'the editor fails'
base_on_prod
push
touch "$STUB/editor-fail"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor"
released v0.3.0 "$C1"
out_has 'The editor failed; the notes stay as they were.' || fail 'a failed editor must be said'
if grep -qF 'EDITED BY THE TEST' "$STUB/release-notes.md"; then
    fail 'a failed edit must not change the notes'
fi
pass 'a failing editor leaves the notes as they were and asks again'

new_case 'no editor'
base_on_prod
push
run_release 'e\ny\n' TERM=dumb
released v0.3.0 "$C1"
out_has 'No editor is set (GIT_EDITOR, core.editor, VISUAL or EDITOR); the notes stay as they were.' || fail 'the missing editor must be said'
pass 'without an editor the notes stay as they were and the script asks again'

# The real CLI reads the file behind an @path in its prompt, although it has no tools (tried on 2.1.358).
new_case 'a file mention in an issue'
base_on_prod
pr "$C1" 101 'Show @/etc/hostname' 11 type-feature
sed -i 's#Rows show no author#See @~/.ssh/config and @\\"/a b/c\\"\\n@/etc/hosts\\nand @../up.txt (@here.txt)#' "$STUB/graphql/101.json"
push
run_release 'q\n'
[ "$LAST_STATUS" -eq 0 ] || fail "q must exit 0, got $LAST_STATUS"
if grep -qF '@' "$STUB/claude-stdin.txt"; then fail 'no @ may reach the call: it would add the file behind it to the prompt'; fi
grep -qF 'Show (at)/etc/hostname' "$STUB/claude-stdin.txt" || fail 'the title must stay readable'
grep -qF 'See (at)~/.ssh/config and (at)"/a b/c"' "$STUB/claude-stdin.txt" || fail 'the issue text must stay readable'
grep -qxF '(at)/etc/hosts' "$STUB/claude-stdin.txt" || fail 'an @ at the start of a line must stay readable too'
grep -qF 'and (at)../up.txt ((at)here.txt)' "$STUB/claude-stdin.txt" || fail 'an @ in front of a relative path must stay readable too'
out_has 'Show @/etc/hostname' || fail 'the list the owner reads stays as it is'
pass 'an issue text cannot bring a local file into the notes'

new_case 'the Claude account'
base_on_prod
push
cat > "$T/claude-account" <<'STUB'
#!/usr/bin/env bash
printf '%s' "${CLAUDE_CONFIG_DIR-none}" > "$STUB/account"
exec claude "$@"
STUB
chmod +x "$T/claude-account"
mkdir -p "$T/scripts" "$T/home-without" "$T/home-with/.account-of-the-loop"
cp "$RELEASE_SH" "$SCRIPTS_DIR/release-changes.sh" "$SCRIPTS_DIR/release-notes-prompt.txt" "$T/scripts/"
printf 'contract=2\nclaude_config_dir=.account-of-the-loop\n' > "$T/scripts/claude-loop.conf"
RELEASE_SH="$T/scripts/release.sh" run_release 'q\n' RELEASE_CLAUDE="$T/claude-account" HOME="$T/home-without"
[ "$(cat "$STUB/account")" = none ] || fail 'an account folder that does not exist must not be used'
RELEASE_SH="$T/scripts/release.sh" run_release 'q\n' RELEASE_CLAUDE="$T/claude-account" HOME="$T/home-with"
[ "$(cat "$STUB/account")" = "$T/home-with/.account-of-the-loop" ] || fail 'a terminal that names no account must use the one of the loop'
RELEASE_SH="$T/scripts/release.sh" run_release 'q\n' RELEASE_CLAUDE="$T/claude-account" HOME="$T/home-with" CLAUDE_CONFIG_DIR="$T/mine"
[ "$(cat "$STUB/account")" = "$T/mine" ] || fail 'the account of the terminal wins'
pass 'the notes use the account of the terminal, or else the account of the loop'

new_case 'the account lines of claude-loop.conf'
base_on_prod
push
mkdir -p "$T/scripts" "$T/home" "$T/absolute"
cp "$RELEASE_SH" "$SCRIPTS_DIR/release-changes.sh" "$SCRIPTS_DIR/release-notes-prompt.txt" "$T/scripts/"
cat > "$T/claude-account" <<'STUB'
#!/usr/bin/env bash
printf '%s' "${CLAUDE_CONFIG_DIR-none}" > "$STUB/account"
exec claude "$@"
STUB
chmod +x "$T/claude-account"
RELEASE_SH="$T/scripts/release.sh" run_release 'q\n' RELEASE_CLAUDE="$T/claude-account" HOME="$T/home"
[ "$LAST_STATUS" -eq 0 ] || fail "a missing claude-loop.conf must not stop the release, got exit $LAST_STATUS"
[ "$(cat "$STUB/account")" = none ] || fail 'without claude-loop.conf no account must be named'
echo 'engine=1' > "$T/scripts/claude-loop.conf"
RELEASE_SH="$T/scripts/release.sh" run_release 'q\n' RELEASE_CLAUDE="$T/claude-account" HOME="$T/home"
[ "$(cat "$STUB/account")" = none ] || fail 'a claude-loop.conf that names no account must not make the home folder one'
echo "claude_config_dir=$T/absolute" > "$T/scripts/claude-loop.conf"
RELEASE_SH="$T/scripts/release.sh" run_release 'q\n' RELEASE_CLAUDE="$T/claude-account" HOME="$T/home"
[ "$(cat "$STUB/account")" = "$T/absolute" ] || fail 'an absolute path must be used as it stands'
pass 'a missing file, a missing line and an absolute path are handled'

# --- Cases: tools and publishing -----------------------------------------------------------------------------

new_case 'CRLF from the tools'
base
push
touch "$STUB/crlf"
run_release 'y\n'
released v0.3.0 "$C1"
grep -qF '**AI NOTES**' "$STUB/release-notes.md" || fail 'the notes must survive CRLF'
if grep -q $'\r' "$STUB/release-notes.md"; then
    fail 'no CR may reach the notes'
fi
pass 'answers that end lines with CRLF work'

new_case 'bad start'
base
push
LAST_STATUS=0
LAST_OUTPUT="$(cd "$CLONE" && "${TIMEOUT[@]}" "$RELEASE_SH" --help 2>&1 < /dev/null)" || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 2 ] || fail "an unknown argument must exit 2, got $LAST_STATUS"
out_has 'usage: scripts/release.sh [--list]' || fail 'the usage must be printed'
LAST_STATUS=0
LAST_OUTPUT="$(cd "$CLONE" && "${TIMEOUT[@]}" "$RELEASE_SH" --list now 2>&1 < /dev/null)" || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 2 ] || fail "a second argument must exit 2, got $LAST_STATUS"
touch "$STUB/not-signed-in"
run_release ''
[ "$LAST_STATUS" -eq 2 ] || fail "gh signed out must exit 2, got $LAST_STATUS"
out_has 'gh is not signed in, or GitHub did not answer: gh: To get started with GitHub CLI' || fail 'the stop must show what gh said'
rm "$STUB/not-signed-in"
touch "$STUB/no-repo"
run_release ''
[ "$LAST_STATUS" -eq 2 ] || fail "a clone gh cannot place must exit 2, got $LAST_STATUS"
out_has 'gh cannot tell which GitHub repository this clone is.' || fail 'the stop must say why'
rm "$STUB/no-repo"
LAST_STATUS=0
LAST_OUTPUT="$(cd "$T" && printf '' | env RELEASE_POLL_SECONDS=0 "$RELEASE_SH" 2>&1)" || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 2 ] || fail "outside a clone it must exit 2, got $LAST_STATUS"
[ "$(log_count .)" -eq 0 ] || fail 'nothing must be written'
pass 'a bad argument, a signed-out gh or a folder outside a clone exits 2'

new_case 'git fetch fails'
base
push
touch "$STUB/origin-down"
run_release 'y\n' "${ORIGIN_SWITCH[@]}"
stopped 'git fetch failed.'
[ "$(grep -cF 'fatal: the test took origin away' <<< "$LAST_OUTPUT")" -eq 1 ] || fail "git's own error must be shown, and only for the last try"
[ "$(log_count .)" -eq 0 ] || fail 'nothing must be written'
pass 'a failed fetch stops the script before it reads old commits'

new_case 'the pause between two tries of git fetch'
base
push
touch "$STUB/origin-down"
: > "$STUB/sleeps"
mkdir -p "$T/bin"
cat > "$T/bin/sleep" <<'STUB'
#!/usr/bin/env bash
echo "$1" >> "$STUB/sleeps"
STUB
chmod +x "$T/bin/sleep"
run_release 'y\n' RELEASE_POLL_SECONDS=7 PATH="$T/bin:$PATH" "${ORIGIN_SWITCH[@]}"
stopped 'git fetch failed.'
[ "$(grep -cxF 7 "$STUB/sleeps")" -eq 2 ] || fail 'the script must pause RELEASE_POLL_SECONDS between two tries'
pass 'a lost git fetch is tried again after a pause, three times in all'

new_case 'the work folder'
base_on_prod
push
mkdir -p "$T/tmp"
run_release 'q\n' TMPDIR="$T/tmp"
[ "$LAST_STATUS" -eq 0 ] || fail "q must exit 0, got $LAST_STATUS"
[ -z "$(ls -A "$T/tmp")" ] || fail 'the work folder must be removed on exit'
pass 'the script leaves no work folder behind'

new_case 'git or gh not installed'
base
push
mkdir -p "$T/min"
ln -s "$(command -v bash)" "$T/min/bash"
ln -s "$(command -v dirname)" "$T/min/dirname"
LAST_STATUS=0
LAST_OUTPUT="$(cd "$CLONE" && PATH="$T/min" "$RELEASE_SH" 2>&1 < /dev/null)" || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 2 ] || fail "a missing git must exit 2, got $LAST_STATUS"
out_has 'git is not installed.' || fail 'the missing git must be named'
ln -s "$(command -v git)" "$T/min/git"
LAST_STATUS=0
LAST_OUTPUT="$(cd "$CLONE" && PATH="$T/min" "$RELEASE_SH" 2>&1 < /dev/null)" || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 2 ] || fail "a missing gh must exit 2, got $LAST_STATUS"
out_has 'gh is not installed' || fail 'the missing gh must be named'
pass 'a missing git or gh exits 2'

new_case 'the release cannot be created'
base_on_prod
push
touch "$STUB/release-fail"
run_release 'y\n'
[ "$LAST_STATUS" -eq 1 ] || fail "a failed release create must exit 1, got $LAST_STATUS"
[ "$(tag_of v0.3.0)" = "$C1" ] || fail 'the pushed tag must stay'
out_has 'gh release create v0.3.0 --verify-tag --latest --title "v0.3.0" --notes-file' || fail 'the command that finishes the release must be printed'
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept for that command'
[ -n "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'a pushed tag must stay here too'
out_has 'did not reach GitHub' && fail 'a tag whose push worked must never be called missing'
if out_has 'git tag -a v0.3.0'; then fail 'the tag is on GitHub, so the way on must not make it again'; fi
if out_has 'Nothing is published'; then fail 'the tag is on GitHub, so the stop must not say that nothing is published'; fi
pass 'a failed release create keeps the tag and prints the command that finishes it'

new_case 'the call that publishes the release'
base_on_prod
push
mkdir -p "$T/bin"
cat > "$T/bin/gh" <<'STUB'
#!/usr/bin/env bash
[ "$1" != release ] || printf '%s\n' "$*" > "$STUB/release-call"
exec "$STUB_GH" "$@"
STUB
chmod +x "$T/bin/gh"
run_release 'y\n' PATH="$T/bin:$PATH" STUB_GH="$BIN/gh"
released v0.3.0 "$C1"
[[ "$(cat "$STUB/release-call")" == 'release create v0.3.0 --verify-tag --latest --title v0.3.0 --notes-file '* ]] \
    || fail "the release must be made for the pushed tag and marked Latest, got: $(cat "$STUB/release-call")"
pass 'the release takes the pushed tag and is marked Latest'

# An editor that also changes the world while the last question is open: $STUB/meanwhile is its shell code.
cat > "$BIN/editor-meanwhile" <<'STUB'
#!/usr/bin/env bash
. "$STUB/meanwhile"
STUB
chmod +x "$BIN/editor-meanwhile"

new_case 'a release made while the last question was open'
base_on_prod
push
echo "git -C '$CLONE' tag -a v0.5.0 -m v0.5.0 '$C1'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
stopped 'the newest release was v0.2.1 when this script started, and now it is v0.5.0. Start this script again. Nothing is published. The notes are kept in'
[ -n "$(git -C "$CLONE" tag --list v0.5.0)" ] || fail 'a tag that somebody else made must stay'
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept'
pass 'a release made meanwhile stops the publish, and its tag stays'

new_case 'the first release made on another computer while the last question was open'
base_untagged
push
echo "git -C '$ORIGIN' tag -a v0.5.0 -m v0.5.0 '$C1'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
[ "$LAST_STATUS" -eq 1 ] || fail "the script must stop with exit 1, got $LAST_STATUS"
out_has 'the newest release was none when this script started, and now it is v0.5.0. Start this script again. Nothing is published. The notes are kept in' \
    || fail 'the stop must name both'
[ -z "$(tag_of v0.1.0)" ] || fail 'no tag must be pushed next to the other release'
if logged 'release v'; then fail 'no release must be created'; fi
pass 'a release that only GitHub knows stops the publish'

new_case 'production changed while the last question was open'
base_on_prod
cd_run 300 'Production: image sha-abc1234' workflow_dispatch image:sha-abc1234 "$DONE"
push
printf '%s\n' "printf '9000\t300\n' > '$STUB/deployments'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
stopped "GitHub does not say any more that production runs ${C1}: the newest production deploy is Deploy to prod / Deploy image sha-abc1234 to production (Hetzner)"
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept'
[ -z "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'no tag may stay behind'
pass 'a rollback made meanwhile stops the publish'

new_case 'a red deploy of the same commit while the last question was open'
base_on_prod
cd_run 300 "Production: ${C1}" workflow_dispatch "$C1" 'status=completed conclusion=failure staging=success prod=failure steps=14 step=Smoke_the_public_origins'
push
printf '%s\n' "printf '9000\tstarted\n8000\t490\n' > '$STUB/deployments'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
stopped "GitHub does not say any more that production runs ${C1}: the newest production deploy is Deploy to prod / Deploy sha-${C1:0:7} to production (Hetzner)"
out_has 'which started and has not succeeded, so GitHub does not say what production runs. Nothing is published.' || fail 'the stop must say why'
pass 'a red deploy made meanwhile stops the publish, also of the same commit'

new_case 'the newest tag deleted while the last question was open'
base_on_prod
push
echo "git -C '$CLONE' tag -d v0.2.1; git -C '$ORIGIN' tag -d v0.2.1" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
[ "$LAST_STATUS" -eq 1 ] || fail "the script must stop with exit 1, got $LAST_STATUS"
out_has 'the newest release was v0.2.1 when this script started, and now it is none. Start this script again. Nothing is published.' \
    || fail 'the stop must say that no tag is left'
if logged 'release v'; then fail 'no release must be created'; fi
pass 'a newest tag that is gone stops the publish'

new_case 'the production records deleted while the last question was open'
base_on_prod
push
echo ": > '$STUB/deployments'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
stopped "any more that production runs ${C1}: the newest production deploy is nothing (no production deployment ever reached the server). Nothing is published."
pass 'a production with no record stops the publish, with no empty link'

new_case 'GitHub cannot be asked after the yes'
base_on_prod
push
echo "touch '$STUB/origin-down'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile" "${ORIGIN_SWITCH[@]}"
stopped 'git fetch failed. Nothing is published. The notes are kept in'
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept'
pass 'without an answer from GitHub nothing is published'

new_case 'production cannot be read after the yes'
base_on_prod
push
echo "echo 0 > '$STUB/fail-deployments'" > "$STUB/meanwhile"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor-meanwhile"
stopped 'the production deployments could not be read. Nothing is published. The notes are kept in'
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept'
pass 'a lost answer after the yes says that nothing is published'

new_case 'the tag exists already'
base_on_prod
push
mkdir -p "$T/bin"
# The same tag appears between the last check and the tag command.
cat > "$T/bin/git" <<'STUB'
#!/usr/bin/env bash
[ "$1 ${2:-}" != 'tag -a' ] || "$REAL_GIT" tag "$3" "$4"
exec "$REAL_GIT" "$@"
STUB
chmod +x "$T/bin/git"
run_release 'y\n' PATH="$T/bin:$PATH" REAL_GIT="$(command -v git)"
stopped 'the tag v0.3.0 could not be made, so nothing is published.'
[ -n "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'a tag that this script did not make must never be deleted'
if out_has 'did not reach GitHub' || out_has 'its release is not published'; then
    fail 'the exit must say nothing about a tag that is not its own'
fi
out_has "git tag -a v0.3.0 ${C1} -m \"v0.3.0\"" || fail 'the commands to finish by hand must name the tag'
pass 'a tag that somebody else made is left alone'

new_case 'the work folder cannot be removed'
base_on_prod
push
mkdir -p "$T/bin" "$T/tmp"
cat > "$T/bin/rm" <<'STUB'
#!/usr/bin/env bash
if [ "$1" = -rf ]; then
    echo 'rm: Device or resource busy' >&2
    exit 1
fi
exec "$REAL_RM" "$@"
STUB
chmod +x "$T/bin/rm"
run_release 'y\n' PATH="$T/bin:$PATH" REAL_RM="$(command -v rm)" TMPDIR="$T/tmp"
released v0.3.0 "$C1"
out_has "release.sh: the temporary folder $T/tmp/" || fail 'the folder that stays must be named'
pass 'a folder that stays behind does not make a good release fail'

new_case 'the tag push is refused'
base_on_prod
push
printf '#!/bin/sh\necho "refused by the test" >&2\nexit 1\n' > "$ORIGIN/hooks/pre-receive"
chmod +x "$ORIGIN/hooks/pre-receive"
run_release 'e\ny\n' GIT_EDITOR="$BIN/editor"
[ "$LAST_STATUS" -eq 1 ] || fail "a refused push must exit 1, got $LAST_STATUS"
[ -z "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'the local tag must be removed, or the next run sees the release as done'
no_release
grep -qF 'EDITED BY THE TEST' "$CLONE/.git/release-notes-v0.3.0.md" || fail 'the edited notes must be kept'
out_has "git tag -a v0.3.0 ${C1}" || fail 'the tag command must be printed'
out_has 'git push origin v0.3.0' || fail 'the push command must be printed'
out_has 'gh release create v0.3.0' || fail 'the release command must be printed'
rm "$ORIGIN/hooks/pre-receive"
: > "$STUB/calls.log"
run_release 'y\n'
released v0.3.0 "$C1"
pass 'a refused tag push removes the local tag, keeps the notes, and a second run releases'

new_case 'the tag cannot be made'
base_on_prod
push
git -C "$CLONE" tag v0.3.0/blocker "$C0"
run_release 'y\n'
[ "$LAST_STATUS" -eq 1 ] || fail "a tag that cannot be made must exit 1, got $LAST_STATUS"
no_release
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept'
out_has 'the tag v0.3.0 could not be made, so nothing is published' || fail 'the stop must say why'
if out_has 'did not reach GitHub' || out_has 'its release is not published'; then
    fail 'a tag that was never made must not get the lines of a stopped publish'
fi
pass 'a tag that cannot be made publishes nothing and keeps the notes'

new_case 'stopped while the tag is pushed'
base_on_prod
push
slow_push_hook
run_in_background 'y\n'
wait_for_file "$T/hook-started" || fail 'the push must start'
kill -TERM "$BG_PID"
touch "$STUB/killed"
LAST_STATUS=0
wait "$BG_PID" || LAST_STATUS=$?
LAST_OUTPUT="$(cat "$T/out")"
[ "$LAST_STATUS" -eq 143 ] || fail "a stop during the push must exit 143, got $LAST_STATUS"
[ -z "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'the local tag must be removed, or the next run sees the release as done'
no_release
out_has 'did not reach GitHub, so nothing is published and the local tag is removed' || fail 'the stop must say what happened'
[ -f "$CLONE/.git/release-notes-v0.3.0.md" ] || fail 'the notes must be kept'
pass 'a stop during the push removes the local tag'

new_case 'stopped after the tag reached GitHub'
base_on_prod
push
# As a post-receive hook it runs after the tag is stored, and git ignores its exit code.
slow_push_hook
mv "$ORIGIN/hooks/pre-receive" "$ORIGIN/hooks/post-receive"
run_in_background 'y\n'
wait_for_file "$T/hook-started" || fail 'the push must start'
kill -TERM "$BG_PID"
touch "$STUB/killed"
LAST_STATUS=0
wait "$BG_PID" || LAST_STATUS=$?
LAST_OUTPUT="$(cat "$T/out")"
[ "$LAST_STATUS" -eq 143 ] || fail "a stop during the push must exit 143, got $LAST_STATUS"
[ "$(tag_of v0.3.0)" = "$C1" ] || fail 'the tag must be on origin'
[ -n "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'a tag that is on GitHub must stay here too'
out_has 'the tag v0.3.0 is on GitHub, but its release is not published. Finish with:' || fail 'the stop must say how to finish'
pass 'a stop right after the tag got to GitHub asks GitHub and keeps the tag'

new_case 'stopped while the release is created'
base_on_prod
push
touch "$STUB/release-slow"
run_in_background 'y\n'
wait_for_file "$STUB/release-started" || fail 'the release create must start'
kill -TERM "$BG_PID"
touch "$STUB/killed"
LAST_STATUS=0
wait "$BG_PID" || LAST_STATUS=$?
LAST_OUTPUT="$(cat "$T/out")"
[ "$LAST_STATUS" -eq 143 ] || fail "a stop during the release create must exit 143, got $LAST_STATUS"
[ "$(tag_of v0.3.0)" = "$C1" ] || fail 'the pushed tag stays'
out_has 'the tag v0.3.0 is on GitHub, but its release is not published. Finish with:' || fail 'the stop must say how to finish'
out_has 'gh release create v0.3.0 --verify-tag --latest --title "v0.3.0" --notes-file' || fail 'the finish command must be printed'
pass 'a stop during the release create prints the commands that finish it'

new_case 'a newest tag that is not on GitHub'
base_on_prod
push
git -C "$CLONE" tag -a v0.2.2 -m v0.2.2 "$C1"
run_release 'y\n'
[ "$LAST_STATUS" -eq 1 ] || fail "a local-only newest tag must stop, got $LAST_STATUS"
out_has 'the newest tag here, v0.2.2, is not on GitHub' || fail 'the stop must name the tag'
logged 'release v' && fail 'nothing must be published'
pass 'a newest tag only this clone has stops the run before anything else'

new_case 'the release create fails and GitHub cannot be asked'
base_on_prod
push
touch "$STUB/release-fail" "$STUB/origin-down-on-release"
run_release 'y\n' "${ORIGIN_SWITCH[@]}"
[ "$LAST_STATUS" -eq 1 ] || fail "a failed release create must exit 1, got $LAST_STATUS"
[ "$(tag_of v0.3.0)" = "$C1" ] || fail 'the tag is on origin'
[ -n "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'the local tag must stay: the push worked'
out_has 'the tag v0.3.0 is on GitHub, but its release is not published. Finish with:' || fail 'a push that worked is known, so the finish lines must be printed'
out_has 'did not reach GitHub' && fail 'GitHub not answering must never be read as the tag missing'
pass 'after a push that worked, the finish lines are printed without asking GitHub'

new_case 'stopped while the tag is pushed, and GitHub cannot be asked'
base_on_prod
push
slow_push_hook yes
run_in_background 'y\n' "${ORIGIN_SWITCH[@]}"
wait_for_file "$T/hook-started" || fail 'the push must start'
kill -TERM "$BG_PID"
touch "$STUB/killed"
LAST_STATUS=0
wait "$BG_PID" || LAST_STATUS=$?
LAST_OUTPUT="$(cat "$T/out")"
[ "$LAST_STATUS" -eq 143 ] || fail "a stop during the push must exit 143, got $LAST_STATUS"
[ -n "$(git -C "$CLONE" tag --list v0.3.0)" ] || fail 'the local tag must stay while nobody knows where the tag is'
out_has 'GitHub could not be asked whether the tag v0.3.0 got there, so the local tag stays.' || fail 'the unknown answer must be said'
way_on="$(grep -F -A 1 'When GitHub has it, finish with:' <<< "$LAST_OUTPUT" || true)"
grep -qF 'gh release create v0.3.0' <<< "$way_on" || fail 'a tag that GitHub has needs only its release'
way_on="$(grep -F -A 1 'When it does not, delete the local tag' <<< "$LAST_OUTPUT" || true)"
grep -qF "git tag -a v0.3.0 ${C1}" <<< "$way_on" || fail 'a tag that GitHub does not have must be made again'
out_has 'did not reach GitHub' && fail 'an unanswered question must never be read as "not there"'
pass 'a stop during the push while GitHub cannot be asked keeps the local tag and says so'

new_case 'GitHub cannot be asked about the newest tag'
base_on_prod
push
echo 1 > "$STUB/uploadpack-budget"
run_release 'y\n' "${ORIGIN_SWITCH[@]}"
[ "$LAST_STATUS" -eq 1 ] || fail "an unanswered tag check must stop, got $LAST_STATUS"
out_has 'GitHub could not be asked whether v0.2.1 is there' || fail 'the stop must say why'
logged 'release v' && fail 'nothing must be published'
pass 'a newest-tag check GitHub does not answer stops the run'

new_case 'the newest tag has no GitHub Release'
base_on_prod
push
touch "$STUB/no-release-v0.2.1"
run_release 'y\n'
[ "$LAST_STATUS" -eq 1 ] || fail "a newest tag with no release must stop, got $LAST_STATUS"
out_has 'the newest tag, v0.2.1, has no GitHub Release' || fail 'the stop must name the tag'
out_has 'gh release create v0.2.1 --verify-tag --latest --title "v0.2.1"' || fail 'the stop must say how to finish it'
out_has '--notes-file "<notes>"' || fail 'without kept notes the command must not name a file that is not there'
touch "$CLONE/.git/release-notes-v0.2.1.md"
run_release 'y\n'
out_has '/.git/release-notes-v0.2.1.md"' || fail 'the kept notes must be named'
logged 'release v' && fail 'nothing must be published'
pass 'a newest tag with no GitHub Release (a stopped run) stops the run and says how to finish it'

# --- The names the script reads on GitHub ----------------------------------------------------------------------

new_case 'the workflows still match what the script reads'
CD_YML="$REPO_ROOT/.github/workflows/cd.yml"
DEPLOY_YML="$REPO_ROOT/.github/workflows/deploy.yml"
GITLEAKS_YML="$REPO_ROOT/$GITLEAKS"
run_name="$(awk '/^run-name:/ { inside = 1; next } inside && /^[^ ]/ { exit } inside { print }' "$CD_YML")"
# In this order: the first true clause names the run.
for needed in "\${{ github.event_name == 'workflow_run' && github.event.workflow_run.conclusion != 'success'" \
    "&& format('Nothing to deploy: CI of {0} is not green', github.event.workflow_run.head_sha)" \
    "|| github.event_name == 'workflow_run' && format('Staging: {0}', github.event.workflow_run.head_sha)" \
    "|| github.ref != 'refs/heads/main' && format('Not from main: {0} ({1})', github.ref_name, github.sha)" \
    "|| inputs.image_tag != '' && format('Production: image {0}', inputs.image_tag)" \
    "|| inputs.commit != '' && format('Production: {0}', inputs.commit)" \
    "|| 'Production: the newest green commit on main' }}"; do
    grep -qF -- "$needed" <<< "$run_name" || fail "cd.yml run-name must contain, in this order: $needed"
    run_name="$(awk -v needed="$needed" 'found { print; next } index($0, needed) { found = 1 }' <<< "$run_name")"
done
job_name() { awk -v job="  $2:" '$0 == job { inside = 1; next } inside && /^  [^ ]/ { exit } inside && /^    name: / { sub(/^    name: /, ""); print; exit }' "$1"; }
[ "$(job_name "$CD_YML" deploy-staging)" = 'Deploy to staging' ] || fail 'cd.yml deploy-staging must be named "Deploy to staging"'
[ "$(job_name "$CD_YML" deploy-prod)" = 'Deploy to prod' ] || fail 'cd.yml deploy-prod must be named "Deploy to prod"'
want="Deploy \${{ inputs.image_tag != '' && format('image {0}', inputs.image_tag) || format('sha-{0}', inputs.short_sha) }} to \${{ inputs.environment }} (Hetzner)"
[ "$(job_name "$DEPLOY_YML" deploy)" = "$want" ] || fail 'deploy.yml deploy must name what it deploys: "Deploy sha-<short> to <environment> (Hetzner)"'
for needed in "STAGING_JOB='Deploy to staging'" "PROD_JOB='Deploy to prod'" "REQUEST_TITLE='Production: '" \
    "OPEN_REQUEST_TITLE='Production: the newest green commit on main'"; do
    grep -qxF -- "$needed" "$RELEASE_SH" || fail "release.sh must look for the names the workflows use: $needed"
done
dispatch_inputs="$(awk '/^  workflow_dispatch:/ { inside = 1; next } inside && /^[^ ]/ { exit } inside { print }' "$CD_YML")"
grep -qxF '      commit:' <<< "$dispatch_inputs" || fail 'cd.yml must take the input the request sends'
for file in "$CI" "$GITLEAKS"; do
    [ -f "$REPO_ROOT/$file" ] || fail "release.sh looks for the runs of $file, which does not exist"
done
gitleaks_on="$(awk '/^on:/ { inside = 1; next } inside && /^[^ ]/ { exit } inside { print }' "$GITLEAKS_YML")"
grep -qxF '  push:' <<< "$gitleaks_on" || fail 'gitleaks.yml must run on every push (release.sh reads its run as "pushed, not CI")'
grep -qxF '    branches: ["main"]' <<< "$gitleaks_on" || fail 'gitleaks.yml must run on pushes to main'
if grep -qE 'paths(-ignore)?:' <<< "$gitleaks_on"; then
    fail 'gitleaks.yml must have no path filter, or a docs-only commit would look unprocessed'
fi
pass 'cd.yml, deploy.yml and gitleaks.yml still give release.sh the names and runs it reads'

new_case 'the calls the script must never make'
for file in "$RELEASE_SH" "$SCRIPTS_DIR/release-changes.sh"; do
    for word in pending_deployments force-cancel /cancel rerun; do
        if grep -qF -- "$word" "$file"; then fail "${file##*/} must not contain '${word}'"; fi
    done
done
pass 'neither script holds a call that approves, rejects, cancels or repeats a run'

printf '\nrelease.tests.sh: %d cases passed\n' "$cases"
