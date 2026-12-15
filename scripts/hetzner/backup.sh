#!/usr/bin/env bash
# Nightly encrypted dump of both Neon databases to two buckets: Cloudflare R2 and a Backblaze B2
# bucket under a compliance lock (ADR-0071, #688, #1595). Then a copy of the public repository and
# wiki to B2. Runs ON the prod box as the `deploy` user, from its crontab. CD copies it next to
# deploy.sh, and an operator runs the same command by hand to prove the wiring:
#
#   bash /opt/lotro/backup.sh
#
# First every database is dumped, auth first (so an erasure is never newer in the auth dump than in
# the other), so slow uploads to two places never push the second dump and its table locks later
# into the night. For each database:
#   1. a table that is never empty on prod must have rows, so an empty database never counts;
#   2. pg_dump --format=custom in a postgres container, against the direct host (never the pooler);
#   3. pg_restore reads the whole dump, so a file that is not a complete archive never counts;
#   4. AES-256 encryption under BACKUP_ENCRYPTION_KEY, and a decrypt that must give the same bytes.
# Then each encrypted dump goes to R2 and to B2 under the same name: a PUT, then a GET whose bytes
# must be the bytes that were sent. Only when every database landed in both places does it write the
# success metric that the agent on the box exports and the "backup did not land" alert reads. A
# failure does not stop the next database or the other place.
#
# After that the database lock is released, and the branches and tags of the repository and the
# wiki are cloned in a git container, packed into git bundles and sent to B2 the same way, under a
# lock and a metric of their own. So a slow GitHub never costs a night's dump, and a failed dump
# never stops this copy.
#
# Retention is not here: it is each bucket's lifecycle rule, and in B2 its default lock
# (runbook → Database backups). No secret reaches argv or the output: the password goes to the
# container as an environment variable, the key to openssl as `-pass env:`, and each key pair to
# curl on stdin.
#
# No .ps1 twin: it runs only on the Linux server, like deploy.sh.

set -euo pipefail

# As in deploy.sh (#1330): the image is public, and a registry login stored for `deploy` must not
# fail its pull.
export DOCKER_CONFIG=/nonexistent
unset DOCKER_AUTH_CONFIG

STACK_DIR="${STACK_DIR:-/opt/lotro}"
ENV_FILE="${ENV_FILE:-$STACK_DIR/.env}"
BACKUP_DIR="${BACKUP_DIR:-$STACK_DIR/backups}"
# The agent's host exporter reads *.prom files here (.docker/observability/alloy/config.alloy).
METRICS_DIR="${METRICS_DIR:-$BACKUP_DIR/metrics}"
# The postgres and git images, pinned by digest. CD copies the file next to this script, and
# Dependabot moves its pins (#1739). deploy.sh prunes an image two weeks after its build date, and
# the next run pulls it again.
PINS_FILE="${PINS_FILE:-$STACK_DIR/compose.backup.yaml}"
DATABASE_KEYS="${DATABASE_KEYS:-ConnectionStrings__AuthDatabase ConnectionStrings__TranslationDatabase}"
REPOSITORIES='repo=https://github.com/koniecdev/LotroKoniecDev.git wiki=https://github.com/koniecdev/LotroKoniecDev.wiki.git'
# Only the tests and a local proof against stand-in buckets set these four; a box derives the EU
# endpoint of R2 and the endpoint of the B2 region. Such a proof still needs the B2 keys set (any
# values) and still clones the real repositories.
BACKUP_S3_ENDPOINT="${BACKUP_S3_ENDPOINT:-}"
BACKUP_S3_REGION="${BACKUP_S3_REGION:-auto}"
BACKUP_B2_ENDPOINT="${BACKUP_B2_ENDPOINT:-}"
BACKUP_DOCKER_NETWORK="${BACKUP_DOCKER_NETWORK:-}"

log() { printf '==> %s\n' "$*"; }
fail() { printf 'backup.sh: %s\n' "$*" >&2; }

# One value out of the box .env. As in compose, a trailing CR, trailing spaces and one pair of
# surrounding quotes are not part of the value, so a quoted key encrypts under the same bytes as the
# password-manager copy. Unlike compose, only a key's first line counts, and an `export ` prefix or
# an inline `# comment` is not understood: write each key once, plainly. The file is never sourced:
# its connection strings hold spaces and semicolons.
env_value() {
    sed -n "s/^$1=//p" "$ENV_FILE" | head -1 \
        | sed -e 's/\r$//' -e 's/[[:space:]]*$//' -e "s/^'\(.*\)'\$/\1/" -e 's/^"\(.*\)"$/\1/'
}

