#!/usr/bin/env bash
# Test suite for the stack-folder leg of the Hetzner bootstrap (scripts/hetzner/bootstrap.sh, #1623).
#
# The leg gives /opt/lotro, /opt/tks and /opt/obs, with everything inside, to the deploy user. The
# suite runs the real function from the source seam against a throwaway root, with the current user
# and group standing in for deploy, so it needs no root. What matters: a fresh box gets all three
# folders, a file of another group anywhere inside comes back (that is the repair a re-run promises),
# modes inside stay as they are, and a second pass changes nothing. A re-run is also the repair that
# the monitoring step of CD asks for when it cannot write to /opt/obs.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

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

# Prints a group the current user can hand a file to, other than its own primary group, or nothing.
# Each candidate is tried on a probe file: in a user namespace that maps one id, `id -G` lists
# groups that chgrp then refuses.
second_group() {
    local gid candidates probe="$TMP_ROOT/group-probe"
    candidates="$(id -G)"
    if [ "$(id -u)" -eq 0 ]; then
        candidates="$candidates 1"
    fi
    : > "$probe"
    for gid in $candidates; do
        if [ "$gid" != "$GROUP" ] && chgrp "$gid" "$probe" 2> /dev/null; then
            rm -f "$probe"
            printf '%s\n' "$gid"
            return 0
        fi
    done
    rm -f "$probe"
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
        chown 502 "$ROOT/opt/obs/grafana/dashboards/tks/services.json" 2> /dev/null || true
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
elif [ -n "${CI:-}" ]; then
    fail 'this CI runner cannot give a file to a second group, so the repair itself goes unproven'
else
    printf -- '- [%s] not run: this user cannot give a file to a second group (one group only, or a user namespace that maps one id; the CI runner has several)\n' "$CASE"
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
# The cases above replace the defaults, and without root they can only prove a change of group. So
# this case runs the leg with no override, with install and chown stubbed to record their calls: the
# two commands a real box runs, owner included.
CASE='real-box defaults'
new_box
mkdir -p "$ROOT/bin"
for tool in install chown; do
    cat > "$ROOT/bin/$tool" << EOF
#!/usr/bin/env bash
printf '%s\n' "$tool \$*" >> "$ROOT/calls.log"
EOF
    chmod +x "$ROOT/bin/$tool"
done
LAST_STATUS=0
LAST_OUTPUT="$(unset STACK_DIRS_ROOT STACK_DIRS_OWNER STACK_DIRS_GROUP
    PATH="$ROOT/bin:$PATH" bash -c '. "$0" && ensure_stack_directories' "$BOOTSTRAP_SH" 2>&1)" \
    || LAST_STATUS=$?
[ "$LAST_STATUS" -eq 0 ] || fail "the leg failed (exit $LAST_STATUS)"
expected='install -d -m 0755 -o deploy -g deploy /opt/lotro /opt/tks /opt/obs
chown -R deploy:deploy /opt/lotro /opt/tks /opt/obs'
calls="$(cat "$ROOT/calls.log" 2> /dev/null || true)"
[ "$calls" = "$expected" ] || fail 'a real box would run other commands' "expected:
$expected
got:
$calls"
pass 'a real box runs install -d and chown -R for deploy:deploy on /opt/lotro, /opt/tks and /opt/obs'

# ---------------------------------------------------------------------------------------------
CASE='bootstrap wiring'
# `|| true`: a non-matching grep would trip pipefail and kill the suite before fail() could say why.
call_line="$(grep -n -m1 '^ensure_stack_directories$' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$call_line" ] || fail 'bootstrap.sh never calls ensure_stack_directories, so no box gets its stack folders'
seam_line="$(grep -n 'BOOTSTRAP_SOURCE_ONLY:-0' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$seam_line" ] && [ "$call_line" -gt "$seam_line" ] \
    || fail 'the call sits above the source seam, so sourcing the script would write to the box'
user_line="$(grep -n 'useradd --create-home --shell /bin/bash deploy' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$user_line" ] && [ "$call_line" -gt "$user_line" ] \
    || fail 'the call runs before the deploy user exists, so install -o deploy fails on a fresh box'
pass 'bootstrap.sh calls the leg below the source seam, after it creates the deploy user'

printf '\n%d assertions passed.\n' "$cases"
