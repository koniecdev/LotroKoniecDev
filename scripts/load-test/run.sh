#!/usr/bin/env bash
#
# The load test of the day when every player downloads a new translation file (#716). It starts its own
# copy of the parity stack (compose.prod.yaml), fills it with made-up texts, sends a crowd of k6 clients
# at it, writes the numbers and removes everything again.
#
#   scripts/load-test/run.sh small   65,000 approved texts, a file of about 7 MB, with the translators
#   scripts/load-test/run.sh full    every text approved, a file of about 92 MB, without them
#
# NEVER point it at staging or production. The addresses are constants in crowd.js, and the network of
# the stack has no way out, so a mistake cannot reach them.
#
# The results land in logs/load-test/<date>-<size>/. README.md says what they mean.
#
# Settings (environment):
#   LOAD_TEST_SERVER_CPUS   the two CPUs that play the server, such as 0,1. Default: the two threads of
#                           CPU 0's core
#   LOAD_TEST_CROWD_CPUS    the CPUs of k6 and the database, default all the others
#   LOAD_TEST_SECONDS_BETWEEN_APPROVALS   how often the reviewer of the mix approves a text, default 10.
#                           At least 7, or the mix runs out of texts that wait for an approval
#
# Needs Docker, openssl, python3 and flock. Linux only, because it reads the memory and the CPU time of the
# containers from the cgroup files of the host. So it has no .ps1 twin.
#
# Exit: 0 = the run has its result, whatever the numbers say. A rebuild that never ends is a result too,
#       and ends the run; 1 = a phase could not run; 2 = a missing tool, a bad argument or setting, or a
#       stack in the way.
set -euo pipefail
# In a Polish locale, bash and awk write 0,5 instead of 0.5, and cannot read each other's numbers.
export LC_ALL=C

ROWS=824000
WAITING=300
PROJECT=lotro-load
SUBNET=10.60.0.0/24
ENV_FILE=.env.load-test
ADMIN_EMAIL=load-test@example.com
CONTAINERS=(tms-api caddy auth-api frontend rabbitmq postgres)
REBUILD_LIMIT_SECONDS=600
SHORTEST_PAUSE_BETWEEN_APPROVALS=7
BUILT_LINE='Precomputed translation file for'
SCHEDULED_LINE='Scheduled the start-up rebuild'
COUNTED_LINE='catalog entries counted'
LOCK_FILE="${XDG_RUNTIME_DIR:-/tmp}/lotro-load-test.lock"
CROWD_COLUMNS='clients good unclear bad first_min first_p50 first_p95 first_p99 first_max whole_min whole_p50 whole_p95 whole_p99 whole_max'
CONTAINER_COLUMNS='api_mb caddy_mb both_mb auth_mb site_mb broker_mb database_mb api_cpu_s caddy_cpu_s'

# Set here, so no value of the caller's shell takes their place.
SAMPLER_PID=''
FILE_HASH=''

stop_with() {
    echo "load-test: $2" >&2
    exit "$1"
}

say() {
    echo "[$(date +%H:%M:%S)] $*"
}

compose() {
    docker compose -p "$PROJECT" -f compose.prod.yaml -f scripts/load-test/compose.load-test.yaml \
        --env-file "$ENV_FILE" "$@"
}

# Also of a container that ended: its log still says what it did.
container_id() {
    compose ps -aq "$1"
}

in_database() {
    compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -qAt "$@"
}

clean_up() {
    local exit_code=$?
    # Nothing may stop the removal: no second Ctrl-C, no closed window, and no reader that is gone.
    trap '' INT TERM HUP PIPE
    set +e
    trap - EXIT
    exec 1>&3 2>&4
    [ -z "$SAMPLER_PID" ] || kill "$SAMPLER_PID" 2>/dev/null || true
    if [ -f "$ENV_FILE" ]; then
        say 'Removing the stack'
        compose logs --no-color --timestamps > "$RESULTS/containers.log" 2>&1 || true
        compose --profile '*' down -v --rmi local > "$RESULTS/down.log" 2>&1 \
            || echo "load-test: the stack is not gone, see $RESULTS/down.log" >&2
        rm -f "$ENV_FILE"
    fi
    say "Results: $RESULTS (exit $exit_code)"
    exit "$exit_code"
}

