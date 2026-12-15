#!/usr/bin/env bash
# Test suite for the nightly database backup (scripts/hetzner/backup.sh, ADR-0071, #688, #1595).
#
# Its real inputs (Neon, R2, B2, GitHub) exist nowhere in CI, so each case builds a throwaway stack
# dir and puts stub `docker` and `curl` commands first on PATH. The docker stub plays pg_dump,
# pg_restore and git, the curl stub plays both buckets in local folders ($STACK/r2 and $STACK/b2).
# openssl, flock and cmp are the real ones, so the encryption and the locks are tested as they run
# on the box.
#
# What the alerts depend on: the database metric is written only when every database landed in both
# places, and never after an empty database, a failed dump, a dump that is not an archive, a failed
# upload or a wrong read-back. The repository metric is written only when both bundles landed, and
# neither copy can stop or fake the other.

set -euo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
BACKUP_SH="$SCRIPTS_DIR/hetzner/backup.sh"
# The real pins file, which CD copies next to backup.sh on the box (#1739).
PINS_SOURCE="$SCRIPTS_DIR/../compose.backup.yaml"
REAL_OPENSSL="$(command -v openssl)"
export REAL_OPENSSL
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

DB_PASSWORD='npg_SecretDbPassword42'
ENCRYPTION_KEY='testkey-testkey-testkey'
R2_SECRET='R2SecretAccessKey-0123456789abcdef'
B2_SECRET='b2secret-b2secret-b2secret'
OLD_METRIC='lotro_backup_last_success_timestamp_seconds 1000'
OLD_REPO_METRIC='lotro_repo_backup_last_success_timestamp_seconds 1000'

cases=0
CASE=""
LAST_OUTPUT=""
LAST_STATUS=0
STACK=""

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- calls ---\n'
    sed 's/^/    /' "$STACK/calls.log" 2>/dev/null || true
    printf '  --- backup.sh output ---\n%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

make_stubs() {
    local bin="$1"
    mkdir -p "$bin"

    # docker run … <image> psql|pg_dump|pg_restore …: the last words decide what it plays.
    cat > "$bin/docker" <<'STUB'
#!/usr/bin/env bash
printf 'docker %s\n' "$*" >> "$STUB_STATE/calls.log"
case " $* " in
    *" psql "*)
        printf 'rows-check %s: %s\n' "$PGDATABASE" "${*: -1}" >> "$STUB_STATE/env.log"
        if [ "${MISSING_TABLE_DB:-}" = "$PGDATABASE" ]; then
            echo 'ERROR:  relation does not exist' >&2
            exit 1
        fi
        if [ "${EMPTY_DB:-}" = "$PGDATABASE" ]; then echo f; else echo t; fi
        ;;
    *" pg_dump "*)
        printf 'dump-started %s %s\n' "$PGDATABASE" "$(date -u +%Y%m%dT%H%M%SZ)" >> "$STUB_STATE/dump-times.log"
        printf 'PGHOST=%s PGPORT=%s PGDATABASE=%s PGUSER=%s PGSSLMODE=%s PGSSLROOTCERT=%s\n' \
            "$PGHOST" "$PGPORT" "$PGDATABASE" "$PGUSER" "$PGSSLMODE" "${PGSSLROOTCERT-<unset>}" >> "$STUB_STATE/env.log"
        [ -n "$PGPASSWORD" ] && echo "password-set $PGDATABASE" >> "$STUB_STATE/env.log"
        [ "$PGPASSWORD" = "${EXPECTED_PGPASSWORD:-<none>}" ] && echo "password-matches $PGDATABASE" >> "$STUB_STATE/env.log"
        if [ "${FAIL_DUMP_DB:-}" = "$PGDATABASE" ]; then
            echo "pg_dump: error: connection failed" >&2
            exit 1
        fi
        if [ "${GARBAGE_DUMP_DB:-}" = "$PGDATABASE" ]; then
            echo "not an archive"
            exit 0
        fi
        printf 'PGDMP-archive-of-%s-%s\n' "$PGDATABASE" "zażółć gęślą jaźń"
        ;;
    *" pg_restore --file=/dev/null "*)
        [ -z "${SLOW_RESTORE:-}" ] || sleep 1.2
        first="$(head -c 5)"
        cat > /dev/null
        [ "$first" = "PGDMP" ] || { echo "pg_restore: error: input file does not appear to be a valid archive" >&2; exit 1; }
        ;;
    # docker run … -v <host>:/work … <git image> -c … clone|bundle …: /work is the -v folder.
    *" clone "*|*" bundle create "*|*" bundle verify "*)
        work='' previous=''
        for arg in "$@"; do
            [ "$previous" = -v ] && work="${arg%:/work}"
            previous="$arg"
        done
        if flock -n "$STUB_STATE/backups/.lock" true; then
            echo 'git-db-lock free' >> "$STUB_STATE/git.log"
        else
            echo 'git-db-lock held' >> "$STUB_STATE/git.log"
        fi
        if grep -Eq '^lotro_backup_last_success_timestamp_seconds [0-9]{10}$' "$STUB_STATE/backups/metrics/lotro_backup.prom"; then
            echo 'db-metric written' >> "$STUB_STATE/git-metric.log"
        else
            echo 'db-metric old' >> "$STUB_STATE/git-metric.log"
        fi
        case " $* " in
            *"${FAIL_GIT:-<none>}"*) echo "fatal: unable to access the remote" >&2; exit 128 ;;
        esac
        case " $* " in
            *" clone "*)
                mkdir -p "$work/${*: -1:1}"
                if [ -n "${NEWER_RUN_DURING_CLONE:-}" ]; then
                    mkdir -p "$STUB_STATE/backups/work"
                    echo 'a newer run is dumping here' > "$STUB_STATE/backups/work/marker"
                fi
                ;;
            *" bundle create "*)
                bundle="${*: -2:1}"
                printf 'bundle-of %s\n' "$*" > "$work/${bundle#/work/}"
                ;;
            *" bundle verify "*)
                bundle="${*: -1:1}"
                [ -f "$work/${bundle#/work/}" ] || { echo "error: could not open '$bundle'" >&2; exit 128; }
                ;;
        esac
        ;;
    *)
        echo "unexpected docker call: $*" >&2
        exit 99
        ;;
esac
STUB

    # curl … -K - … -T <file> <url> (PUT) | curl … -o <file> <url> (GET). The host names the place:
    # R2 objects live in $STUB_STATE/r2, B2 objects in $STUB_STATE/b2. A case picks the calls it
    # breaks with a pattern on "<place>:<bucket>/<key>".
    cat > "$bin/curl" <<'STUB'
#!/usr/bin/env bash
printf 'curl %s\n' "$*" >> "$STUB_STATE/calls.log"
config="$(cat)"
case "$config" in
    'user = "'*':'*'"') echo "credentials-on-stdin" >> "$STUB_STATE/curl-config.log" ;;
