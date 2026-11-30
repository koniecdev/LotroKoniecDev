#!/usr/bin/env bash
# Test suite for the stack-folder leg of the Hetzner bootstrap (scripts/hetzner/bootstrap.sh, #1623).
#
# The leg gives /opt/lotro, /opt/tks and /opt/obs, with everything inside, to the deploy user. The
# suite runs the real function from the source seam against a throwaway root, with the current user
# and group standing in for deploy, so it needs no root. What matters: a fresh box gets all three
# folders, a file of another group anywhere inside comes back (that is the repair a re-run promises),
# modes inside stay as they are, and a second pass changes nothing.
#
# pr-verify and CI run this in their `build` job (the classifier's `guards` verdict), next to the
# other bootstrap suites.

set -euo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
BOOTSTRAP_SH="$SCRIPTS_DIR/hetzner/bootstrap.sh"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

OWNER="$(id -u)"
GROUP="$(id -g)"
cases=0
box_seq=0
CASE=""
ROOT=""
LAST_OUTPUT=""
LAST_STATUS=0

# GNU stat FIRST: `stat -f` means "filesystem status" on coreutils (same note as the swap suite).
meta() { stat -c '%u %g %a' "$1" 2> /dev/null || stat -f '%u %g %Lp' "$1"; }

# Every path under the box root with its owner, group and mode, in a stable order.
snapshot() {
    local path
    (cd "$ROOT" && find . | LC_ALL=C sort) | while IFS= read -r path; do
        printf '%s %s\n' "$path" "$(meta "$ROOT/$path")"
    done
}

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    if [ -n "${2:-}" ]; then
        printf '%s\n' "$2" | sed 's/^/    /'
    fi
    printf '  --- box (path uid gid mode) ---\n'
    snapshot 2> /dev/null | sed 's/^/    /' || printf '    (none)\n'
    printf '  --- ensure_stack_directories output ---\n%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

new_box() {
    box_seq=$((box_seq + 1))
    ROOT="$TMP_ROOT/box-$box_seq"
    mkdir -p "$ROOT"
}

# Runs the real function from the source seam.
run_leg() {
    LAST_STATUS=0
    LAST_OUTPUT="$(STACK_DIRS_ROOT="$ROOT" STACK_DIRS_OWNER="$OWNER" STACK_DIRS_GROUP="$GROUP" \
        bash -c '. "$0" && ensure_stack_directories' "$BOOTSTRAP_SH" 2>&1)" || LAST_STATUS=$?
}

# A group the current user may hand a file to, other than its own primary group. Root may use any.
second_group() {
    local gid
    for gid in $(id -G); do
        if [ "$gid" != "$GROUP" ]; then
            printf '%s\n' "$gid"
            return 0
        fi
    done
    if [ "$(id -u)" -eq 0 ]; then
        printf '1\n'
    fi
}

export BOOTSTRAP_SOURCE_ONLY=1

# ---------------------------------------------------------------------------------------------
CASE='fresh box'
new_box
run_leg
[ "$LAST_STATUS" -eq 0 ] || fail "the leg failed (exit $LAST_STATUS)"
for dir in lotro tks obs; do
    [ -d "$ROOT/opt/$dir" ] || fail "no /opt/$dir"
    [ "$(meta "$ROOT/opt/$dir")" = "$OWNER $GROUP 755" ] \
        || fail "/opt/$dir is '$(meta "$ROOT/opt/$dir")', not '$OWNER $GROUP 755'"
done
pass 'creates /opt/lotro, /opt/tks and /opt/obs at 0755 for the deploy user'

# ---------------------------------------------------------------------------------------------
# Both live boxes had /opt/obs at 0775: the monitoring deploy's `rsync -az` copies the mode of the
# checkout folder, which is 0775 on a machine with umask 002.
CASE='an existing 0775 /opt/obs'
new_box
mkdir -p "$ROOT/opt/obs"
chmod 0775 "$ROOT/opt/obs"
run_leg
[ "$LAST_STATUS" -eq 0 ] || fail "the leg failed (exit $LAST_STATUS)"
[ "$(meta "$ROOT/opt/obs")" = "$OWNER $GROUP 755" ] || fail "/opt/obs is '$(meta "$ROOT/opt/obs")'"
pass 'sets it to 0755, like the other two'

