#!/usr/bin/env bash
# Runs the repo's bash checks: the scripts/check-*.sh guards, scripts/claude/verify-copy.sh and the
# scripts/tests/*.tests.sh self-tests (#1473). pr-verify and CI run every self-test through it too.
#
# It starts all the scripts at the same time, because they share nothing and CI's runner has four
# cores (#1622). Each script writes to its own log, and the runner prints that log as one block when
# the script ends, so lines of two scripts never mix. In GitHub Actions a passing block is a folded
# group and a failing one gets an error line with its name and exit code. On Windows (Git Bash) it
# runs the same thing in one Linux container set up like CI's runner. Git Bash is many times slower,
# and it copies a file when a script asks for a symbolic link, so some self-tests fail although
# nothing is wrong. The container runs as a non-root user, because CI does, and some self-tests run
# other cases as root.
#
#   scripts/run-script-checks.sh <script path from the repo root>...
#
# Exit code: 0 when every script passed, otherwise the highest exit code of any script. 2 when it
# cannot run them (a bad argument, no Docker on Windows). Never a silent fallback to Git Bash. On
# SIGINT, SIGTERM, SIGHUP, SIGQUIT or SIGPIPE it stops every script, prints what each one wrote so
# far (not on SIGPIPE: nobody reads the output then), and exits with 128 plus the signal's number
# (130, 143, 129, 131, 141).
set -euo pipefail

PIN_FILE='src/TranslationSystem/LotroKoniecDev.TranslationSystem.API/Dockerfile'
IMAGE_REPOSITORY='lotrokoniecdev-script-checks'
IMAGE_LABEL='lotrokoniecdev.script-checks'
# The SDK image's own non-root user (`app`).
CONTAINER_USER='1654:1654'
DOCKER_INFO_TIMEOUT_SECONDS=30
OLD_IMAGE_AGE='168h'

PIN=''
IMAGE_TAG=''
GITFILE=''
REPO_ROOT="$(CDPATH='' cd -- "$(dirname -- "$0")/.." && pwd)"

# The scripts of run_directly, one entry per script. They are globals because the signal handler
# reads them. A state is pending, running, finished (exit code known, block not printed yet),
# printed, or stopped (the runner got a signal first).
JOB_COUNT=0
JOB_PATHS=()
JOB_PIDS=()
JOB_STATES=()
JOB_CODES=()
JOB_STARTS=()
JOB_ENDS=()
LOG_DIR=''
STOP_TOKEN=''
IN_GITHUB_ACTIONS=0
RUN_STARTED=0

die() {
    printf 'run-script-checks: %s\n' "$1" >&2
    exit 2
}

usage() {
    printf 'usage: %s <script path from the repo root>...\n' "$(basename -- "$0")" >&2
    exit 2
}

