#!/usr/bin/env bash
# Offline self-test for scripts/ci/check-stack-files.sh, the check of the files that compose and Caddy
# read (#1005).
#
# Each case builds a scratch repo root with a copy of the script, small compose files, env templates
# and Caddyfiles, and puts a stub `docker` first on PATH. The stub writes down every call and fakes
# what compose, Docker or Caddy would answer. So this test proves the script's own decisions (which
# file it renders with which template, which required names get a dummy value, when it must not start
# Caddy, which exit code wins). Whether the real files are good is the job of the script itself, which
# pr-verify and CI run right after the self-tests.
#
# Like the script, it has no .ps1 twin. It needs no Docker, so it runs in the container that
# scripts/run-script-checks.sh uses on Windows.
# shellcheck disable=SC2016 # compose text holds `${` that must stay literal.
set -uo pipefail
export LC_ALL=C

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
REPO_ROOT="$(CDPATH='' cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)"
SCRIPT="$REPO_ROOT/scripts/ci/check-stack-files.sh"

TMP_ROOT="$(mktemp -d)" || exit 1
TMP_ROOT="$(CDPATH='' cd -- "$TMP_ROOT" && pwd -P)" || exit 1
[ -d "$TMP_ROOT" ] || exit 1
trap 'rm -rf "${TMP_ROOT:?}"' EXIT

SERVER_IMAGE='caddy:2.0.1-alpine@sha256:1111111111111111111111111111111111111111111111111111111111111111'
PARITY_IMAGE='caddy:2.0.2-alpine@sha256:2222222222222222222222222222222222222222222222222222222222222222'

cases=0
failures=0
CASE=''
TREE=''
LAST_OUTPUT=''
LAST_STATUS=0
export STUB_LOG=''

# The stub `docker`. The variables a case sets steer it:
#   STUB_INFO_FAIL, STUB_COMPOSE_VERSION_FAIL    the tool check fails
#   STUB_RENDER_FAIL=<file>, STUB_RENDER_WARN=<file>
#                                                `config --quiet` fails for that file, or only warns
#   STUB_RENDER_PROFILES=<none|all>              … only with these profiles on
#   STUB_IMAGES_FAIL=<file>                      `config --images` fails for that file
#   STUB_IMAGE_PRESENT                           the Caddy images are on the machine
#   STUB_PULL_FAIL=<text in the image ref>       `docker pull` fails for that image
#   STUB_SERVER_CADDY_EXIT=<code>, STUB_PARITY_CADDY_EXIT=<code>
#                                                that `caddy validate` run ends with the code
# It writes each call to $STUB_LOG, with the values the script gave to the names the cases use.
mkdir "$TMP_ROOT/bin"
cat > "$TMP_ROOT/bin/docker" <<'STUB'
#!/usr/bin/env bash
values=''
for name in COMPOSE_PROFILES REQUIRED_SET REQUIRED_BLANK REQUIRED_MISSING OPTIONAL_BLANK PROD_BLANK; do
    values="$values $name=${!name-<unset>}"
done
printf '%s |%s\n' "$*" "$values" >> "$STUB_LOG"

case "$1" in
    info) [ -z "${STUB_INFO_FAIL:-}" ]; exit ;;
    image) [ -n "${STUB_IMAGE_PRESENT:-}" ]; exit ;;
    pull)
        if [ -n "${STUB_PULL_FAIL:-}" ] && [[ "$2" == *"$STUB_PULL_FAIL"* ]]; then
            echo 'stub: toomanyrequests' >&2
            exit 1
        fi
        exit 0
        ;;
    run)
        # The certificate must be there, with a name in it, before Caddy starts.
        for arg in "$@"; do
            if [[ "$arg" == *dst=/etc/caddy/certs,* ]]; then
                folder="${arg#type=bind,src=}"
                folder="${folder%%,dst=*}"
                [ -s "$folder/proxy.key" ] || { echo 'stub: no key' >&2; exit 1; }
                subject="$(openssl x509 -noout -subject -in "$folder/proxy.crt")"
                [[ "$subject" == *lotro.test* ]] || { echo 'stub: certificate has no names' >&2; exit 1; }
            fi
        done
        if [ -n "${STUB_PARITY_CADDY_EXIT:-}" ]; then echo 'stub: the parity Caddy failed' >&2; fi
        exit "${STUB_PARITY_CADDY_EXIT:-0}"
        ;;
