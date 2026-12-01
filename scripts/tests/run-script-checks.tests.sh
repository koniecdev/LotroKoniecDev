#!/usr/bin/env bash
# Test suite for scripts/run-script-checks.sh (#1473), the runner that sends the bash checks to a
# Linux container on Windows and runs them directly everywhere else, all at the same time (#1622).
#
# Every case runs a copy of the runner inside a scratch git repo. STUB `uname`, `docker` and
# `cygpath` come first on PATH, so the Windows leg runs on Linux too, and no case starts a real
# container. pr-verify and CI run this in a step of its own before the step that runs every
# self-test through the runner: a runner that hid a failure would hide this suite's failure too.
#
# The cases that prove the scripts run at the same time wait for marker files, never for a fixed
# time, because CI runs this next to the other self-tests. The signal cases send INT, TERM and HUP
# to the runner's pid, as GitHub and a closed terminal do. Only Ctrl-C typed in a real terminal stays
# a check by hand: it reaches the runner only because job control is off while the scripts run.

set -euo pipefail
export LC_ALL=C

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
RUNNER="$SCRIPTS_DIR/run-script-checks.sh"
REAL_PIN_FILE="$SCRIPTS_DIR/../src/TranslationSystem/LotroKoniecDev.TranslationSystem.API/Dockerfile"
PIN_PATH='src/TranslationSystem/LotroKoniecDev.TranslationSystem.API/Dockerfile'
FAKE_PIN="mcr.microsoft.com/dotnet/sdk:10.0@sha256:$(printf '%064d' 7)"
WINDOWS='MINGW64_NT-10.0-26300'

# Two steps on purpose: `cd ""` succeeds, so a failed mktemp inside one $(cd …) would point the
# cleanup below at the current directory.
TMP_ROOT="$(mktemp -d)" || exit 1
TMP_ROOT="$(cd -- "$TMP_ROOT" && pwd -P)" || exit 1
[ -d "$TMP_ROOT" ] || exit 1

# A signal case starts a runner, and the INT and QUIT cases start it in a process group of its own.
# If this suite stops in the middle of such a case, nothing else would stop that runner and the
# scripts under it. IN_FLIGHT is 1 only while a case's runner may run, so the EXIT trap never kills
# the pid of a case that already ended.
IN_FLIGHT=0
runner_pid=''
MARKERS=''
stop_all() {
    [ "$IN_FLIGHT" -eq 1 ] || return 0
    kill -KILL "$runner_pid" 2> /dev/null || true
    if [ -s "$MARKERS/slow.pids" ]; then
        # shellcheck disable=SC2046 # two pids, split on purpose
        kill -KILL $(cat "$MARKERS/slow.pids") 2> /dev/null || true
    fi
    IN_FLIGHT=0
}
trap 'stop_all; rm -rf "$TMP_ROOT"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP

# Git exports GIT_DIR and the like to a hook. Left in place, they would point every scratch repo
# below at the real one.
for var in $(git rev-parse --local-env-vars); do
    unset "$var"
done
# No git maintenance in the background after a commit: its lock file can vanish under a copy (#1631).
printf '[maintenance]\n\tauto = false\n' > "$TMP_ROOT/gitconfig" || exit 1
export GIT_CONFIG_GLOBAL="$TMP_ROOT/gitconfig" GIT_CONFIG_SYSTEM=/dev/null
export GIT_AUTHOR_NAME=run-script-checks-tests GIT_AUTHOR_EMAIL=tests@localhost
export GIT_COMMITTER_NAME=run-script-checks-tests GIT_COMMITTER_EMAIL=tests@localhost

cases=0
CASE=""
LAST_STATUS=0
OUT="$TMP_ROOT/stdout"
ERR="$TMP_ROOT/stderr"
CALLS="$TMP_ROOT/calls"
BUILD_STDIN="$TMP_ROOT/build-stdin"
GITFILE_COPY="$TMP_ROOT/gitfile-copy"
GITFILE_SOURCE="$TMP_ROOT/gitfile-source"

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- stdout ---\n%s\n  --- stderr ---\n%s\n  --- calls ---\n%s\n' \
        "$(cat "$OUT")" "$(cat "$ERR")" "$(cat "$CALLS" 2> /dev/null)" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Stubs --------------------------------------------------------------------------------------
# STUB_UNAME          — what `uname -s` prints (default: Linux)
# STUB_INFO_STATUS    — `docker info` exits with this (default: 0, and prints STUB_OS_TYPE)
# STUB_OS_TYPE        — the OSType `docker info` prints (default: linux)
# STUB_IMAGE_EXISTS   — 1: `docker image inspect` finds the image
# STUB_BUILD_FAIL     — 1: `docker build` fails
# STUB_PRUNE_FAIL     — 1: `docker image prune` fails
# STUB_RUN_STATUS     — `docker run` exits with this (default: 0)
# Each docker call is one line in STUB_CALLS: the values of the two MSYS path-conversion switches,
# then every argument in brackets. `timeout` answers `--version` as GNU timeout does; any other
# call writes its own line the same way, then runs the command it got. cygpath marks what it
# converted with `M:`, as a drive letter would.
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/timeout" << 'STUB'
#!/usr/bin/env bash
if [ "$1" = --version ]; then
    echo 'timeout (GNU coreutils) stub'
    exit 0
