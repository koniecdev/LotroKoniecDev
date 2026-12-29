#!/usr/bin/env bash
#
# Prod-promotion N-1 gate — baseline & span resolution (#534).
#
# Prod promotion is batched: staging deploys every push to main, prod is deployed on request (ADR-0091)
# and ships several merges at once. That breaks the assumption the migration safety story was built on —
# "previous merge == previous deploy". The PR-time proof (n1-compat.yml) checks HEAD^1, i.e. the
# previous MERGE; ADR-0023's expand → backfill → contract "across ≥ 2 deploys" is a property of
# DEPLOYS. An expand and its contract can ride one approved batch with every per-step check green
# while the release still serving on prod breaks on the dropped column. So at promotion time the
# executable proof (ADR-0024, scripts/n1-compat.sh — it already accepts an arbitrary baseline ref)
# must run against the sha the box is ACTUALLY serving.
#
# This script resolves that baseline and classifies the promotion span; the prod leg of
# .github/workflows/deploy.yml then runs the proof (scripts/ci/n1-promotion-gate.sh) only when the
# span touches Migrations/ files. Resolution order:
#
#   1. GitHub deployments API — the newest deployment of $DEPLOY_ENVIRONMENT that ever reached a
#      `success` status. The HISTORY matters: when a newer deployment succeeds, GitHub re-marks
#      the previous success `inactive`, so "latest status == success" would find nothing and
#      false-bootstrap on a mature environment. A run that failed and rolled back never reached
#      `success` and is skipped; the in-flight run's own record is `in_progress` and is skipped
#      too, so re-promoting a sha that already served resolves to itself (empty span, fast skip).
#   2. The box — the IMAGE_TAG scripts/hetzner/deploy.sh pins in the box .env (`sha-<short>` →
#      commit). Consulted when the API cannot name a baseline, AND as a
#      cross-check when it can (step 3). deploy.sh writes that line LAST and only on success, and a
#      rollback re-runs deploy.sh with the previous tag, so the file describes what is really
#      running: the box cannot claim a NEWER commit than what serves. What it can do is go silent (a
#      .env restored or reprovisioned without the line) — which is why its silence alone is not
#      allowed to bootstrap, see below.
#   3. Cross-check. A deployment record carries the sha of the workflow RUN, not of the artifact
#      that was rolled. Every production run is a request, so its record (and its `success`) names
#      the tip of main at that moment, not the commit it rolled. The box .env is the ground truth, so when the two
#      disagree this takes the OLDER commit — the WIDER span — and an unorderable pair (unrelated
#      histories) fails closed. Never the narrower span: that is how a migration goes unseen.
#      The record alone is never enough, so a box that cannot be read, or that pins no tag, fails
#      closed: a record that names a newer commit than the box runs would hide a migration (#1930).
#
# Bootstrap is the single fail-OPEN verdict, so it takes TWO agreeing signals: the API must
# positively establish that no deployment here ever reached `success`, AND the box must pin no
# IMAGE_TAG. Neither alone is enough — an API window without a `success` is what a promotion pause
# longer than that window looks like on a mature environment (measured 2026-07-27: 100 records ≈ 25
# days, and every superseded candidate lands as `error`), and a silent box can be a .env that lost
# its line while the containers keep serving. Everything else that cannot resolve fails closed.
#
# Verdicts (stdout `key=value` + $GITHUB_OUTPUT when set; human detail on stderr):
#   mode=proof  baseline=<sha>   — Migrations/ files inside <baseline>..<candidate>: run the proof.
#   mode=skip   baseline=<sha|''> — no migrations in the span, or bootstrap (nothing serving).
#
# A deploy by commit only goes forward (ADR-0091 §3), so a candidate older than the commit the box runs is
# refused. This is the place where no race can get past that rule: the approval is given, production's
# lock is held, and the box itself says what it runs.
#
# Exit codes: 0 = verdict emitted, 1 = refused, production runs a newer commit, 2 = cannot resolve.
# Fail CLOSED: an unresolvable baseline blocks the promotion — a gate that cannot compute its input
# must not wave a batch through.
#
# Env: CANDIDATE_SHA (required — the pinned deploy sha, checked out as HEAD with full history),
# GITHUB_REPOSITORY + GH_TOKEN with `deployments: read` (the API leg), DEPLOY_ENVIRONMENT
# (default production), STACK_DIR (default /opt/lotro — the box .env location).
# The `ssh box` alias comes from deploy.yml's "Configure ssh to the box" step, which runs before
# this gate exactly so the box legs have a transport.
#
# Tests: scripts/tests/resolve-prod-baseline.tests.sh (stub `gh` + `ssh` over a fixture repo; CI
# runs them with the other self-tests). CI-only, Linux runners — no .ps1 twin, same as
# classify-changes.sh.
set -euo pipefail