# The one pinned ref of an image in the pins file: exactly one `image: <name>:<tag>@sha256:<digest>`
# line for that name. Bash only, because it runs before the tool check below, which must still name
# a missing tool. The daily scan reads the same lines (scripts/ci/list-third-party-images.sh).
pinned_image() {
    local name="$1" line ref found='' count=0
    if [ ! -f "$PINS_FILE" ] || [ ! -r "$PINS_FILE" ]; then
        fail "$PINS_FILE is missing or cannot be read. CD copies it next to this script (runbook → Database backups). Nothing was dumped."
        return 2
    fi
    while IFS= read -r line || [ -n "$line" ]; do
        line="${line%$'\r'}"
        [[ "$line" =~ ^[[:space:]]*image:[[:space:]]*(.*)$ ]] || continue
        ref="${BASH_REMATCH[1]}"
        ref="${ref%"${ref##*[![:space:]]}"}"
        [[ "$ref" == "$name":* ]] || continue
        found="$ref"
        count=$((count + 1))
    done < "$PINS_FILE"
    if [ "$count" -ne 1 ]; then
        fail "$PINS_FILE has $count 'image: $name:…' lines; it needs exactly one. Nothing was dumped."
        return 2
    fi
    if [[ ! "$found" =~ ^${name}:[A-Za-z0-9._-]+@sha256:[0-9a-f]{64}$ ]]; then
        fail "$PINS_FILE pins '$found', which is not $name:<tag>@sha256:<digest>. Nothing was dumped."
        return 2
    fi
    printf '%s' "$found"
}

POSTGRES_IMAGE="$(pinned_image postgres)" || exit 2
GIT_IMAGE="$(pinned_image alpine/git)" || exit 2

# The runbook's restore steps load this reader and the pinned image from here, so a key read there
# is the key the dumps were encrypted with: eval "$(bash /opt/lotro/backup.sh --helpers)".
case "${1:-}" in
    '') ;;
    --helpers)
        printf 'ENV_FILE=%q\nPG_IMAGE=%q\n' "$ENV_FILE" "$POSTGRES_IMAGE"
        declare -f env_value
        exit 0
        ;;
    *)
        fail "unknown argument '$1'; the only one is --helpers. Nothing was dumped."
        exit 2
        ;;
esac

if [ ! -f "$ENV_FILE" ]; then
    fail "$ENV_FILE is missing."
    exit 2
fi
if [ ! -r "$ENV_FILE" ]; then
    fail "$ENV_FILE is not readable by $(id -un). Fix: chown deploy:deploy $ENV_FILE && chmod 600 $ENV_FILE."
    exit 2
fi

for tool in docker openssl curl flock cmp; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        fail "'$tool' is not installed on this box."
        exit 2
    fi
done

BACKUP_ENCRYPTION_KEY="$(env_value BACKUP_ENCRYPTION_KEY)"
r2_account_id="$(env_value BACKUP_R2_ACCOUNT_ID)"
r2_bucket="$(env_value BACKUP_R2_BUCKET)"
r2_access_key_id="$(env_value BACKUP_R2_ACCESS_KEY_ID)"
r2_secret_access_key="$(env_value BACKUP_R2_SECRET_ACCESS_KEY)"
b2_region="$(env_value BACKUP_B2_REGION)"
b2_bucket="$(env_value BACKUP_B2_BUCKET)"
b2_access_key_id="$(env_value BACKUP_B2_ACCESS_KEY_ID)"
b2_secret_access_key="$(env_value BACKUP_B2_SECRET_ACCESS_KEY)"
export BACKUP_ENCRYPTION_KEY

# A box without the B2 keys stops here, R2 included (#1595): a night with one place is a failed
# night, and a run that skipped B2 in silence would hide that.
missing=''
for key in BACKUP_ENCRYPTION_KEY BACKUP_R2_BUCKET BACKUP_R2_ACCESS_KEY_ID BACKUP_R2_SECRET_ACCESS_KEY \
        BACKUP_B2_REGION BACKUP_B2_BUCKET BACKUP_B2_ACCESS_KEY_ID BACKUP_B2_SECRET_ACCESS_KEY; do
    if [ -z "$(env_value "$key")" ]; then
        missing="$missing $key"
    fi
