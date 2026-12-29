#!/usr/bin/env bash
#
# Lists what a release of <commit> would contain and proposes its number (#1440). scripts/release.sh
# calls it, for a release and for --list.
#
# The changes are the first-parent commits between the newest vX.Y.Z tag and <commit>. Each one is a
# squash-merged PR. The files it changed say what it belongs to (owner decision of 2026-12-29):
#   * a server file (SERVER_PATHS: the website, the two APIs and their configuration) → a server change;
#   * otherwise an app file (APP_PATHS: the desktop app, the patcher, the installer) → the app group;
#   * otherwise docs, tests, packages or tooling → its own group.
# Only a server change raises the number, by the labels of its closing issues in this repository (a
# dependabot PR can close issues in another one). The wiki page Wersje-systemu says how:
#   * type-feature → the next minor (v0.2.1 → v0.3.0);
#   * otherwise type-bug → the next patch (v0.2.1 → v0.2.2);
#   * otherwise nothing is proposed.
# The app has its own numbers (desktop-vX.Y.Z), so its changes never raise this one, whatever the title
# of the issue says. Nothing here ever proposes 1.0.0: that is the owner's call (epic #1346).
#
# A PR whose closing issues cannot be read is retried once. After that it is listed with a warning and
# never raises the number.
#
# Usage:   release-changes.sh --out-dir <dir> <commit>
# Env:     GITHUB_REPOSITORY (owner/name); `gh` signed in with read access.
# Writes:  <dir>/proposal       key=value lines, also printed on stdout:
#                               commit, base_tag, bump (minor | patch | none), version (vX.Y.Z or
#                               empty), changes, features, fixes, server_other, server_no_issue, app,
#                               other, unreadable, desktop_tag (the newest desktop-vX.Y.Z tag or empty),
#                               app_changed (yes when a file the app ships changed between that tag and
#                               <commit>; a new package version alone does not count, because
#                               Directory.Packages.props holds the server's packages too)
#          <dir>/changes.md     the grouped change list in Markdown (the raw release notes)
#          <dir>/notes-input.md the same list with the sections of each issue that say what changed, for
#                               the notes call
# Exit:    0 = done, 1 = git could not read the files of a commit, 2 = usage error or a commit that does
#          not exist, 3 = GitHub could not be read.
#
# Bash only: release.sh runs it in Git Bash on Windows too, so it has no .ps1 twin.
set -euo pipefail
export LC_ALL=C

SERVER_PATHS='^src/(Frontend|TranslationSystem|AuthSystem|SharedKernel|Utilities)/|^compose\.hetzner\.yaml$|^\.docker/hetzner/|^Dockerfile\.migrator\.prod$'
APP_PATHS='^src/(Player|Patcher)/|^installer/|^[^/]+\.bat$'
# The app also ships this shared project. It counts here only for app_changed: a PR that changes it is a
# server change, because the website and the APIs use it too.
APP_SHARED_PATHS='^src/Utilities/LotroKoniecDev\.Hateoas\.Abstractions/'
APP_GROUP='Desktop app and patcher (released on their own as desktop-vX.Y.Z)'
VERSION_PATTERN='^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
# Fields of one issue are split by the unit separator: `read` folds a run of tabs into one, so an
# issue with no labels would shift its body into the labels field.
US=$'\037'

usage() {
    echo "usage: release-changes.sh --out-dir <dir> <commit>" >&2
    exit 2
}

# Prints the body of the `## <heading>` section of the Markdown on stdin, without the blank lines
# around it. Empty when the section is missing.
section() {
    awk -v heading="$1" '
        { sub(/\r$/, "") }
        /^## / {
            if (inside) { exit }
            if ($0 ~ ("^## +" heading "([^A-Za-z].*)?$")) { inside = 1; next }
        }
        inside { lines[++count] = $0 }
        END {
            first = 1
            while (first <= count && lines[first] ~ /^[[:space:]]*$/) { first++ }
            last = count
            while (last >= first && lines[last] ~ /^[[:space:]]*$/) { last-- }
            for (i = first; i <= last; i++) { print lines[i] }
        }
    '
}

# Runs `gh "$@"` and, when it fails, once more. Prints its stdout; returns its exit code. Only the
# second try shows gh's error, so a blip that the retry fixes leaves no noise in the log.
gh_read() {
    local output
    if output="$(gh "$@" 2>/dev/null)"; then
        printf '%s' "$output"
        return 0
    fi
    output="$(gh "$@")" || return $?
    printf '%s' "$output"
}

