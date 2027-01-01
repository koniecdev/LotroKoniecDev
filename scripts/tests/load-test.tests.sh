#!/usr/bin/env bash
# Test suite for scripts/load-test/run.sh (#716): the numbers it writes, when it stops, and that it
# removes its stack.
#
# A real run takes Docker and about an hour, and its numbers decide about version 1.0. So each case runs
# the real run.sh in a small folder, where a stub `docker` plays the stack. No container starts here. The
# copy of run.sh has other values for three constants: two kernel paths and the limit of the rebuild.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).
set -euo pipefail
export LC_ALL=C

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"

if [ "$(uname)" != Linux ]; then
    printf 'i not Linux: skipped the tests of load-test/run.sh, which runs on Linux only.\n'
    exit 0
fi
unset LOAD_TEST_SERVER_CPUS LOAD_TEST_CROWD_CPUS LOAD_TEST_SECONDS_BETWEEN_APPROVALS FILE_HASH

TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT
REAL_SLEEP="$(command -v sleep)"
REAL_DATE="$(command -v date)"
export REAL_SLEEP REAL_DATE

cases=0
CASE=''
STUB=''
REPO=''
RESULTS=''
LAST_OUTPUT=''
LAST_STATUS=0
SAMPLER_LEFT=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- run.sh output (exit %s) ---\n%s\n' "$LAST_STATUS" "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- The stubs ------------------------------------------------------------------------------------
#   $STUB/calls.log         every docker call
#   $STUB/broken            what goes wrong, one name per line
#   $STUB/networks          what `docker network inspect` prints
#   $STUB/file_bytes        the size of the translation file, and sent_bytes the size of one download
#   $STUB/players-<result>  the result line of that crowd, when it is not "everybody is good"
#   $STUB/over              run.sh ended, so a sampler that it left must stop
#   $STUB/go-on-<call>      a call that waits for the test may go on
#   $STUB/cpu/              the cores: CPU n and CPU n + 6 are one
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/docker" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
printf '%s\n' "$*" >> "$STUB/calls.log"
now="$(date +%s.%N)"

broken() {
    grep -qxF -- "$1" "$STUB/broken"
}
stop_when_broken() {
    ! broken "$1" || exit 1
}
# api_line <seconds after now> <text>: a line in the log of the translation API.
api_line() {
    printf '%s %s\n' "$(date -u -d "@$((${now%.*} + $1)).${now#*.}" +%Y-%m-%dT%H:%M:%S.%NZ)" "$2" >> "$STUB/api.log"
}
# container_uses <id> <MB> <CPU time in microseconds>. The second API has its folder where Docker puts it
# with systemd, the others where it puts them without.
container_uses() {
    local folder="$STUB/cgroup/docker/$1"
    ! broken "cgroup-$1" || return 0
    [ "$1" != second-api ] || folder="$STUB/cgroup/system.slice/docker-$1.scope"
    mkdir -p "$folder"
    printf 'usage_usec %s\n' "$3" > "$folder/new" && mv "$folder/new" "$folder/cpu.stat"
    printf 'anon %s000000\nfile 999\n' "$2" > "$folder/new" && mv "$folder/new" "$folder/memory.stat"
}
# Waits until the last sample fits, so no case depends on how fast this computer is.
wait_for_a_sample() {
    local _
    for _ in $(seq 200); do
        if tail -n 1 "$LOAD_TEST_RESULTS/samples.txt" | awk "$1"' { fits = 1 } END { exit !fits }'; then
            return
        fi
        "$REAL_SLEEP" 0.05
    done
    echo 'stub docker: the sampler wrote no such sample' >&2
    exit 98
}

# wait_for_the_test <call>: the call is there, and waits until the test says more.
wait_for_the_test() {
    local _
    for _ in $(seq 400); do
        [ ! -e "$STUB/go-on-$1" ] || return 0
        "$REAL_SLEEP" 0.05
    done
}

case "$1 ${2:-}" in
    'network ls') echo the-network; exit ;;
    'network inspect')
        case "$*" in
            *lotro-load_default*) ! broken open-network && echo true || echo false ;;
            *) stop_when_broken networks; cat "$STUB/networks" ;;
        esac
        exit
        ;;
    'logs --timestamps') awk -v since="$4" '$1 >= since' "$STUB/api.log"; exit ;;
    'update '*) exit ;;
    'compose '*) shift ;;
    *) echo "stub docker: unknown call: $*" >&2; exit 99 ;;
esac
while [ "${1#-}" != "$1" ]; do
    shift 2
done