done
if [ -z "$BACKUP_S3_ENDPOINT" ] && [ -z "$r2_account_id" ]; then
    missing="$missing BACKUP_R2_ACCOUNT_ID"
fi
if [ -n "$missing" ]; then
    fail "$ENV_FILE has no value for:$missing (runbook → Database backups → Wiring and B2 wiring)."
    exit 2
fi
if [ -z "$BACKUP_S3_ENDPOINT" ]; then
    BACKUP_S3_ENDPOINT="https://${r2_account_id}.eu.r2.cloudflarestorage.com"
fi
if [ -z "$BACKUP_B2_ENDPOINT" ]; then
    BACKUP_B2_ENDPOINT="https://s3.${b2_region}.backblazeb2.com"
fi

umask 077
mkdir -p "$BACKUP_DIR" "$METRICS_DIR"
chmod 755 "$METRICS_DIR"

exec 9>"$BACKUP_DIR/.lock"
if ! flock -n 9; then
    fail "another run holds $BACKUP_DIR/.lock; nothing was dumped."
    exit 1
fi

# The work folder sits on disk, never in /tmp (RAM on these boxes). The lock guarantees no live run
# owns what an earlier, killed run left here.
WORK_DIR="$BACKUP_DIR/work"
rm -rf "$WORK_DIR"
mkdir -m 700 "$WORK_DIR"
trap 'rm -rf "$WORK_DIR"' EXIT

trim() {
    local text="$1"
    text="${text#"${text%%[![:space:]]*}"}"
    printf '%s' "${text%"${text##*[![:space:]]}"}"
}

# Npgsql keyword form (`Host=…;Database=…;Username=…;Password=…;Ssl Mode=Require`) into libpq's
# variables. As in Npgsql, key names are case-insensitive and may hold spaces, a plain value is
# trimmed and runs to the next `;`, and a value in single or double quotes may hold `;`, with a
# doubled quote standing for one. Only the names in the `case` below are read, so a string that
# spells the user or password another way (`UID`, `PSW`) is refused. An `Ssl Mode` the string does
# not name, or one libpq does not know, becomes `require`, never libpq's default `prefer`, which
# may fall back to plain text.
parse_connection_string() {
    local connection_string="$1" length="${#1}" position=0 char quote name value
    PGHOST='' PGPORT='' PGDATABASE='' PGUSER='' PGPASSWORD='' PGSSLMODE=''
    # Unset, not empty: `docker run -e NAME` then leaves it out of the container.
    unset PGSSLROOTCERT
    while [ "$position" -lt "$length" ]; do
        name=''
        while [ "$position" -lt "$length" ] && [ "${connection_string:position:1}" != '=' ] \
                && [ "${connection_string:position:1}" != ';' ]; do
            name+="${connection_string:position:1}"
            position=$((position + 1))
        done
        if [ "${connection_string:position:1}" = ';' ] || [ "$position" -ge "$length" ]; then
            position=$((position + 1))
            continue
        fi
        position=$((position + 1))
        while [ "$position" -lt "$length" ] && [[ "${connection_string:position:1}" == [[:space:]] ]]; do
            position=$((position + 1))
        done
        value=''
        quote="${connection_string:position:1}"
        if [ "$quote" = '"' ] || [ "$quote" = "'" ]; then
            position=$((position + 1))
            while [ "$position" -lt "$length" ]; do
                char="${connection_string:position:1}"
                position=$((position + 1))
                if [ "$char" = "$quote" ]; then
                    if [ "${connection_string:position:1}" != "$quote" ]; then
                        break
                    fi
                    position=$((position + 1))
                fi
                value+="$char"
            done
            while [ "$position" -lt "$length" ] && [ "${connection_string:position:1}" != ';' ]; do
                position=$((position + 1))
            done
        else
            while [ "$position" -lt "$length" ] && [ "${connection_string:position:1}" != ';' ]; do
                value+="${connection_string:position:1}"
                position=$((position + 1))
            done
            value="$(trim "$value")"
        fi
        position=$((position + 1))
        name="$(printf '%s' "$name" | tr -d '[:space:]' | tr '[:upper:]' '[:lower:]')"
        case "$name" in
            host|server) PGHOST="$value" ;;
            port) PGPORT="$value" ;;
            database|db) PGDATABASE="$value" ;;
            username|userid|user) PGUSER="$value" ;;
            password|pwd) PGPASSWORD="$value" ;;
            sslmode) PGSSLMODE="$(printf '%s' "$value" | tr -d ' ' | tr '[:upper:]' '[:lower:]')" ;;
        esac
    done
    # pg_dump holds one long session, which Neon's pooler is not built for.
    PGHOST="${PGHOST/-pooler./.}"
    PGPORT="${PGPORT:-5432}"
    case "$PGSSLMODE" in
        # libpq checks against the image's CA store (as Npgsql uses the OS one) only with
        # verify-full, so a VerifyCA string gets the stricter check.
        verifyfull|verifyca) PGSSLMODE='verify-full' ;;
        disable|allow|prefer|require) ;;
        *) PGSSLMODE='require' ;;
    esac
    case "$PGSSLMODE" in
        verify-full) export PGSSLROOTCERT='system' ;;
    esac
    export PGHOST PGPORT PGDATABASE PGUSER PGPASSWORD PGSSLMODE
}

