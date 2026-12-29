#!/usr/bin/env bash
#
# Cuts a server release vX.Y.Z, in a terminal, with no Claude session (#1440, ADR-0070). Almost all of
# a release is waiting. The owner does two things: approves the production deploy on GitHub, in the
# browser, and says yes to the version and the notes here.
#
#   scripts/release.sh          does the release
#   scripts/release.sh --list   shows what is on main but not released yet and the proposed number,
#                               and does nothing else
#
# The steps of a release:
#   1. Checks git and gh, fetches, and checks that the newest vX.Y.Z tag has its GitHub Release.
#   2. Picks the release commit: the newest commit on main that has a CI run. A commit with a gitleaks
#      run but no CI run changed only files CI ignores (docs), so it has no images. It waits for that
#      CI run; anything but success stops here.
#   3. Shows the change list and the number (scripts/release-changes.sh). When nothing raises the
#      number it asks for a version, and Enter stops with no deploy. Then it starts the notes call in
#      the background, so the notes are written while the deploy runs.
#   4. Asks for production (cd.yml, ADR-0091), unless production runs the commit already or a request
#      for it is not finished yet; that one is followed. It waits for the owner's approval in the
#      browser and for the deploy. This script never approves, rejects, cancels or repeats a run, so it
#      works with a gh login that may not approve. A new start asks for a new deploy.
#   5. Takes the AI notes, or the raw change list when the call failed. AI never blocks a release.
#   6. Asks: y publishes, e edits the notes, v changes the version, q stops. An empty line asks again.
#   7. Tags, pushes the tag and publishes the GitHub Release.
#
# The gh login needs the right to start a workflow (Actions write), to push a tag and to publish a
# release (Contents write). It needs no right to approve a deployment (runbook, "Releases").
#
# Settings (environment):
#   RELEASE_POLL_SECONDS          seconds between two status checks, default 15
#   RELEASE_NOTES_GRACE_SECONDS   how long the last prompt waits for the notes before it offers the raw
#                                 list, default 10
#   RELEASE_JQ, RELEASE_CLAUDE    the jq and claude commands, default jq and claude. jq only reads the
#                                 notes call's answer, so without it the AI notes are off, and the
#                                 release goes on with the raw list.
#   CLAUDE_CONFIG_DIR             the Claude account that writes the notes. Not set = the one of the
#                                 backlog loop (scripts/claude-loop.conf).
#
# Exit: 0 = released, listed, nothing new, or stopped by the owner (Enter or no answer at the version
#       question, q at the last prompt); 1 = stopped by a failed check, deploy or publish, or no
#       answer at the last prompt; 2 = a missing tool or a bad argument; 130 = Ctrl-C; 143 = killed
#       (SIGTERM).
#
# Bash only: it runs in Git Bash on Windows too (owner decision, 2026-11-22), so it has no .ps1 twin.
set -euo pipefail

POLL="${RELEASE_POLL_SECONDS:-15}"
NOTES_GRACE="${RELEASE_NOTES_GRACE_SECONDS:-10}"
JQ="${RELEASE_JQ:-jq}"
CLAUDE="${RELEASE_CLAUDE:-claude}"
# Names in cd.yml and deploy.yml. scripts/tests/release.tests.sh checks that they still match.
STAGING_JOB='Deploy to staging'
PROD_JOB='Deploy to prod'
REQUEST_TITLE='Production: '
OPEN_REQUEST_TITLE='Production: the newest green commit on main'
CI_WORKFLOW='.github/workflows/ci.yml'
GITLEAKS_WORKFLOW='.github/workflows/gitleaks.yml'
ADR_0070='docs/adr/0070-a-release-is-a-git-tag-and-cd-builds-each-commit-once.md'
VERSION_PATTERN='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
NOTES_SETTINGS='{"permissions":{"deny":["Read"]}}'
SKIP_MARKERS='\[(skip ci|ci skip|no ci|skip actions|actions skip)\]|^skip-checks: ?true$'
SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
# Fields of one API row are split by the unit separator, never a tab: `read` folds a run of tabs into
# one, so an empty field (a run's conclusion while it runs) would shift the rest.
US=$'\037'

LIST_ONLY=no
WORK=""
NOTES_PID=""
LAST_STATUS_LINE=""
REPO=""
LOGIN=""
R=""
NEWEST_TAG=""
VERSION=""
BUMP=""
REQUEST=""
PROD_NAME=""
PROD_URL=""
PROD_GOOD=no
AI_OFF=""
STOP_NOTE=""
PUBLISH_TAG=""
PUBLISH_KEEP=""
PUSHED=0
RELEASED=0

say() { printf '%s\n' "$*"; }

# STOP_NOTE, when set, is what every stop has to say at that point.
die() {
    printf 'release.sh: %s\n' "$*${STOP_NOTE:+ ${STOP_NOTE}}" >&2
    exit 1
}

