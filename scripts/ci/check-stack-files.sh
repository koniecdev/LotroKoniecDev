#!/usr/bin/env bash
# Checks the files that compose and Caddy read (#1005): every compose file in the repo root and both
# Caddyfiles. Without it a typo there is found first by the deploy script on the server, after
# the merge, and every later deploy stops at the same step until main is fixed.
#
#   * It renders each compose file with its committed env template (compose.yaml with .env.example,
#     compose.<x>.yaml with .env.<x>.example). It does so twice, with no service profile on and with
#     all of them on. A service that needs one behind a profile breaks only the first render. A
#     network, a volume or a service that the file does not define, and that only a service behind a
#     profile needs, breaks only the second.
#   * It validates the servers' Caddyfile with the service the deploy uses (caddy-validate), and the
#     parity stack's Caddyfile with the image compose.prod.yaml pins.
#
# A required variable (`${NAME:?…}`) whose line in the template is exactly `NAME=` gets a dummy value
# here. One that the template does not name gets none, so compose fails with its own message (all but
# COMPOSE_PROJECT_NAME, which compose then takes from the folder name).
#
# What a green run does not say:
#   * that the paths the services mount exist: compose looks at them only when it starts a service;
#   * that a new Caddy version is safe to run, because nothing here sends traffic through it (#988);
#   * that the template sets a name your own shell exports, because the shell's value wins. CI exports
#     none of them.
#
# Exit codes, the highest one wins: 0 = every file is good, 1 = a file did not pass, 2 = a file could
# not be checked (no Docker, a missing file, an image that cannot be pulled, a parity Caddy that cannot
# start). The servers' Caddy gives 1 when it cannot start, because `compose run` answers 1 then.
#
# It needs a real Docker, so run it directly on Linux or macOS, never through
# scripts/run-script-checks.sh: the container that runner uses on Windows has no Docker. On Windows
# only CI runs it. That is why it has no .ps1 twin.
set -euo pipefail
export LC_ALL=C

readonly SERVER_COMPOSE='compose.hetzner.yaml'
readonly SERVER_CADDYFILE='.docker/hetzner/Caddyfile'
readonly PARITY_COMPOSE='compose.prod.yaml'
readonly PARITY_CADDYFILE='.docker/caddy/Caddyfile'
# A number, because one required variable is an oom_score_adj.
readonly DUMMY_VALUE='1'

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
REPO_ROOT="$(CDPATH='' cd -- "$(dirname -- "$0")/../.." && pwd -P)"
cd -- "$REPO_ROOT"

exit_code=0
# The dummy values of the compose file that is being checked, as NAME=value.
dummies=()
tmp=''
trap '[ -z "$tmp" ] || rm -rf "$tmp"' EXIT

stop() {
    printf 'check-stack-files: %s\n' "$1" >&2
    exit 2
}

# report <exit code> <message> [<output of the tool>]
report() {
    printf 'FAIL  %s\n' "$2" >&2
    if [ -n "${3-}" ]; then
        printf '%s\n' "$3" | sed 's/^/        /' >&2
    fi
    if [ "$1" -gt "$exit_code" ]; then
        exit_code=$1
    fi
}

template_of() {
    local suffix="${1#compose}"
    printf '.env%s.example' "${suffix%.y*ml}"
}

# compose_with <none|all> <compose file> <env file> <compose arguments>…
# The first argument says which service profiles are on.
compose_with() {
    local file="$2" env_file="$3" command=(docker compose --profile '*')
    if [ "$1" = none ]; then
        # Set to empty, not left out: a template may turn a profile on (.env.observability.example).
        command=(COMPOSE_PROFILES= docker compose)
    fi
    shift 3
    # The `+` form keeps an empty array from being an unset variable in macOS's bash 3.2.
    env ${dummies[@]+"${dummies[@]}"} "${command[@]}" -f "$file" --env-file "$env_file" "$@"
}

# `compose config --variables` cannot give these names: when a file has a name both as `:?` and as
# `:-`, it prints that name as required on one run and as optional on the next.
read_dummies() {
    local file="$1" env_file="$2" names name
    dummies=()
    # shellcheck disable=SC2016 # The characters `${` and `:?` are literal text here.
    names="$({ grep -oE '\$\{[A-Za-z_][A-Za-z0-9_]*:\?' "$file" || true; } | tr -d '${:?' | sort -u)"
    for name in $names; do
        if grep -qE "^${name}=\$" "$env_file"; then
            dummies+=("${name}=${DUMMY_VALUE}")
        fi
    done
}

# find_caddy_image <compose file> <env file>: sets caddy_image, and pulls it when it is not here.
find_caddy_image() {
    local file="$1" env_file="$2" images output
    caddy_image=''
    if ! images="$(compose_with all "$file" "$env_file" config --images 2> "$tmp/stderr")"; then
        report 2 "$file: compose cannot list its images, so its Caddyfile was not checked" "$(< "$tmp/stderr")"
        return 1
    fi
    images="$({ grep '^caddy:' <<< "$images" || true; } | sort -u)"
    if [ -z "$images" ] || [[ "$images" == *$'\n'* ]]; then
        report 2 "$file: expected exactly one Caddy image (caddy:…), so its Caddyfile was not checked" "$images"
        return 1
    fi
    if ! docker image inspect "$images" > /dev/null 2>&1 && ! output="$(docker pull "$images" 2>&1)"; then
        report 2 "$file: cannot get the image $images, so the Caddyfile was not checked" "$output"
        return 1
    fi
    caddy_image="$images"
}