# ---------------------------------------------------------------------------------------------
# The repair itself: staging had a root-owned .env and dashboard files of a foreign user. Without
# root the suite can only move the group, which is enough to prove the leg reaches every level of
# every stack folder.
CASE='files of another group inside the stack folders'
other_gid="$(second_group)"
if [ -n "$other_gid" ]; then
    new_box
    mkdir -p "$ROOT/opt/obs/grafana/dashboards/tks" "$ROOT/opt/lotro" "$ROOT/opt/tks"
    printf 'KEY=value\n' > "$ROOT/opt/obs/.env"
    printf '{}\n' > "$ROOT/opt/obs/grafana/dashboards/tks/services.json"
    printf 'x\n' > "$ROOT/opt/lotro/deploy.sh"
    printf 'x\n' > "$ROOT/opt/tks/compose.hetzner.yaml"
    chmod 0600 "$ROOT/opt/obs/.env"
    chmod 0644 "$ROOT/opt/obs/grafana/dashboards/tks/services.json"
    chmod 0750 "$ROOT/opt/obs/grafana/dashboards/tks"
    chmod 0755 "$ROOT/opt/lotro/deploy.sh"
    chmod 0644 "$ROOT/opt/tks/compose.hetzner.yaml"
    chgrp "$other_gid" "$ROOT/opt/obs/.env" "$ROOT/opt/obs/grafana/dashboards/tks" \
        "$ROOT/opt/obs/grafana/dashboards/tks/services.json" "$ROOT/opt/lotro/deploy.sh" \
        "$ROOT/opt/tks/compose.hetzner.yaml"
    if [ "$(id -u)" -eq 0 ]; then
        chown 502 "$ROOT/opt/obs/grafana/dashboards/tks/services.json"
    fi
    run_leg
    [ "$LAST_STATUS" -eq 0 ] || fail "the leg failed (exit $LAST_STATUS)"
    for entry in 'obs/.env 600' 'obs/grafana/dashboards/tks 750' \
        'obs/grafana/dashboards/tks/services.json 644' 'lotro/deploy.sh 755' 'tks/compose.hetzner.yaml 644'; do
        path="$ROOT/opt/${entry% *}"
        [ "$(meta "$path")" = "$OWNER $GROUP ${entry##* }" ] \
            || fail "/opt/${entry% *} is '$(meta "$path")', not '$OWNER $GROUP ${entry##* }'"
    done
    pass 'gives every level of all three folders back to the deploy user and keeps each mode'
else
    printf -- '- [%s] not run: this user is in one group only (the CI runner is in several)\n' "$CASE"
fi

# ---------------------------------------------------------------------------------------------
CASE='second pass'
new_box
mkdir -p "$ROOT/opt/obs/alloy"
printf 'x\n' > "$ROOT/opt/obs/alloy/config.alloy"
run_leg
[ "$LAST_STATUS" -eq 0 ] || fail "the first pass failed (exit $LAST_STATUS)"
before="$(snapshot)"
run_leg
[ "$LAST_STATUS" -eq 0 ] || fail "the second pass failed (exit $LAST_STATUS)"
[ "$(snapshot)" = "$before" ] || fail 'the second pass changed an owner, a group or a mode' "$before"
pass 'changes nothing'

# ---------------------------------------------------------------------------------------------
# The cases above replace the defaults, so these lines pin what a real box gets.
CASE='real-box defaults'
grep -qF 'local root="${STACK_DIRS_ROOT:-}"' "$BOOTSTRAP_SH" \
    || fail 'on a real box the folders no longer land under /opt'
grep -qF 'local owner="${STACK_DIRS_OWNER:-deploy}"' "$BOOTSTRAP_SH" \
    || fail 'on a real box the folders no longer go to the deploy user'
grep -qF 'local group="${STACK_DIRS_GROUP:-deploy}"' "$BOOTSTRAP_SH" \
    || fail 'on a real box the folders no longer go to the deploy group'
pass 'on a real box the folders are /opt/lotro, /opt/tks and /opt/obs, owned by deploy:deploy'

# ---------------------------------------------------------------------------------------------
CASE='bootstrap wiring'
# `|| true`: a non-matching grep would trip pipefail and kill the suite before fail() could say why.
call_line="$(grep -n '^ensure_stack_directories$' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$call_line" ] || fail 'bootstrap.sh never calls ensure_stack_directories, so no box gets its stack folders'
seam_line="$(grep -n 'BOOTSTRAP_SOURCE_ONLY:-0' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$seam_line" ] && [ "$call_line" -gt "$seam_line" ] \
    || fail 'the call sits above the source seam, so sourcing the script would write to the box'
user_line="$(grep -n 'useradd --create-home --shell /bin/bash deploy' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$user_line" ] && [ "$call_line" -gt "$user_line" ] \
    || fail 'the call runs before the deploy user exists, so install -o deploy fails on a fresh box'
pass 'bootstrap.sh calls the leg below the source seam, after it creates the deploy user'

printf '\n%d assertions passed.\n' "$cases"