esac
key_id="${config#user = \"}"
key_id="${key_id%%:*}"
upload='' out='' url='' content_md5=''
while [ $# -gt 0 ]; do
    case "$1" in
        -T) upload="$2"; shift ;;
        -o) out="$2"; shift ;;
        -H) case "$2" in 'Content-MD5: '*) content_md5="${2#Content-MD5: }" ;; esac; shift ;;
        -I) echo "unexpected HEAD: the read-back is a GET" >&2; exit 99 ;;
        http*) url="$1" ;;
    esac
    shift
done
case "$url" in
    *backblazeb2.com/*|https://b2.stub.invalid/*) place=b2 ;;
    *) place=r2 ;;
esac
path="${url#*://*/}"
object="$STUB_STATE/$place/$path"
what="$place:$path"
echo "$place $key_id" >> "$STUB_STATE/key-ids.log"
if [ -n "$upload" ]; then
    for plain in "$STUB_STATE"/backups/work/*.dump; do
        [ -e "$plain" ] && echo "plain dump during an upload: ${plain##*/}" >> "$STUB_STATE/plain-dumps.log"
    done
    case "$what" in
        ${FAIL_UPLOAD:-<none>}) echo "curl: (22) The requested URL returned error: 403" >&2; exit 22 ;;
    esac
    if [ "$place" = b2 ]; then
        expected="$("$REAL_OPENSSL" dgst -md5 -binary "$upload" | "$REAL_OPENSSL" base64 -A)"
        if [ "$content_md5" = "$expected" ]; then
            echo "content-md5-matches $path" >> "$STUB_STATE/md5.log"
        else
            echo "content-md5-wrong $path" >> "$STUB_STATE/md5.log"
        fi
    elif [ -n "$content_md5" ]; then
        echo "content-md5-on-r2 $path" >> "$STUB_STATE/md5.log"
    fi
    mkdir -p "$(dirname "$object")"
    cp "$upload" "$object"
    case "$what" in
        ${STORE_THEN_FAIL_UPLOAD:-<none>}) echo "curl: (28) Operation timed out" >&2; exit 28 ;;
    esac
    exit 0
fi
if [ -n "$out" ]; then
    case "$what" in
        ${FAIL_GET:-<none>}) echo "curl: (28) Operation timed out" >&2; exit 28 ;;
    esac
    [ -f "$object" ] || { echo "curl: (22) The requested URL returned error: 404" >&2; exit 22; }
    case "$what" in
        ${WRONG_GET:-<none>}) echo 'other bytes' > "$out"; exit 0 ;;
    esac
    cp "$object" "$out"
    exit 0
fi
echo "unexpected curl call" >&2
exit 99
STUB
    # The real openssl, except where a case makes encryption fail or a decrypt give other bytes.
    cat > "$bin/openssl" <<'STUB'
#!/usr/bin/env bash
if [ "$1" = enc ]; then
    case " $* " in
        *" -d "*) [ -z "${OPENSSL_DECRYPTS_WRONG:-}" ] || { echo 'other bytes'; exit 0; } ;;
        *) [ -z "${OPENSSL_ENCRYPT_FAILS:-}" ] || { echo 'openssl: write error' >&2; exit 1; } ;;
    esac
fi
exec "$REAL_OPENSSL" "$@"
STUB
    chmod +x "$bin/docker" "$bin/curl" "$bin/openssl"
}

# A stack dir with an .env as the runbook's wiring leaves it. The auth string uses Neon's pooled
# host; the translation string names its own port and a verify-full SSL mode.
new_stack() {
    STACK="$TMP_ROOT/$1"
    mkdir -p "$STACK/backups/metrics"
    make_stubs "$STACK/bin"
    {
        echo 'COMPOSE_PROJECT_NAME=lotro-prod'
        echo "ConnectionStrings__AuthDatabase=Host=ep-calm-1-pooler.eu-central-1.aws.neon.tech;Database=lotro_auth;Username=neondb_owner;Password=${DB_PASSWORD};Ssl Mode=Require;Timeout=20"
        echo "ConnectionStrings__TranslationDatabase=Host=ep-calm-1.eu-central-1.aws.neon.tech;Port=5433;Database=lotro_translation;Username=neondb_owner;Password=${DB_PASSWORD};SSL Mode=VerifyFull;Timeout=60"
        echo "BACKUP_ENCRYPTION_KEY=${ENCRYPTION_KEY}"
        echo 'BACKUP_R2_ACCOUNT_ID=0123456789abcdef0123456789abcdef'
        echo 'BACKUP_R2_BUCKET=lotro-backups-prod'
        echo 'BACKUP_R2_ACCESS_KEY_ID=R2AccessKeyId'
        echo "BACKUP_R2_SECRET_ACCESS_KEY=${R2_SECRET}"
        echo 'BACKUP_B2_REGION=eu-central-003'
        echo 'BACKUP_B2_BUCKET=lotro-backups-b2'
        echo 'BACKUP_B2_ACCESS_KEY_ID=003B2AccessKeyId'
        echo "BACKUP_B2_SECRET_ACCESS_KEY=${B2_SECRET}"
    } > "$STACK/.env"
    chmod 600 "$STACK/.env"
    cp "$PINS_SOURCE" "$STACK/compose.backup.yaml"
    echo "$OLD_METRIC" > "$STACK/backups/metrics/lotro_backup.prom"
    echo "$OLD_REPO_METRIC" > "$STACK/backups/metrics/lotro_repo_backup.prom"
}

run_backup() {
    set +e
    LAST_OUTPUT="$(env PATH="$STACK/bin:$PATH" STUB_STATE="$STACK" STACK_DIR="$STACK" \
        BACKUP_S3_ENDPOINT='https://stub.invalid' BACKUP_B2_ENDPOINT='https://b2.stub.invalid' \
        "$@" bash "$BACKUP_SH" 2>&1)"
    LAST_STATUS=$?
    set -e
}

metric_untouched() {
    [ "$(cat "$STACK/backups/metrics/lotro_backup.prom")" = "$OLD_METRIC" ]
}

repo_metric_untouched() {
    [ "$(cat "$STACK/backups/metrics/lotro_repo_backup.prom")" = "$OLD_REPO_METRIC" ]
}

metric_written() {
    grep -Eq '^lotro_backup_last_success_timestamp_seconds [0-9]{10}$' "$STACK/backups/metrics/lotro_backup.prom"
}

repo_metric_written() {
    grep -Eq '^lotro_repo_backup_last_success_timestamp_seconds [0-9]{10}$' "$STACK/backups/metrics/lotro_repo_backup.prom"
}

# dump_in r2|b2 <database>: the dump object of that database in that place, if one landed.
dump_in() {
    local bucket=lotro-backups-prod
    [ "$1" = b2 ] && bucket=lotro-backups-b2
    find "$STACK/$1/$bucket/$2" -name "$2-*.dump.enc" 2>/dev/null | head -1
}

no_dump_anywhere() {
    [ -z "$(find "$STACK/r2" "$STACK/b2" -name '*.dump.enc' 2>/dev/null)" ]
}