fi
{
    printf 'timeout'
    printf ' [%s]' "$@"
    printf '\n'
} >> "$STUB_CALLS"
shift
exec "$@"
STUB
cat > "$BIN/uname" << 'STUB'
#!/usr/bin/env bash
printf '%s\n' "${STUB_UNAME:-Linux}"
STUB
cat > "$BIN/cygpath" << 'STUB'
#!/usr/bin/env bash
[ "$#" -eq 2 ] && [ "$1" = -m ] || { echo "stub cygpath: unexpected call '$*'" >&2; exit 1; }
printf 'M:%s\n' "$2"
STUB
cat > "$BIN/docker" << 'STUB'
#!/usr/bin/env bash
{
    printf 'docker(MSYS_NO_PATHCONV=%s MSYS2_ARG_CONV_EXCL=%s)' "${MSYS_NO_PATHCONV-unset}" "${MSYS2_ARG_CONV_EXCL-unset}"
    printf ' [%s]' "$@"
    printf '\n'
} >> "$STUB_CALLS"
case "$1" in
    info)
        status="${STUB_INFO_STATUS:-0}"
        [ "$status" -eq 0 ] || exit "$status"
        printf '%s\n' "${STUB_OS_TYPE:-linux}"
        ;;
    image)
        case "$2" in
            inspect) [ "${STUB_IMAGE_EXISTS:-0}" = 1 ] ;;
            prune) [ "${STUB_PRUNE_FAIL:-0}" != 1 ] ;;
            *) echo "stub docker: unexpected call '$*'" >&2; exit 1 ;;
        esac
        ;;
    build)
        cat > "$STUB_BUILD_STDIN"
        echo 'stub build log line'
        [ "${STUB_BUILD_FAIL:-0}" != 1 ]
        ;;
    run)
        for arg in "$@"; do
            case "$arg" in
                *:/repo/.git:ro)
                    source="${arg%:/repo/.git:ro}"
                    source="${source#M:}"
                    printf '%s\n' "$source" > "$STUB_GITFILE_SOURCE"
                    cp "$source" "$STUB_GITFILE_COPY"
                    ;;
            esac
        done
        exit "${STUB_RUN_STATUS:-0}"
        ;;
    *)
        echo "stub docker: unexpected call '$*'" >&2
        exit 1
        ;;
esac
STUB
chmod +x "$BIN/timeout" "$BIN/uname" "$BIN/cygpath" "$BIN/docker"

# A PATH with only the tools a case names, so a real docker, cygpath or timeout on the machine
# cannot answer for a missing one.
link_tools() {
    local dir="$1" tool
    shift
    mkdir -p "$dir"
    for tool in bash dirname basename git "$@"; do
        ln -s "$(command -v "$tool")" "$dir/$tool"
    done
    cp "$BIN/uname" "$dir/uname"
}
NO_DOCKER_BIN="$TMP_ROOT/no-docker-bin"
link_tools "$NO_DOCKER_BIN"
NO_CYGPATH_BIN="$TMP_ROOT/no-cygpath-bin"
link_tools "$NO_CYGPATH_BIN"
cp "$BIN/docker" "$NO_CYGPATH_BIN/docker"
NO_TIMEOUT_BIN="$TMP_ROOT/no-timeout-bin"
link_tools "$NO_TIMEOUT_BIN" grep mktemp rm cat cp
cp "$BIN/docker" "$BIN/cygpath" "$NO_TIMEOUT_BIN/"
# Windows' own timeout.exe: it refuses `--version`, and it would refuse a docker command too.
WINDOWS_TIMEOUT_BIN="$TMP_ROOT/windows-timeout-bin"
mkdir -p "$WINDOWS_TIMEOUT_BIN"
cat > "$WINDOWS_TIMEOUT_BIN/timeout" << 'STUB'
#!/usr/bin/env bash
printf 'windows-timeout [%s]\n' "$*" >> "$STUB_CALLS"
echo 'ERROR: Invalid syntax.' >&2
exit 1
STUB
chmod +x "$WINDOWS_TIMEOUT_BIN/timeout"

# --- Scratch repos ------------------------------------------------------------------------------
# make_repo <name> [pin file content] — prints the path of a new committed repo with the runner, a
# pin file and these scripts: ok.sh (exit 0), red.sh (exit 1), three.sh (exit 3, a line on stdout
# and one on stderr) and stdin.sh (exit 9 when it can read a line).
make_repo() {
    local repo="$TMP_ROOT/$1"
    [ ! -e "$repo" ] || { echo "make_repo: $repo exists" >&2; exit 1; }
    mkdir -p "$repo/scripts" "$(dirname "$repo/$PIN_PATH")"
    cp "$RUNNER" "$repo/scripts/run-script-checks.sh"
    printf '%s\n' "${2-FROM $FAKE_PIN AS build}" > "$repo/$PIN_PATH"
    printf '#!/usr/bin/env bash\necho ok ran\n' > "$repo/scripts/ok.sh"
    printf '#!/usr/bin/env bash\necho red ran\nexit 1\n' > "$repo/scripts/red.sh"
    printf '#!/usr/bin/env bash\necho three ran\necho three warned >&2\nexit 3\n' > "$repo/scripts/three.sh"
    printf '#!/usr/bin/env bash\nif read -r line; then exit 9; fi\n' > "$repo/scripts/stdin.sh"
    chmod +x "$repo/scripts/"*.sh
    # It runs inside $(…), where `set -e` does not reach, so every step checks itself.
    git -C "$repo" init -q \
        && git -C "$repo" add . \
        && git -C "$repo" update-index --chmod=+x -- scripts/run-script-checks.sh scripts/ok.sh \
            scripts/red.sh scripts/three.sh scripts/stdin.sh \
        && git -C "$repo" commit -q -m init > /dev/null \
        || { echo "make_repo: git could not create $repo" >&2; exit 1; }
    printf '%s\n' "$repo"
}

# run_runner <repo> [VAR=value ...] -- <runner arguments ...>
# Runs the repo's copy of the runner by its path, from outside the repo, with no input. GITHUB_ACTIONS
# is empty unless a case sets it, because CI sets it for this suite too.
run_runner() {
    local repo="$1" envs=()
    shift
    while [ "$#" -gt 0 ] && [ "$1" != -- ]; do
        envs+=("$1")
        shift
    done
    shift
    : > "$CALLS"
    rm -f "$BUILD_STDIN" "$GITFILE_COPY" "$GITFILE_SOURCE"
    LAST_STATUS=0
    (
        cd "$TMP_ROOT"
        env PATH="$BIN:$PATH" STUB_CALLS="$CALLS" STUB_BUILD_STDIN="$BUILD_STDIN" \
            STUB_GITFILE_COPY="$GITFILE_COPY" STUB_GITFILE_SOURCE="$GITFILE_SOURCE" GITHUB_ACTIONS= \
            ${envs[@]+"${envs[@]}"} \
            "$repo/scripts/run-script-checks.sh" "$@" < /dev/null
    ) > "$OUT" 2> "$ERR" || LAST_STATUS=$?
}

