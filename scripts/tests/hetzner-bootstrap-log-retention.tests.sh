#!/usr/bin/env bash
# Test suite for the log retention leg of the Hetzner bootstrap (scripts/hetzner/bootstrap.sh, #1072,
# ADR-0084), and for the check in deploy.yml that refuses a box without it.
#
# The leg keeps the privacy policy's promise about visitors' addresses: every log of the box goes to
# the system journal, which deletes by age. The tools it calls (systemctl, journalctl, fail2ban-client,
# dpkg-query, apt-get) are STUBS first on PATH that record their calls, and the paths point at a
# throwaway root. What matters: the limits reach the file journald reads, a second pass changes
# nothing, a half-done pass is repaired by the next one, and fail2ban never ends up off without a word.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
BOOTSTRAP_SH="$SCRIPTS_DIR/hetzner/bootstrap.sh"
DEPLOY_WORKFLOW="$SCRIPTS_DIR/../.github/workflows/deploy.yml"
RETENTION_CONF='/etc/systemd/journald.conf.d/50-log-retention.conf'
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

cases=0
box_seq=0
CASE=""
LAST_OUTPUT=""
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    if [ -n "${2:-}" ]; then
        printf '%s\n' "$2" | sed 's/^/    /'
    fi
    printf '  --- stub calls ---\n'
    sed 's/^/    /' "$BOX/calls.log" 2> /dev/null || true
    printf '  --- last output ---\n%s\n' "$LAST_OUTPUT" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# One throwaway box as the live ones are today: rsyslog with its text files, and no drop-in folder. The
