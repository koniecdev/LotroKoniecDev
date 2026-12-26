#!/usr/bin/env bash
# Bring the monitoring stack in /opt/obs to the files of one commit (ADR-0050 §2, #1910). Runs ON a
# Hetzner box as the `deploy` user: CD (.github/workflows/deploy.yml) copies this file to the box and
# sends the monitoring files to its stdin as a tar, compose.observability.yaml last. The runbook has the
# commands for a run by hand (The observability stack, "By hand").
#
# What it does, in order:
#   1. compares the files with the ones the last healthy stack ran. No difference: it ends here, and
#      no container restarts.
#   2. checks the new files with the box's own .env, before it changes anything.
#   3. stops the stack, copies Grafana's data, puts the files in, starts the stack and waits until
#      every part is ready.
#   4. puts the old files and Grafana's old data back when a part does not become ready.
#
# Its state is in /opt/obs/.deploy. Each of these files appears only by a rename, so none of them is
# ever half-written:
#   good.tar          our files as the last healthy stack ran them. It says which files are ours, and
#                     a rollback takes the old files from it.
#   changing.tar      a change that is neither proven nor undone yet. The next run finishes the repair
#                     when this one dies.
#   grafana-data.tar  Grafana's data from before that change. It counts only next to changing.tar.
#
# The guest stack keeps its own dashboards and alert rules in the same folders. A path that is in
# neither archive and not in the upload is never touched.
#
# The repo's CI logs are public, and compose can print a value of .env in an error. So no docker
# output goes to stdout: it goes to .deploy/errors.log on the box, and stdout gets only names.

set -euo pipefail
export LC_ALL=C
# Grafana, Loki and the others read the files as their own users.
umask 022

OBS_DIR="${OBS_DIR:-/opt/obs}"
GRAFANA_VOLUME="${GRAFANA_VOLUME:-obs_grafana-data}"
# One clock for all parts together. After a start, Tempo can answer 503 for about two minutes, and Loki
# and Tempo answer it for 15 seconds more from the first question on.
HEALTH_LIMIT_SECONDS="${HEALTH_LIMIT_SECONDS:-300}"
HEALTH_RETRY_SECONDS="${HEALTH_RETRY_SECONDS:-3}"
PULL_LIMIT_SECONDS="${PULL_LIMIT_SECONDS:-300}"

COMPOSE_FILE=compose.observability.yaml
STATE=.deploy
ERRORS="$STATE/errors.log"
OWNER_REPAIR='Run the ensure_stack_directories leg of bootstrap.sh on the box (runbook, Gotchas).'
# Why the change failed: the names of the parts, or the step that did not work.
failed=''
refused=''
can_roll_back=''
finished=''

# See deploy.sh: a stored login that the registry refuses would fail the pull of a public image.
export DOCKER_CONFIG=/nonexistent
unset DOCKER_AUTH_CONFIG

# When the CD job is cancelled, nobody reads this output any more. The change still has to end.
trap '' PIPE HUP
# With this, bash first waits for the docker command that is running, and then rolls back.
trap 'failed="something stopped this run"; exit 143' TERM INT

say() { printf '%s\n' "$*" || true; }

refuse() {
    refused=1
    say "::error::Monitoring: $1"
    # When an earlier run left work behind, end_run puts the old files back and says so instead.
    if [ -z "$can_roll_back" ] || [ ! -e "$STATE/changing.tar" ]; then
        say 'result: refused, this run changed nothing on the box'
    fi
    exit 1
}

# A subshell, because a signal can end the run while this waits: end_run must then print to the real
# stdout, not into last.log.
quiet() {
    local status=0
    ("$@") > "$STATE/last.log" 2>&1 || status=$?
    [ "$status" -eq 0 ] || cat "$STATE/last.log" >> "$ERRORS"
    return "$status"
}

compose() { docker compose -f "$COMPOSE_FILE" "$@"; }

# Compose with the files of a folder in .deploy and the box's own .env. The project is the same one.
compose_in() {
    local folder="$STATE/$1"
    shift
    docker compose --project-directory "$folder" --env-file .env -f "$folder/$COMPOSE_FILE" "$@"
}

