#!/usr/bin/env bash
#
# Deletes the branches of merged Dependabot pull requests, because Dependabot loses its next pull
# request with the same branch name while the old branch exists (#1763; why, and the owner's
# ruling: ADR-0060, amendment of 2026-12-19). delete-merged-dependabot-branches.yml runs it.
#
# It reads only the branches under dependabot/, so it never touches one of ours. It deletes a branch
# only when all three hold:
#   * no pull request is open on it;
#   * its newest pull request was opened by dependabot[bot] and merged;
#   * the branch still points at that pull request's head commit, read right before the delete.
# A merged one that points at another commit fails the run: it blocks Dependabot like the others,
# and only a person can tell why it moved. A branch with no pull request, or whose newest pull
# request was closed without a merge or opened by someone else, stays with a warning: the ruling
# covers merged branches only. An answer the script cannot read fails that branch, and the run
# fails after the other branches.
#
# Env:     GH_REPO (required, owner/name); `gh` needs a token that can write the contents and read
#          the pull requests (GH_TOKEN in CI). GITHUB_STEP_SUMMARY (optional) gets one line per branch.
# Output:  one DELETED, GONE, KEPT or FAIL line per branch on stdout, as a ::warning:: or ::error::
#          line where one applies; under a FAIL line, GitHub's answer when there was one.
# Exit:    0 = every branch deleted, already gone, or kept on purpose; 1 = a branch or the list
#          failed; 2 = usage error.
#
# CI-only (Linux), so it has no .ps1 twin.
set -euo pipefail
export LC_ALL=C

if [ -z "${GH_REPO:-}" ]; then
    echo '::error::delete-merged-dependabot-branches.sh: GH_REPO is not set.' >&2
    exit 2
fi
if ! [[ "$GH_REPO" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]]; then
    echo "::error::delete-merged-dependabot-branches.sh: GH_REPO '$GH_REPO' is not owner/name." >&2
    exit 2
fi

owner="${GH_REPO%%/*}"
err_file="$(mktemp)"
trap 'rm -f "$err_file"' EXIT
failed=0

summary() {
    if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
        printf -- '- %s\n' "$1" >> "$GITHUB_STEP_SUMMARY"
    fi
}

deleted() {
    echo "DELETED $1: $2"
    summary "DELETED \`$1\`: $2"
}

gone() {
    echo "GONE $1: $2"
    summary "GONE \`$1\`: $2"
}

kept() {
    echo "KEPT $1: $2"
    summary "KEPT \`$1\`: $2"
}

kept_with_warning() {
    echo "::warning::KEPT $1: $2"
    summary "KEPT \`$1\`: $2"
}

fail_branch() {
    echo "::error::FAIL $1: $2"
    summary "FAIL \`$1\`: $2"
    if [ -s "$err_file" ]; then
        cat "$err_file"
    fi
    failed=1
}

# Sets REF_STATE to the commit the branch points at, or to `gone` when GitHub answers 404. Returns 1
# when the answer cannot be read. The singular git/ref path matches only this exact name; the plural
# one would also match every branch that starts with it.
read_ref() {
    local answer
    REF_STATE=''
    if answer=$(gh api "repos/$GH_REPO/git/ref/heads/$1" 2> "$err_file"); then
        REF_STATE=$(jq -r 'if type == "object" then .object.sha // "" else "" end' <<< "$answer" 2> /dev/null) \
            || REF_STATE=''
        [[ "$REF_STATE" =~ ^[0-9a-f]{40}$ ]] || { REF_STATE=''; return 1; }
    elif grep -qF 'HTTP 404' "$err_file"; then
        REF_STATE=gone
    else
        return 1
    fi
}

