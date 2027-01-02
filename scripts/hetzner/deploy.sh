#!/usr/bin/env bash
# Roll the /opt/lotro stack to a given GHCR image tag. Runs ON a Hetzner box as the `deploy` user
# (ADR-0034, epic #486, ticket #490) — CD (.github/workflows/deploy.yml) uploads this file with the
# other stack files, puts them in place and runs it over ssh, and an operator runs the same script by
# hand to deploy or roll back (docs/deployment/runbook.md → "Continuous deployment (CD over ssh)").
#
#   IMAGE_TAG=sha-1a2b3c4 bash /opt/lotro/deploy.sh
#
# What it does, in order:
#   1. records the CURRENT tag and prints it as `PREVIOUS_IMAGE_TAG=<tag>` — CD captures that line
#      and feeds it straight back into this script to roll back a red smoke.
#   2. validates the composed config AND the Caddyfile, then pulls, and — when CD passes
#      EXPECTED_DIGESTS — asserts the pulled bytes are the exact digests whose build provenance CD
#      verified. GHCR tags are mutable; this closes the gap between the attestation gate on the
#      runner and the image that actually starts here.
#   3. THE MIGRATION GATE: runs the migrator as a ONE-OFF container (`compose run`) and only proceeds
#      when it exits 0 — see the warning below for why this cannot be left to `depends_on`.
#   4. turns on every stable feature flag of the broker that is running (#1742), because `up -d` may
#      bring a new broker version. A box with no running broker skips this step.
#   5. `up -d` — the apps are recreated only now, on an already-migrated schema.
#   6. reloads Caddy: its Caddyfile is a bind mount, and compose does not hash mounted file CONTENT,
#      so without this a changed Caddyfile would sit on disk unapplied until someone restarted it.
#   7. applies the broker policy that makes a parked e-mail message expire after 7 days (ADR-0036 §6,
#      #1085).
#   8. turns on the stable feature flags again, now those of the broker that `up -d` left running. In
#      steps 4, 7 and 8 a broker that does not answer only prints a warning: it never fails the deploy.
#   9. writes IMAGE_TAG into the box `.env` — LAST, and only on success, so the file always describes
#      what is actually running. A later bare `docker compose up -d` by an operator then re-asserts
#      the deployed tag instead of silently reverting to whatever the file said before. A hand run
#      cannot lock CD out of the box this way (#1206): in a root run the new file keeps the owner of
#      the old one, and any other user who does not own .env (deploy aside) is refused at the start.
#
# WARNING — do NOT collapse step 3 back into `up -d` and lean on compose.hetzner.yaml's
# `depends_on: { migrator: { condition: service_completed_successfully } }`. That condition gates the
# START of the apps, not their CREATION: `compose up` runs a recreate pass over ALL services first
# and only then starts them in dependency order. With a new image tag (i.e. every deploy) the old app
# containers are therefore destroyed BEFORE the migrator runs, so a failed migration leaves the
# environment DOWN (apps `created`, never started) instead of "still serving the old release" —
# verified against Docker 29.6.1 while reviewing #490. Running the migrator as its own gate is what
# makes a bad migration a no-op for the running site.
#
# There is no blue/green here: `up -d` recreates containers in place, so the website is away for about
# 20 seconds in every deploy. Meanwhile Caddy shows a browser a short page (#1349; the reasons and the
# measured times are in ADR-0034, amendment of 2026-12-24).
# Rollback is this same script with the previous tag.
#
# Deliberately NO .ps1 twin: the script-twins rule covers cross-platform dev machines; this runs only
# on the Linux server (same call as scripts/hetzner/bootstrap.sh).

set -euo pipefail