bundle_in_b2() {
    find "$STACK/b2/lotro-backups-b2/$1" -name "$1-*.bundle" 2>/dev/null | head -1
}

# ---------------------------------------------------------------------------------------------------
CASE="happy path"
new_stack happy
run_backup
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
auth_object="$(dump_in r2 lotro_auth)"
translation_object="$(dump_in r2 lotro_translation)"
[ -n "$auth_object" ] && [ -n "$translation_object" ] || fail "both databases must land in R2"
pass "both databases land in R2, each under its own prefix"

b2_auth_object="$(dump_in b2 lotro_auth)"
b2_translation_object="$(dump_in b2 lotro_translation)"
[ -n "$b2_auth_object" ] && [ -n "$b2_translation_object" ] || fail "both databases must land in B2"
[ "${b2_auth_object#"$STACK/b2/lotro-backups-b2/"}" = "${auth_object#"$STACK/r2/lotro-backups-prod/"}" ] \
    || fail "B2 must get the dump under the same name as R2"
cmp -s "$auth_object" "$b2_auth_object" && cmp -s "$translation_object" "$b2_translation_object" \
    || fail "B2 must get the same bytes as R2"
pass "both databases land in B2 too, under the same names and with the same bytes"

first_dump="$(grep -m1 -o 'PGDATABASE=[a-z_]*' "$STACK/env.log")"
[ "$first_dump" = 'PGDATABASE=lotro_auth' ] || fail "the auth database must be dumped first, got $first_dump"
pass "the auth database is dumped before the translation database"

last_dump_line="$(grep -n ' pg_dump ' "$STACK/calls.log" | tail -1 | cut -d: -f1)"
first_upload_line="$(grep -n -m1 '^curl .* -T ' "$STACK/calls.log" | cut -d: -f1)"
[ "$last_dump_line" -lt "$first_upload_line" ] \
    || fail "no upload may start before every database is dumped (last pg_dump on line $last_dump_line, first upload on line $first_upload_line)"
pass "every database is dumped before the first upload, so no upload holds the dump's table locks"

[ "$(grep -c '^content-md5-matches ' "$STACK/md5.log")" = 4 ] \
    || fail "each B2 PUT (two dumps, two bundles) must carry the Content-MD5 of its body"
grep -q -e '^content-md5-wrong' -e '^content-md5-on-r2' "$STACK/md5.log" \
    && fail "no PUT may carry a wrong Content-MD5, and the R2 PUT carries none"
grep -q -- ' -I ' "$STACK/calls.log" && fail "the read-back must be a GET, never a HEAD"
pass "B2 PUTs carry their Content-MD5, and every read-back is a GET"

if grep -q 'PGDMP' "$auth_object" || grep -q 'zażółć' "$translation_object"; then
    fail "an object in the bucket holds plain text"
fi
decrypted="$(BACKUP_ENCRYPTION_KEY="$ENCRYPTION_KEY" openssl enc -d -aes-256-cbc -md sha256 -pbkdf2 -iter 600000 \
    -pass env:BACKUP_ENCRYPTION_KEY -in "$translation_object")"
[ "$decrypted" = 'PGDMP-archive-of-lotro_translation-zażółć gęślą jaźń' ] || fail "the object must decrypt to the dump, got: $decrypted"
pass "the objects are ciphertext that the key decrypts back to the exact dump"

grep -q 'PGHOST=ep-calm-1.eu-central-1.aws.neon.tech PGPORT=5432 PGDATABASE=lotro_auth PGUSER=neondb_owner PGSSLMODE=require ' "$STACK/env.log" \
    || fail "the pooled host must become the direct host, with the default port and require"
grep -q 'PGHOST=ep-calm-1.eu-central-1.aws.neon.tech PGPORT=5433 PGDATABASE=lotro_translation PGUSER=neondb_owner PGSSLMODE=verify-full ' "$STACK/env.log" \
    || fail "the translation string's port and SSL mode must reach pg_dump"
grep -q 'PGDATABASE=lotro_auth .* PGSSLROOTCERT=<unset>' "$STACK/env.log" || fail "require must not set a root certificate"
grep -q 'PGDATABASE=lotro_translation .* PGSSLROOTCERT=system' "$STACK/env.log" || fail "verify-full must check against the system CA store"
grep -q 'password-set lotro_translation' "$STACK/env.log" || fail "the password must reach pg_dump"
pass "the connection strings become libpq variables, and the pooler is never used"

metric="$STACK/backups/metrics/lotro_backup.prom"
grep -Eq '^lotro_backup_last_success_timestamp_seconds [0-9]{10}$' "$metric" || fail "the success metric is missing"
grep -Eq '^lotro_backup_object_size_bytes\{database="lotro_auth"\} [0-9]+$' "$metric" || fail "the auth size metric is missing"
grep -Eq '^lotro_backup_object_size_bytes\{database="lotro_translation"\} [0-9]+$' "$metric" || fail "the translation size metric is missing"
[ "$(stat -c %a "$metric")" = 644 ] && [ "$(stat -c %a "$STACK/backups/metrics")" = 755 ] \
    || fail "the agent must be able to read the metric"
pass "the success metric and the object sizes are written, readable by the agent"

grep -qF 'every database landed in R2 lotro-backups-prod and B2 lotro-backups-b2' <<< "$LAST_OUTPUT" \
    || fail "the output must name both buckets"
pass "the output names both buckets the dumps landed in"

[ -n "$(bundle_in_b2 repo)" ] && [ -n "$(bundle_in_b2 wiki)" ] || fail "the repository and the wiki must land in B2"
[ ! -d "$STACK/r2/lotro-backups-prod/repo" ] || fail "the bundles go to B2 only"
grep -q 'clone --quiet --bare https://github.com/koniecdev/LotroKoniecDev.git /work/repo.git' "$STACK/calls.log" \
    && grep -q 'clone --quiet --bare https://github.com/koniecdev/LotroKoniecDev.wiki.git /work/wiki.git' "$STACK/calls.log" \
    || fail "the branches and tags of the repository and the wiki must be cloned"
grep -q -- '--mirror' "$STACK/calls.log" && fail "a mirror clone takes every fork's pull request refs, which anyone can grow"
grep -q -- '-C /work/repo.git bundle verify --quiet /work/repo-[0-9TZ]*\.bundle' "$STACK/calls.log" \
    || fail "bundle verify needs a repository, so it must run inside the clone"
grep -Eq -- '-C /work/repo\.git bundle create --quiet /work/repo-[0-9TZ]*\.bundle --all$' "$STACK/calls.log" \
    || fail "the bundle must hold every branch and tag (--all), not one branch"
repo_metric="$STACK/backups/metrics/lotro_repo_backup.prom"
repo_metric_written || fail "the repository metric is missing"
grep -Eq '^lotro_repo_backup_bundle_size_bytes\{repository="repo"\} [0-9]+$' "$repo_metric" \
    && grep -Eq '^lotro_repo_backup_bundle_size_bytes\{repository="wiki"\} [0-9]+$' "$repo_metric" \
    || fail "the bundle sizes are missing"