esac

[ "$1" = compose ] || { echo "stub: unexpected call: $*" >&2; exit 99; }
if [ "$2" = version ]; then [ -z "${STUB_COMPOSE_VERSION_FAIL:-}" ]; exit; fi

# `docker compose [--profile <p>] -f <file> [-f <override>] --env-file <template> <verb> …`
shift
file=''
override=''
profiles=none
while [ "$#" -gt 0 ]; do
    case "$1" in
        --profile) profiles=all; shift 2 ;;
        --env-file) shift 2 ;;
        -f) if [ -z "$file" ]; then file="$2"; else override="$2"; fi; shift 2 ;;
        *) break ;;
    esac
done
case "$1 ${2-}" in
    'config --quiet')
        [ "${STUB_RENDER_PROFILES:-$profiles}" = "$profiles" ] || exit 0
        if [ "${STUB_RENDER_FAIL:-}" = "$file" ]; then echo "stub: additional properties 'mem_limt' not allowed" >&2; exit 1; fi
        if [ "${STUB_RENDER_WARN:-}" = "$file" ]; then
            echo 'level=warning msg="The \"POSTGRES_PASWORD\" variable is not set. Defaulting to a blank string."' >&2
        fi
        ;;
    'config --images')
        if [ "${STUB_IMAGES_FAIL:-}" = "$file" ]; then echo 'stub: cannot list the images' >&2; exit 1; fi
        sed -n 's/^ *image: //p' "$file"
        ;;
    'run --rm')
        printf 'override: %s\n' "$(tr -s ' \n' ' ' < "$override")" >> "$STUB_LOG"
        if [ -n "${STUB_SERVER_CADDY_EXIT:-}" ]; then echo 'stub: the server Caddy failed' >&2; fi
        exit "${STUB_SERVER_CADDY_EXIT:-0}"
        ;;
    *) echo "stub: unexpected compose call: $*" >&2; exit 99 ;;
esac
STUB
chmod +x "$TMP_ROOT/bin/docker"

# new_tree <case name>: a healthy scratch repo root, an empty call log, and no stub variable set.
new_tree() {
    CASE="$1"
    TREE="$(mktemp -d "$TMP_ROOT/tree.XXXXXX")" || exit 1
    STUB_LOG="$TREE.log"
    : > "$STUB_LOG"
    mkdir -p "$TREE/scripts/ci" "$TREE/.docker/hetzner" "$TREE/.docker/caddy" || exit 1
    cp "$SCRIPT" "$TREE/scripts/ci/" || exit 1
    # The proxy and its validate service share one image, so compose lists it twice. The api image
    # only looks like Caddy's.
    cat > "$TREE/compose.hetzner.yaml" <<YAML
services:
  api:
    image: ghcr.io/koniecdev/caddy:latest
    environment:
      A: \${REQUIRED_SET:?must be set}
      B: \${REQUIRED_BLANK:?must be set}
      C: \${REQUIRED_MISSING:?must be set}
      D: \${OPTIONAL_BLANK:-default}
  caddy:
    image: ${SERVER_IMAGE}
  caddy-validate:
    image: ${SERVER_IMAGE}
YAML
    printf 'REQUIRED_SET=from-the-template\nREQUIRED_BLANK=\nOPTIONAL_BLANK=\n' > "$TREE/.env.hetzner.example"
    printf 'services:\n  api:\n    environment:\n      A: ${PROD_BLANK:?must be set}\n  caddy:\n    image: %s\n' "$PARITY_IMAGE" \
        > "$TREE/compose.prod.yaml"
    printf 'PROD_BLANK=\n' > "$TREE/.env.prod.example"
    printf 'services:\n  db:\n    image: postgres:18\n' > "$TREE/compose.yaml"
    printf 'POSTGRES_PASSWORD=changeme\n' > "$TREE/.env.example"
    printf 'services:\n  dump:\n    image: postgres:18\n' > "$TREE/compose.backup.yaml"
    printf 'app {\n}\n' > "$TREE/.docker/hetzner/Caddyfile"
    printf 'app {\n}\n' > "$TREE/.docker/caddy/Caddyfile"
}