# wait_for <seconds> <command ...> — runs the command every 0.1 s until it succeeds; 1 when time runs
# out.
wait_for() {
    local tries=$(($1 * 10))
    shift
    until "$@"; do
        tries=$((tries - 1))
        [ "$tries" -gt 0 ] || return 1
        sleep 0.1
    done
}

# check_github_shape — the runner's stdout as GitHub reads it: every ::stop-commands::<token> has
# its ::<token>:: line, the groups outside those regions open and close in turn, and no ::error::
# line of the runner sits inside a group.
check_github_shape() {
    local problem
    problem="$(awk '
        token != "" { if ($0 == "::" token "::") { token = "" }; next }
        /^::stop-commands::/ { token = substr($0, 18); if (token == "") { print "line " NR ": a stop line with no token"; exit } ; next }
        /^::group::/ { if (open) { print "line " NR ": a group opens inside a group"; exit }; open = 1; next }
        /^::endgroup::$/ { if (!open) { print "line " NR ": a group closes that never opened"; exit }; open = 0; next }
        /^::error::/ { if (open) { print "line " NR ": an error line inside a group"; exit }; next }
        END { if (token != "") { print "a stop region never ends" } else if (open) { print "a group never closes" } }
    ' "$OUT")"
    [ -z "$problem" ] || fail "GitHub would read this output wrong: $problem"
}

# block_after <first line> <line count> — prints <line count> stdout lines, from the first one that
# starts with <first line>. The summary repeats each header, so only the first match counts.
block_after() {
    awk -v first="$1" -v count="$2" '!found && index($0, first) == 1 { take = count; found = 1 } take > 0 { print; take-- }' "$OUT"
}

expect_status() {
    [ "$LAST_STATUS" -eq "$1" ] || fail "expected exit $1, got $LAST_STATUS"
}

expect_out() {
    grep -qF -- "$1" "$OUT" || fail "stdout lacks: $1"
}

expect_err() {
    grep -qF -- "$1" "$ERR" || fail "stderr lacks: $1"
}

expect_call() {
    grep -qF -- "$1" "$CALLS" || fail "no docker call contains: $1"
}

expect_no_call() {
    ! grep -qF -- "$1" "$CALLS" || fail "a docker call contains: $1"
}

run_call() {
    grep -F -- '[run]' "$CALLS" || true
}

# --- Direct leg ---------------------------------------------------------------------------------
REPO="$(make_repo main)"

CASE='direct: one green script'
run_runner "$REPO" -- scripts/ok.sh
expect_status 0
expect_out 'ok ran'
expect_out '== scripts/ok.sh: exit 0 in '
expect_out '== 1 script(s) in '
[ ! -s "$CALLS" ] || fail 'Linux called docker'
pass 'exit 0, the script ran, no docker call'

CASE='direct: a red script stays red'
run_runner "$REPO" -- scripts/red.sh
expect_status 1
expect_out '== scripts/red.sh: exit 1 in '
pass 'exit 1'

CASE='direct: every script runs, the highest exit wins'
run_runner "$REPO" -- scripts/red.sh scripts/three.sh scripts/ok.sh
expect_status 3
for name in red three ok; do
    expect_out "$name ran"
done
expect_out '== scripts/three.sh: exit 3 in '
expect_out 'highest exit 3'
block="$(block_after '== scripts/three.sh: exit 3 in ' 3)"
[ "$(sed -n '2,3p' <<< "$block")" = $'three ran\nthree warned' ] \
    || fail "the stderr line of three.sh is not in its block: $block"
[ ! -s "$ERR" ] || fail 'the runner wrote to stderr; a script'"'"'s stderr belongs in its block'
pass 'all three ran, exit 3, the stderr of three.sh in its own block'

CASE='direct: a script gets no input, as in CI'
LAST_STATUS=0
(
    cd "$TMP_ROOT"
    echo 'a line that must not reach the script' \
        | env PATH="$BIN:$PATH" "$REPO/scripts/run-script-checks.sh" scripts/stdin.sh
) > "$OUT" 2> "$ERR" || LAST_STATUS=$?
expect_status 0
pass 'the script read nothing'

CASE='direct: macOS runs directly too'
run_runner "$REPO" STUB_UNAME=Darwin -- scripts/ok.sh
expect_status 0
expect_out 'ok ran'
[ ! -s "$CALLS" ] || fail 'macOS called docker'
pass 'no docker call'

CASE='direct: a script that is not executable fails as in CI'
NOT_EXECUTABLE_REPO="$(make_repo not-executable)"
chmod -x "$NOT_EXECUTABLE_REPO/scripts/ok.sh"
run_runner "$NOT_EXECUTABLE_REPO" -- scripts/ok.sh
expect_status 126
pass 'exit 126'

CASE='direct: a repo path with a space'
SPACE_REPO="$(make_repo 'sp ace')"
run_runner "$SPACE_REPO" -- scripts/ok.sh
expect_status 0
expect_out 'ok ran'
pass 'exit 0'

# --- Direct leg: at the same time ---------------------------------------------------------------
# pair-a.sh and pair-b.sh each wait for the other's marker, so they pass only when both run at once.
# cmds.sh prints workflow commands and ends without a newline. slow.sh starts a child, writes both
# pids and waits for the child. late.sh waits for the marker `go`, then prints a line. ends.sh
# writes its pid, waits for the marker `end`, then exits 5.
PARALLEL_REPO="$(make_repo parallel)"
for side in a b; do
    other=b
    [ "$side" = a ] || other=a
    cat > "$PARALLEL_REPO/scripts/pair-$side.sh" << STUB