[ "$(stat -c %a "$repo_metric")" = 644 ] || fail "the agent must be able to read the repository metric"
pass "the branches and tags of the repository and the wiki are cloned, bundled, verified in the clone and land in B2, with a metric of their own"

git_calls="$(grep 'alpine/git' "$STACK/calls.log")"
[ "$(wc -l <<< "$git_calls")" = 6 ] || fail "expected six git calls (clone, bundle, verify for each), got: $git_calls"
while IFS= read -r git_call; do
    [[ "$git_call" =~ \ alpine/git:[^\ ]+@sha256:[0-9a-f]{64}\  ]] || fail "git must run in an image pinned by digest: $git_call"
    grep -qF -- "--user $(id -u):$(id -g) " <<< "$git_call" || fail "git must run as the backup's own user: $git_call"
    grep -qF -- '--cap-drop ALL --security-opt no-new-privileges ' <<< "$git_call" || fail "git must run without capabilities: $git_call"
    grep -qF -- ' -c http.lowSpeedLimit=1000 -c http.lowSpeedTime=60 ' <<< "$git_call" \
        || fail "a stalled transfer must end, or a hung copy holds its lock for good: $git_call"
    [ "$(grep -o -- ' -v ' <<< "$git_call" | wc -l)" = 1 ] && grep -qF -- " -v $STACK/backups/repo-work:/work " <<< "$git_call" \
        || fail "only the repository work folder may be mounted: $git_call"
    grep -qF -e '.env' -e '--env-file' <<< "$git_call" && fail "git must never see .env: $git_call"
    [ "$(grep -oE -- ' -e [^ ]+' <<< "$git_call")" = ' -e HOME=/work' ] \
        || fail "the only variable git may get is HOME: $git_call"
done <<< "$git_calls"
[ "$(sort -u "$STACK/git.log")" = 'git-db-lock free' ] || fail "git must never run while the database lock is held"
[ "$(sort -u "$STACK/git-metric.log")" = 'db-metric written' ] \
    || fail "the database metric must be written before git starts, or a hung copy would hide a good night"
pass "git runs pinned, as the backup's user, without capabilities, sees only its folder, ends a stalled transfer, and never holds the database lock"

[ "$(sort -u "$STACK/key-ids.log")" = $'b2 003B2AccessKeyId\nr2 R2AccessKeyId' ] \
    || fail "each place must get its own key pair, got: $(sort -u "$STACK/key-ids.log" | tr '\n' ' ')"
pass "R2 gets the R2 key pair and B2 the B2 key pair, never the other one"

# The daily scan reads its list of backup images from compose.backup.yaml (ADR-0076, #1739). Every
# container this run started must be on that list, or an image could run on prod and never be scanned.
scanned_images="$(bash "$SCRIPTS_DIR/ci/list-third-party-images.sh" --compose "$PINS_SOURCE")"
[ "$(wc -l <<< "$scanned_images")" = 2 ] || fail "the lister must print the postgres and the git image, got: $scanned_images"
while IFS= read -r docker_call; do
    used=''
    while IFS= read -r image; do
        grep -qF -- " $image " <<< "$docker_call" && used=1
    done <<< "$scanned_images"
    [ -n "$used" ] || fail "a container runs an image the daily scan does not list: $docker_call"
done < <(grep '^docker run ' "$STACK/calls.log")
pass "every container the backup starts runs an image the daily scan lists"

[ ! -e "$STACK/backups/work" ] && [ ! -e "$STACK/backups/repo-work" ] || fail "the work folders must be gone after the run"
[ "$(wc -l < "$STACK/curl-config.log")" = "$(grep -c '^curl ' "$STACK/calls.log")" ] \
    || fail "every curl call must get its key pair on stdin"
pass "no dump or clone is left on disk, and every curl call gets its key pair on stdin"

if grep -F -e "$DB_PASSWORD" -e "$ENCRYPTION_KEY" -e "$R2_SECRET" -e "$B2_SECRET" "$STACK/calls.log" >/dev/null \
    || grep -F -e "$DB_PASSWORD" -e "$ENCRYPTION_KEY" -e "$R2_SECRET" -e "$B2_SECRET" >/dev/null <<< "$LAST_OUTPUT"; then
    fail "a secret reached argv or the output"
fi
pass "no password, key, R2 secret or B2 secret reaches argv or the output"

grep -qF 'rows-check lotro_auth: SELECT EXISTS (SELECT 1 FROM authsystem."Users")' "$STACK/env.log" \
    && grep -qF 'rows-check lotro_translation: SELECT EXISTS (SELECT 1 FROM translation."Translations")' "$STACK/env.log" \
    || fail "each database must be checked for rows in its own never-empty table"
pass "each database is checked for rows before it is dumped"

grep -Eq ' postgres:[^ ]+@sha256:[0-9a-f]{64} pg_dump ' "$STACK/calls.log" \
    || fail "the container that gets the prod password must run an image pinned by digest"
pass "pg_dump runs in an image pinned by digest"

# ---------------------------------------------------------------------------------------------------
# The runbook's restore steps run: eval "$(bash /opt/lotro/backup.sh --helpers)".
CASE="the runbook's helpers"
new_stack helpers
sed -i "s/^BACKUP_ENCRYPTION_KEY=.*/BACKUP_ENCRYPTION_KEY=\"${ENCRYPTION_KEY}\"  /" "$STACK/.env"
sed -i 's/$/\r/' "$STACK/.env"
set +e
helpers="$(env PATH="$STACK/bin:$PATH" STUB_STATE="$STACK" STACK_DIR="$STACK" bash "$BACKUP_SH" --helpers 2>&1)"
helpers_status=$?
set -e
LAST_OUTPUT="$helpers"
[ "$helpers_status" = 0 ] || fail "--helpers must exit 0, got $helpers_status"
[ ! -s "$STACK/calls.log" ] || fail "--helpers must run nothing"
grep -F -e "$DB_PASSWORD" -e "$ENCRYPTION_KEY" -e "$R2_SECRET" -e "$B2_SECRET" >/dev/null <<< "$helpers" \
    && fail "--helpers must print no value of the .env"
helper_key="$(eval "$helpers"; env_value BACKUP_ENCRYPTION_KEY)"
[ "$helper_key" = "$ENCRYPTION_KEY" ] || fail "the helpers' env_value must read a quoted CRLF key as backup.sh does"
helper_image="$(eval "$helpers"; printf '%s' "${PG_IMAGE:-}")"
[[ "$helper_image" =~ ^postgres:[^\ ]+@sha256:[0-9a-f]{64}$ ]] || fail "the helpers must give the pinned image, got '$helper_image'"
grep -qF " $helper_image pg_dump " "$TMP_ROOT/happy/calls.log" || fail "the helpers' image must be the one pg_dump runs in"
grep -qF -- "image: $helper_image" "$PINS_SOURCE" || fail "the helpers' image must be the postgres pin of compose.backup.yaml"
pass "--helpers gives the runbook backup.sh's own reader and pinned image, and prints no secret"