check_branch() {
    local branch="$1" pulls count open newest number login merged head_sha delete_ok delete_err

    # A FAIL line prints this file, so it must never hold the answer of the branch before.
    : > "$err_file"
    if ! [[ "$branch" =~ ^dependabot/[A-Za-z0-9._/+-]+$ ]]; then
        fail_branch "$branch" 'the name has a character this script does not accept; check it by hand'
        return
    fi

    if ! pulls=$(gh api -X GET "repos/$GH_REPO/pulls" -f state=all -f "head=$owner:$branch" \
        -f sort=created -f direction=desc -f per_page=100 2> "$err_file"); then
        fail_branch "$branch" 'could not read its pull requests'
        return
    fi
    if ! count=$(jq -er 'if type == "array" then length else error("not an array") end' <<< "$pulls" 2> /dev/null); then
        fail_branch "$branch" 'the list of its pull requests is not a JSON array'
        return
    fi
    if [ "$count" -eq 0 ]; then
        kept_with_warning "$branch" 'no pull request ever used it'
        return
    fi

    if ! open=$(jq -r '[.[] | select(.state == "open") | .number | tostring] | join(", #")' <<< "$pulls" 2> /dev/null); then
        fail_branch "$branch" 'the list of its pull requests could not be read'
        return
    fi
    if [ -n "$open" ]; then
        kept "$branch" "a pull request is open on it: #$open"
        return
    fi

    # A unit separator, not a tab: read joins runs of tabs, so an empty field would shift the rest.
    newest=$(jq -r '.[0] | [(.number // "" | tostring), (.user.login // ""), (.merged_at // ""), (.head.sha // "")] | join("\u001f")' <<< "$pulls" 2> /dev/null) \
        || newest=''
    IFS=$'\x1f' read -r number login merged head_sha <<< "$newest" || true
    if ! [[ "$number" =~ ^[0-9]+$ ]] || [ -z "$login" ] || ! [[ "$head_sha" =~ ^[0-9a-f]{40}$ ]]; then
        fail_branch "$branch" 'its newest pull request has no number, author or head commit in the answer'
        return
    fi
    if [ "$login" != 'dependabot[bot]' ]; then
        kept_with_warning "$branch" "its newest pull request #$number was opened by $login, not Dependabot"
        return
    fi
    if [ -z "$merged" ]; then
        kept_with_warning "$branch" "its newest pull request #$number was closed without a merge"
        return
    fi

    if ! read_ref "$branch"; then
        fail_branch "$branch" 'could not read the branch'
        return
    fi
    if [ "$REF_STATE" = gone ]; then
        gone "$branch" "#$number was merged, and the branch was already deleted"
        return
    fi
    if [ "$REF_STATE" != "$head_sha" ]; then
        fail_branch "$branch" "#$number was merged at ${head_sha:0:10}, but the branch now points at ${REF_STATE:0:10}; check it by hand"
        return
    fi

    delete_ok=yes
    delete_err=''
    gh api -X DELETE "repos/$GH_REPO/git/refs/heads/$branch" > /dev/null 2> "$err_file" || delete_ok=no
    if [ "$delete_ok" = no ]; then
        delete_err=$(cat "$err_file")
    fi
    if ! read_ref "$branch"; then
        fail_branch "$branch" 'could not read the branch after the delete'
        return
    fi
    if [ "$REF_STATE" != gone ]; then
        if [ "$delete_ok" = no ]; then
            printf '%s\n' "$delete_err" > "$err_file"
            fail_branch "$branch" 'the delete failed, and the branch is still there'
        else
            fail_branch "$branch" 'the delete answered OK, but the branch is still there'
        fi
        return
    fi
    if [ "$delete_ok" = yes ]; then
        deleted "$branch" "#$number was merged"
    else
        gone "$branch" "#$number was merged, and the branch was deleted before this run could"
    fi
}

if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
    echo '## Merged Dependabot branches' >> "$GITHUB_STEP_SUMMARY"
fi

if ! refs=$(gh api --paginate "repos/$GH_REPO/git/matching-refs/heads/dependabot/" 2> "$err_file"); then
    echo '::error::Could not list the Dependabot branches.'
    summary 'FAIL: could not list the Dependabot branches'
    cat "$err_file"
    exit 1
fi
# gh joins the pages of --paginate into one array; -s also takes one array per page. An empty or
# blank answer is no answer: -s reads it as no page, `add` gives null, and iterating null fails.
if ! branches=$(jq -sr 'if all(type == "array") then add | .[] | .ref | ltrimstr("refs/heads/") else error("not an array") end' <<< "$refs" 2> /dev/null); then
    echo '::error::The list of the Dependabot branches is not a JSON array.'
    summary 'FAIL: the list of the Dependabot branches is not a JSON array'
    exit 1
fi

if [ -z "$branches" ]; then
    echo 'No Dependabot branch is left.'
    summary 'No Dependabot branch is left.'
    exit 0
fi

while IFS= read -r branch; do
    check_branch "$branch"
done <<< "$branches"

exit "$failed"