# Any file in any Migrations folder, deliberately broader than n1-compat.yml's
# `src/**/Migrations/**` path filter: a false positive costs one redundant proof, a false negative
# waves a schema change past the gate.
MIGRATIONS_PATTERN='(^|/)Migrations/'

log() { echo "$*" >&2; }

summary() {
    if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
        echo "$*" >> "$GITHUB_STEP_SUMMARY"
    fi
}

emit() {
    verdicts="$(printf 'mode=%s\nbaseline=%s' "$1" "$2")"
    printf '%s\n' "$verdicts"
    if [ -n "${GITHUB_OUTPUT:-}" ]; then
        printf '%s\n' "$verdicts" >> "$GITHUB_OUTPUT"
    fi
}

bootstrap_skip() {
    msg="N-1 promotion gate: BOOTSTRAP — ${1} Nothing is serving that this batch's migrations could break, so the deploy-time proof is skipped (#534); the window closes at the first successful deploy."
    log "$msg"
    summary "$msg"
    emit skip ""
    exit 0
}

# rc 0 = baseline echoed; 3 = the environment has no deployment record at all (bootstrap candidate);
# 4 = API unusable; 5 = records exist but none ever reached `success` (NOT bootstrap — see header).
resolve_via_api() {
    local list_json count i id sha states
    list_json="$(gh api "repos/${GITHUB_REPOSITORY}/deployments?environment=${DEPLOY_ENVIRONMENT}&per_page=100" 2>/dev/null)" || return 4
    count="$(printf '%s' "$list_json" | jq 'length' 2>/dev/null)" || return 4
    # A body that is not the expected array (an object, a truncated page) yields a `length` that is
    # either non-numeric or a key count — an unusable API, never an empty history.
    case "$count" in
        '' | *[!0-9]*) return 4 ;;
    esac
    [ "$count" -gt 0 ] || return 3
    for i in $(seq 0 $((count - 1))); do
        id="$(printf '%s' "$list_json" | jq -r ".[$i].id")" || return 4
        sha="$(printf '%s' "$list_json" | jq -r ".[$i].sha")" || return 4
        states="$(gh api "repos/${GITHUB_REPOSITORY}/deployments/${id}/statuses?per_page=100" 2>/dev/null)" || return 4
        if printf '%s' "$states" | jq -r '.[].state' 2>/dev/null | grep -qx 'success'; then
            printf '%s\n' "$sha"
            return 0
        fi
    done
    return 5
}

# rc 0 = baseline echoed; 2 = the pinned tag names no commit; 3 = no IMAGE_TAG pinned yet (bootstrap
# candidate); 4 = the box did not answer.
resolve_via_box() {
    local tag ref sha
    # `cat … 2>/dev/null | sed` (not `sed … file`): a box without the .env yet — the first-ever
    # deploy — must read as "no tag pinned" (bootstrap), while a dead ssh transport stays a
    # hard failure. The remote shell has no pipefail, so the pipeline's status is sed's.
    # SC2029: the RUNNER must expand ${STACK_DIR} into the remote command — the box has no such
    # variable. Intentional (same convention as deploy.yml's ssh steps).
    # shellcheck disable=SC2029
    tag="$(ssh box "cat ${STACK_DIR}/.env 2>/dev/null | sed -n 's/^IMAGE_TAG=//p'" </dev/null | tail -1 | tr -d '\r')" || {
        log "ERROR: could not read IMAGE_TAG from the box over ssh."
        return 4
    }
    [ -n "$tag" ] || return 3
    case "$tag" in
        *[!A-Za-z0-9._-]*)
            log "ERROR: the box .env pins IMAGE_TAG '${tag}', which is not a legal image tag."
            return 2
            ;;
    esac
    # CD publishes only `sha-<short>` images (ADR-0070). Any other tag names no single commit:
    # `latest` moves, and a git ref of the same name would be a guess.
    if [[ ! "$tag" =~ ^sha-[0-9a-f]{7,40}$ ]]; then
        log "ERROR: the box .env pins IMAGE_TAG '${tag}', which is not a sha-<short> tag, so it names no single commit."
        log "Refusing to guess what is serving (fail closed)."
        return 2
    fi
    ref="${tag#sha-}"
    if sha="$(git rev-parse --verify --quiet "${ref}^{commit}")"; then
        printf '%s\n' "$sha"
        return 0
    fi
    log "ERROR: cannot resolve the box-pinned IMAGE_TAG '${tag}' to a commit (tried '${ref}')."
    log "Refusing to guess what is serving (fail closed)."
    return 2
}