cgroup_folder() {
    local folder
    for folder in "/sys/fs/cgroup/system.slice/docker-$1.scope" "/sys/fs/cgroup/docker/$1"; do
        if [ -n "$1" ] && [ -d "$folder" ]; then
            echo "$folder"
            return
        fi
    done
    echo none
}

# One line every 0.2 s: the time, then the memory and the CPU time of each container. `anon` is the memory
# a process really holds, without the page cache.
sample_containers() {
    local -A folders=()
    local name id memory cpu line
    while :; do
        line=$EPOCHREALTIME
        for name in "${CONTAINERS[@]}"; do
            if [ ! -r "${folders[$name]:-none}/memory.stat" ]; then
                id=$(container_id "$name" 2>/dev/null) || id=''
                folders[$name]=$(cgroup_folder "$id")
            fi
            { read -r _ memory < "${folders[$name]}/memory.stat"; } 2>/dev/null || memory=0
            { read -r _ cpu < "${folders[$name]}/cpu.stat"; } 2>/dev/null || cpu=0
            line+=" $memory $cpu"
        done
        echo "$line"
        sleep 0.2
    done
}

# The peak memory in MB (the API, Caddy, the two together, then the other containers) and the CPU seconds
# of the API and of Caddy between two times.
measure_between() {
    awk -v from="$1" -v to="$2" '
        $1 < from || $1 > to { next }
        {
            if ($2 > api) api = $2
            if ($4 > caddy) caddy = $4
            if ($2 + $4 > both) both = $2 + $4
            if ($6 > auth) auth = $6
            if ($8 > site) site = $8
            if ($10 > broker) broker = $10
            if ($12 > database) database = $12
            if (!seen++) { api_start = $3; caddy_start = $5 }
            api_end = $3; caddy_end = $5
        }
        END {
            printf "%.1f\t%.1f\t%.1f\t%.1f\t%.1f\t%.1f\t%.1f\t%.2f\t%.2f\n",
                api / 1e6, caddy / 1e6, both / 1e6, auth / 1e6, site / 1e6, broker / 1e6, database / 1e6,
                (api_end - api_start) / 1e6, (caddy_end - caddy_start) / 1e6
        }' "$RESULTS/samples.txt"
}

# check_cpus <setting> <value>: a list Docker and this script read the same way.
check_cpus() {
    if ! [[ "$2" =~ ^(0|[1-9][0-9]*)(,(0|[1-9][0-9]*))*$ ]] || [ -n "$(tr , '\n' <<< "$2" | sort | uniq -d)" ]; then
        stop_with 2 "$1 must name each CPU once, with commas, such as 0,1 (not '$2')"
    fi
}