# The key pair reaches curl through a config on stdin: `--user` would put the secret in argv.
s3_curl() {
    local place="$1" access_key_id secret_access_key region
    shift
    case "$place" in
        R2) access_key_id="$r2_access_key_id" secret_access_key="$r2_secret_access_key" region="$BACKUP_S3_REGION" ;;
        B2) access_key_id="$b2_access_key_id" secret_access_key="$b2_secret_access_key" region="$b2_region" ;;
    esac
    printf 'user = "%s:%s"\n' "$access_key_id" "$secret_access_key" \
        | curl -fsS --max-time 900 --retry 3 --retry-delay 5 --retry-connrefused \
            -K - --aws-sigv4 "aws:amz:${region}:s3" "$@"
}

object_url() {
    case "$1" in
        R2) printf '%s/%s/%s' "$BACKUP_S3_ENDPOINT" "$r2_bucket" "$2" ;;
        B2) printf '%s/%s/%s' "$BACKUP_B2_ENDPOINT" "$b2_bucket" "$2" ;;
    esac
}

# A PUT, then a GET whose bytes must be the file's: the restore needs exactly that. B2 encrypts
# every upload on its side and documents no ETag for that case, so the ETag proves nothing there.
# The GET decides, not curl's exit code on the PUT: when a PUT landed but its answer was lost, R2's
# bucket lock refuses the retry, and B2 keeps the retry as a newer version of the same bytes.
put_and_check() {
    local place="$1" file="$2" object_key="$3" label="$4" url check upload_failed='' put_args=()
    url="$(object_url "$place" "$object_key")"
    check="$file.check"
    if [ "$place" = B2 ]; then
        put_args=(-H "Content-MD5: $(openssl dgst -md5 -binary "$file" | openssl base64 -A)")
    fi
    if ! s3_curl "$place" "${put_args[@]}" -T "$file" -o /dev/null "$url"; then
        upload_failed=1
        log "$label: the upload to $place reported an error; checking whether the object landed"
    fi
    if ! s3_curl "$place" -o "$check" "$url"; then
        rm -f "$check"
        if [ -n "$upload_failed" ]; then
            fail "$label: the upload to $place failed."
        else
            fail "$label: the object in $place cannot be read back."
        fi
        return 1
    fi
    if ! cmp -s "$check" "$file"; then
        rm -f "$check"
        fail "$label: the object in $place is not what was sent."
        return 1
    fi
    rm -f "$check"
}

postgres_container() {
    local network_args=()
    if [ -n "$BACKUP_DOCKER_NETWORK" ]; then
        network_args=(--network "$BACKUP_DOCKER_NETWORK")
    fi
    docker run --rm -i "${network_args[@]}" \
        -e PGHOST -e PGPORT -e PGDATABASE -e PGUSER -e PGPASSWORD -e PGSSLMODE -e PGSSLROOTCERT \
        -e PGCONNECT_TIMEOUT=60 \
        "$POSTGRES_IMAGE" "$@"
}

# A table that has rows in every real database of that kind: the seeded admin in auth, the imported
# texts in translation.
required_table() {
    case "$1" in
        ConnectionStrings__AuthDatabase) printf '%s' 'authsystem."Users"' ;;
        ConnectionStrings__TranslationDatabase) printf '%s' 'translation."Translations"' ;;
        *) return 1 ;;
    esac
}

# Each dumped database: its name, the object key both places get, and the size of its file.
dumped_databases=()
declare -A object_key_of=() size_of=()