# run_check [<VAR=value>…]: runs the scratch copy from another folder, with the stub docker.
run_check() {
    LAST_STATUS=0
    LAST_OUTPUT="$(cd / && env PATH="$TMP_ROOT/bin:$PATH" "$@" "$TREE/scripts/ci/check-stack-files.sh" 2>&1)" || LAST_STATUS=$?
}

# check <description> <command>…: the case passes when the command does.
check() {
    local description="$1"
    shift
    cases=$((cases + 1))
    if "$@"; then
        printf 'PASS  [%s] %s\n' "$CASE" "$description"
    else
        failures=$((failures + 1))
        printf 'FAIL  [%s] %s (exit %s)\n' "$CASE" "$description" "$LAST_STATUS"
        printf '%s\n' "--- output" "$LAST_OUTPUT" "--- docker calls" "$(< "$STUB_LOG")" | sed 's/^/        /'
    fi
}

exits_with() { [ "$LAST_STATUS" -eq "$1" ]; }
says() { grep -qF -- "$1" <<< "$LAST_OUTPUT"; }
says_not() { ! says "$1"; }
called() { grep -qF -- "$1" "$STUB_LOG"; }
called_not() { ! called "$1"; }
called_times() { [ "$(grep -cF -- "$2" "$STUB_LOG")" -eq "$1" ]; }
# Neither `docker run` nor `docker compose … run`.
starts_no_container() { ! grep -qE '^run |^compose .* run ' "$STUB_LOG"; }

# ── 1. Healthy files ──────────────────────────────────────────────────────────────────────────
new_tree 'healthy'
run_check
check 'exits 0' exits_with 0
check 'renders each compose file twice' called_times 8 'config --quiet'
for pair in compose.yaml:.env.example compose.hetzner.yaml:.env.hetzner.example compose.prod.yaml:.env.prod.example compose.backup.yaml:/dev/null; do
    check "renders ${pair%%:*} with ${pair#*:} and every profile on" called "compose --profile * -f ${pair%%:*} --env-file ${pair#*:} config --quiet"
    check "renders ${pair%%:*} with ${pair#*:} and no profile on, whatever the template says" called "compose -f ${pair%%:*} --env-file ${pair#*:} config --quiet | COMPOSE_PROFILES= "
done
check 'lists the server images with every profile on, caddy-validate has one' called 'compose --profile * -f compose.hetzner.yaml --env-file .env.hetzner.example config --images'
check 'pulls the image the server stack pins' called "pull $SERVER_IMAGE"
check 'pulls the image the parity stack pins' called "pull $PARITY_IMAGE"
check 'validates the server Caddyfile through the service the deploy runs' called '--env-file .env.hetzner.example run --rm --no-deps caddy-validate'
check 'the override moves only the log driver of that service' called 'override: services: caddy-validate: logging: driver: json-file'
check 'validates the parity Caddyfile with the parity image' called "$PARITY_IMAGE caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile"
check 'starts it without a network and removes it' called 'run --rm --network none --mount'
check 'mounts the certificate folder' called 'certs,dst=/etc/caddy/certs,readonly'
check 'mounts the parity Caddyfile' called "src=$TREE/.docker/caddy/Caddyfile,dst=/etc/caddy/Caddyfile,readonly"
check 'says that a file has no template' says 'compose.backup.yaml renders (env template: none, there is no .env.backup.example)'
check 'says nothing about a failure' says_not 'failed with exit'

new_tree 'a compose file with the .yml ending'
printf 'services: {}\n' > "$TREE/compose.extra.yml"
printf 'A=1\n' > "$TREE/.env.extra.example"
run_check
check 'exits 0' exits_with 0
check 'renders it with its template' called '-f compose.extra.yml --env-file .env.extra.example config --quiet'