check_arguments() {
    [ "$#" -gt 0 ] || usage
    local path
    for path in "$@"; do
        case "$path" in
            '' | /* | [A-Za-z]:*) die "'$path' is not a path from the repo root" ;;
            *\\*) die "'$path' has a backslash; write paths with /" ;;
            .. | ../* | */.. | */../*) die "'$path' goes outside the repo" ;;
        esac
        [ -f "$REPO_ROOT/$path" ] || die "'$path' is not a file in the repo"
    done
}

# Git Bash and MSYS2 name the shell in front: MINGW64_NT-…, MSYS_NT-…, UCRT64_NT-…, CLANG64_NT-….
is_windows() {
    case "$(uname -s)" in
        MINGW* | MSYS* | CYGWIN* | *_NT-*) return 0 ;;
        *) return 1 ;;
    esac
}

run_directly() {
    cd "$REPO_ROOT"
    RUN_STARTED=$SECONDS
    if [ "${GITHUB_ACTIONS-}" = true ]; then
        IN_GITHUB_ACTIONS=1
    fi
    LOG_DIR="$(mktemp -d)" || die 'could not make a folder for the logs'
    # Every way out, an error under `set -e` included, stops what still runs: each script sits in a
    # process group of its own, so nothing else would.
    trap 'stop_running_scripts; rm -rf "$LOG_DIR"' EXIT
    # A log printed in GitHub Actions sits between ::stop-commands::<token> and ::<token>::, so a
    # ::group:: or ::error:: line a script prints is shown, not obeyed. The token is new on every
    # run: a nested runner (the runner's own self-test) prints stop lines of its own.
    STOP_TOKEN="$(od -An -N8 -tx1 /dev/urandom | tr -d ' \n')" || die 'could not read /dev/urandom'
    [ -n "$STOP_TOKEN" ] || die 'could not read /dev/urandom'

    local path i=0
    for path in "$@"; do
        JOB_PATHS[i]=$path
        JOB_PIDS[i]=''
        JOB_STATES[i]=pending
        JOB_CODES[i]=''
        JOB_STARTS[i]=0
        JOB_ENDS[i]=0
        i=$((i + 1))
    done
    JOB_COUNT=$i
    printf '== %d script(s), started at the same time:\n' "$JOB_COUNT"
    printf '   %s\n' "$@"

    # Besides GitHub's INT and TERM: a closed terminal or a dropped ssh session (HUP), Ctrl-\ (QUIT)
    # and a reader that closed the runner's output (PIPE, as in `| head`). The handler prints what
    # each script wrote. For PIPE it is also the only stop on bash 3.2 (macOS): bash 5 runs the EXIT
    # trap when SIGPIPE ends it, bash 3.2 does not.
    trap 'on_signal INT 130' INT
    trap 'on_signal TERM 143' TERM
    trap 'on_signal HUP 129' HUP
    trap 'on_signal QUIT 131' QUIT
    trap 'on_signal PIPE 141' PIPE
    # Job control puts each script in a process group of its own, so the handler can stop a script
    # with everything it started. It is on only while the scripts start. Left on, each `sleep` below
    # would get a group of its own too, and Ctrl-C would stop only that sleep instead of reaching
    # the handler.
    set -m
    for ((i = 0; i < JOB_COUNT; i++)); do
        # CI gives a step no input; a script that waits for some must not hang here.
        "./${JOB_PATHS[i]}" < /dev/null > "$LOG_DIR/$i.log" 2>&1 &
        JOB_PIDS[i]=$!
        JOB_STARTS[i]=$SECONDS
        JOB_STATES[i]=running
    done
    set +m

    local remaining=$JOB_COUNT
    while [ "$remaining" -gt 0 ]; do
        for ((i = 0; i < JOB_COUNT; i++)); do
            [ "${JOB_STATES[i]}" = running ] || continue
            if kill -0 "${JOB_PIDS[i]}" 2> /dev/null; then
                continue
            fi
            collect_job "$i"
            print_block "$i" ''
            remaining=$((remaining - 1))
        done
        if [ "$remaining" -gt 0 ]; then
            sleep 0.2
        fi
    done

    print_summary
}

# collect_job <index> — records the exit code of a script that has ended.
collect_job() {
    local code=0
    # Bash 3.2 and 5.2 print a "Terminated" line for a job a signal ended; its exit code says it.
    { wait "${JOB_PIDS[$1]}"; } 2> /dev/null || code=$?
    JOB_CODES[$1]=$code
    JOB_ENDS[$1]=$SECONDS
    JOB_STATES[$1]=finished
}

# print_block <index> <signal name, or empty when the script ended>
# One printf per block: bash runs a trap only between commands, so a signal never cuts a block.
print_block() {
    local i="$1" signal="$2" path="${JOB_PATHS[$1]}" header log text=''
    if [ -n "$signal" ]; then
        header="== $path: did not finish, stopped after $((JOB_ENDS[i] - JOB_STARTS[i]))s"
    else
        header="== $path: exit ${JOB_CODES[i]} in $((JOB_ENDS[i] - JOB_STARTS[i]))s"
    fi
    log="$(< "$LOG_DIR/$i.log")"

    if [ "$IN_GITHUB_ACTIONS" -eq 0 ]; then
        text="$header"$'\n'
        if [ -n "$log" ]; then
            text="$text$log"$'\n'
        fi
    else
        # A failing block stays outside any group: GitHub does not nest groups, so the error line
        # and the log must not hide in a folded one.
        if [ -n "$signal" ]; then
            text="::error::$path did not finish: the runner got SIG$signal"$'\n'"$header"$'\n'
        elif [ "${JOB_CODES[i]}" -ne 0 ]; then
            text="::error::$path failed with exit ${JOB_CODES[i]}"$'\n'"$header"$'\n'
        else
            text="::group::$header"$'\n'
        fi
        if [ -n "$log" ]; then
            text="$text::stop-commands::$STOP_TOKEN"$'\n'"$log"$'\n'"::$STOP_TOKEN::"$'\n'
        fi
        if [ -z "$signal" ] && [ "${JOB_CODES[i]}" -eq 0 ]; then
            text="$text::endgroup::"$'\n'
        fi
    fi
    printf '%s' "$text"
    JOB_STATES[i]=printed
}

# Prints one line per script in argument order, then the totals. Returns the highest exit code of
# the scripts that ended.
print_summary() {
    local i line highest=0 text=$'\n'
    for ((i = 0; i < JOB_COUNT; i++)); do
        case "${JOB_STATES[i]}" in
            finished | printed)
                line="== ${JOB_PATHS[i]}: exit ${JOB_CODES[i]} in $((JOB_ENDS[i] - JOB_STARTS[i]))s"
                if [ "${JOB_CODES[i]}" -gt "$highest" ]; then
                    highest=${JOB_CODES[i]}
                fi
                ;;
            running | stopped) line="== ${JOB_PATHS[i]}: did not finish" ;;
            *) line="== ${JOB_PATHS[i]}: did not start" ;;
        esac
        text="$text$line"$'\n'
    done
    printf '%s== %d script(s) in %ds, highest exit %d\n' \
        "$text" "$JOB_COUNT" "$((SECONDS - RUN_STARTED))" "$highest"
    return "$highest"
}

# Sends TERM to the process group of every background job bash knows. That also covers a script a
# signal cut in on before the runner stored its pid.
stop_running_scripts() {
    local pid
    for pid in $(jobs -p); do
        { kill -TERM -- "-$pid"; } 2> /dev/null || true
    done
}

# on_signal <name> <exit code> — stops every script that still runs, kills its whole process group,
# and prints what it wrote so far (not on SIGPIPE). GitHub sends SIGINT on a cancel and SIGTERM
# 7.5 s later, so the traps go first: a second signal then ends the runner at once.
on_signal() {
    local name="$1" status="$2" i
    trap - INT TERM HUP QUIT
    # The output may be a pipe nobody reads any more. The handler must still finish, so a failed
    # write neither kills it nor stops it under `set -e`.
    trap '' PIPE
    set +e
    set +m
    # A script that ended just before the signal keeps its own exit code.
    for ((i = 0; i < JOB_COUNT; i++)); do
        if [ "${JOB_STATES[i]}" = running ] && ! kill -0 "${JOB_PIDS[i]}" 2> /dev/null; then
            collect_job "$i"
        fi
    done
    stop_running_scripts
    for ((i = 0; i < JOB_COUNT; i++)); do
        if [ "${JOB_STATES[i]}" = running ]; then
            { wait "${JOB_PIDS[i]}"; } 2> /dev/null
            JOB_ENDS[i]=$SECONDS
        fi
    done
    # Nobody reads the output any more, so there is nothing to print.
    if [ "$name" = PIPE ]; then
        exit "$status"
    fi
    for ((i = 0; i < JOB_COUNT; i++)); do
        case "${JOB_STATES[i]}" in
            finished) print_block "$i" '' ;;
            running)
                print_block "$i" "$name"
                JOB_STATES[i]=stopped
                ;;
        esac
    done
    print_summary
    printf '== stopped by SIG%s before every script ended\n' "$name"
    exit "$status"
}

# Runs a command with MSYS path conversion off, so docker.exe gets /repo and the other container
# paths as written. Git for Windows reads the first variable, MSYS2 only the second.
without_path_conversion() {
    MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' "$@"
}

check_docker() {
    command -v docker > /dev/null 2>&1 \
        || die 'Docker is needed on Windows: install Docker Desktop and start it. The scripts never fall back to Git Bash.'
    command -v cygpath > /dev/null 2>&1 \
        || die 'cygpath is missing: run this from Git Bash.'

    # Only GNU timeout: Windows' own timeout.exe can come first on PATH, and it takes other arguments.
    local os_type status=0 limit=()
    if command -v timeout > /dev/null 2>&1 && timeout --version < /dev/null > /dev/null 2>&1; then
        limit=(timeout "$DOCKER_INFO_TIMEOUT_SECONDS")
    fi
    os_type="$(without_path_conversion ${limit[@]+"${limit[@]}"} \
        docker info --format '{{.OSType}}' 2> /dev/null)" || status=$?
    if [ "$status" -eq 124 ]; then
        die "Docker did not answer within ${DOCKER_INFO_TIMEOUT_SECONDS}s. Is Docker Desktop still starting?"
    fi
    [ "$status" -eq 0 ] || die 'Docker is not running: start Docker Desktop.'
    [ "$os_type" = linux ] \
        || die "Docker runs '$os_type' containers: switch Docker Desktop to Linux containers."
}

# Sets PIN to the SDK image reference, digest included.
read_pin() {
    local line
    line="$(LC_ALL=C grep -m1 -oE \
        '^FROM mcr\.microsoft\.com/dotnet/sdk:[^@ ]+@sha256:[0-9a-f]{64}' \
        "$REPO_ROOT/$PIN_FILE" 2> /dev/null)" \
        || die "found no digest-pinned SDK image (FROM mcr.microsoft.com/dotnet/sdk:…@sha256:…) in $PIN_FILE"
    PIN="${line#FROM }"
}

# CI's runner has jq and an en_US.UTF-8 locale; the SDK image has neither. Without them one
# self-test goes red and another skips a case. The last two commands fail the build instead.
# CI also runs in a UTF-8 locale, and a guard that forgets `export LC_ALL=C` fails only there
# (#1162); without LANG the container would run in the POSIX locale and pass it.
print_recipe() {
    printf 'FROM %s\nLABEL %s=true\n' "$1" "$IMAGE_LABEL"
    cat << 'RECIPE'
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends jq locales \
    && sed -i 's/^# *en_US.UTF-8 UTF-8/en_US.UTF-8 UTF-8/' /etc/locale.gen \
    && locale-gen \
    && rm -rf /var/lib/apt/lists/* \
    && jq --version \
    && locale -a | grep -qx 'en_US.utf8'
ENV LANG=C.UTF-8
RECIPE
}

# Sets IMAGE_TAG, and builds the check image first when it is not there. The tag comes from the
# recipe, so a new SDK pin (Dependabot moves it in PIN_FILE) builds a new image.
ensure_image() {
    local recipe hash build_log
    read_pin
    recipe="$(print_recipe "$PIN")"
    hash="$(git hash-object --stdin <<< "$recipe")" || die 'git could not hash the image recipe'
    IMAGE_TAG="$IMAGE_REPOSITORY:${hash:0:16}"

    if ! without_path_conversion docker image inspect "$IMAGE_TAG" > /dev/null 2>&1; then
        # Old check images go by age, not as "every other tag": a second checkout on an older pin
        # may still use its image, and Docker never removes an image a container uses. This runs
        # before the build, because a build from cached layers can keep an old creation time.
        without_path_conversion docker image prune --all --force \
            --filter "label=$IMAGE_LABEL" --filter "until=$OLD_IMAGE_AGE" > /dev/null 2>&1 || true
        printf 'Building the check image %s. Only the first run does this, and it needs network.\n' \
            "$IMAGE_TAG" >&2
        if ! build_log="$(without_path_conversion docker build --load --tag "$IMAGE_TAG" - 2>&1 <<< "$recipe")"; then
            printf '%s\n' "$build_log" >&2
            die "could not build the check image $IMAGE_TAG (the build log is above)"
        fi
    fi
}

# Prints the path in the C:/… form docker.exe reads. A /tmp/… path would mount an empty folder.
windows_path() {
    cygpath -m "$1" || die "cygpath could not convert $1"
}

run_in_container() {
    cd "$REPO_ROOT"

    # A mounted file always looks executable in the container, and Git for Windows adds a new file
    # without the bit. CI then fails with 126, so give the same result here. Windows finds a file
    # whatever the letter case, so git must look the path up the same way.
    local path mode highest=0 to_run=() not_executable=''
    for path in "$@"; do
        mode="$(git ls-files -s -- ":(icase,literal)$path")" \
            || die "git could not read the index of $REPO_ROOT"
        mode="${mode%% *}"
        if [ -z "$mode" ]; then
            printf 'note: %s is not in git, so its executable bit is not checked\n' "$path" >&2
            to_run+=("$path")
        elif [ "$mode" != 100755 ]; then
            not_executable="$not_executable== $path: exit 126 (git mode $mode; fix: git update-index --chmod=+x $path)"$'\n'
            highest=126
        else
            to_run+=("$path")
        fi
    done
    printf '%s' "$not_executable"

    local status=0
    if [ "${#to_run[@]}" -gt 0 ]; then
        local mounts root_mount git_dir common_dir git_mount gitfile_mount
        check_docker
        ensure_image
        root_mount="$(windows_path "$REPO_ROOT")"
        mounts=(-v "$root_mount:/repo:ro")

        # A worktree's .git is a file that names a Windows path, which git in the container cannot
        # read. Mount the shared .git and put a file that points into it over /repo/.git. Exported
        # GIT_DIR would reach the self-tests' own scratch repos instead (#1160).
        if [ -f "$REPO_ROOT/.git" ]; then
            local inside
            git_dir="$(git rev-parse --path-format=absolute --git-dir)" \
                || die "git could not find the git folder of $REPO_ROOT"
            common_dir="$(git rev-parse --path-format=absolute --git-common-dir)" \
                || die "git could not find the shared git folder of $REPO_ROOT"
            case "$git_dir" in
                "$common_dir") inside='' ;;
                "$common_dir"/*) inside="/${git_dir#"$common_dir"/}" ;;
                *) die "the git folder $git_dir is not inside $common_dir" ;;
            esac
            GITFILE="$(mktemp)"
            trap 'rm -f "$GITFILE"' EXIT
            printf 'gitdir: /git%s\n' "$inside" > "$GITFILE"
            git_mount="$(windows_path "$common_dir")"
            gitfile_mount="$(windows_path "$GITFILE")"
            mounts+=(-v "$git_mount:/git:ro" -v "$gitfile_mount:/repo/.git:ro")
        fi

        without_path_conversion docker run --rm --init --pull never --user "$CONTAINER_USER" -w /repo \
            "${mounts[@]}" \
            -e GIT_CONFIG_COUNT=1 -e GIT_CONFIG_KEY_0=safe.directory -e GIT_CONFIG_VALUE_0='*' \
            "$IMAGE_TAG" bash /repo/scripts/run-script-checks.sh "${to_run[@]}" || status=$?
        if [ "$status" -eq 125 ]; then
            printf 'run-script-checks: docker could not start the container (exit 125)\n' >&2
            status=2
        fi
    fi

    if [ "$status" -gt "$highest" ]; then
        highest=$status
    fi
    # The container's own summary does not know about the scripts it never got.
    if [ -n "$not_executable" ] && [ "${#to_run[@]}" -gt 0 ]; then
        printf '%s== highest exit %d, with the scripts git does not mark executable\n' \
            "$not_executable" "$highest"
    fi
    return "$highest"
}

check_arguments "$@"
if is_windows; then
    run_in_container "$@"
else
    run_directly "$@"
fi
