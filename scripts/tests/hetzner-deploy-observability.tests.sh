#!/usr/bin/env bash
# Test suite for the deploy of the monitoring (scripts/hetzner/deploy-observability.sh and the step of
# deploy.yml that runs it, #1910).
#
# Each case gets a throwaway /opt/obs and runs the real script on it. tar, cmp, flock and the file
# commands are real. `docker` and `curl` are stubs that play a small stack: `up` takes the files that
# are live at that moment, and a word inside a file decides how its part behaves:
#   CRASH          the part restarts again and again
#   NEVER_READY    the part runs and never answers that it is ready
#   READY_LATER    the part is not ready the first time it is asked
#   HANGS          the part takes the connection and never answers
#   NOT_CREATED    `up` stops while it creates the container of the part
#   INVALID        `alloy validate` refuses the file
# So a rollback is real here: the old files hold no such word, and only they bring the stack back.
#
# The stubs print a secret on every call, as compose can do with a value of .env. After every run the
# suite checks that it is not in the output, and that the guest stack's files are the same as before.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail
export LC_ALL=C

# The script runs only on a server. It needs flock and GNU tar, and macOS has neither.
if [ "$(uname -s)" != Linux ]; then
    echo 'not run: this suite needs Linux (flock, GNU tar)'
    exit 0
fi

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
REPO_ROOT="$(cd "$SCRIPTS_DIR/.." && pwd)"
SCRIPT="$SCRIPTS_DIR/hetzner/deploy-observability.sh"
WORKFLOW="$REPO_ROOT/.github/workflows/deploy.yml"
REAL_COMPOSE="$REPO_ROOT/compose.observability.yaml"
REAL_FILES="$REPO_ROOT/.docker/observability"
TMP_ROOT="$(mktemp -d)"
# The chmod first: a case stopped while a folder is read-only leaves one `rm -rf` cannot empty.
trap 'chmod -R u+rwX "$TMP_ROOT" 2> /dev/null || true; rm -rf "$TMP_ROOT"' EXIT

GUEST_DASHBOARD='grafana/dashboards/guest/guest.json'
GUEST_RULES='grafana/provisioning/alerting/guest-alerts.yaml'
SECRET='value-from-the-env-file'
export REAL_PATH="$PATH" SECRET

cases=0
# Cases that run at the same time put their boxes in groups of their own.
box_group='box'
box_seq=0
CASE=''
BOX=''
BOX_FILES=''
GUEST_BEFORE=''
LAST_OUTPUT=''
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- calls ---\n'
    sed 's/^/    /' "$BOX/calls.log" 2> /dev/null || true
    printf '  --- output (exit %s) ---\n' "$LAST_STATUS"
    printf '%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# ── the stubs ────────────────────────────────────────────────────────────────────────────────────
STUBS="$TMP_ROOT/bin"
mkdir -p "$STUBS"

# Every stub sources this first. It writes the call to calls.log. When the call matches $STUB_DIE_AT,
# it kills the script right there, before the command does anything. When it matches $STUB_FAIL_AT, the
# command fails and does nothing.
cat > "$STUBS/record" << 'STUB'
call="${0##*/} $*"
printf '%s\n' "$call" >> "$BOX/calls.log"
if [ -n "${STUB_DIE_AT:-}" ] && [[ "$call" == $STUB_DIE_AT ]]; then
    kill -9 "$(< "$BOX/pid")"
    exit 1
fi
if [ -n "${STUB_FAIL_AT:-}" ] && [[ "$call" == $STUB_FAIL_AT ]]; then
    echo 'stub: this call fails' >&2
    exit 1
fi
PATH="$REAL_PATH"
STUB

for tool in cat mv rm sync; do
    cat > "$STUBS/$tool" << STUB
#!/usr/bin/env bash
. "\${0%/*}/record"
exec $tool "\$@"
STUB
done

cat > "$STUBS/docker" << 'STUB'
#!/usr/bin/env bash
. "${0%/*}/record"
echo "stub: a warning with $SECRET" >&2
printf 'config=%s auth=%s\n' "${DOCKER_CONFIG-<unset>}" "${DOCKER_AUTH_CONFIG+set}" >> "$BOX/docker-logins.log"
file=compose.observability.yaml
# Every file of the running stack, as `up` took them.
running="$BOX/running"

behaves() {
    local config
    case "$1" in
        alloy) config=alloy/config.alloy ;;
        grafana) config=grafana/provisioning/alerting ;;
        prometheus) config=prometheus/prometheus.yml ;;
        *) config="$1/$1.yaml" ;;
    esac
    grep -rqs "$2" "$running/$config"
}

services() {
    local names
    names="$(sed -nE '/^services:/,/^[a-z]+:$/s/^  ([a-z]+):.*/\1/p' "$file")"
    if [ "$STUB_ROLE" = agent ]; then grep -xE 'alloy|preflight' <<< "$names"; else printf '%s\n' "$names"; fi
}

# The files of ours that the compose file mounts.
mounts() { sed -nE 's/^ *- \.\/([^:]+):.*/\1/p' "$file"; }