# run_caddy_validate <compose file> <env file>
run_caddy_validate() {
    if [ "$1" = "$SERVER_COMPOSE" ]; then
        # The call of scripts/hetzner/deploy.sh. It goes through compose, because an empty site name
        # breaks this Caddyfile and compose holds the default names. The override replaces only the
        # log driver: the servers log to journald, which Docker Desktop does not have (ADR-0084).
        env ${dummies[@]+"${dummies[@]}"} docker compose --profile validate \
            -f "$1" -f "$tmp/override.yaml" --env-file "$2" \
            run --rm --no-deps caddy-validate
    else
        docker run --rm --network none \
            --mount "type=bind,src=$REPO_ROOT/$PARITY_CADDYFILE,dst=/etc/caddy/Caddyfile,readonly" \
            --mount "type=bind,src=$tmp/certs,dst=/etc/caddy/certs,readonly" \
            "$caddy_image" caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
    fi
}

docker info > /dev/null 2>&1 || stop 'Docker does not answer (docker info failed)'
docker compose version > /dev/null 2>&1 || stop 'docker compose does not work'
openssl version > /dev/null 2>&1 || stop 'openssl does not work'

shopt -s nullglob
compose_files=(compose*.yaml compose*.yml)
caddyfiles=(.docker/*/Caddyfile)
shopt -u nullglob
[ "${#compose_files[@]}" -gt 0 ] || stop 'found no compose file in the repo root'

# Before any call that mounts a file: Docker makes a folder, owned by root, in place of a missing one.
for file in "$SERVER_COMPOSE" "$PARITY_COMPOSE" "$SERVER_CADDYFILE" "$PARITY_CADDYFILE"; do
    [ -f "$file" ] || stop "$file is missing"
done
for file in "${caddyfiles[@]}"; do
    case "$file" in
        "$SERVER_CADDYFILE" | "$PARITY_CADDYFILE") ;;
        *) stop "$file is a Caddyfile this script does not know, so nothing would check it" ;;
    esac
done
for file in "${compose_files[@]}" "${caddyfiles[@]}"; do
    [ -r "$file" ] || stop "$file cannot be read"
done
for file in "${compose_files[@]}"; do
    template="$(template_of "$file")"
    if [ -e "$template" ] && [ ! -r "$template" ]; then
        stop "$template cannot be read"
    fi
done

if ! tmp="$(mktemp -d)" || ! mkdir "$tmp/certs" \
    || ! printf 'services:\n  caddy-validate:\n    logging:\n      driver: json-file\n' > "$tmp/override.yaml"; then
    stop 'cannot make its temporary files'
fi
# The parity Caddyfile names two certificate files that are not in the repo. Caddy loads them when it
# validates, and it refuses a certificate with no name.
if ! output="$(openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=lotro.test \
    -keyout "$tmp/certs/proxy.key" -out "$tmp/certs/proxy.crt" 2>&1)"; then
    printf '%s\n' "$output" >&2
    stop 'openssl cannot make the certificate for the parity Caddyfile'
fi

for file in "${compose_files[@]}"; do
    template="$(template_of "$file")"
    env_file="$template"
    if [ ! -e "$template" ]; then
        template="none, there is no $template"
        env_file=/dev/null
    fi
    read_dummies "$file" "$env_file"

    rendered=1
    for profiles in none all; do
        if ! output="$(compose_with "$profiles" "$file" "$env_file" config --quiet 2>&1)"; then
            report 1 "$file does not render (env template: $template, profiles: $profiles)" "$output"
        elif grep -qF 'variable is not set' <<< "$output"; then
            # Compose only warns here and puts in an empty text. A misspelt name looks exactly like this.
            report 1 "$file uses a variable that nothing sets (env template: $template, profiles: $profiles)" "$output"
        else
            continue
        fi
        # No second render: most errors would only show twice.
        rendered=0
        break
    done
    if [ "$rendered" -eq 1 ]; then
        printf 'OK    %s renders (env template: %s)\n' "$file" "$template"
    fi

    case "$file" in
        "$SERVER_COMPOSE") caddyfile="$SERVER_CADDYFILE" ;;
        "$PARITY_COMPOSE") caddyfile="$PARITY_CADDYFILE" ;;
        *) continue ;;
    esac
    if [ "$rendered" -eq 0 ]; then
        printf 'SKIP  %s was not checked, because %s did not render\n' "$caddyfile" "$file" >&2
        continue
    fi
    find_caddy_image "$file" "$env_file" || continue
    status=0
    output="$(run_caddy_validate "$file" "$env_file" 2>&1)" || status=$?
    if [ "$status" -eq 0 ]; then
        printf 'OK    %s is valid for %s\n' "$caddyfile" "${caddy_image%@*}"
    elif [ "$status" -ge 125 ]; then
        # 125 to 127: Docker could not start Caddy. Above 128: a signal ended it.
        report 2 "$caddyfile was not checked, because Caddy did not start or was stopped (exit $status)" "$output"
    else
        # `compose run` answers 1 for a container that cannot start too, so this text fits both.
        report 1 "$caddyfile did not pass caddy validate in ${caddy_image%@*}" "$output"
    fi
done

if [ "$exit_code" -ne 0 ]; then
    printf 'check-stack-files: failed with exit %s (1 = a file did not pass, 2 = a file could not be checked)\n' "$exit_code" >&2
fi
exit "$exit_code"