die_tool() {
    printf 'release.sh: %s\n' "$*" >&2
    exit 2
}

# Prints a status line only when it differs from the last one, so a long wait is not a wall of text.
status() {
    if [ "$*" != "$LAST_STATUS_LINE" ]; then
        LAST_STATUS_LINE="$*"
        say "$*"
    fi
}

nap() {
    if [ "$POLL" != 0 ]; then
        sleep "$POLL"
    fi
}

cgrep() { LC_ALL=C grep "$@"; }

# gh with its output's CRs removed: on Windows some tools end lines with CRLF (#1236).
ghx() {
    local out
    out="$(gh "$@")" || return $?
    printf '%s' "${out//$'\r'/}"
}

# A read of the API, tried three times: one lost answer must not end a wait of half an hour.
gh_get() {
    local _
    for _ in 1 2; do
        if ghx api "$@" 2>/dev/null; then
            return 0
        fi
        nap
    done
    ghx api "$@"
}

# The same for git.
fetch_origin() {
    local _
    for _ in 1 2; do
        if git fetch --quiet --tags origin 2>/dev/null; then
            return 0
        fi
        nap
    done
    git fetch --quiet --tags origin
}

# True while the notes call is still one of this script's running jobs. Asking the job table, not
# `kill -0` on the saved id, so an id the system gave to another process later is never signalled.
notes_running() {
    local running
    [ -n "$NOTES_PID" ] || return 1
    running="$(jobs -pr)"
    cgrep -qxF -- "$NOTES_PID" <<< "$running"
}

# In Git Bash this ends only the wrapper of claude.exe; the call then ends by itself.
stop_notes() {
    if notes_running; then
        kill "$NOTES_PID" 2>/dev/null || true
    fi
}

# The commands that finish the release $1 by hand. $2 = yes when the tag is on GitHub.
finish_lines() {
    local tag="$1"
    if [ "$2" != yes ]; then
        printf '  git tag -a %s %s -m "%s"\n  git push origin %s\n' "$tag" "$R" "$tag" "$tag"
    fi
    printf '  gh release create %s --verify-tag --latest --title "%s" --notes-file "%s"\n' "$tag" "$tag" "$PUBLISH_KEEP"
}

# Runs on every exit, Ctrl-C and a failed step included. A publish that stopped half-way must not
# leave a local tag that the next run takes as released, nor a pushed tag with no word on how to
# finish. A push that returned success is known; only a push that did not is asked about, and an
# unanswered question is never read as "not there".
finish_interrupted_publish() {
    local remote_rc=0
    if [ -z "$PUBLISH_TAG" ] || [ "$RELEASED" -eq 1 ] || ! git rev-parse --verify --quiet "refs/tags/${PUBLISH_TAG}" >/dev/null; then
        return 0
    fi
    if [ "$PUSHED" -eq 0 ]; then
        printf 'release.sh: asking GitHub whether the tag %s got there...\n' "$PUBLISH_TAG" >&2
        git ls-remote --exit-code --tags origin "refs/tags/${PUBLISH_TAG}" >/dev/null 2>&1 || remote_rc=$?
    fi
    case "$remote_rc" in
        0)
            printf 'release.sh: the tag %s is on GitHub, but its release is not published. Finish with:\n%s\n' \
                "$PUBLISH_TAG" "$(finish_lines "$PUBLISH_TAG" yes)" >&2
            ;;
        2)
            git tag -d "$PUBLISH_TAG" >/dev/null 2>&1 || true
            printf 'release.sh: the tag %s did not reach GitHub, so nothing is published and the local tag is removed. Start this script again (it writes new notes), or finish by hand with the notes kept in %s:\n%s\n' \
                "$PUBLISH_TAG" "$PUBLISH_KEEP" "$(finish_lines "$PUBLISH_TAG" no)" >&2
            ;;
        *)
            printf 'release.sh: GitHub could not be asked whether the tag %s got there, so the local tag stays. When GitHub has it, finish with:\n%s\nWhen it does not, delete the local tag (git tag -d %s) and start this script again, or finish by hand:\n%s\n' \
                "$PUBLISH_TAG" "$(finish_lines "$PUBLISH_TAG" yes)" "$PUBLISH_TAG" "$(finish_lines "$PUBLISH_TAG" no)" >&2
            ;;
    esac
}

cleanup() {
    stop_notes
    finish_interrupted_publish
    if [ -n "$WORK" ]; then
        # In Git Bash a claude.exe that still runs can hold the folder. That is no reason to fail.
        rm -rf "$WORK" 2>/dev/null || printf 'release.sh: the temporary folder %s could not be removed.\n' "$WORK" >&2
    fi
}

# Throws away what was typed while the script was waiting; a question after a wait calls it first. A terminal keeps
# such input, so without this a "y" typed during the wait for the approval would publish notes that nobody
# has read, and an Enter typed during the wait for CI would end the release. `read -n` takes the
# terminal out of line mode, so it also gets a line with no Enter yet and what stands behind a Ctrl-D.
drop_typed_ahead() {
    [ -t 0 ] || return 0
    while IFS= read -r -t 0.2 -n 10000 _; do
        :
    done
}