# Prints the newest tag of the form $1X.Y.Z ($1 = v or desktop-v), or nothing.
newest_tag() {
    local tags tag
    tags="$(git tag --list "${1}*" --sort=-v:refname)"
    while IFS= read -r tag; do
        if [[ "$tag" == "$1"* ]] && [[ "v${tag#"$1"}" =~ $VERSION_PATTERN ]]; then
            printf '%s' "$tag"
            return 0
        fi
    done <<< "$tags"
}

out_dir=""
commit=""
while [ "$#" -gt 0 ]; do
    case "$1" in
        --out-dir)
            [ "$#" -ge 2 ] || usage
            out_dir="$2"
            shift 2
            ;;
        -*) usage ;;
        *)
            [ -z "$commit" ] || usage
            commit="$1"
            shift
            ;;
    esac
done
[ -n "$out_dir" ] && [ -n "$commit" ] || usage

if [ -z "${GITHUB_REPOSITORY:-}" ]; then
    echo "release-changes.sh: GITHUB_REPOSITORY is not set." >&2
    exit 2
fi
repo_lower="$(printf '%s' "$GITHUB_REPOSITORY" | tr '[:upper:]' '[:lower:]')"
owner="${GITHUB_REPOSITORY%%/*}"
name="${GITHUB_REPOSITORY#*/}"

if ! sha="$(git rev-parse --verify --quiet "${commit}^{commit}")"; then
    echo "release-changes.sh: '${commit}' is not a commit in this clone." >&2
    exit 2
fi
mkdir -p "$out_dir" || exit 2

base_tag="$(newest_tag v)"
desktop_tag="$(newest_tag desktop-v)"
app_changed=no
if [ -n "$desktop_tag" ]; then
    app_files="$(git -c core.quotePath=false diff --name-only --no-renames "${desktop_tag}^{commit}" "$sha" --)"
    if grep -qE "${APP_PATHS}|${APP_SHARED_PATHS}" <<< "$app_files"; then
        app_changed=yes
    fi
fi

major=0
minor=0
patch=0
if [ -n "$base_tag" ]; then
    [[ "$base_tag" =~ $VERSION_PATTERN ]]
    major="${BASH_REMATCH[1]}"
    minor="${BASH_REMATCH[2]}"
    patch="${BASH_REMATCH[3]}"
    base_sha="$(git rev-parse "${base_tag}^{commit}")"
    commits="$(git rev-list --first-parent --reverse "${base_sha}..${sha}")"
else
    commits="$(git rev-list --first-parent --reverse "$sha")"
fi

# shellcheck disable=SC2016 # GraphQL variables, not shell
query='query($owner: String!, $name: String!, $number: Int!) { repository(owner: $owner, name: $name) { pullRequest(number: $number) { closingIssuesReferences(first: 100) { nodes { number title body repository { nameWithOwner } labels(first: 50) { nodes { name } } } } } } }'
issue_filter='.data.repository.pullRequest.closingIssuesReferences.nodes[] | select((.repository.nameWithOwner | ascii_downcase) == "'"$repo_lower"'") | [(.number | tostring), (.title | gsub("[\t\r\n]"; " ")), ([.labels.nodes[].name] | join(",")), ((.body // "") | @base64)] | join("\u001f")'

# The groups, in the order they are printed. Each has a Markdown list, a notes input and a count.
GROUPS_IN_ORDER='features fixes server_other server_no_issue unreadable app other'
declare -A md=() input=() count=()
for group in $GROUPS_IN_ORDER; do
    md[$group]=""
    input[$group]=""
    count[$group]=0
done
count_changes=0

group_title() {
    case "$1" in
        features) printf 'Features' ;;
        fixes) printf 'Fixes' ;;
        server_other) printf 'Other server changes' ;;
        server_no_issue) printf 'Server changes with no closing issue' ;;
        unreadable) printf 'Server changes whose issues could not be read' ;;
        app) printf '%s' "$APP_GROUP" ;;
        other) printf 'Everything else (docs, tests, packages, tooling)' ;;
    esac
}

# add <group> <list line> <notes input>
add() {
    md[$1]+="- $2"$'\n'
    input[$1]+="$3"$'\n'
    count[$1]=$((${count[$1]} + 1))
}

# One closing issue as notes input: its number, type labels, title and the sections that say what
# changed. "What you get" is in tickets since 2026-12-15 and says it best.
issue_input() {
    local number="$1" title="$2" labels="$3" body="$4" types heading text
    types="$(tr ',' '\n' <<< "$labels" | grep -E '^type-' | paste -sd ',' - || true)"
    printf 'Closes #%s (%s): %s\n' "$number" "${types:-no type label}" "$title"
    for heading in 'Problem' 'Fix' 'What you get'; do
        text="$(section "$heading" <<< "$body")"
        if [ -n "$text" ]; then
            printf '\n%s:\n%s\n' "$heading" "$text"
        fi
    done
}