new_stack unknown-argument
set +e
LAST_OUTPUT="$(env PATH="$STACK/bin:$PATH" STUB_STATE="$STACK" STACK_DIR="$STACK" bash "$BACKUP_SH" --helper 2>&1)"
LAST_STATUS=$?
set -e
[ "$LAST_STATUS" = 2 ] || fail "a mistyped argument must exit 2, got $LAST_STATUS"
[ ! -s "$STACK/calls.log" ] || fail "a mistyped argument must not start a backup"
grep -q "unknown argument '--helper'" <<< "$LAST_OUTPUT" || fail "the output must name the argument"
pass "a mistyped argument stops before any dump instead of starting a real backup"

# ---------------------------------------------------------------------------------------------------
CASE="the time in a dump's name"
new_stack name-time
run_backup SLOW_RESTORE=1
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
for database in lotro_auth lotro_translation; do
    name="$(basename "$(dump_in r2 "$database")")"
    name_time="${name#"$database-"}"
    name_time="${name_time%.dump.enc}"
    dump_time="$(sed -n "s/^dump-started $database //p" "$STACK/dump-times.log")"
    [[ ! "$name_time" > "$dump_time" ]] \
        || fail "$database: the name's time $name_time is later than the dump's start $dump_time"
done
pass "a dump's name carries a time from before its dump, so a restore redoes everything after it"

CASE="the R2 endpoint"
new_stack r2-endpoint
run_backup BACKUP_S3_ENDPOINT=
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
grep -Eq ' https://0123456789abcdef0123456789abcdef\.eu\.r2\.cloudflarestorage\.com/lotro-backups-prod/lotro_auth/lotro_auth-[0-9]{8}T[0-9]{6}Z\.dump\.enc$' "$STACK/calls.log" \
    || fail "the upload must go to the bucket on the account's EU-jurisdiction R2 host"
pass "without an endpoint override the upload goes to the account's EU R2 host"

CASE="the B2 endpoint"
new_stack b2-endpoint
run_backup BACKUP_B2_ENDPOINT=
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
grep -Eq ' --aws-sigv4 aws:amz:eu-central-003:s3 .* https://s3\.eu-central-003\.backblazeb2\.com/lotro-backups-b2/lotro_auth/lotro_auth-[0-9]{8}T[0-9]{6}Z\.dump\.enc$' "$STACK/calls.log" \
    || fail "the B2 upload must go to the bucket on its region's S3 host, signed for that region"
grep -Eq ' --aws-sigv4 aws:amz:auto:s3 .* https://stub\.invalid/lotro-backups-prod/lotro_auth/' "$STACK/calls.log" \
    || fail "the R2 upload must stay signed for R2's region"
pass "without an endpoint override the B2 upload goes to its region's S3 host, signed for that region"

# ---------------------------------------------------------------------------------------------------
CASE="values as compose reads them"
new_stack quoted
sed -i "s/^BACKUP_ENCRYPTION_KEY=.*/BACKUP_ENCRYPTION_KEY='${ENCRYPTION_KEY}'  /; s/^BACKUP_R2_BUCKET=.*/BACKUP_R2_BUCKET=\"lotro-backups-prod\"/" "$STACK/.env"
sed -i 's/$/\r/' "$STACK/.env"
grep -q "^BACKUP_ENCRYPTION_KEY='" "$STACK/.env" || fail "the case must start from a quoted key"
run_backup
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
translation_object="$(dump_in r2 lotro_translation)"
[ -n "$translation_object" ] || fail "the quoted bucket name must name the bucket without its quotes"
decrypted="$(BACKUP_ENCRYPTION_KEY="$ENCRYPTION_KEY" openssl enc -d -aes-256-cbc -md sha256 -pbkdf2 -iter 600000 \
    -pass env:BACKUP_ENCRYPTION_KEY -in "$translation_object" 2>/dev/null)" || true
[ "$decrypted" = 'PGDMP-archive-of-lotro_translation-zażółć gęślą jaźń' ] \
    || fail "a quoted key in a CRLF file must encrypt under the key without its quotes"
pass "quotes, trailing spaces and CRLF line ends are not part of a value, as in compose"

CASE="a connection string Npgsql accepts"
new_stack npgsql-forms
quoted_password='p;w"x'
sed -i '/^ConnectionStrings__TranslationDatabase=/d' "$STACK/.env"
echo 'ConnectionStrings__TranslationDatabase=Host = ep-calm-1.eu-central-1.aws.neon.tech ; Database = lotro_translation ;User Id=neondb_owner;Password="p;w""x";SSL Mode=Require' >> "$STACK/.env"
run_backup EXPECTED_PGPASSWORD="$quoted_password"
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
grep -q 'PGHOST=ep-calm-1.eu-central-1.aws.neon.tech PGPORT=5432 PGDATABASE=lotro_translation PGUSER=neondb_owner PGSSLMODE=require ' "$STACK/env.log" \
    || fail "spaces around a plain value must not reach libpq"
grep -q 'password-matches lotro_translation' "$STACK/env.log" \
    || fail "a quoted password must keep its ';' and turn a doubled quote into one"
[ -n "$(dump_in r2 lotro_translation)" ] || fail "the object key must hold no space"
pass "spaced plain values are trimmed, and a quoted value keeps its ';' and doubled quotes"

# ---------------------------------------------------------------------------------------------------
CASE="an empty database"
new_stack empty-db
run_backup EMPTY_DB=lotro_translation
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -n "$(dump_in r2 lotro_auth)" ] || fail "the other database must still be backed up"
[ -z "$(dump_in r2 lotro_translation)" ] || fail "an empty database must not be uploaded"
grep -q 'PGDATABASE=lotro_translation' "$STACK/env.log" && fail "an empty database must not be dumped"
metric_untouched || fail "the metric must keep the last good run"
grep -qF 'lotro_translation: translation."Translations" is empty' <<< "$LAST_OUTPUT" \
    || fail "the output must name the table"
pass "an empty database is never dumped, and the metric keeps the last good run"

new_stack missing-table
run_backup MISSING_TABLE_DB=lotro_auth
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -z "$(dump_in r2 lotro_auth)" ] || fail "a database without the table must not be uploaded"
metric_untouched || fail "the metric must keep the last good run"
grep -qF 'lotro_auth: cannot read authsystem."Users"' <<< "$LAST_OUTPUT" || fail "the output must name the table"
grep -q 'is empty' <<< "$LAST_OUTPUT" && fail "a failed query must not be reported as an empty table"
pass "a database whose never-empty table cannot be read fails the run, and says it could not read it"

# ---------------------------------------------------------------------------------------------------
CASE="verify-ca"
new_stack verify-ca
sed -i 's/SSL Mode=VerifyFull/SSL Mode=VerifyCA/' "$STACK/.env"
grep -q 'SSL Mode=VerifyCA' "$STACK/.env" || fail "the case must start from a VerifyCA string"
run_backup
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
grep -q 'PGDATABASE=lotro_translation .* PGSSLMODE=verify-full PGSSLROOTCERT=system' "$STACK/env.log" \
    || fail "VerifyCA must become verify-full against the system CA store, which libpq allows"
