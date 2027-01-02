#!/usr/bin/env bash
# Test suite for the Hetzner rollout script (scripts/hetzner/deploy.sh — HETZ-04 / #490).
#
# deploy.sh is the one piece of CD that runs ON a production box, and its real inputs (a live Docker
# daemon, GHCR, Neon) are exactly what a test cannot have. So each case builds a throwaway stack dir
# (.env + a compose file) and puts a STUB `docker` first on PATH which records every invocation in
# order and fakes the outcomes the script branches on.
#
# The property that matters most here — and the one the first cut of this script got WRONG — is the
# ORDER: the migrator must run as its own gate BEFORE `up -d` recreates any app container. Compose's
# `depends_on: service_completed_successfully` gates the START of the apps, not their CREATION, so
# leaving the gate to compose destroys the old containers first and a failed migration takes the site
# DOWN instead of leaving the previous release serving (verified against Docker 29.6.1, #490 review).
# Several cases below assert exactly that ordering and that a failed gate never reaches `up -d`.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
REPO_ROOT="$(cd "$SCRIPTS_DIR/.." && pwd)"
DEPLOY_SH="$SCRIPTS_DIR/hetzner/deploy.sh"
TMP_ROOT="$(mktemp -d)"
# The chmod first: a case stopped while its stack dir is at mode 555 leaves a folder `rm -rf` cannot empty.
trap 'chmod -R u+rwX "$TMP_ROOT" 2>/dev/null || true; rm -rf "$TMP_ROOT"' EXIT

REPO='ghcr.io/koniecdev'
IMAGES='lotrokoniecdev-migrator lotrokoniecdev-auth-api lotrokoniecdev-tms-api lotrokoniecdev-frontend'
GOOD_DIGEST='sha256:1111111111111111111111111111111111111111111111111111111111111111'
OTHER_DIGEST='sha256:2222222222222222222222222222222222222222222222222222222222222222'
STDIN_MARKER='stdin-of-deploy.sh'
export STDIN_MARKER

cases=0
CASE=""
LAST_OUTPUT=""
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    if [ -n "${2:-}" ]; then
        printf '%s\n' "$2" | sed 's/^/    /'
    fi
    printf '  --- docker calls ---\n'
    sed 's/^/    /' "$TMP_ROOT/calls.log" 2>/dev/null || true
    printf '  --- deploy.sh output ---\n%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# A stack dir as scripts/hetzner/bootstrap.sh + the runbook leave one: compose file, Caddyfile,
# `.env` at 0600 already naming the currently-deployed tag.
new_stack() {
    local dir="$TMP_ROOT/stack-$1"
    mkdir -p "$dir/.docker/hetzner"
    # SC2016: ${IMAGE_TAG} is compose's own interpolation syntax — it must land in the file verbatim.
    # shellcheck disable=SC2016
    printf 'services:\n  migrator:\n    image: %s/lotrokoniecdev-migrator:${IMAGE_TAG}\n' "$REPO" \
        > "$dir/compose.hetzner.yaml"
    # SC2016: {$DOMAIN_APP} is Caddy's env placeholder — it must land in the file verbatim.
    # shellcheck disable=SC2016
    printf '{$DOMAIN_APP} {\n\treverse_proxy frontend:8080\n}\n' > "$dir/.docker/hetzner/Caddyfile"
    {
        echo 'COMPOSE_PROJECT_NAME=lotro-prod'
        echo 'IMAGE_TAG=sha-0000000'
        echo 'ConnectionStrings__AuthDatabase=Host=neon;Password=supersecret'
    } > "$dir/.env"
    chmod 600 "$dir/.env"
    printf '%s' "$dir"
}

# The stub `docker`. Behavior is steered by env vars the cases set:
#   STUB_CADDY_INVALID / STUB_PULL_FAIL / STUB_MIGRATE_FAIL — make that step exit 1
#   STUB_UP_FAIL=<code> — `docker compose up` exits with that code
#   STUB_PULL_SECONDS / STUB_UP_SECONDS=<n> — that step takes n seconds
#   STUB_REPORT_FAIL — the `docker compose ps` of the reports and `logs` exit 3, so a case can tell that
#     code from the failed step's
#   STUB_NO_BROKER — no broker container is running; STUB_BROKER_LOOK_FAIL — Docker does not say
#     whether one is (`docker compose ps --status running` exits 1)
#   STUB_DIGEST — the digest `docker image inspect` reports for every image
#   STUB_DIGEST_FILLER — after that digest, `docker image inspect` lists 1 MiB of other lines
#   STUB_BROKER_BOOTING_TRIES=<n> — the first n `rabbitmqctl set_operator_policy` calls fail, as on a
#     broker that is still starting; STUB_BROKER_DOWN — every one of them fails;
#     STUB_BROKER_RESTARTED — the first one returns 137, as a try does when the container restarts
#   STUB_FLAGS_REFUSED_BEFORE_ROLL / STUB_FLAGS_REFUSED_AFTER_ROLL=<n> — the first n
#     `rabbitmqctl enable_feature_flag` calls before (after) `up -d` fail
#   STUB_BROKER_HANGS — the stub `timeout` lets each rabbitmqctl call start, then stops it with 124, as
#     it does on a broker that never answers
# Every call is appended to $STUB_LOG *in order*, so a case can assert what ran, what did NOT, and
# crucially in which sequence. The Docker client config each call sees goes to $STUB_ENV_LOG, one line
# per call, never to $STUB_LOG: some cases count its lines or need two calls next to each other.
install_stub_docker() {
    local bin="$TMP_ROOT/bin"
    mkdir -p "$bin"
    cat > "$bin/docker" <<'STUB'
#!/usr/bin/env bash
printf '%s\n' "$*" >> "$STUB_LOG"
printf 'config=%s auth=%s\n' "${DOCKER_CONFIG-<unset>}" "${DOCKER_AUTH_CONFIG+set}" >> "$STUB_ENV_LOG"

# run_deploy feeds a marker into deploy.sh's stdin. A rabbitmqctl call must never read it (see
# deploy.sh: SIGTTIN under `timeout` in a hand-run deploy).
refuse_script_stdin() {
    if IFS= read -r line && [ "$line" = "$STDIN_MARKER" ]; then
        echo 'read-stdin' >> "$STUB_LOG"
        echo 'stub: a rabbitmqctl call read the stdin of deploy.sh' >&2
        exit 70
    fi
}
# A broken wait bound would retry forever and hang the suite. Let a runaway loop land instead, so the
# case that counts the tries fails fast. $1 is the number of tries so far.
stop_runaway_loop() {
    if [ "$1" -gt 50 ]; then
        echo 'stub: runaway retry loop, letting it land'
        exit 0
    fi
}

if [ "$1" = compose ]; then
    # docker compose [global flags] <verb> … — walk past `compose` and any global flag (`-f <file>`,
    # `--profile <name>`, …) to find the verb. Flag-tolerant on purpose: the Caddyfile gate passes
    # `--profile validate`, and a parser that mistook a flag for the verb would silently stop faking
    # that step's outcome, which would make the failure cases below assert nothing.
    verb=""
    skip_next=0
    for arg in "$@"; do
        if [ "$skip_next" = 1 ]; then skip_next=0; continue; fi
        case "$arg" in
            compose) continue ;;
            -f | --file | -p | --project-name | --profile | --env-file) skip_next=1; continue ;;
            -*) continue ;;
            *) verb="$arg"; break ;;
        esac
    done
    case "$verb" in
        pull)
            sleep "${STUB_PULL_SECONDS:-0}"
            [ -z "${STUB_PULL_FAIL:-}" ] || { echo 'stub: pull failed' >&2; exit 1; }
            ;;
        run)
            # Two distinct `compose run` calls — tell them apart by what they run:
            #   `--profile validate run --rm --no-deps caddy-validate`  → the Caddyfile check
            #   `run --rm --no-deps migrator`                           → the migration gate
            case "$*" in
                *validate*) [ -z "${STUB_CADDY_INVALID:-}" ] || { echo 'stub: Caddyfile invalid' >&2; exit 1; } ;;
                *migrator*) [ -z "${STUB_MIGRATE_FAIL:-}" ] || { echo 'stub: migration failed' >&2; exit 1; } ;;
            esac
            ;;
        up)
            sleep "${STUB_UP_SECONDS:-0}"
            [ -z "${STUB_UP_FAIL:-}" ] || { echo 'stub: up failed' >&2; exit "$STUB_UP_FAIL"; }
            ;;
        ps)
            case "$*" in
                *'ps --status running --quiet rabbitmq')
                    [ -z "${STUB_BROKER_LOOK_FAIL:-}" ] || { echo 'stub: the look for a broker failed' >&2; exit 1; }
                    [ -n "${STUB_NO_BROKER:-}" ] || echo '3f1c5a7e9b2d'
                    ;;
                *) [ -z "${STUB_REPORT_FAIL:-}" ] || { echo 'stub: ps failed' >&2; exit 3; }; echo 'NAME   STATUS' ;;
            esac
            ;;
        logs) [ -z "${STUB_REPORT_FAIL:-}" ] || { echo 'stub: logs failed' >&2; exit 3; }; echo "stub: the log of ${!#}" ;;
        exec)
            case "$*" in
                *set_operator_policy*)
                    refuse_script_stdin
                    # This call is already in the log, so the count includes it.
                    tries="$(grep -c 'set_operator_policy' "$STUB_LOG")"
                    stop_runaway_loop "$tries"
                    if [ -n "${STUB_BROKER_RESTARTED:-}" ] && [ "$tries" -eq 1 ]; then
                        echo 'stub: the exec was killed with the container' >&2
                        exit 137
                    fi
                    if [ -n "${STUB_BROKER_DOWN:-}" ] || [ "$tries" -le "${STUB_BROKER_BOOTING_TRIES:-0}" ]; then
                        echo "stub: unable to perform an operation on node 'rabbit@lotro-rabbitmq'" >&2
                        echo ' * Erlang cookie hash: stub-cookie-hash' >&2
                        echo 'stub: the end of the diagnostics' >&2
                        exit 69
                    fi
                    echo 'stub: policy set'
                    ;;
                *enable_feature_flag*)
                    refuse_script_stdin
                    refused="${STUB_FLAGS_REFUSED_BEFORE_ROLL:-0}"
                    if grep -qF ' up -d ' "$STUB_LOG"; then
                        refused="${STUB_FLAGS_REFUSED_AFTER_ROLL:-0}"
                    fi
                    # The tries on this side of `up -d`, this one included.
                    tries="$(awk '/ up -d /{ n = 0 } /enable_feature_flag/{ n++ } END { print n + 0 }' "$STUB_LOG")"
                    stop_runaway_loop "$tries"
                    if [ "$tries" -le "$refused" ]; then
                        echo "stub: the broker refused to turn on its flags" >&2
                        echo ' * Erlang cookie hash: stub-cookie-hash' >&2
                        exit 64
                    fi
                    echo 'stub: flags on'
                    ;;
            esac
            ;;
    esac
    exit 0