case "$*" in
    build) stop_when_broken build ;;
    'up '*' postgres rabbitmq') stop_when_broken database ;;
    'run '*' migrator') stop_when_broken migrations ;;
    'exec '*' rows='*) stop_when_broken seed ;;
    'up '*' auth-api') stop_when_broken sign-in-server ;;
    'exec '*' lotro_auth '*) broken admin || echo 1 ;;
    'up '*' tms-api frontend caddy')
        stop_when_broken apps
        echo first-api > "$STUB/id-tms-api"
        broken first-schedule || api_line 0 'Scheduled the start-up rebuild'
        stop_when_broken rebuild-ends-the-first-api
        container_uses first-api 50 9000000
        container_uses caddy 20 5000000
        broken first-file || api_line 0 'Precomputed translation file for pl'
        ;;
    'up '*' --force-recreate tms-api')
        # A new container takes the place of the first one. It holds 100 MB until the rebuild starts and
        # 300 MB after it. The file is there after 30 s, and the count of the catalog 12 s later.
        stop_when_broken recreate
        rm -r "$STUB/cgroup/docker/first-api"
        echo second-api > "$STUB/id-tms-api"
        container_uses second-api 100 1000000
        wait_for_a_sample '$2 == 100000000'
        "$REAL_SLEEP" 0.01
        # In the first tenth of a second, where the stub `date` prints %3N wrong.
        until now="$(date +%s.%N)"; [[ "${now#*.}" == 0* ]]; do
            "$REAL_SLEEP" 0.02
        done
        broken schedule || api_line 0 'Scheduled the start-up rebuild'
        wait_for_a_sample "\$1 > $now"
        container_uses second-api 300 4000000
        wait_for_a_sample '$2 == 300000000'
        if broken rebuild-ends-the-api; then
            touch "$STUB/api-ended"
        elif ! broken rebuild; then
            api_line 30 'Precomputed translation file for pl'
            broken count || api_line 42 '21000 catalog entries counted'
        fi
        ;;
    'restart '*)
        # The lines of the rebuild above are still in the future.
        : > "$STUB/api.log"
        broken restart || api_line 0 'Precomputed translation file for pl'
        broken restart || api_line 0 '21000 catalog entries counted'
        ;;
    'run '*' k6 run '*)
        ! broken k6-waits || wait_for_the_test k6
        for argument; do
            case "$argument" in
                RESULT=* | CROWD=* | CLIENTS=*) declare "$argument" ;;
            esac
        done
        # The API holds 100 MB, and 1 MB more for each client. The first download of a new file takes more
        # than the rebuild did.
        memory=$((100 + CLIENTS))
        [ "$RESULT" != first-download ] || memory=400
        container_uses "$(cat "$STUB/id-tms-api")" "$memory" 4000000
        wait_for_a_sample "\$2 == ${memory}000000"
        # Given back at once, or a sample at the start of the ladder can still hold it.
        if [ "$RESULT" = first-download ]; then
            # Not its idle value, so a test sees when idle is read too late.
            container_uses "$(cat "$STUB/id-tms-api")" 110 4000000
            wait_for_a_sample '$2 == 110000000'
        fi
        results="$LOAD_TEST_RESULTS/$RESULT"
        cat "$STUB/sent_bytes" > "$results.received"
        printf 'baseline1\t1\t9999999999\n' > "$results.parts.tsv"
        if broken "no-result-$RESULT"; then
            : > "$results.players.tsv"
        elif [ -f "$STUB/players-$RESULT" ]; then
            cat "$STUB/players-$RESULT" > "$results.players.tsv"
        else
            printf '%s\t%s\t%s\t0\t0\t1\t2\t3\t4\t5\t6\t7\t8\t9\t10\n' "$CROWD" "$CLIENTS" "$CLIENTS" > "$results.players.tsv"
        fi
        # k6 writes its results also when crowd.js stops the test.
        ! broken "stopped-$RESULT" || exit 108
        ;;
    'exec '*' sync') ;;
    'exec '*)
        case "$(cat)" in
            *octet_length*) cat "$STUB/file_bytes" ;;
            *ContentHash*) echo THE-HASH ;;
        esac
        ;;
    'ps -q --status running postgres') broken database-limit || echo postgres ;;
    'ps -q --status running tms-api')
        [ -e "$STUB/api-ended" ] || broken rebuild-ends-the-first-api || cat "$STUB/id-tms-api"
        ;;
    'ps -aq tms-api') cat "$STUB/id-tms-api" ;;
    # Docker may fail for a moment. The sampler must live on.
    'ps -aq frontend') exit 1 ;;
    'ps -aq '*) echo "$3" ;;
    'logs '*)
        ! broken logs-wait || wait_for_the_test logs
        stop_when_broken logs
        ;;
    'down '*) stop_when_broken down ;;
    *) echo "stub docker: unknown compose call: $*" >&2; exit 99 ;;
