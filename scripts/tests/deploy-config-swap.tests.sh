#!/usr/bin/env bash
# Test suite for the steps of deploy.yml that put a commit's stack files on the box and roll it: the tag
# check, the upload and the rollout (#1205).
#
# It runs the real steps, and the real deploy.sh on a throwaway stack folder. `ssh box <command>` runs
# the command here, `scp` copies to a local path, and a stub `docker` decides how the roll goes. Each
# release (0, A, B, C) has its own text in all three files of the rollback unit, so a case can say
# which release a folder holds.
#
# The property that matters most: after a deploy that did not pin its tag, the live files are the old
# ones again, and the next deploy saves those as the last good config.
#
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).

set -euo pipefail
export LC_ALL=C

# These steps run only against a server. They need flock, and macOS has none.
if [ "$(uname -s)" != Linux ]; then
    echo 'not run: this suite needs Linux (flock)'
    exit 0
fi

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
REPO_ROOT="$(CDPATH='' cd -- "$(dirname "$0")/../.." && pwd)"
WORKFLOW="$REPO_ROOT/.github/workflows/deploy.yml"
DEPLOY_SH="$REPO_ROOT/scripts/hetzner/deploy.sh"
RETENTION_CONF='/etc/systemd/journald.conf.d/50-log-retention.conf'
STACK_FILES='compose.hetzner.yaml .docker/hetzner/Caddyfile deploy.sh'
TMP_ROOT="$(mktemp -d)"
# The chmod first: a case stopped while a folder is read-only leaves one `rm -rf` cannot empty.
trap 'chmod -R u+rwX "$TMP_ROOT" 2> /dev/null || true; rm -rf "$TMP_ROOT"' EXIT

cases=0
CASE=''
export BOX=''
STACK=''
GITHUB_ENV_FILE=''
LAST_OUTPUT=''
LAST_STATUS=0

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- docker calls ---\n'
    sed 's/^/    /' "$BOX/docker.log" 2> /dev/null || true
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

# STUB_READER_GONE — the connection drops right after the line with the previous tag: nobody reads the
# rest of the output, and the command on the box only notices when it writes again.
# STUB_NO_READER — the connection is gone from the start. The command begins once a write fails.
cat > "$STUBS/ssh" << 'STUB'
#!/usr/bin/env bash
[ "$1" = box ] || exit 255
shift
if [ -n "${STUB_READER_GONE:-}" ]; then
    bash -c "$*" 2>&1 | sed '/^PREVIOUS_IMAGE_TAG=/q'
    exit 255
fi
if [ -n "${STUB_NO_READER:-}" ]; then
    { (trap '' PIPE; while echo; do :; done) 2> /dev/null; exec bash -c "$*"; } 2>&1 | true
    exit 255
fi
echo "$$" > "$BOX/shell.pid"
exec bash -c "$*"
STUB

# STUB_SCP_DIES_AT — the copy to a path that ends like this stops half-way.
cat > "$STUBS/scp" << 'STUB'
#!/usr/bin/env bash
target="${2#box:}"
if [ -n "${STUB_SCP_DIES_AT:-}" ] && [[ "$target" == *"$STUB_SCP_DIES_AT" ]]; then
    head -c 5 "$1" > "$target"
    echo 'stub: connection lost' >&2
    exit 1
fi
cat "$1" > "$target"
STUB

# STUB_MIGRATION — what happens at the migration gate, when the new files are live and nothing else has
# changed yet:
#   fails             it exits 7
#   fails-env-edited  the same, after somebody added a line to .env by hand
#   fails-env-new     the same, but the edit made a new file, as `sed -i` does
#   fails-read-only   the same, after the live Caddyfile became read-only
#   reboot            the box goes down: systemd sends a login session SIGHUP and SIGTERM. The shell on the
#                     box and deploy.sh are alive and ours: the shell wrote its own number and waits for
#                     deploy.sh, which waits for this stub.
# STUB_LAST_CALL_FAILS — the last docker call of deploy.sh, after the pin, fails.
cat > "$STUBS/docker" << 'STUB'
#!/usr/bin/env bash
printf '%s\n' "$*" >> "$BOX/docker.log"
case "$*" in
    'image inspect '*) printf '%s@sha256:1111\n' "${3%:*}" ;;
    *' run --rm --no-deps migrator')
        case "${STUB_MIGRATION:-}" in
            fails-env-edited) echo 'ADDED_BY_HAND=1' >> .env ;;
            fails-env-new) sed -i '$a ADDED_BY_HAND=1' .env ;;
            fails-read-only) chmod 444 .docker/hetzner/Caddyfile ;;
            reboot)
                kill -HUP "$(< "$BOX/shell.pid")"
                kill -TERM "$(< "$BOX/shell.pid")" "$PPID"
                ;;
        esac
        [ -z "${STUB_MIGRATION:-}" ] || exit 7
        ;;
    *' ps') [ -z "${STUB_LAST_CALL_FAILS:-}" ] || exit 3 ;;
