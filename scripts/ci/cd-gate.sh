#!/usr/bin/env bash
#
# CD's CI-success gate (audit 0001 C2, #1336): decides whether a CD run may build and deploy, and
# pins the commit it builds. cd.yml's `gate` job runs it.
#
# A `workflow_run` goes on only when every one of these holds:
#   * the CI run concluded `success` on a branch named `main`;
#   * a `push` in this repository started it, because a fork's branch can also be called `main`;
#   * the tested commit is on `main` itself. A writer can push a TAG named `main`, and GitHub then puts
#     `main` in head_branch with event `push` from this repository. Only the commit's place in history
#     tells the two apart, so an unmerged commit never reaches build-and-push with ref `main`.
# Such a run deploys staging only. Production is deployed on request (ADR-0091): somebody starts cd.yml
# by hand (`workflow_dispatch`) from `main`, with one of these:
#   * `commit`, a full SHA: the commit must be on `main`, and its newest CI run must be green;
#   * nothing: the commit of the newest green CI run on `main`. It must be on `main` too, because of
#     the tag named `main`;
#   * `image_tag` (a rollback, an emergency): not CI-gated, pinned to the dispatched commit.
# From another branch a dispatch without `commit` passes and only builds: the environments allow only
# `main`, so its deploy jobs are refused (#1336).
#
# Env:     EVENT_NAME, FALLBACK_SHA (github.sha), GITHUB_REPOSITORY (all required); for a workflow_run
#          also WR_CONCLUSION, WR_BRANCH, WR_EVENT, WR_HEAD_REPO, WR_SHA, WR_ID, WR_URL; for a
#          workflow_dispatch also GITHUB_REF (required), INPUT_COMMIT and INPUT_IMAGE_TAG; `gh` needs a
#          token with `contents: read` and `actions: read` (GH_TOKEN in CI).
# Output:  proceed=<true|false>, deploy_sha=<sha>, short_sha=<7 chars> on stdout and in $GITHUB_OUTPUT
#          when set; the reason goes to $GITHUB_STEP_SUMMARY when set.
# Exit:    0 = a verdict was written (a refused workflow_run included, because nobody asked for it),
#          1 = a refused request, so the person who started the run sees it red, 2 = usage error.
#
# CI-only (Linux runners), so it has no .ps1 twin.
set -euo pipefail
export LC_ALL=C

for name in EVENT_NAME FALLBACK_SHA GITHUB_REPOSITORY; do
    if [ -z "${!name:-}" ]; then
        echo "::error::cd-gate.sh: ${name} is not set." >&2
        exit 2
    fi
done

summary() {
    cat >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
}

is_full_sha() {
    [[ "$1" =~ ^[0-9a-f]{40}$ ]]
}

# The tested commit is on main when main is the commit itself or a descendant of it. The branch is
# resolved through the branches API, which reads only branches, so a tag named `main` cannot answer.
# Any API failure counts as "not on main".
commit_is_on_main() {
    local main_sha status
    main_sha="$(gh api "repos/${GITHUB_REPOSITORY}/branches/main" --jq '.commit.sha')" || return 1
    is_full_sha "$main_sha" || return 1
    status="$(gh api "repos/${GITHUB_REPOSITORY}/compare/${1}...${main_sha}" --jq '.status')" || return 1
    [ "$status" = "identical" ] || [ "$status" = "ahead" ]
}

newest_green_commit() {
    gh api "repos/${GITHUB_REPOSITORY}/actions/workflows/ci.yml/runs?branch=main&event=push&status=success&per_page=1" \
        --jq '.workflow_runs[0].head_sha // empty'
}

# Prints "<status> <conclusion> <url>" of the newest CI run of commit $1, or nothing.
ci_run_of() {
    gh api "repos/${GITHUB_REPOSITORY}/actions/workflows/ci.yml/runs?head_sha=${1}&event=push&per_page=1" \
        --jq '.workflow_runs[0] // empty | "\(.status) \(.conclusion // "none") \(.html_url)"'
}

# For a request from main: sets deploy_sha, and reason when the request is refused. A value that is
# not a full SHA is free text, so no message repeats it.
choose_requested_commit() {
    local ci ci_status ci_conclusion ci_url newest
    if [ -z "${INPUT_COMMIT:-}" ]; then
        if ! deploy_sha="$(newest_green_commit)"; then
            reason="GitHub did not say which commit passed CI last. Start the workflow again."
        elif ! is_full_sha "$deploy_sha"; then
            reason="No commit on main has a green CI run."
        elif ! commit_is_on_main "$deploy_sha"; then
            reason="The newest green CI run is for \`${deploy_sha}\`, which is not on main (a tag can also be called main), or GitHub could not confirm it. Name a commit in \`commit\`."
        fi
        return 0
    fi
    deploy_sha="$INPUT_COMMIT"
    if ! is_full_sha "$deploy_sha"; then
        reason="\`commit\` must be a full commit SHA: 40 characters, only 0-9 and a-f."
    elif ! commit_is_on_main "$deploy_sha"; then
        reason="The commit \`${deploy_sha}\` is not on main, or GitHub could not confirm it."
    elif ! ci="$(ci_run_of "$deploy_sha")"; then
        reason="GitHub did not answer about the CI run of \`${deploy_sha}\`. Start the workflow again."
    elif [ -z "$ci" ]; then
        newest="$(newest_green_commit)" || newest=""
        reason="The commit \`${deploy_sha}\` has no CI run, so it was never tested and has no images. The newest commit with a green CI is \`${newest:-unknown}\`."
    else
        read -r ci_status ci_conclusion ci_url <<< "$ci"
        if [ "$ci_status" != "completed" ]; then
            reason="CI of \`${deploy_sha}\` has not finished: **${ci_status}** (${ci_url}). Start the workflow again when it is green."
        elif [ "$ci_conclusion" != "success" ]; then
            reason="CI of \`${deploy_sha}\` concluded **${ci_conclusion}** (${ci_url})."
        fi
    fi
}