STACK_DIR="${STACK_DIR:-/opt/lotro}"
COMPOSE_FILE="${COMPOSE_FILE:-compose.hetzner.yaml}"
IMAGE_TAG="${IMAGE_TAG:-}"
# Space/newline-separated full refs (`ghcr.io/<ns>/<image>@sha256:…`) that the pulled images MUST
# match. Empty (a hand-run deploy) simply skips the assertion — CD always passes them.
EXPECTED_DIGESTS="${EXPECTED_DIGESTS:-}"
# Unused images are swept after this long. Every deploy leaves 4 superseded per-commit images behind
# and they are NOT dangling (they keep their sha-<short> tag), so a dangling-only prune would never
# reclaim a byte on a 40 GB disk. Keeps ~2 weeks of tags around to roll back to instantly.
PRUNE_UNUSED_OLDER_THAN="${PRUNE_UNUSED_OLDER_THAN:-336h}"
# How long the broker steps (the policy and the feature flags) wait for a broker that is still starting
# (a new volume, or a container `up -d` has just recreated), trying again this many seconds apart. The
# wait matches the broker's healthcheck budget in compose.hetzner.yaml (a 30 s start period + 30 checks
# 5 s apart). The two steps after `up -d` share one wait.
BROKER_POLICY_WAIT_SECONDS="${BROKER_POLICY_WAIT_SECONDS:-180}"
BROKER_POLICY_RETRY_SECONDS="${BROKER_POLICY_RETRY_SECONDS:-5}"
# The time limit of one try. A healthy broker answers in about a second and a starting one refuses at
# once, so a try that runs out of time means a stuck broker, and the step stops trying (see
# run_rabbitmqctl).
BROKER_POLICY_TRY_TIMEOUT_SECONDS="${BROKER_POLICY_TRY_TIMEOUT_SECONDS:-20}"

# A parked e-mail message expires 7 days (604800000 ms) after it parks (ADR-0036 §6, #1085). An e-mail
# change message holds the old and the new address, and an account erasure runs 14 days after the
# deletion request at the earliest, so the message is gone well before the account is. It is a policy
# and not a queue argument, because a live queue's arguments cannot change (ADR-0036). It is an
# OPERATOR policy: it applies next to any user policy on the queue and the lower message-ttl wins, so a
# policy someone adds later in the management UI cannot switch the expiry off. Plain values, not
# settings: a box `.env` cannot change them.
#
# The pattern matches emails.send.dlq and nothing else. Never widen it to tms.account-erased.dlq: a
# message parked there is erasure work, and it waits for a person however long that takes (ADR-0065).
EMAIL_DLQ_EXPIRY_POLICY='emails-send-dlq-ttl'
EMAIL_DLQ_EXPIRY_PATTERN='^emails\.send\.dlq$'
EMAIL_DLQ_EXPIRY_DEFINITION='{"message-ttl":604800000}'

log() { printf '\n==> %s\n' "$*"; }

if [ -z "$IMAGE_TAG" ]; then
    echo "deploy.sh: IMAGE_TAG is required (e.g. IMAGE_TAG=sha-1a2b3c4 bash $0)." >&2
    exit 2
fi

# The tag goes into compose refs and into .env, and CD's next rollback returns to the one in .env. So it
# must name one fixed release (ADR-0070): `latest` moves with every green CI run, and a rollback to it
# could bring back the build that has just failed (#1124). The characters are listed one by one, because
# [0-9] also takes other digits under this box's locale (#1162).
if [[ ! "$IMAGE_TAG" =~ ^sha-[0123456789abcdef]{7,40}$ ]]; then
    echo "deploy.sh: IMAGE_TAG '$IMAGE_TAG' does not name one fixed release. Use the sha-<short sha> tag of a commit, never latest." >&2
    exit 2
fi

# A typo here would only surface after the migrations ran: a wait that is not a number never ends the
# loop of the broker steps, and a retry that is not one kills the script and sets off CD's rollback.
for setting in BROKER_POLICY_WAIT_SECONDS BROKER_POLICY_RETRY_SECONDS BROKER_POLICY_TRY_TIMEOUT_SECONDS; do
    case "${!setting}" in
        '' | *[!0-9]*)
            echo "deploy.sh: $setting must be a whole number of seconds (got '${!setting}')." >&2
            exit 2
            ;;
    esac
done

cd "$STACK_DIR" || { echo "deploy.sh: stack dir $STACK_DIR not found — is the box bootstrapped?" >&2; exit 2; }
# The script reads STACK_DIR again below, when it writes the new .env. A relative value would then
# point inside the stack dir, so from here on it is the folder the cd above went to (#1080).
STACK_DIR="$PWD"