# The setting that compose or `preflight` complains about in last.log. Only its name.
wrong_setting() {
    sed -nE 's/.*required variable ([A-Z0-9_]+) is missing a value.*/\1/p; s/^.*preflight: ([A-Z0-9]+_[A-Z0-9_]+) .*/\1/p' \
        "$STATE/last.log" | sort -u | paste -sd ' ' -
}

unpack() { rm -rf "${STATE:?}/$2" && mkdir "$STATE/$2" && tar -xpf "$STATE/$1" -C "$STATE/$2" --no-same-owner 2>> "$ERRORS"; }

# The files in an archive, one path per line. Nothing when the archive does not exist. Without
# `literal`, tar prints a Polish letter as `\305\202`, and that is not the name of any file.
paths() {
    [ -e "$STATE/$1" ] || return 0
    tar --quoting-style=literal -tf "$STATE/$1" | sed -e 's|^\./||' -e '/\/$/d' -e '/^$/d' | sort -u
}

# Every file that is ours, now or in an earlier version.
our_paths() { { paths good.tar; paths changing.tar; paths incoming.tar; } | sort -u; }

same_file() {
    cmp -s -- "$1" "$2" 2> /dev/null || return 1
    if [ -x "$1" ]; then [ -x "$2" ]; else [ ! -x "$2" ]; fi
}

# A rename alone can leave an empty file behind after a power loss, so the content goes to the disk first.
keep_as() { sync "$STATE/$1" && mv -f "$STATE/$1" "$STATE/$2"; }

# Deletes each of our files that is in none of the given folders of .deploy, and each folder that this
# leaves empty.
remove_our_files_missing_in() {
    local path folder
    while IFS= read -r path; do
        for folder in "$@"; do
            [ ! -f "$STATE/$folder/$path" ] || continue 2
        done
        # A folder with the name of our old file belongs to the new files.
        [ ! -d "$path" ] || continue
        rm -f -- "$path" || return 1
        folder="$(dirname -- "$path")"
        while [ "$folder" != . ] && rmdir -- "$folder" 2> /dev/null; do
            folder="$(dirname -- "$folder")"
        done
    done < <({ paths good.tar; paths changing.tar; } | sort -u)
}

put_files_from() {
    local path
    remove_our_files_missing_in "$1" || return 1
    while IFS= read -r path; do
        # After an `up` by hand without this file, the docker daemon has left an empty folder here.
        [ ! -d "$path" ] || rmdir -- "$path" 2>> "$ERRORS" || return 1
        mkdir -p -- "$(dirname -- "$path")" && mv -f -- "$STATE/$1/$path" "$path" || return 1
    done < <(cd "$STATE/$1" && find . -type f | sed 's|^\./||')
}

# Runs while Grafana is stopped. A copy that exists is from before the first change that did not end
# well, so it always goes back. Without one, only the change to the new files makes it: Grafana keeps
# its alert rules in this data, so the old files alone would not bring the old rules back.
save_or_restore_grafana_data() {
    local copy="$STATE/grafana-data.tar" volume
    volume="$(docker volume ls --quiet --filter "name=^${GRAFANA_VOLUME}\$" 2>> "$ERRORS")" || return 1
    [ -n "$volume" ] || return 0
    if [ -e "$copy" ]; then
        tar -tf "$copy" > /dev/null 2>> "$ERRORS" || return 1
        docker run --rm -i --network none -v "$GRAFANA_VOLUME:/data" "$alpine_image" \
            sh -ec 'find /data -mindepth 1 -delete; tar -xpf - -C /data' < "$copy" >> "$ERRORS" 2>&1
    elif [ "$1" = new ]; then
        # Without `none`, docker also writes the whole copy into the log of this container, on the same disk.
        docker run --rm --network none --log-driver none -v "$GRAFANA_VOLUME:/data:ro" "$alpine_image" \
            tar -cf - -C /data . > "$copy.new" 2>> "$ERRORS" || {
            # After a full disk, this half copy holds the last free space.
            rm -f "$copy.new"
            return 1
        }
        keep_as grafana-data.tar.new grafana-data.tar
    fi
}