newest_version_tag() {
    local tags tag
    tags="$(git tag --list 'v*' --sort=-v:refname)"
    while IFS= read -r tag; do
        if [[ "$tag" == v* ]] && [[ "${tag#v}" =~ $VERSION_PATTERN ]]; then
            printf '%s' "$tag"
            return 0
        fi
    done <<< "$tags"
}

higher_of() {
    printf '%s\n%s\n' "$1" "$2" | sort -t . -k 1,1n -k 2,2n -k 3,3n | tail -n 1
}

# The runs of a push to main for commit $1: id, workflow path, status, conclusion and URL, one run per
# line, split by $US.
commit_runs() {
    gh_get "repos/${REPO}/actions/runs?head_sha=$1&event=push&per_page=100" \
        --jq '.workflow_runs[] | [(.id | tostring), .path, .status, (.conclusion // ""), .html_url] | join("\u001f")'
}

# The newest run of workflow $2 among the lines in $1.
pick_run() {
    awk -F "$US" -v path="$2" '$2 == path' <<< "$1" | sort -t "$US" -k 1,1n | tail -n 1
}

# The jobs of CD run $1: name, status, conclusion, number of steps and the first step that went wrong.
run_jobs() {
    gh_get "repos/${REPO}/actions/runs/$1/jobs?per_page=100" \
        --jq '.jobs[] | [.name, .status, (.conclusion // ""), (.steps // [] | length | tostring), ([.steps // [] | .[] | select(.conclusion == "failure" or .conclusion == "cancelled") | .name] | first // "")] | join("\u001f")'
}

# A deploy job is named `<job in cd.yml> / Deploy sha-<short> to <environment> (Hetzner)` (deploy.yml), also
# while it waits. A skipped one is only `<job in cd.yml>`, and one whose turn has not come is not listed.
deploys_release() {
    [[ "$1" == *" / Deploy sha-${R:0:7} to "* ]]
}

# Sets PROD_NAME (the deploy job's name) and PROD_URL from the newest production deployment that reached
# the server, and PROD_GOOD when it succeeded. A newer success re-marks an older one `inactive`, so the
# whole status history counts. A deploy that never started (rejected, or replaced by a newer one) has no
# `in_progress` in it. After one that started and did not succeed, GitHub does not say what production runs: a
# red rollout goes back to the version before it, but a red monitoring step leaves the new one.
# The deployment record itself names another commit: the tip of main when the run started.
read_prod() {
    local deployments id last url
    PROD_NAME="nothing (no production deployment ever reached the server)"
    PROD_URL=""
    PROD_GOOD=no
    deployments="$(gh_get --paginate "repos/${REPO}/deployments?environment=production&per_page=100" \
        --jq '.[] | (.id | tostring)')" || die "the production deployments could not be read."
    while IFS= read -r id; do
        [ -n "$id" ] || continue
        last="$(gh_get "repos/${REPO}/deployments/${id}/statuses?per_page=100" \
            --jq '([.[] | select(.state == "success")] + [.[] | select(.state == "in_progress")]) | first // empty | "\(.state) \(.target_url)"')" \
            || die "the statuses of deployment ${id} could not be read."
        [ -n "$last" ] || continue
        url="${last#* }"
        PROD_URL="$url"
        if [[ "$last" == "success "* ]]; then
            PROD_GOOD=yes
        fi
        if [[ "$url" =~ /actions/runs/[0-9]+/job/([0-9]+) ]]; then
            PROD_NAME="$(gh_get "repos/${REPO}/actions/jobs/${BASH_REMATCH[1]}" --jq '.name')" \
                || die "the deploy job of the newest production deployment could not be read (${url})."
        else
            PROD_NAME="deployment ${id}, which names no job"
        fi
        return 0
    done <<< "$deployments"
}

prod_runs_release() {
    read_prod
    [ "$PROD_GOOD" = yes ] && [[ "$PROD_NAME" == "${PROD_JOB} / "* ]] && deploys_release "$PROD_NAME"
}

# The newest production deploy in words.
prod_text() {
    printf '%s' "${PROD_NAME}${PROD_URL:+ (${PROD_URL})}"
    if [ -n "$PROD_URL" ] && [ "$PROD_GOOD" = no ]; then
        printf ', which started and has not succeeded, so GitHub does not say what production runs'
    fi
}