# One deploy at a time (#1205): a CD deploy whose job was cancelled can still run here, and when it ends it
# puts its own old files back. CD and its rollback hold this lock already, and STACK_LOCKED says so.
if [ -z "${STACK_LOCKED:-}" ]; then
    exec 9< .
    if ! flock -n 9; then
        echo "deploy.sh: another deploy still runs in $STACK_DIR (runbook → 'Deploy or roll back by hand')." >&2
        echo "  Nothing was pulled and no container was touched." >&2
        exit 2
    fi
fi

# A root session can leave a stack file, or the stack dir itself, owned by root (#806). The site keeps
# running, but this script then fails late, with a bare "Permission denied":
#   - An .env it cannot read fails on the first `sed`. The trap is set by then, so it also prints a
#     failure report that has nothing to do with the problem.
#   - A stack dir it cannot write to fails on the last step, after `up -d` has replaced the
#     containers. CD's rollback then fails the same way.
# So refuse it here, before the trap and before any docker call: no container and no .env has
# changed yet. In a CD run the command that started this script then puts the old stack files back
# (#1205).
reader="$(id -un 2>/dev/null || id -u)"
# Usage: refuse_path <path in the stack dir> <what is wrong> <the mode it should have>
refuse_path() {
    local path="$1" problem="$2" wanted_mode="$3" shown mode owner
    shown="$STACK_DIR/$path"
    [ "$path" != . ] || shown="$STACK_DIR"
    # SC2012 warns about reading `ls` output for unknown file names. These names come from this script,
    # and GNU and BSD `ls` print the mode and the owner in the same fields; `stat` needs a different
    # flag on each. `-L`: `-r` follows a link, so the message reports the file the link points to.
    # shellcheck disable=SC2012
    read -r mode _ owner _ < <(ls -ldL -- "$path")
    echo "::error::deploy.sh: ${problem} (owner ${owner}, mode ${mode})." >&2
    echo "  Fix it as root: chown deploy:deploy ${shown} && chmod ${wanted_mode} ${shown}" >&2
    # A user other than deploy may not read the file even when its owner and mode are right.
    if [ "$reader" != deploy ]; then
        echo "  Then run this script as deploy: sudo -u deploy env IMAGE_TAG=${IMAGE_TAG} bash $0" >&2
    fi
    echo "  Nothing was pulled and no container was touched." >&2
    exit 2
}

for required in "$COMPOSE_FILE" .env; do
    if [ ! -f "$required" ]; then
        echo "deploy.sh: $STACK_DIR/$required is missing (runbook → '(Re)provisioning a box')." >&2
        exit 2
    fi
    if [ ! -r "$required" ]; then
        wanted_mode=644
        [ "$required" != .env ] || wanted_mode=600
        refuse_path "$required" "$STACK_DIR/$required exists, but $reader cannot read it" "$wanted_mode"
    fi
done
# The last step writes the new .env through a temp file in the stack dir.
if [ ! -w . ]; then
    refuse_path . "$reader cannot write to $STACK_DIR, and the last step writes .env there" 755
fi
# The new .env belongs to whoever runs this script, and a .env that deploy cannot read locks CD out
# (#1206). Root gives the new file this owner and group again in the last step. Any other user cannot,
# so a user who does not own .env is refused here. deploy may take it over: that is the owner CD needs.
# `ls -n` prints the owner as a number on GNU and BSD alike; `-L` follows a link to the file whose
# content the new .env carries.
# shellcheck disable=SC2012
read -r _ _ env_uid env_gid _ < <(ls -lndL -- .env)
if [ "$(id -u)" -ne 0 ] && [ "$(id -u)" != "$env_uid" ] && [ "$reader" != deploy ]; then
    refuse_path .env "$reader does not own $STACK_DIR/.env, and the last step would give it to $reader" 600
fi

# Every compose call below resolves ${IMAGE_TAG} from THIS exported value, which outranks the .env
# file. That is deliberate: the .env is only rewritten at the very end, on success, so a roll that
# dies anywhere before that leaves the box's declared state and its running containers BOTH on the
# old tag — no drift to repair, and an operator's bare `docker compose up -d` still does the right
# thing.
export IMAGE_TAG

# Every image is public, but Docker still sends a stored login, and one the registry refuses (an
# expired token) fails the pull (#1330). So no docker call reads the user's Docker config or
# DOCKER_AUTH_CONFIG. Only root can create /nonexistent. Limits: the runbook, "Gotchas".
export DOCKER_CONFIG=/nonexistent
unset DOCKER_AUTH_CONFIG