# cores_of <cpus>: every CPU of the cores that hold these CPUs, one on a line, in the order that comm needs. The
# kernel writes the two threads of a core as "0,6" or as "0-1".
cores_of() {
    local cpu
    for cpu in ${1//,/ }; do
        sed 's/[-,]/\n/g' "/sys/devices/system/cpu/cpu$cpu/topology/thread_siblings_list" 2>/dev/null \
            || stop_with 2 "this computer has no CPU $cpu"
    done | sort -u
}

# log_time <text> <since>: when the translation API wrote the first line with that text.
log_time() {
    local lines
    lines=$(docker logs --timestamps --since "$2" "$(container_id tms-api)" 2>&1 | grep -F -- "$1" || true)
    # Not %3N: the date of Ubuntu 26.04 (uutils) prints .071135853 as .711 then.
    [ -z "$lines" ] || date -d "${lines%% *}" +%s.%N
}

api_runs() {
    [ -n "$(compose ps -q --status running tms-api)" ]
}

# Waits for the line that says the file was built, which comes later than "healthy". An API that ended, such as
# one that took too much memory, will not write it any more.
wait_for_the_file() {
    local waited=0
    until [ -n "$(log_time "$BUILT_LINE" "$1")" ]; do
        if [ "$waited" -ge "$REBUILD_LIMIT_SECONDS" ] || ! api_runs; then
            return 1
        fi
        sleep 1
        waited=$((waited + 1))
    done
}

# end_without_a_file <since>: a rebuild that was asked for and gave no file is a result (README.md, rule 6).
# Without the "Scheduled" line nobody asked for one, so the missing file says nothing.
end_without_a_file() {
    [ -n "$(log_time "$SCHEDULED_LINE" "$1")" ] \
        || stop_with 1 'the translation API did not schedule a rebuild at its start'
    printf 'rebuild\tfailed\n' > "$RESULTS/rebuild.tsv"
    say 'No new file: the rebuild fails at this size'
    exit 0
}

# The count of the catalog follows each new file, so it belongs to the same work.
wait_for_the_catalog() {
    local _
    for _ in $(seq 60); do
        [ -z "$(log_time "$COUNTED_LINE" "$1")" ] || return 0
        sleep 1
    done
}

# crowd <name of the result> <what the crowd does> <clients>
crowd() {
    local status=0
    compose run --rm --no-deps -T \
        -e RESULT="$1" -e CROWD="$2" -e CLIENTS="$3" -e FIRST_PLAYER="$NEXT_PLAYER" \
        -e APPROVED_ROWS="$APPROVED" -e WAITING_ROWS="$WAITING" -e FILE_HASH="$FILE_HASH" \
        -e SECONDS_BETWEEN_APPROVALS="$SECONDS_BETWEEN_APPROVALS" \
        k6 run --quiet /load-test/crowd.js > "$RESULTS/$1.log" 2>&1 || status=$?
    NEXT_PLAYER=$((NEXT_PLAYER + $3 + 1))
    if [ "$status" -ne 0 ] || [ ! -s "$RESULTS/$1.players.tsv" ]; then
        tail -n 5 "$RESULTS/$1.log" >&2
        stop_with 1 "the crowd '$1' did not run to its end (k6 exit $status)"
    fi
    # The sampler needs a moment to see the last of the work.
    sleep 1
}

# The API keeps memory it does not need any more, for minutes. So each phase starts with a new process, or
# it would count the memory of the crowd before it.
start_the_server_again() {
    local since
    since=$(date -u +%Y-%m-%dT%H:%M:%S.%NZ)
    compose restart --no-deps tms-api caddy >> "$RESULTS/up.log" 2>&1
    wait_for_the_file "$since" || stop_with 1 'the translation API did not build the file after a restart'
    wait_for_the_catalog "$since"
    crowd "warm-up-$1" download 1
}

# climb <table> <what the crowd does> <clients>...
climb() {
    local table=$1 kind=$2 clients started_at line bad
    shift 2
    tr ' ' '\t' <<< "$CROWD_COLUMNS $CONTAINER_COLUMNS" > "$RESULTS/$table"
    for clients in "$@"; do
        say "$clients clients at once ($kind)"
        started_at=$EPOCHREALTIME
        crowd "$kind-$clients" "$kind" "$clients"
        line=$(cut -f 2- "$RESULTS/$kind-$clients.players.tsv")
        printf '%s\t%s\n' "$line" "$(measure_between "$started_at" "$EPOCHREALTIME")" >> "$RESULTS/$table"
        bad=$(cut -f 4 <<< "$line")
        if [ "$((bad * 100))" -gt "$clients" ]; then
            say "Stopping here: $bad of $clients were bad"
            return
        fi
        sleep 5
    done
}

case "${1:-}" in
    small) APPROVED=65000 ;;
    full) APPROVED=$ROWS ; WAITING=0 ;;
    *) stop_with 2 'say which size: run.sh small, or run.sh full' ;;
esac
[ "$(uname)" = Linux ] || stop_with 2 'this runs on Linux only'
for tool in docker openssl python3 flock; do
    command -v "$tool" > /dev/null || stop_with 2 "$tool is missing"
done

# A wrong setting would not stop the run, it would only give wrong numbers.
SECONDS_BETWEEN_APPROVALS="${LOAD_TEST_SECONDS_BETWEEN_APPROVALS:-10}"
if ! [[ "$SECONDS_BETWEEN_APPROVALS" =~ ^[1-9][0-9]{0,3}$ ]] \
    || [ "$SECONDS_BETWEEN_APPROVALS" -lt "$SHORTEST_PAUSE_BETWEEN_APPROVALS" ]; then
    stop_with 2 "LOAD_TEST_SECONDS_BETWEEN_APPROVALS must be a number from $SHORTEST_PAUSE_BETWEEN_APPROVALS to 9999, such as 10"