run_compose() {
    local verb='' part env_file='' mount
    while [ $# -gt 0 ]; do
        case "$1" in
            -f) file="$2"; shift 2 ;;
            --env-file) env_file="$2"; shift 2 ;;
            --project-directory) shift 2 ;;
            *) verb="$1"; shift; break ;;
        esac
    done
    # With a project folder of its own, compose does not find the settings of the box by itself.
    if [[ "$file" == .deploy/* && "$env_file" != .env ]]; then
        echo 'stub: this call has no settings' >&2
        exit 1
    fi
    case "$verb" in
        config)
            if [ -n "${STUB_CONFIG_ERROR:-}" ] && [[ "$file" == .deploy/new/* ]]; then
                printf '%s\n' "$STUB_CONFIG_ERROR" >&2
                exit 1
            fi
            if [ -n "${STUB_OLD_CONFIG_ERROR:-}" ] && [[ "$file" == .deploy/good/* ]]; then
                printf '%s\n' "$STUB_OLD_CONFIG_ERROR" >&2
                exit 1
            fi
            case "${1:-}" in
                --quiet) ;;
                --services) services ;;
                *)
                    # The real one lists the volumes in the same way as the files.
                    printf 'services:\n  grafana:\n    environment:\n      PASSWORD: %s\n    volumes:\n        source: grafana-data\n' "$SECRET"
                    mounts | sed "s|^|        source: $PWD/$(dirname "$file")/|"
                    printf 'networks:\n  obs:\n    name: box_obs\n    external: true\nvolumes:\n  x:\n    name: other\n'
                    ;;
            esac
            ;;
        pull)
            sleep "${STUB_PULL_SECONDS:-0}"
            [ -z "${STUB_PULL_FAIL:-}" ] || { echo 'stub: no such image' >&2; exit 1; }
            ;;
        run)
            [ -z "${STUB_PREFLIGHT_ERROR:-}" ] || {
                printf 'preflight: backend role (all)\n%s\n' "$STUB_PREFLIGHT_ERROR" >&2
                exit 1
            }
            ;;
        down) rm -rf "$running" ;;
        up)
            [ ! -e "$running" ] || { echo 'stub: up without a down before it' >&2; exit 1; }
            # The real daemon makes a folder of root for a mounted file that is not there.
            mounts | while IFS= read -r mount; do
                [ -e "$mount" ] || { mkdir -p "$mount" && chmod 555 "$mount"; }
            done
            mkdir "$running"
            tar -cf - --exclude=./.deploy --exclude=./.env . | tar -xf - -C "$running"
            [ -z "${STUB_UP_FAIL:-}" ] || { echo "stub: $STUB_UP_FAIL" >&2; exit 1; }
            for part in $(services); do
                if [ "$part" != preflight ] && behaves "$part" NOT_CREATED; then
                    printf ' Container obs-%s  Creating\n Container obs-%s  Error response from daemon: %s\n' "$part" "$part" "$SECRET" >&2
                    exit 1
                fi
            done
            # Grafana writes the rules it reads into its data, and it never deletes one.
            if [ "$STUB_ROLE" = backend ]; then
                ls grafana/provisioning/alerting >> "$BOX/volume/rules"
                sort -u -o "$BOX/volume/rules" "$BOX/volume/rules"
            fi
            ;;
        ps)
            case "$*" in
                *--format*)
                    for part in $(services); do
                        case "$part" in
                            preflight) echo 'preflight exited' ;; # it runs once and ends
                            tempo) echo "tempo ${STUB_TEMPO_STATE:-created}" ;;
                            *) echo "$part running" ;;
                        esac
                    done
                    ;;
                *) [ ! -e "$running" ] || echo "id-${!#}" ;;
            esac
            ;;
        logs) echo "stub: the log of the parts, $SECRET" ;;
    esac
}

case "$1" in
    compose)
        shift
        run_compose "$@"
        ;;
    inspect)
        part="${!#}"
        part="${part#id-}"
        # Docker prints this text, not an address, for a container that does not run.
        if behaves "$part" CRASH; then echo '1 invalid IP'; else echo "0 $part.address"; fi
        ;;
    network) [ "$3" = "${STUB_NETWORK:-box_obs}" ] || { echo 'stub: no such network' >&2; exit 1; } ;;
    volume) [ "$STUB_ROLE" = agent ] || echo obs_grafana-data ;;
    run)
        if [ -n "${STUB_DATA_FAIL:-}" ] && [[ "$*" == *'-C /data'* ]]; then
            echo 'stub: no space left' >&2
            exit 1
        fi
        case "$*" in
            *' tar -cf - -C /data .') tar -cf - -C "$BOX/volume" . ;;
            *'tar -xpf - -C /data')
                find "$BOX/volume" -mindepth 1 -delete
                tar -xpf - -C "$BOX/volume"
                ;;
            *' validate /etc/alloy')
                for mount in "$@"; do
                    [[ "$mount" == */etc/alloy/* ]] || continue
                    [ -f "${mount%%:*}" ] || { echo "stub: no ${mount%%:*}" >&2; exit 1; }
                    ! grep -q INVALID "${mount%%:*}" || { echo 'stub: validation failed' >&2; exit 1; }
                done
                ;;
        esac
        ;;
esac
STUB

cat > "$STUBS/curl" << 'STUB'
#!/usr/bin/env bash
. "${0%/*}/record"
[[ "${!#}" =~ ^http://([a-z]+)\.address:[0-9]+/.+$ ]] || exit 3
part="${BASH_REMATCH[1]}"
case "$part" in
    alloy) config=alloy/config.alloy ;;
    grafana) config=grafana/provisioning/alerting ;;
    prometheus) config=prometheus/prometheus.yml ;;
    *) config="$part/$part.yaml" ;;
esac
if grep -rqs READY_LATER "$BOX/running/$config" && [ ! -e "$BOX/asked-$part" ]; then
    touch "$BOX/asked-$part"
    exit 22
fi
if grep -rqs HANGS "$BOX/running/$config"; then
    [[ "$*" == *'--max-time '* ]] || sleep 20
    exit 28
fi
! grep -rqs NEVER_READY "$BOX/running/$config"
STUB
chmod +x "$STUBS"/*

# ── the box ──────────────────────────────────────────────────────────────────────────────────────
# The files of a commit: small ones, with the names and the shape of the real ones.
write_commit() {
    local dir="$1"
    mkdir -p "$dir/alloy" "$dir/loki" "$dir/prometheus" "$dir/tempo" \
        "$dir/grafana/provisioning/alerting" "$dir/grafana/dashboards/lotro"
    echo 'logging { }' > "$dir/alloy/config.alloy"
    echo 'ship agent' > "$dir/alloy/ship.agent.alloy"
    echo 'ship backend' > "$dir/alloy/ship.backend.alloy"
    echo 'loki: 1' > "$dir/loki/loki.yaml"
    echo 'prometheus: 1' > "$dir/prometheus/prometheus.yml"
    echo 'tempo: 1' > "$dir/tempo/tempo.yaml"
    echo 'rules: 1' > "$dir/grafana/provisioning/alerting/fleet-alerts.yaml"
    echo '{}' > "$dir/grafana/dashboards/lotro/services.json"
    cat > "$dir/compose.observability.yaml" << 'COMPOSE'
name: obs
services:
  alloy:
    image: grafana/alloy:v1@sha256:a
  loki:
    image: grafana/loki:3@sha256:b
    volumes:
      - ./loki/loki.yaml:/etc/loki/loki.yaml:ro
  prometheus:
    image: prom/prometheus:v3@sha256:c
    volumes:
      - ./prometheus/prometheus.yml:/etc/prometheus/prometheus.yml:ro
  tempo:
    image: grafana/tempo:2@sha256:d
    volumes:
      - ./tempo/tempo.yaml:/etc/tempo/tempo.yaml:ro
  preflight:
    image: alpine:3@sha256:e
  grafana:
    image: grafana/grafana:13.0@sha256:f
networks:
  obs:
    external: true
COMPOSE
}

guest_state() {
    local file
    for file in "$GUEST_DASHBOARD" "$GUEST_RULES"; do
        [ -e "$BOX/opt/$file" ] || { echo "$file is gone"; continue; }
        stat -c '%n %a %Y %i' "$BOX/opt/$file"
        cat "$BOX/opt/$file"
    done
}

# A box that somebody set up by hand from the first commit, with the guest's files on it. The next
# commit to send is $BOX/commit. Usage: new_box backend|agent
new_box() {
    box_seq=$((box_seq + 1))
    BOX="$TMP_ROOT/$box_group-$box_seq"
    export BOX STUB_ROLE="$1"
    mkdir -p "$BOX/opt" "$BOX/volume"
    write_commit "$BOX/first-commit"
    write_commit "$BOX/commit"
    write_commit "$BOX/opt"
    mkdir -p "$BOX/opt/grafana/dashboards/guest"
    echo '{"title":"guest"}' > "$BOX/opt/$GUEST_DASHBOARD"
    echo 'guest: 1' > "$BOX/opt/$GUEST_RULES"
    chmod 640 "$BOX/opt/$GUEST_RULES"
    touch -t 202601010101 "$BOX/opt/$GUEST_DASHBOARD"
    cp -r "$BOX/opt" "$BOX/running"
    printf 'GF_SECURITY_ADMIN_PASSWORD=%s\n' "$SECRET" > "$BOX/opt/.env"
    printf 'fleet-alerts.yaml\nguest-alerts.yaml\n' > "$BOX/volume/rules"
    echo 'a silence' > "$BOX/volume/silences"
    : > "$BOX/calls.log"
    GUEST_BEFORE="$(guest_state)"
}

# Packs a commit the way CD does it: the compose file last.
pack() { tar -cf - -C "$1" --exclude=./compose.observability.yaml . -C "$1" compose.observability.yaml; }

# Runs the script with the archive in $BOX/upload. Its pid goes to a file, so a stub can kill it.
run_script() {
    : > "$BOX/calls.log"
    LAST_STATUS=0
    # SC2016: the inner bash expands these, so that $$ is the script itself. The outer redirect hides
    # the "Killed" line that bash prints for a run a case has killed.
    # shellcheck disable=SC2016
    { LAST_OUTPUT="$(PATH="$STUBS:$PATH" OBS_DIR="${TARGET:-$BOX/opt}" HEALTH_LIMIT_SECONDS="${LIMIT:-0}" HEALTH_RETRY_SECONDS=0 \
        bash -c 'echo $$ > "$BOX/pid"; exec bash "$0"' "$SCRIPT" 2>&1 < "$BOX/upload")"; } 2> /dev/null || LAST_STATUS=$?
    ! grep -qF "$SECRET" <<< "$LAST_OUTPUT" || fail 'a value of the env file is in the output'
    [ "$(guest_state)" = "$GUEST_BEFORE" ] || fail "a file of the guest stack changed: $(guest_state)"
}

deploy() {
    pack "${1:-$BOX/commit}" > "$BOX/upload"
    run_script
}

says() { grep -qF -- "$1" <<< "$LAST_OUTPUT" || fail "the output does not say: $1"; }
called() { grep -qF -- "$1" "$BOX/calls.log"; }
expect_success() { [ "$LAST_STATUS" -eq 0 ] || fail 'the run is red'; }
expect_red() { [ "$LAST_STATUS" -ne 0 ] || fail 'the run is green'; }
expect_death() { [ "$LAST_STATUS" -eq 137 ] || fail 'the script did not die where the case wants it'; }

# Our own files on the box, without the guest's, the env file and the state of the script.
our_live_files() {
    (cd "$BOX/opt" && find . -path ./.deploy -prune -o -type f ! -name .env ! -path "./$GUEST_DASHBOARD" ! -path "./$GUEST_RULES" -print | sort)
}

# The box runs exactly the files of a commit, and no work is left behind.
expect_box_runs() {
    local commit="$1" files file kept
    files="$(cd "$commit" && find . -type f | sort)"
    [ "$files" = "$(our_live_files)" ] || fail "the files on the box are not the files of the commit: $(our_live_files)"
    while IFS= read -r file; do
        cmp -s "$commit/$file" "$BOX/opt/$file" || fail "$file on the box is not the one of the commit"
        cmp -s "$commit/$file" "$BOX/running/$file" || fail "the stack does not run the $file of the commit"
        if [ -x "$commit/$file" ]; then
            [ -x "$BOX/opt/$file" ] || fail "$file lost its execute bit"
        else
            [ ! -x "$BOX/opt/$file" ] || fail "$file got an execute bit"
        fi
    done <<< "$files"
    [ ! -e "$BOX/opt/.deploy/changing.tar" ] || fail 'the mark of an unfinished change is still there'
    [ ! -e "$BOX/opt/.deploy/grafana-data.tar" ] || fail "the copy of Grafana's data is still there"
    kept="$(tar --quoting-style=literal -tf "$BOX/opt/.deploy/good.tar" | sed -e '/\/$/d' -e 's|^\./||' -e 's|^|./|' | sort)"
    [ "$kept" = "$files" ] || fail "the copy of the good files holds other files: $kept"
}

expect_grafana_data() {
    [ "$(paste -sd ' ' - < "$BOX/volume/rules")" = "$1" ] || fail "Grafana's data holds other rules: $(cat "$BOX/volume/rules")"
    [ "$(cat "$BOX/volume/silences")" = 'a silence' ] || fail "Grafana's data is lost"
}

# A run that ended red, with the first commit running again. Usage: expect_rolled_back <a line of its output>
expect_rolled_back() {
    expect_red
    says "$1"
    says 'result: rolled back, the old monitoring runs again'
    expect_box_runs "$BOX/first-commit"
    expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
}

remember_files() { BOX_FILES="$(cd "$BOX/opt" && find . -path ./.deploy -prune -o -type f -exec cksum {} + | sort)"; }

expect_refused() {
    local before="$BOX_FILES"
    expect_red
    says '::error::Monitoring: '
    says "$1"
    says 'result: refused, this run changed nothing on the box'
    ! grep -qE '^docker (compose .* (down|up)( |$)|run .*-C /data)' "$BOX/calls.log" || fail 'a refused run touched the stack'
    remember_files
    [ "$BOX_FILES" = "$before" ] || fail 'a refused run changed a file'
}

# ── the normal ways ──────────────────────────────────────────────────────────────────────────────
CASE='no difference'
for role in backend agent; do
    new_box "$role"
    for run in first second; do
        deploy
        expect_success
        says 'result: nothing to do, the monitoring was not restarted'
        ! called docker || fail "the $run run called docker"
    done
done
pass 'the first run and the one after it restart nothing, on both kinds of box'

CASE='a change'
new_box backend
deploy
echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
sed 's/13\.0@sha256:f/13.1@sha256:9/' "$BOX/first-commit/compose.observability.yaml" > "$BOX/commit/compose.observability.yaml"
rm -r "$BOX/commit/grafana/dashboards"
mkdir "$BOX/commit/report"
echo 'numbers' > "$BOX/commit/report/day.sh"
chmod 755 "$BOX/commit/report/day.sh"
deploy
expect_success
says 'result: deployed, every part of the monitoring is ready'
[ "$(grep -E '^(changed|removed): ' <<< "$LAST_OUTPUT")" = 'changed: compose.observability.yaml
removed: grafana/dashboards/lotro/services.json
changed: loki/loki.yaml
changed: report/day.sh' ] || fail 'the list of files is wrong'
expect_box_runs "$BOX/commit"
[ ! -e "$BOX/opt/grafana/dashboards/lotro" ] || fail 'the folder of the removed file stays'
for part in alloy loki prometheus tempo grafana; do
    called "http://$part.address:" || fail "nobody asked whether $part is ready"
done
! called 'ps --all --quiet preflight' || fail 'the one-shot preflight was asked whether it is ready'
pass 'a changed config, a changed image, a new script and a removed file reach the box'

CASE='only the execute bit changed'
for mode in 644 755; do
    chmod "$mode" "$BOX/commit/report/day.sh"
    deploy
    says 'changed: report/day.sh'
    expect_box_runs "$BOX/commit"
done
pass 'is a change, in both directions'

CASE='an upload with one file fewer than the last one'
rm -r "$BOX/commit/report"
deploy
says 'removed: report/day.sh'
expect_box_runs "$BOX/commit"
[ ! -e "$BOX/opt/report" ] || fail 'the empty folder stays'
pass 'a file that came with an earlier deploy leaves the box'

CASE='the agent box'
new_box agent
echo 'ship agent 2' > "$BOX/commit/alloy/ship.agent.alloy"
deploy
expect_success
expect_box_runs "$BOX/commit"
called 'http://alloy.address:' || fail 'nobody asked whether Alloy is ready'
! called 'http://loki.address:' || fail 'a part that this box does not run was asked'
! called '-C /data' || fail 'the box has no Grafana, but its data was copied'
pass 'checks only Alloy and copies no data'

CASE='a change by hand on the box'
new_box backend
deploy
echo 'loki: by hand' > "$BOX/opt/loki/loki.yaml"
deploy
says 'changed: loki/loki.yaml'
expect_box_runs "$BOX/commit"
pass 'the next deploy takes it back'

CASE='a file that somebody deleted by hand and that the commit drops too'
new_box backend
deploy
rm "$BOX/opt/grafana/dashboards/lotro/services.json" "$BOX/commit/grafana/dashboards/lotro/services.json"
deploy
says 'removed: grafana/dashboards/lotro/services.json'
expect_box_runs "$BOX/commit"
pass 'leaves the copy of the good files too'

CASE='a file that somebody deleted by hand'
new_box backend
deploy
rm "$BOX/opt/loki/loki.yaml"
remember_files
STUB_CONFIG_ERROR='required variable OBS_NEW is missing a value' deploy
expect_refused 'OBS_NEW'
deploy
expect_success
expect_box_runs "$BOX/commit"
! grep -qF 'An earlier deploy did not finish' <<< "$LAST_OUTPUT" || fail 'the run blames a deploy that ended well'
pass 'comes back, and does not count as a deploy that died'

CASE='a file name with letters outside ASCII'
new_box backend
deploy
name='grafana/dashboards/lotro/usługi i "cytaty".json'
for content in 1 2; do
    echo "$content" > "$BOX/commit/$name"
    deploy
    says "changed: $name"
    expect_box_runs "$BOX/commit"
done
rm "$BOX/commit/$name"
deploy
says "removed: $name"
expect_box_runs "$BOX/commit"
# On its first run a box already has the file.
new_box backend
echo 'old' | tee "$BOX/opt/$name" > "$BOX/first-commit/$name"
echo 'tempo: CRASH' | tee "$BOX/commit/tempo/tempo.yaml" > /dev/null
echo 'new' > "$BOX/commit/$name"
deploy
expect_rolled_back 'this did not work: tempo.'
pass 'reaches the box, changes there and leaves it'

CASE='a file name that starts with a dash'
# On its first run a box already has the file, and tar would read the name as an option.
new_box backend
echo 'old' | tee "$BOX/opt/-notes.md" > "$BOX/first-commit/-notes.md"
echo 'new' > "$BOX/commit/-notes.md"
echo 'tempo: CRASH' > "$BOX/commit/tempo/tempo.yaml"
deploy
expect_rolled_back 'this did not work: tempo.'
pass 'is in the copy of the good files'

CASE='no difference, and a file name that starts with a dash'
new_box backend
echo 'notes' | tee "$BOX/opt/-notes.md" > "$BOX/commit/-notes.md"
deploy
expect_success
says 'result: nothing to do, the monitoring was not restarted'
pass 'restarts nothing'

CASE='a folder whose name starts with a dash'
new_box backend
deploy
mkdir -p "$BOX/commit/-notes/old"
echo 'notes' > "$BOX/commit/-notes/old/day.md"
# This one is empty, and it stands where a new file goes.
mkdir "$BOX/opt/-rules.yml"
echo 'rules' > "$BOX/commit/-rules.yml"
deploy
expect_success
expect_box_runs "$BOX/commit"
deploy "$BOX/first-commit"
expect_success
expect_box_runs "$BOX/first-commit"
[ ! -e "$BOX/opt/-notes" ] || fail 'the empty folder stays'
pass 'comes with its file and leaves with it'

CASE='a file that becomes a folder'
new_box backend
deploy
rm "$BOX/commit/prometheus/prometheus.yml"
mkdir "$BOX/commit/prometheus/prometheus.yml"
echo 'prometheus: 2' > "$BOX/commit/prometheus/prometheus.yml/main.yml"
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
says 'removed: prometheus/prometheus.yml'
deploy
expect_success
expect_box_runs "$BOX/commit"
deploy "$BOX/first-commit"
expect_success
expect_box_runs "$BOX/first-commit"
pass 'is deployed, also after a run that died, and so is the way back'

CASE='a folder that docker left where our new file goes'
# Somebody ran `up` by hand with a compose file that mounts this file, and the file was not there yet.
new_box backend
deploy
mkdir "$BOX/opt/prometheus/rules.yml"
chmod 555 "$BOX/opt/prometheus/rules.yml"
echo 'rules' > "$BOX/commit/prometheus/rules.yml"
deploy
expect_success
expect_box_runs "$BOX/commit"
! grep -qF 'cmp:' <<< "$LAST_OUTPUT" || fail 'a good run prints an error of cmp'
# With something in it, the folder is not one that docker left.
mkdir "$BOX/opt/prometheus/more.yml"
echo 'by hand' > "$BOX/opt/prometheus/more.yml/notes"
cp -r "$BOX/commit" "$BOX/next-commit"
echo 'more' > "$BOX/next-commit/prometheus/more.yml"
deploy "$BOX/next-commit"
expect_red
says 'this did not work: the copy of the files to'
says 'result: rolled back, the old monitoring runs again'
[ "$(cat "$BOX/opt/prometheus/more.yml/notes")" = 'by hand' ] || fail 'the run deleted a file that is not ours'
grep -qF 'prometheus/more.yml' "$BOX/opt/.deploy/errors.log" || fail 'the errors on the box do not name the folder'
pass 'makes room for the file, and a folder with something in it stays'

CASE='a user whose new files are private'
new_box backend
mkdir "$BOX/commit/report"
echo 'numbers' > "$BOX/commit/report/day.sh"
pack "$BOX/commit" > "$BOX/upload"
before_umask="$(umask)"
umask 077
run_script
umask "$before_umask"
expect_success
[ "$(stat -c '%a' "$BOX/opt/report")" = 755 ] || fail 'the parts cannot read the new folder'
pass 'still gives the parts a folder that they can read'

CASE='an upload from a checkout with private files'
new_box backend
mkdir "$BOX/commit/report"
echo 'numbers' > "$BOX/commit/report/day.sh"
chmod 700 "$BOX/commit/report" "$BOX/commit/report/day.sh"
echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
chmod 600 "$BOX/commit/loki/loki.yaml"
deploy
expect_success
[ "$(stat -c '%a' "$BOX/opt/report" "$BOX/opt/report/day.sh" "$BOX/opt/loki/loki.yaml" | paste -sd ' ' -)" = '755 755 644' ] \
    || fail 'the parts cannot read the files'
pass 'gives the parts files that they can read'

CASE='a copy by hand that nobody started'
# The files are the new ones, but the stack still runs the old ones.
new_box backend
deploy
echo 'loki: 2' | tee "$BOX/opt/loki/loki.yaml" > "$BOX/commit/loki/loki.yaml"
deploy
says 'changed: loki/loki.yaml'
expect_box_runs "$BOX/commit"
pass 'counts as a change, so the stack restarts'

CASE='the first run on a box that is behind'
new_box backend
echo 'loki: old' | tee "$BOX/opt/loki/loki.yaml" > "$BOX/first-commit/loki/loki.yaml"
echo 'tempo: CRASH' > "$BOX/commit/tempo/tempo.yaml"
deploy
expect_rolled_back 'this did not work: tempo.'
pass 'a rollback brings back what was live before it'

# ── a part that does not work ────────────────────────────────────────────────────────────────────
CASE='a part that crashes'
new_box backend
echo 'loki: CRASH' > "$BOX/commit/loki/loki.yaml"
echo 'x' > "$BOX/commit/loki/extra.yaml"
echo 'rules: new' > "$BOX/commit/grafana/provisioning/alerting/new-alerts.yaml"
LIMIT=60 deploy
expect_rolled_back 'this did not work: loki.'
[ "$(grep -c 'http://alloy.address:' "$BOX/calls.log")" -eq 2 ] || fail 'the run waited for a part that had crashed'
grep -qF 'stub: the log of the parts' "$BOX/opt/.deploy/errors.log" || fail 'the logs of the failed stack are not on the box'
log_line="$(grep -n ' logs ' "$BOX/calls.log" | cut -d: -f1 || true)"
last_down_line="$(grep -n ' down ' "$BOX/calls.log" | tail -1 | cut -d: -f1 || true)"
[ -n "$log_line" ] && [ "$log_line" -lt "${last_down_line:-0}" ] || fail 'the containers are deleted before their logs are saved'
pass 'the part is named at once, and the old files, rules and stack come back'

CASE='the errors after a revert'
deploy "$BOX/first-commit"
says 'result: nothing to do, the monitoring was not restarted'
grep -qF 'stub: the log of the parts' "$BOX/opt/.deploy/errors.log" || fail 'the run with nothing to do deleted the reason of the failure'
pass 'stay on the box'

CASE='a part that takes the connection and never answers'
new_box backend
echo 'loki: HANGS' > "$BOX/commit/loki/loki.yaml"
started=$SECONDS
deploy
expect_rolled_back 'this did not work: loki.'
[ $((SECONDS - started)) -lt 15 ] || fail 'one question held the run past its limit'
pass 'cannot hold the run past its limit'

CASE='a stored registry login'
new_box backend
echo 'loki: CRASH' > "$BOX/commit/loki/loki.yaml"
DOCKER_CONFIG="$BOX/login" DOCKER_AUTH_CONFIG=marker deploy
expect_rolled_back 'this did not work: loki.'
! grep -vxF 'config=/nonexistent auth=' "$BOX/docker-logins.log" > "$BOX/logins" || fail "a docker call could read the login: $(cat "$BOX/logins")"
pass 'reaches no docker call'

CASE='a part that never gets ready'
new_box backend
echo 'tempo: NEVER_READY' > "$BOX/commit/tempo/tempo.yaml"
echo 'rules: NEVER_READY' > "$BOX/commit/grafana/provisioning/alerting/fleet-alerts.yaml"
deploy
expect_rolled_back 'this did not work: tempo grafana.'
pass 'the run stops at the limit and names each part'

CASE='a part that is ready after a while'
new_box backend
echo 'tempo: READY_LATER' > "$BOX/commit/tempo/tempo.yaml"
LIMIT=60 deploy
expect_success
expect_box_runs "$BOX/commit"
pass 'the run waits for it'

CASE='a start that stops half-way'
new_box backend
echo 'tempo: NOT_CREATED' > "$BOX/commit/tempo/tempo.yaml"
deploy
expect_rolled_back 'this did not work: obs-tempo.'
pass 'the container that could not be created is named'

CASE='a start that fails without a name'
new_box backend
echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
STUB_UP_FAIL='something else' deploy
expect_red
says 'this did not work: tempo.'
pass 'the part that does not run is named'

CASE='a rollback that does not work either'
says 'it is DOWN. The old files do not start either: tempo.'
says 'result: DOWN, the old monitoring does not start either'
deploy
expect_success
expect_box_runs "$BOX/commit"
expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
pass 'says so, and the next deploy repairs the box'

CASE='a start that fails while every part runs'
new_box backend
echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
STUB_UP_FAIL='something else' STUB_TEMPO_STATE=running deploy
expect_red
says 'this did not work: docker compose up.'
pass 'the command is named'

CASE="no copy of Grafana's data"
new_box backend
echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
STUB_DATA_FAIL=1 deploy
expect_rolled_back "this did not work: the copy of Grafana's data"
[ "$(grep -c ' up -d' "$BOX/calls.log")" -eq 1 ] || fail 'the new files were started without the copy'
[ ! -e "$BOX/opt/.deploy/grafana-data.tar.new" ] || fail 'half a copy stays, and after a full disk it holds the last free space'
pass 'the new files are never started'

CASE='a step of the change that fails'
# The call that fails, then the reason in the output. Every other call works.
while IFS='|' read -r at reason; do
    new_box backend
    echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
    STUB_FAIL_AT="$at" deploy
    expect_rolled_back "this did not work: $reason"
done << 'STEPS'
docker compose --project-directory .deploy/new * down *|docker compose down.
mv -f -- .deploy/new/loki/loki.yaml loki/loki.yaml|the copy of the files to
sync .deploy/changing.tar|the deploy script.
STEPS
pass 'is named, and the old files come back'

CASE='the logs of the failed stack cannot be saved'
for at in 'docker compose * logs *' 'cat .deploy/last.log'; do
    new_box backend
    echo 'loki: CRASH' > "$BOX/commit/loki/loki.yaml"
    STUB_FAIL_AT="$at" deploy
    expect_rolled_back 'this did not work: loki.'
done
pass 'the old files come back all the same'

CASE='a step that fails in the rollback'
# The first two calls fail on the way to the new files already.
while IFS='|' read -r at reason; do
    new_box backend
    echo 'tempo: CRASH' > "$BOX/commit/tempo/tempo.yaml"
    echo 'x' > "$BOX/commit/loki/extra.yaml"
    STUB_FAIL_AT="$at" deploy
    expect_red
    says "it is DOWN. The old files do not start either: $reason"
    says 'result: DOWN, the old monitoring does not start either'
    deploy "$BOX/first-commit"
    expect_success
    expect_box_runs "$BOX/first-commit"
    expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
done << 'STEPS'
docker volume ls *|the copy of Grafana's data
docker compose * config --services|the check of the parts.
rm -f -- loki/extra.yaml|the copy of the files to
STEPS
pass 'never counts as a rollback that worked, and the next deploy repairs the box'

CASE='the agent box and an Alloy that crashes'
new_box agent
echo 'CRASH' > "$BOX/commit/alloy/config.alloy"
deploy
expect_rolled_back 'this did not work: alloy.'
pass 'rolls back too'

# Sends a signal to the script while `up` runs for the first time. Usage: deploy_with_signal <name>
deploy_with_signal() {
    new_box backend
    echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
    cp -r "$STUBS" "$BOX/stubs"
    {
        head -1 "$STUBS/docker"
        printf 'signal=%s\n' "$1"
        # SC2016: the stub expands these.
        # shellcheck disable=SC2016
        echo 'if [[ "$*" == *" up -d" && ! -e "$BOX/sent" ]]; then touch "$BOX/sent"; kill -"$signal" "$(cat "$BOX/pid")"; fi'
        tail -n +2 "$STUBS/docker"
    } > "$BOX/stubs/docker"
    STUBS="$BOX/stubs" deploy
    [ -e "$BOX/sent" ] || fail "the case never sent SIG$1"
}

signals='TERM INT'
# A shell that ignores SIGINT (a background job of a script) passes that on, and no script below it
# can trap the signal any more.
[ "$(trap -p INT)" != "trap -- '' SIGINT" ] || signals='TERM'
for signal in $signals; do
    CASE="a run that gets SIG$signal"
    deploy_with_signal "$signal"
    expect_rolled_back 'this did not work: something stopped this run.'
    pass 'puts the old files back and ends red'
done

for signal in $signals; do
    CASE="a SIG$signal in the rollback"
    new_box backend
    echo 'loki: CRASH' > "$BOX/commit/loki/loki.yaml"
    cp -r "$STUBS" "$BOX/stubs"
    {
        head -1 "$STUBS/docker"
        printf 'signal=%s\n' "$signal"
        # SC2016: the stub expands these.
        # shellcheck disable=SC2016
        echo 'if [[ "$*" == *".deploy/good/"*" down "* ]]; then touch "$BOX/sent"; kill -"$signal" "$(cat "$BOX/pid")"; fi'
        tail -n +2 "$STUBS/docker"
    } > "$BOX/stubs/docker"
    STUBS="$BOX/stubs" deploy
    [ -e "$BOX/sent" ] || fail 'the case never sent the signal'
    expect_rolled_back 'this did not work: loki.'
    pass 'does not stop it half-way'
done

CASE='a run that gets SIGHUP'
deploy_with_signal HUP
expect_success
expect_box_runs "$BOX/commit"
pass 'ends the change as if nothing happened'

for signal in $signals; do
    CASE="a run that gets SIG$signal while the new files become the good ones"
    new_box backend
    echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
    cp -r "$STUBS" "$BOX/stubs"
    cat > "$BOX/stubs/mv" << STUB
#!/usr/bin/env bash
. "\${0%/*}/record"
[ "\$*" != '-f .deploy/changing.tar .deploy/good.tar' ] || kill -$signal "\$(cat "\$BOX/pid")"
exec mv "\$@"
STUB
    STUBS="$BOX/stubs" deploy
    expect_success
    says 'result: deployed, every part of the monitoring is ready'
    expect_box_runs "$BOX/commit"
    pass 'ends green, because the new files run'
done

# ── refusals: nothing on the box changes ─────────────────────────────────────────────────────────
# A box and a commit with a change in it. Usage: new_change [agent]
new_change() {
    new_box "${1:-backend}"
    echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
    remember_files
}

CASE='a missing setting'
new_change
STUB_CONFIG_ERROR="error while interpolating services.alloy: required variable OBS_NEW is missing a value: not $SECRET" deploy
expect_refused "a setting is missing in $BOX/opt/.env: OBS_NEW"
pass 'is named, and nothing changes'

CASE='a setting that only the old files need'
# Somebody renamed it in the env file before the merge. The new files are fine, but no rollback could work.
new_change
STUB_OLD_CONFIG_ERROR='required variable OBS_OLD is missing a value' deploy
expect_refused 'Put the old setting back until this deploy is green: OBS_OLD'
STUB_OLD_CONFIG_ERROR="invalid hostPort: $SECRET" deploy
expect_refused "until this deploy is green: see $BOX/opt/.deploy/errors.log on the box"
pass 'is named before the stack goes down'

CASE='a value that compose cannot read'
new_change
STUB_CONFIG_ERROR="invalid hostPort: $SECRET" deploy
expect_refused 'compose cannot read the new compose file'
grep -qF 'invalid hostPort' "$BOX/opt/.deploy/errors.log" || fail 'the error is not on the box'
pass 'the error stays on the box'

CASE='the errors of the run before'
new_change
STUB_CONFIG_ERROR='the first error' deploy
expect_refused 'compose cannot read the new compose file'
STUB_CONFIG_ERROR='the second error' deploy
expect_refused 'compose cannot read the new compose file'
grep -qF 'the second error' "$BOX/opt/.deploy/errors.log" || fail 'the error of this run is not on the box'
! grep -qF 'the first error' "$BOX/opt/.deploy/errors.log" || fail 'the error of the run before looks like one of this run'
pass 'are gone when a run fails in another way'

CASE='a setting that preflight refuses'
new_change agent
STUB_PREFLIGHT_ERROR='preflight: OBS_PUSH_USER must be set on an agent-only box' deploy
expect_refused 'is missing or wrong: OBS_PUSH_USER'
STUB_PREFLIGHT_ERROR="preflight: OBS_ALLOY_OOM_SCORE_ADJ is '$SECRET', but a BACKEND box needs a NEGATIVE value" deploy
expect_refused 'is missing or wrong: OBS_ALLOY_OOM_SCORE_ADJ'
STUB_PREFLIGHT_ERROR='exec format error' deploy
expect_refused "is missing or wrong: see $BOX/opt/.deploy/errors.log on the box"
pass 'is named without its value'

CASE='a step before the change that breaks without a message of its own'
for at in 'docker compose * config' 'sync .deploy/incoming.tar'; do
    new_change
    STUB_FAIL_AT="$at" deploy
    expect_refused 'the deploy script stopped before it changed anything'
done
pass 'the run says where the errors are'

CASE='no network'
new_change
STUB_NETWORK=another deploy
expect_refused 'the network that OBS_NETWORK in'
pass 'stops before the stack goes down'

CASE='no image'
new_change
STUB_PULL_FAIL=1 deploy
expect_refused 'the images could not be pulled'
pass 'stops before the stack goes down'

CASE='a registry that does not answer'
new_change
STUB_PULL_SECONDS=10 PULL_LIMIT_SECONDS=1 deploy
expect_refused 'the images could not be pulled'
pass 'stops the run at the limit'

CASE='an Alloy file that Alloy does not accept'
for file in config.alloy ship.agent.alloy ship.backend.alloy; do
    for role in backend agent; do
        new_change "$role"
        echo 'INVALID' > "$BOX/commit/alloy/$file"
        deploy
        case "$file" in
            config.alloy) expect_refused 'Alloy does not accept config.alloy together with ship.' ;;
            *) expect_refused "Alloy does not accept config.alloy together with $file" ;;
        esac
    done
done
pass 'stops the deploy on both kinds of box, also when only the other kind loads it'

CASE='a mounted file that the commit does not have'
# Moved away, while the compose file still mounts the old path.
new_change
mv "$BOX/commit/loki/loki.yaml" "$BOX/commit/loki/renamed.yaml"
deploy
expect_refused 'the compose file mounts loki/loki.yaml, and the commit has no such file'
# New in the compose file, and forgotten. The commit after it brings the file.
new_change
sed 's|^      - ./prometheus/prometheus.yml:.*|&\n      - ./prometheus/rules.yml:/etc/prometheus/rules.yml:ro|' \
    "$BOX/first-commit/compose.observability.yaml" > "$BOX/commit/compose.observability.yaml"
deploy
expect_refused 'the compose file mounts prometheus/rules.yml, and the commit has no such file'
echo 'rules' > "$BOX/commit/prometheus/rules.yml"
deploy
expect_success
expect_box_runs "$BOX/commit"
pass 'is named before the stack goes down, and the next commit can bring it'

CASE='a wrong setting in the name of a mounted file'
# The real compose file mounts ship.${COMPOSE_PROFILES:-agent}.alloy, so a wrong value names no file.
new_change
sed 's|^      - ./loki/loki.yaml:.*|&\n      - ./alloy/ship.backnd.alloy:/etc/alloy/ship.alloy:ro|' \
    "$BOX/first-commit/compose.observability.yaml" > "$BOX/commit/compose.observability.yaml"
STUB_PREFLIGHT_ERROR="preflight: COMPOSE_PROFILES must be exactly 'backend' or empty, not '$SECRET' -- it picks the ship file" deploy
expect_refused 'is missing or wrong: COMPOSE_PROFILES'
pass 'is named as a setting, not as a file that the commit does not have'

CASE='a box without its env file'
new_change
mv "$BOX/opt/.env" "$BOX/env-elsewhere"
remember_files
deploy
expect_refused "$BOX/opt/.env is missing."
pass 'is refused'

CASE='a box without the folder'
new_change
TARGET="$BOX/no-such-folder" deploy
expect_red
says "there is no $BOX/no-such-folder on this box"
pass 'is refused'

CASE='a box that was never set up'
new_change
rm "$BOX/opt/compose.observability.yaml"
remember_files
deploy
expect_refused 'there is no monitoring in'
[ ! -e "$BOX/opt/.deploy/good.tar" ] || fail 'an unfinished set-up counts as good'
pass 'is refused, and nothing on it counts as good'

if [ "$(id -u)" -ne 0 ]; then # root writes everywhere
    CASE='an env file that the user cannot read'
    new_change
    chmod 000 "$BOX/opt/.env"
    deploy
    chmod 600 "$BOX/opt/.env"
    expect_refused "cannot read $BOX/opt/.env. Run the ensure_stack_directories leg"
    pass 'names the repair'

    CASE='a folder that the user cannot write to'
    new_change
    chmod 555 "$BOX/opt/loki"
    deploy
    expect_refused "cannot write to $BOX/opt/loki"
    chmod 755 "$BOX/opt/loki"
    pass 'is found before the first change'

    CASE='a live file that the user cannot read'
    new_change
    chmod 000 "$BOX/opt/tempo/tempo.yaml"
    deploy
    chmod 644 "$BOX/opt/tempo/tempo.yaml"
    expect_red
    says 'cannot read one of the files in'
    says 'result: refused, this run changed nothing on the box'
    [ ! -e "$BOX/opt/.deploy/good.tar" ] || fail 'a list without that file counts as good'
    pass 'stops the first run'

    CASE='a user who does not own the folder'
    TARGET=/ deploy
    expect_red
    says 'does not own /.'
    pass 'is refused'
fi

CASE='an upload that was cut'
new_change
# tar takes this one without an error. Only the compose file is missing.
tar -cf "$BOX/upload" -C "$BOX/commit" alloy loki
run_script
expect_refused 'the upload is not complete'
: > "$BOX/upload"
run_script
expect_refused 'the upload is not complete'
pack "$BOX/commit" > "$BOX/whole-upload"
head -c 3000 "$BOX/whole-upload" > "$BOX/upload"
run_script
expect_refused 'the upload is not complete'
# Inside the compose file: a part of it is there, so only the error of tar shows the cut.
compose_at="$(grep -abo 'name: obs' "$BOX/whole-upload" | cut -d: -f1)"
head -c $((compose_at + 40)) "$BOX/whole-upload" > "$BOX/upload"
run_script
expect_refused 'the upload is not complete'
pass 'deletes nothing'

CASE='an upload with files that belong to the box'
for name in .env .deploy/good.tar; do
    new_change
    mkdir -p "$BOX/commit/.deploy"
    echo 'from a checkout' > "$BOX/commit/$name"
    [ "$name" != .env ] || rmdir "$BOX/commit/.deploy"
    deploy
    expect_refused 'the upload holds a .env or a .deploy'
done
pass 'never replaces the settings of the box or the state of the script'

CASE='two deploys at once'
new_change
mkdir -p "$BOX/opt/.deploy"
exec 7> "$BOX/opt/.deploy/lock"
flock -n 7
deploy
expect_refused 'another deploy of the monitoring still runs on this box'
exec 7>&-
deploy
expect_success
pass 'the second one is refused'

CASE='a damaged copy of the good files'
for damage in empty text cut without-the-compose-file; do
    new_change
    mkdir -p "$BOX/opt/.deploy"
    case "$damage" in
        empty) : > "$BOX/opt/.deploy/good.tar" ;;
        text) echo 'not a tar' > "$BOX/opt/.deploy/good.tar" ;;
        cut) # after the compose file, so only the error of tar shows it
            tar -cf "$BOX/whole.tar" -C "$BOX/first-commit" compose.observability.yaml loki/loki.yaml
            loki_at="$(grep -abo 'loki: 1' "$BOX/whole.tar" | cut -d: -f1)"
            head -c $((loki_at + 3)) "$BOX/whole.tar" > "$BOX/opt/.deploy/good.tar"
            ;;
        *) tar -cf "$BOX/opt/.deploy/good.tar" -C "$BOX/commit" loki ;;
    esac
    deploy
    expect_refused 'good.tar, the copy of the last good files, is damaged'
done
rm "$BOX/opt/.deploy/good.tar"
deploy
expect_success
pass 'is refused with the way out, and that way works'

CASE="a damaged copy of Grafana's data"
new_change
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
: > "$BOX/opt/.deploy/grafana-data.tar"
deploy
expect_red
says "the copy of Grafana's data ($BOX/opt/.deploy/grafana-data.tar)"
expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
pass 'the data is never emptied for a copy that nobody can read'

CASE='a run that nobody listens to'
new_change
pack "$BOX/commit" > "$BOX/upload"
PATH="$STUBS:$PATH" OBS_DIR="$BOX/opt" HEALTH_LIMIT_SECONDS=0 HEALTH_RETRY_SECONDS=0 \
    bash "$SCRIPT" < "$BOX/upload" 2> /dev/null | true || true
expect_box_runs "$BOX/commit"
pass 'a cancelled CD job does not stop the change in the middle'

CASE='a run that fails and that nobody listens to'
new_change
echo 'loki: CRASH' > "$BOX/commit/loki/loki.yaml"
pack "$BOX/commit" > "$BOX/upload"
PATH="$STUBS:$PATH" OBS_DIR="$BOX/opt" HEALTH_LIMIT_SECONDS=0 HEALTH_RETRY_SECONDS=0 \
    bash "$SCRIPT" < "$BOX/upload" 2> /dev/null | true || true
expect_box_runs "$BOX/first-commit"
expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
pass 'a cancelled CD job does not stop the rollback either'

# ── a run that dies ──────────────────────────────────────────────────────────────────────────────
# The script is killed right before the command that matches. After it comes the same commit again, a
# commit that takes the change back, or a run that is refused. `crashes`: the commit holds a broken
# file, so the run dies in its rollback.
new_commit_for_a_death() {
    new_box backend
    deploy
    echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
    echo 'rules: new' > "$BOX/commit/grafana/provisioning/alerting/new-alerts.yaml"
    rm "$BOX/commit/grafana/dashboards/lotro/services.json"
    [ "$1" = works ] || echo 'tempo: CRASH' > "$BOX/commit/tempo/tempo.yaml"
}

death() {
    local kind="$1" at="$3"
    CASE="a death $2"

    new_commit_for_a_death "$kind"
    STUB_DIE_AT="$at" deploy
    expect_death
    deploy
    says 'An earlier deploy did not finish here, so this one starts the monitoring again.'
    if [ "$kind" = works ]; then
        expect_success
        expect_box_runs "$BOX/commit"
        expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml new-alerts.yaml'
    else
        expect_rolled_back 'this did not work: tempo.'
    fi

    new_commit_for_a_death "$kind"
    STUB_DIE_AT="$at" deploy
    expect_death
    deploy "$BOX/first-commit"
    expect_success
    expect_box_runs "$BOX/first-commit"
    expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'

    new_commit_for_a_death "$kind"
    STUB_DIE_AT="$at" deploy
    expect_death
    STUB_CONFIG_ERROR='required variable OBS_NEW is missing a value' deploy
    says 'OBS_NEW'
    ! grep -qF 'this run changed nothing' <<< "$LAST_OUTPUT" || fail 'the run says that it changed nothing'
    expect_rolled_back 'An earlier deploy did not finish here, so the old files go back.'

    pass 'the same commit, a revert and a refused run each repair the box'
}

# Two runs die, with two different commits. Usage: two_deaths <where the second one dies> reverting|refused
two_deaths() {
    CASE="a second death at '$1', then a $2 run"
    new_commit_for_a_death works
    STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
    expect_death
    write_commit "$BOX/other-commit"
    echo 'x' > "$BOX/other-commit/tempo/other.yaml"
    STUB_DIE_AT="$1" deploy "$BOX/other-commit"
    expect_death
    if [ "$2" = reverting ]; then
        deploy "$BOX/first-commit"
        expect_success
        says 'Grafana gets its data from before that deploy back.'
        expect_box_runs "$BOX/first-commit"
        expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
    else
        STUB_CONFIG_ERROR='required variable OBS_NEW is missing a value' deploy
        expect_rolled_back 'An earlier deploy did not finish here, so the old files go back.'
    fi
    pass 'no file of either commit stays'
}

# All of them at the same time: one after another they take most of this suite's time.
deaths=0
death_pids=()
in_background() {
    deaths=$((deaths + 1))
    (
        trap - EXIT
        box_group="death-$deaths"
        "$@"
    ) > "$TMP_ROOT/death-$deaths.log" 2>&1 &
    death_pids+=("$!")
}
for at in 'rm -f -- grafana/provisioning/alerting/new-alerts.yaml' 'sync .deploy/incoming.tar' 'docker compose -f compose.observability.yaml up*'; do
    in_background two_deaths "$at" reverting
    in_background two_deaths "$at" refused
done
while IFS='|' read -r kind where at; do
    in_background death "$kind" "$where" "$at"
done << 'DEATHS'
works|before the stack goes down|docker compose * down --remove-orphans
works|before the data is copied|docker run * tar -cf - -C /data .
works|with half a copy of the data|sync .deploy/grafana-data.tar.new
works|before the first file moves|mv -f -- .deploy/new/*
works|between two files|mv -f -- .deploy/new/loki/loki.yaml loki/loki.yaml
works|before the start|docker compose -f compose.observability.yaml up*
works|during the check|curl *tempo.address*
works|before the new files count as good|sync .deploy/changing.tar
crashes|in the rollback, before the stack goes down|docker compose --project-directory .deploy/good * down *
crashes|in the rollback, before the data goes back|docker run * -i *
crashes|in the rollback, between two files|mv -f -- .deploy/good/loki/loki.yaml loki/loki.yaml
crashes|at the end of the rollback|rm -f .deploy/changing.tar .deploy/grafana-data.tar
DEATHS
failed_deaths=0
for number in $(seq "$deaths"); do
    wait "${death_pids[$((number - 1))]}" || failed_deaths=$((failed_deaths + 1))
    cat "$TMP_ROOT/death-$number.log"
done
[ "$failed_deaths" -eq 0 ] || exit 1
cases=$((cases + deaths))

CASE='a death after the new files count as good'
# The script calls this rm also at its start, unless an earlier run died. So this case needs one.
new_commit_for_a_death works
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
STUB_DIE_AT='rm -f .deploy/grafana-data.tar' deploy
expect_death
[ -e "$BOX/opt/.deploy/grafana-data.tar" ] || fail 'the case does not leave the old copy behind'
deploy
says 'result: nothing to do, the monitoring was not restarted'
expect_box_runs "$BOX/commit"
pass 'the next run has nothing to do and deletes the old copy'

CASE='a cut upload after a run that died'
# The refusal comes before the script can put anything back, so it must not say that it did.
new_commit_for_a_death works
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
remember_files
: > "$BOX/upload"
run_script
expect_refused 'the upload is not complete'
deploy
expect_success
expect_box_runs "$BOX/commit"
pass 'changes nothing, and the next deploy still repairs the box'

CASE='a death before the change'
# Nothing marks the change yet, so nothing on the box may have changed.
new_commit_for_a_death works
remember_files
STUB_DIE_AT='sync .deploy/incoming.tar' deploy
expect_death
STUB_CONFIG_ERROR='required variable OBS_NEW is missing a value' deploy
expect_refused 'OBS_NEW'
deploy
expect_success
expect_box_runs "$BOX/commit"
pass 'leaves the files of the running stack alone'

CASE="a death before the copy of Grafana's data, then the same commit"
new_commit_for_a_death works
STUB_DIE_AT='docker run * tar -cf - -C /data .' deploy
expect_death
deploy
expect_success
says 'An earlier deploy did not finish here, so this one starts the monitoring again.'
! grep -qF 'Grafana gets its data' <<< "$LAST_OUTPUT" || fail 'the run says that it puts data back that nobody copied'
pass 'says nothing about old data of Grafana'

CASE='a file of a dead run that cannot be deleted'
# This run's list would replace the only one that names the file, and the file would stay for good.
new_commit_for_a_death works
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
STUB_FAIL_AT='rm -f -- grafana/provisioning/alerting/new-alerts.yaml' deploy "$BOX/first-commit"
expect_red
deploy "$BOX/first-commit"
expect_success
expect_box_runs "$BOX/first-commit"
expect_grafana_data 'fleet-alerts.yaml guest-alerts.yaml'
pass 'is not forgotten: the run is red, and the next one deletes the file'

CASE='a file that only a dead run added, and a commit without it'
# The file is on the box and in changing.tar. Neither good.tar nor the commit has it.
new_box backend
deploy
echo 'rules: new' > "$BOX/commit/grafana/provisioning/alerting/new-alerts.yaml"
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
deploy "$BOX/first-commit"
expect_success
says 'removed: grafana/provisioning/alerting/new-alerts.yaml'
expect_box_runs "$BOX/first-commit"
pass 'is in the list of the run that takes it away'

CASE='what the stubs cannot judge'
# The stubs answer the same whatever these arguments say, so the calls themselves are the check.
new_box backend
echo 'tempo: CRASH' > "$BOX/commit/tempo/tempo.yaml"
deploy
expect_rolled_back 'this did not work: tempo.'
called 'curl -fs -o /dev/null ' || fail 'without -f, a part that answers 503 counts as ready'
called "docker volume ls --quiet --filter name=^obs_grafana-data\$" || fail 'the filter does not name exactly one volume, so the data may not be copied'
called ' alpine:3@sha256:e tar -cf - -C /data .' || fail 'the data is copied with another image than the one of the compose file'
called ' --log-driver none -v obs_grafana-data:/data:ro ' || fail 'docker writes the whole copy into a log on the same disk'
called ' alpine:3@sha256:e sh -ec find /data -mindepth 1 -delete; tar -xpf - -C /data' || fail 'the data of the new version stays next to the old data'
called ' grafana/alloy:v1@sha256:a validate /etc/alloy' || fail 'the Alloy files are checked with another image than the one of the compose file'
pass 'the calls carry the right arguments'

CASE='half a copy that a dead run left'
new_commit_for_a_death works
STUB_DIE_AT='sync .deploy/grafana-data.tar.new' deploy
expect_death
STUB_CONFIG_ERROR='required variable OBS_NEW is missing a value' deploy
expect_rolled_back 'An earlier deploy did not finish here, so the old files go back.'
[ ! -e "$BOX/opt/.deploy/grafana-data.tar.new" ] || fail 'it stays on the disk'
pass 'goes with the next run'

CASE='the files that go before the stack stops'
# The first run dies with its files on the box. The second one dies right before its own mark.
new_commit_for_a_death works
echo 'x' > "$BOX/commit/loki/extra.yaml"
STUB_DIE_AT='docker compose -f compose.observability.yaml up*' deploy
expect_death
write_commit "$BOX/other-commit"
cp "$BOX/commit/grafana/provisioning/alerting/new-alerts.yaml" "$BOX/other-commit/grafana/provisioning/alerting/"
rm "$BOX/other-commit/grafana/provisioning/alerting/fleet-alerts.yaml"
STUB_DIE_AT='sync .deploy/incoming.tar' deploy "$BOX/other-commit"
expect_death
rm "$BOX/commit/loki/extra.yaml"
[ "$(our_live_files)" = "$(cd "$BOX/commit" && find . -type f | sort)" ] \
    || fail "only the file that neither the new nor the old commit has may go: $(our_live_files)"
pass 'are only the ones that neither the new nor the old commit has'

# ── the real files ───────────────────────────────────────────────────────────────────────────────
CASE='the real files'
new_box backend
deploy
rm -r "$BOX/commit"
cp -r "$REAL_FILES" "$BOX/commit"
cp "$REAL_COMPOSE" "$BOX/commit/"
deploy
expect_success
expect_box_runs "$BOX/commit"
[ -z "$(find "$REAL_FILES" -type l)" ] || fail 'a symbolic link never reaches the box, and every deploy would restart the stack because of it'
real_services="$(sed -nE '/^services:/,/^networks:/s/^  ([a-z][a-z0-9_-]*):$/\1/p' "$REAL_COMPOSE")"
[ "$(wc -l <<< "$real_services")" -ge 6 ] || fail 'the services of the real compose file cannot be read'
for service in $real_services; do
    [ "$service" = preflight ] || called "http://$service.address:" \
        || fail "the script does not ask $service whether it is ready (ready_address)"
done
pass 'the script checks every part of the real stack'

CASE='the mounts of the real parts'
# A box refuses a mounted file that is not there. The pull request should be red before that.
mounts="$(sed -nE -e 's/^ *- \.\/([^:]+):.*/\1/p' -e 's/^ *source: \.\/(.*)$/\1/p' "$REAL_COMPOSE")"
[ "$(wc -l <<< "$mounts")" -ge 7 ] || fail "the mounts of the real compose file cannot be read: $mounts"
while IFS= read -r mount; do
    for role in backend agent; do
        # shellcheck disable=SC2016 # the text of the compose file
        path="${mount//'${COMPOSE_PROFILES:-agent}'/$role}"
        [ -e "$REAL_FILES/$path" ] || fail "compose.observability.yaml mounts $path, and .docker/observability has no such file"
    done
done <<< "$mounts"
pass 'every mounted file is in the repo'

CASE="the volume of the real Grafana"
# The script copies the data by the name of the volume. Without such a volume it copies nothing.
project="$(sed -n 's/^name: //p' "$REAL_COMPOSE")"
grep -qx '  grafana-data:' "$REAL_COMPOSE" || fail 'the real compose file has no volume grafana-data'
called "-v ${project}_grafana-data:/data:ro" || fail "the script does not copy the volume ${project}_grafana-data"
pass 'is the one that the script copies'

CASE='the ports of the real parts'
# The stub of curl answers on every port, so the real config has to say where each part listens. A
# wrong port here would roll every deploy back. Only Grafana's port is read from its published one, and
# Loki and Prometheus publish theirs too, so that line looks only at Grafana's own part of the file.
while read -r service port; do
    [ -n "$port" ] || fail "the port of $service cannot be read from the real files"
    called "http://$service.address:$port/" || fail "the script does not ask $service on port $port (ready_address)"
done << PORTS
alloy $(sed -nE 's/^ *- --server\.http\.listen-addr=.*:([0-9]+)$/\1/p' "$REAL_COMPOSE")
prometheus $(sed -nE 's/^ *- --web\.listen-address=.*:([0-9]+)$/\1/p' "$REAL_COMPOSE")
grafana $(sed -nE '/^  grafana:$/,/^ {0,2}[a-z]/s/^ *- "127\.0\.0\.1:.*:([0-9]+)"$/\1/p' "$REAL_COMPOSE")
loki $(sed -nE 's/^ *http_listen_port: ([0-9]+)$/\1/p' "$REAL_FILES/loki/loki.yaml")
tempo $(sed -nE 's/^ *http_listen_port: ([0-9]+)$/\1/p' "$REAL_FILES/tempo/tempo.yaml")
PORTS
pass 'the script asks each part on the port it listens on'

CASE='the networks of the real parts'
# The script asks a part under the one address it has. A part on two networks would have two.
networks="$(awk '
    /^  [a-z]/ { service = $1 }
    /^    networks:$/ { inside = 1; next }
    inside && /^      - / { print service, $2; next }
    { inside = 0 }
' "$REAL_COMPOSE")"
[ "$(wc -l <<< "$networks")" -eq $(($(wc -l <<< "$real_services") - 1)) ] || fail "not every part has one network: $networks"
! grep -vq ' obs$' <<< "$networks" || fail "a part is on another network than obs: $networks"
pass 'every part is on obs and on nothing else'

CASE='the images that the script reads as text'
for image in 'alpine' 'grafana\/alloy'; do
    lines="$(sed -n "s/^ *image: \($image:[^ ]*\)\$/\1/p" "$REAL_COMPOSE")"
    [ -n "$lines" ] && [ "$(wc -l <<< "$lines")" -eq 1 ] || fail "the real compose file needs exactly one image line for $image"
done
pass 'the real compose file has one line for each'

CASE='the real dashboards'
dashboards=0
while IFS= read -r dashboard; do
    dashboards=$((dashboards + 1))
    jq empty "$dashboard" 2> /dev/null \
        || fail "${dashboard#"$REPO_ROOT/"} is not valid JSON. Grafana starts without it and says nothing, so no check on the box finds this"
done < <(find "$REAL_FILES" -name '*.json')
[ "$dashboards" -gt 0 ] || fail 'there is no dashboard to check'
pass 'each one is valid JSON'

# ── the step in deploy.yml ───────────────────────────────────────────────────────────────────────
# The real step, run against a local folder: `ssh box <command>` runs the command here.
step="$(awk '
    /^      - name: / { in_step = ($0 == "      - name: Deploy the monitoring"); in_run = 0; next }
    in_step && /^        run: \|$/ { in_run = 1; next }
    in_step && in_run { sub(/^          /, ""); print }
' "$WORKFLOW")"
cat > "$STUBS/ssh" << 'STUB'
#!/usr/bin/env bash
[ "$1" = box ] || exit 255
shift
exec bash -c "$*"
STUB
cat > "$STUBS/scp" << 'STUB'
#!/usr/bin/env bash
exec cp "$1" "${2#box:}"
STUB
chmod +x "$STUBS/ssh" "$STUBS/scp"

# A runner's checkout of $BOX/commit.
new_checkout() {
    new_box backend
    mkdir -p "$BOX/checkout/.docker" "$BOX/checkout/scripts/hetzner"
    cp "$SCRIPT" "$BOX/checkout/scripts/hetzner/"
    update_checkout
}
update_checkout() {
    rm -rf "$BOX/checkout/.docker/observability"
    cp -r "$BOX/commit" "$BOX/checkout/.docker/observability"
    mv "$BOX/checkout/.docker/observability/compose.observability.yaml" "$BOX/checkout/"
}
run_step() {
    : > "$BOX/calls.log"
    : > "$BOX/summary.md"
    LAST_STATUS=0
    LAST_OUTPUT="$(cd "$BOX/checkout" && PATH="$STUBS:$PATH" OBS_DIR="$BOX/opt" ENVIRONMENT=staging \
        GITHUB_STEP_SUMMARY="$BOX/summary.md" HEALTH_LIMIT_SECONDS=0 HEALTH_RETRY_SECONDS=0 bash -c "$step" 2>&1)" || LAST_STATUS=$?
    ! grep -qF "$SECRET" "$BOX/summary.md" - <<< "$LAST_OUTPUT" || fail 'a value of the env file is in the log or the summary'
    [ "$(guest_state)" = "$GUEST_BEFORE" ] || fail 'a file of the guest stack changed'
}
summary_has() { grep -qF -- "$1" "$BOX/summary.md" || fail "the summary does not say \"$1\": $(cat "$BOX/summary.md")"; }

CASE='the step in CD'
new_checkout
[ -n "$step" ] || fail 'deploy.yml has no step "Deploy the monitoring" with a run block'
run_step
expect_success
summary_has '### Monitoring on staging'
summary_has '- **nothing to do, the monitoring was not restarted**'
pass 'without a difference, the summary says that there was nothing to do'
# The script takes the compose file as the proof that the upload is complete.
[ "$(tar -tf "$BOX/opt/.deploy/incoming.tar" | tail -1)" = compose.observability.yaml ] \
    || fail 'the compose file is not the last one in the upload, so a cut upload can pass as a complete one'
pass 'the upload ends with the compose file'

echo 'loki: 2' > "$BOX/commit/loki/loki.yaml"
rm "$BOX/commit/grafana/dashboards/lotro/services.json"
update_checkout
run_step
expect_success
expect_box_runs "$BOX/commit"
# shellcheck disable=SC2016 # the backquotes are Markdown
summary_has '- changed `loki/loki.yaml`'
# shellcheck disable=SC2016
summary_has '- removed `grafana/dashboards/lotro/services.json`'
summary_has '- **deployed, every part of the monitoring is ready**'
[ "$(stat -c '%a' "$BOX/opt/.deploy")" = 700 ] \
    || fail 'other users can read the folder with the errors'
pass 'after a change, the summary lists the files'

cp -r "$BOX/commit" "$BOX/good-commit"
echo 'loki: CRASH' > "$BOX/commit/loki/loki.yaml"
update_checkout
run_step
expect_red
expect_box_runs "$BOX/good-commit"
summary_has '- ❌ Monitoring: this did not work: loki.'
summary_has '- **rolled back, the old monitoring runs again'
pass 'after a failure, the step is red and the summary names the part'

CASE='the step without a place for its summary'
# The summary is only a report, so a good deploy stays green without it.
new_checkout
for summary in none "$BOX/no-such-folder/summary.md"; do
    LAST_STATUS=0
    LAST_OUTPUT="$(
        cd "$BOX/checkout"
        unset GITHUB_STEP_SUMMARY
        [ "$summary" = none ] || export GITHUB_STEP_SUMMARY="$summary"
        PATH="$STUBS:$PATH" OBS_DIR="$BOX/opt" ENVIRONMENT=staging bash -c "$step" 2>&1
    )" || LAST_STATUS=$?
    expect_success
    says 'result: nothing to do, the monitoring was not restarted'
done
pass 'the step stays green'

CASE='the step and a script that dies'
new_checkout
echo 'exit 137' > "$BOX/checkout/scripts/hetzner/deploy-observability.sh"
run_step
expect_red
summary_has '- ❌ The step ended without a result.'
pass 'the summary says that there is no result'

CASE='the step and a copy of the script that fails'
new_checkout
rm "$BOX/checkout/scripts/hetzner/deploy-observability.sh"
run_step
expect_red
summary_has '### Monitoring on staging'
summary_has '- ❌ The step ended without a result.'
pass 'the summary still has the part about the monitoring'

if [ "$(id -u)" -ne 0 ]; then # root writes everywhere
    CASE='the step and a folder of another owner'
    new_checkout
    chmod 555 "$BOX/opt"
    run_step
    chmod 755 "$BOX/opt"
    expect_red
    says 'ensure_stack_directories'
    summary_has '- ❌ Monitoring: the deploy user cannot write to'
    pass 'names the repair, in the summary too'
fi

CASE='the place of the step'
line_of() { grep -n "^      - name: $1\$" "$WORKFLOW" | cut -d: -f1 || true; }
rollback_line="$(line_of 'Roll back to the previous tag on failure')"
step_line="$(line_of 'Deploy the monitoring')"
[ -n "$rollback_line" ] && [ "$step_line" -gt "$rollback_line" ] || fail 'a monitoring that does not start would roll the app back'
keys="$(sed -n "$step_line,\$p" "$WORKFLOW" | grep -E '^        [a-z-]+:' || true)"
[ "$keys" = '        run: |' ] || fail "the step has a condition, or another step follows it: $keys"
[ "$(grep -cE '^    environment:' "$WORKFLOW")" -eq 1 ] || fail 'a second job on the environment asks for a second approval'
pass 'the last one, below the rollback of the app, with no condition, in the one job that is approved'

printf '\n%d assertions passed.\n' "$cases"