# An array as well as a function: `timeout` below cannot run a shell function, and both must stay one
# definition.
COMPOSE=(docker compose -f "$COMPOSE_FILE")
compose() { "${COMPOSE[@]}" "$@"; }

# Any failure below leaves the box mid-roll, so print which container is in which state and where the
# container logs are. The logs themselves stay in Grafana and on the box.
report_failure() {
    status=$?
    # A run that stops in the last step must not leave its temp copy of .env behind: it holds every
    # secret, and in a root run it may still belong to root (#1206). After the rename it is gone.
    [ -z "$env_tmp" ] || rm -f -- "$env_tmp" || true
    if [ "$status" -ne 0 ]; then
        log "Deploy FAILED (exit ${status}) — container state:"
        compose ps --all || true
        echo "The container logs are in Grafana. On this box they last only until the containers are replaced (CD's rollback does that):"
        echo "  cd ${STACK_DIR} && docker compose -f ${COMPOSE_FILE} logs --tail=80 auth-api tms-api frontend caddy"
    fi
    exit "$status"
}
# Set before the trap: a value the caller's environment gives env_tmp must never reach the rm above.
env_tmp=''
trap report_failure EXIT

previous_tag="$(sed -n 's/^IMAGE_TAG=//p' .env | head -1)"
log "Rolling ${STACK_DIR} to IMAGE_TAG=${IMAGE_TAG} (was: ${previous_tag:-<unset>})"
# CD greps this line to learn what to roll back TO — keep the format stable, and keep it BEFORE
# anything can fail, so a half-way failure still tells CD where to return to.
printf 'PREVIOUS_IMAGE_TAG=%s\n' "$previous_tag"

log "Validating the composed configuration"
compose config --quiet

# The Caddyfile is only ever read by Caddy at (re)load, so a broken one would otherwise sit on disk
# undetected until the reload at the end of this script — or, worse, until the next reboot. Validate
# it up front, while nothing has been touched: the running Caddy keeps serving its current config.
#
# It MUST go through compose (not a bare `docker run --env-file .env`): the Caddyfile's
# {$TKS_DOMAIN_*} placeholders are fed by compose's `${TKS_DOMAIN_APP:-tks-app.localhost}` defaults,
# which live in compose.hetzner.yaml and NOT in .env — a box without the TheKittySaver stack leaves
# those variables empty, and an empty site key makes Caddy read the block as a misplaced global
# options block ("server block without any key…"). Only the composed environment renders the same
# file Caddy will actually run.
#
# …but it must NOT be `compose run caddy`: since #506 that service pins static IPs (10.60.0.100 /
# 10.61.0.100), and a one-off container built from it re-claims the very addresses the RUNNING Caddy
# holds — "failed to set up container networking: Address already in use" on every deploy after the
# first. `caddy-validate` is the same image + Caddyfile + environment (a YAML anchor keeps the env in
# lockstep) with no network and its own profile, so it can never collide with the live proxy.
log "Validating the Caddyfile"
compose --profile validate run --rm --no-deps caddy-validate

log "Pulling images from GHCR"
compose pull --quiet

# GHCR tags are MUTABLE. CD verified build provenance against DIGESTS on the runner; assert the bytes
# that just landed here are those same digests, before anything starts. A tag re-pointed between the
# runner's verify and this pull is caught right here instead of quietly running unattested code.
if [ -n "$EXPECTED_DIGESTS" ]; then
    log "Verifying pulled images against the digests CD attested"
    for expected in $EXPECTED_DIGESTS; do
        repo="${expected%@*}"
        ref="${repo}:${IMAGE_TAG}"
        actual="$(docker image inspect "$ref" --format '{{range .RepoDigests}}{{println .}}{{end}}' 2>/dev/null || true)"
        if ! grep -qxF -- "$expected" <<< "$actual"; then
            echo "::error::Digest mismatch for ${ref}" >&2
            echo "  expected (attested by CD): ${expected}" >&2
            echo "  actually pulled:           $(printf '%s' "$actual" | tr '\n' ' ')" >&2
            exit 1
        fi
        echo "  OK ${ref} -> ${expected#*@}"
    done
fi