fi

case "$1 $2" in
    'image inspect')
        ref="$3"
        printf '%s@%s\n' "${ref%:*}" "${STUB_DIGEST}"
        if [ -n "${STUB_DIGEST_FILLER:-}" ]; then
            head -c 1048576 /dev/zero | tr '\0' a | fold -w 100
        fi
        ;;
    'image prune') ;;
esac
exit 0
STUB
    chmod +x "$bin/docker"
    # A stub `timeout` too: macOS has none, and the real one would make the hang case wait for real.
    cat > "$bin/timeout" <<'STUB'
#!/usr/bin/env bash
kill_after=''
if [ "$1" = -k ]; then
    kill_after="-k $2 "
    shift 2
fi
printf 'timeout %s%s\n' "$kill_after" "$1" >> "$STUB_LOG"
shift
if [ -n "${STUB_BROKER_HANGS:-}" ]; then
    "$@" > /dev/null 2>&1
    exit 124
fi
exec "$@"
STUB
    chmod +x "$bin/timeout"
    # macOS has no `flock` either. The cases about the lock need the real one and run only on Linux.
    if ! command -v flock > /dev/null; then
        printf '#!/bin/sh\n' > "$bin/flock"
        chmod +x "$bin/flock"
    fi
    PATH="$bin:$PATH"
    export PATH
}

run_deploy() {
    local dir="$1"
    shift
    STUB_LOG="$TMP_ROOT/calls.log"
    : > "$STUB_LOG"
    export STUB_LOG
    STUB_ENV_LOG="$TMP_ROOT/docker-env.log"
    : > "$STUB_ENV_LOG"
    export STUB_ENV_LOG
    LAST_STATUS=0
    # No pause between broker tries, so a broker that never answers costs no wall-clock time here. The
    # marker on stdin stands in for an operator's terminal (see the stub's policy branch).
    LAST_OUTPUT="$(env STACK_DIR="$dir" BROKER_POLICY_RETRY_SECONDS=0 "$@" bash "$DEPLOY_SH" \
        <<< "$STDIN_MARKER" 2>&1)" || LAST_STATUS=$?
}

expected_digests() {
    local digest="$1" out="" image
    for image in $IMAGES; do
        out="${out}${out:+ }${REPO}/${image}@${digest}"
    done
    printf '%s' "$out"
}

env_tag() { sed -n 's/^IMAGE_TAG=//p' "$1/.env" | head -1; }
policy_tries() { grep -c 'set_operator_policy' "$TMP_ROOT/calls.log" || true; }
# How many `enable_feature_flag` calls ran on one side of `up -d`: $1 is `before` or `after`.
flag_tries() {
    awk -v side="$1" '
        BEGIN { now = "before" }
        / up -d / { now = "after" }
        /enable_feature_flag/ && now == side { n++ }
        END { print n + 0 }
    ' "$TMP_ROOT/calls.log"
}
warnings() { grep -c '::warning::' <<< "$LAST_OUTPUT" || true; }
# The docker call right before call number $1.
call_before() { sed -n "$(($1 - 1))p" "$TMP_ROOT/calls.log"; }
called() { grep -qF -- "$1" "$TMP_ROOT/calls.log"; }
# Every call that prints a container log, `docker logs` too.
logs_calls() { grep -E '(^| )logs( |$)' "$TMP_ROOT/calls.log" || true; }
# Line number of the first docker call containing $1 (0 = never called).
call_line() { grep -nF -- "$1" "$TMP_ROOT/calls.log" | head -1 | cut -d: -f1; }