dump_database() {
    local env_key="$1" connection_string table has_rows dump enc stamp
    connection_string="$(env_value "$env_key")"
    if [ -z "$connection_string" ]; then
        fail "$ENV_FILE has no value for $env_key."
        return 1
    fi
    parse_connection_string "$connection_string"
    if [ -z "$PGHOST" ] || [ -z "$PGDATABASE" ] || [ -z "$PGUSER" ] || [ -z "$PGPASSWORD" ]; then
        fail "$env_key needs Host, Database, Username and Password."
        return 1
    fi

    if ! table="$(required_table "$env_key")"; then
        fail "$env_key names no table that must have rows."
        return 1
    fi

    dump="$WORK_DIR/$PGDATABASE.dump"
    enc="$dump.enc"
    # Taken before the dump, so the name is never later than the dump's snapshot: a restore redoes
    # every deletion and cancellation made after the time in the name (runbook → Neon is gone).
    stamp="$(date -u +%Y%m%dT%H%M%SZ)"

    # An empty database dumps into a valid archive too. Counted as good every night, it would let
    # the 30-day lifecycle rule remove every real dump.
    if ! has_rows="$(postgres_container psql -X -At -v ON_ERROR_STOP=1 \
            -c "SELECT EXISTS (SELECT 1 FROM $table)" < /dev/null)"; then
        fail "$PGDATABASE: cannot read $table (psql's error is above: the image, the connection, or a database without that table)."
        return 1
    fi
    if [ "$has_rows" != t ]; then
        fail "$PGDATABASE: $table is empty, so $env_key does not name the real database."
        return 1
    fi

    log "$PGDATABASE: dumping"
    if ! postgres_container pg_dump --format=custom < /dev/null > "$dump"; then
        fail "$PGDATABASE: pg_dump failed."
        return 1
    fi
    # Without a database pg_restore writes the whole restore script, so it reads every data block.
    if ! postgres_container pg_restore --file=/dev/null < "$dump"; then
        fail "$PGDATABASE: the dump is not a complete archive."
        return 1
    fi

    log "$PGDATABASE: encrypting"
    if ! openssl enc -aes-256-cbc -md sha256 -pbkdf2 -iter 600000 -salt \
            -pass env:BACKUP_ENCRYPTION_KEY -in "$dump" -out "$enc"; then
        fail "$PGDATABASE: encryption failed."
        return 1
    fi
    if ! openssl enc -d -aes-256-cbc -md sha256 -pbkdf2 -iter 600000 \
            -pass env:BACKUP_ENCRYPTION_KEY -in "$enc" | cmp -s - "$dump"; then
        fail "$PGDATABASE: the encrypted file does not decrypt to the dump."
        return 1
    fi
    rm -f "$dump"

    dumped_databases+=("$PGDATABASE")
    object_key_of[$PGDATABASE]="$PGDATABASE/$PGDATABASE-$stamp.dump.enc"
    size_of[$PGDATABASE]="$(stat -c %s "$enc")"
}