#!/usr/bin/env bash
echo '$side: first line'
: > "\$MARKERS/$side"
tries=600
until [ -e "\$MARKERS/$other" ]; do
    tries=\$((tries - 1))
    [ "\$tries" -gt 0 ] || { echo '$side: $other never started'; exit 1; }
    sleep 0.1
done
echo '$side: second line'
STUB
done
cat > "$PARALLEL_REPO/scripts/cmds.sh" << 'STUB'
#!/usr/bin/env bash
echo '::group::inner'
echo '::error::inner error'
echo '::stop-commands::inner-token'
printf 'no newline at the end'
STUB
cat > "$PARALLEL_REPO/scripts/slow.sh" << 'STUB'
#!/usr/bin/env bash
echo 'slow started'
sleep 300 &
printf '%s %s\n' "$$" "$!" > "$MARKERS/slow.pids.tmp"
mv "$MARKERS/slow.pids.tmp" "$MARKERS/slow.pids"
wait
STUB
cat > "$PARALLEL_REPO/scripts/late.sh" << 'STUB'
#!/usr/bin/env bash
tries=600
until [ -e "$MARKERS/go" ]; do
    tries=$((tries - 1))
    [ "$tries" -gt 0 ] || exit 1
    sleep 0.1
done
echo 'late ran'
STUB
cat > "$PARALLEL_REPO/scripts/ends.sh" << 'STUB'
#!/usr/bin/env bash
echo "$$" > "$MARKERS/ends.pid.tmp"
mv "$MARKERS/ends.pid.tmp" "$MARKERS/ends.pid"
tries=600
until [ -e "$MARKERS/end" ]; do
    tries=$((tries - 1))
    [ "$tries" -gt 0 ] || exit 1
    sleep 0.1
done
echo 'ends ran'
exit 5
STUB
chmod +x "$PARALLEL_REPO/scripts/"*.sh
RUNNER_TMP="$TMP_ROOT/runner-tmp"

CASE='direct: the scripts run at the same time, each output in one block'
MARKERS="$TMP_ROOT/markers-pair"
mkdir -p "$MARKERS" "$RUNNER_TMP"
run_runner "$PARALLEL_REPO" MARKERS="$MARKERS" TMPDIR="$RUNNER_TMP" -- scripts/pair-a.sh scripts/pair-b.sh
expect_status 0
for side in a b; do
    block="$(block_after "== scripts/pair-$side.sh: exit 0 in " 3)"
    [ "$(sed -n '2,3p' <<< "$block")" = "$side: first line"$'\n'"$side: second line" ] \
        || fail "the block of pair-$side.sh is not whole: $block"
done
expect_out '== 2 script(s), started at the same time:'
[ -z "$(ls -A "$RUNNER_TMP")" ] || fail "the runner left files in its temp folder: $(ls -A "$RUNNER_TMP")"
pass 'both waited for the other and passed, two whole blocks, no temp files left'

CASE='direct: outside GitHub Actions no line starts with ::'
run_runner "$REPO" -- scripts/ok.sh scripts/red.sh
expect_status 1
! grep -q '^::' "$OUT" || fail "a line starts with :: although GITHUB_ACTIONS is not true"
run_runner "$REPO" GITHUB_ACTIONS=false -- scripts/ok.sh scripts/red.sh
expect_status 1
! grep -q '^::' "$OUT" || fail 'a line starts with :: with GITHUB_ACTIONS=false'
pass 'plain blocks, with GITHUB_ACTIONS empty or false'

CASE='github: a passing block is a group whose workflow commands are shown, not obeyed'
run_runner "$PARALLEL_REPO" GITHUB_ACTIONS=true -- scripts/cmds.sh scripts/ok.sh
expect_status 0
check_github_shape
block="$(block_after '::group::== scripts/cmds.sh: exit 0 in ' 8)"
token="$(sed -n '2s/^::stop-commands:://p' <<< "$block")"
grep -qE '^[0-9a-f]{16}$' <<< "$token" || fail "the stop token is '$token'"
expected="$(head -1 <<< "$block")
::stop-commands::$token
::group::inner
::error::inner error
::stop-commands::inner-token
no newline at the end
::$token::
::endgroup::"
[ "$block" = "$expected" ] || fail "the block of cmds.sh is: $block"
pass 'group, stop line, the log as it was, the resume line on a line of its own, end of group'