# Where commit $1 belongs, by the files it changed: server, app or other. A moved file counts with both
# its paths, and -m makes a merge commit list files too.
place_of() {
    local files
    files="$(git -c core.quotePath=false diff-tree --root -r -m --no-commit-id --name-only --no-renames "$1")" || return 1
    if grep -qE "$SERVER_PATHS" <<< "$files"; then
        printf 'server'
    elif grep -qE "$APP_PATHS" <<< "$files"; then
        printf 'app'
    else
        printf 'other'
    fi
}

while IFS= read -r c; do
    [ -n "$c" ] || continue
    count_changes=$((count_changes + 1))
    if ! pr="$(gh_read api "repos/${GITHUB_REPOSITORY}/commits/${c}/pulls" \
        --jq '(map(select(.merge_commit_sha == "'"$c"'")) + map(select(.merged_at != null))) | first // empty | "\(.number)\t\(.title | gsub("[\t\r\n]"; " "))"')"; then
        echo "release-changes.sh: the pull request of ${c} could not be read." >&2
        exit 3
    fi
    pr="${pr//$'\r'/}"
    place="$(place_of "$c")"
    group="$place"
    if [ "$place" = server ]; then
        group=server_no_issue
    fi
    if [ -z "$pr" ]; then
        subject="$(git log -1 --format=%s "$c")"
        short="$(git rev-parse --short=7 "$c")"
        add "$group" "${short} ${subject} (no pull request)" "### Commit ${short}: ${subject}"$'\n'
        continue
    fi
    pr_number="${pr%%$'\t'*}"
    pr_title="${pr#*$'\t'}"
    heading="### PR #${pr_number}: ${pr_title}"$'\n'

    if ! issues="$(gh_read api graphql -f query="$query" -f owner="$owner" -f name="$name" \
        -F number="$pr_number" --jq "$issue_filter")"; then
        if [ "$place" = server ]; then
            group=unreadable
            echo "WARNING: release-changes.sh: the closing issues of #${pr_number} could not be read, so it never raises the number." >&2
        fi
        add "$group" "#${pr_number} ${pr_title}" "$heading"
        continue
    fi
    issues="${issues//$'\r'/}"

    refs=""
    issues_input=""
    all_labels=","
    while IFS="$US" read -r number title labels body64; do
        [ -n "$number" ] || continue
        body="$(base64 -d <<< "$body64" 2>/dev/null || true)"
        refs+="${refs:+, }#${number}"
        issues_input+="$(issue_input "$number" "$title" "$labels" "$body")"$'\n\n'
        all_labels+="${labels},"
    done <<< "$issues"

    if [ "$place" = server ] && [ -n "$refs" ]; then
        case "$all_labels" in
            *,type-feature,*) group=features ;;
            *,type-bug,*) group=fixes ;;
            *) group=server_other ;;
        esac
    fi
    add "$group" "#${pr_number} ${pr_title}${refs:+ (closes ${refs})}" "${heading}${issues_input}"
done <<< "$commits"

if [ "${count[features]}" -gt 0 ]; then
    bump='minor'
    version="v${major}.$((minor + 1)).0"
elif [ "${count[fixes]}" -gt 0 ]; then
    bump='patch'
    version="v${major}.${minor}.$((patch + 1))"
else
    bump='none'
    version=""
fi

# write_groups <heading level> <name of the array>
write_groups() {
    local -n texts="$2"
    local group
    for group in $GROUPS_IN_ORDER; do
        if [ -n "${texts[$group]}" ]; then
            printf '%s %s\n\n%s\n' "$1" "$(group_title "$group")" "${texts[$group]}"
        fi
    done
}

{
    if [ "$count_changes" -eq 0 ]; then
        printf 'No changes since %s.\n' "${base_tag:-the start of the history}"
    fi
    write_groups '###' md
} > "$out_dir/changes.md"
write_groups '##' input > "$out_dir/notes-input.md"

{
    printf '%s\n' "commit=${sha}" "base_tag=${base_tag}" "bump=${bump}" "version=${version}" "changes=${count_changes}"
    for group in $GROUPS_IN_ORDER; do
        printf '%s=%s\n' "$group" "${count[$group]}"
    done
    printf '%s\n' "desktop_tag=${desktop_tag}" "app_changed=${app_changed}"
} | tee "$out_dir/proposal"