failed=''
for env_key in $DATABASE_KEYS; do
    if ! dump_database "$env_key"; then
        failed="$failed $env_key"
        # A plain dump of a failed database must not wait for the other one's uploads.
        rm -f "$WORK_DIR"/*.dump
    fi
done

metric_lines=''
for database in "${dumped_databases[@]}"; do
    enc="$WORK_DIR/$database.dump.enc"
    landed=1
    for place in R2 B2; do
        log "$database: uploading ${object_key_of[$database]} to $place (${size_of[$database]} bytes)"
        if ! put_and_check "$place" "$enc" "${object_key_of[$database]}" "$database"; then
            failed="$failed $database($place)"
            landed=''
        fi
    done
    rm -f "$enc"
    if [ -n "$landed" ]; then
        metric_lines="${metric_lines}lotro_backup_object_size_bytes{database=\"$database\"} ${size_of[$database]}"$'\n'
        log "$database: done"
    fi
done

if [ -n "$failed" ]; then
    fail "not every database landed in both places (failed:$failed); the success metric was not updated."
else
    metric_file="$METRICS_DIR/lotro_backup.prom"
    {
        echo '# HELP lotro_backup_last_success_timestamp_seconds Unix time of the last run in which every database dump landed in both buckets.'
        echo '# TYPE lotro_backup_last_success_timestamp_seconds gauge'
        echo "lotro_backup_last_success_timestamp_seconds $(date -u +%s)"
        echo '# HELP lotro_backup_object_size_bytes Size of the encrypted dump that the last good run uploaded.'
        echo '# TYPE lotro_backup_object_size_bytes gauge'
        printf '%s' "$metric_lines"
    } > "$metric_file.tmp"
    chmod 644 "$metric_file.tmp"
    mv -f "$metric_file.tmp" "$metric_file"
    log "every database landed in R2 ${r2_bucket} and B2 ${b2_bucket}"
fi

# The dumps are done. The work folder goes and its trap with it, before the lock does: a run that
# starts after the release must not lose its work folder to this run's exit.
rm -rf "$WORK_DIR"
trap - EXIT
flock -u 9
exec 9>&-

# Only the mounted folder reaches the container, never .env, and it runs as deploy, so the next run
# can remove what git wrote. A stalled transfer ends after a minute below 1 kB/s; nothing else times
# it, because a slow copy holds only its own lock.
git_container() {
    docker run --rm --user "$(id -u):$(id -g)" --cap-drop ALL --security-opt no-new-privileges \
        -e HOME=/work -v "$REPO_WORK_DIR:/work" -w /work "$GIT_IMAGE" \
        -c http.lowSpeedLimit=1000 -c http.lowSpeedTime=60 "$@"
}

repo_metric_lines=''

# Branches and tags only (--bare, not --mirror): GitHub adds a ref under refs/pull for every pull
# request, from any fork, so with them anyone could grow a bundle that B2 locks for 29 days until
# the free 10 GB are full and the dumps fail too. `bundle verify` needs a repository, so it runs in
# the clone, and it checks the header only: a clone of the bundle is the real proof (the paper restore).
copy_repository() {
    local name="$1" url="$2" bundle size
    bundle="$name-$(date -u +%Y%m%dT%H%M%SZ).bundle"
    log "$name: cloning $url"
    if ! git_container clone --quiet --bare "$url" "/work/$name.git"; then
        fail "$name: git clone failed."
        return 1
    fi
    if ! git_container -C "/work/$name.git" bundle create --quiet "/work/$bundle" --all; then
        fail "$name: git bundle create failed."
        return 1
    fi
    if ! git_container -C "/work/$name.git" bundle verify --quiet "/work/$bundle"; then
        fail "$name: the bundle does not verify."
        return 1
    fi
    size="$(stat -c %s "$REPO_WORK_DIR/$bundle")"
    log "$name: uploading $name/$bundle to B2 ($size bytes)"
    if ! put_and_check B2 "$REPO_WORK_DIR/$bundle" "$name/$bundle" "$name"; then
        return 1
    fi
    repo_metric_lines="${repo_metric_lines}lotro_repo_backup_bundle_size_bytes{repository=\"$name\"} $size"$'\n'
    log "$name: done"
}

repo_failed=''
exec 8>"$BACKUP_DIR/.repo.lock"
if ! flock -n 8; then
    fail "another run holds $BACKUP_DIR/.repo.lock; the repository and the wiki were not copied."
    repo_failed=1
else
    # Wiped only under the lock: the run that holds it may still be writing here.
    REPO_WORK_DIR="$BACKUP_DIR/repo-work"
    rm -rf "$REPO_WORK_DIR"
    mkdir -m 700 "$REPO_WORK_DIR"
    trap 'rm -rf "$REPO_WORK_DIR"' EXIT
    for repository in $REPOSITORIES; do
        if ! copy_repository "${repository%%=*}" "${repository#*=}"; then
            repo_failed=1
        fi
    done
    if [ -z "$repo_failed" ]; then
        repo_metric_file="$METRICS_DIR/lotro_repo_backup.prom"
        {
            echo '# HELP lotro_repo_backup_last_success_timestamp_seconds Unix time of the last run in which the repository and the wiki landed in B2.'
            echo '# TYPE lotro_repo_backup_last_success_timestamp_seconds gauge'
            echo "lotro_repo_backup_last_success_timestamp_seconds $(date -u +%s)"
            echo '# HELP lotro_repo_backup_bundle_size_bytes Size of the git bundle that the last good run uploaded.'
            echo '# TYPE lotro_repo_backup_bundle_size_bytes gauge'
            printf '%s' "$repo_metric_lines"
        } > "$repo_metric_file.tmp"
        chmod 644 "$repo_metric_file.tmp"
        mv -f "$repo_metric_file.tmp" "$repo_metric_file"
        log "the repository and the wiki landed in B2 ${b2_bucket}"
    else
        fail "the repository copy failed; its metric was not updated."
    fi
fi

if [ -n "$failed" ] || [ -n "$repo_failed" ]; then
    exit 1
fi