CASE='github: a failing block names the script and its exit code outside any group'
run_runner "$REPO" GITHUB_ACTIONS=true -- scripts/ok.sh scripts/three.sh
expect_status 3
check_github_shape
block="$(block_after '::error::scripts/three.sh failed with exit 3' 6)"
token="$(sed -n '3s/^::stop-commands:://p' <<< "$block")"
[ -n "$token" ] || fail "no stop line after the header: $block"
[ "$block" = "::error::scripts/three.sh failed with exit 3
$(sed -n 2p <<< "$block")
::stop-commands::$token
three ran
three warned
::$token::" ] || fail "the block of three.sh is: $block"
[ ! -s "$ERR" ] || fail 'the runner wrote to stderr; a script'"'"'s stderr belongs in its block'
grep -q '^== scripts/three.sh: exit 3 in [0-9]*s$' <<< "$(sed -n 2p <<< "$block")" \
    || fail "the header is '$(sed -n 2p <<< "$block")'"
expect_out '::group::== scripts/ok.sh: exit 0 in '
pass 'error line, header, stdout and stderr between stop and resume, no group; ok.sh still a group'

runner_gone() {
    ! kill -0 "$runner_pid" 2> /dev/null
}
slow_gone() {
    ! kill -0 "$slow_pid" 2> /dev/null && ! kill -0 "$child_pid" 2> /dev/null
}

# A signal ignored when this suite starts (`nohup`, or `&` from a shell without job control) stays
# ignored in every child, and bash cannot trap it. GNU env can give the runner the default back;
# where env cannot (macOS), such a start fails the INT, QUIT, HUP or SIGPIPE-at-default case.
ENV_RESETS_SIGNALS=0
if env --default-signal=INT,QUIT,HUP,TERM,PIPE true > /dev/null 2>&1; then
    ENV_RESETS_SIGNALS=1
fi

# start_runner <job control: 0 or 1> <script ...> — starts the runner in GitHub mode in the
# background, its output into OUT_TARGET (default: OUT), and sets runner_pid and IN_FLIGHT. With
# IGNORE_PIPE=1 the runner starts with SIGPIPE ignored, as some callers start it. The runner does
# not get fd 3: the pipe case holds its FIFO there, and must be its only reader.
OUT_TARGET=''
IGNORE_PIPE=0
start_runner() {
    local job_control="$1" defaults=()
    shift
    rm -rf "$RUNNER_TMP" && mkdir -p "$RUNNER_TMP"
    LAST_STATUS=0
    IN_FLIGHT=1
    if [ "$ENV_RESETS_SIGNALS" -eq 1 ] && [ "$IGNORE_PIPE" -eq 1 ]; then
        defaults=('--default-signal=INT,QUIT,HUP,TERM')
    elif [ "$ENV_RESETS_SIGNALS" -eq 1 ]; then
        defaults=('--default-signal=INT,QUIT,HUP,TERM,PIPE')
    fi
    [ "$job_control" -eq 0 ] || set -m
    (
        cd "$TMP_ROOT"
        if [ "$IGNORE_PIPE" -eq 1 ]; then
            trap '' PIPE
        fi
        exec env ${defaults[@]+"${defaults[@]}"} PATH="$BIN:$PATH" GITHUB_ACTIONS=true \
            MARKERS="$MARKERS" TMPDIR="$RUNNER_TMP" \
            "$PARALLEL_REPO/scripts/run-script-checks.sh" "$@"
    ) < /dev/null > "${OUT_TARGET:-$OUT}" 2> "$ERR" 3<&- &
    runner_pid=$!
    set +m
}

# finish_runner <what stopped it> — waits up to 30 s for the runner to end, then up to 10 s for
# slow.sh and its child to be gone. Sets LAST_STATUS, slow_pid and child_pid.
finish_runner() {
    wait_for 30 runner_gone || fail "the runner did not stop within 30 s of $1"
    wait "$runner_pid" || LAST_STATUS=$?
    read -r slow_pid child_pid < "$MARKERS/slow.pids"
    wait_for 10 slow_gone || fail "slow.sh ($slow_pid) or its child ($child_pid) still runs"
    IN_FLIGHT=0
}

# stop_runner <signal> <job control: 0 or 1> — starts the runner over ok.sh and slow.sh, waits
# until slow.sh runs and the block of ok.sh is out, then sends <signal> to the runner. A job a
# script starts in the background ignores SIGINT and SIGQUIT, so those cases start the runner with
# job control on. GitHub starts a step's process with SIGINT not ignored, which is what that gives.
stop_runner() {
    MARKERS="$TMP_ROOT/markers-$1"
    mkdir -p "$MARKERS"
    start_runner "$2" scripts/ok.sh scripts/slow.sh
    wait_for 60 test -s "$MARKERS/slow.pids" || fail 'slow.sh never started'
    wait_for 60 grep -qF '::group::== scripts/ok.sh: exit 0 in ' "$OUT" \
        || fail 'the block of ok.sh never came'
    kill "-$1" "$runner_pid"
    finish_runner "a $1"
}

# GitHub cancels a step with SIGINT, then SIGTERM; a closed terminal sends SIGHUP; Ctrl-\ sends
# SIGQUIT.
for stop in 'TERM 143 0' 'INT 130 1' 'HUP 129 0' 'QUIT 131 1'; do
    read -r signal code job_control <<< "$stop"
    CASE="github: $signal stops every script with its children and prints what each wrote"
    stop_runner "$signal" "$job_control"
    expect_status "$code"
    check_github_shape
    expect_out "::error::scripts/slow.sh did not finish: the runner got SIG$signal"
    expect_out '== scripts/slow.sh: did not finish, stopped after '
    expect_out 'slow started'
    grep -qx '== scripts/slow.sh: did not finish' "$OUT" || fail 'the summary line of slow.sh is not "did not finish"'
    grep -qx "== stopped by SIG$signal before every script ended" "$OUT" \
        || fail "no line says the runner stopped on SIG$signal"
    [ ! -s "$ERR" ] || fail 'the runner wrote to stderr (a "Terminated" line?)'
    [ -z "$(ls -A "$RUNNER_TMP")" ] || fail "the runner left files in its temp folder: $(ls -A "$RUNNER_TMP")"
    pass "exit $code, slow.sh and its child gone, its log so far shown, nothing on stderr, no temp files"
done

# The output goes to a FIFO this suite holds open. Closing it while slow.sh runs, then letting
# late.sh print, makes the runner write to a pipe nobody reads (`| head` does that). With SIGPIPE at
# its default the runner's PIPE trap stops the scripts (on bash 5 its EXIT trap would too); with
# SIGPIPE ignored the write fails, `set -e` ends the runner, and only its EXIT trap does.
for IGNORE_PIPE in 0 1; do
    CASE="direct: an output nobody reads stops every script (SIGPIPE ignored: $IGNORE_PIPE)"
    MARKERS="$TMP_ROOT/markers-pipe-$IGNORE_PIPE"
    mkdir -p "$MARKERS"
    OUT_TARGET="$TMP_ROOT/runner-output-$IGNORE_PIPE"
    mkfifo "$OUT_TARGET"
    exec 3<> "$OUT_TARGET"
    start_runner 0 scripts/slow.sh scripts/late.sh
    OUT_TARGET=''
    wait_for 60 test -s "$MARKERS/slow.pids" || fail 'slow.sh never started'
    exec 3<&-
    : > "$MARKERS/go"
    finish_runner 'its output closing'
    # With SIGPIPE at its default the header promises 141. Ignored, the failed write ends it under
    # `set -e`, with no fixed code.
    if [ "$IGNORE_PIPE" -eq 0 ]; then
        expect_status 141
    fi
    [ "$LAST_STATUS" -ne 0 ] || fail 'the runner exited 0 although it could not write its output'
    [ -z "$(ls -A "$RUNNER_TMP")" ] || fail "the runner left files in its temp folder: $(ls -A "$RUNNER_TMP")"
    pass "exit $LAST_STATUS, slow.sh and its child gone, no temp files"
done
IGNORE_PIPE=0

# A stopped runner cannot see its scripts end, so ends.sh ends between two of its looks, as a script
# can just before a cancel. Its parent is the runner, so until the runner runs again it is a zombie.
# A stop takes effect only when the runner next gets the CPU. Until then, its wait for its own sleep
# can still collect ends.sh, so ends.sh ends only once ps shows the runner stopped (#1631).
is_zombie() {
    case "$(ps -o stat= -p "$1" 2> /dev/null | tr -d ' ')" in
        Z*) return 0 ;;
        *) return 1 ;;
    esac
}
is_stopped() {
    case "$(ps -o stat= -p "$1" 2> /dev/null | tr -d ' ')" in
        [Tt]*) return 0 ;;
        *) return 1 ;;
    esac
}
CASE='github: a script that ended just before the signal keeps its own exit code'
MARKERS="$TMP_ROOT/markers-ended"
mkdir -p "$MARKERS"
start_runner 0 scripts/slow.sh scripts/ends.sh
wait_for 60 test -s "$MARKERS/slow.pids" || fail 'slow.sh never started'
wait_for 60 test -s "$MARKERS/ends.pid" || fail 'ends.sh never started'
read -r ends_pid < "$MARKERS/ends.pid"
kill -STOP "$runner_pid"
wait_for 30 is_stopped "$runner_pid" || fail 'the runner did not stop'
: > "$MARKERS/end"
wait_for 30 is_zombie "$ends_pid" || fail 'ends.sh did not end'
kill -TERM "$runner_pid"
kill -CONT "$runner_pid"
finish_runner 'a TERM'
expect_status 143
check_github_shape
expect_out '::error::scripts/ends.sh failed with exit 5'
expect_out 'ends ran'
grep -qE '^== scripts/ends\.sh: exit 5 in [0-9]+s$' "$OUT" || fail 'the summary line of ends.sh is not its exit 5'
! grep -qF 'scripts/ends.sh: did not finish' "$OUT" || fail 'ends.sh is reported as stopped'
expect_out '::error::scripts/slow.sh did not finish: the runner got SIGTERM'
pass 'exit 143, ends.sh with its own exit 5, slow.sh stopped'