pass "a VerifyCA string gets verify-full, the only mode libpq allows with the system CA store"

CASE="the SSL mode libpq gets"
# The password goes over this connection: an unnamed or unknown mode must never reach libpq, whose
# default `prefer` may fall back to plain text. A mode libpq knows passes through as written.
for ssl_case in 'none:require' 'Bogus:require' 'Disable:disable' 'Prefer:prefer'; do
    ssl_written="${ssl_case%%:*}" ssl_expected="${ssl_case#*:}"
    new_stack "ssl-$ssl_written"
    if [ "$ssl_written" = none ]; then
        sed -i 's/;SSL Mode=VerifyFull//' "$STACK/.env"
        grep -qi 'ssl mode' <(grep '^ConnectionStrings__TranslationDatabase=' "$STACK/.env") \
            && fail "the case must start from a string without an SSL mode"
    else
        sed -i "s/SSL Mode=VerifyFull/SSL Mode=$ssl_written/" "$STACK/.env"
    fi
    run_backup
    [ "$LAST_STATUS" = 0 ] || fail "SSL mode '$ssl_written': expected exit 0, got $LAST_STATUS"
    grep -q "PGDATABASE=lotro_translation PGUSER=neondb_owner PGSSLMODE=$ssl_expected PGSSLROOTCERT=<unset>" "$STACK/env.log" \
        || fail "SSL mode '$ssl_written' must reach libpq as $ssl_expected, with no root certificate"
done
pass "no SSL mode or an unknown one becomes require; disable and prefer pass through as written"

CASE="a failed dump"
new_stack failed-dump
run_backup FAIL_DUMP_DB=lotro_auth
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -n "$(dump_in r2 lotro_translation)" ] || fail "the other database must still be backed up"
[ -z "$(dump_in r2 lotro_auth)" ] || fail "nothing may be uploaded for the failed database"
metric_untouched || fail "a failed run must not update the success metric"
grep -q 'lotro_auth: pg_dump failed' <<< "$LAST_OUTPUT" || fail "the output must name the failed database"
pass "the next database is still dumped, and the metric keeps the last good run"

# ---------------------------------------------------------------------------------------------------
CASE="not an archive"
new_stack garbage
run_backup GARBAGE_DUMP_DB=lotro_translation
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -z "$(dump_in r2 lotro_translation)" ] && [ -z "$(dump_in b2 lotro_translation)" ] \
    || fail "a dump that is not an archive must not be uploaded"
metric_untouched || fail "the metric must keep the last good run"
[ ! -s "$STACK/plain-dumps.log" ] || fail "a plain dump must not wait in the work folder while the other database uploads: $(cat "$STACK/plain-dumps.log")"
pass "a dump that pg_restore cannot read is never uploaded, and its plain file is gone before any upload"

CASE="encryption"
new_stack encrypt-fails
run_backup OPENSSL_ENCRYPT_FAILS=1
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
no_dump_anywhere || fail "no dump may be uploaded when encryption fails"
metric_untouched || fail "the metric must keep the last good run"
grep -q 'lotro_auth: encryption failed' <<< "$LAST_OUTPUT" || fail "the output must name the step"
pass "a failed encryption uploads no dump"

new_stack decrypt-differs
run_backup OPENSSL_DECRYPTS_WRONG=1
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
no_dump_anywhere || fail "no dump may be uploaded when the ciphertext does not decrypt to the dump"
metric_untouched || fail "the metric must keep the last good run"
grep -q 'does not decrypt to the dump' <<< "$LAST_OUTPUT" || fail "the output must say why"
pass "ciphertext that does not decrypt to the exact dump is never uploaded"