fi
check_cpus LOAD_TEST_SERVER_CPUS "${LOAD_TEST_SERVER_CPUS:-0}"
check_cpus LOAD_TEST_CROWD_CPUS "${LOAD_TEST_CROWD_CPUS:-0}"

cd -- "$(CDPATH='' cd -- "$(dirname "$0")/../.." && pwd)"

# Two runs would share one stack, and the first one to end would take it away from the other.
exec 9> "$LOCK_FILE"
flock -n 9 || stop_with 2 "another run is going on, it holds $LOCK_FILE"

# A stack that was only stopped keeps its network, and two networks cannot share the subnet.
NETWORKS=$(docker network ls -q | xargs docker network inspect \
    --format '{{.Name}}{{range .IPAM.Config}} {{.Subnet}}{{end}}') \
    || stop_with 2 'could not read the networks of Docker, try again'
if grep -F " $SUBNET" <<< "$NETWORKS"; then
    stop_with 2 "the Docker network above uses $SUBNET already, take its stack down first"
fi

LOAD_TEST_SERVER_CPUS="${LOAD_TEST_SERVER_CPUS:-$(cores_of 0 | paste -sd, -)}"
export LOAD_TEST_SERVER_CPUS
[[ "$LOAD_TEST_SERVER_CPUS" =~ ^[0-9]+,[0-9]+$ ]] \
    || stop_with 2 "the server needs two CPUs, not '$LOAD_TEST_SERVER_CPUS': name two in LOAD_TEST_SERVER_CPUS, such as 0,1"
# The other thread of a core takes its time from the server too, so the crowd gets none of them.
SERVER_CORES=$(cores_of "$LOAD_TEST_SERVER_CPUS")
OTHER_CPUS=$(comm -23 <(seq 0 "$(($(nproc --all) - 1))" | sort) - <<< "$SERVER_CORES" | paste -sd, -)
export LOAD_TEST_CROWD_CPUS="${LOAD_TEST_CROWD_CPUS:-$OTHER_CPUS}"
[ -n "$LOAD_TEST_CROWD_CPUS" ] || stop_with 2 "the server takes every CPU ($LOAD_TEST_SERVER_CPUS), so none is left for the crowd"
SHARED_CPUS=$(comm -12 <(tr , '\n' <<< "$LOAD_TEST_CROWD_CPUS" | sort) - <<< "$SERVER_CORES")
[ -z "$SHARED_CPUS" ] || stop_with 2 "the server and the crowd must not share a core: server $LOAD_TEST_SERVER_CPUS, crowd $LOAD_TEST_CROWD_CPUS"
LOAD_TEST_USER="$(id -u):$(id -g)"
export LOAD_TEST_USER
RESULTS="$PWD/logs/load-test/$(date +%Y-%m-%d-%H%M)-$1"
export LOAD_TEST_RESULTS="$RESULTS"
NEXT_PLAYER=0
mkdir -p "$RESULTS"
# Ctrl-C can come while a phase writes into its log, and the clean-up must still speak to the person.
exec 3>&1 4>&2
trap clean_up EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

say "Preparing: server CPUs $LOAD_TEST_SERVER_CPUS, crowd CPUs $LOAD_TEST_CROWD_CPUS"
printf 'size\t%s\nserver_cpus\t%s\ncrowd_cpus\t%s\nseconds_between_approvals\t%s\n' \
    "$1" "$LOAD_TEST_SERVER_CPUS" "$LOAD_TEST_CROWD_CPUS" "$SECONDS_BETWEEN_APPROVALS" > "$RESULTS/settings.tsv"
(
    umask 077
    # The empty lines go, because the generator writes the same names with a value.
    grep -vE '^(OpenIddict__(EncryptionKey__Key|SigningKey__RsaPrivateKeyXml|ApiClientSecret)|FRONTEND_CALLER_KEY|HEALTH_CHECK_KEY|FRONTEND_CLIENT_SECRET|AUTH_ADMIN_EMAIL)=' \
        .env.prod.example > "$ENV_FILE"
    scripts/gen-openiddict-keys.sh >> "$ENV_FILE"
    echo "AUTH_ADMIN_EMAIL=$ADMIN_EMAIL" >> "$ENV_FILE"
)
scripts/init-prod-https.sh > "$RESULTS/prepare.log"
say 'Building the images'
compose build > "$RESULTS/build.log" 2>&1 || stop_with 1 "the images did not build, see $RESULTS/build.log"