# --- Arguments ----------------------------------------------------------------------------------
# outside.sh exists, so only the `..` rule can refuse it.
printf '#!/usr/bin/env bash\necho outside ran\n' > "$TMP_ROOT/outside.sh"
chmod +x "$TMP_ROOT/outside.sh"
for bad in '' '/etc/passwd' 'C:/repo/scripts/ok.sh' 'scripts\ok.sh' '../outside.sh' \
    'scripts/../scripts/ok.sh' 'scripts/missing.sh' 'scripts'; do
    CASE="arguments: '$bad' is refused"
    run_runner "$REPO" STUB_UNAME="$WINDOWS" -- scripts/ok.sh "$bad"
    expect_status 2
    [ ! -s "$CALLS" ] || fail 'docker was called for a bad argument'
    ! grep -qE '(ok|outside) ran' "$OUT" || fail 'a script ran although an argument was bad'
    pass 'exit 2 before anything runs'
done

CASE='arguments: none'
run_runner "$REPO" --
expect_status 2
expect_err 'usage:'
pass 'exit 2 with usage'

# --- Windows leg: Docker must be there ----------------------------------------------------------
CASE='windows: no docker'
run_runner "$REPO" PATH="$NO_DOCKER_BIN" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 2
expect_err 'Docker is needed on Windows'
pass 'exit 2, never Git Bash'

CASE='windows: no cygpath'
run_runner "$REPO" PATH="$NO_CYGPATH_BIN" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 2
expect_err 'cygpath is missing'
pass 'exit 2'

# Every name Git Bash, MSYS2 and Cygwin give: each one takes the Windows leg.
for windows_name in "$WINDOWS" 'MSYS_NT-10.0-26300' 'CYGWIN_NT-10.0-26300' \
    'UCRT64_NT-10.0-26300' 'CLANG64_NT-10.0-26300'; do
    CASE="windows: Docker is not running ($windows_name)"
    run_runner "$REPO" STUB_UNAME="$windows_name" STUB_INFO_STATUS=1 -- scripts/ok.sh
    expect_status 2
    expect_err 'Docker is not running'
    expect_no_call '[run]'
    ! grep -qF 'ok ran' "$OUT" || fail 'the script ran outside a container'
    pass 'exit 2, no container'
done

CASE='windows: Docker gets 30 seconds to answer'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_INFO_STATUS=124 -- scripts/ok.sh
expect_status 2
expect_call 'timeout [30] [docker] [info] [--format] [{{.OSType}}]'
expect_err 'did not answer within 30s'
pass 'timeout 30, then exit 2 with the time-out message'

CASE="windows: Windows' own timeout.exe first on PATH is not used"
run_runner "$REPO" PATH="$WINDOWS_TIMEOUT_BIN:$BIN:$PATH" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 0
expect_call 'docker(MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL=*) [info] [--format] [{{.OSType}}]'
expect_no_call 'windows-timeout [30'
expect_call '[run]'
pass 'docker info runs plainly, exit 0'