proceed=false
refused_request=false
deploy_sha="$FALLBACK_SHA"

if [ "$EVENT_NAME" = "workflow_run" ]; then
    deploy_sha="${WR_SHA:-}"
    reason=""
    if [ "${WR_CONCLUSION:-}" != "success" ]; then
        reason="CI concluded **${WR_CONCLUSION:-unknown}**."
    elif [ "${WR_BRANCH:-}" != "main" ]; then
        reason="CI ran on **${WR_BRANCH:-unknown}**, not on main."
    elif [ "${WR_EVENT:-}" != "push" ]; then
        reason="A **${WR_EVENT:-unknown}** started the CI run, not a push."
    elif [ "${WR_HEAD_REPO:-}" != "$GITHUB_REPOSITORY" ]; then
        reason="The CI run came from **${WR_HEAD_REPO:-unknown}**, not from this repository."
    elif ! is_full_sha "$deploy_sha"; then
        reason="The tested commit \`${deploy_sha:-<empty>}\` is not a full commit SHA."
    elif ! commit_is_on_main "$deploy_sha"; then
        reason="The tested commit \`${deploy_sha}\` is not on main (a tag can also be called main), or GitHub could not confirm it."
    else
        proceed=true
    fi

    if [ "$proceed" = "true" ]; then
        summary <<EOF
### ✅ CI gate passed — staging

- CI run [#${WR_ID:-?}](${WR_URL:-}) concluded **${WR_CONCLUSION}** on **${WR_BRANCH}**
- Deploying commit \`${deploy_sha}\` — the exact commit CI tested, and it is on main
- This run deploys staging only. Production is deployed on request: \`scripts/release.sh\`, or *Run workflow* on this workflow.
EOF
    else
        # A refused run still needs a well-formed sha for the outputs below; nothing builds from it.
        is_full_sha "$deploy_sha" || deploy_sha="$FALLBACK_SHA"
        summary <<EOF
### ⏭️ Deploy skipped — no green CI run for a commit pushed to main in this repository

- CI run [#${WR_ID:-?}](${WR_URL:-}) on **${WR_BRANCH:-unknown}**, started by **${WR_EVENT:-unknown}** in **${WR_HEAD_REPO:-unknown}**
- ${reason}
- No image is built and no rollout is attempted.
EOF
    fi
else
    if [ -z "${GITHUB_REF:-}" ]; then
        echo "::error::cd-gate.sh: GITHUB_REF is not set." >&2
        exit 2
    fi
    reason=""
    title="${EVENT_NAME} — not CI-gated"
    if [ -n "${INPUT_COMMIT:-}" ] && [ -n "${INPUT_IMAGE_TAG:-}" ]; then
        reason="Name \`commit\` or \`image_tag\`, not both."
    elif [ -n "${INPUT_COMMIT:-}" ] && [ "$GITHUB_REF" != "refs/heads/main" ]; then
        reason="\`commit\` works only when the workflow is started from the branch main."
    elif [ -z "${INPUT_IMAGE_TAG:-}" ] && [ "$GITHUB_REF" = "refs/heads/main" ]; then
        title="Production requested — the commit is on main and its CI is green"
        choose_requested_commit
    fi

    if [ -n "$reason" ]; then
        refused_request=true
        deploy_sha="$FALLBACK_SHA"
        echo "::error::Request refused: ${reason}" >&2
        summary <<EOF
### ❌ Request refused

- ${reason}
- No image is built and nothing is deployed.
EOF
    else
        proceed=true
        summary <<EOF
### ▶️ ${title}

- Commit \`${deploy_sha}\`
- Only a run from \`main\` may deploy. It deploys staging first, then waits for the approval of production: *Review deployments* → *Approve and deploy*.
EOF
    fi
fi

short_sha="$(printf '%s' "$deploy_sha" | cut -c1-7)"
{
    printf 'proceed=%s\n' "$proceed"
    printf 'deploy_sha=%s\n' "$deploy_sha"
    printf 'short_sha=%s\n' "$short_sha"
} | tee -a "${GITHUB_OUTPUT:-/dev/null}"

if [ "$refused_request" = "true" ]; then
    exit 1
fi