esac
STUB
# STUB_NO_RENAME — the new saved copy cannot be renamed to .previous. Any other call runs the real mv.
cat > "$STUBS/mv" << 'STUB'
#!/usr/bin/env bash
if [ -n "${STUB_NO_RENAME:-}" ] && [ "$*" = '.previous.new .previous' ]; then
    echo 'stub: cannot rename' >&2
    exit 1
fi
PATH="${PATH#*:}"
exec mv "$@"
STUB
chmod +x "$STUBS/ssh" "$STUBS/scp" "$STUBS/docker" "$STUBS/mv"

# ── the steps ────────────────────────────────────────────────────────────────────────────────────
step_text() {
    awk -v name="      - name: $1" '
        /^      - name: / { in_step = ($0 == name); in_run = 0; next }
        in_step && /^        run: \|$/ { in_run = 1; next }
        in_step && in_run { sub(/^          /, ""); print }
    ' "$WORKFLOW"
}
tag_step="$(step_text 'Resolve image tag')"
sync_step="$(step_text 'Sync the stack files to the box')"
roll_step="$(step_text 'Deploy (pull → migrate → up)')"
for step in "$tag_step" "$sync_step" "$roll_step"; do
    [ -n "$step" ] || fail 'deploy.yml has no step "Resolve image tag", "Sync the stack files to the box" or "Deploy (pull → migrate → up)" with a run block'
done

# The checkout of one release on the runner.
for release in 0 A B C; do
    checkout="$TMP_ROOT/checkout-$release"
    mkdir -p "$checkout/.docker/hetzner" "$checkout/scripts/hetzner"
    printf '# release %s\nservices: {}\n' "$release" > "$checkout/compose.hetzner.yaml"
    printf '# release %s\n' "$release" > "$checkout/.docker/hetzner/Caddyfile"
    { cat "$DEPLOY_SH"; printf '# release %s\n' "$release"; } > "$checkout/scripts/hetzner/deploy.sh"
    echo 'services: {}' > "$checkout/compose.backup.yaml"
    echo '#!/usr/bin/env bash' > "$checkout/scripts/hetzner/backup.sh"
done

tag_of() {
    case "$1" in
        A) echo sha-aaaaaaa ;;
        B) echo sha-bbbbbbb ;;
        C) echo sha-ccccccc ;;
    esac
}

# Usage: put_release <release> <folder>
put_release() {
    mkdir -p "$2/.docker/hetzner"
    cp "$TMP_ROOT/checkout-$1/compose.hetzner.yaml" "$2/compose.hetzner.yaml"
    cp "$TMP_ROOT/checkout-$1/.docker/hetzner/Caddyfile" "$2/.docker/hetzner/Caddyfile"
    cp "$TMP_ROOT/checkout-$1/scripts/hetzner/deploy.sh" "$2/deploy.sh"
}

# A box that runs release A. An earlier deploy left release 0 in .previous/ and in .incoming/, and
# nobody can write to those old files: a root session can leave them like that.
new_box() {
    BOX="$(mktemp -d "$TMP_ROOT/box.XXXXXX")"
    STACK="$BOX/opt/lotro"
    GITHUB_ENV_FILE="$BOX/github-env"
    : > "$BOX/docker.log"
    echo 'MaxRetentionSec=14day' > "$BOX/retention.conf"
    put_release A "$STACK"
    put_release 0 "$STACK/.previous"
    put_release 0 "$STACK/.incoming"
    for file in $STACK_FILES; do
        chmod 444 "$STACK/.previous/$file" "$STACK/.incoming/$file"
    done
    printf 'IMAGE_TAG=sha-aaaaaaa\nOTHER=value\n' > "$STACK/.env"
    chmod 600 "$STACK/.env"
}