CASE='windows: without timeout, docker info runs plainly'
run_runner "$REPO" PATH="$NO_TIMEOUT_BIN" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 0
expect_call 'docker(MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL=*) [info] [--format] [{{.OSType}}]'
expect_no_call 'timeout'
expect_call '[run]'
pass 'exit 0, no timeout call'

CASE='windows: Docker runs Windows containers'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_OS_TYPE=windows -- scripts/ok.sh
expect_status 2
expect_err "Docker runs 'windows' containers"
expect_no_call '[run]'
pass 'exit 2, no container'

# --- Windows leg: the image ---------------------------------------------------------------------
CASE='windows: the image is built from the pinned SDK image'
run_runner "$REPO" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 0
expect_call 'docker(MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL=*) [info] [--format] [{{.OSType}}]'
expect_call "docker(MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL=*) [build] [--load] [--tag]"
[ "$(head -1 "$BUILD_STDIN")" = "FROM $FAKE_PIN" ] || fail "the recipe does not start with FROM $FAKE_PIN"
for needed in 'LABEL lotrokoniecdev.script-checks=true' 'install -y --no-install-recommends jq locales' \
    'en_US.UTF-8 UTF-8' 'locale-gen' "grep -qx 'en_US.utf8'" 'ENV LANG=C.UTF-8'; do
    grep -qF -- "$needed" "$BUILD_STDIN" || fail "the recipe lacks: $needed"
done
! grep -qF 'stub build log line' "$OUT" "$ERR" || fail 'a good build printed its log'
pass 'FROM the pin, plus jq, the en_US.UTF-8 locale and a UTF-8 LANG, quiet when it works'

CASE='windows: the tag comes from the recipe'
expected_tag="lotrokoniecdev-script-checks:$(git hash-object --stdin < "$BUILD_STDIN" | cut -c1-16)"
expect_call "[--tag] [$expected_tag] [-]"
expect_call "[$expected_tag] [bash] [/repo/scripts/run-script-checks.sh] [scripts/ok.sh]"
pass "$expected_tag"

CASE='windows: before a build, old labelled images go'
expect_call 'docker(MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL=*) [image] [prune] [--all] [--force] [--filter] [label=lotrokoniecdev.script-checks] [--filter] [until=168h]'
[ "$(grep -cF '[prune]' "$CALLS")" -eq 1 ] || fail 'prune ran more than once'
prune_line="$(grep -nF '[prune]' "$CALLS" | cut -d: -f1)"
build_line="$(grep -nF '[build]' "$CALLS" | cut -d: -f1)"
# A build from cached layers can keep an old creation time, so a prune after it could remove it.
[ "$prune_line" -lt "$build_line" ] || fail 'the prune runs after the build'
pass 'label and age filters, before the build'

CASE='windows: a failed prune changes nothing'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_PRUNE_FAIL=1 -- scripts/ok.sh
expect_status 0
expect_call '[run]'
pass 'exit 0, the scripts still ran'

CASE='windows: an existing image is used as it is'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 0
expect_call "[image] [inspect] [$expected_tag]"
expect_no_call '[build]'
expect_no_call '[prune]'
expect_call '[run]'
pass 'no build, no prune'

CASE='windows: a failed build'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_BUILD_FAIL=1 -- scripts/ok.sh
expect_status 2
expect_err 'stub build log line'
expect_err 'could not build the check image'
expect_no_call '[run]'
pass 'exit 2 with the build log, no container'

CASE='windows: no pin file'
NO_PIN_REPO="$(make_repo no-pin)"
rm "$NO_PIN_REPO/$PIN_PATH"
run_runner "$NO_PIN_REPO" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 2
expect_err "$PIN_PATH"
expect_no_call '[build]'
pass 'exit 2, names the file'

CASE='windows: a pin without a digest'
NO_DIGEST_REPO="$(make_repo no-digest 'FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build')"
run_runner "$NO_DIGEST_REPO" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 2
expect_err 'found no digest-pinned SDK image'
expect_no_call '[build]'
pass 'exit 2'

CASE="windows: the real $PIN_PATH still has a digest pin"
REAL_PIN_REPO="$(make_repo real-pin "$(cat "$REAL_PIN_FILE")")"
run_runner "$REAL_PIN_REPO" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 0
head -1 "$BUILD_STDIN" | grep -qE '^FROM mcr\.microsoft\.com/dotnet/sdk:[^@ ]+@sha256:[0-9a-f]{64}$' \
    || fail "the recipe starts with '$(head -1 "$BUILD_STDIN")'"
pass "$(head -1 "$BUILD_STDIN" | cut -c1-60)…"

# --- Windows leg: the container -----------------------------------------------------------------
CASE='windows: the container call'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/red.sh scripts/ok.sh
expect_status 0
call="$(run_call)"
[ "$(grep -c . <<< "$call")" -eq 1 ] || fail 'expected exactly one docker run'
for part in 'docker(MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL=*) [run] [--rm] [--init] [--pull] [never] [--user] [1654:1654] [-w] [/repo]' \
    "[-v] [M:$REPO:/repo:ro]" \
    '[-e] [GIT_CONFIG_COUNT=1] [-e] [GIT_CONFIG_KEY_0=safe.directory] [-e] [GIT_CONFIG_VALUE_0=*]' \
    '[bash] [/repo/scripts/run-script-checks.sh] [scripts/red.sh] [scripts/ok.sh]'; do
    grep -qF -- "$part" <<< "$call" || fail "the run call lacks: $part"
done
! grep -qF 'GIT_DIR' <<< "$call" || fail 'the run call sets GIT_DIR'
! grep -qF 'GIT_WORK_TREE' <<< "$call" || fail 'the run call sets GIT_WORK_TREE'
! grep -qF '/git:' <<< "$call" || fail 'a main checkout got a /git mount'
mounts="$(grep -oE '\[-v\] \[[^]]*\]' <<< "$call")"
! grep -vqE ':ro\]$' <<< "$mounts" || fail "a mount is not read-only: $mounts"
pass 'one run, non-root, read-only, converted paths, no GIT_DIR, scripts in order'