new_tree 'the images are on the machine'
run_check STUB_IMAGE_PRESENT=1
check 'exits 0' exits_with 0
check 'pulls nothing' called_not 'pull '
check 'still validates the server Caddyfile' called 'run --rm --no-deps caddy-validate'
check 'still validates the parity Caddyfile' called 'caddy validate --config'

# ── 2. Dummy values for required names ────────────────────────────────────────────────────────
new_tree 'dummy values'
run_check
check 'a required name the template leaves blank gets a dummy, in all four calls' called_times 4 'REQUIRED_BLANK=1'
check 'a required name the template sets keeps the template value' called_not 'REQUIRED_SET=1'
check 'a required name the template does not have gets none' called_not 'REQUIRED_MISSING=1'
check 'an optional blank name gets none' called_not 'OPTIONAL_BLANK=1'
check 'the parity stack gets its own dummy, in all three calls' called_times 3 'REQUIRED_BLANK=<unset> REQUIRED_MISSING=<unset> OPTIONAL_BLANK=<unset> PROD_BLANK=1'

new_tree 'a required name that the template only mentions'
printf '# REQUIRED_MISSING=\nOTHER_REQUIRED_MISSING=\n' >> "$TREE/.env.hetzner.example"
run_check
check 'a commented-out line and a longer name give no dummy' called_not 'REQUIRED_MISSING=1'

# ── 3. A broken file: exit 1 ──────────────────────────────────────────────────────────────────
new_tree 'a compose file that does not render'
run_check STUB_RENDER_FAIL=compose.hetzner.yaml
check 'exits 1' exits_with 1
check 'names the file and its template' says 'compose.hetzner.yaml does not render (env template: .env.hetzner.example, profiles: none)'
check "prints compose's own message" says "additional properties 'mem_limt' not allowed"
check 'renders it once, and still renders the other files twice' called_times 7 'config --quiet'
check 'does not start its Caddy' called_not 'caddy-validate'
check 'says that its Caddyfile was not checked' says '.docker/hetzner/Caddyfile was not checked'
check 'still validates the other Caddyfile' called "$PARITY_IMAGE caddy validate"
check 'ends with what its exit code means' says 'check-stack-files: failed with exit 1 (1 = a file did not pass'

new_tree 'an error that shows only with a profile on'
run_check STUB_RENDER_FAIL=compose.prod.yaml STUB_RENDER_PROFILES=all
check 'exits 1' exits_with 1
check 'says which render failed' says 'compose.prod.yaml does not render (env template: .env.prod.example, profiles: all)'
check 'does not call the file good' says_not 'OK    compose.prod.yaml renders'
check 'does not start its Caddy' called_not 'caddy validate --config'

new_tree 'a misspelt variable name'
run_check STUB_RENDER_WARN=compose.yaml
check 'exits 1, although compose only warns' exits_with 1
check 'names the file and its template' says 'compose.yaml uses a variable that nothing sets (env template: .env.example, profiles: none)'
check "prints compose's own message" says 'POSTGRES_PASWORD'

new_tree 'a misspelt variable name in the server file'
run_check STUB_RENDER_WARN=compose.hetzner.yaml
check 'exits 1' exits_with 1
check 'does not start its Caddy' called_not 'caddy-validate'
check 'says that its Caddyfile was not checked' says '.docker/hetzner/Caddyfile was not checked'

new_tree 'a warning that shows only with a profile on'
run_check STUB_RENDER_WARN=compose.prod.yaml STUB_RENDER_PROFILES=all
check 'exits 1' exits_with 1
check 'says which render warned' says 'compose.prod.yaml uses a variable that nothing sets (env template: .env.prod.example, profiles: all)'

new_tree 'a broken server Caddyfile'
run_check STUB_SERVER_CADDY_EXIT=1
check 'exits 1' exits_with 1
check 'names the Caddyfile and the image' says '.docker/hetzner/Caddyfile did not pass caddy validate in caddy:2.0.1-alpine'
check "prints Caddy's own message" says 'stub: the server Caddy failed'
check 'still validates the parity Caddyfile' says 'OK    .docker/caddy/Caddyfile is valid'