# ---------------------------------------------------------------------------------------------------
# Each of these breaks one call in one place: R2 and B2 must fail the night alone, and name themselves.
for place in R2 B2; do
    lower="${place,,}"
    other=r2
    [ "$lower" = r2 ] && other=b2

    CASE="a failed upload to $place"
    new_stack "failed-upload-$lower"
    run_backup FAIL_UPLOAD="$lower:*/lotro_translation/*"
    [ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
    metric_untouched || fail "the metric must keep the last good run"
    grep -q "lotro_translation: the upload to $place failed" <<< "$LAST_OUTPUT" || fail "the output must name the step and the place"
    grep -qF "(failed: lotro_translation($place))" <<< "$LAST_OUTPUT" || fail "the summary must name the database and the place"
    [ -n "$(dump_in "$other" lotro_translation)" ] || fail "the other place must still get the dump"
    repo_metric_written || fail "a failed dump upload must not stop the repository copy"
    pass "a refused upload to $place fails the night and names $place, and the other place still gets the dump"

    new_stack "failed-first-upload-$lower"
    run_backup FAIL_UPLOAD="$lower:*/lotro_auth/*"
    [ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
    [ -n "$(dump_in r2 lotro_translation)" ] && [ -n "$(dump_in b2 lotro_translation)" ] \
        || fail "the next database must still land in both places"
    grep -qF "(failed: lotro_auth($place))" <<< "$LAST_OUTPUT" || fail "only the first database may be named as failed"
    pass "after a refused upload of the first database to $place, the next one still lands in both places"

    CASE="a PUT to $place that landed but lost its answer"
    new_stack "landed-answer-lost-$lower"
    run_backup STORE_THEN_FAIL_UPLOAD="$lower:*/lotro_translation/*"
    [ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
    metric_written || fail "an object that landed and reads back right must count"
    grep -q "lotro_translation: the upload to $place reported an error; checking whether the object landed" <<< "$LAST_OUTPUT" \
        || fail "the output must say why it went on"
    pass "a PUT to $place whose answer was lost counts when the read-back gives the bytes that were sent"

    CASE="a wrong read-back from $place"
    new_stack "wrong-get-$lower"
    run_backup WRONG_GET="$lower:*/lotro_auth/*"
    [ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
    metric_untouched || fail "the metric must keep the last good run"
    grep -q "lotro_auth: the object in $place is not what was sent" <<< "$LAST_OUTPUT" || fail "the output must say the object differs"
    [ ! -e "$STACK/backups/work" ] || fail "the downloaded copy must not stay on disk"
    pass "an object in $place whose bytes differ from what was sent fails the night"

    CASE="a failed read-back from $place"
    new_stack "get-fails-$lower"
    run_backup FAIL_GET="$lower:*/lotro_auth/*"
    [ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
    metric_untouched || fail "the metric must keep the last good run"
    grep -q "lotro_auth: the object in $place cannot be read back" <<< "$LAST_OUTPUT" || fail "the output must say why"
    pass "an upload to $place that cannot be read back does not count"
done

# ---------------------------------------------------------------------------------------------------
CASE="missing settings"
new_stack missing
sed -i '/^BACKUP_ENCRYPTION_KEY=/d; /^BACKUP_R2_ACCOUNT_ID=/d' "$STACK/.env"
set +e
LAST_OUTPUT="$(env PATH="$STACK/bin:$PATH" STUB_STATE="$STACK" STACK_DIR="$STACK" bash "$BACKUP_SH" 2>&1)"
LAST_STATUS=$?
set -e
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -q 'BACKUP_ENCRYPTION_KEY BACKUP_R2_ACCOUNT_ID' <<< "$LAST_OUTPUT" || fail "the output must name both missing keys"
[ ! -s "$STACK/calls.log" ] || fail "nothing may be dumped without the settings"
metric_untouched || fail "the metric must keep the last good run"
pass "a missing key stops the run before any dump, and names the key"

new_stack missing-b2
sed -i '/^BACKUP_B2_/d' "$STACK/.env"
run_backup
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -q 'BACKUP_B2_REGION BACKUP_B2_BUCKET BACKUP_B2_ACCESS_KEY_ID BACKUP_B2_SECRET_ACCESS_KEY' <<< "$LAST_OUTPUT" \
    || fail "the output must name all four missing B2 keys"
[ ! -s "$STACK/calls.log" ] || fail "nothing may run without the B2 settings, the R2 upload included"
metric_untouched && repo_metric_untouched || fail "both metrics must keep the last good run"
pass "a box without its B2 keys stops before any dump, R2 included, and names the keys"

CASE="a connection string without a password"
new_stack no-password
sed -i 's/;Password=[^;]*;SSL Mode/;SSL Mode/' "$STACK/.env"
run_backup
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -n "$(dump_in r2 lotro_auth)" ] || fail "the other database must still be backed up"
[ -z "$(dump_in r2 lotro_translation)" ] || fail "nothing may be dumped from an incomplete string"
grep -q 'PGDATABASE=lotro_translation' "$STACK/env.log" && fail "pg_dump must not run for an incomplete string"
metric_untouched || fail "the metric must keep the last good run"
grep -q 'ConnectionStrings__TranslationDatabase needs Host, Database, Username and Password' <<< "$LAST_OUTPUT" \
    || fail "the output must name the key"
pass "a connection string without a password is refused, and the other database is still backed up"

CASE="an empty connection string"
new_stack no-auth-string
sed -i '/^ConnectionStrings__AuthDatabase=/d' "$STACK/.env"
run_backup
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -n "$(dump_in r2 lotro_translation)" ] || fail "the other database must still be backed up"
metric_untouched || fail "the metric must keep the last good run"
grep -q 'has no value for ConnectionStrings__AuthDatabase' <<< "$LAST_OUTPUT" || fail "the output must name the key"
pass "a missing connection string fails the run and names the key"

CASE="a database key with no never-empty table"
new_stack unknown-key
echo "ConnectionStrings__OtherDatabase=Host=ep-calm-1.eu-central-1.aws.neon.tech;Database=lotro_other;Username=neondb_owner;Password=${DB_PASSWORD}" >> "$STACK/.env"
run_backup DATABASE_KEYS='ConnectionStrings__OtherDatabase ConnectionStrings__AuthDatabase'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ -n "$(dump_in r2 lotro_auth)" ] || fail "the other database must still be backed up"
grep -q 'lotro_other' "$STACK/calls.log" "$STACK/env.log" && fail "nothing may run against a database with no row check"
metric_untouched || fail "the metric must keep the last good run"
grep -q 'ConnectionStrings__OtherDatabase names no table that must have rows' <<< "$LAST_OUTPUT" \
    || fail "the output must name the key"
pass "a database key with no never-empty table is refused before anything runs against it"

CASE="no .env"
new_stack no-env
rm -f "$STACK/.env"
run_backup
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
pass "a missing .env stops the run"

CASE="an unreadable .env"
if [ "$(id -u)" = 0 ]; then
    printf '- [%s] skipped: root reads any file\n' "$CASE"
else
    new_stack unreadable
    chmod 000 "$STACK/.env"
    run_backup
    chmod 600 "$STACK/.env"
    [ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
    [ ! -s "$STACK/calls.log" ] || fail "nothing may be dumped"
    grep -q 'is not readable by' <<< "$LAST_OUTPUT" || fail "the output must name the cause"
    pass "an .env the user cannot read stops the run and says so"
fi

CASE="a missing tool"
new_stack no-flock
mkdir -p "$STACK/sandbox"
for tool in sed head id cmp; do ln -s "$(command -v "$tool")" "$STACK/sandbox/$tool"; done
set +e
LAST_OUTPUT="$(env PATH="$STACK/bin:$STACK/sandbox" STUB_STATE="$STACK" STACK_DIR="$STACK" \
    BACKUP_S3_ENDPOINT='https://stub.invalid' "$BASH" "$BACKUP_SH" 2>&1)"
LAST_STATUS=$?
set -e
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -q "'flock' is not installed" <<< "$LAST_OUTPUT" || fail "the output must name the tool"
[ ! -s "$STACK/calls.log" ] || fail "nothing may be dumped"
pass "a missing tool stops the run before any dump, and names the tool"

# ---------------------------------------------------------------------------------------------------
# The images come from compose.backup.yaml, which Dependabot moves (#1739). A file the box lacks or
# that names an image in a way backup.sh cannot trust stops the night loudly: the alert reads the
# metric, and a quiet fallback to another image is what the pins file exists to prevent.
CASE="the pins file"
new_stack no-pins
rm -f "$STACK/compose.backup.yaml"
run_backup
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -q 'compose.backup.yaml is missing or cannot be read' <<< "$LAST_OUTPUT" || fail "the output must name the file"
[ ! -s "$STACK/calls.log" ] || fail "nothing may run without the pins"
metric_untouched && repo_metric_untouched || fail "both metrics must keep the last good run"
pass "a missing pins file stops the run before any dump or clone, and names the file"

new_stack no-postgres-pin
sed -i '/image: postgres:/d' "$STACK/compose.backup.yaml"
run_backup
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -qF "has 0 'image: postgres:…' lines" <<< "$LAST_OUTPUT" || fail "the output must say which pin is missing"
[ ! -s "$STACK/calls.log" ] || fail "nothing may run without the postgres pin"
pass "a pins file without the postgres pin stops the run before anything runs"

new_stack two-git-pins
grep 'image: alpine/git:' "$PINS_SOURCE" >> "$STACK/compose.backup.yaml"
run_backup
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -qF "has 2 'image: alpine/git:…' lines" <<< "$LAST_OUTPUT" || fail "the output must say the git pin is doubled"
[ ! -s "$STACK/calls.log" ] || fail "nothing may run with a doubled pin"
pass "two git pins stop the run, so a pin is never picked by its order in the file"

new_stack tag-only-pin
sed -i 's/\(image: postgres:[^@]*\)@sha256:[0-9a-f]*/\1/' "$STACK/compose.backup.yaml"
run_backup
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -qF 'which is not postgres:<tag>@sha256:<digest>' <<< "$LAST_OUTPUT" || fail "the output must say the pin has no digest"
[ ! -s "$STACK/calls.log" ] || fail "no container may get the prod password from an image without a digest"
pass "a postgres pin without a digest stops the run, because that container gets the prod password"

new_stack crlf-pins
sed -i 's/$/\r/' "$STACK/compose.backup.yaml"
run_backup
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
postgres_pin="$(grep -oE 'postgres:[^[:space:]]+' "$PINS_SOURCE")"
grep -qF " $postgres_pin pg_dump " "$STACK/calls.log" || fail "pg_dump must run in the pinned image"
pass "a pins file with Windows line ends gives the same pins"

new_stack helpers-no-pins
rm -f "$STACK/compose.backup.yaml"
set +e
LAST_OUTPUT="$(env PATH="$STACK/bin:$PATH" STUB_STATE="$STACK" STACK_DIR="$STACK" bash "$BACKUP_SH" --helpers 2>&1)"
LAST_STATUS=$?
set -e
[ "$LAST_STATUS" = 2 ] || fail "expected exit 2, got $LAST_STATUS"
grep -q 'PG_IMAGE=' <<< "$LAST_OUTPUT" && fail "--helpers must give the runbook no image when the pins file is missing"
pass "--helpers gives the runbook no image when the pins file is missing"

# ---------------------------------------------------------------------------------------------------
CASE="the lock"
new_stack locked
exec 8>"$STACK/backups/.lock"
flock -n 8
run_backup
exec 8>&-
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
[ ! -s "$STACK/calls.log" ] || fail "a second run must not dump anything"
grep -q 'another run holds' <<< "$LAST_OUTPUT" || fail "the output must say why"
pass "a run that finds the lock taken does nothing"

CASE="a killed run's leftovers"
new_stack leftovers
mkdir -p "$STACK/backups/work"
echo 'plain dump from a killed run' > "$STACK/backups/work/lotro_auth.dump"
run_backup
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
[ ! -e "$STACK/backups/work" ] || fail "the leftovers must be swept"
pass "a plain dump that a killed run left behind is removed"

new_stack repo-leftovers
mkdir -p "$STACK/backups/repo-work/repo.git"
run_backup
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
[ ! -e "$STACK/backups/repo-work" ] || fail "the leftovers must be swept"
pass "a clone that a killed run left behind is removed"

# ---------------------------------------------------------------------------------------------------
CASE="the repository copy"
new_stack repo-clone-fails
run_backup FAIL_GIT='LotroKoniecDev.wiki.git'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
metric_written || fail "a failed repository copy must not touch the database metric"
repo_metric_untouched || fail "the repository metric must keep the last good run"
grep -q 'wiki: git clone failed' <<< "$LAST_OUTPUT" && grep -q 'the repository copy failed' <<< "$LAST_OUTPUT" \
    || fail "the output must name the step and the copy"
[ ! -e "$STACK/backups/repo-work" ] || fail "the work folder must be gone after a failed copy"
pass "a failed clone fails the night and keeps the repository metric, while the database metric is written"

new_stack repo-first-fails
run_backup FAIL_GIT='LotroKoniecDev.git /work/repo.git'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
repo_metric_untouched || fail "the repository metric must keep the last good run"
[ -z "$(bundle_in_b2 repo)" ] || fail "nothing may be uploaded for the repository that failed"
[ -n "$(bundle_in_b2 wiki)" ] || fail "the wiki must still be copied after the repository failed"
grep -q 'repo: git clone failed' <<< "$LAST_OUTPUT" || fail "the output must name the repository"
pass "a failed clone of the repository does not stop the copy of the wiki"

new_stack repo-bundle-fails
run_backup FAIL_GIT='bundle create'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
repo_metric_untouched || fail "the repository metric must keep the last good run"
[ -z "$(bundle_in_b2 repo)" ] && [ -z "$(bundle_in_b2 wiki)" ] || fail "no bundle may be uploaded when bundle create fails"
grep -q 'repo: git bundle create failed' <<< "$LAST_OUTPUT" || fail "the output must name the step"
pass "a failed bundle create uploads nothing and keeps the repository metric"

new_stack repo-verify-fails
run_backup FAIL_GIT='bundle verify'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
repo_metric_untouched || fail "the repository metric must keep the last good run"
[ -z "$(bundle_in_b2 repo)" ] || fail "a bundle that does not verify must not be uploaded"
grep -q 'repo: the bundle does not verify' <<< "$LAST_OUTPUT" || fail "the output must name the step"
pass "a bundle that does not verify is never uploaded"

new_stack repo-wrong-get
run_backup WRONG_GET='b2:*/repo/*'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
repo_metric_untouched || fail "the repository metric must keep the last good run"
grep -q 'repo: the object in B2 is not what was sent' <<< "$LAST_OUTPUT" || fail "the output must say the bundle differs"
pass "a bundle whose bytes in B2 differ from what was sent fails the copy"

new_stack repo-upload-fails
run_backup FAIL_UPLOAD='b2:*/wiki/*'
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
metric_written || fail "a failed bundle upload must not touch the database metric"
repo_metric_untouched || fail "the repository metric must keep the last good run"
grep -q 'wiki: the upload to B2 failed' <<< "$LAST_OUTPUT" || fail "the output must name the step"
pass "a refused bundle upload fails the night and keeps the repository metric"

new_stack repo-after-failed-dump
run_backup FAIL_DUMP_DB=lotro_auth
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
metric_untouched || fail "the database metric must keep the last good run"
repo_metric_written || fail "a failed dump must not stop the repository copy"
[ -n "$(bundle_in_b2 repo)" ] && [ -n "$(bundle_in_b2 wiki)" ] || fail "the bundles must land after a failed dump"
pass "a night with a failed dump still copies the repository and the wiki"

new_stack newer-run-during-copy
run_backup NEWER_RUN_DURING_CLONE=1
[ "$LAST_STATUS" = 0 ] || fail "expected exit 0, got $LAST_STATUS"
[ -f "$STACK/backups/work/marker" ] || fail "this run's exit must not remove the work folder of a run that started after it"
pass "a run that starts during the repository copy keeps its database work folder when this run ends"

new_stack repo-locked
mkdir -p "$STACK/backups/repo-work"
echo 'the other run is writing here' > "$STACK/backups/repo-work/marker"
exec 8>"$STACK/backups/.repo.lock"
flock -n 8
run_backup
exec 8>&-
[ "$LAST_STATUS" = 1 ] || fail "expected exit 1, got $LAST_STATUS"
metric_written || fail "a held repository lock must not stop the database copy"
repo_metric_untouched || fail "the repository metric must keep the last good run"
[ -f "$STACK/backups/repo-work/marker" ] || fail "the run that holds the lock must keep its work folder"
grep -q 'alpine/git' "$STACK/calls.log" && fail "no git may run while another run holds the repository lock"
grep -q 'another run holds .*\.repo\.lock; the repository and the wiki were not copied' <<< "$LAST_OUTPUT" \
    || fail "the output must say why"
pass "a run that finds the repository lock taken leaves the other run's folder alone and still backs up the databases"

printf '\nhetzner-backup: %d checks passed\n' "$cases"