# Usage: run_step <step text> <release> [NAME=value…]
run_step() {
    local text="$1" release="$2"
    shift 2
    LAST_STATUS=0
    LAST_OUTPUT="$(cd "$TMP_ROOT/checkout-$release" && env PATH="$STUBS:$PATH" STACK_DIR="$STACK" GITHUB_ENV="$GITHUB_ENV_FILE" \
        TAG="$(tag_of "$release")" EXPECTED_DIGESTS='ghcr.io/x/api@sha256:1111 ghcr.io/x/web@sha256:1111' \
        "$@" bash -c "${text//"$RETENTION_CONF"/"$BOX/retention.conf"}" < /dev/null 2>&1)" || LAST_STATUS=$?
}
upload() { run_step "$sync_step" "$@"; }
# The roll starts with an empty GITHUB_ENV and an empty docker log, so a case reads only its last roll.
roll() {
    : > "$GITHUB_ENV_FILE"
    : > "$BOX/docker.log"
    run_step "$roll_step" "$@"
}
# A whole deploy. The upload must be green, or the job would stop there.
deploy() {
    upload "$1"
    [ "$LAST_STATUS" -eq 0 ] || fail 'the upload failed'
    roll "$@"
}

holds() {
    cmp -s "$TMP_ROOT/checkout-$1/compose.hetzner.yaml" "$2/compose.hetzner.yaml" \
        && cmp -s "$TMP_ROOT/checkout-$1/.docker/hetzner/Caddyfile" "$2/.docker/hetzner/Caddyfile" \
        && cmp -s "$TMP_ROOT/checkout-$1/scripts/hetzner/deploy.sh" "$2/deploy.sh"
}
expect_live() { holds "$1" "$STACK" || fail "the live files are not those of release $1"; }
expect_saved() { holds "$1" "$STACK/.previous" || fail "the saved config is not that of release $1"; }
expect_status() { [ "$LAST_STATUS" -eq "$1" ] || fail "expected exit $1, got $LAST_STATUS"; }
expect_pinned() { grep -qx "IMAGE_TAG=$(tag_of "$1")" "$STACK/.env" || fail "the .env does not name release $1"; }
# What the rollback step of deploy.yml gets: the tag, or nothing.
expect_target() {
    [ "$(cat "$GITHUB_ENV_FILE")" = "${1:+PREVIOUS_IMAGE_TAG=$1}" ] || fail "the rollback step gets \"$(cat "$GITHUB_ENV_FILE")\""
}
expect_no_docker() { [ ! -s "$BOX/docker.log" ] || fail 'docker ran'; }
says() { grep -qF -- "$1" <<< "$LAST_OUTPUT" || fail "the output does not say: $1"; }
# Root writes to a file at any mode, so these cases would prove nothing.
runs_as_root() {
    [ "$(id -u)" -eq 0 ] || return 1
    printf -- '- [%s] SKIPPED: this suite runs as root, and root can write to a read-only file\n' "$CASE"
}

# ── the tag ──────────────────────────────────────────────────────────────────────────────────────
CASE='the tag to deploy'
# Usage: resolve_tag <image_tag input> <short sha of the gate>
resolve_tag() {
    : > "$BOX/github-output"
    LAST_STATUS=0
    LAST_OUTPUT="$(INPUT_IMAGE_TAG="$1" GATE_SHORT_SHA="$2" GITHUB_OUTPUT="$BOX/github-output" bash -c "$tag_step" 2>&1)" || LAST_STATUS=$?
}
new_box
for refused in latest v0.19.0 1a2b3c4 sha-1a2b3c sha-0123456789abcdef0123456789abcdef012345678 sha-1a2b3cX \
    "sha-1a2b3c4';id;'" "';id;'sha-1a2b3c4"; do
    resolve_tag "$refused" 1a2b3c4
    expect_status 1
    [ ! -s "$BOX/github-output" ] || fail "the tag $refused reached the next steps"
    says '::error::Refusing image tag'
done
for accepted in sha-1a2b3c4 sha-0123456789abcdef0123456789abcdef01234567; do
    resolve_tag "$accepted" 7777777
    expect_status 0
    grep -qx "tag=$accepted" "$BOX/github-output" || fail "the tag $accepted was not taken"
done
resolve_tag '' 1a2b3c4
expect_status 0
grep -qx 'tag=sha-1a2b3c4' "$BOX/github-output" || fail 'a run without image_tag must deploy the commit of the gate'
pass 'only sha-<commit> is deployed, never latest or a version'

# ── a good deploy ────────────────────────────────────────────────────────────────────────────────
CASE='a good deploy'
new_box
inode_before="$(ls -i "$STACK/.docker/hetzner/Caddyfile")"
upload B
expect_status 0
expect_live A
expect_saved 0
holds B "$STACK/.incoming" || fail 'the new files did not arrive in .incoming/'
roll B
expect_status 0
expect_live B
expect_saved A
expect_pinned B
expect_target sha-aaaaaaa
[ "$(ls -i "$STACK/.docker/hetzner/Caddyfile")" = "$inode_before" ] \
    || fail 'the Caddyfile is a new file, so the running Caddy still reads the old one'
grep -qF 'image inspect ghcr.io/x/web:sha-bbbbbbb ' "$BOX/docker.log" \
    || fail 'the tag or the checked digests did not reach deploy.sh'
pass 'the upload changes no live file, then the roll swaps them and saves the old ones'

CASE='what the box gets from the runner'
# A real box has none of the runner's variables, so here only the command itself can bring them.
new_box
upload B
expect_status 0
: > "$BOX/docker.log"
run_step "export -n STACK_DIR TAG EXPECTED_DIGESTS
$roll_step" B
expect_status 0
expect_live B
expect_pinned B
grep -qF 'image inspect ghcr.io/x/web:sha-bbbbbbb ' "$BOX/docker.log" \
    || fail 'the checked digests did not reach deploy.sh, so it did not check the images'
pass 'the folder, the tag and the checked digests'

CASE='a new box'
new_box
rm -rf "$STACK/compose.hetzner.yaml" "$STACK/.docker" "$STACK/deploy.sh"
deploy B
expect_status 0
expect_live B
for file in $STACK_FILES; do
    [ ! -e "$STACK/.previous/$file" ] || fail "there was no live $file to save, so .previous/ must not hold an older one"
done
pass 'a box with no stack files yet gets them'

CASE='an earlier deploy was cut off while it saved the config'
# The new copy must not mix with the half-made one. With no live files, nothing would write over it.
new_box
rm -rf "$STACK/compose.hetzner.yaml" "$STACK/.docker" "$STACK/deploy.sh"
put_release 0 "$STACK/.previous.new"
deploy B
expect_status 0
expect_live B
for file in $STACK_FILES; do
    [ ! -e "$STACK/.previous/$file" ] || fail "$file of the half-made copy was saved as the last good one"
done
pass 'the next one works, and saves nothing of the half-made copy'

# ── a deploy that stops ──────────────────────────────────────────────────────────────────────────
CASE='deploy.sh stops at its first checks'
new_box
mv "$STACK/.env" "$BOX/env.away"
deploy B
expect_status 2
says '.env is missing'
expect_no_docker
expect_live A
expect_target ''
pass 'the old files are back, although there is no tag to roll back to'

CASE='the next deploy after such a stop'
mv "$BOX/env.away" "$STACK/.env"
deploy C
expect_status 0
expect_live C
expect_saved A
pass 'saves the config that really ran, never the one that was not applied'

CASE='the stack folder is gone'
new_box
upload B
rm -rf "$STACK"
roll B
expect_status 1
expect_no_docker
[ ! -e "$TMP_ROOT/checkout-B/.previous" ] || fail 'the command ran in the folder where ssh starts'
pass 'the command stops, and never runs in the folder where ssh starts'

CASE='the upload breaks half-way'
new_box
upload B STUB_SCP_DIES_AT=/Caddyfile
expect_status 1
expect_live A
expect_saved 0
deploy C
expect_status 0
expect_live C
expect_saved A
pass 'changes no live file and no saved one, and the next deploy works'

CASE='a stack folder that deploy cannot write to'
if ! runs_as_root; then
    new_box
    chmod 555 "$STACK"
    upload B
    chmod 755 "$STACK"
    expect_status 1
    expect_live A
    says "::error::The deploy user cannot write to $STACK"
    pass 'the upload stops and names the repair'
fi

CASE='a live file that deploy cannot write'
if ! runs_as_root; then
    new_box
    chmod 444 "$STACK/.docker/hetzner/Caddyfile"
    deploy B
    expect_status 1
    expect_no_docker
    expect_live A
    says "::error::Could not copy .docker/hetzner/Caddyfile from .incoming to . in $STACK."
    says 'ensure_stack_directories'
    if grep -qF 'was not put back' <<< "$LAST_OUTPUT"; then fail 'the file never changed, so nothing is missing'; fi
    pass 'the file before it goes back, and the error names the file and the repair'
fi

CASE='the live config cannot be saved'
# A part of the older copy stays, and .previous itself can be written. Without the check `mv` would put
# the new copy inside it, and a failed roll would read the older files.
if ! runs_as_root; then
    new_box
    chmod 555 "$STACK/.previous/.docker/hetzner"
    deploy B
    chmod 755 "$STACK/.previous/.docker/hetzner"
    expect_status 1
    expect_no_docker
    expect_live A
    says "::error::Could not save the live config to $STACK/.previous"
    pass 'nothing is swapped'
fi

# There is no live file to save, so nothing would write over the older files, and a failed roll would
# put them on the box as the old config. A deploy that was cut off leaves a .previous.new.
for older in .previous .previous.new; do
    CASE="an older $older that cannot be removed, on a box with no stack files"
    if ! runs_as_root; then
        new_box
        [ -d "$STACK/$older" ] || put_release 0 "$STACK/$older"
        for file in $STACK_FILES; do rm -f "$STACK/$file"; done
        chmod 555 "$STACK/$older"
        deploy B STUB_MIGRATION=fails
        expect_status 1
        expect_no_docker
        says "::error::Could not save the live config to $STACK/.previous"
        for file in $STACK_FILES; do
            [ ! -e "$STACK/$file" ] || fail "$file was put in place"
        done
        pass 'nothing is put in place'
    fi
done

CASE='the new saved copy cannot be renamed'
new_box
deploy B STUB_NO_RENAME=1
expect_status 1
expect_no_docker
expect_live A
says "::error::Could not save the live config to $STACK/.previous"
pass 'nothing is swapped, because there is no saved config to go back to'

CASE='a live file that cannot be saved'
# The file can still be written, so without the check the swap would go through with no copy of it.
if ! runs_as_root; then
    new_box
    chmod 200 "$STACK/.docker/hetzner/Caddyfile"
    deploy B
    chmod 644 "$STACK/.docker/hetzner/Caddyfile"
    expect_status 1
    expect_no_docker
    expect_live A
    expect_saved 0
    says "::error::Could not save the live config to $STACK/.previous"
    pass 'nothing is swapped, and the older saved config is still whole'
fi

CASE='no folder for the new copy, on a box with no stack files'
# There is no live file to save, so without the check the older saved config would go for nothing.
if ! runs_as_root; then
    new_box
    upload B
    rm -rf "$STACK/compose.hetzner.yaml" "$STACK/.docker" "$STACK/deploy.sh"
    chmod 555 "$STACK"
    roll B
    chmod 755 "$STACK"
    expect_status 1
    expect_no_docker
    expect_saved 0
    says "::error::Could not save the live config to $STACK/.previous"
    pass 'nothing is put in place, and the older saved config is still whole'
fi

for edit in fails-env-edited fails-env-new; do
    CASE="a failed migration, and an .env edited meanwhile ($edit)"
    new_box
    deploy B STUB_MIGRATION="$edit"
    expect_status 7
    expect_live A
    expect_saved A
    expect_pinned A
    expect_target sha-aaaaaaa
    pass 'the old files are back, the exit code is that of deploy.sh, and CD learns the previous tag'
done

CASE='a failed roll of the tag the box already runs'
# A run with an image_tag brings the config of the newest commit, so the files can differ.
new_box
deploy B STUB_MIGRATION=fails TAG=sha-aaaaaaa
expect_status 7
expect_live A
pass 'the old files are back, although .env names the tag'

CASE='a good roll of the tag the box already runs'
# The IMAGE_TAG line stays the same here too, but nothing failed.
new_box
deploy B TAG=sha-aaaaaaa
expect_status 0
expect_live B
expect_saved A
pass 'the new files stay'

CASE='a failed roll and no tag in .env'
new_box
echo 'OTHER=value' > "$STACK/.env"
deploy B STUB_MIGRATION=fails
expect_status 7
expect_live A
expect_target ''
pass 'the old files are back without the rollback step'

CASE='a failed roll and a tag in .env that is no image tag'
new_box
echo 'IMAGE_TAG=sha-1a2b3c4;id' > "$STACK/.env"
deploy B STUB_MIGRATION=fails
expect_status 7
expect_live A
expect_target ''
says '::warning::Ignoring an unusable previous image tag'
pass 'the rollback step gets no tag, and a warning says so'

CASE='the old files cannot go back'
if ! runs_as_root; then
    new_box
    deploy B STUB_MIGRATION=fails-read-only
    expect_status 7
    says '::error::The old config was not put back.'
    expect_saved A
    cmp -s "$STACK/.previous/deploy.sh" "$STACK/deploy.sh" || fail 'one file that cannot be written must not stop the one after it'
    pass 'the error says so, the other files go back, and the exit code stays that of deploy.sh'
fi

CASE='the connection drops during the roll'
new_box
deploy B STUB_READER_GONE=1
[ "$LAST_STATUS" -ne 0 ] || fail 'the step must be red'
expect_live A
expect_pinned A
pass 'the box puts the old files back by itself'

CASE='the connection is gone, and a live file cannot be written'
# The error line about that file has no reader, and the shell on the box writes it itself.
if ! runs_as_root; then
    new_box
    chmod 444 "$STACK/.docker/hetzner/Caddyfile"
    deploy B STUB_NO_READER=1
    [ "$LAST_STATUS" -ne 0 ] || fail 'the step must be red'
    expect_no_docker
    expect_live A
    pass 'the file before it still goes back'
fi

CASE='the box reboots during the roll'
new_box
deploy B STUB_MIGRATION=reboot
[ "$LAST_STATUS" -ne 0 ] || fail 'the step must be red'
expect_live A
expect_pinned A
pass 'the old files are back before the box goes down'

CASE='a failure after the tag is pinned'
new_box
deploy B STUB_LAST_CALL_FAILS=1
expect_status 3
expect_pinned B
expect_live B
expect_saved A
expect_target sha-aaaaaaa
pass 'the new files stay next to the new release'

CASE='an earlier deploy still runs'
new_box
upload B
expect_status 0
exec 8< "$STACK"
flock -n 8 || fail 'the test could not take the lock'
roll B
exec 8<&-
expect_status 1
expect_no_docker
expect_live A
expect_saved 0
says '::error::An earlier deploy still runs on this box'
roll B
expect_status 0
expect_live B
pass 'the new one changes nothing, and works once the earlier one is gone'

CASE='the lock of a running deploy'
# docker.log is a pipe with no reader, so the first docker call of the roll waits until the test opens it.
new_box
upload B
expect_status 0
rm "$BOX/docker.log"
mkfifo "$BOX/docker.log"
(run_step "$roll_step" B; exit "$LAST_STATUS") &
rolling=$!
for _ in {1..300}; do
    ! holds B "$STACK" || break
    sleep 0.1
done
lock=free
flock -n "$STACK" true || lock=held
exec 6<> "$BOX/docker.log"
LAST_STATUS=0
wait "$rolling" || LAST_STATUS=$?
exec 6>&-
rm "$BOX/docker.log"
expect_status 0
expect_live B
[ "$lock" = held ] || fail 'a second deploy could start beside this one'
pass 'is held until the deploy ends'

printf '\n%d assertions passed.\n' "$cases"