say 'Starting the database and the broker'
compose up -d --no-deps --wait postgres rabbitmq > "$RESULTS/up.log" 2>&1 \
    || stop_with 1 "they did not start, see $RESULTS/up.log"
# crowd.js knows only names of this stack. This is the second lock, for an edit that changes that.
[ "$(docker network inspect "${PROJECT}_default" --format '{{.Internal}}')" = true ] \
    || stop_with 1 'the network of the stack has a way out, so no crowd may start'
compose run --rm --no-deps -T migrator > "$RESULTS/migrator.log" 2>&1 \
    || stop_with 1 "the migrations failed, see $RESULTS/migrator.log"
say "Loading $ROWS rows, $APPROVED of them approved"
in_database -d lotro_translation -v rows="$ROWS" -v approved="$APPROVED" -v waiting="$WAITING" \
    < scripts/load-test/seed.sql > "$RESULTS/seed.log" 2>&1 || stop_with 1 "the seed failed, see $RESULTS/seed.log"

say 'Starting the sign-in server'
compose up -d --no-deps --wait auth-api >> "$RESULTS/up.log" 2>&1 \
    || stop_with 1 "it did not start, see $RESULTS/up.log"
if [ "$1" = small ]; then
    # Production creates the admin without a password (ADR-0056). This writes one in the format of ASP.NET
    # Identity, version 3.
    LOAD_TEST_ADMIN_PASSWORD=$(openssl rand -hex 20)
    export LOAD_TEST_ADMIN_PASSWORD
    PASSWORD_HASH=$(python3 -c '
import base64, hashlib, os, struct
salt = os.urandom(16)
password = os.environ["LOAD_TEST_ADMIN_PASSWORD"].encode()
key = hashlib.pbkdf2_hmac("sha512", password, salt, 100000, 32)
print(base64.b64encode(b"\x01" + struct.pack(">III", 2, 100000, 16) + salt + key).decode())')
    CHANGED=$(in_database -d lotro_auth -v hash="$PASSWORD_HASH" -v email="$ADMIN_EMAIL" <<'SQL'
UPDATE authsystem."Users" SET "PasswordHash" = :'hash' WHERE "Email" = :'email' RETURNING 1;
SQL
    )
    [ "$CHANGED" = 1 ] || stop_with 1 'the admin account is not there'
fi

say 'Starting the translation API, the website and Caddy'
STARTED_AT=$(date -u +%Y-%m-%dT%H:%M:%S.%NZ)
if ! compose up -d --no-deps --wait tms-api frontend caddy >> "$RESULTS/up.log" 2>&1; then
    # The rebuild begins together with the API, so it can be what ended it.
    if ! api_runs && [ -n "$(log_time "$SCHEDULED_LINE" "$STARTED_AT")" ]; then
        end_without_a_file "$STARTED_AT"
    fi
    stop_with 1 "they did not start, see $RESULTS/up.log"
fi
wait_for_the_file "$STARTED_AT" || end_without_a_file "$STARTED_AT"

# Without these folders every memory and CPU number would be 0, and the run would still look good.
for name in tms-api caddy; do
    [ "$(cgroup_folder "$(container_id "$name")")" != none ] \
        || stop_with 1 "no cgroup folder of $name, so nothing can measure its memory and its CPU time"
done
sample_containers > "$RESULTS/samples.txt" &
SAMPLER_PID=$!

crowd check download 1
FILE_BYTES=$(in_database -d lotro_translation <<< 'SELECT octet_length("Content") FROM translation."TranslationArtifacts";')
SENT_BYTES=$(cut -d . -f 1 < "$RESULTS/check.received")
BYTES_A_ROW=$((FILE_BYTES / APPROVED))
SENT_PERCENT=$((SENT_BYTES * 100 / FILE_BYTES))
say "The file: $FILE_BYTES bytes, $BYTES_A_ROW a row, sent as $SENT_BYTES ($SENT_PERCENT%)"
printf 'file_bytes\t%s\nsent_bytes\t%s\n' "$FILE_BYTES" "$SENT_BYTES" > "$RESULTS/file.tsv"
if [ "$BYTES_A_ROW" -lt 100 ] || [ "$BYTES_A_ROW" -gt 140 ] || [ "$SENT_PERCENT" -lt 20 ] || [ "$SENT_PERCENT" -gt 40 ]; then
    stop_with 1 'the file is not like the real one (100 to 140 bytes a row, 20 to 40% when compressed)'
fi

say "Giving the database the size of production's"
in_database -d lotro_translation <<< 'CHECKPOINT;'
# Without the sync, the new limit can kill the database: the pages of the load are not on the disk yet.
compose exec -T postgres sync
docker update --cpus 0.25 --memory 1g --memory-swap 1g "$(container_id postgres)" > /dev/null
sleep 2
[ -n "$(compose ps -q --status running postgres)" ] || stop_with 1 'the database did not survive its new limit'

say 'Building the file again, in a new container with an empty disk'
STARTED_AT=$(date -u +%Y-%m-%dT%H:%M:%S.%NZ)
REBUILD_FROM=$EPOCHREALTIME
compose up -d --no-deps --force-recreate tms-api >> "$RESULTS/up.log" 2>&1 \
    || stop_with 1 "it did not start again, see $RESULTS/up.log"
wait_for_the_file "$STARTED_AT" || end_without_a_file "$STARTED_AT"
SCHEDULED_AT=$(log_time "$SCHEDULED_LINE" "$STARTED_AT")
# A file with no rebuild behind it gives no time to measure.
[ -n "$SCHEDULED_AT" ] || stop_with 1 'the translation API did not schedule a rebuild at its start'
BUILT_AT=$(log_time "$BUILT_LINE" "$STARTED_AT")
# The first download reads the whole file from the database, so it has a peak of its own.
REBUILD_TO=$EPOCHREALTIME
crowd first-download download 1
wait_for_the_catalog "$STARTED_AT"
COUNTED_AT=$(log_time "$COUNTED_LINE" "$STARTED_AT")
{
    awk -v scheduled="$SCHEDULED_AT" -v built="$BUILT_AT" -v counted="${COUNTED_AT:-0}" 'BEGIN {
        printf "rebuild_s\t%.1f\ncatalog_counted_after_s\t%.1f\n", built - scheduled, counted ? counted - built : -1 }'
    awk -v from="$REBUILD_FROM" -v to="$SCHEDULED_AT" '$1 > from && $1 <= to { api = $2; both = $2 + $4 }
        END { printf "idle_api_mb\t%.1f\nidle_both_mb\t%.1f\n", api / 1e6, both / 1e6 }' "$RESULTS/samples.txt"
    measure_between "$SCHEDULED_AT" "$REBUILD_TO" \
        | awk '{ printf "rebuild_peak_api_mb\t%s\nrebuild_peak_both_mb\t%s\nrebuild_api_cpu_s\t%s\n", $1, $3, $8 }'
    measure_between "$SCHEDULED_AT" "$EPOCHREALTIME" \
        | awk '{ printf "peak_with_first_download_api_mb\t%s\npeak_with_first_download_both_mb\t%s\n", $1, $3 }'
    printf 'first_download_first_answer_ms\t%s\n' "$(cut -f 7 "$RESULTS/first-download.players.tsv")"
} > "$RESULTS/rebuild.tsv"
cat "$RESULTS/rebuild.tsv"

climb ladder.tsv download 25 50 100 200 400 800 2000
if [ "$1" = small ]; then
    start_the_server_again unchanged
    FILE_HASH=$(in_database -d lotro_translation <<< 'SELECT "ContentHash" FROM translation."TranslationArtifacts";')
    climb unchanged.tsv unchanged 50 500 2000
    start_the_server_again mix
    say 'Ten translators and the crowd, for about 41 minutes'
    # The clients only set aside the addresses of the two crowds in crowd.js.
    crowd mix mix 50000
    tr ' ' '\t' <<< "part $CONTAINER_COLUMNS" > "$RESULTS/mix.containers.tsv"
    while read -r part from to; do
        printf '%s\t%s\n' "$part" "$(measure_between "$from" "$to")"
    done < "$RESULTS/mix.parts.tsv" >> "$RESULTS/mix.containers.tsv"
fi
say 'All phases ran'