# Sets $baseline + $baseline_source from the box, or exits (bootstrap skip / fail closed).
# $1 = why the API leg could not name a baseline, for the message.
# $2 = 'corroborated' when the API positively established that nothing ever deployed successfully
#      here; 'unconfirmed' when it simply could not be asked. Only a corroborated silence may
#      bootstrap: "the box pins no IMAGE_TAG" is strong evidence (deploy.sh writes that line last
#      and only on success) but not proof — a .env that lost the line looks identical to a box that
#      never rolled, and bootstrap is the one verdict that lets a batch through unproven.
use_box_leg() {
    local box_rc=0
    baseline="$(resolve_via_box)" || box_rc=$?
    case "$box_rc" in
        0)
            baseline_source="IMAGE_TAG pinned in the box .env"
            box_commit="$baseline"
            ;;
        3)
            if [ "$2" = 'corroborated' ]; then
                bootstrap_skip "${1}, and the box pins no IMAGE_TAG either."
            fi
            log "ERROR: the box pins no IMAGE_TAG, but ${1} — so nothing has CONFIRMED that this environment is empty, and one unverified signal is not enough to skip the proof (fail closed)."
            log "Check what the box is running (${STACK_DIR}/.env, docker compose ps). If this really is the first-ever deploy here, dispatch cd.yml with an explicit image_tag — that path bypasses this gate by design."
            exit 2
            ;;
        *) exit 2 ;;
    esac
}

# Widens $baseline to the box's answer when the two disagree; see header step 3.
cross_check_with_box() {
    local box_baseline box_rc=0
    box_baseline="$(resolve_via_box)" || box_rc=$?
    case "$box_rc" in
        0) box_commit="$box_baseline" ;;
        3)
            log "ERROR: the box pins no IMAGE_TAG, so nothing confirms the recorded baseline ${baseline}: the record names the tip of main when its run started, which can be newer than the commit that was deployed (fail closed)."
            log "Put the IMAGE_TAG line of the running release back into ${STACK_DIR}/.env (docker compose ps shows the tag), then run this job again."
            exit 2
            ;;
        2)
            log "ERROR: the tag that the box pins names no commit (the lines above), so nothing confirms the recorded baseline ${baseline} (fail closed). A new run ends the same way until ${STACK_DIR}/.env names the sha-<short> tag of the running release."
            exit 2
            ;;
        *)
            log "ERROR: could not read the box IMAGE_TAG, so nothing confirms the recorded baseline ${baseline}: the record names the tip of main when its run started, which can be newer than the commit that was deployed (fail closed). Run this job again when the box answers."
            exit 2
            ;;
    esac
    if [ "$box_baseline" = "$baseline" ]; then
        log "Cross-check: the IMAGE_TAG pinned on the box agrees with the deployments API."
        return 0
    fi
    log "WARNING: the deployments API and the box disagree about what is serving — API ${baseline}, box ${box_baseline}."
    log "A deployment record names the sha of the workflow RUN, the tip of main when it started, so it can point at a commit the box never served. Taking the OLDER commit (the wider span)."
    if git merge-base --is-ancestor "$box_baseline" "$baseline"; then
        baseline="$box_baseline"
        baseline_source="IMAGE_TAG pinned in the box .env (older than the recorded deployment — widened)"
    elif git merge-base --is-ancestor "$baseline" "$box_baseline"; then
        baseline_source="${baseline_source} (older than the box-pinned tag — kept)"
    else
        log "ERROR: neither baseline is an ancestor of the other — the two sources sit on unrelated histories, so the span cannot be computed (fail closed)."
        log "Resolve by hand: confirm what the box is running (${STACK_DIR}/.env → IMAGE_TAG) and re-deploy that sha before promoting."
        exit 2
    fi
}

if [ -z "${CANDIDATE_SHA:-}" ]; then
    log "ERROR: CANDIDATE_SHA is required (the pinned deploy sha)."
    exit 2
fi
if ! git cat-file -e "${CANDIDATE_SHA}^{commit}" 2>/dev/null; then
    log "ERROR: candidate ${CANDIDATE_SHA} is not in this checkout's history."
    exit 2
fi