# THE MIGRATION GATE. A one-off container (--no-deps: start nothing else), so the running apps are
# untouched while it works and a non-zero exit aborts the roll with the OLD release still serving.
# See the WARNING in the header for why `depends_on` cannot do this job.
log "Running migrations (gate — no app container is recreated unless this exits 0)"
compose run --rm --no-deps migrator

# Runs one rabbitmqctl command in the broker container. Tries again until the command succeeds or the
# wait is over, and always makes at least one try.
# Usage: run_rabbitmqctl <the value of SECONDS when the wait began> <the rabbitmqctl arguments…>
#
# The CLI runs as the `rabbitmq` user (`--user rabbitmq`, then the service name), never as root. On a
# new volume a root CLI that runs before the server can write the Erlang cookie writes it first, owned
# by root, and the server stops because it cannot read it (seen on rabbitmq:4.3.4).
#
# Each try has a time limit, because rabbitmqctl itself can wait forever on a stuck broker, and a
# deploy that hangs until the CD job is cancelled gets no rollback and leaves .env on the old tag. The
# limit stops only the docker client: a stuck rabbitmqctl stays in the broker container until the
# broker restarts. Its stdin is /dev/null, because `timeout` runs it outside the terminal's process
# group, and in a hand-run deploy a docker client that reads the terminal there is stopped (SIGTTIN)
# until the limit ends it.
run_rabbitmqctl() {
    local started="$1" status output=''
    shift
    while :; do
        status=0
        output="$(timeout -k 5 "$BROKER_POLICY_TRY_TIMEOUT_SECONDS" \
            "${COMPOSE[@]}" exec -T --user rabbitmq rabbitmq rabbitmqctl "$@" \
            < /dev/null 2>&1)" || status=$?
        if [ "$status" -eq 0 ]; then
            printf '%s\n' "$output"
            return 0
        fi
        # 124 is `timeout` stopping the try: more tries would only stretch a stuck broker into minutes.
        # 137 is not treated the same way, because it is also what a try returns when the broker
        # container restarts under it, and a restarting broker is worth another try within the wait.
        if [ "$status" -eq 124 ]; then
            printf 'rabbitmqctl did not answer within %s s.\n' "$BROKER_POLICY_TRY_TIMEOUT_SECONDS"
            return 1
        fi
        if [ $((SECONDS - started + BROKER_POLICY_RETRY_SECONDS)) -ge "$BROKER_POLICY_WAIT_SECONDS" ]; then
            break
        fi
        sleep "$BROKER_POLICY_RETRY_SECONDS"
    done
    # rabbitmqctl adds diagnostics with a hash of the broker's Erlang cookie, and CD's log is public.
    sed '/Erlang cookie hash/d' <<< "$output"
    return 1
}

# An update leaves the new version's feature flags off, and RabbitMQ asks for every stable flag to be on
# before the next minor or major version (#1742, ADR-0076). `all` means the stable flags only, never an
# experimental one, and a flag that is on stays on, so running it on every deploy is safe.
#
# A broker that does not answer never fails the deploy (ADR-0036 §6). The warning says "did not
# confirm", because a try that ran out of time may still have worked inside the broker.
# Usage: enable_stable_feature_flags <the value of SECONDS when the wait began>
enable_stable_feature_flags() {
    if run_rabbitmqctl "$1" enable_feature_flag all; then
        echo "The broker's stable feature flags are on."
    else
        echo "::warning::The broker did not confirm that its stable feature flags are on. The deploy goes on, and the next deploy tries again. A newer RabbitMQ minor or major may refuse to start until they are on (runbook -> 'New broker versions and their feature flags')."
    fi
}

# Before `up -d`, because `up -d` may start a new broker version, and one deploy may carry several
# updates. Only a clear "no broker is running" (a new box, a stopped broker) skips the step. When Docker
# gives no answer, the step still tries: it is the only one that protects this roll.
log "Turning on the broker's stable feature flags before the roll"
if running_broker="$(compose ps --status running --quiet rabbitmq)" && [ -z "$running_broker" ]; then
    echo "No broker container is running, so its feature flags cannot be turned on before the roll."
else
    enable_stable_feature_flags "$SECONDS"
fi