new_tree 'a broken parity Caddyfile'
run_check STUB_PARITY_CADDY_EXIT=1
check 'exits 1' exits_with 1
check 'names the Caddyfile and the image' says '.docker/caddy/Caddyfile did not pass caddy validate in caddy:2.0.2-alpine'
check "prints Caddy's own message" says 'stub: the parity Caddy failed'

new_tree 'a Caddy that ran and failed with the last code below the ones of Docker'
run_check STUB_PARITY_CADDY_EXIT=124
check 'exits 1' exits_with 1
check 'blames the Caddyfile' says '.docker/caddy/Caddyfile did not pass caddy validate in caddy:2.0.2-alpine'

# ── 4. A file that could not be checked: exit 2, never 0 ──────────────────────────────────────
new_tree 'a failed pull'
run_check STUB_PULL_FAIL=caddy:
check 'exits 2' exits_with 2
check 'names the image' says "cannot get the image $SERVER_IMAGE"
check "prints Docker's own message" says 'toomanyrequests'
check 'starts no container' starts_no_container
check 'ends with what its exit code means' says 'check-stack-files: failed with exit 2 (1 = a file did not pass, 2 = a file could not be checked)'

new_tree 'a failed pull of one image'
run_check "STUB_PULL_FAIL=$SERVER_IMAGE"
check 'exits 2' exits_with 2
check 'still validates the other Caddyfile' says 'OK    .docker/caddy/Caddyfile is valid'

new_tree 'a broken file and a failed pull'
run_check STUB_PULL_FAIL=caddy: STUB_RENDER_FAIL=compose.backup.yaml
check 'a later 2 beats the 1' exits_with 2
check 'prints the broken file' says 'compose.backup.yaml does not render'
check 'prints the image' says 'cannot get the image'

new_tree 'a failed pull and a broken file'
run_check "STUB_PULL_FAIL=$SERVER_IMAGE" STUB_PARITY_CADDY_EXIT=1
check 'a later 1 does not lower the 2' exits_with 2

new_tree 'Docker cannot start the parity Caddy'
run_check STUB_PARITY_CADDY_EXIT=125
check 'exits 2' exits_with 2
check 'does not blame the Caddyfile' says '.docker/caddy/Caddyfile was not checked, because Caddy did not start or was stopped (exit 125)'
check "prints Docker's own message" says 'stub: the parity Caddy failed'

new_tree 'a signal stops the server Caddy'
run_check STUB_SERVER_CADDY_EXIT=137
check 'exits 2' exits_with 2
check 'does not blame the Caddyfile' says '.docker/hetzner/Caddyfile was not checked, because Caddy did not start or was stopped (exit 137)'

new_tree 'the images of a file cannot be listed'
run_check STUB_IMAGES_FAIL=compose.prod.yaml
check 'exits 2' exits_with 2
check 'names the file' says 'compose.prod.yaml: compose cannot list its images'
check "prints compose's own message" says 'stub: cannot list the images'
check 'does not validate that Caddyfile' called_not 'caddy validate --config'

new_tree 'two different Caddy images in one file'
printf '  second:\n    image: %s\n' "$PARITY_IMAGE" >> "$TREE/compose.hetzner.yaml"
run_check
check 'exits 2' exits_with 2
check 'says what it expected' says 'compose.hetzner.yaml: expected exactly one Caddy image'
check 'does not validate that Caddyfile' called_not 'caddy-validate'

new_tree 'no Caddy image in a file'
printf 'services:\n  proxy:\n    image: nginx:1\n' > "$TREE/compose.prod.yaml"
run_check
check 'exits 2' exits_with 2
check 'says what it expected' says 'compose.prod.yaml: expected exactly one Caddy image'
check 'does not validate that Caddyfile' called_not 'caddy validate --config'

for tool in STUB_INFO_FAIL STUB_COMPOSE_VERSION_FAIL; do
    new_tree "$tool"
    run_check "$tool=1"
    check 'exits 2' exits_with 2
    check 'renders nothing' called_not 'config --quiet'