# Every stop from here on also stands on the run page. A person who sees only a red job cannot tell a
# batch that is proven bad from one that nobody judged.
say_unjudged() {
    [ "$?" -eq 2 ] || return 0
    msg="N-1 promotion gate: the proof COULD NOT RUN, because the gate could not find out which release production runs. This batch is UNJUDGED — not proven bad, and nothing was deployed to production. The log of this step says what to fix. Then run this job again."
    log "::error::${msg}"
    summary "$msg"
}
trap say_unjudged EXIT

DEPLOY_ENVIRONMENT="${DEPLOY_ENVIRONMENT:-production}"
STACK_DIR="${STACK_DIR:-/opt/lotro}"

baseline=""
baseline_source=""
box_commit=""
api_rc=0
if [ -n "${GITHUB_REPOSITORY:-}" ]; then
    baseline="$(resolve_via_api)" || api_rc=$?
else
    log "GITHUB_REPOSITORY is not set — the deployments API leg cannot run."
    api_rc=4
fi

case "$api_rc" in
    0)
        baseline_source="last successful '${DEPLOY_ENVIRONMENT}' deployment (GitHub deployments API)"
        ;;
    3)
        log "No '${DEPLOY_ENVIRONMENT}' deployment is on record at all — asking the box what it serves before calling this a bootstrap (a stack rolled by hand on the box leaves no record here)."
        use_box_leg "no '${DEPLOY_ENVIRONMENT}' deployment is on record at all" corroborated
        ;;
    4)
        log "WARNING: the deployments API is unusable — resolving from the IMAGE_TAG pinned on the box instead."
        use_box_leg "the deployments API could not be read at all" unconfirmed
        ;;
    5)
        log "WARNING: the API lists '${DEPLOY_ENVIRONMENT}' deployments but none ever reached 'success' — that is what a promotion pause longer than the API window looks like, NOT an empty history. Resolving from the IMAGE_TAG pinned on the box instead."
        use_box_leg "no '${DEPLOY_ENVIRONMENT}' deployment on record ever reached 'success'" corroborated
        ;;
    *)
        exit 2
        ;;
esac

if ! git cat-file -e "${baseline}^{commit}" 2>/dev/null; then
    log "ERROR: baseline ${baseline} (${baseline_source}) is not in this checkout's history."
    log "Refusing to guess the span (fail closed) — is the checkout fetch-depth: 0?"
    exit 2
fi

if [ "$api_rc" -eq 0 ]; then
    cross_check_with_box
fi

if [ "$CANDIDATE_SHA" != "$box_commit" ] && git merge-base --is-ancestor "$CANDIDATE_SHA" "$box_commit"; then
    msg="N-1 promotion gate: REFUSED — production already runs ${box_commit}, which is newer than the requested commit ${CANDIDATE_SHA}. A request by commit only goes forward. Nothing was deployed to production. To roll back, start CD with image_tag (runbook, \"Deploy or roll back by hand\")."
    log "::error::${msg}"
    summary "$msg"
    exit 1
fi

log "Serving baseline: ${baseline} — ${baseline_source}"

if [ "$baseline" = "$CANDIDATE_SHA" ]; then
    msg="N-1 promotion gate: candidate ${CANDIDATE_SHA} is the sha already serving (re-promotion) — empty span, skipping the proof."
    log "$msg"
    summary "$msg"
    emit skip "$baseline"
    exit 0
fi

# --no-renames: with rename detection, a migration moved out of Migrations/ shows only its new path,
# and the span looks schema-free (#1041).
if ! span_files="$(git diff --name-only --no-renames "$baseline" "$CANDIDATE_SHA")"; then
    log "ERROR: git diff ${baseline}..${CANDIDATE_SHA} failed — cannot classify the span (fail closed)."
    exit 2
fi
migration_files="$(printf '%s\n' "$span_files" | grep -E "$MIGRATIONS_PATTERN" || true)"

if [ -z "$migration_files" ]; then
    msg="N-1 promotion gate: no Migrations/ files in ${baseline} → ${CANDIDATE_SHA} — schema unchanged since the serving release; skipping the proof."
    log "$msg"
    summary "$msg"
    emit skip "$baseline"
    exit 0
fi

log "Migrations inside the promotion span ${baseline} → ${CANDIDATE_SHA}:"
printf '%s\n' "$migration_files" | sed 's/^/  /' >&2
msg="N-1 promotion gate: the span since the serving release touches $(printf '%s\n' "$migration_files" | wc -l | tr -d ' ') Migrations/ file(s) — proving release ${baseline} against the candidate schema (ADR-0024)."
log "$msg"
summary "$msg"
emit proof "$baseline"