# Where each part says that it is ready. The box asks from outside, because the images of Grafana and
# Alloy have no tool for it. A new service needs a line here (the self-test checks that).
ready_address() {
    case "$1" in
        alloy) printf '12345/-/ready' ;;
        loki) printf '3100/ready' ;;
        prometheus) printf '9090/-/ready' ;;
        tempo) printf '3200/ready' ;;
        grafana) printf '3000/api/health' ;;
    esac
}

# The parts that `up` could not start: the containers in compose's own error lines, or else every
# part that does not run.
parts_that_did_not_start() {
    local names
    names="$(sed -nE 's/^ *Container ([^ ]+) +Error.*/\1/p' "$STATE/last.log" | sort -u | paste -sd ' ' -)"
    [ -n "$names" ] || names="$(compose ps --all --format '{{.Service}} {{.State}}' 2>> "$ERRORS" \
        | awk '$1 != "preflight" && $2 != "running" { print $1 }' | sort -u | paste -sd ' ' -)" || true
    printf '%s' "${names:-docker compose up}"
}

# Asks every part again until all of them are ready in the same round. A part that restarted once has
# failed: its container is new, so the restart is a crash. A question docker cannot answer counts as
# "not ready yet".
wait_until_ready() {
    local deadline="$1" parts part id restarts address waiting
    parts="$(compose config --services 2>> "$ERRORS")" || return 1
    while :; do
        waiting=''
        for part in $parts; do
            [ "$part" != preflight ] || continue
            restarts='' address=''
            id="$(compose ps --all --quiet "$part" 2>> "$ERRORS")" || true
            read -r restarts address < <(docker inspect \
                --format '{{.RestartCount}} {{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$id" 2>> "$ERRORS") || true
            if [ "${restarts:-0}" != 0 ]; then
                failed="$part"
                return 1
            fi
            curl -fs -o /dev/null --max-time 5 "http://${address}:$(ready_address "$part")" 2> /dev/null \
                || waiting="$waiting $part"
        done
        [ -n "$waiting" ] || return 0
        if [ "$SECONDS" -ge "$deadline" ]; then
            failed="${waiting# }"
            return 1
        fi
        sleep "$HEALTH_RETRY_SECONDS"
    done
}

# Stops the stack, puts the files of the folder $1 (new | good) in and starts it again. It is `down`
# and `up`, not `up --force-recreate`: after a start that failed half-way, that one stops on the names
# of the containers the failed start left behind.
switch_to() {
    local deadline
    failed='docker compose down'
    quiet compose_in "$1" down --remove-orphans || return 1
    failed="the copy of Grafana's data ($OBS_DIR/$STATE/grafana-data.tar)"
    save_or_restore_grafana_data "$1" || return 1
    failed="the copy of the files to $OBS_DIR"
    put_files_from "$1" || return 1
    deadline=$((SECONDS + HEALTH_LIMIT_SECONDS))
    quiet compose up -d || {
        failed="$(parts_that_did_not_start)"
        return 1
    }
    failed='the check of the parts'
    wait_until_ready "$deadline" || return 1
    failed=''
}

# Every way out after the first checks ends here. changing.tar says whether there is something to put
# back, from this run or from an earlier one that died.
end_run() {
    local cause="${failed:-the deploy script}"
    trap - EXIT
    # A second signal must not stop the rollback half-way.
    trap '' TERM INT
    [ -z "$finished" ] || exit 0
    if [ ! -e "$STATE/changing.tar" ]; then
        [ -n "$refused" ] || refuse "the deploy script stopped before it changed anything. Its errors are in $OBS_DIR/$ERRORS on the box."
        exit 1
    fi
    if [ -z "$refused" ]; then
        say "::error::Monitoring: this did not work: ${cause}. The old files go back. The errors are in $OBS_DIR/$ERRORS on the box."
        # `down` deletes the containers, and their logs with them.
        quiet compose logs --no-color --tail=60 || true
        cat "$STATE/last.log" >> "$ERRORS" || true
    else
        cause='an earlier deploy that did not finish'
        say 'An earlier deploy did not finish here, so the old files go back.'
    fi
    if switch_to good; then
        rm -f "$STATE/changing.tar" "$STATE/grafana-data.tar"
        say "result: rolled back, the old monitoring runs again (reason: ${cause})"
    else
        say "::error::Monitoring: it is DOWN. The old files do not start either: ${failed}. The reason may be a file of the guest stack or the box itself. The errors are in $OBS_DIR/$ERRORS on the box. The next deploy tries again."
        say 'result: DOWN, the old monitoring does not start either'
    fi
    exit 1
}

cd "$OBS_DIR" || { say "::error::Monitoring: there is no $OBS_DIR on this box."; exit 1; }
OBS_DIR="$PWD"
if [ ! -O . ]; then
    say "::error::Monitoring: $(id -un) does not own $OBS_DIR. Run this as deploy. When the owner is wrong: $OWNER_REPAIR"
    exit 1
fi
[ -d "$STATE" ] || mkdir -m 700 "$STATE"
# A docker command that outlives a killed run keeps the lock until it ends.
exec 9> "$STATE/lock"
flock -n 9 || refuse 'another deploy of the monitoring still runs on this box.'
# A run that died can leave it, and nothing else would delete it.
rm -f "$STATE/grafana-data.tar.new"

cat > "$STATE/incoming.tar"
exec < /dev/null
# tar accepts an upload that was cut between two files. The compose file comes last, so it proves that
# the upload is complete.
if ! unpack incoming.tar new || [ ! -f "$STATE/new/$COMPOSE_FILE" ]; then
    refuse 'the upload is not complete.'
fi
# tar keeps the modes of the sender, and the parts read these files as their own users.
chmod -R a+rX "$STATE/new"
# git ignores a .env, so CD never sends one. A run by hand from a checkout that holds one would replace
# the settings of the box, and a rollback would then delete them.
if [ -e "$STATE/new/.env" ] || [ -e "$STATE/new/$STATE" ]; then
    refuse "the upload holds a .env or a $STATE. Those belong to the box. Delete them from .docker/observability in your checkout."
fi
[ -e .env ] || refuse "$OBS_DIR/.env is missing."
[ -r .env ] || refuse "$(id -un) cannot read $OBS_DIR/.env. $OWNER_REPAIR"

if [ ! -e "$STATE/good.tar" ]; then
    # The first run on this box: what is live now counts as good.
    [ -f "$COMPOSE_FILE" ] || refuse "there is no monitoring in $OBS_DIR yet. Set it up by hand first (runbook, The observability stack)."
    paths incoming.tar | while IFS= read -r path; do
        if [ -f "$path" ]; then printf '%s\n' "$path"; fi
    done > "$STATE/live-files"
    tar -cf "$STATE/good.tar.new" --verbatim-files-from -T "$STATE/live-files" 2>> "$ERRORS" \
        || refuse "$(id -un) cannot read one of the files in $OBS_DIR. $OWNER_REPAIR"
    keep_as good.tar.new good.tar
fi
if ! unpack good.tar good || [ ! -f "$STATE/good/$COMPOSE_FILE" ]; then
    refuse "$OBS_DIR/$STATE/good.tar, the copy of the last good files, is damaged. Check that the monitoring runs, delete that file, and run the deploy again: it then takes the files on the box as the good ones."
fi
[ -e "$STATE/changing.tar" ] || rm -f "$STATE/grafana-data.tar"
# Read as text, because a rollback needs this image also when a setting is missing and nothing renders.
alpine_image="$(sed -n 's/^ *image: \(alpine:[^ ]*\)$/\1/p' "$STATE/good/$COMPOSE_FILE")"
can_roll_back=1
trap end_run EXIT

changes=''
while IFS= read -r path; do
    if [ ! -f "$STATE/new/$path" ]; then
        if [ -e "$path" ] || [ -e "$STATE/good/$path" ]; then changes+="removed: $path"$'\n'; fi
    elif ! same_file "$STATE/new/$path" "$path" || ! same_file "$STATE/new/$path" "$STATE/good/$path"; then
        changes+="changed: $path"$'\n'
    fi
done < <(our_paths)
if [ -z "$changes" ] && [ ! -e "$STATE/changing.tar" ]; then
    finished=1
    say 'result: nothing to do, the monitoring was not restarted'
    exit 0
fi
printf '%s' "$changes" || true
# Only here, so that a run with nothing to do keeps the errors of the last failure.
: > "$ERRORS"

while IFS= read -r path; do
    folder="$(dirname -- "$path")"
    while [ ! -d "$folder" ]; do folder="$(dirname -- "$folder")"; done
    [ -w "$folder" ] || refuse "$(id -un) cannot write to $OBS_DIR/$folder. $OWNER_REPAIR"
done < <(our_paths)

if ! quiet compose_in new config --quiet; then
    setting="$(wrong_setting)"
    [ -z "$setting" ] || refuse "a setting is missing in $OBS_DIR/.env: $setting"
    refuse "compose cannot read the new compose file with the settings of this box. The error is in $OBS_DIR/$ERRORS on the box."
fi
# The way back needs the old file to render too, and a setting that only the old one needs can be gone.
if ! quiet compose_in good config --quiet; then
    setting="$(wrong_setting)"
    refuse "a rollback would fail, because the old compose file does not work with $OBS_DIR/.env any more. Put the old setting back until this deploy is green: ${setting:-see $OBS_DIR/$ERRORS on the box}"
fi
# Without the network the stack would go down and not come back, the old one included. `rendered` holds
# the values of .env, so nothing prints it.
rendered="$(compose_in new config 2>> "$ERRORS")"
network="$(sed -n '/^networks:/,/^[a-z]*:$/s/^    name: //p' <<< "$rendered")"
quiet docker network inspect "$network" || refuse "the network that OBS_NETWORK in $OBS_DIR/.env names does not exist on this box."
quiet timeout "$PULL_LIMIT_SECONDS" docker compose --project-directory "$STATE/new" --env-file .env \
    -f "$STATE/new/$COMPOSE_FILE" pull --policy missing || refuse "the images could not be pulled. The error is in $OBS_DIR/$ERRORS on the box."
if ! quiet compose_in new run --rm --no-deps preflight; then
    setting="$(wrong_setting)"
    refuse "a setting in $OBS_DIR/.env is missing or wrong: ${setting:-see $OBS_DIR/$ERRORS on the box}"
fi
# For a mounted file that is not there, the docker daemon makes a folder that belongs to root, and that
# folder would block the old file too. After preflight, because one of these paths holds a setting.
while IFS= read -r path; do
    [ -e "$path" ] || refuse "the compose file mounts ${path#"$OBS_DIR/$STATE/new/"}, and the commit has no such file."
done < <(sed -n "s|^ *source: \($OBS_DIR/$STATE/new/.*\)\$|\1|p" <<< "$rendered")
# Both ship files on every box, because staging never loads the one that production uses. Alloy checks
# only names and types here: a wrong combination of settings still shows up at the start.
alloy_image="$(sed -n 's/^ *image: \(grafana\/alloy:[^ ]*\)$/\1/p' "$STATE/new/$COMPOSE_FILE")"
for ship_file in "$STATE/new/alloy/"ship.*.alloy; do
    quiet docker run --rm --network none \
        -v "$OBS_DIR/$STATE/new/alloy/config.alloy:/etc/alloy/config.alloy:ro" \
        -v "$OBS_DIR/$ship_file:/etc/alloy/ship.alloy:ro" "$alloy_image" validate /etc/alloy \
        || refuse "Alloy does not accept config.alloy together with $(basename "$ship_file"). The error is in $OBS_DIR/$ERRORS on the box."
done

if [ -e "$STATE/changing.tar" ]; then
    say 'An earlier deploy did not finish here, so this one starts the monitoring again.'
    [ ! -e "$STATE/grafana-data.tar" ] || say "Grafana gets its data from before that deploy back."
    # Only that run's list names the files it added, and this run's list replaces it.
    remove_our_files_missing_in new good
fi
keep_as incoming.tar changing.tar
switch_to new || exit 1
# The new stack runs. A signal from here on would end the run red and say that nothing changed.
trap '' TERM INT
keep_as changing.tar good.tar
finished=1
rm -f "$STATE/grafana-data.tar"
say 'result: deployed, every part of the monitoring is ready'