# Service keys that pin a static ipv4_address in the REAL compose.hetzner.yaml (service keys are the
# only two-space-indented bare keys under `services:`).
pinned_ip_services() {
    awk '
        /^services:/ { in_services = 1; next }
        /^[^[:space:]#]/ { in_services = 0 }
        in_services && /^  [A-Za-z0-9_.-]+:[[:space:]]*$/ { svc = $1; sub(/:$/, "", svc); next }
        in_services && /ipv4_address:/ && svc != "" { print svc }
    ' "$REPO_ROOT/compose.hetzner.yaml" | sort -u
}

# Service keys of the REAL compose.hetzner.yaml. With an argument, only the services that hold exactly
# that line. Every line at two spaces is a key, whatever follows its colon (a comment, a value).
compose_services() {
    awk -v line="${1:-}" '
        /^services:/ { in_services = 1; next }
        /^[^[:space:]#]/ { in_services = 0 }
        in_services && /^  [^[:space:]#]/ { svc = $1; sub(/:.*/, "", svc); if (line == "") print svc; next }
        in_services && line != "" && $0 == line && svc != "" { print svc }
    ' "$REPO_ROOT/compose.hetzner.yaml" | sort -u
}

# The service every recorded `compose … run …` call targets (the first non-flag word after `run`).
run_targets() {
    awk '{
        seen = 0
        for (i = 1; i <= NF; i++) {
            if ($i == "run") { seen = 1; continue }
            if (!seen) continue
            if ($i ~ /^-/) continue
            print $i
            break
        }
    }' "$TMP_ROOT/calls.log"
}

install_stub_docker

# --- Input validation: a bad tag must die before it can reach compose or a remote shell -----------

CASE='no IMAGE_TAG'
stack="$(new_stack novar)"
run_deploy "$stack"
[ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 on a missing IMAGE_TAG' "got $LAST_STATUS"
pass 'a missing IMAGE_TAG is a usage error (exit 2)'

CASE='broker wait not a number'
stack="$(new_stack badwait)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 BROKER_POLICY_WAIT_SECONDS=3m
[ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 on a broker wait that is not a whole number' "got $LAST_STATUS"
called 'pull' && fail 'a bad setting still reached docker'
[ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env was rewritten although nothing rolled'
pass 'a broker wait, retry or time limit that is not a whole number is a usage error before anything runs'

CASE='hostile IMAGE_TAG'
stack="$(new_stack hostile)"
run_deploy "$stack" IMAGE_TAG='sha-abc1234; rm -rf /'
[ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 on a tag carrying shell metacharacters' "got $LAST_STATUS"
[ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env was rewritten with a rejected tag'
called 'pull' && fail 'a rejected tag still reached docker'
pass 'a tag with shell characters is rejected and nothing runs'

CASE='a tag that names no fixed release'
# `latest` moves with every green CI run, and CD's next rollback returns to the tag in .env (#1124). No
# image has a version tag (ADR-0070).
stack="$(new_stack nofixed)"
for tag in latest v0.19.0 main abc1234 'x;sha-abc1234' sha-0123456789abcdef0123456789abcdef012345678; do
    run_deploy "$stack" IMAGE_TAG="$tag"
    [ "$LAST_STATUS" -eq 2 ] || fail "expected exit 2 on the tag $tag" "got $LAST_STATUS"
    [ -s "$TMP_ROOT/calls.log" ] && fail "the tag $tag reached docker"
    grep -q 'PREVIOUS_IMAGE_TAG=' <<<"$LAST_OUTPUT" && fail 'CD must get no rollback target when nothing rolled'
    [ "$(env_tag "$stack")" = 'sha-0000000' ] || fail ".env was rewritten with the tag $tag"
done
pass 'latest, a version and a malformed sha are rejected, and nothing runs'

CASE='a sha that is too short or in capitals'
for tag in sha-abc123 sha-ABC1234; do
    run_deploy "$stack" IMAGE_TAG="$tag"
    [ "$LAST_STATUS" -eq 2 ] || fail "expected exit 2 on the tag $tag" "got $LAST_STATUS"
    [ -s "$TMP_ROOT/calls.log" ] && fail "the tag $tag reached docker"
done
pass 'is rejected, and nothing runs'

CASE='the first roll on a new box'
# The template has an IMAGE_TAG line with no value. A second line would hide the pinned tag from the next
# run, and CD would never get a rollback target on that box.
stack="$(new_stack firstroll)"
printf 'IMAGE_TAG=\nOTHER=value\n' > "$stack/.env"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'an empty IMAGE_TAG line should roll' "status $LAST_STATUS"
grep -qx 'PREVIOUS_IMAGE_TAG=' <<<"$LAST_OUTPUT" || fail 'there is no release to roll back to'
[ "$(grep '^IMAGE_TAG=' "$stack/.env")" = 'IMAGE_TAG=sha-abc1234' ] || fail 'the .env must name the new tag, in one line'
pass 'fills the empty IMAGE_TAG line of the template'

CASE='the full sha of a commit'
run_deploy "$stack" IMAGE_TAG=sha-0123456789abcdef0123456789abcdef01234567 STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'a full sha should roll' "status $LAST_STATUS"
pass 'rolls like a short one'

CASE='digits of another script'
# Under a UTF-8 locale bash's [0-9] also matches digits such as ², and no image has such a tag.
utf8_locale="$(locale -a 2> /dev/null | grep -iE '^(en_US|pl_PL)\.utf-?8$' | head -1 || true)"
if [ -n "$utf8_locale" ]; then
    run_deploy "$stack" IMAGE_TAG='sha-abc123²' LC_ALL="$utf8_locale"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 on a digit that is not 0-9' "got $LAST_STATUS"
    pass 'are rejected under a UTF-8 locale'
else
    printf -- '- [%s] not run: no en_US or pl_PL UTF-8 locale on this machine\n' "$CASE"
fi

CASE='no .env'
stack="$(new_stack noenv)"
rm "$stack/.env"
run_deploy "$stack" IMAGE_TAG=sha-abc1234
[ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when the box .env is missing' "got $LAST_STATUS"
pass 'a stack dir without .env is a usage error (exit 2)'

# A root session left .env as root:root 0600 (#806). `chmod 000` gives the same result for this
# user: a file it cannot read. Root reads a file at any mode, and so does a user on a file system that
# ignores the mode bits. There the case would prove nothing, so it skips.
CASE='.env not readable'
stack="$(new_stack unreadable)"
chmod 000 "$stack/.env"
if [ -r "$stack/.env" ]; then
    chmod 600 "$stack/.env"
    if [ "$(id -u)" -eq 0 ]; then
        printf -- '- [%s] SKIPPED: this suite runs as root, and root can read a file at mode 000\n' "$CASE"
    else
        printf -- '- [%s] SKIPPED: a file at mode 000 stays readable here (the file system ignores the mode bits, or this user can read any file)\n' "$CASE"
    fi
else
    # A user with no name: `ls` prints the uid, and deploy.sh falls back to it too.
    reader="$(id -un 2>/dev/null || id -u)"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    chmod 600 "$stack/.env"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when this user cannot read the box .env' "got $LAST_STATUS"
    grep -qF "::error::deploy.sh: $stack/.env exists, but ${reader} cannot read it (owner ${reader}, mode ----------" \
        <<<"$LAST_OUTPUT" || fail 'the message must be an error line that names the reader, the owner and the mode'
    grep -qF "Fix it as root: chown deploy:deploy $stack/.env && chmod 600 $stack/.env" <<<"$LAST_OUTPUT" \
        || fail 'the message must name the fix'
    # The file may already belong to deploy, and then only a run as deploy fixes it.
    if [ "$reader" != deploy ]; then
        grep -qF 'Then run this script as deploy: sudo -u deploy env IMAGE_TAG=sha-abc1234 bash' <<<"$LAST_OUTPUT" \
            || fail 'a user other than deploy must be told to run the script as deploy'
    fi
    grep -qF 'Nothing was pulled' <<<"$LAST_OUTPUT" || fail 'the message must say that nothing was pulled'
    [ -s "$TMP_ROOT/calls.log" ] && fail 'docker ran although .env could not be read (the trap ran, or worse)'
    grep -q 'PREVIOUS_IMAGE_TAG=' <<<"$LAST_OUTPUT" && fail 'CD must get no rollback target when nothing rolled'
    [ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env was rewritten although nothing rolled'
    pass 'a .env this user cannot read is refused with its owner, its mode and the fix, before any docker call'

    CASE='.env readable again'
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    [ "$LAST_STATUS" -eq 0 ] || fail 'the same stack must roll once .env is readable again' "status $LAST_STATUS"
    grep -q 'PREVIOUS_IMAGE_TAG=sha-0000000' <<<"$LAST_OUTPUT" || fail 'the previous tag was not printed for the rollback path'
    [ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in .env' "$(cat "$stack/.env")"
    pass 'the same stack rolls once its .env is readable again'

    CASE='.env is a link'
    # Without `ls -L` the message would show the link's own mode (lrwxr-xr-x), not the file's.
    stack="$(new_stack linked)"
    mv "$stack/.env" "$stack/env.target"
    ln -s env.target "$stack/.env"
    chmod 000 "$stack/env.target"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    chmod 600 "$stack/env.target"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when .env links to a file this user cannot read' "got $LAST_STATUS"
    grep -qF "(owner ${reader}, mode ----------" <<<"$LAST_OUTPUT" \
        || fail 'the message must report the file the link points to, not the link'
    [ -s "$TMP_ROOT/calls.log" ] && fail 'docker ran although .env could not be read'
    pass 'a .env that links to an unreadable file is refused with the mode of that file'

    # In the cases above the owner, the group and the reader are one user, so a message that printed
    # the group or the reader as the owner would pass. A stub `ls` names other ones.
    mkdir -p "$TMP_ROOT/lsbin"
    cat > "$TMP_ROOT/lsbin/ls" <<'STUB'
#!/usr/bin/env bash
printf '%s\n' "$STUB_LS_LINE"
STUB
    chmod +x "$TMP_ROOT/lsbin/ls"

    CASE='.env owned by root'
    stack="$(new_stack rootowned)"
    chmod 000 "$stack/.env"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 PATH="$TMP_ROOT/lsbin:$PATH" \
        STUB_LS_LINE='-rw------- 1 root lotrogroup 120 Oct 19 10:00 .env'
    chmod 600 "$stack/.env"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 on a root-owned .env' "got $LAST_STATUS"
    grep -qF '(owner root, mode -rw-------)' <<<"$LAST_OUTPUT" || fail 'the owner must be the third field of ls, not the group'
    pass 'the message names the owner from ls, not the group or the reader'

    # CD runs as deploy, and no test runner does, so a stub `id` stands in for both readers that a
    # real run of this suite never is: deploy, and a uid with no name.
    mkdir -p "$TMP_ROOT/idbin"
    cat > "$TMP_ROOT/idbin/id" <<'STUB'
#!/usr/bin/env bash
if [ "$1" = -un ]; then
    if [ -n "${STUB_ID_NAME:-}" ]; then
        printf '%s\n' "$STUB_ID_NAME"
        exit 0
    fi
    echo "id: cannot find name for user ID $("$STUB_REAL_ID" -u)" >&2
    exit 1
fi
exec "$STUB_REAL_ID" "$@"
STUB
    chmod +x "$TMP_ROOT/idbin/id"
    real_id="$(command -v id)"

    CASE='deploy cannot read .env'
    stack="$(new_stack asdeploy)"
    chmod 000 "$stack/.env"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 PATH="$TMP_ROOT/idbin:$PATH" STUB_REAL_ID="$real_id" STUB_ID_NAME=deploy
    chmod 600 "$stack/.env"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when deploy cannot read .env' "got $LAST_STATUS"
    grep -qF "$stack/.env exists, but deploy cannot read it" <<<"$LAST_OUTPUT" || fail 'the message must name deploy as the reader'
    grep -qF "Fix it as root: chown deploy:deploy $stack/.env && chmod 600 $stack/.env" <<<"$LAST_OUTPUT" \
        || fail 'the message must name the fix'
    grep -qF 'run this script as deploy' <<<"$LAST_OUTPUT" && fail 'a script that already runs as deploy must not be told to run as deploy'
    pass 'a run as deploy (the CD run) gets the fix, and no line telling it to run as deploy'

    CASE='reader with no name'
    stack="$(new_stack noname)"
    chmod 000 "$stack/.env"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 PATH="$TMP_ROOT/idbin:$PATH" STUB_REAL_ID="$real_id"
    chmod 600 "$stack/.env"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when a uid with no name cannot read .env' "got $LAST_STATUS"
    grep -qF "$stack/.env exists, but $("$real_id" -u) cannot read it" <<<"$LAST_OUTPUT" \
        || fail 'a uid with no name must be shown as the number'
    grep -qF 'cannot find name' <<<"$LAST_OUTPUT" && fail 'the error that id -un prints must not reach the message'
    pass 'a reader with no user name is shown by its uid'

    CASE='compose file not readable'
    stack="$(new_stack composeunreadable)"
    chmod 000 "$stack/compose.hetzner.yaml"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    chmod 644 "$stack/compose.hetzner.yaml"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when this user cannot read the compose file' "got $LAST_STATUS"
    grep -qF "$stack/compose.hetzner.yaml exists, but ${reader} cannot read it (owner ${reader}, mode ----------" \
        <<<"$LAST_OUTPUT" || fail 'the message must name the compose file, its owner and its mode'
    grep -qF "Fix it as root: chown deploy:deploy $stack/compose.hetzner.yaml && chmod 644 $stack/compose.hetzner.yaml" \
        <<<"$LAST_OUTPUT" || fail 'the message must name the fix, with the mode a compose file has'
    [ -s "$TMP_ROOT/calls.log" ] && fail 'docker ran although the compose file could not be read'
    pass 'a compose file this user cannot read is refused the same way, before any docker call'

    CASE='stack dir not writable'
    # Without this check the roll would fail on the last step, after `up -d` replaced the containers.
    stack="$(new_stack readonlydir)"
    chmod 555 "$stack"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    chmod 755 "$stack"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when this user cannot write to the stack dir' "got $LAST_STATUS"
    grep -qF "${reader} cannot write to $stack, and the last step writes .env there (owner ${reader}, mode dr-xr-xr-x" \
        <<<"$LAST_OUTPUT" || fail 'the message must name the stack dir, its owner and its mode'
    grep -qF "Fix it as root: chown deploy:deploy $stack && chmod 755 $stack" <<<"$LAST_OUTPUT" \
        || fail 'the message must name the fix, with the mode bootstrap.sh gives the stack dir'
    [ -s "$TMP_ROOT/calls.log" ] && fail 'docker ran although the last step could never write .env'
    [ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env changed although nothing rolled'
    pass 'a stack dir this user cannot write to is refused before any docker call, not after up -d'

    # A user who may read .env and write to the stack dir, but does not own .env (#1206): its group can
    # read it, and the dir is group-writable. The last step would give .env to that user at mode 0600.
    # The stub `ls` names another owner, by number as `ls -n` prints it.
    CASE='.env owned by another user'
    stack="$(new_stack otherowner)"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" PATH="$TMP_ROOT/lsbin:$PATH" \
        STUB_LS_LINE='-rw-r----- 1 4242 4343 120 Oct 19 10:00 .env'
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 when this user does not own .env' "got $LAST_STATUS"
    grep -qF "::error::deploy.sh: ${reader} does not own $stack/.env, and the last step would give it to ${reader} (owner 4242, mode -rw-r-----)" \
        <<<"$LAST_OUTPUT" || fail 'the message must name the reader, the owner and the mode'
    grep -qF "Fix it as root: chown deploy:deploy $stack/.env && chmod 600 $stack/.env" <<<"$LAST_OUTPUT" \
        || fail 'the message must name the fix'
    if [ "$reader" != deploy ]; then
        grep -qF 'Then run this script as deploy: sudo -u deploy env IMAGE_TAG=sha-abc1234 bash' <<<"$LAST_OUTPUT" \
            || fail 'a user other than deploy must be told to run the script as deploy'
    fi
    [ -s "$TMP_ROOT/calls.log" ] && fail 'docker ran although the last step would give .env to another user'
    [ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env changed although nothing rolled'
    pass 'a user who does not own .env is refused before any docker call, so the last step cannot take .env from its owner'

    CASE='deploy takes over .env'
    # deploy is the owner CD needs, so it may take over an .env it can read but does not own.
    stack="$(new_stack deploytakesover)"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" \
        PATH="$TMP_ROOT/lsbin:$TMP_ROOT/idbin:$PATH" STUB_REAL_ID="$real_id" STUB_ID_NAME=deploy \
        STUB_LS_LINE='-rw-r--r-- 1 0 0 120 Oct 19 10:00 .env'
    [ "$LAST_STATUS" -eq 0 ] || fail 'deploy must roll on an .env it can read but does not own' "status $LAST_STATUS"
    [ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in .env' "$(cat "$stack/.env")"
    pass 'deploy may roll on an .env it can read but does not own'
fi

# --- Happy path + THE ordering property -----------------------------------------------------------

CASE='happy path'
stack="$(new_stack happy)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 EXPECTED_DIGESTS="$(expected_digests "$GOOD_DIGEST")" \
    STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'a clean roll should exit 0' "status $LAST_STATUS"
grep -q 'PREVIOUS_IMAGE_TAG=sha-0000000' <<<"$LAST_OUTPUT" || fail 'the previous tag was not printed for the rollback path'
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in .env' "$(cat "$stack/.env")"
grep -q 'supersecret' "$stack/.env" || fail 'rewriting .env dropped the other variables'
called 'run --rm --no-deps caddy-validate' || fail 'the Caddyfile was never validated'
called 'pull' || fail 'images were never pulled'
called 'run --rm --no-deps migrator' || fail 'the migration gate never ran'
called 'up -d --remove-orphans' || fail 'containers were never rolled'
called 'caddy reload' || fail 'Caddy was never reloaded — a changed Caddyfile would sit unapplied'
called 'image prune --all --force --filter until=' || fail 'the age-based image prune never ran'
grep -qF 'The container logs are' <<<"$LAST_OUTPUT" && fail 'a clean roll must not say where the container logs are'
[ -z "$(logs_calls)" ] || fail 'a clean roll must not print a container log' "$(logs_calls)"
pass 'validates, pulls, migrates, rolls, reloads Caddy, prunes, and pins the tag'

CASE='migration gate ordering'
# THE regression test for the #490 review finding: compose recreates app containers BEFORE it honours
# `depends_on: service_completed_successfully`, so the migrator MUST run as its own gate first.
gate_at="$(call_line 'run --rm --no-deps migrator')"
up_at="$(call_line 'up -d --remove-orphans')"
[ -n "$gate_at" ] && [ -n "$up_at" ] || fail 'expected both the migration gate and up -d to run'
[ "$gate_at" -lt "$up_at" ] \
    || fail 'the migrator must run BEFORE up -d recreates the apps' "gate at call #$gate_at, up -d at call #$up_at"
pass 'the migrator gate runs strictly BEFORE up -d recreates any app container'

CASE='one-off gates vs static IPs'
# THE regression test for the #506 review finding. `compose run <svc>` builds the one-off container
# from the FULL service definition — static `ipv4_address` included — so targeting a service whose IP
# the LIVE container already holds dies with "failed to set up container networking: Address already
# in use" (reproduced on Docker 29.6.1, the engine the boxes run). It bites on the SECOND deploy, not
# the first, which is precisely the failure a green first roll cannot reveal. Invariant: no service
# that pins an IP in the real compose.hetzner.yaml may ever be a `compose run` target.
pinned="$(pinned_ip_services)"
[ -n "$pinned" ] || fail 'expected compose.hetzner.yaml to pin at least one static ipv4_address (Caddy)'
for svc in $pinned; do
    grep -qxF -- "$svc" <<< "$(run_targets)" && fail \
        "deploy.sh builds a one-off container from '$svc', which pins a static ipv4_address" \
        "the running container already holds that address — every deploy after the first would die with 'Address already in use'"
done
pass "no one-off container is built from a static-IP service ($(echo "$pinned" | tr '\n' ' '))"

CASE='every service logs to the journal'
# Docker's default log driver has no age limit, and these logs hold visitors' addresses (#1072,
# ADR-0084). A new service without the line would break the privacy policy's 30 days without a sign.
services="$(compose_services)"
grep -qx 'caddy' <<< "$services" || fail 'found no caddy service, so this case reads the file wrong' "$services"
missing="$(comm -23 <(printf '%s\n' "$services") <(compose_services '    logging: *journald-logging'))"
[ -z "$missing" ] || fail "no 'logging: *journald-logging' line in these services of compose.hetzner.yaml" "$missing"
block="$(grep -A1 -x 'x-journald-logging: &journald-logging' "$REPO_ROOT/compose.hetzner.yaml" || true)"
[ "$block" = "$(printf 'x-journald-logging: &journald-logging\n  driver: journald')" ] \
    || fail 'the shared logging block does not use the journald driver' "$block"
pass "all of them do ($(tr '\n' ' ' <<< "$services"))"

CASE='.env mode'
# SC2012: the path is ours and has no exotic characters; `ls -l` is the one mode probe whose output
# is identical on the GNU (CI) and BSD (macOS dev) coreutils — `stat` needs a different flag on each.
# shellcheck disable=SC2012
[ "$(ls -l "$stack/.env" | cut -c1-10)" = '-rw-------' ] \
    || fail '.env must stay 0600 after the rewrite' "$(ls -l "$stack/.env")"
pass 'the rewritten .env is still 0600 (it holds every secret on the box)'

# --- A run as root must not leave .env owned by root (#1206) ---------------------------------------
# The rewrite renames a temp file over .env, and the temp belongs to whoever runs the script. A root
# run used to leave .env as root:root 0600, and every later CD run as deploy stopped on it.

CASE='root run, stubbed'
# CI never runs as root, so a stub `id` takes the root branch here. The stub `chown` logs its call and
# then runs the real one, which fails if the temp is already gone or this user may not give that owner.
mkdir -p "$TMP_ROOT/rootbin"
cat > "$TMP_ROOT/rootbin/id" <<'STUB'
#!/usr/bin/env bash
if [ "$1" = -u ]; then
    echo 0
    exit 0
fi
exec "$STUB_REAL_ID" "$@"
STUB
cat > "$TMP_ROOT/rootbin/chown" <<'STUB'
#!/usr/bin/env bash
printf 'chown %s\n' "$*" >> "$STUB_LOG"
if [ -n "${STUB_CHOWN_FAIL:-}" ]; then
    echo 'stub: chown failed' >&2
    exit 1
fi
exec "$STUB_REAL_CHOWN" "$@"
STUB
chmod +x "$TMP_ROOT/rootbin/id" "$TMP_ROOT/rootbin/chown"
as_root=(PATH="$TMP_ROOT/rootbin:$PATH" STUB_REAL_ID="$(command -v id)" STUB_REAL_CHOWN="$(command -v chown)")
# .env links to a file in a second group of this user. Then the group tells the owner of that file
# apart from the owner of the link and of the stack dir. A user with only one group cannot tell them
# apart, but the case still proves that the root branch runs and that its chown works. A user namespace
# lists groups it does not map, and chgrp refuses those, so the first group that chgrp takes is used.
stack="$(new_stack rootstub)"
mv "$stack/.env" "$stack/env.target"
ln -s env.target "$stack/.env"
for gid in $(id -G); do
    [ "$gid" != "$(id -g)" ] || continue
    if chgrp "$gid" "$stack/env.target" 2>/dev/null; then
        break
    fi
done
# shellcheck disable=SC2012
read -r _ _ env_uid env_gid _ < <(ls -lnd -- "$stack/env.target")
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" "${as_root[@]}"
[ "$LAST_STATUS" -eq 0 ] || fail 'a run as root should roll' "status $LAST_STATUS"
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in .env' "$(cat "$stack/.env")"
called "chown ${env_uid}:${env_gid} $stack/.env." \
    || fail 'a run as root must give the temp the owner and the group of the file .env points to, before the rename'
pass 'a run as root gives the new .env the owner and the group of the old one'

CASE='last step fails'
# The temp copy of .env holds every secret, and in a root run it may still belong to root.
stack="$(new_stack lastfail)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" "${as_root[@]}" STUB_CHOWN_FAIL=1
[ "$LAST_STATUS" -ne 0 ] || fail 'a failed last step must fail the deploy'
[ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env changed although the last step failed' "$(env_tag "$stack")"
leftover="$(find "$stack" -name '.env.*')"
[ -z "$leftover" ] || fail 'the temp copy of .env was left in the stack dir' "$leftover"
[ -z "$(logs_calls)" ] || fail 'a run that stops after the roll printed a container log' "$(logs_calls)"
pass 'a run that stops in the last step leaves no temp copy of .env behind'

CASE='env_tmp from the caller'
# The trap removes the temp copy, so it must never trust a value the caller's environment gave the name.
stack="$(new_stack inheritedtmp)"
victim="$TMP_ROOT/victim"
: > "$victim"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_MIGRATE_FAIL=1 env_tmp="$victim"
[ "$LAST_STATUS" -ne 0 ] || fail 'a failed migration must fail the deploy'
[ -e "$victim" ] || fail 'a failed run deleted the file the caller named in env_tmp'
pass 'a failed run never deletes a file the caller named in env_tmp'

# The real thing: only root can hand a file to another user, so only a root run can set these up. The
# numbers have no user behind them, so no account on the machine can be taken for the owner. .env gets
# an owner of its own, so a version that took the stack dir's owner would fail.
owner_probe="$TMP_ROOT/owner-probe"
: > "$owner_probe"
root_skip=''
if [ "$(id -u)" -ne 0 ]; then
    root_skip='only root can give a file to another user, so this case needs a root run of this suite'
elif ! { chown 4242:4343 "$owner_probe" && chown 4444:4545 "$owner_probe"; } 2>/dev/null; then
    root_skip='this root cannot give a file to uid 4242 or 4444 (a user namespace that maps only uid 0?)'
fi
if [ -n "$root_skip" ]; then
    for root_case in 'root run' 'root run, .env is a link'; do
        printf -- '- [%s] SKIPPED: %s\n' "$root_case" "$root_skip"
    done
else
    CASE='root run'
    stack="$(new_stack asroot)"
    chown -R 4242:4343 "$stack"
    chown 4444:4545 "$stack/.env"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    [ "$LAST_STATUS" -eq 0 ] || fail 'a run as root should roll' "status $LAST_STATUS"
    [ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in .env' "$(cat "$stack/.env")"
    # shellcheck disable=SC2012
    read -r env_mode _ env_uid env_gid _ < <(ls -lnd -- "$stack/.env")
    [ "${env_mode:0:10} ${env_uid}:${env_gid}" = '-rw------- 4444:4545' ] \
        || fail 'a run as root must keep the owner, the group and the mode of .env' "$(ls -lnd -- "$stack/.env")"
    root_owned="$(find "$stack" -user 0)"
    [ -z "$root_owned" ] || fail 'a run as root left a file owned by root in the stack dir' "$root_owned"
    pass 'a run as root keeps the owner, the group and the mode of .env, and leaves no file owned by root'

    CASE='root run, .env is a link'
    # The new .env carries the content of the file the link points to, so it takes that file's owner,
    # not the owner of the link.
    stack="$(new_stack asrootlinked)"
    mv "$stack/.env" "$stack/env.target"
    ln -s env.target "$stack/.env"
    chown -R 4242:4343 "$stack"
    chown 4444:4545 "$stack/env.target"
    chown -h 0:0 "$stack/.env"
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    [ "$LAST_STATUS" -eq 0 ] || fail 'a run as root should roll' "status $LAST_STATUS"
    [ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in .env' "$(cat "$stack/.env")"
    # shellcheck disable=SC2012
    read -r env_mode _ env_uid env_gid _ < <(ls -lnd -- "$stack/.env")
    [ "${env_mode:0:10} ${env_uid}:${env_gid}" = '-rw------- 4444:4545' ] \
        || fail 'a run as root must give .env the owner of the file the link pointed to' "$(ls -lnd -- "$stack/.env")"
    root_owned="$(find "$stack" -user 0)"
    [ -z "$root_owned" ] || fail 'a run as root left a file owned by root in the stack dir' "$root_owned"
    pass 'a run as root gives a linked .env the owner of the file the link pointed to, not the owner of the link'
fi

CASE='IMAGE_TAG absent from .env'
stack="$(new_stack notag)"
grep -v '^IMAGE_TAG=' "$stack/.env" > "$stack/.env.new" && mv "$stack/.env.new" "$stack/.env"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'expected a clean roll' "status $LAST_STATUS"
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not appended to a .env that lacked it'
pass 'a .env without IMAGE_TAG gets the line appended, not lost'

CASE='relative STACK_DIR'
# A relative STACK_DIR means a folder seen from where the caller started (#1080). The script reads it
# again after its cd, when it writes the new .env, so a roll that read it from the stack dir died
# after `up -d`, with the old tag still pinned.
stack="$(new_stack relative)"
here="$PWD"
cd "$(dirname "$stack")"
run_deploy "$(basename "$stack")" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
cd "$here"
[ "$LAST_STATUS" -eq 0 ] || fail 'a relative STACK_DIR should roll like a full one' "status $LAST_STATUS"
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'IMAGE_TAG was not pinned in the .env of the stack dir'
pass 'a relative STACK_DIR means the stack dir seen from where the caller started'

# --- One deploy at a time (#1205) ------------------------------------------------------------------

if [ "$(uname -s)" != Linux ]; then
    printf -- '- [the lock] not run: it needs Linux (flock)\n'
else
    CASE='another deploy still runs'
    stack="$(new_stack locked)"
    exec 8< "$stack"
    flock -n 8 || fail 'the test could not take the lock'
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
    [ "$LAST_STATUS" -eq 2 ] || fail 'expected exit 2 while another deploy holds the lock' "got $LAST_STATUS"
    grep -qF "another deploy still runs in $stack" <<<"$LAST_OUTPUT" || fail 'the message must say why'
    [ -s "$TMP_ROOT/calls.log" ] && fail 'docker ran beside the other deploy'
    pass 'a hand run is refused before any docker call'

    CASE='the caller holds the lock'
    run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STACK_LOCKED=1
    exec 8<&-
    [ "$LAST_STATUS" -eq 0 ] || fail 'a run of CD must not wait for its own lock' "status $LAST_STATUS"
    pass 'CD and its rollback run the script under their own lock'

    CASE='the lock of a hand run'
    stack="$(new_stack holdslock)"
    : > "$TMP_ROOT/calls.log"
    (run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_PULL_SECONDS=2; exit "$LAST_STATUS") &
    rolling=$!
    for _ in {1..300}; do
        ! called ' pull' || break
        sleep 0.1
    done
    lock=free
    flock -n "$stack" true || lock=held
    LAST_STATUS=0
    wait "$rolling" || LAST_STATUS=$?
    [ "$LAST_STATUS" -eq 0 ] || fail 'a clean roll should exit 0' "status $LAST_STATUS"
    [ "$lock" = held ] || fail 'a CD deploy could start beside this hand run'
    pass 'is held while the script runs'
fi

# --- A failed migration must be a NO-OP for the running site --------------------------------------

CASE='migration fails'
stack="$(new_stack migfail)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_MIGRATE_FAIL=1
[ "$LAST_STATUS" -ne 0 ] || fail 'a failed migration must fail the roll'
called 'up -d --remove-orphans' \
    && fail 'up -d ran after a FAILED migration — the old app containers would have been destroyed'
called 'enable_feature_flag' && fail 'the broker was changed although the migration failed'
[ "$(env_tag "$stack")" = 'sha-0000000' ] \
    || fail '.env was moved to the new tag although the roll failed' "$(env_tag "$stack")"
grep -q 'PREVIOUS_IMAGE_TAG=sha-0000000' <<<"$LAST_OUTPUT" || fail 'CD was not told what to roll back to'
# The failure report does not repeat the migrator's log, so its own output must reach the operator.
grep -qF 'stub: migration failed' <<<"$LAST_OUTPUT" || fail "the migrator's own output was not printed"
[ -z "$(logs_calls)" ] || fail 'a failed migration printed a container log' "$(logs_calls)"
pass 'a failed migration never reaches up -d: the previous release keeps serving and .env still names it'

# --- The supply-chain assertion: attested digests are the ones that actually run -------------------

CASE='digest mismatch'
stack="$(new_stack mismatch)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 EXPECTED_DIGESTS="$(expected_digests "$GOOD_DIGEST")" \
    STUB_DIGEST="$OTHER_DIGEST"
[ "$LAST_STATUS" -ne 0 ] || fail 'a pulled image that is NOT the attested digest must fail the roll'
called 'run --rm --no-deps migrator' && fail 'the migration ran on an unattested image'
called 'up -d --remove-orphans' && fail 'the roll continued after a digest mismatch'
grep -q 'Digest mismatch' <<<"$LAST_OUTPUT" || fail 'the mismatch was not reported'
pass 'a tag re-pointed after CD attested it aborts the roll before migrating or starting anything'

# The attested digest comes first, and more lines follow it. A pipe into `grep -q` would stop at the
# match, kill the writer with SIGPIPE and report a false mismatch (#1365).
CASE='attested digest first in a long digest list'
stack="$(new_stack longdigests)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 EXPECTED_DIGESTS="$(expected_digests "$GOOD_DIGEST")" \
    STUB_DIGEST="$GOOD_DIGEST" STUB_DIGEST_FILLER=1
# A failure prints the output, and a mismatch report lists every pulled digest: keep the filler short.
LAST_OUTPUT="$(cut -c 1-200 <<< "$LAST_OUTPUT")"
[ "$LAST_STATUS" -eq 0 ] || fail 'an attested digest followed by other lines must still roll' "status $LAST_STATUS"
grep -q 'Digest mismatch' <<<"$LAST_OUTPUT" && fail 'a matching digest was reported as a mismatch'
called 'up -d --remove-orphans' || fail 'containers were never rolled'
pass 'finds the attested digest in a long digest list and rolls'

CASE='no digests supplied'
stack="$(new_stack nodigest)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$OTHER_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'a hand-run deploy (no EXPECTED_DIGESTS) should skip the assertion' "status $LAST_STATUS"
called 'up -d --remove-orphans' || fail 'a hand-run deploy should still roll'
pass 'a hand-run deploy without EXPECTED_DIGESTS skips the assertion and still rolls'

# --- Every other abort must also leave the running site alone --------------------------------------

CASE='broken Caddyfile'
stack="$(new_stack caddybad)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_CADDY_INVALID=1
[ "$LAST_STATUS" -ne 0 ] || fail 'an invalid Caddyfile must fail the roll'
called 'pull' && fail 'a broken Caddyfile should abort before anything is pulled'
called 'up -d --remove-orphans' && fail 'containers were rolled with a broken Caddyfile'
[ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env moved although the roll failed'
pass 'an invalid Caddyfile aborts up front — the running Caddy keeps serving its current config'

CASE='pull fails'
stack="$(new_stack pullfail)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_PULL_FAIL=1
[ "$LAST_STATUS" -ne 0 ] || fail 'a failed pull must fail the script'
called 'run --rm --no-deps migrator' && fail 'the migration ran although the pull failed'
called 'up -d --remove-orphans' && fail 'containers were rolled although the pull failed'
[ "$(env_tag "$stack")" = 'sha-0000000' ] || fail '.env moved although the roll failed'
pass 'a failed pull aborts before any container is touched and .env still names the live tag'

CASE='up fails'
stack="$(new_stack upfail)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_UP_FAIL=1
[ "$LAST_STATUS" -ne 0 ] || fail 'a failed up -d must fail the script'
[ "$(env_tag "$stack")" = 'sha-0000000' ] \
    || fail '.env must still name the previous tag when the roll failed' "$(env_tag "$stack")"
grep -q 'PREVIOUS_IMAGE_TAG=sha-0000000' <<<"$LAST_OUTPUT" || fail 'CD was not told what to roll back to'
grep -q 'Deploy FAILED' <<<"$LAST_OUTPUT" || fail 'the failure banner was not printed'
called 'compose.hetzner.yaml ps --all' || fail 'the state of the containers was not printed, or without the stopped ones'
# `up -d` runs the migrator without its output. No other container log belongs in the deploy output.
grep -qF 'stub: the log of migrator' <<<"$LAST_OUTPUT" || fail 'the log of the migrator that up -d ran was not printed'
[ "$(logs_calls)" = 'compose -f compose.hetzner.yaml logs --tail=80 --no-color migrator' ] \
    || fail 'deploy.sh may print the log of the migrator and of no other container' "$(logs_calls)"
grep -qF 'On this box they last only until the containers are replaced' <<<"$LAST_OUTPUT" \
    || fail 'the operator was not told that a rollback takes the logs on the box away'
grep -qF "cd $stack && docker compose -f compose.hetzner.yaml logs --tail=80 auth-api tms-api frontend caddy" <<<"$LAST_OUTPUT" \
    || fail 'the operator was not told how to read the container logs'
pass 'a failed up -d exits non-zero, says where the logs are, leaves .env on the live tag, and names the rollback target'

CASE='up fails, and so does the report'
# When Docker itself does not answer, `ps` and `logs` fail like the step before them. The report must
# still say where the logs are, and the exit code stays the one of the failed step. `up` exits 18 here,
# because a script that always exits 1 would pass with a 1.
stack="$(new_stack reportfail)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_UP_FAIL=18 STUB_REPORT_FAIL=1
grep -qF 'stub: ps failed' <<<"$LAST_OUTPUT" || fail 'ps did not fail, so this case proves nothing'
grep -qF 'stub: logs failed' <<<"$LAST_OUTPUT" || fail 'logs did not fail, so this case proves nothing'
[ "$LAST_STATUS" -eq 18 ] || fail 'expected the exit code of the failed up -d (18), not of the report (3)' "got $LAST_STATUS"
grep -qF "cd $stack && docker compose -f compose.hetzner.yaml logs --tail=80 auth-api tms-api frontend caddy" <<<"$LAST_OUTPUT" \
    || fail 'the operator was not told how to read the container logs'
pass 'a report that fails too does not hide where the logs are or change the exit code'

CASE='up fails, another compose file name'
stack="$(new_stack otherfile)"
mv "$stack/compose.hetzner.yaml" "$stack/compose.other.yaml"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_UP_FAIL=1 COMPOSE_FILE=compose.other.yaml
[ "$LAST_STATUS" -eq 1 ] || fail 'a failed up -d must fail the script with its exit code' "got $LAST_STATUS"
grep -qF "cd $stack && docker compose -f compose.other.yaml logs --tail=80 auth-api tms-api frontend caddy" <<<"$LAST_OUTPUT" \
    || fail 'the printed command does not name the compose file of this run'
pass 'the printed command names the compose file of this run'

# --- The parked e-mail expiry policy (ADR-0036 §6, #1085) ------------------------------------------

AUTH_TOPOLOGY="$REPO_ROOT/src/AuthSystem/LotroKoniecDev.AuthSystem.Infrastructure/Messaging/RabbitMqTopology.cs"
TMS_TOPOLOGY="$REPO_ROOT/src/TranslationSystem/LotroKoniecDev.TranslationSystem.API/Messaging/AccountEventsTopology.cs"
# The owner's decision on #1085, word for word: only emails.send.dlq, 604800000 ms, as a policy. The CLI
# runs as the `rabbitmq` user (see deploy.sh for the Erlang cookie trap a root CLI sets off).
POLICY_CALL='exec -T --user rabbitmq rabbitmq rabbitmqctl set_operator_policy --apply-to queues emails-send-dlq-ttl ^emails\.send\.dlq$ {"message-ttl":604800000}'

# Every queue name the apps declare: the `const string …Queue = "…"` lines of both topology files.
declared_queues() {
    sed -n 's/.*const string [A-Za-z]*Queue = "\([^"]*\)";.*/\1/p' "$AUTH_TOPOLOGY" "$TMS_TOPOLOGY"
}
queue_constant() {
    sed -n "s/.*const string $1 = \"\([^\"]*\)\";.*/\1/p" "$AUTH_TOPOLOGY" "$TMS_TOPOLOGY"
}

CASE='parked e-mail expiry'
stack="$(new_stack policy)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'a clean roll should exit 0' "status $LAST_STATUS"
called "$POLICY_CALL" || fail 'the 7-day expiry policy was not applied to emails.send.dlq as the owner decided'
[ "$(policy_tries)" -eq 1 ] || fail 'a broker that answers needs exactly one try' "tries: $(policy_tries)"
[ "$(call_before "$(call_line 'set_operator_policy')")" = 'timeout -k 5 20' ] \
    || fail 'the policy try must run under a 20 s time limit with a KILL 5 s later'
called 'read-stdin' && fail 'the policy call read the stdin of deploy.sh (SIGTTIN in a hand-run deploy)'
grep -q '::warning::' <<<"$LAST_OUTPUT" && fail 'a policy that landed must not print a warning'
pass 'every deploy sets the 7-day expiry policy on emails.send.dlq, as the rabbitmq user'

CASE='policy after up -d'
# `up -d` is what creates a new broker, so a policy set before it would miss a fresh volume.
policy_at="$(call_line 'set_operator_policy')"
up_at="$(call_line 'up -d --remove-orphans')"
[ -n "$policy_at" ] && [ -n "$up_at" ] || fail 'expected both up -d and the policy step to run'
[ "$policy_at" -gt "$up_at" ] \
    || fail 'the policy must be set AFTER up -d, which creates a new broker' "policy at call #$policy_at, up -d at call #$up_at"
pass 'the policy is set after up -d, so a broker that up -d just created gets it too'

CASE='policy reach'
# The policy must reach the e-mail parking lot and nothing else the apps declare: never the work queue
# emails.send (a waiting e-mail would be dropped), and never tms.account-erased.dlq (erasure work waits
# for a person, #1085). The names come from the C# constants, so a renamed queue fails here instead of
# leaving the policy on nothing. RabbitMQ reads the pattern as a regular expression; this one uses only
# syntax that grep -E reads the same way.
pattern="$(sed -n "s/^EMAIL_DLQ_EXPIRY_PATTERN='\(.*\)'$/\1/p" "$DEPLOY_SH")"
[ -n "$pattern" ] || fail 'could not read EMAIL_DLQ_EXPIRY_PATTERN from deploy.sh'
queues="$(declared_queues)"
email_dlq="$(queue_constant EmailDeadLetterQueue)"
erased_dlq="$(queue_constant ErasedDeadLetterQueue)"
[ -n "$email_dlq" ] && [ -n "$erased_dlq" ] \
    || fail 'could not read EmailDeadLetterQueue and ErasedDeadLetterQueue from the topology files' "$queues"
[ "$(printf '%s\n' "$queues" | grep -c .)" -ge 4 ] \
    || fail 'expected at least the four queues of both topology files' "$queues"
matched="$(printf '%s\n' "$queues" | grep -E -- "$pattern" || true)"
[ "$matched" = "$email_dlq" ] \
    || fail "the policy must match ${email_dlq} and nothing else" "matched: ${matched:-<nothing>}; declared: $(printf '%s\n' "$queues" | tr '\n' ' ')"
pass "the policy matches ${email_dlq} only, not ${erased_dlq} or any other declared queue"

CASE='broker still starting'
stack="$(new_stack booting)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_BROKER_BOOTING_TRIES=2
[ "$LAST_STATUS" -eq 0 ] || fail 'a broker that answers on a later try is a clean roll' "status $LAST_STATUS"
[ "$(policy_tries)" -eq 3 ] || fail 'expected two failed tries and a third that lands' "tries: $(policy_tries)"
grep -q '::warning::' <<<"$LAST_OUTPUT" && fail 'a policy that landed on a later try must not print a warning'
pass 'a broker that is still starting is tried again until it answers'

CASE='broker restarted'
# 137 is also what a try returns when the broker container restarts under it. That is not a stuck
# broker, so the step must try again rather than give up.
stack="$(new_stack restarted)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_BROKER_RESTARTED=1
[ "$LAST_STATUS" -eq 0 ] || fail 'a broker that restarted once is a clean roll' "status $LAST_STATUS"
[ "$(policy_tries)" -eq 2 ] || fail 'expected the killed try and one more that lands' "tries: $(policy_tries)"
grep -q '::warning::' <<<"$LAST_OUTPUT" && fail 'a policy that landed on the next try must not print a warning'
pass 'a try killed with a restarting broker (137) is tried again, not taken for a time-out'

CASE='broker never answers'
stack="$(new_stack brokerdown)"
# A wait of 0 s ends the step after the first refused try. A real wait would make this case slow.
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_BROKER_DOWN=1 BROKER_POLICY_WAIT_SECONDS=0
[ "$LAST_STATUS" -eq 0 ] || fail 'a broker outage must never block an app deploy' "status $LAST_STATUS"
[ "$(policy_tries)" -eq 1 ] || fail 'a wait that has run out must end the tries' "tries: $(policy_tries)"
grep -q '::warning::.*emails-send-dlq-ttl' <<<"$LAST_OUTPUT" || fail 'the missing policy was not reported as a warning'
grep -q 'unable to perform an operation' <<<"$LAST_OUTPUT" || fail "the broker's own error was not shown"
grep -q 'stub: the end of the diagnostics' <<<"$LAST_OUTPUT" || fail 'only the line with the cookie hash may be left out'
grep -q 'stub-cookie-hash' <<<"$LAST_OUTPUT" && fail "the public deploy log shows a hash of the broker's Erlang cookie"
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'the apps rolled, so the new tag must still be pinned' "$(env_tag "$stack")"
grep -q 'Deploy FAILED' <<<"$LAST_OUTPUT" && fail 'the deploy did not fail, so no failure banner'
pass 'a broker that never answers prints a warning, and the deploy still pins the new tag and exits 0'

CASE='broker stuck'
# A try that runs out of time ends the step at once: 36 stuck tries would hold the deploy for minutes,
# and a CD job that hits its own time limit is cancelled with no rollback.
stack="$(new_stack brokerstuck)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_BROKER_HANGS=1
[ "$LAST_STATUS" -eq 0 ] || fail 'a stuck broker must never block an app deploy' "status $LAST_STATUS"
[ "$(policy_tries)" -eq 1 ] || fail 'a try that ran out of time must be the last one' "tries: $(policy_tries)"
grep -q 'did not answer within 20 s' <<<"$LAST_OUTPUT" || fail 'the time-out was not named'
grep -q '::warning::.*emails-send-dlq-ttl' <<<"$LAST_OUTPUT" || fail 'the missing policy was not reported as a warning'
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'the apps rolled, so the new tag must still be pinned' "$(env_tag "$stack")"
pass 'a broker that holds the call past the time limit stops the step after one try, with a warning'

# --- The broker's stable feature flags (#1742) -----------------------------------------------------
# RabbitMQ asks for every stable flag of the running version to be on before the next minor or major
# version, and an update leaves the new version's flags off. `all` never touches an experimental flag.

FLAG_CALL='exec -T --user rabbitmq rabbitmq rabbitmqctl enable_feature_flag all'
FLAGS_ON="The broker's stable feature flags are on."
FLAGS_WARNING="::warning::The broker did not confirm that its stable feature flags are on. The deploy goes on, and the next deploy tries again. A newer RabbitMQ minor or major may refuse to start until they are on (runbook -> 'New broker versions and their feature flags')."

CASE='feature flags'
stack="$(new_stack flags)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'a clean roll should exit 0' "status $LAST_STATUS"
[ "$(flag_tries before)" -eq 1 ] || fail 'expected one call before up -d, which may start a new broker version' "tries: $(flag_tries before)"
[ "$(flag_tries after)" -eq 1 ] || fail 'expected one call after up -d, for the flags of the version it started' "tries: $(flag_tries after)"
[ "$(grep -cF -- "$FLAG_CALL" "$TMP_ROOT/calls.log")" -eq 2 ] \
    || fail 'both calls must turn on all stable flags as the rabbitmq user'
while IFS=: read -r at _; do
    [ "$(call_before "$at")" = 'timeout -k 5 20' ] \
        || fail 'each try must run under a 20 s time limit with a KILL 5 s later' "call #$at"
done < <(grep -nF -- "$FLAG_CALL" "$TMP_ROOT/calls.log")
called 'read-stdin' && fail 'a flag call read the stdin of deploy.sh (SIGTTIN in a hand-run deploy)'
[ "$(grep -cxF -- "$FLAGS_ON" <<<"$LAST_OUTPUT")" -eq 2 ] || fail 'the deploy log must say both times that the flags are on'
[ "$(warnings)" -eq 0 ] || fail 'flags that are on must not print a warning'
pass 'every deploy turns on all stable flags of the broker, before up -d and after it'

CASE='feature flags, order'
gate_at="$(call_line 'run --rm --no-deps migrator')"
flags_at="$(call_line "$FLAG_CALL")"
policy_at="$(call_line 'set_operator_policy')"
last_flags_at="$(grep -nF -- "$FLAG_CALL" "$TMP_ROOT/calls.log" | tail -1 | cut -d: -f1)"
[ "$gate_at" -lt "$flags_at" ] || fail 'the first call must wait for the migration gate' "gate at call #$gate_at, flags at #$flags_at"
[ "$policy_at" -lt "$last_flags_at" ] \
    || fail 'a new broker needs the policy first, before anything parks' "policy at call #$policy_at, flags at #$last_flags_at"
# The runbook asks for the line of the step after the roll, so the log must tell the two steps apart.
[ "$(grep -xF -e "==> Turning on the broker's stable feature flags before the roll" -e '==> Rolling containers' \
    -e "==> Turning on the broker's stable feature flags after the roll" <<<"$LAST_OUTPUT")" \
    = "$(printf '==> %s\n' "Turning on the broker's stable feature flags before the roll" 'Rolling containers' \
        "Turning on the broker's stable feature flags after the roll")" ] \
    || fail 'the log must name the step before the roll and the step after it'
pass 'the first call runs between the migration gate and up -d, the second one after the policy'

CASE='feature flags, no running broker'
stack="$(new_stack nobroker)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_NO_BROKER=1
[ "$LAST_STATUS" -eq 0 ] || fail 'a box with no running broker must roll' "status $LAST_STATUS"
[ "$(flag_tries before)" -eq 0 ] || fail 'there is no broker to call before up -d' "tries: $(flag_tries before)"
[ "$(flag_tries after)" -eq 1 ] || fail 'the broker that up -d started still needs its call' "tries: $(flag_tries after)"
grep -qF 'No broker container is running' <<<"$LAST_OUTPUT" || fail 'the log must say why the step was skipped'
[ "$(warnings)" -eq 0 ] || fail 'a new box is no reason for a warning'
pass 'a box with no running broker skips the first call with a log line'

CASE='feature flags, Docker does not say whether a broker runs'
stack="$(new_stack brokerlook)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_BROKER_LOOK_FAIL=1
grep -qF 'stub: the look for a broker failed' <<<"$LAST_OUTPUT" || fail 'the look did not fail, so this case proves nothing'
[ "$LAST_STATUS" -eq 0 ] || fail 'a failed look for the broker must not stop the deploy' "status $LAST_STATUS"
[ "$(flag_tries before)" -eq 1 ] || fail 'only a clear "no broker runs" may skip the call before up -d' "tries: $(flag_tries before)"
[ "$(warnings)" -eq 0 ] || fail 'the flags are on, so no warning'
pass 'with no answer from Docker, the call before up -d is tried anyway'

CASE='feature flags, refused before the roll'
stack="$(new_stack flagsbefore)"
# A wait of 0 s ends the step after the first refused try. A real wait would make this case slow.
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_FLAGS_REFUSED_BEFORE_ROLL=1 BROKER_POLICY_WAIT_SECONDS=0
[ "$LAST_STATUS" -eq 0 ] || fail 'a broker problem must never block an app deploy' "status $LAST_STATUS"
[ "$(flag_tries before)" -eq 1 ] || fail 'a wait that has run out must end the tries' "tries: $(flag_tries before)"
called 'up -d --remove-orphans' || fail 'the apps must roll although the broker refused'
grep -qxF -- "$FLAGS_WARNING" <<<"$LAST_OUTPUT" || fail 'the refused flags were not reported as a warning'
[ "$(warnings)" -eq 1 ] || fail 'one failed step prints one warning' "warnings: $(warnings)"
grep -qF 'stub: the broker refused to turn on its flags' <<<"$LAST_OUTPUT" || fail "the broker's own error was not shown"
grep -q 'stub-cookie-hash' <<<"$LAST_OUTPUT" && fail "the public deploy log shows a hash of the broker's Erlang cookie"
[ "$(grep -cxF -- "$FLAGS_ON" <<<"$LAST_OUTPUT")" -eq 1 ] || fail 'only the call after up -d turned the flags on'
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'the apps rolled, so the new tag must be pinned' "$(env_tag "$stack")"
pass 'a broker that refuses before the roll prints a warning, and the deploy goes on'

CASE='feature flags, refused after the roll'
stack="$(new_stack flagsafter)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_FLAGS_REFUSED_AFTER_ROLL=1 BROKER_POLICY_WAIT_SECONDS=0
[ "$LAST_STATUS" -eq 0 ] || fail 'a broker problem must never fail a deploy that rolled' "status $LAST_STATUS"
[ "$(flag_tries after)" -eq 1 ] || fail 'a wait that has run out must end the tries' "tries: $(flag_tries after)"
grep -qxF -- "$FLAGS_WARNING" <<<"$LAST_OUTPUT" || fail 'the refused flags were not reported as a warning'
[ "$(warnings)" -eq 1 ] || fail 'one failed step prints one warning' "warnings: $(warnings)"
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'the apps rolled, so the new tag must be pinned' "$(env_tag "$stack")"
pass 'a broker that refuses after the roll prints a warning, and the deploy still pins the new tag'

CASE='feature flags, broker stuck'
stack="$(new_stack flagsstuck)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_BROKER_HANGS=1
[ "$LAST_STATUS" -eq 0 ] || fail 'a stuck broker must never block an app deploy' "status $LAST_STATUS"
[ "$(flag_tries before) $(flag_tries after)" = '1 1' ] \
    || fail 'a try that ran out of time must be the last one of its step' "tries: $(flag_tries before) before, $(flag_tries after) after"
[ "$(grep -cxF -- "$FLAGS_WARNING" <<<"$LAST_OUTPUT")" -eq 2 ] || fail 'each flag step must print its own warning'
[ "$(env_tag "$stack")" = 'sha-abc1234' ] || fail 'the apps rolled, so the new tag must be pinned' "$(env_tag "$stack")"
pass 'a broker that holds the call past the time limit costs each flag step one try and a warning'

CASE='feature flags, each side of the roll has its own wait'
# The pull and `up -d` take as long as the whole wait. A wait that began before them would be over at
# the first refused try. Five seconds, because three calls after `up -d` must fit into one wait on a busy
# machine too.
stack="$(new_stack flagswaits)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" BROKER_POLICY_WAIT_SECONDS=5 \
    STUB_PULL_SECONDS=5 STUB_UP_SECONDS=5 \
    STUB_FLAGS_REFUSED_BEFORE_ROLL=1 STUB_BROKER_BOOTING_TRIES=1 STUB_FLAGS_REFUSED_AFTER_ROLL=1
[ "$(flag_tries before) $(policy_tries) $(flag_tries after)" = '2 2 2' ] \
    || fail 'a broker that is still starting gets a second try in every step' \
        "tries: $(flag_tries before) before the roll, $(policy_tries) for the policy, $(flag_tries after) after the roll"
[ "$(warnings)" -eq 0 ] || fail 'a call that landed on a later try must not print a warning'
pass 'a slow pull or a slow up -d takes nothing from the wait for a starting broker'

CASE='feature flags, one wait after the roll'
# A broker that never comes up must not hold the deploy for two waits. The flag step still gets its try.
stack="$(new_stack flagsonewait)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" BROKER_POLICY_WAIT_SECONDS=3 \
    BROKER_POLICY_RETRY_SECONDS=1 STUB_BROKER_DOWN=1 STUB_FLAGS_REFUSED_AFTER_ROLL=50
[ "$LAST_STATUS" -eq 0 ] || fail 'a broker outage must never block an app deploy' "status $LAST_STATUS"
[ "$(flag_tries after)" -eq 1 ] || fail 'the policy step used the wait up, so one try is left' "tries: $(flag_tries after)"
[ "$(warnings)" -eq 2 ] || fail 'the policy and the flags each print a warning' "warnings: $(warnings)"
pass 'the policy step and the flag step after the roll share one wait'

# --- No stored registry login reaches a docker call (#1330) ---------------------------------------
# The login stored on a box may be expired, and it may belong to another stack. Every docker call must
# see DOCKER_CONFIG=/nonexistent and no DOCKER_AUTH_CONFIG, and deploy.sh must never log in or out.

CASE='stored login ignored'
# CD's ssh session sets neither variable. Then only `export` makes the value reach docker, so a plain
# assignment would pass the cases below, which set both. Unset here, so a runner that sets them cannot
# hide that.
unset DOCKER_CONFIG DOCKER_AUTH_CONFIG
stack="$(new_stack nologin)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 EXPECTED_DIGESTS="$(expected_digests "$GOOD_DIGEST")" \
    STUB_DIGEST="$GOOD_DIGEST"
[ "$LAST_STATUS" -eq 0 ] || fail 'a clean roll should exit 0' "status $LAST_STATUS"
called 'image inspect' || fail 'the digest check never ran'
grep -qF "$POLICY_CALL" "$TMP_ROOT/calls.log" || fail 'the broker policy call under timeout never ran'
[ -s "$STUB_ENV_LOG" ] || fail 'the stub recorded no docker call'
leaks="$(grep -vxF 'config=/nonexistent auth=' "$STUB_ENV_LOG" || true)"
[ -z "$leaks" ] || fail 'a docker call could read a stored registry login' "$leaks"
grep -qwE 'login|logout' "$TMP_ROOT/calls.log" && fail 'deploy.sh logged in or out of a registry'
pass 'every docker call of a CD-shaped roll sees DOCKER_CONFIG=/nonexistent, and nothing logs in or out'

CASE='stored login ignored, caller config'
stack="$(new_stack nologincaller)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" \
    DOCKER_CONFIG="$TMP_ROOT/caller-docker-config" DOCKER_AUTH_CONFIG='marker-not-a-login'
[ "$LAST_STATUS" -eq 0 ] || fail 'a clean roll should exit 0' "status $LAST_STATUS"
[ -s "$STUB_ENV_LOG" ] || fail 'the stub recorded no docker call'
leaks="$(grep -vxF 'config=/nonexistent auth=' "$STUB_ENV_LOG" || true)"
[ -z "$leaks" ] || fail 'a docker call could read a stored registry login' "$leaks"
grep -qwE 'login|logout' "$TMP_ROOT/calls.log" && fail 'deploy.sh logged in or out of a registry'
pass "no docker call sees the caller's DOCKER_CONFIG or DOCKER_AUTH_CONFIG"

CASE='stored login ignored, failed pull'
stack="$(new_stack nologinfail)"
run_deploy "$stack" IMAGE_TAG=sha-abc1234 STUB_DIGEST="$GOOD_DIGEST" STUB_PULL_FAIL=1 \
    DOCKER_CONFIG="$TMP_ROOT/caller-docker-config" DOCKER_AUTH_CONFIG='marker-not-a-login'
[ "$LAST_STATUS" -ne 0 ] || fail 'a failed pull must fail the script'
called 'compose.hetzner.yaml ps --all' || fail 'the failure trap did not ask for the state of the containers'
[ -z "$(logs_calls)" ] || fail 'a failed pull printed a container log' "$(logs_calls)"
[ -s "$STUB_ENV_LOG" ] || fail 'the stub recorded no docker call'
leaks="$(grep -vxF 'config=/nonexistent auth=' "$STUB_ENV_LOG" || true)"
[ -z "$leaks" ] || fail 'a docker call could read a stored registry login' "$leaks"
grep -qwE 'login|logout' "$TMP_ROOT/calls.log" && fail 'deploy.sh logged in or out of a registry'
pass "the failure trap's docker calls do not see the caller's config either"

printf '\nAll %d hetzner deploy.sh case(s) passed.\n' "$cases"