# Only now are the app containers recreated — onto a schema that is already migrated. `up -d` runs
# the migrator service once more as the apps' declared dependency; the second run is a no-op that
# exits 0 immediately (EF applies nothing when there is nothing pending).
log "Rolling containers"
# `up -d` does not show the output of that second migrator run, so print it when `up -d` fails.
compose up -d --remove-orphans || {
    up_status=$?
    compose logs --tail=80 --no-color migrator || true
    exit "$up_status"
}

# compose recreates a container on an image or service-config change, but it does not look INSIDE a
# mounted file — so the Caddyfile this deploy just synced does not reach a Caddy that was already
# running. Reload unconditionally: it is hitless, and it is a no-op for a Caddy that `up -d` has just
# started with the new file. (Validated above, so this should not be the step that discovers a typo.)
log "Reloading Caddy (its bind-mounted Caddyfile is not hashed by compose)"
compose exec -T caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile

# After `up -d`, because `up -d` is what creates a new broker. `set_operator_policy` replaces a policy
# of the same name, so running it on every deploy is safe.
#
# A broker that does not take the policy does not fail the deploy: a broker outage must never block an
# app deploy (compose.hetzner.yaml). The policy is kept on the broker's volume, so a broker that had it
# still has it. A new broker without it is the real gap: a message that parks there gets no expiry, and
# a later policy does not reach it, so it stays for good and holds back every message behind it
# (ADR-0036 §6).
#
# The two broker steps from here on share one wait: after the roll, a broker that never comes up holds
# the deploy for one wait, not for two. A deploy that runs into the CD job's time limit is cancelled
# and gets no rollback.
broker_wait_started=$SECONDS
log "Applying the broker policy: a parked e-mail message expires after 7 days (ADR-0036 §6)"
if ! run_rabbitmqctl "$broker_wait_started" set_operator_policy --apply-to queues \
    "$EMAIL_DLQ_EXPIRY_POLICY" "$EMAIL_DLQ_EXPIRY_PATTERN" "$EMAIL_DLQ_EXPIRY_DEFINITION"; then
    echo "::warning::The broker did not take the policy '${EMAIL_DLQ_EXPIRY_POLICY}'. The apps rolled, so the deploy goes on. A broker that had the policy keeps it. A new broker has none: a message that parks there before the policy is set never expires and holds back every message behind it. Deploy again as soon as the broker is healthy, then check emails.send.dlq (runbook -> 'The dead-letter parking lot')."
fi

# Once more after `up -d`: a broker that `up -d` just updated has its new version's flags off.
log "Turning on the broker's stable feature flags after the roll"
enable_stable_feature_flags "$broker_wait_started"

# The roll is live and healthy — record it. Write-to-temp + rename, so a crash mid-write can never
# truncate the one file that holds every secret the stack runs on. mktemp creates the temp at 0600 —
# the mode the runbook mandates for .env — inside the stack dir, so the rename is atomic.
log "Pinning IMAGE_TAG=${IMAGE_TAG} in ${STACK_DIR}/.env"
env_tmp="$(mktemp "${STACK_DIR}/.env.XXXXXX")"
# The temp belongs to whoever runs this script, and the rename keeps that owner. After a root run .env
# would be root's at mode 0600, and every later CD run as deploy would stop on it (#1206). So a root
# run first gives the temp the owner and the group that .env had when this run started.
if [ "$(id -u)" -eq 0 ]; then
    chown "${env_uid}:${env_gid}" "$env_tmp"
fi
if grep -q '^IMAGE_TAG=' .env; then
    sed "s|^IMAGE_TAG=.*|IMAGE_TAG=${IMAGE_TAG}|" .env > "$env_tmp"
else
    cat .env > "$env_tmp"
    printf 'IMAGE_TAG=%s\n' "$IMAGE_TAG" >> "$env_tmp"
fi
mv "$env_tmp" .env

# Small VPS disk: 4 superseded images per deploy, each still carrying its sha-<short> tag (so never
# "dangling"). Sweep by AGE instead, keeping a fortnight of tags to roll back to. Anything a running
# container uses is never removed, whatever its age.
log "Pruning unused images older than ${PRUNE_UNUSED_OLDER_THAN}"
docker image prune --all --force --filter "until=${PRUNE_UNUSED_OLDER_THAN}" > /dev/null || true

log "Deployed ${IMAGE_TAG}"
compose ps