esac
STUB
cat > "$BIN/sleep" <<'STUB'
#!/usr/bin/env bash
# Only the sampler really waits, and the other pauses pass at once.
[ "$1" = 0.2 ] || exit 0
[ ! -e "$STUB/over" ] || exit 1
exec "$REAL_SLEEP" 0.05
STUB
cat > "$BIN/date" <<'STUB'
#!/usr/bin/env bash
# The date of Ubuntu 26.04 (uutils 0.10): for %3N it drops the zeros at the front of the nanoseconds first.
set -euo pipefail
arguments=("$@")
format="${arguments[-1]:-}"
[[ "$format" == *%3N* ]] || exec "$REAL_DATE" "$@"
unset 'arguments[-1]'
short=$((10#$("$REAL_DATE" "${arguments[@]}" +%N)))
exec "$REAL_DATE" "${arguments[@]}" "${format//%3N/${short:0:3}}"
STUB
printf '#!/usr/bin/env bash\necho 12\n' > "$BIN/nproc"
printf '#!/usr/bin/env bash\necho 0123456789\n' > "$BIN/openssl"
printf '#!/usr/bin/env bash\necho THE-PASSWORD-HASH\n' > "$BIN/python3"
chmod +x "$BIN"/*

for cpu in 0 1 2 3 4 5; do
    for thread in "$cpu" "$((cpu + 6))"; do
        mkdir -p "$TMP_ROOT/cpu/cpu$thread/topology"
        echo "$cpu,$((cpu + 6))" > "$TMP_ROOT/cpu/cpu$thread/topology/thread_siblings_list"
    done
done

# --- The cases' tools -----------------------------------------------------------------------------
# new_case <name> [what goes wrong]...
new_case() {
    CASE="$1"
    shift
    STUB="$TMP_ROOT/case-$cases/stub"
    REPO="$TMP_ROOT/case-$cases/repo"
    # The kit keeps its lock in this folder.
    export STUB XDG_RUNTIME_DIR="$STUB"
    mkdir -p "$STUB/cgroup" "$REPO/scripts/load-test"
    cp -r "$TMP_ROOT/cpu" "$STUB/cpu"
    : > "$STUB/calls.log"
    : > "$STUB/api.log"
    printf '%s\n' nothing "$@" > "$STUB/broken"
    printf 'bridge 172.17.0.0/16\nhost\n' > "$STUB/networks"
    # 120 bytes a row, and 27% of it when compressed.
    echo 7800000 > "$STUB/file_bytes"
    echo 2106000.5 > "$STUB/sent_bytes"

    sed -e "s#/sys/fs/cgroup/#$STUB/cgroup/#g" \
        -e "s#/sys/devices/system/cpu/#$STUB/cpu/#" \
        -e 's/^REBUILD_LIMIT_SECONDS=600$/REBUILD_LIMIT_SECONDS=3/' \
        "$SCRIPTS_DIR/load-test/run.sh" > "$REPO/scripts/load-test/run.sh"
    if grep -qF /sys/ "$REPO/scripts/load-test/run.sh" \
        || ! grep -qx 'REBUILD_LIMIT_SECONDS=3' "$REPO/scripts/load-test/run.sh"; then
        fail 'the constants of run.sh moved, so this test reads the wrong files'
    fi
    echo 'SELECT 1;' > "$REPO/scripts/load-test/seed.sql"
    printf 'POSTGRES_USER=postgres\nHEALTH_CHECK_KEY=\n' > "$REPO/.env.prod.example"
    printf '#!/usr/bin/env bash\necho HEALTH_CHECK_KEY=key\n' > "$REPO/scripts/gen-openiddict-keys.sh"
    printf '#!/usr/bin/env bash\necho certificates\n' > "$REPO/scripts/init-prod-https.sh"
    chmod +x "$REPO"/scripts/*.sh
    LAST_OUTPUT=''
    LAST_STATUS=0
}

# run_kit [NAME=value]... [size]: runs the kit, and sets LAST_STATUS, LAST_OUTPUT, RESULTS, SAMPLER_LEFT.
run_kit() {
    local settings=() samples size
    while [ "$#" -gt 0 ] && [ "${1%%=*}" != "$1" ]; do
        settings+=("$1")
        shift
    done
    LAST_STATUS=0
    env "PATH=$BIN:$PATH" "${settings[@]}" "$BASH" "$REPO/scripts/load-test/run.sh" "$@" \
        > "$STUB/output.log" 2>&1 < /dev/null || LAST_STATUS=$?
    LAST_OUTPUT="$(cat "$STUB/output.log")"
    RESULTS="$(find "$REPO/logs/load-test" -mindepth 1 -maxdepth 1 2>/dev/null || true)"

    # A sampler that still runs makes the file longer.
    samples="$RESULTS/samples.txt"
    SAMPLER_LEFT=0
    if [ -f "$samples" ]; then
        size="$(wc -c < "$samples")"
        sleep 0.4
        [ "$(wc -c < "$samples")" = "$size" ] || SAMPLER_LEFT=1
    fi
    : > "$STUB/over"
}

# run_functions <commands>: runs them with the functions of the kit alone, without its phases.
run_functions() {
    # shellcheck disable=SC2016 # sed gets these letters as they are
    sed '/^case "${1:-}" in$/,$d' "$REPO/scripts/load-test/run.sh" > "$STUB/functions.sh"
    LAST_STATUS=0
    LAST_OUTPUT="$(PATH="$BIN:$PATH" "$BASH" -c "source '$STUB/functions.sh'; RESULTS='$STUB'; $1" 2>&1)" || LAST_STATUS=$?
}

called() {
    grep -qF -- "$1" "$STUB/calls.log"
}

# wait_until_called <call>
wait_until_called() {
    local _
    for _ in $(seq 400); do
        ! called "$1" || return 0
        "$REAL_SLEEP" 0.05
    done
    fail "this call did not come: $1"
}

# in_order <call>...: each of these calls came, and each one after the one before.
in_order() {
    local call line last=0
    for call; do
        line="$(awk -v call="$call" -v last="$last" 'NR > last && index($0, call) && !found { found = NR } END { print found + 0 }' "$STUB/calls.log")"
        [ "$line" -gt 0 ] || fail "this call did not come, or came too early: $call"
        last="$line"
    done
}

says() {
    grep -qF -- "$1" <<< "$LAST_OUTPUT"
}

# has_numbers <file> <its lines, with spaces for the tabs>
has_numbers() {
    [ "$(tr '\t' ' ' < "$RESULTS/$1")" = "$2" ] || fail "$1 has other numbers: $(cat "$RESULTS/$1")"
}

# The first column of a result table, without its header.
steps_of() {
    tail -n +2 "$RESULTS/$1" | cut -f 1 | paste -sd ' ' -
}

# The stack and the file with its secrets are gone.
stack_is_gone() {
    called '--profile * down -v --rmi local' && [ ! -e "$REPO/.env.load-test" ]
}

# --- A whole run ----------------------------------------------------------------------------------
new_case 'a small run'
printf 'download\t100\t99\t0\t1\t1\t2\t3\t4\t5\t6\t7\t8\t9\t10\n' > "$STUB/players-download-100"
printf 'download\t200\t190\t7\t3\t1\t2\t3\t4\t5\t6\t7\t8\t9\t10\n' > "$STUB/players-download-200"
run_kit LOAD_TEST_SECONDS_BETWEEN_APPROVALS=30 small
[ "$LAST_STATUS" -eq 0 ] || fail 'bad downloads are a result, so the run must end with 0'
says 'All phases ran' || fail 'it must reach its last line'
has_numbers rebuild.tsv 'rebuild_s 30.0
catalog_counted_after_s 12.0
idle_api_mb 100.0
idle_both_mb 120.0
rebuild_peak_api_mb 300.0
rebuild_peak_both_mb 320.0
rebuild_api_cpu_s 3.00
peak_with_first_download_api_mb 400.0
peak_with_first_download_both_mb 420.0
first_download_first_answer_ms 2'
pass 'writes the time and the memory of the rebuild, also in a new container'
has_numbers settings.tsv 'size small
server_cpus 0,6
crowd_cpus 1,10,11,2,3,4,5,7,8,9
seconds_between_approvals 30'
pass 'writes down its settings'
in_order 'RESULT=check' 'update --cpus 0.25 --memory 1g --memory-swap 1g postgres' '--force-recreate tms-api' \
    'CROWD=download' 'restart --no-deps tms-api caddy' 'CROWD=unchanged' 'restart --no-deps tms-api caddy' 'CROWD=mix'
pass "gives the database production's size first, and starts the API again before each later phase"
# The API allows five calls a minute for each address, so no two crowds may share a player.
sed -n 's/.*CLIENTS=\([0-9]*\) -e FIRST_PLAYER=\([0-9]*\).*/\2 \1/p' "$STUB/calls.log" > "$STUB/players"
[ "$(wc -l < "$STUB/players")" -eq 12 ] || fail 'this run has 12 crowds'
awk '$1 < next_player { exit 1 } { next_player = $1 + $2 + 1 }' "$STUB/players" || fail 'two crowds share a player'
pass 'gives every crowd players of its own'
columns='good unclear bad first_min first_p50 first_p95 first_p99 first_max whole_min whole_p50 whole_p95 whole_p99 whole_max'
columns="$columns api_mb caddy_mb both_mb auth_mb site_mb broker_mb database_mb api_cpu_s caddy_cpu_s"
has_numbers ladder.tsv "clients $columns
25 25 0 0 1 2 3 4 5 6 7 8 9 10 125.0 20.0 145.0 0.0 0.0 0.0 0.0 0.00 0.00
50 50 0 0 1 2 3 4 5 6 7 8 9 10 150.0 20.0 170.0 0.0 0.0 0.0 0.0 0.00 0.00
100 99 0 1 1 2 3 4 5 6 7 8 9 10 200.0 20.0 220.0 0.0 0.0 0.0 0.0 0.00 0.00
200 190 7 3 1 2 3 4 5 6 7 8 9 10 300.0 20.0 320.0 0.0 0.0 0.0 0.0 0.00 0.00"
says 'Stopping here: 3 of 200 were bad' || fail 'it must say why it stopped'
[ "$(cut -d ' ' -f 6-13 "$RESULTS/samples.txt" | sort -u)" = '0 0 0 0 0 0 0 0' ] || fail 'a container that is away must be 0 in the samples'
pass 'writes each step, and stops after the first one with more than 1% bad'
called '-v rows=824000 -v approved=65000 -v waiting=300' || fail 'the seed must get 65,000 approved and 300 waiting rows'
[ "$(steps_of unchanged.tsv)" = '50 500 2000' ] || fail 'the players who have the file must come in three steps'
called '-e FILE_HASH=THE-HASH -e SECONDS_BETWEEN_APPROVALS=30 k6' || fail 'k6 must get the hash of the file and the pace from the setting'
grep -q "^baseline1$(printf '\t')50100.0" "$RESULTS/mix.containers.tsv" || fail 'the mix must write the memory of its parts'
pass 'runs the other phases with the right numbers'
stack_is_gone || fail 'the stack or the file with its secrets is still there'
[ "$SAMPLER_LEFT" -eq 0 ] || fail 'the sampler still runs after the kit ended'
pass 'removes the stack and stops its sampler'

new_case 'a full run' count
echo 98880000 > "$STUB/file_bytes"
echo 26697600 > "$STUB/sent_bytes"
run_kit FILE_HASH=from-the-shell full
[ "$LAST_STATUS" -eq 0 ] || fail 'the run must go on without the count of the catalog'
called '-e FILE_HASH= -e' || fail 'no value of the shell that starts the kit may reach k6'
grep -qxF "$(printf 'catalog_counted_after_s\t-1.0')" "$RESULTS/rebuild.tsv" || fail 'a count that never came must be -1'
called '-v rows=824000 -v approved=824000 -v waiting=0' || fail 'every row must be approved'
[ "$(steps_of ladder.tsv)" = '25 50 100 200 400 800 2000' ] || fail 'the ladder must have all its steps'
called '-e SECONDS_BETWEEN_APPROVALS=10 k6' || fail 'the pace must be 10 without the setting'
! called lotro_auth || fail 'without translators, no account may get a password'
[ ! -e "$RESULTS/unchanged.tsv" ] || fail 'a full run has no players who have the file'
! called 'CROWD=mix' || fail 'a full run has no mix'
pass 'runs the whole ladder and nothing after it'

# --- It stops instead of measuring something else -------------------------------------------------
new_case 'no size'
run_kit
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
[ ! -s "$STUB/calls.log" ] || fail 'nothing may start'
pass 'starts nothing'

new_case 'a stack in the way'
printf 'bridge 172.17.0.0/16\nlotro_default 10.60.0.0/24\n' > "$STUB/networks"
run_kit small
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says 'lotro_default 10.60.0.0/24' || fail 'it must show the network in the way'
! called compose || fail 'it must not touch a stack'
pass 'starts nothing'

# Each case: a setting that would only give wrong numbers.
while read -r setting; do
    new_case "$setting"
    run_kit "$setting" small
    [ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
    says 'load-test: ' || fail 'it must say what is wrong'
    [ ! -s "$STUB/calls.log" ] || fail 'nothing may start'
    pass 'is refused, and nothing starts'
done <<'CASES'
LOAD_TEST_SERVER_CPUS=0-1
LOAD_TEST_SERVER_CPUS=0,
LOAD_TEST_SERVER_CPUS=00,1
LOAD_TEST_SERVER_CPUS=0,01
LOAD_TEST_SERVER_CPUS=0,1,0
LOAD_TEST_CROWD_CPUS=2-3
LOAD_TEST_SECONDS_BETWEEN_APPROVALS=1m
LOAD_TEST_SECONDS_BETWEEN_APPROVALS=0
LOAD_TEST_SECONDS_BETWEEN_APPROVALS=-5
LOAD_TEST_SECONDS_BETWEEN_APPROVALS=7.5
LOAD_TEST_SECONDS_BETWEEN_APPROVALS=6
LOAD_TEST_SECONDS_BETWEEN_APPROVALS=10000
CASES

# Each case: the settings, and what the kit says. `comm` compares text, where 10 is before 9.
while IFS='|' read -r settings message; do
    new_case "CPUs '$settings'"
    read -ra words <<< "$settings"
    run_kit "${words[@]}" small
    [ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
    says "load-test: $message" || fail "it must say: $message"
    ! called compose || fail 'it must not touch a stack'
    pass 'are refused'
done <<'CASES'
LOAD_TEST_CROWD_CPUS=2,6|the server and the crowd must not share a core: server 0,6, crowd 2,6
LOAD_TEST_SERVER_CPUS=9,10 LOAD_TEST_CROWD_CPUS=2,10|the server and the crowd must not share a core: server 9,10, crowd 2,10
LOAD_TEST_SERVER_CPUS=0,1 LOAD_TEST_CROWD_CPUS=2,7|the server and the crowd must not share a core: server 0,1, crowd 2,7
LOAD_TEST_SERVER_CPUS=3|the server needs two CPUs, not '3'
LOAD_TEST_SERVER_CPUS=0,1,2|the server needs two CPUs, not '0,1,2'
LOAD_TEST_SERVER_CPUS=0,99|this computer has no CPU 99
CASES

new_case 'one thread per core'
echo 0 > "$STUB/cpu/cpu0/topology/thread_siblings_list"
run_kit small
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says "the server needs two CPUs, not '0'" || fail 'it must say why'
pass 'needs a setting'

new_case 'a server that takes every CPU'
printf '#!/usr/bin/env bash\necho 1\n' > "$STUB/nproc"
chmod +x "$STUB/nproc"
run_kit "PATH=$STUB:$BIN:$PATH" small
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says 'the server takes every CPU (0,6)' || fail 'it must say why'
! called compose || fail 'it must not touch a stack'
pass 'is refused'

new_case 'a second run at the same time'
exec 8> "$STUB/lotro-load-test.lock"
flock 8
run_kit small
exec 8>&-
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says 'load-test: another run is going on' || fail 'it must say why'
[ ! -s "$STUB/calls.log" ] || fail 'it must not touch the stack of the first run'
pass 'does not start'

new_case 'a network that goes away while the kit looks' networks
run_kit small
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says 'load-test: could not read the networks of Docker' || fail 'it must say why'
pass 'is named'

for pace in 7 9999; do
    new_case "a pace of $pace seconds" build
    run_kit "LOAD_TEST_SECONDS_BETWEEN_APPROVALS=$pace" small
    [ "$LAST_STATUS" -eq 1 ] || fail 'the run must start'
    pass 'is taken'
done

new_case 'another system'
printf '#!/usr/bin/env bash\necho Darwin\n' > "$STUB/uname"
chmod +x "$STUB/uname"
run_kit "PATH=$STUB:$BIN:$PATH" small
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says 'load-test: this runs on Linux only' || fail 'it must say why'
[ ! -s "$STUB/calls.log" ] || fail 'nothing may start'
pass 'is refused'

new_case 'a missing tool'
mkdir "$STUB/few-tools"
for tool in bash dirname uname docker openssl; do
    ln -s "$(PATH="$BIN:$PATH" command -v "$tool")" "$STUB/few-tools/$tool"
done
run_kit "PATH=$STUB/few-tools" small
[ "$LAST_STATUS" -eq 2 ] || fail 'it must end with 2'
says 'load-test: python3 is missing' || fail 'it must name the tool'
[ ! -s "$STUB/calls.log" ] || fail 'nothing may start'
pass 'is named, and nothing starts'

# Each case: the settings, then the CPUs that the server and the crowd must get.
while IFS='|' read -r settings server crowd; do
    new_case "CPUs '$settings'" build
    read -ra words <<< "$settings"
    run_kit "${words[@]}" small
    says "server CPUs $server, crowd CPUs $crowd" || fail "it must use $server for the server and $crowd for the crowd"
    pass "the server has $server, the crowd $crowd"
done <<'CASES'
|0,6|1,10,11,2,3,4,5,7,8,9
LOAD_TEST_SERVER_CPUS=0,1|0,1|10,11,2,3,4,5,8,9
LOAD_TEST_CROWD_CPUS=3|0,6|3
CASES

new_case 'threads that the kernel writes as a range' build
for cpu in 0 1; do
    echo 0-1 > "$STUB/cpu/cpu$cpu/topology/thread_siblings_list"
done
run_kit small
says 'server CPUs 0,1, crowd CPUs 10,11,2,3,4,5,6,7,8,9' || fail 'it must read 0-1 as two CPUs'
pass 'are two CPUs'

# Each case: what goes wrong, what the kit says, and the call that must not follow.
while IFS='|' read -r broken message never; do
    new_case "$broken" "$broken"
    run_kit small
    [ "$LAST_STATUS" -eq 1 ] || fail 'a phase that could not run must end with 1'
    says "load-test: $message" || fail "it must say: $message"
    ! called "$never" || fail "it must stop before: $never"
    stack_is_gone || fail 'the stack or the file with its secrets is still there'
    pass 'stops with 1, says why and removes the stack'
done <<'CASES'
build|the images did not build|postgres rabbitmq
database|they did not start|migrator
open-network|the network of the stack has a way out|migrator
migrations|the migrations failed|rows=
seed|the seed failed|auth-api
sign-in-server|it did not start|lotro_auth
admin|the admin account is not there|tms-api frontend caddy
apps|they did not start|k6 run
cgroup-first-api|no cgroup folder of tms-api|k6 run
cgroup-caddy|no cgroup folder of caddy|k6 run
stopped-check|the crowd 'check' did not run to its end (k6 exit 108)|octet_length
no-result-check|the crowd 'check' did not run to its end (k6 exit 0)|update --cpus
database-limit|the database did not survive its new limit|--force-recreate
recreate|it did not start again|RESULT=first-download
schedule|the translation API did not schedule a rebuild at its start|RESULT=first-download
restart|the translation API did not build the file after a restart|RESULT=warm-up
CASES

# Each case: the bytes of the file (99 and 141 a row), and of one download (19% and 41%).
while read -r file sent; do
    new_case "a file of $file bytes, sent as $sent"
    echo "$file" > "$STUB/file_bytes"
    echo "$sent" > "$STUB/sent_bytes"
    run_kit small
    [ "$LAST_STATUS" -eq 1 ] || fail 'a file that is not like the real one must end with 1'
    says 'the file is not like the real one' || fail 'it must say why'
    ! called '--force-recreate' || fail 'no number may come from that file'
    pass 'is refused, because it is not like the real one'
done <<'CASES'
6435000 1737450
9165000 2474550
7800000 1482000
7800000 3198000
CASES

# Each case: what goes wrong with a rebuild that was asked for, and the call that must not follow.
while IFS='|' read -r broken never; do
    new_case "$broken" "$broken"
    run_kit small
    [ "$LAST_STATUS" -eq 0 ] || fail 'a failed rebuild is a result, so the run must end with 0'
    has_numbers rebuild.tsv 'rebuild failed'
    ! called "$never" || fail 'without a file there is nothing to download'
    stack_is_gone || fail 'the stack or the file with its secrets is still there'
    pass 'is a failed rebuild, which ends the run'
done <<'CASES'
first-file|k6 run
rebuild-ends-the-first-api|k6 run
rebuild|RESULT=first-download
rebuild-ends-the-api|RESULT=first-download
CASES

for first in first- ''; do
    new_case "no ${first}rebuild was asked for" "${first}schedule" "${first}file" rebuild
    run_kit small
    [ "$LAST_STATUS" -eq 1 ] || fail 'without the rebuild the run has no result, so it must end with 1'
    says 'load-test: the translation API did not schedule a rebuild' || fail 'it must say why'
    [ ! -e "$RESULTS/rebuild.tsv" ] || fail 'a rebuild that never started did not fail'
    pass 'is no failed rebuild'
done

new_case 'a stack that does not go away' build logs down
run_kit small
called '--profile * down' || fail 'logs that cannot be saved must not stop the clean-up'
says 'load-test: the stack is not gone, see' || fail 'it must say that the stack is still there'
[ ! -e "$REPO/.env.load-test" ] || fail 'the file with the secrets must go anyway'
pass 'is named at the end'

# Each case: the first signal and the status that it gives. HUP is a closed terminal window. TERM stands for Ctrl-C,
# because run-script-checks.sh starts each test in the background, where bash ignores INT. The second signal comes
# while the kit removes the stack.
while read -r signal status; do
    new_case "a run that gets $signal, and then TERM" k6-waits logs-wait down
    LAST_STATUS=0
    PATH="$BIN:$PATH" "$BASH" "$REPO/scripts/load-test/run.sh" small > "$STUB/output.log" 2>&1 < /dev/null &
    kit=$!
    wait_until_called 'RESULT=check'
    kill "-$signal" "$kit"
    touch "$STUB/go-on-k6"
    wait_until_called 'logs --no-color'
    kill -TERM "$kit"
    touch "$STUB/go-on-logs"
    wait "$kit" || LAST_STATUS=$?
    LAST_OUTPUT="$(cat "$STUB/output.log")"
    : > "$STUB/over"
    [ "$LAST_STATUS" -eq "$status" ] || fail "it must end with $status"
    stack_is_gone || fail 'the stack or the file with its secrets is still there'
    says 'load-test: the stack is not gone, see' || fail 'the person must see that the stack is still there'
    pass 'cleans up, and says on the screen what is left'
done <<'CASES'
TERM 143
HUP 129
CASES

new_case 'a reader that is gone'
# `head` ends after the first line, as `tee` does on Ctrl-C.
{ PATH="$BIN:$PATH" "$BASH" "$REPO/scripts/load-test/run.sh" small 2>&1 < /dev/null || true; } | head -n 1 > "$STUB/output.log"
: > "$STUB/over"
stack_is_gone || fail 'the stack or the file with its secrets is still there'
pass 'does not stop the clean-up'

new_case "a sampler of the caller's shell" build
"$REAL_SLEEP" 30 &
other=$!
run_kit "SAMPLER_PID=$other" small
kill "$other" 2>/dev/null || fail 'the kit ended a process that it did not start'
wait "$other" 2>/dev/null || true
pass 'is left alone'

# --- Some functions alone -------------------------------------------------------------------------
new_case 'measure_between'
cat > "$STUB/samples.txt" <<'SAMPLES'
9 900000000 1 900000000 1 900000000 1 900000000 1 900000000 1 900000000 1
10 100000000 5000000 50000000 1000000 10000000 1 20000000 1 30000000 1 40000000 1
11 300000000 7000000 20000000 1100000 11000000 1 21000000 1 31000000 1 41000000 1
12 200000000 9500000 90000000 1250000 9000000 1 19000000 1 29000000 1 39000000 1
13 900000000 99000000 900000000 99000000 900000000 1 900000000 1 900000000 1 900000000 1
SAMPLES
run_functions 'measure_between 10 12'
[ "$LAST_OUTPUT" = "$(printf '300.0\t90.0\t320.0\t11.0\t21.0\t31.0\t41.0\t4.50\t0.25')" ] || fail 'wrong peaks'
pass 'takes the peak of each container and the CPU time between the two times'

new_case 'log_time'
echo first-api > "$STUB/id-tms-api"
cat > "$STUB/api.log" <<'LINES'
2027-01-01T00:00:00.071234567Z Precomputed translation file for pl
2027-01-01T00:00:09.500000000Z Precomputed translation file for pl
LINES
# shellcheck disable=SC2016 # the kit's own shell reads the variable
run_functions 'log_time "$BUILT_LINE" 2026-12-31T00:00:00.0Z'
[ "$LAST_OUTPUT" = 1798761600.071234567 ] || fail 'it must print the time of the first line, with its fraction'
pass 'gives the time of the first line, with its fraction'

new_case 'wait_for_the_file'
echo first-api > "$STUB/id-tms-api"
touch "$STUB/api-ended"
# shellcheck disable=SC2016 # the kit's own shell reads the variable
run_functions '
    sleep() { echo "a pause"; }
    wait_for_the_file 2026-12-31T00:00:00.0Z || echo "no file"'
[ "$LAST_OUTPUT" = 'no file' ] || fail 'an API that ended writes no file any more'
pass 'does not wait for an API that ended'

new_case 'wait_for_the_catalog'
# shellcheck disable=SC2016 # the kit's own shell reads the variables
run_functions '
    waits=0
    sleep() {
        waits=$((waits + 1))
        [ "$waits" -lt 3 ] || echo "2027-01-01T00:00:00.5Z 5 catalog entries counted" >> "$STUB/api.log"
    }
    echo first-api > "$STUB/id-tms-api"
    wait_for_the_catalog 2027-01-01T00:00:00.0Z
    echo "$waits waits"'
[ "$LAST_OUTPUT" = '3 waits' ] || fail 'it must wait until the count is there, and no longer'
pass 'waits for the count, and no longer'

new_case 'climb'
# A clock of its own: bash lets a script set EPOCHREALTIME once it was unset.
# shellcheck disable=SC2016 # the kit's own shell reads the variables
run_functions '
    unset EPOCHREALTIME
    EPOCHREALTIME=100
    say() { :; }
    crowd() {
        printf "%s\t%s\t%s\t0\t0\t1\t2\t3\t4\t5\t6\t7\t8\t9\t10\n" "$2" "$3" "$3" > "$RESULTS/$1.players.tsv"
        EPOCHREALTIME=$((EPOCHREALTIME + $3))
    }
    measure_between() { printf "%s-%s" "$1" "$2"; }
    climb steps.tsv download 25 50 100
    tail -n +2 "$RESULTS/steps.tsv" | cut -f 15 | paste -sd " " -'
[ "$LAST_OUTPUT" = '100-125 125-175 175-275' ] || fail 'each step must be measured from its own start'
pass 'measures each step from its own start'

printf '\nload-test.tests.sh: %s cases passed\n' "$cases"