# stubs read the box state from files: `rsyslog-status` is what dpkg-query prints, `fail2ban-target`
# what fail2ban answers, `<tool>-fails` makes that tool fail once, and `cut-off-at` holds the systemctl
# call that stops the leg, as a lost ssh session can.
new_box() {
    # Exported: the stubs are child processes and read $BOX to find their state and call log.
    export BOX="$TMP_ROOT/box-$((++box_seq))"
    mkdir -p "$BOX/bin" "$BOX/etc/systemd" "$BOX/etc/fail2ban" "$BOX/log"
    : > "$BOX/calls.log"
    printf 'installed' > "$BOX/rsyslog-status"
    printf '/var/log/fail2ban.log' > "$BOX/fail2ban-target"
    local name
    for name in syslog syslog.1 syslog.2.gz auth.log auth.log.4.gz kern.log.1 ufw.log ufw.log.3.gz \
        fail2ban.log fail2ban.log.1 dmesg dmesg.0 dmesg.4.gz dpkg.log cloud-init.log wtmp; do
        : > "$BOX/log/$name"
    done

    # A restarted fail2ban answers with the target its own config file asks for.
    cat > "$BOX/bin/systemctl" << 'EOF'
#!/usr/bin/env bash
echo "systemctl $*" >> "$BOX/calls.log"
if [ "$*" = 'restart systemd-journald' ] && [ -f "$BOX/journald-fails" ]; then
    rm -f "$BOX/journald-fails"
    exit 1
fi
if [ -f "$BOX/cut-off-at" ] && [ "$*" = "$(cat "$BOX/cut-off-at")" ]; then
    rm -f "$BOX/cut-off-at"
    kill -TERM "$PPID"
    exit 0
fi
if [ "$*" = 'restart fail2ban' ] && [ ! -f "$BOX/fail2ban-stays-down" ]; then
    sed -n 's/^logtarget = //p' "$BOX/etc/fail2ban/fail2ban.local" > "$BOX/fail2ban-target"
fi
EOF

    cat > "$BOX/bin/journalctl" << 'EOF'
#!/usr/bin/env bash
echo "journalctl $*" >> "$BOX/calls.log"
if [ -f "$BOX/journalctl-fails" ]; then
    rm -f "$BOX/journalctl-fails"
    exit 1
fi
EOF

    cat > "$BOX/bin/fail2ban-client" << 'EOF'
#!/usr/bin/env bash
echo "fail2ban-client $*" >> "$BOX/calls.log"
[ "$*" = 'get logtarget' ] || exit 1
if [ -f "$BOX/fail2ban-stays-down" ]; then
    echo 'ERROR Failed to access socket path: /var/run/fail2ban/fail2ban.sock. Is fail2ban running?' >&2
    exit 255
fi
printf 'Current logging target is:\n`- %s\n' "$(cat "$BOX/fail2ban-target")"
EOF

    cat > "$BOX/bin/dpkg-query" << 'EOF'
#!/usr/bin/env bash
status="$(cat "$BOX/rsyslog-status")"
[ -n "$status" ] || { echo 'dpkg-query: no packages found matching rsyslog' >&2; exit 1; }
printf '%s' "$status"
EOF

    # A log file rsyslog still writes while its package goes away is the reason the delete comes last.
    cat > "$BOX/bin/apt-get" << 'EOF'
#!/usr/bin/env bash
echo "apt-get $*" >> "$BOX/calls.log"
if [ -f "$BOX/apt-get-fails" ]; then
    rm -f "$BOX/apt-get-fails"
    exit 100
fi
: > "$BOX/log/syslog"
printf 'not-installed' > "$BOX/rsyslog-status"
EOF

    chmod +x "$BOX"/bin/*
    CONF="$BOX$RETENTION_CONF"
    FAIL2BAN_CONF="$BOX/etc/fail2ban/fail2ban.local"
}

# Drives the real ensure_log_retention out of the real bootstrap.sh, through its source seam.
run_leg() {
    : > "$BOX/calls.log"
    LAST_STATUS=0
    LAST_OUTPUT="$(
        PATH="$BOX/bin:$PATH" \
        BOOTSTRAP_SOURCE_ONLY=1 \
        JOURNALD_RETENTION_CONF="$CONF" \
        FAIL2BAN_LOCAL_CONF="$FAIL2BAN_CONF" \
        HOST_LOG_DIR="$BOX/log" \
        FAIL2BAN_TRIES="${FAIL2BAN_TRIES-2}" \
        FAIL2BAN_RETRY_SECONDS="${FAIL2BAN_RETRY_SECONDS-0}" \
        bash -c '. "$0" && ensure_log_retention' "$BOOTSTRAP_SH" 2>&1
    )" || LAST_STATUS=$?
}

expect_success() { [ "$LAST_STATUS" -eq 0 ] || fail "the leg failed (exit $LAST_STATUS)"; }
called() { grep -qxF -- "$1" "$BOX/calls.log"; }
# Line number of the first call that is exactly $1 (empty = never called).
call_line() { awk -v call="$1" '$0 == call && !found { print NR; found = 1 }' "$BOX/calls.log"; }
# GNU stat FIRST: `stat -f` means "filesystem status" on coreutils (same note as the swap suite).
file_mode() { stat -c '%a' "$1" 2> /dev/null || stat -f '%Lp' "$1"; }
log_files() { find "$BOX/log" -type f -exec basename {} \; | LC_ALL=C sort | tr '\n' ' '; }

# ---------------------------------------------------------------------------------------------
CASE='a live box'
new_box
run_leg
expect_success
[ -f "$CONF" ] || fail 'the drop-in is missing: its folder is on neither live box, so the leg must create it'
[ "$(file_mode "$CONF")" = '644' ] || fail "the drop-in has mode $(file_mode "$CONF"), so deploy cannot check it"
[ "$(file_mode "$(dirname "$CONF")")" = '755' ] || fail 'deploy cannot look into the folder of the drop-in, so CD refuses the box'
[ "$(sed '/^#/d' "$CONF")" = "$(printf '[Journal]\nMaxRetentionSec=14day\nMaxFileSec=1day\nSystemMaxUse=1G\nSplitMode=none')" ] \
    || fail 'the drop-in does not hold the agreed limits' "$(cat "$CONF")"
restart_line="$(call_line 'systemctl restart systemd-journald')"
rotate_line="$(call_line 'journalctl --rotate')"
[ -n "$restart_line" ] || fail 'journald was not restarted, so the limits are not on'
[ -n "$rotate_line" ] && [ "$rotate_line" -gt "$restart_line" ] \
    || fail 'no rotate after the restart, so the old files of the users stay for good'
pass 'writes the limits, restarts journald, then archives the old files of the users'

[ "$(sed '/^#/d' "$FAIL2BAN_CONF")" = "$(printf '[Definition]\nlogtarget = SYSTEMD-JOURNAL')" ] \
    || fail 'fail2ban.local is not what fail2ban needs: with no section header the server does not start' "$(cat "$FAIL2BAN_CONF")"
called 'systemctl restart fail2ban' || fail 'fail2ban was not restarted'
pass 'moves the log of fail2ban to the journal'

called 'apt-get purge -qy rsyslog' || fail 'rsyslog stays, so it keeps copying the journal into text files'
[ "$(log_files)" = 'cloud-init.log dpkg.log wtmp ' ] || fail "left in /var/log: $(log_files)"
pass 'removes rsyslog, then its text copies, and nothing else in /var/log'

# ---------------------------------------------------------------------------------------------
CASE='second pass on the same box'
before="$(cat "$CONF" "$FAIL2BAN_CONF")"
run_leg
expect_success
[ "$(cat "$CONF" "$FAIL2BAN_CONF")" = "$before" ] || fail 'the second pass changed a file'
[ "$(cat "$BOX/calls.log")" = 'fail2ban-client get logtarget' ] || fail 'the second pass did more than ask fail2ban'
pass 'changes nothing and restarts nothing'

# ---------------------------------------------------------------------------------------------
CASE='a hand-edited drop-in'
sed -i.bak 's/14day/90day/' "$CONF" && rm -f "$CONF.bak"
run_leg
expect_success
grep -qx 'MaxRetentionSec=14day' "$CONF" || fail 'the edit stays'
called 'systemctl restart systemd-journald' || fail 'journald still runs with the edited limit'
pass 'gets the 14 days back'

# ---------------------------------------------------------------------------------------------
# CD takes the drop-in as the proof that the whole leg is done, so every case below that stops the leg
# also checks that a box with no drop-in did not get one.
CASE='journald does not restart'
new_box
: > "$BOX/journald-fails"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg reported success'
[ ! -e "$CONF" ] || fail 'the drop-in stays, so CD would deploy to a box with no limit'
run_leg
expect_success
called 'systemctl restart systemd-journald' || fail 'the next pass did not restart journald'
[ -f "$CONF" ] || fail 'the next pass did not write the drop-in'
pass 'stops with an error and no drop-in, and the next pass repairs the box'

# ---------------------------------------------------------------------------------------------
CASE='the rotate fails'
new_box
: > "$BOX/journalctl-fails"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg reported success, but the old files of the users stay for good'
[ ! -e "$CONF" ] || fail 'the drop-in stays, so the next pass does not rotate and the old files of the users stay for good'
grep -qF "Removed $CONF; run this leg again." <<< "$LAST_OUTPUT" || fail 'the error does not say what to do'
run_leg
expect_success
called 'journalctl --rotate' || fail 'the next pass did not rotate, so the old files of the users stay for good'
pass 'stops with an error and no drop-in, and the next pass rotates again'

# ---------------------------------------------------------------------------------------------
CASE='the leg is cut off while journald restarts'
new_box
printf 'restart systemd-journald' > "$BOX/cut-off-at"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg went on, so this case proves nothing'
! called 'journalctl --rotate' || fail 'the leg was cut off too late, so this case proves nothing'
[ ! -e "$CONF" ] || fail 'the drop-in stays, so the next pass skips the rotate and CD takes the box for a finished one'
run_leg
expect_success
called 'journalctl --rotate' || fail 'the next pass did not rotate, so the old files of the users stay for good'
pass 'leaves no drop-in, and the next pass finishes the box'

# ---------------------------------------------------------------------------------------------
# The stub stops the leg before it restarts fail2ban, so fail2ban still logs to its own file.
CASE='the leg is cut off before fail2ban restarts'
new_box
printf 'restart fail2ban' > "$BOX/cut-off-at"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg went on, so this case proves nothing'
[ -f "$FAIL2BAN_CONF" ] || fail 'fail2ban.local is not there, so this case proves nothing'
[ ! -e "$CONF" ] || fail 'the drop-in is there, so CD would deploy to a box that still has rsyslog'
run_leg
expect_success
[ "$(cat "$BOX/fail2ban-target")" = 'SYSTEMD-JOURNAL' ] || fail 'fail2ban still logs to its own file'
pass 'the next pass restarts fail2ban, although its config file did not change'

# ---------------------------------------------------------------------------------------------
# The empty values give the waiting time of a real box. `sleep` only counts the seconds here, and
# fail2ban answers once 5 of them have passed.
CASE='fail2ban needs 5 seconds on a real box'
new_box
echo 0 > "$BOX/seconds"
cat > "$BOX/bin/sleep" << 'EOF'
#!/usr/bin/env bash
echo "$(($(cat "$BOX/seconds") + $1))" > "$BOX/seconds"
EOF
cat > "$BOX/bin/fail2ban-client" << 'EOF'
#!/usr/bin/env bash
[ "$(cat "$BOX/seconds")" -ge 5 ] || exit 255
printf 'Current logging target is:\n`- %s\n' "$(cat "$BOX/fail2ban-target")"
EOF
chmod +x "$BOX/bin/sleep"
FAIL2BAN_TRIES='' FAIL2BAN_RETRY_SECONDS='' run_leg
expect_success
pass 'waits that long before it calls fail2ban broken'

# ---------------------------------------------------------------------------------------------
CASE='fail2ban does not come back'
new_box
: > "$BOX/fail2ban-stays-down"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg reported success on a box with no brute-force ban for ssh'
grep -qF "rm $FAIL2BAN_CONF && systemctl restart fail2ban" <<< "$LAST_OUTPUT" || fail 'the error does not say how to go back'
[ ! -e "$CONF" ] || fail 'the drop-in is there, so CD would deploy to a box that still has rsyslog'
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the second pass reported success, although fail2ban is still down'
pass 'stops with an error and no drop-in on every pass until it runs'

# ---------------------------------------------------------------------------------------------
CASE='fail2ban still logs to its own file'
new_box
cat > "$BOX/bin/systemctl" << 'EOF'
#!/usr/bin/env bash
echo "systemctl $*" >> "$BOX/calls.log"
EOF
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg reported success, but the log of fail2ban has no age limit'
[ ! -e "$CONF" ] || fail 'the drop-in is there, so CD would deploy to a box that still has rsyslog'
pass 'stops with an error and no drop-in'

# ---------------------------------------------------------------------------------------------
CASE='apt cannot remove rsyslog'
new_box
: > "$BOX/apt-get-fails"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg reported success, although rsyslog still writes text copies'
[ ! -e "$CONF" ] || fail "the drop-in is there, so CD would deploy and rsyslog would copy the containers' logs too"
run_leg
expect_success
called 'apt-get purge -qy rsyslog' || fail 'the next pass did not try again'
[ -f "$CONF" ] || fail 'the next pass did not write the drop-in'
pass 'stops with an error and no drop-in, and the next pass finishes the box'

# ---------------------------------------------------------------------------------------------
# `rm -f` deletes no folder, so a folder with a matching name makes the delete fail.
CASE='an old text copy cannot be deleted'
new_box
mkdir "$BOX/log/syslog.old"
run_leg
[ "$LAST_STATUS" -ne 0 ] || fail 'the leg reported success, but an old text copy stays with no age limit'
[ ! -e "$CONF" ] || fail 'the drop-in is there, so CD takes a box with old text copies for a finished one'
rmdir "$BOX/log/syslog.old"
run_leg
expect_success
[ -f "$CONF" ] || fail 'the next pass did not write the drop-in'
pass 'stops with an error and no drop-in, and the next pass finishes the box'

# ---------------------------------------------------------------------------------------------
CASE='a box without rsyslog'
for status in '' 'not-installed'; do
    new_box
    printf '%s' "$status" > "$BOX/rsyslog-status"
    run_leg
    expect_success
    ! grep -q '^apt-get' "$BOX/calls.log" || fail "apt-get ran on a box where dpkg says '${status}'"
    [ "$(log_files)" = 'cloud-init.log dpkg.log wtmp ' ] || fail "left in /var/log: $(log_files)"
done
pass 'needs no apt-get and still deletes the old text copies'

# A removed package that was not purged still owns the logrotate file.
new_box
printf 'config-files' > "$BOX/rsyslog-status"
run_leg
expect_success
called 'apt-get purge -qy rsyslog' || fail 'the leftover config of rsyslog stays'
pass 'purges the leftover config of a removed package'

# ---------------------------------------------------------------------------------------------
CASE='bootstrap wiring'
# `|| true`: a non-matching grep would trip pipefail and kill the suite before fail() could say why.
leg_line="$(grep -n '^ensure_log_retention$' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$leg_line" ] || fail 'bootstrap.sh never calls ensure_log_retention, so a fresh box keeps logs with no age limit'
seam_line="$(grep -n 'BOOTSTRAP_SOURCE_ONLY:-0' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$seam_line" ] && [ "$leg_line" -gt "$seam_line" ] \
    || fail 'the call sits above the source seam, so sourcing the script would write to the box'
fail2ban_line="$(grep -n '^systemctl enable --now fail2ban$' "$BOOTSTRAP_SH" | cut -d: -f1 || true)"
[ -n "$fail2ban_line" ] && [ "$leg_line" -gt "$fail2ban_line" ] \
    || fail 'the leg runs before fail2ban is set up, so its check of fail2ban fails on a fresh box'
pass 'bootstrap.sh calls the leg below the source seam, after the fail2ban leg'

# ---------------------------------------------------------------------------------------------
# Every case above replaces these paths, so only this one sees a wrong path of a real box. The leg
# would still report success there, with the old logs left on the disk.
CASE='real-box paths'
for default in 'FAIL2BAN_LOCAL_CONF:-/etc/fail2ban/fail2ban.local}' \
    'HOST_LOG_DIR:-/var/log}'; do
    grep -qF -- "$default" "$BOOTSTRAP_SH" || fail "a real box no longer uses this path: \${$default"
done
pass 'the leg works on the fail2ban config and the log folder of the box'

# ---------------------------------------------------------------------------------------------
# The real step of deploy.yml, run against a local folder: `ssh box <command>` runs the command here,
# and scp copies nothing but records its call. The path of the drop-in is moved under the box root,
# because a test cannot write to /etc.
CASE='CD and a box without the leg'
sync_step="$(awk '
    /^      - name: / { in_step = ($0 == "      - name: Sync the stack files to the box"); in_run = 0; next }
    in_step && /^        run: \|$/ { in_run = 1; next }
    in_step && in_run { sub(/^          /, ""); print }
' "$DEPLOY_WORKFLOW")"
[ -n "$sync_step" ] || fail 'deploy.yml has no step "Sync the stack files to the box" with a run block'
grep -qF "$RETENTION_CONF" <<< "$sync_step" \
    || fail "the step does not check $RETENTION_CONF, the file bootstrap.sh writes"
grep -qF "\${JOURNALD_RETENTION_CONF:-$RETENTION_CONF}" "$BOOTSTRAP_SH" \
    || fail "bootstrap.sh does not write $RETENTION_CONF, the file CD checks"

run_sync_step() {
    LAST_STATUS=0
    LAST_OUTPUT="$(PATH="$BOX/bin:$PATH" STACK_DIR="$BOX/opt/lotro" \
        bash -c "${sync_step//"$RETENTION_CONF"/"$CONF"}" 2>&1)" || LAST_STATUS=$?
}

new_box
mkdir -p "$BOX/opt/lotro"
printf 'live\n' > "$BOX/opt/lotro/compose.hetzner.yaml"
cat > "$BOX/bin/ssh" << 'EOF'
#!/usr/bin/env bash
echo 'ssh' >> "$BOX/calls.log"
[ "$1" = box ] || exit 255
shift
exec bash -c "$*"
EOF
cat > "$BOX/bin/scp" << 'EOF'
#!/usr/bin/env bash
echo "scp $1" >> "$BOX/calls.log"
mkdir -p "$(dirname "${2#box:}")"
printf 'new\n' > "${2#box:}"
EOF
chmod +x "$BOX/bin/ssh" "$BOX/bin/scp"
run_sync_step
[ "$LAST_STATUS" -ne 0 ] || fail 'CD deployed containers that write to a journal with no age limit'
! grep -q '^scp' "$BOX/calls.log" || fail 'CD copied files to a box it then refused'
[ ! -e "$BOX/opt/lotro/.previous" ] || fail 'CD wrote its rollback copy on a box it then refused (#1205)'
grep -qF '::error::' <<< "$LAST_OUTPUT" || fail 'the refusal is not a GitHub error line'
grep -qF 'ensure_log_retention' <<< "$LAST_OUTPUT" || fail 'the refusal does not name the leg to run'
pass 'stops before it changes any file and names the leg to run'

CASE='CD and a box whose drop-in is empty'
# The file alone proves nothing: a full disk or an edit by hand can leave it with no limit in it.
mkdir -p "$(dirname "$CONF")"
: > "$CONF"
: > "$BOX/calls.log"
run_sync_step
[ "$LAST_STATUS" -ne 0 ] || fail 'CD deployed to a box whose drop-in holds no limit'
! grep -q '^scp' "$BOX/calls.log" || fail 'CD copied files to a box it then refused'
pass 'stops before it changes any file'

CASE='CD and a box with the leg'
run_leg
expect_success
: > "$BOX/calls.log"
run_sync_step
[ "$LAST_STATUS" -eq 0 ] || fail "the step failed (exit $LAST_STATUS)"
[ "$(cat "$BOX/opt/lotro/.previous/compose.hetzner.yaml")" = 'live' ] || fail 'the rollback copy is not the live file'
[ "$(cat "$BOX/opt/lotro/compose.hetzner.yaml")" = 'new' ] || fail 'the new compose file did not arrive'
pass 'copies the files'

printf '\n%d assertions passed.\n' "$cases"