done

for file in compose.hetzner.yaml compose.prod.yaml .docker/hetzner/Caddyfile .docker/caddy/Caddyfile; do
    new_tree "missing: $file"
    rm "${TREE:?}/${file:?}"
    run_check
    check 'exits 2' exits_with 2
    check 'names it' says "$file is missing"
    check 'starts no container' starts_no_container
done

new_tree 'no compose file at all'
rm "${TREE:?}"/compose*.yaml
run_check
check 'exits 2' exits_with 2
check 'says so' says 'found no compose file'

new_tree 'a Caddyfile the script does not know'
mkdir "$TREE/.docker/new"
printf 'app {\n}\n' > "$TREE/.docker/new/Caddyfile"
run_check
check 'exits 2' exits_with 2
check 'names it' says '.docker/new/Caddyfile is a Caddyfile this script does not know'

# Root reads every file, so these cases mean nothing there.
if [ "$(id -u)" -ne 0 ]; then
    for file in compose.yaml .env.example .docker/caddy/Caddyfile; do
        new_tree "unreadable: $file"
        chmod 000 "$TREE/$file"
        run_check
        check 'exits 2' exits_with 2
        check 'names it' says "$file cannot be read"
    done
fi

# A stub in front of the real openssl or mktemp.
mkdir "$TMP_ROOT/no-openssl" "$TMP_ROOT/no-certificate" "$TMP_ROOT/no-mktemp"
printf '#!/usr/bin/env bash\nexit 127\n' > "$TMP_ROOT/no-openssl/openssl"
printf '#!/usr/bin/env bash\n[ "$1" = version ] && exit 0\necho "stub: no entropy" >&2\nexit 1\n' > "$TMP_ROOT/no-certificate/openssl"
printf '#!/usr/bin/env bash\nexit 1\n' > "$TMP_ROOT/no-mktemp/mktemp"
chmod +x "$TMP_ROOT/no-openssl/openssl" "$TMP_ROOT/no-certificate/openssl" "$TMP_ROOT/no-mktemp/mktemp"

new_tree 'openssl does not work'
run_check "PATH=$TMP_ROOT/no-openssl:$TMP_ROOT/bin:$PATH"
check 'exits 2' exits_with 2
check 'says so' says 'openssl does not work'

new_tree 'the certificate cannot be made'
run_check "PATH=$TMP_ROOT/no-certificate:$TMP_ROOT/bin:$PATH"
check 'exits 2' exits_with 2
check "prints openssl's own message" says 'stub: no entropy'
check 'starts no container' starts_no_container

new_tree 'no temporary folder'
run_check "PATH=$TMP_ROOT/no-mktemp:$TMP_ROOT/bin:$PATH"
check 'exits 2' exits_with 2
check 'says so' says 'cannot make its temporary files'

# ── 5. It leaves nothing behind ───────────────────────────────────────────────────────────────
new_tree 'clean-up'
mkdir "$TREE.tmp"
run_check "TMPDIR=$TREE.tmp"
check 'exits 0' exits_with 0
check 'removes its temporary folder, which holds the certificate key' test -z "$(ls -A "$TREE.tmp")"

new_tree 'clean-up after a broken file'
mkdir "$TREE.tmp"
run_check "TMPDIR=$TREE.tmp" STUB_PARITY_CADDY_EXIT=1
check 'exits 1' exits_with 1
check 'removes its temporary folder too' test -z "$(ls -A "$TREE.tmp")"

new_tree 'clean-up after a check that could not run'
mkdir "$TREE.tmp"
run_check "TMPDIR=$TREE.tmp" "PATH=$TMP_ROOT/no-certificate:$TMP_ROOT/bin:$PATH"
check 'exits 2' exits_with 2
check 'removes its temporary folder too' test -z "$(ls -A "$TREE.tmp")"

echo
if [ "$failures" -gt 0 ]; then
    printf '%s of %s checks FAILED\n' "$failures" "$cases"
    exit 1
fi
printf 'All %s checks passed\n' "$cases"