CASE='windows: the container exit is the result'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 STUB_RUN_STATUS=3 -- scripts/ok.sh
expect_status 3
pass 'exit 3 passes through'

CASE='windows: docker cannot start the container'
run_runner "$REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 STUB_RUN_STATUS=125 -- scripts/ok.sh
expect_status 2
expect_err 'docker could not start the container (exit 125)'
pass 'exit 125 becomes 2'

CASE='windows: a script git does not mark executable fails as in CI'
MODE_REPO="$(make_repo git-mode)"
git -C "$MODE_REPO" update-index --chmod=-x -- scripts/red.sh
run_runner "$MODE_REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/red.sh scripts/ok.sh
expect_status 126
expect_out '== scripts/red.sh: exit 126 (git mode 100644; fix: git update-index --chmod=+x scripts/red.sh)'
[ "$(tail -1 "$OUT")" = '== highest exit 126, with the scripts git does not mark executable' ] \
    || fail "the last line says '$(tail -1 "$OUT")'"
call="$(run_call)"
grep -qF '[/repo/scripts/run-script-checks.sh] [scripts/ok.sh]' <<< "$call" || fail 'ok.sh did not run'
! grep -qF '[scripts/red.sh]' <<< "$call" || fail 'red.sh was sent to the container'
pass 'exit 126, the other script still ran'

CASE='windows: a path typed in another letter case still has its git mode checked'
# Windows finds scripts/red.sh whatever the case; here the index spells it scripts/Red.sh.
CASE_REPO="$(make_repo letter-case)"
red_blob="$(git -C "$CASE_REPO" hash-object -w scripts/red.sh)"
git -C "$CASE_REPO" rm -q --cached -- scripts/red.sh
git -C "$CASE_REPO" update-index --add --cacheinfo "100644,$red_blob,scripts/Red.sh"
run_runner "$CASE_REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/red.sh scripts/ok.sh
expect_status 126
expect_out '== scripts/red.sh: exit 126 (git mode 100644;'
! grep -qF 'is not in git' "$ERR" || fail 'the path was taken as not in git'
pass 'exit 126, not "not in git"'

CASE='windows: only scripts git does not mark executable'
run_runner "$MODE_REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/red.sh
expect_status 126
[ ! -s "$CALLS" ] || fail 'docker was called with nothing to run'
pass 'exit 126, no docker call'

CASE='windows: a repo path with a space'
run_runner "$SPACE_REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 0
expect_call "[-v] [M:$SPACE_REPO:/repo:ro]"
pass 'the mount keeps the path in one piece'

CASE='windows: a folder that is not a git checkout'
NO_GIT_REPO="$(make_repo no-git)"
rm -rf "$NO_GIT_REPO/.git"
run_runner "$NO_GIT_REPO" GIT_CEILING_DIRECTORIES="$TMP_ROOT" STUB_UNAME="$WINDOWS" -- scripts/ok.sh
expect_status 2
expect_err 'git could not read the index'
[ ! -s "$CALLS" ] || fail 'docker was called outside a checkout'
pass 'exit 2, no docker call'

CASE='windows: a script that is not in git'
UNTRACKED_REPO="$(make_repo untracked)"
printf '#!/usr/bin/env bash\nexit 0\n' > "$UNTRACKED_REPO/scripts/new.sh"
run_runner "$UNTRACKED_REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/new.sh
expect_status 0
expect_err 'note: scripts/new.sh is not in git'
expect_call '[scripts/new.sh]'
pass 'a note, and it runs'

CASE='windows: a worktree gets the shared .git and a file that points into it'
WORKTREE="$TMP_ROOT/worktree-a"
git -C "$REPO" worktree add -q --detach "$WORKTREE"
run_runner "$WORKTREE" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 0
call="$(run_call)"
grep -qF -- "[-v] [M:$REPO/.git:/git:ro]" <<< "$call" || fail 'no read-only /git mount of the shared .git'
grep -qF -- ':/repo/.git:ro]' <<< "$call" || fail 'no read-only file over /repo/.git'
[ "$(cat "$GITFILE_COPY")" = 'gitdir: /git/worktrees/worktree-a' ] \
    || fail "the file over /repo/.git says '$(cat "$GITFILE_COPY")'"
[ ! -e "$(cat "$GITFILE_SOURCE")" ] || fail 'the file over /repo/.git was left behind'
! grep -qF 'GIT_DIR' <<< "$call" || fail 'the run call sets GIT_DIR'
pass 'gitdir: /git/worktrees/worktree-a, removed after the run'

CASE='windows: a checkout whose .git folder lives elsewhere (--separate-git-dir)'
SEPARATE_REPO="$(make_repo separate)"
git -C "$SEPARATE_REPO" init -q --separate-git-dir="$TMP_ROOT/separate.git"
run_runner "$SEPARATE_REPO" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 0
call="$(run_call)"
grep -qF -- "[-v] [M:$TMP_ROOT/separate.git:/git:ro]" <<< "$call" || fail 'no read-only /git mount of the .git folder'
[ "$(cat "$GITFILE_COPY")" = 'gitdir: /git' ] || fail "the file over /repo/.git says '$(cat "$GITFILE_COPY")'"
pass 'gitdir: /git'

CASE='windows: a worktree whose git folder is not inside the shared one'
WORKTREE_B="$TMP_ROOT/worktree-b"
git -C "$REPO" worktree add -q --detach "$WORKTREE_B"
printf '%s\n' "$UNTRACKED_REPO/.git" > "$REPO/.git/worktrees/worktree-b/commondir"
run_runner "$WORKTREE_B" STUB_UNAME="$WINDOWS" STUB_IMAGE_EXISTS=1 -- scripts/ok.sh
expect_status 2
expect_err 'is not inside'
expect_no_call '[run]'
pass 'exit 2, no container'

printf '\nAll %d run-script-checks case(s) passed.\n' "$cases"