# A release never takes production back. Another deploy can go out while this script waits for CI or for
# the version, so production can run a commit that came after the release commit, or be on its way to it.
# A new start takes the newest commit, so it always goes forward. Looked at twice: before the request, and
# before the owner is asked to approve it, because a request that waited in front of it may have gone out.
# This is the early answer. The guard is in the deploy itself: after the approval it asks the server, and
# it refuses an older commit (scripts/ci/resolve-prod-baseline.sh).
# $1 = what the owner has to do first, or nothing.
stop_if_production_is_newer() {
    local short running
    [[ "$PROD_NAME" =~ \ sha-([0-9a-f]{7,40})\ to\  ]] || return 0
    short="${BASH_REMATCH[1]}"
    fetch_origin || die "git fetch failed."
    running="$(git rev-parse --verify --quiet "${short}^{commit}")" || return 0
    if [ "$running" != "$R" ] && git merge-base --is-ancestor "$R" "$running"; then
        die "the newest production deploy is of ${running}, which is newer than the release commit ${R}: ${PROD_URL}. Nothing is tagged. ${1:-}Start this script again to release the newest commit."
    fi
}

# True when the request $1, which named no commit, deploys the release commit. Its job names say it
# once the images are built.
open_request_deploys_release() {
    local jobs name info
    while true; do
        jobs="$(run_jobs "$1")" || die "the jobs of CD run $1 could not be read."
        while IFS="$US" read -r name _; do
            if deploys_release "$name"; then
                return 0
            elif [[ "$name" == *" / Deploy "* ]]; then
                return 1
            fi
        done <<< "$jobs"
        info="$(gh_get "repos/${REPO}/actions/runs/$1" --jq '.status')" || die "CD run $1 could not be read."
        [ "$info" != completed ] || return 1
        status "  $(run_url "$1"): waiting to see which commit this request deploys."
        nap
    done
}

run_url() { printf 'https://github.com/%s/actions/runs/%s' "$REPO" "$1"; }

# Sets REQUEST to a request for the release commit that is not finished, or to nothing.
find_request() {
    local rows id title
    REQUEST=""
    rows="$(gh_get "repos/${REPO}/actions/workflows/cd.yml/runs?event=workflow_dispatch&per_page=100" \
        --jq '.workflow_runs[] | select(.status != "completed") | [(.id | tostring), .display_title] | join("\u001f")')" \
        || die "the CD runs could not be read."
    while IFS="$US" read -r id title; do
        [ -n "$id" ] || continue
        if [ "$title" = "${REQUEST_TITLE}${R}" ] \
            || { [ "$title" = "$OPEN_REQUEST_TITLE" ] && open_request_deploys_release "$id"; }; then
            REQUEST="$id"
            return 0
        fi
    done <<< "$rows"
}

request_production() {
    local out
    if ! out="$(ghx workflow run cd.yml --repo "$REPO" --ref main -f "commit=${R}")"; then
        die "GitHub refused to start the deploy; gh's error is above. The login may lack Actions write. Start it in the browser:
  https://github.com/${REPO}/actions/workflows/cd.yml → Run workflow → branch main, commit ${R}
then start this script again: it follows that run."
    fi
    if [[ ! "$out" =~ /actions/runs/([0-9]+) ]]; then
        die "GitHub took the request but returned no link to its run. Start this script again: it finds the run and follows it. (gh before 2.87 never prints the link.)"
    fi
    REQUEST="${BASH_REMATCH[1]}"
    say "Asked for production: $(run_url "$REQUEST")"
}

# Prints the URL of another CD run that waits for its approval, which holds production's lock.
gate_holder() {
    gh_get "repos/${REPO}/actions/workflows/cd.yml/runs?status=waiting&per_page=100" \
        --jq '[.workflow_runs[] | select(.id != '"$REQUEST"') | .html_url] | first // empty' || true
}

# Follows REQUEST until the release commit is on production. Any other end stops the script.
follow_request() {
    local url info run_status jobs row name job_status conclusion steps step holder asked=no again
    url="$(run_url "$REQUEST")"
    again="Nothing is tagged. Start this script again to ask for a new deploy."
    say "Following ${url}. Ctrl-C stops only this script, not the run on GitHub; a new start follows it again."
    while true; do
        # The run before its jobs: when the run says completed, the jobs read after it are final.
        run_status="$(gh_get "repos/${REPO}/actions/runs/${REQUEST}" --jq '.status')" || die "CD run ${REQUEST} could not be read."
        jobs="$(run_jobs "$REQUEST")" || die "the jobs of CD run ${REQUEST} could not be read."
        row="$(awk -F "$US" -v job="$PROD_JOB" '$1 == job || index($1, job " / ") == 1' <<< "$jobs")"
        IFS="$US" read -r name job_status conclusion steps step <<< "$row"
        case "${job_status}:${conclusion}" in
            completed:success)
                return 0
                ;;
            : | completed:skipped)
                if [ "$run_status" = completed ] || [ "$conclusion" = skipped ]; then
                    row="$(awk -F "$US" '$3 != "" && $3 != "success" && $3 != "skipped" { print; exit }' <<< "$jobs")"
                    IFS="$US" read -r name _ conclusion _ step <<< "$row"
                    die "${url} ended before production: the job '${name:-unknown}' ended '${conclusion:-unknown}' (step: ${step:-none}). ${again}"
                fi
                status "  ${url}: $(before_production "$jobs")."
                ;;
            completed:*)
                if [ "$steps" != 0 ]; then
                    die "the production deploy ended '${conclusion}' at the step '${step:-unknown}': ${url}. Its log says what production runs now. ${again}"
                elif [ "$conclusion" = cancelled ]; then
                    die "the production deploy was cancelled before it started: ${url}. ${again}"
                fi
                die "the production deploy was rejected, or it never started: ${url}. ${again}"
                ;;
            waiting:*)
                if [ "$asked" = no ]; then
                    read_prod
                    stop_if_production_is_newer "First reject the run that this script follows, because it could take production back: ${url} → Review deployments → Reject. "
                    asked=yes
                    say ""
                    say "Staging runs ${R}. Now approve production in the browser:"
                    say "  ${url} → Review deployments → production → Approve and deploy"
                    say "To stop, choose Reject there: a run that waits holds up every later deploy."
                    say ""
                fi
                status "  Waiting for your approval."
                ;;
            pending:*)
                holder="$(gate_holder)"
                if [ -n "$holder" ]; then
                    status "  Another run holds production. Reject it in the browser (Review deployments → Reject), or approve it to let it go first: ${holder}"
                else
                    status "  ${url}: another production deploy is running."
                fi
                ;;
            in_progress:*)
                status "  ${url}: deploying to production."
                ;;
            *)
                status "  ${url}: the production job is ${job_status}."
                ;;
        esac
        nap
    done
}

before_production() {
    if cgrep -qF "${STAGING_JOB} / " <<< "$1"; then
        printf 'deploying to staging'
    else
        printf 'checking the commit and its images'
    fi
}

check_production() {
    if ! prod_runs_release; then
        # The record can come a moment after the job.
        nap
        if ! prod_runs_release; then
            die "$(run_url "$REQUEST") deployed ${R}, but GitHub does not say that production runs it now: the newest production deploy is $(prod_text). Nothing is tagged."
        fi
    fi
    say "Production runs ${R}."
}

# build_changes <commit>: the change list in $WORK/changes, the number in VERSION and BUMP.
build_changes() {
    local proposal
    WORK="$(mktemp -d)"
    if ! proposal="$("$SCRIPT_DIR/release-changes.sh" --out-dir "$WORK/changes" "$1")"; then
        die "the change list could not be built."
    fi
    BUMP="$(sed -n 's/^bump=//p' <<< "$proposal")"
    VERSION="$(sed -n 's/^version=v//p' <<< "$proposal")"
    say ""
    cat "$WORK/changes/changes.md"
    say ""
    if [ "$BUMP" = none ]; then
        say "No change raises the version number, so no release is proposed (newest release: ${NEWEST_TAG:-none})."
    else
        say "Proposed version: v${VERSION} (${BUMP}; newest release: ${NEWEST_TAG:-none})."
    fi
    if cgrep -qx 'app_changed=yes' <<< "$proposal"; then
        say "The desktop app or the patcher changed since $(sed -n 's/^desktop_tag=//p' <<< "$proposal"). It has its own release (runbook, \"Cutting a desktop release\")."
    fi
}

# The Claude account that writes the notes, when the terminal names none: the backlog loop's one.
choose_claude_account() {
    local dir=""
    if [ -n "${CLAUDE_CONFIG_DIR:-}" ] || [ ! -f "$SCRIPT_DIR/claude-loop.conf" ]; then
        return 0
    fi
    dir="$(sed -n 's/^claude_config_dir=//p' "$SCRIPT_DIR/claude-loop.conf")"
    case "$dir" in
        '') return 0 ;;
        /*) ;;
        *) dir="${HOME}/${dir}" ;;
    esac
    if [ -d "$dir" ]; then
        export CLAUDE_CONFIG_DIR="$dir"
    fi
}

start_notes() {
    local input="$WORK/notes-prompt.txt"
    if [ -n "$AI_OFF" ]; then
        say "AI notes are off (${AI_OFF}): the raw change list will be used."
        return 0
    fi
    {
        cat "$SCRIPT_DIR/release-notes-prompt.txt"
        printf '\n---\n\n'
        printf 'Previous release: %s\n' "${NEWEST_TAG:-none}"
        printf 'Server images: sha-%s\n\n' "${R:0:7}"
        cat "$WORK/changes/notes-input.md"
    } | LC_ALL=C sed 's/@/(at)/g' > "$input"
    mkdir -p "$WORK/notes-cwd"
    choose_claude_account
    # The list holds texts of public issues. No tools is not enough: for every `@path` in a prompt, Claude
    # Code adds that file by itself. So no @ reaches the call, and its settings refuse every read
    # (ADR-0070, 2026-12-29). The empty folder and --safe-mode keep every CLAUDE.md and hook out. Its
    # stdin is the file, so it never reads the owner's answers, and exec makes its PID the one to stop.
    (
        cd "$WORK/notes-cwd" || exit 2
        exec "$CLAUDE" -p --safe-mode --tools "" --strict-mcp-config --settings "$NOTES_SETTINGS" \
            --no-session-persistence --output-format json \
            < "$input" > "$WORK/notes.json" 2> "$WORK/notes.err"
    ) &
    NOTES_PID=$!
    say "Writing the release notes in the background."
}

# raw_notes <the line above the list, which is published too>
raw_notes() {
    {
        printf '> %s\n\n' "$1"
        cat "$WORK/changes/changes.md"
    } > "$WORK/notes.md"
    say "Using the raw change list. ${1}"
}

# What the call itself said about its failure. For the terminal only: it can name the account.
show_claude_error() {
    local said
    said="$("$JQ" -r 'select(.is_error == true) | .result // empty' "$WORK/notes.json" 2>/dev/null)" || said=""
    said="${said:-$(tail -n 5 "$WORK/notes.err" 2>/dev/null)}"
    if [ -n "$said" ]; then
        printf 'The claude call said: %s\n' "$said" >&2
    fi
}

ai_failed() {
    show_claude_error
    raw_notes "The AI release notes failed ($1), so these notes are the raw change list."
}

collect_notes() {
    local waited=0 answer rc=0 result
    if [ -n "$AI_OFF" ]; then
        raw_notes "The AI release notes are off (${AI_OFF}), so these notes are the raw change list."
        return 0
    fi
    while notes_running && [ "$waited" -lt $((NOTES_GRACE * 5)) ]; do
        sleep 0.2
        waited=$((waited + 1))
    done
    if notes_running; then
        drop_typed_ahead
        say "The AI notes are still being written. Type r and Enter for the raw list, or wait."
        while notes_running; do
            if IFS= read -r -t 1 answer; then
                if [ "$answer" = r ]; then
                    stop_notes
                    NOTES_PID=""
                    raw_notes "These notes are the raw change list: the AI notes were not ready."
                    return 0
                fi
            elif [ "$?" -le 128 ]; then
                # No more input will come (not a timeout), so only the notes can end the wait.
                sleep 1
            fi
        done
    fi
    wait "$NOTES_PID" || rc=$?
    NOTES_PID=""
    if [ "$rc" -ne 0 ]; then
        ai_failed "the claude call exited with ${rc}"
        return 0
    fi
    result="$("$JQ" -r 'if .is_error == true then empty else (.result // empty) end' "$WORK/notes.json" 2>/dev/null)" || result=""
    result="${result//$'\r'/}"
    if [ -z "$result" ]; then
        ai_failed "the claude call returned no notes: an error or a usage limit"
    elif ! cgrep -q '^## ' <<< "$result"; then
        ai_failed "the answer has no ## heading"
    else
        printf '%s\n' "$result" > "$WORK/notes.md"
    fi
}

# Prints the version without a leading v when $1 is X.Y.Z (or vX.Y.Z) above the newest tag.
check_version() {
    local typed="${1#v}"
    if [[ ! "$typed" =~ $VERSION_PATTERN ]]; then
        say "'$1' is not a version like 0.3.0." >&2
        return 1
    fi
    if [ -n "$NEWEST_TAG" ]; then
        if [ "${NEWEST_TAG#v}" = "$typed" ] || [ "$(higher_of "${NEWEST_TAG#v}" "$typed")" != "$typed" ]; then
            say "${typed} is not above the newest release, ${NEWEST_TAG}." >&2
            return 1
        fi
    fi
    printf '%s' "$typed"
}

edit_notes() {
    local editor
    if ! editor="$(git var GIT_EDITOR)"; then
        say "No editor is set (GIT_EDITOR, core.editor, VISUAL or EDITOR); the notes stay as they were."
        return 0
    fi
    cp "$WORK/notes.md" "$WORK/notes.edit.md"
    if sh -c "${editor} \"\$@\"" "$editor" "$WORK/notes.edit.md"; then
        mv "$WORK/notes.edit.md" "$WORK/notes.md"
    else
        say "The editor failed; the notes stay as they were."
    fi
}

# The last question can stay open for hours, so what it rests on is read again after the answer.
check_before_publish() {
    local newest
    STOP_NOTE="Nothing is published. The notes are kept in ${PUBLISH_KEEP}."
    fetch_origin || die "git fetch failed."
    newest="$(newest_version_tag)"
    if [ "$newest" != "$NEWEST_TAG" ]; then
        die "the newest release was ${NEWEST_TAG:-none} when this script started, and now it is ${newest:-none}. Start this script again."
    fi
    if ! prod_runs_release; then
        die "GitHub does not say any more that production runs ${R}: the newest production deploy is $(prod_text)."
    fi
    STOP_NOTE=""
}

# The notes go to the clone's .git folder first (the work folder is deleted on exit), for the
# by-hand commands. Once the tag exists, every way out, Ctrl-C included, goes through
# finish_interrupted_publish.
publish() {
    local tag="v${VERSION}" url
    PUBLISH_KEEP="$(git rev-parse --absolute-git-dir)/release-notes-${tag}.md"
    cp "$WORK/notes.md" "$PUBLISH_KEEP"
    check_before_publish
    if ! git tag -a "$tag" "$R" -m "$tag"; then
        # PUBLISH_TAG stays empty: a tag that exists already is somebody else's, and the exit must not touch it.
        die "the tag ${tag} could not be made, so nothing is published. Fix the cause, then start this script again (it writes new notes), or finish by hand with the notes kept in ${PUBLISH_KEEP}:
$(finish_lines "$tag" no)"
    fi
    PUBLISH_TAG="$tag"
    if ! git push origin "$tag"; then
        die "the tag ${tag} could not be pushed."
    fi
    PUSHED=1
    if ! url="$(ghx release create "$tag" --verify-tag --latest --title "$tag" --notes-file "$WORK/notes.md")"; then
        die "the GitHub Release ${tag} could not be created."
    fi
    RELEASED=1
    rm -f "$PUBLISH_KEEP"
    url="$(tail -n 1 <<< "$url")"
    say "Published ${tag}: ${url}"
}

usage() {
    echo "usage: scripts/release.sh [--list]   (run it in a clone of the repo, in a terminal)" >&2
    exit 2
}

if [ "$#" -gt 1 ]; then
    usage
elif [ "$#" -eq 1 ]; then
    [ "$1" = --list ] || usage
    LIST_ONLY=yes
fi

trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# --- 1. Tools ------------------------------------------------------------------------------------
command -v git >/dev/null 2>&1 || die_tool "git is not installed."
command -v gh >/dev/null 2>&1 || die_tool "gh is not installed (https://cli.github.com)."
if ! repo_root="$(git rev-parse --show-toplevel 2>/dev/null)"; then
    die_tool "run it inside a clone of the repo."
fi
cd "$repo_root"
LOGIN="$(ghx api user --jq .login 2>&1)" || die_tool "gh is not signed in, or GitHub did not answer: ${LOGIN}
To sign in, run: gh auth login"
REPO="$(ghx repo view --json nameWithOwner --jq .nameWithOwner)" || die_tool "gh cannot tell which GitHub repository this clone is."
export GITHUB_REPOSITORY="$REPO"
if ! command -v "$JQ" >/dev/null 2>&1; then
    AI_OFF="jq is not installed"
elif ! command -v "$CLAUDE" >/dev/null 2>&1; then
    AI_OFF="the claude CLI is not installed"
fi
if [ "$LIST_ONLY" = no ]; then
    say "Releasing ${REPO} as ${LOGIN}."
fi
fetch_origin || die "git fetch failed."

NEWEST_TAG="$(newest_version_tag)"
if [ -n "$NEWEST_TAG" ]; then
    # A tag only this clone has (a run stopped half-way, a hand mistake) would hide what is not
    # released yet, and the next run would say there is nothing new.
    remote_rc=0
    git ls-remote --exit-code --tags origin "refs/tags/${NEWEST_TAG}" >/dev/null || remote_rc=$?
    case "$remote_rc" in
        0) ;;
        2) die "the newest tag here, ${NEWEST_TAG}, is not on GitHub (an earlier run may have stopped half-way). Delete it (git tag -d ${NEWEST_TAG}) and start again. Only if you mean to finish that release by hand: git push origin ${NEWEST_TAG}, then gh release create ${NEWEST_TAG} --verify-tag --latest --title \"${NEWEST_TAG}\" --notes-file <notes>." ;;
        *) die "GitHub could not be asked whether ${NEWEST_TAG} is there (git ls-remote exited ${remote_rc})." ;;
    esac
    # A tag on GitHub with no GitHub Release is a release a stopped run did not finish.
    if ! newest_release="$(ghx api "repos/${REPO}/releases/tags/${NEWEST_TAG}" --jq '.tag_name' 2>&1)"; then
        kept="$(git rev-parse --absolute-git-dir)/release-notes-${NEWEST_TAG}.md"
        [ -f "$kept" ] || kept="<notes>"
        die "the newest tag, ${NEWEST_TAG}, has no GitHub Release, or GitHub could not be asked (${newest_release}). If a run stopped after its push, finish that release first:
  gh release create ${NEWEST_TAG} --verify-tag --latest --title \"${NEWEST_TAG}\" --notes-file \"${kept}\"
then start again."
    fi
fi

if [ "$LIST_ONLY" = yes ]; then
    build_changes origin/main
    say "The list goes up to $(git log -1 --format='%h' origin/main), the tip of main, whatever its CI says."
    exit 0
fi

# --- 2. The release commit -----------------------------------------------------------------------
if [ -n "$NEWEST_TAG" ]; then
    candidates="$(git rev-list --first-parent "$(git rev-parse "${NEWEST_TAG}^{commit}")..origin/main")"
else
    candidates="$(git rev-list --first-parent origin/main)"
fi

while IFS= read -r c; do
    [ -n "$c" ] || continue
    reads=0
    while true; do
        runs="$(commit_runs "$c")" || die "the runs of ${c} could not be read."
        if [ -n "$(pick_run "$runs" "$CI_WORKFLOW")" ]; then
            R="$c"
            break 2
        fi
        if [ -n "$(pick_run "$runs" "$GITLEAKS_WORKFLOW")" ]; then
            if [ "$reads" -ge 1 ]; then
                say "$(git log -1 --format='%h %s' "$c"): no CI run (it changed only files CI ignores), so it was never deployed. Looking at the commit before it."
                break
            fi
            reads=1
            nap
            continue
        fi
        if cgrep -qiE "$SKIP_MARKERS" <<< "$(git log -1 --format=%B "$c")"; then
            say "$(git log -1 --format='%h %s' "$c"): its message skips GitHub Actions, so it has no runs. Looking at the commit before it."
            break
        fi
        status "$(git log -1 --format='%h %s' "$c"): no CI or gitleaks run yet, waiting for GitHub."
        nap
    done
done <<< "$candidates"

if [ -z "$R" ]; then
    say "Nothing new to release: no deployable commit on main since ${NEWEST_TAG:-the start of the history}."
    exit 0
fi
say "Release commit: $(git log -1 --format='%h %s' "$R")"
if ! git cat-file -e "${R}:${ADR_0070}" 2>/dev/null; then
    die "${R} does not contain ADR-0070, so it must not be tagged (runbook, \"Releases\")."
fi

while true; do
    runs="$(commit_runs "$R")" || die "the runs of ${R} could not be read."
    IFS="$US" read -r _ _ ci_status ci_conclusion ci_url <<< "$(pick_run "$runs" "$CI_WORKFLOW")"
    [ "$ci_status" = completed ] && break
    status "  CI of ${R}: ${ci_status} (${ci_url})."
    nap
done
case "$ci_conclusion" in
    success) say "CI of ${R} passed." ;;
    cancelled) die "CI of ${R} was cancelled: ${ci_url}. A newer push to main does that. Start this script again to release the newer commit. Nothing is deployed or tagged." ;;
    *) die "CI of ${R} ended '${ci_conclusion}': ${ci_url}. Nothing is deployed or tagged." ;;
esac

# --- 3. The change list, the number and the notes ------------------------------------------------
build_changes "$R"
if [ "$BUMP" = none ]; then
    IFS=. read -r major minor patch <<< "${NEWEST_TAG#v}"
    say "To deploy without a release, use Run workflow: https://github.com/${REPO}/actions/workflows/cd.yml"
    drop_typed_ahead
    while true; do
        printf 'Type a version to release anyway (the next patch is %s, the next minor %s), or press Enter to stop: ' \
            "${major:-0}.${minor:-0}.$((${patch:-0} + 1))" "${major:-0}.$((${minor:-0} + 1)).0"
        IFS= read -r answer || answer=""
        if [ -z "$answer" ]; then
            say "Stopped. Nothing was deployed or tagged."
            exit 0
        fi
        if VERSION="$(check_version "$answer")"; then
            break
        fi
    done
fi
start_notes

# --- 4. Production --------------------------------------------------------------------------------
if prod_runs_release; then
    say "GitHub's newest good production deploy is of ${R}, so no new deploy is asked for: ${PROD_URL}"
    say "A deploy by hand on the server leaves no record on GitHub. After one, choose q and deploy with Run workflow first."
else
    stop_if_production_is_newer
    find_request
    if [ -z "$REQUEST" ]; then
        say "GitHub does not say that production runs it. The newest production deploy: $(prod_text)."
        request_production
    fi
    follow_request
    check_production
fi

# --- 5. The notes ---------------------------------------------------------------------------------
collect_notes

# --- 6. The owner's yes ---------------------------------------------------------------------------
while true; do
    say ""
    say "===== v${VERSION} on ${R} ====="
    cat "$WORK/notes.md"
    say "====="
    drop_typed_ahead
    printf 'y = publish, e = edit the notes, v = change the version, q = stop: '
    if ! IFS= read -r answer; then
        say ""
        say "No answer: stopping. Nothing was tagged or published."
        exit 1
    fi
    case "$answer" in
        y) break ;;
        e) edit_notes ;;
        v)
            printf 'New version (X.Y.Z): '
            IFS= read -r answer || answer=""
            if typed="$(check_version "$answer")"; then
                VERSION="$typed"
            fi
            ;;
        q)
            say "Stopped. Nothing was tagged or published."
            exit 0
            ;;
        '') say "Type y to publish." ;;
        *) say "Unknown answer '${answer}'." ;;
    esac
done

# --- 7. Publish -----------------------------------------------------------------------------------
publish
