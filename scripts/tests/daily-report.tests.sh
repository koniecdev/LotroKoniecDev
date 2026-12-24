#!/usr/bin/env bash
# Self-test for the computer half of the daily report (scripts/watch/daily-report.sh, ADR-0088).
#
# The staging server, Discord, systemd and Task Scheduler are stubs. Each case has its own HOME, and
# LOTRO_REPORT_TODAY fixes the day.
#
# The bugs it guards:
#   1. A real problem does not ping, or a normal day does. The numbers of 2026-12-17 are the real ones:
#      595 answers with 400 on one path, after 17, 6, 10, 65, 11 and 31.
#   2. A day is lost: the computer was off, the server did not answer, or Discord did not.
#   3. An account id, an IP address, a link or the webhook address leaves the computer, or a stranger's
#      path breaks the message.
#   4. The timer points at a folder that goes away, or a console window opens every hour on Windows.
#   5. A number is in no rule of the shipped config, so nobody decided whether it pings.
# shellcheck disable=SC2016 # checked text holds `$` that must stay literal.

set -uo pipefail
export LC_ALL=C

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
REPO_ROOT="$(CDPATH='' cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)"
SCRIPT="$REPO_ROOT/scripts/watch/daily-report.sh"
SHIPPED_CONFIG="$REPO_ROOT/scripts/watch/daily-report.conf"
SERVER_SCRIPT="$REPO_ROOT/.docker/observability/report/day-numbers.sh"

TMP_ROOT="$(mktemp -d)" || exit 1
TMP_ROOT="$(CDPATH='' cd -- "$TMP_ROOT" && pwd -P)" || exit 1
trap 'rm -rf "$TMP_ROOT"' EXIT

# `.invalid` exists nowhere, and it is not the shape a secret scanner looks for.
WEBHOOK=https://discord.invalid/hook/not-a-real-token
TRANSLATOR=0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b
TODAY=2026-12-18

REAL_DATE="$(command -v date)"
export REAL_DATE

cases=0
failures=0
CASE=''
BOX=''
DATA=''
CONFIG=''
STATUS=0
OUTPUT=''

pass() {
    cases=$((cases + 1))
    printf 'PASS  [%s] %s\n' "$CASE" "$1"
}

fail() {
    cases=$((cases + 1))
    failures=$((failures + 1))
    printf 'FAIL  [%s] %s\n' "$CASE" "$1"
    {
        printf 'exit %s\n%s\n' "$STATUS" "$OUTPUT"
        cat "$BOX/calls.log" "$BOX/messages.log" 2> /dev/null
    } | sed 's/^/        /'
}

expect() {
    local description="$1"
    shift
    if "$@"; then pass "$description"; else fail "$description"; fi
}

# ---- Stubs ---------------------------------------------------------------------------------------------

BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"

# Plays the server: gives $BOX/server/<day>.tsv, or fails with the code in $BOX/ssh-exit/<day> (or
# `always`), and says something with an IP address, as the real one does. With $BOX/breaks-off the
# connection ends after the answer.
cat > "$BIN/ssh" <<'STUB'
#!/usr/bin/env bash
day="${*: -1}"
printf 'ssh %s\n' "$*" >> "$BOX/calls.log"
for file in "$BOX/ssh-exit/$day" "$BOX/ssh-exit/always"; do
    if [ -f "$file" ]; then
        echo 'ssh: connect to host 203.0.113.77 port 22: Connection timed out' >&2
        exit "$(cat "$file")"
    fi
done
[ -f "$BOX/server/$day.tsv" ] || exit 3
cat "$BOX/server/$day.tsv"
[ ! -f "$BOX/breaks-off" ] || exit 255
STUB

# Plays Discord: keeps the config from stdin, and refuses while $BOX/discord-down exists.
cat > "$BIN/curl" <<'STUB'
#!/usr/bin/env bash
printf 'curl %s\n' "$*" >> "$BOX/calls.log"
cat > "$BOX/last-curl-config"
[ ! -f "$BOX/discord-down" ] || { echo 'curl: (22) The requested URL returned error: 500' >&2; exit 22; }
cat "$BOX/last-curl-config" >> "$BOX/messages.log"
STUB
# With $BOX/up-after-a-pause the server answers from the first pause on.
printf '#!/usr/bin/env bash\necho "sleep $*" >> "$BOX/calls.log"\n[ ! -f "$BOX/up-after-a-pause" ] || mv -f "$BOX/ssh-exit/always" "$BOX/ssh-exit/never"\n' > "$BIN/sleep"
printf '#!/usr/bin/env bash\necho "systemctl $*" >> "$BOX/calls.log"\n' > "$BIN/systemctl"
printf '#!/usr/bin/env bash\nif [ -n "${FAKE_UNAME:-}" ]; then echo "$FAKE_UNAME"; else /usr/bin/env -i PATH=/usr/bin:/bin uname "$@"; fi\n' > "$BIN/uname"
printf '#!/usr/bin/env bash\nif [ "$2" = / ]; then echo "C:/Program Files/Git/"; else echo "C:$2"; fi\n' > "$BIN/cygpath"
printf '#!/usr/bin/env bash\n{ echo "powershell $*"; echo "bash=$REPORT_BASH script=$REPORT_SCRIPT task=$REPORT_TASK"; } >> "$BOX/calls.log"\nexit "${FAKE_POWERSHELL_EXIT:-0}"\n' > "$BIN/powershell.exe"
# With FAKE_NOW, seconds since 1970, "today" is the day of that moment.
printf '#!/usr/bin/env bash\nif [ -n "${FAKE_NOW:-}" ] && [ "$*" = +%%F ]; then exec "$REAL_DATE" -d "@$FAKE_NOW" +%%F; fi\nexec "$REAL_DATE" "$@"\n' > "$BIN/date"
# A full disk: $BOX/<tool>-fails holds a piece of the command line that then fails.
for tool in awk mv tail; do
    printf '#!/usr/bin/env bash\nif [ -f "$BOX/%s-fails" ] && [[ "$*" == *"$(cat "$BOX/%s-fails")"* ]]; then echo "%s: No space left on device" >&2; exit 2; fi\nexec %s "$@"\n' \
        "$tool" "$tool" "$tool" "$(command -v "$tool")" > "$BIN/$tool"
done
chmod +x "$BIN"/*

# ---- Arrange -------------------------------------------------------------------------------------------

new_case() {
    CASE="$1"
    BOX="$TMP_ROOT/${1//[^a-zA-Z0-9]/-}"
    DATA="$BOX/home/lotro-daily-report"
    CONFIG="$SHIPPED_CONFIG"
    mkdir -p "$BOX/server" "$BOX/ssh-exit" "$BOX/home/.ssh" "$BOX/home/.config/lotro-daily-report" "$DATA/days"
    : > "$BOX/calls.log"
    : > "$BOX/messages.log"
    echo key > "$BOX/home/.ssh/lotro-daily-report"
    printf 'DISCORD_WEBHOOK_URL=%s\n' "$WEBHOOK" > "$BOX/home/.config/lotro-daily-report/webhook.env"
    printf '2026-12-17\n' > "$DATA/since"
}

# day_file <file> <day> [line with | between the fields]...: a quiet day, plus the given lines.
day_file() {
    local file="$1" day="$2" line
    shift 2
    {
        printf 'day|-|%s\n' "$day"
        printf '%s\n' 'requests-2xx|frontend|300' 'oom-kills|lotro-prod|0' 'memory-free-min|lotro-prod|1500' \
            'disk-days-left|lotro-prod|999' 'monitoring-memory|lotro-staging obs-loki|60' 'backup|database|1' \
            'backup|repository|1' 'log-gap|frontend|0' 'request-lines-cut|-|0' 'alert-mail-failed|-|0' 'version|frontend sha-1|-'
        for line in "$@"; do printf '%s\n' "$line"; done
        printf 'end|-|%s\n' "$day"
    } | tr '|' '\t' > "$file"
}
on_server() { day_file "$BOX/server/$1.tsv" "$@"; }
on_computer() { day_file "$DATA/days/$1.tsv" "$@"; }

# The 7 quiet days before 2026-12-17, already on the computer, each with the given lines.
quiet_week() {
    local day
    for day in 10 11 12 13 14 15 16; do on_computer "2026-12-$day" "$@"; done
}

config() {
    CONFIG="$BOX/daily-report.conf"
    printf '%s\n' "$@" > "$CONFIG"
}

run_command() {
    STATUS=0
    OUTPUT="$(cd "$TMP_ROOT" && env -u LOTRO_REPORT_HOME -u LOTRO_REPORT_WEBHOOK_FILE PATH="$BIN:$PATH" BOX="$BOX" HOME="$BOX/home" \
        LOTRO_REPORT_TODAY="$TODAY" LOTRO_REPORT_CONFIG="$CONFIG" FAKE_UNAME="${FAKE_UNAME:-}" \
        FAKE_POWERSHELL_EXIT="${FAKE_POWERSHELL_EXIT:-0}" bash "${START:-$SCRIPT}" "$@" 2>&1)" || STATUS=$?
}

# ---- Assert helpers ------------------------------------------------------------------------------------

exits() { [ "$STATUS" -eq "$1" ]; }
count_calls() { grep -c -- "^$1" "$BOX/calls.log"; }
calls() { [ "$(count_calls "$1")" -eq "$2" ]; }
report() { cat "$DATA/reports/$1.md"; }
report_has() { grep -qxF -- "$2" "$DATA/reports/$1.md"; }
# The part of the report that says what is off.
off_part() { sed -n '/^## Off$/,/^## [^O]/p' "$DATA/reports/$1.md"; }
# section <day> <title>: that part of the report, without the heading of the next one.
section() { sed -n "/^## $2\$/,/^## /p" "$DATA/reports/$1.md" | sed '1!{/^## /d}'; }
is_quiet() { [ "$STATUS" -eq 0 ] && [ "$(count_calls curl)" -eq 0 ] && grep -qx 'Nothing.' <<< "$(off_part "$1")"; }
# The JSON body of the last message, as Discord gets it: curl's config escapes undone, then parsed.
message() { sed -n 's/^data = "\(.*\)"$/\1/p' "$BOX/messages.log" | tail -n 1 | sed -e 's/\\"/"/g' -e 's/\\\\/\\/g' | jq -r .content; }
message_has() { grep -qF -- "$1" <<< "$(message)"; }

# ---- 1. What pings and what does not -------------------------------------------------------------------

new_case 'no config named, as the timer starts it'
CONFIG=''
quiet_week
on_server 2026-12-17
run_command run
expect 'uses the rules next to the script' eval 'is_quiet 2026-12-17 && report_has 2026-12-17 "Rule: jump 3 200"'

new_case 'the wave of 2026-12-17'
day=11
for count in 17 6 10 65 11 31; do
    on_computer "2026-12-$day" "path-4xx|frontend 400 /_framework/opaque-redirect|$count" "requests-4xx|frontend|$count"
    day=$((day + 1))
done
on_server 2026-12-17 'path-4xx|frontend 400 /_framework/opaque-redirect|595' 'requests-4xx|frontend|595'
echo 2 > "$BOX/ssh-exit/2026-12-10"
run_command run
expect 'the run is good' exits 0
expect 'the report names the path' grep -qF '`frontend 400 /_framework/opaque-redirect`: 595, usually 23.3' <<< "$(off_part 2026-12-17)"
expect 'the report says how many days it compared' grep -qF 'the mean of 6 earlier days' <<< "$(report 2026-12-17)"
expect 'and how many it could not get' report_has 2026-12-17 'Compared with the mean of 6 earlier days. The numbers of 1 more are missing.'
expect 'the phone gets the day, the path and both numbers' message_has '2026-12-17: Refused requests by path, frontend 400 /_framework/opaque-redirect: 595, usually 23.3'
expect 'one message for the run' calls curl 1
expect 'nothing waits any more' test ! -e "$DATA/outbox/2026-12-17.txt"
expect 'the message is this text and no more' test "$(message)" = 'LOTRO daily report: something is off.
```
2026-12-17: Refused requests (4xx without 401, 404 and 499), frontend: 595, usually 23.3
2026-12-17: Refused requests by path, frontend 400 /_framework/opaque-redirect: 595, usually 23.3
```'
expect 'the report does not say that nothing is off' eval '! grep -qx "Nothing." <<< "$(off_part 2026-12-17)"'
expect 'the log says that something is off' grep -qxF 'Wrote the report of 2026-12-17. Something is off.' "$DATA/last-run.log"

expect 'curl reads its config and fails on a refusal' grep -qxF 'curl --config - --fail --silent --show-error --max-time 20 --output /dev/null' "$BOX/calls.log"

new_case 'a normal day'
quiet_week 'path-4xx|frontend 400 /_framework/opaque-redirect|20' "saves|$TRANSLATOR|10"
on_server 2026-12-17 'path-4xx|frontend 400 /_framework/opaque-redirect|31' "saves|$TRANSLATOR|900"
run_command run
expect 'the report is written and nothing pings' is_quiet 2026-12-17
expect 'the report shows the value and the usual one' report_has 2026-12-17 '| `frontend 400 /_framework/opaque-redirect` | 31 | 20 |'
expect 'the report shows a number with no rule for the phone' report_has 2026-12-17 "| \`$TRANSLATOR\` | 900 | 10 |"
expect 'a version has no usual value' report_has 2026-12-17 '| `frontend sha-1` | - | - |'
expect 'the report leaves out no day' report_has 2026-12-17 'Compared with the mean of 7 earlier days.'
expect 'the report has one part for each rule, and the one that says what is off' test "$(grep -c '^## ' "$DATA/reports/2026-12-17.md")" -eq "$(($(sed 's/#.*//' "$SHIPPED_CONFIG" | grep -c '[a-z]') + 1))"
expect 'the next run has nothing to do' eval 'run_command run; exits 0 && calls ssh 1 && calls curl 0'

# rule_case <rule> <usual> <value> <pings|is quiet>
rule_case() {
    new_case "rule '$1', usual $2, this day $3"
    config "sign-in $1"
    quiet_week "sign-in|success|$2"
    on_server 2026-12-17 "sign-in|success|$3"
    run_command run
    if [ "$4" = pings ]; then
        expect 'pings' eval 'exits 0 && calls curl 1 && message_has "Sign-ins with a password, success: '"$3"'"'
    else
        expect 'is quiet' is_quiet 2026-12-17
    fi
}
rule_case 'jump 3 10' 20 60 'is quiet'
rule_case 'jump 3 10' 20 61 pings
rule_case 'jump 3 10' 2 11 'is quiet'
rule_case 'jump 3 10' 2 12 pings
rule_case 'jump 3 10' 0 9 'is quiet'
rule_case 'jump 3 10' 0 10 pings
rule_case 'jump 1.5 0' 100 151 pings
rule_case 'jump 3 10' 100 0 'is quiet'
rule_case 'above 5' 0 5 'is quiet'
rule_case 'above 5' 0 6 pings
rule_case 'below 5' 0 5 'is quiet'
rule_case 'below 5' 0 4 pings
rule_case 'below 14' 0 13.9 pings
rule_case 'above 90' 0 90.1 pings
rule_case off 1 100000 'is quiet'

new_case 'the fixed lines of the shipped config'
quiet_week
on_server 2026-12-17
sed -i -e 's/^\(oom-kills\tlotro-prod\t\)0$/\11/' -e 's/^\(alert-mail-failed\t-\t\)0$/\12/' -e 's/^\(backup\trepository\t\)1$/\10/' \
    -e 's/^\(disk-days-left\tlotro-prod\t\)999$/\113.9/' -e 's/^\(monitoring-memory\t.*\t\)60$/\190.1/' \
    -e 's/^\(log-gap\tfrontend\t\)0$/\11/' -e 's/^\(request-lines-cut\t-\t\)0$/\11/' "$BOX/server/2026-12-17.tsv"
run_command run
expect 'each of the seven pings' test "$(message | grep -cE '^2026-12-17: .*, (more|less) than [0-9]+$')" -eq 7
expect 'a missing copy is named' message_has '2026-12-17: Nightly copies that arrived, repository: 0, less than 1'
expect 'the two about the logs have the words that the runbook explains' eval 'message_has "2026-12-17: Two-hour slices with a break in the logs, frontend: 1, more than 0" && message_has "2026-12-17: Two-hour slices with too many request lines to read them all: 1, more than 0"'
expect 'a number with no name has only its title' message_has '2026-12-17: Alert mails that Grafana could not send: 2, more than 0'
expect 'and no empty name in the report' eval 'report_has 2026-12-17 "- Alert mails that Grafana could not send: 2, more than 0" && report_has 2026-12-17 "| - | 2 | 0 |"'

new_case 'an hour without metrics'
quiet_week
on_server 2026-12-17 'metric-gap|lotro-prod|60' 'metric-gap|lotro-staging|65'
run_command run
expect 'more than an hour pings' message_has '2026-12-17: Minutes without metrics of a server, lotro-staging: 65, more than 60'
expect 'an hour does not' eval '! message_has "Minutes without metrics of a server, lotro-prod"'

new_case 'a number that could not be read'
quiet_week
on_server 2026-12-17 'swap-out-peak|lotro-prod|?'
run_command run
expect 'pings although its rule is off' message_has 'Peak swap-out (pages a second), lotro-prod: no data'
expect 'is the only one, so the message says no more' test "$(message | sed -n 3p)" = '2026-12-17: Peak swap-out (pages a second), lotro-prod: no data'
expect 'has no usual value when no earlier day sent it' report_has 2026-12-17 '| `lotro-prod` | ? | - |'

new_case 'a count below its line because nothing was counted'
config 'mail-sent below 1'
quiet_week 'mail-sent|-|5'
on_server 2026-12-17
run_command run
expect 'pings, as its row in the report says 0' message_has '2026-12-17: Account mails sent: 0, less than 1'

new_case 'mails that were given up'
quiet_week
on_server 2026-12-17 'mail-failed|-|12'
run_command run
expect 'ping with the words that the runbook explains' message_has '2026-12-17: Account mails given up: 12, usually 0'

new_case 'a server that sent nothing'
quiet_week
on_server 2026-12-17 'swap-out-peak|lotro-prod|?' 'cpu-peak|lotro-prod|?' 'path-5xx|frontend 500 /|50'
sed -i 's/^\(oom-kills\tlotro-prod\t\)0$/\1?/' "$BOX/server/2026-12-17.tsv"
run_command run
expect 'gives one line for all numbers with no data' eval '[ "$(message | grep -c "no data")" -eq 1 ] && message_has "2026-12-17: Programs killed because memory ran out, lotro-prod: no data, and 2 more with no data"'
expect 'and the report names each' test "$(grep -c '^- .*: no data$' "$DATA/reports/2026-12-17.md")" -eq 3
expect 'a number that the earlier days had keeps its usual value' report_has 2026-12-17 '| `lotro-prod` | ? | 0 |'

new_case 'a server and a log that were silent all day'
quiet_week 'restarts|lotro-prod lotro-prod-caddy-1|1' 'restarts|lotro-staging obs-loki|1' 'sign-in|success|5' 'path-5xx|frontend 500 /a|2' 'path-5xx|tms-api 500 /b|2' \
    'requests-5xx|tms-api|4'
on_server 2026-12-17 'restarts|lotro-prod|?' 'sign-in|-|?' 'path-5xx|frontend|?' 'requests-5xx|frontend|?'
run_command run
expect 'no count of theirs is shown as 0' eval '[ "$(section 2026-12-17 "Sign-ins with a password" | tail -n +7)" = "| - | ? | - |" ] && [ "$(section 2026-12-17 "Container restarts" | tail -n +7)" = "| \`lotro-prod\` | ? | - |
| \`lotro-staging obs-loki\` | 0 | 1 |" ]'
expect 'and the others still are' report_has 2026-12-17 '| `tms-api` | 0 | 4 |'

new_case 'saves with no translator'
quiet_week "saves|$TRANSLATOR|10"
on_server 2026-12-17 'saves|-|5'
run_command run
expect 'do not hide a translator who saved nothing' report_has 2026-12-17 "| \`$TRANSLATOR\` | 0 | 10 |"

new_case 'the order of what is off'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /a|30' 'path-5xx|frontend 500 /b|80' 'oom-kills|lotro-staging|1' 'swap-out-peak|lotro-prod|?'
run_command run
expect 'in the report: no data, a crossed line, then the biggest jump' test "$(grep '^- ' "$DATA/reports/2026-12-17.md")" = '- Peak swap-out (pages a second), `lotro-prod`: no data
- Programs killed because memory ran out, `lotro-staging`: 1, more than 0
- Server errors by path, `frontend 500 /b`: 80, usually 0
- Server errors by path, `frontend 500 /a`: 30, usually 0'

new_case 'a gauge below its line that was not sent'
quiet_week 'disk-days-left|lotro-old|400'
on_server 2026-12-17
run_command run
expect 'is no 0 and pings nobody' is_quiet 2026-12-17

new_case 'too few days to compare'
TODAY=2027-01-10
printf '2026-12-30\n' > "$DATA/since"
on_server 2026-12-30 'path-5xx|frontend 500 /|500'
on_computer 2026-12-28 'path-5xx|frontend 500 /|1'
on_computer 2026-12-29 'path-5xx|frontend 500 /|1'
for day in 2026-12-31 2027-01-0{1..9}; do mkdir -p "$DATA/reports"; : > "$DATA/reports/$day.md"; done
run_command run
expect 'no jump pings when the logs hold no more days, and the report says why' eval 'exits 0 && calls curl 0 && report 2026-12-30 | grep -cF "That is too few" > /dev/null'
expect 'and a gauge has no usual value then' report_has 2026-12-30 '| `lotro-prod` | 1500 | - |'
TODAY=2026-12-18

for back in 0 2; do
    new_case "the first run, and the connection breaks after $back earlier days"
    on_server 2026-12-17 'path-5xx|frontend 500 /|500'
    [ "$back" -eq 0 ] || on_server 2026-12-16
    [ "$back" -eq 0 ] || on_server 2026-12-15
    echo 255 > "$BOX/ssh-exit/2026-12-$((16 - back))"
    run_command run
    expect 'no report is written that nobody could compare' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-17.md" ] && message_has "no report of 2026-12-17 yet, because there was no connection to the staging server"'
    expect 'and the log says why' grep -qxF 'Too few earlier days to compare 2026-12-17 with. The next run tries again.' "$DATA/last-run.log"
    mv "$BOX/ssh-exit/2026-12-$((16 - back))" "$BOX/ssh-exit/never"
    for day in 10 11 12 13 14 15 16; do on_server "2026-12-$day"; done
    run_command run
    expect 'the next run compares it and pings' eval 'exits 0 && message_has "Server errors by path, frontend 500 /: 500, usually 0"'
done

new_case 'the first run, and the connection breaks after three earlier days'
for day in 14 15 16; do on_server "2026-12-$day"; done
on_server 2026-12-17 'path-5xx|frontend 500 /|500'
echo 255 > "$BOX/ssh-exit/2026-12-13"
run_command run
expect 'the report is written with these three' eval 'exits 0 && message_has "Server errors by path, frontend 500 /: 500, usually 0" && report 2026-12-17 | grep -cF "the mean of 3 earlier days" > /dev/null'

new_case 'just enough days to compare'
for day in 14 15 16; do on_computer "2026-12-$day" 'path-5xx|frontend 500 /|1'; done
on_server 2026-12-17 'path-5xx|frontend 500 /|500'
run_command run
expect 'a jump pings' eval 'exits 0 && message_has "Server errors by path, frontend 500 /: 500, usually 1" && ! report 2026-12-17 | grep -cF "too few" > /dev/null'

for slices in 1 10; do
    new_case "an earlier day with $slices empty slices"
    quiet_week 'path-4xx|frontend 400 /x|40'
    sed -i "s/^\(log-gap\tfrontend\t\)0\$/\1$slices/; /^path-4xx/d" "$DATA/days/2026-12-11.tsv"
    on_server 2026-12-17 'path-4xx|frontend 400 /x|115'
    run_command run
    expect 'is left out' report_has 2026-12-17 "| \`frontend 400 /x\` | 115 | 40 |"
done

new_case 'a gap in an earlier day'
quiet_week 'path-4xx|frontend 400 /x|40' 'sign-in|success|7'
sed -i 's/^\(log-gap\tfrontend\t\)0$/\14/; s/^\(sign-in\tsuccess\t\)7$/\114/; /^path-4xx\tfrontend/d' "$DATA/days/2026-12-11.tsv"
sed -i '/^path-4xx\tfrontend/d; $i path-4xx\tfrontend\t?' "$DATA/days/2026-12-12.tsv"
sed -i '/^sign-in/d; $i sign-in\t-\t?' "$DATA/days/2026-12-12.tsv"
on_server 2026-12-17 'path-4xx|frontend 400 /x|115'
run_command run
expect 'the day still counts for the log that was whole, and the one that knew no sign-ins does not' report_has 2026-12-17 '| `success` | 0 | 8.2 |'
expect 'its missing lines do not lower the usual value' eval 'is_quiet 2026-12-17 && report_has 2026-12-17 "| \`frontend 400 /x\` | 115 | 40 |"'
expect 'the report says how many days are left out' report_has 2026-12-17 'Compared with the mean of 7 earlier days. 2 of the days had a gap, and the numbers it touched are left out.'

new_case 'a gap in the oldest of the 7 days'
quiet_week
sed -i 's/^\(log-gap\tfrontend\t\)0$/\11/' "$DATA/days/2026-12-10.tsv"
on_server 2026-12-17
run_command run
expect 'is counted' report_has 2026-12-17 'Compared with the mean of 7 earlier days. 1 of the days had a gap, and the numbers it touched are left out.'

new_case 'an earlier day that counted a part before its gap'
quiet_week 'path-4xx|frontend 400 /x|40'
sed -i 's/^\(log-gap\tfrontend\t\)0$/\14/; s/^\(path-4xx\t.*\t\)40$/\14/' "$DATA/days/2026-12-11.tsv"
on_server 2026-12-17 'path-4xx|frontend 400 /x|115'
run_command run
expect 'does not add that part to the usual value' report_has 2026-12-17 '| `frontend 400 /x` | 115 | 40 |'

new_case 'a count that only two earlier days knew'
quiet_week 'sign-in|success|1'
for day in 10 11 12 13 14; do printf 'log-gap\tauth-api\t3\nsign-in\tlocked-out\t2\n' >> "$DATA/days/2026-12-$day.tsv"; done
on_server 2026-12-17 'sign-in|success|500'
run_command run
expect 'is not compared' eval 'is_quiet 2026-12-17 && report_has 2026-12-17 "| \`success\` | 500 | - |"'
expect 'and a name from a day with a gap is still a 0 today' report_has 2026-12-17 '| `locked-out` | 0 | - |'

new_case 'a gauge that no earlier day sent'
quiet_week
on_server 2026-12-17 'monitoring-memory|lotro-prod obs-new|40'
run_command run
expect 'has no usual value' report_has 2026-12-17 '| `lotro-prod obs-new` | 40 | - |'

new_case 'one number that stays unknown for a week'
quiet_week 'backup|repository|?' 'path-4xx|frontend 400 /x|10'
sed -i '/^backup\trepository\t1$/d' "$DATA"/days/*.tsv
on_server 2026-12-17 'path-4xx|frontend 400 /x|595'
sed -i 's/^\(backup\trepository\t\)1$/\1?/' "$BOX/server/2026-12-17.tsv"
run_command run
expect 'does not hide a jump of another number' eval 'message_has "Nightly copies that arrived, repository: no data" && message_has "frontend 400 /x: 595, usually 10"'

# known_case <source with a gap> <group> <name>: the group is read from the log of that source.
known_case() {
    new_case "a week of gaps in the log of $1, and $2"
    config "$2 jump 3 10"
    quiet_week "$2|$3|1" "log-gap|$1|3"
    on_server 2026-12-17 "$2|$3|500"
    run_command run
    expect 'is not compared with numbers that were too low' eval 'exits 0 && calls curl 0'
    new_case "a week of gaps in another log, and $2"
    config "$2 jump 3 10"
    quiet_week "$2|$3|1" 'log-gap|nobody|3'
    on_server 2026-12-17 "$2|$3|500"
    run_command run
    expect 'is compared' calls curl 1
}
known_case auth-api sign-in success
known_case auth-api token-refused 'Refresh: expired'
known_case auth-api account-new -
known_case auth-api mail-failed -
known_case auth-api mail-retried -
known_case tms-api saves "$TRANSLATOR"
known_case tms-api overwrites "$TRANSLATOR"
known_case grafana alert lotro-5xx-rate
known_case grafana alert-mail-failed -
known_case tms-api path-5xx 'tms-api 500 /'
known_case tms-api path-slow-10s 'tms-api /'
known_case tms-api requests-401-404 tms-api
known_case tms-api requests-4xx tms-api
known_case tms-api requests-5xx tms-api

new_case 'gaps in the log of an app, and a number of Prometheus'
config 'requests-2xx jump 3 10'
quiet_week 'log-gap|frontend|3'
sed -i '/^log-gap\tfrontend\t0$/d' "$DATA"/days/*.tsv
on_server 2026-12-17
sed -i 's/^\(requests-2xx\tfrontend\t\)300$/\19000/' "$BOX/server/2026-12-17.tsv"
run_command run
expect 'is compared' message_has 'frontend: 9000, usually 300'

new_case 'a gauge that an earlier day did not send'
config 'cpu-peak jump 3 10'
quiet_week
printf 'cpu-peak\tlotro-prod\t30\n' >> "$DATA/days/2026-12-16.tsv"
on_server 2026-12-17 'cpu-peak|lotro-prod|60'
run_command run
expect 'the usual value is the mean of the days that have it' eval 'is_quiet 2026-12-17 && report_has 2026-12-17 "| \`lotro-prod\` | 60 | 30 |"'

new_case 'names that only the earlier days had'
quiet_week 'path-4xx|frontend 400 /a|20' 'path-4xx|frontend 400 /old|20' 'sign-in|success|5' 'cpu-peak|lotro-prod|30' \
    'monitoring-memory|lotro-prod obs-old|50' 'path-5xx|frontend 500 /gone|3'
on_server 2026-12-17 'path-4xx|frontend 400 /a|31'
run_command run
expect 'a part whose paths are all old says so' test "$(section 2026-12-17 'Server errors by path')" = '## Server errors by path

Rule: jump 3 10

Nothing.'
expect 'an old path is left out' test "$(section 2026-12-17 'Refused requests by path')" = '## Refused requests by path

Rule: jump 3 20

| What | This day | Usual |
|---|---|---|
| `frontend 400 /a` | 31 | 20 |'
expect 'a count that was not sent is 0' test "$(section 2026-12-17 'Sign-ins with a password')" = '## Sign-ins with a password

Rule: jump 3 10

| What | This day | Usual |
|---|---|---|
| `success` | 0 | 5 |'
expect 'a gauge that was not sent is left out' test "$(section 2026-12-17 'Peak memory of the monitoring containers (% of the limit)')" = '## Peak memory of the monitoring containers (% of the limit)

Rule: above 90

| What | This day | Usual |
|---|---|---|
| `lotro-staging obs-loki` | 60 | 60 |'
expect 'a part with no line says so' eval '[ "$(section 2026-12-17 "Peak CPU (%)")" = $'\''## Peak CPU (%)\n\nRule: off\n\nNothing.'\'' ] && [ "$(section 2026-12-17 "New accounts")" = $'\''## New accounts\n\nRule: jump 3 10\n\nNothing.'\'' ]'

new_case 'many paths'
quiet_week
lines=()
for number in {1..15}; do lines+=("path-401-404|frontend 404 /page-$number|$number"); done
on_server 2026-12-17 "${lines[@]}" 'path-new|frontend /|1'
run_command run
expect 'the report shows the ten biggest, biggest first' eval '[ "$(report 2026-12-17 | grep "404 /page-" | cut -d" " -f4 | tr -d "\`" | paste -sd,)" = /page-15,/page-14,/page-13,/page-12,/page-11,/page-10,/page-9,/page-8,/page-7,/page-6 ] && report_has 2026-12-17 "5 more."'
expect 'a group the config does not name is shown with no rule' eval 'report 2026-12-17 | grep -A2 "^## path-new" | grep -c "Rule: no rule" > /dev/null'

new_case 'the files in other places'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /|50'
mv "$DATA" "$BOX/elsewhere"
mv "$BOX/home/.config/lotro-daily-report/webhook.env" "$BOX/elsewhere.env"
STATUS=0
OUTPUT="$(cd "$TMP_ROOT" && env PATH="$BIN:$PATH" BOX="$BOX" HOME="$BOX/home" LOTRO_REPORT_TODAY="$TODAY" LOTRO_REPORT_CONFIG="$CONFIG" \
    LOTRO_REPORT_HOME="$BOX/elsewhere" LOTRO_REPORT_WEBHOOK_FILE="$BOX/elsewhere.env" bash "$SCRIPT" run 2>&1)" || STATUS=$?
expect 'are used from there' eval 'exits 0 && calls curl 1 && [ -s "$BOX/elsewhere/reports/2026-12-17.md" ] && [ ! -e "$DATA" ]'

new_case 'exactly ten paths'
quiet_week
lines=()
for number in {1..10}; do lines+=("path-401-404|frontend 404 /page-$number|$number"); done
on_server 2026-12-17 "${lines[@]}"
run_command run
expect 'the report shows them all and counts no more' eval '[ "$(grep -c "404 /page-" "$DATA/reports/2026-12-17.md")" -eq 10 ] && ! grep -q "more[.]$" "$DATA/reports/2026-12-17.md"'

new_case 'a path with the sign that ends a table cell'
quiet_week
on_server 2026-12-17
sed -i '$i path-4xx\tfrontend 400 /a|b\t5' "$BOX/server/2026-12-17.tsv"
run_command run
expect 'the report stays a table' report_has 2026-12-17 '| `frontend 400 /a\|b` | 5 | 0 |'

# ---- 2. No lost day ------------------------------------------------------------------------------------

new_case 'the computer was off for two days'
TODAY=2026-12-20
quiet_week
on_server 2026-12-17
on_server 2026-12-18 'path-5xx|tms-api 500 /a|50'
on_server 2026-12-19 'path-5xx|tms-api 500 /b|80'
mkdir -p "$DATA/reports"
printf 'written before\n' > "$DATA/reports/2026-12-17.md"
run_command run
expect 'both missed reports are written' eval 'exits 0 && [ -s "$DATA/reports/2026-12-18.md" ] && [ -s "$DATA/reports/2026-12-19.md" ]'
expect 'a report that is there is not written again' report_has 2026-12-17 'written before'
expect 'one message names both days' eval 'calls curl 1 && message_has "2026-12-18: " && message_has "2026-12-19: "'
expect 'the server gets a pause between two reads' eval '[ "$(grep -v "^curl" "$BOX/calls.log" | cut -d" " -f1 | paste -sd" ")" = "ssh sleep ssh sleep ssh" ] && grep -qx "sleep 60" "$BOX/calls.log"'
TODAY=2026-12-18

new_case 'half an hour after midnight in Poland'
quiet_week
on_server 2026-12-17
TODAY='' TZ=UTC FAKE_NOW="$("$REAL_DATE" -u -d '2026-12-17 23:30' +%s)" run_command run
expect 'the 17th is over, whatever zone the computer uses' is_quiet 2026-12-17

new_case 'the first run after the install'
for day in 10 11 12 13 14 15 16 17; do on_server "2026-12-$day"; done
run_command run
expect 'reads the day itself first, then the 7 days before it' test "$(sed -n 's/^ssh .* //p' "$BOX/calls.log" | paste -sd' ')" = '2026-12-17 2026-12-16 2026-12-15 2026-12-14 2026-12-13 2026-12-12 2026-12-11 2026-12-10'
expect 'writes no report for the days before the install' test "$(ls "$DATA/reports")" = 2026-12-17.md
expect 'uses only its own key and user' eval 'grep -qF -- "-o IdentitiesOnly=yes -i $BOX/home/.ssh/lotro-daily-report -l lotro-report lotro-staging 2026-12-17" "$BOX/calls.log"'

new_case 'the computer was off for a month'
TODAY=2027-01-20
run_command run
expect 'asks for no day the logs do not cover' eval '[ "$(sed -n "s/^ssh .* //p" "$BOX/calls.log" | sort | sed -n 1p)" = 2027-01-07 ]'
TODAY=2026-12-18

new_case 'back after a month, and the server has its 13 days'
TODAY=2027-01-20
for day in 07 08 09 10 11 12 13 14 15 16 17 18 19; do on_server "2027-01-$day"; done
run_command run
expect 'the first report compares with nothing the logs do not cover' eval 'exits 0 && [ -s "$DATA/reports/2027-01-07.md" ] && [ "$(sed -n "s/^ssh .* //p" "$BOX/calls.log" | sort | sed -n 1p)" = 2027-01-07 ]'
TODAY=2026-12-18

new_case 'the server does not answer'
quiet_week
echo 255 > "$BOX/ssh-exit/always"
run_command run
expect 'no report, and the run says so' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-17.md" ] && [ ! -e "$DATA/days/2026-12-17.tsv" ]'
expect 'the connection is tried twice, with a pause' test "$(cut -d' ' -f1 "$BOX/calls.log" | paste -sd' ')" = 'ssh sleep ssh curl'
expect 'one message that names the problem' eval 'calls curl 1 && message_has "because there was no connection to the staging server"'
expect 'the address that ssh printed is in the log and not in the message' eval 'grep -qF 203.0.113.77 "$DATA/last-run.log" && ! grep -qF 203.0.113.77 "$BOX/messages.log"'
run_command run
expect 'an hour later no second message' eval 'exits 1 && calls curl 1'
TODAY=2026-12-19
run_command run
expect 'the next day one more' calls curl 2
TODAY=2026-12-18
mv "$BOX/ssh-exit/always" "$BOX/ssh-exit/never"
on_server 2026-12-17
run_command run
expect 'when it answers again, the report is written' eval 'exits 0 && [ -s "$DATA/reports/2026-12-17.md" ]'

new_case 'neither the server nor Discord answers'
quiet_week
echo 255 > "$BOX/ssh-exit/always"
: > "$BOX/discord-down"
run_command run
mv "$BOX/discord-down" "$BOX/discord-up"
run_command run
expect 'an hour later the phone gets the message' eval 'exits 1 && calls curl 2 && message_has "because there was no connection to the staging server"'

new_case 'the server stops while the earlier days are read'
printf '2026-12-16\n' > "$DATA/since"
on_computer 2026-12-16
echo 255 > "$BOX/ssh-exit/always"
run_command run
expect 'is asked for nothing more in this run' test "$(sed -n 's/^ssh .* //p' "$BOX/calls.log" | paste -sd' ')" = '2026-12-15 2026-12-15'
expect 'no report is written, and the message names the first day' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-16.md" ] && [ ! -e "$DATA/reports/2026-12-17.md" ] && message_has "no report of 2026-12-16 yet, because there was no connection to the staging server"'

new_case 'the server stops, and the first day has all it needs'
printf '2026-12-16\n' > "$DATA/since"
for day in 11 12 13 14 15 16; do on_computer "2026-12-$day"; done
echo 255 > "$BOX/ssh-exit/always"
run_command run
expect 'that day gets its report, the next one a message' eval 'exits 1 && [ -s "$DATA/reports/2026-12-16.md" ] && [ ! -e "$DATA/reports/2026-12-17.md" ] && message_has "no report of 2026-12-17 yet"'

new_case 'the network comes up a moment after the start'
quiet_week
on_server 2026-12-17
echo 255 > "$BOX/ssh-exit/always"
: > "$BOX/up-after-a-pause"
run_command run
expect 'the second try works and nobody is told' is_quiet 2026-12-17

new_case 'the monitoring fails for one day'
quiet_week
printf '2026-12-16\n' > "$DATA/since"
echo 3 > "$BOX/ssh-exit/2026-12-16"
on_server 2026-12-17
mv "$DATA/days/2026-12-16.tsv" "$BOX/later.tsv"
run_command run
expect 'the other day is still written' eval 'exits 1 && [ -s "$DATA/reports/2026-12-17.md" ] && [ ! -e "$DATA/reports/2026-12-16.md" ]'
expect 'the failed day is asked for only once in a run' test "$(grep -c '2026-12-16$' "$BOX/calls.log")" -eq 1
expect 'the message names the day and the problem' message_has 'no report of 2026-12-16 yet, because the monitoring on the staging server gave no usable answer'

new_case 'the server refuses the day'
quiet_week
echo 2 > "$BOX/ssh-exit/2026-12-17"
run_command run
expect 'the message names the exit code' eval 'exits 1 && message_has "because the report command on the staging server failed with exit code 2"'

new_case 'an earlier day that cannot be read'
quiet_week
mv "$DATA/days/2026-12-14.tsv" "$BOX/later.tsv"
echo 3 > "$BOX/ssh-exit/2026-12-14"
on_server 2026-12-17
run_command run
expect 'does not hold the report back and pings nobody' eval 'is_quiet 2026-12-17 && report 2026-12-17 | grep -cF "the mean of 6 earlier days" > /dev/null'

new_case 'a deploy on that day'
quiet_week
on_server 2026-12-17 'version|frontend sha-2|15:05'
run_command run
expect 'has a time as its value, and the day is taken' eval 'is_quiet 2026-12-17 && report_has 2026-12-17 "| \`frontend sha-2\` | 15:05 | - |"'

# broken_answer <description> <text>
broken_answer() {
    new_case "$1"
    quiet_week
    printf '%b' "$2" > "$BOX/server/2026-12-17.tsv"
    run_command run
    expect 'is not taken for a day' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-17.md" ] && [ ! -e "$DATA/days/2026-12-17.tsv" ] && message_has "did not arrive whole"'
}
broken_answer 'an empty answer' ''
broken_answer 'only the first line' 'day\t-\t2026-12-17\n'
broken_answer 'only the first and the last line' 'day\t-\t2026-12-17\nend\t-\t2026-12-17\n'
broken_answer 'another day' 'day\t-\t2026-12-16\nbackup\tdatabase\t1\nend\t-\t2026-12-17\n'
broken_answer 'no last line, as on a full disk' 'day\t-\t2026-12-17\nbackup\tdatabase\t1\n'
broken_answer 'the last line of another day' 'day\t-\t2026-12-17\nbackup\tdatabase\t1\nend\t-\t2026-12-16\n'
broken_answer 'a line with two fields' 'day\t-\t2026-12-17\nbackup\tdatabase\nend\t-\t2026-12-17\n'
broken_answer 'a line with four fields' 'day\t-\t2026-12-17\nbackup\tdatabase\t1\t1\nend\t-\t2026-12-17\n'
broken_answer 'a line with no group' 'day\t-\t2026-12-17\n\tdatabase\t1\nend\t-\t2026-12-17\n'
broken_answer 'a line with no name' 'day\t-\t2026-12-17\nbackup\t\t1\nend\t-\t2026-12-17\n'
for value in '1 https://evil.example/login' '1e5' '-1' '12:5' 'x' '1.' '??'; do
    broken_answer "the value '$value'" "day\\t-\\t2026-12-17\\nbackup\\tdatabase\\t$value\\nend\\t-\\t2026-12-17\\n"
done
broken_answer 'a line with no value' 'day\t-\t2026-12-17\nbackup\tdatabase\t\nend\t-\t2026-12-17\n'

# full_disk <description> <awk|mv> <piece of the command line that fails> <start of the reason>
full_disk() {
    new_case "$1"
    quiet_week
    on_server 2026-12-17 'path-5xx|frontend 500 /|500'
    printf '%s' "$3" > "$BOX/$2-fails"
    run_command run
    expect 'the day is not done, and the phone gets the reason' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-17.md" ] && message_has "no report of 2026-12-17 yet, because "'
    expect 'the reason is the right one' message_has "no report of 2026-12-17 yet, because $4"
    mv "$BOX/$2-fails" "$BOX/$2-works"
    run_command run
    expect 'the next run writes the report and sends the message' eval 'exits 0 && [ -s "$DATA/reports/2026-12-17.md" ] && message_has "Server errors by path, frontend 500 /: 500"'
}
full_disk 'the report cannot be written' awk 'phase=config' 'this computer could not write the report'
full_disk 'the report cannot get its name' mv 'reports/2026-12-17.md.part' 'this computer could not write the report'
full_disk 'the line for the phone cannot be saved' mv 'outbox/2026-12-17.part' 'this computer could not write the report'
full_disk 'the numbers cannot be saved' mv 'days/2026-12-17.tsv.part' 'the numbers of the staging server did not arrive whole, or'

new_case 'the numbers have no file to go to'
quiet_week
on_server 2026-12-17
mkdir "$DATA/days/2026-12-17.tsv.part"
run_command run
expect 'the server is not asked and not blamed' eval 'exits 1 && calls ssh 0 && message_has "because this computer could not save the numbers"'

new_case 'a log that another program holds'
quiet_week
on_server 2026-12-17
printf 'an old line\n' > "$DATA/last-run.log"
printf 'last-run.log' > "$BOX/mv-fails"
run_command run
expect 'does not stop the run' eval 'is_quiet 2026-12-17 && grep -qx "an old line" "$DATA/last-run.log"'

new_case 'an old report that cannot be deleted'
quiet_week
on_server 2026-12-17
mkdir -p "$DATA/reports/2026-12-01.md"
run_command run
expect 'does not stop the run' eval 'is_quiet 2026-12-17 && [ -d "$DATA/reports/2026-12-01.md" ]'

new_case 'a report that is written again and is quiet now'
quiet_week
on_server 2026-12-17
mkdir "$DATA/outbox"
printf '10.0\t2026-12-17: an older line\n' > "$DATA/outbox/2026-12-17.txt"
run_command run
expect 'takes back the line that still waits' eval 'is_quiet 2026-12-17 && [ ! -e "$DATA/outbox/2026-12-17.txt" ] && grep -qF "Nothing is off" "$DATA/last-run.log"'

new_case 'Discord does not answer for weeks'
: > "$BOX/discord-down"
mkdir "$DATA/outbox" "$DATA/reports"
TODAY=2026-12-24
printf '2026-12-24\n' > "$DATA/since"
long="$(printf 'z%.0s' {1..110})"
for day in $(seq 1 23); do
    for number in {10..19}; do printf '%s.0\t2026-12-%02d: Refused requests by path, frontend 400 /%s: %s, usually 0\n' "$number" "$day" "$long" "$number"; done > "$DATA/outbox/$(printf '2026-12-%02d' "$day").txt"
done
run_command run
expect 'lines older than the reports are dropped' eval '[ "$(ls "$DATA/outbox" | wc -l)" -eq 14 ] && [ ! -e "$DATA/outbox/2026-12-09.txt" ]'
mv "$BOX/discord-down" "$BOX/discord-up"
run_command run
expect 'the message still fits and names all 14 days' eval 'exits 0 && text="$(message)" && [ "${#text}" -le 1950 ] && [ "$(tail -n 1 <<< "$text" | grep -oE "2026-12-[0-9]{2}" | wc -l)" -eq 14 ]'
TODAY=2026-12-18

new_case 'a quiet day, and the outbox takes no file'
quiet_week
on_server 2026-12-17
ln -s /dev/fd "$DATA/outbox"
run_command run
expect 'the day is not done, and the phone gets the reason' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-17.md" ] && message_has "because this computer could not write the report"'

new_case 'the message cannot be put together'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /|500'
printf 'room=' > "$BOX/awk-fails"
run_command run
expect 'it waits for the next run' eval 'exits 1 && calls curl 0 && [ -s "$DATA/outbox/2026-12-17.txt" ]'

new_case 'a log that cannot be written'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /|500'
mkdir "$DATA/last-run.log"
run_command run
expect 'does not stop the run' eval 'exits 0 && [ -s "$DATA/reports/2026-12-17.md" ] && message_has "Server errors by path, frontend 500 /: 500"'

new_case 'the connection breaks off'
quiet_week
on_server 2026-12-17
: > "$BOX/breaks-off"
run_command run
expect 'the part that came is not taken for a day' eval 'exits 1 && [ ! -e "$DATA/reports/2026-12-17.md" ] && [ ! -e "$DATA/days/2026-12-17.tsv" ] && message_has "because there was no connection to the staging server"'

new_case 'Discord does not answer'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /|50'
: > "$BOX/discord-down"
run_command run
expect 'the report is there and the message waits' eval 'exits 1 && [ -s "$DATA/reports/2026-12-17.md" ] && [ -s "$DATA/outbox/2026-12-17.txt" ]'
mv "$BOX/discord-down" "$BOX/discord-up"
run_command run
expect 'the next run sends it, once' eval 'exits 0 && message_has "Server errors by path, frontend 500 /: 50" && [ ! -e "$DATA/outbox/2026-12-17.txt" ]'
expect 'and asks the server for nothing' calls ssh 1

new_case 'no webhook file'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /|50'
rm "$BOX/home/.config/lotro-daily-report/webhook.env"
run_command run
expect 'counts as a message that failed' eval 'exits 1 && calls curl 0 && [ -s "$DATA/outbox/2026-12-17.txt" ]'

new_case 'a long log'
quiet_week
on_server 2026-12-17
seq 1 600 > "$DATA/last-run.log"
printf 'x\n' > "$DATA/days/2026-12-16.tsv.part"
run_command run
expect 'the rest of a stopped run is gone' test -z "$(find "$DATA" -name '*.part')"
expect 'only the owner can read the files' test -z "$(find "$DATA/reports" "$DATA/days" -newer "$BOX/server/2026-12-17.tsv" -type f -perm /077)"
expect 'keeps its last 500 lines and gets the new ones' eval '[ "$(grep -cE "^[0-9]+$" "$DATA/last-run.log")" -eq 500 ] && grep -qx 600 "$DATA/last-run.log" && grep -qF "Wrote the report of 2026-12-17" "$DATA/last-run.log"'

new_case 'a full disk while the log is cut'
quiet_week
on_server 2026-12-17
printf 'an old line\n' > "$DATA/last-run.log"
printf 'last-run.log' > "$BOX/tail-fails"
run_command run
expect 'the run goes on and the log keeps its lines' eval 'is_quiet 2026-12-17 && grep -qx "an old line" "$DATA/last-run.log"'

new_case 'old files'
TODAY=2026-12-24
mkdir -p "$DATA/reports"
printf '2026-12-23\n' > "$DATA/since"
for name in 2026-12-09 2026-12-10; do
    printf 'x\n' > "$DATA/reports/$name.md"
    printf 'x\n' > "$DATA/days/$name.tsv"
done
printf 'x\n' > "$DATA/reports/notes.md"
printf 'x\n' > "$DATA/reports/2025 notes.md"
echo 255 > "$BOX/ssh-exit/always"
run_command run
expect 'more than 14 days old: deleted, also when the server does not answer' eval '[ ! -e "$DATA/reports/2026-12-09.md" ] && [ ! -e "$DATA/days/2026-12-09.tsv" ]'
expect 'the rest stays' eval '[ -e "$DATA/reports/2026-12-10.md" ] && [ -e "$DATA/days/2026-12-10.tsv" ] && [ -e "$DATA/reports/notes.md" ] && [ -e "$DATA/reports/2025 notes.md" ]'
TODAY=2026-12-18

# ---- 3. What leaves the computer -----------------------------------------------------------------------

new_case 'a config that pings on translators'
config 'saves jump 1 1' 'overwrites above 0'
quiet_week
on_server 2026-12-17 "saves|$TRANSLATOR|50" "overwrites|$TRANSLATOR|7"
run_command run
expect 'the phone never gets the account id' eval 'calls curl 1 && message_has "Saved translations by translator, a translator: 50" && message_has "Overwritten translations by translator, a translator: 7" && ! grep -qF "$TRANSLATOR" "$BOX/messages.log"'
expect 'the report has it' grep -qF "\`$TRANSLATOR\`: 50" <<< "$(off_part 2026-12-17)"

new_case 'paths that try to break the message'
quiet_week
on_server 2026-12-17 'path-4xx|frontend 400 /https://evil.example/x|50' 'path-4xx|frontend 400 /@everyone <@1> `a` *b* [c](d)|40' \
    'path-4xx|frontend 400 /"},{"content":"x\n\\|30'
run_command run
expect 'the message is one JSON text' eval 'exits 0 && calls curl 1 && [ -n "$(message)" ]'
expect 'holds no link, mention or Markdown sign in its code block' eval '[ "$(message | sed -n "2p;\$p" | paste -sd" ")" = "\`\`\` \`\`\`" ] && ! grep -qE "://|[@<>\`*\\[\"\\\\]" <<< "$(message | sed "1,2d;\$d")"'

expect 'still names the path' message_has '/https,//evil.example/x: 50'
expect 'the report shows every path as code' eval 'report_has 2026-12-17 "- Refused requests by path, \`frontend 400 /https://evil.example/x\`: 50, usually 0" && report_has 2026-12-17 "- Refused requests by path, \`frontend 400 /@everyone <@1> '"'a'"' *b* [c](d)\`: 40, usually 0"'

new_case 'a group name that holds a link'
quiet_week
on_server 2026-12-17
sed -i '$i https://evil.example\tx\t?' "$BOX/server/2026-12-17.tsv"
run_command run
expect 'does not reach the phone as one' eval 'message_has "https,//evil.example, x: no data" && ! message_has "://"'

new_case 'more lines than one message holds'
quiet_week
lines=()
for number in {100..160}; do lines+=("path-4xx|frontend 400 /a-long-path-to-fill-the-message-$number|$number"); done
on_server 2026-12-17 "${lines[@]}" 'swap-out-peak|lotro-prod|?'
run_command run
expect 'stays under the limit of Discord and says how many are left out' eval 'text="$(message)"; [ "${#text}" -le 1900 ] && [ "$(grep -c "^2026" <<< "$text")" -gt 5 ] && [ "$(sed -n "s/^and \([0-9]*\) more in the reports of 2026-12-17$/\1/p" <<< "$text")" -eq $((62 - $(grep -c "^2026" <<< "$text"))) ]'
expect 'the worst comes first: no data, then the biggest jump' eval '[[ "$(message | sed -n 3p)" == *"no data" ]] && [[ "$(message | sed -n 4p)" == *"message-160: 160"* ]]'

new_case 'two days with trouble in one message'
TODAY=2026-12-19
quiet_week
lines=()
for number in {100..160}; do lines+=("path-5xx|frontend 500 /a-long-path-to-fill-the-message-$number|$number"); done
on_server 2026-12-17 "${lines[@]}"
on_server 2026-12-18 'path-5xx|frontend 500 /b|30' 'oom-kills|lotro-staging|2'
run_command run
expect 'a crossed line of the later day comes before every jump' eval '[[ "$(message | sed -n 3p)" == "2026-12-18: Programs killed because memory ran out, lotro-staging: 2, more than 0" ]]'
expect 'the last line names both days' eval '[[ "$(message | tail -n 1)" =~ ^and\ [0-9]+\ more\ in\ the\ reports\ of\ 2026-12-17,\ 2026-12-18$ ]]'
TODAY=2026-12-18

new_case 'a short line after one that does not fit'
quiet_week
lines=()
long="$(printf 'y%.0s' {1..97})"
for number in {201..212}; do lines+=("path-4xx|frontend 400 /$long$number|$number"); done
on_server 2026-12-17 "${lines[@]}" 'path-4xx|frontend 400 /s|50'
run_command run
expect 'the message holds the worst with no hole between them' eval 'message_has "/${long}204: 204" && ! message_has "/${long}203: 203" && ! message_has "/s: 50" && message_has "and 4 more in the reports of 2026-12-17"'

new_case 'the webhook address'
quiet_week
on_server 2026-12-17 'path-5xx|frontend 500 /|50'
printf 'DISCORD_WEBHOOK_URL="%s"\r\n' "$WEBHOOK" > "$BOX/home/.config/lotro-daily-report/webhook.env"
run_command run
expect 'goes to curl on stdin only, also from a quoted line with a Windows line end' eval 'grep -qxF "url = \"$WEBHOOK\"" "$BOX/messages.log" && ! grep -qF discord.invalid "$BOX/calls.log" && ! grep -qF discord.invalid <<< "$OUTPUT" && ! grep -rqF discord.invalid "$DATA"'
printf "DISCORD_WEBHOOK_URL='%s'\n" "$WEBHOOK" > "$BOX/home/.config/lotro-daily-report/webhook.env"
rm "$DATA/reports/2026-12-17.md"
: > "$BOX/messages.log"
run_command run
expect 'also from a line in single quotes' grep -qxF "url = \"$WEBHOOK\"" "$BOX/messages.log"
for address in 'http://discord.invalid/hook' 'https://discord.invalid/a"b' ''; do
    printf 'DISCORD_WEBHOOK_URL=%s\n' "$address" > "$BOX/home/.config/lotro-daily-report/webhook.env"
    run_command install
    expect "is refused when it is '$address'" eval 'exits 2 && grep -qF "holds no DISCORD_WEBHOOK_URL" <<< "$OUTPUT"'
done

# ---- 4. Install and wrong use --------------------------------------------------------------------------

UNITS=home/.config/systemd/user
MAIN_CHECKOUT="$TMP_ROOT/checkout"
mkdir -p "$MAIN_CHECKOUT/scripts/watch"
cp "$SCRIPT" "$SHIPPED_CONFIG" "$MAIN_CHECKOUT/scripts/watch/"
START="$MAIN_CHECKOUT/scripts/watch/daily-report.sh"

new_case 'install on Linux'
rm "$DATA/since"
FAKE_UNAME=Linux run_command install
expect 'is good and starts the timer' eval 'exits 0 && grep -qx "systemctl --user enable --now lotro-daily-report.timer" "$BOX/calls.log"'
expect 'every hour from 07:10, and a missed start runs later' eval 'grep -qx "OnCalendar=\*-\*-\* 07..23:10:00" "$BOX/$UNITS/lotro-daily-report.timer" && grep -qx "Persistent=true" "$BOX/$UNITS/lotro-daily-report.timer"'
expect 'the service starts the installed copy' grep -qxF "ExecStart=/usr/bin/env bash \"$DATA/program/daily-report.sh\" run" "$BOX/$UNITS/lotro-daily-report.service"
expect 'the two units are these files' test "$(cat "$BOX/$UNITS/lotro-daily-report.service" "$BOX/$UNITS/lotro-daily-report.timer")" = "[Unit]
Description=LOTRO daily report

[Service]
Type=oneshot
ExecStart=/usr/bin/env bash \"$DATA/program/daily-report.sh\" run
[Unit]
Description=LOTRO daily report, every hour from 07:10

[Timer]
OnCalendar=*-*-* 07..23:10:00
Persistent=true

[Install]
WantedBy=timers.target"
expect 'systemd reads them before it starts the timer' test "$(grep '^systemctl' "$BOX/calls.log")" = 'systemctl --user daemon-reload
systemctl --user enable --now lotro-daily-report.timer'
expect 'the copy and its rules are the ones of the checkout' eval 'cmp -s "$START" "$DATA/program/daily-report.sh" && cmp -s "$SHIPPED_CONFIG" "$DATA/program/daily-report.conf"'
expect 'the first report is the one of yesterday' test "$(cat "$DATA/since")" = 2026-12-17
expect 'the phone gets a first message' message_has 'installed on this computer'
echo 2026-12-01 > "$DATA/since"
FAKE_UNAME=Linux run_command install
expect 'a second install keeps the first day' eval 'exits 0 && [ "$(cat "$DATA/since")" = 2026-12-01 ]'

new_case 'the installed copy'
FAKE_UNAME=Linux run_command install
quiet_week 'path-5xx|frontend 500 /|1'
on_server 2026-12-17 'path-5xx|frontend 500 /|500'
printf 'path-5xx off\n' > "$MAIN_CHECKOUT/scripts/watch/daily-report.conf"
CONFIG=''
START="$DATA/program/daily-report.sh" run_command run
expect 'uses its own rules, whatever the checkout holds now' message_has 'Server errors by path, frontend 500 /: 500, usually 1'
FAKE_UNAME=Linux run_command install
expect 'a second install brings the new rules' cmp -s "$MAIN_CHECKOUT/scripts/watch/daily-report.conf" "$DATA/program/daily-report.conf"
FAKE_UNAME=Linux START="$DATA/program/daily-report.sh" run_command install
expect 'can install itself again' eval 'exits 0 && [ -s "$DATA/program/daily-report.sh" ] && [ -s "$DATA/program/daily-report.conf" ]'
cp "$SHIPPED_CONFIG" "$MAIN_CHECKOUT/scripts/watch/daily-report.conf"

new_case 'install on Windows'
FAKE_UNAME=MINGW64_NT-10.0-26200 run_command install
expect 'registers one hidden task that runs missed starts' eval 'exits 0 && grep -qF "conhost.exe" "$BOX/calls.log" && grep -qF -- "--headless" "$BOX/calls.log" && grep -qF -- "-StartWhenAvailable" "$BOX/calls.log" && grep -qF -- "-MultipleInstances IgnoreNew" "$BOX/calls.log"'
expect 'under its name, and an error stops the install' eval 'grep -qF "Register-ScheduledTask -TaskName \$env:REPORT_TASK -Action \$action -Trigger \$trigger -Settings \$settings -Force" "$BOX/calls.log" && grep -qF "\$ErrorActionPreference = \"Stop\"" "$BOX/calls.log" && grep -qF "\$quote = [char]34" "$BOX/calls.log"'
expect 'with Windows paths' grep -qxF "bash=C:/Program Files/Git/bin/bash.exe script=C:$DATA/program/daily-report.sh task=lotro-daily-report" "$BOX/calls.log"
expect 'and touches no systemd' eval 'calls systemctl 0 && [ ! -e "$BOX/$UNITS" ]'

expect 'which starts every hour from 07:10, and at that local time in summer too' eval 'grep -qF -- "-Daily -At \"07:10\"" "$BOX/calls.log" && grep -qF -- "-Once -At \"07:10\" -RepetitionInterval (New-TimeSpan -Hours 1) -RepetitionDuration (New-TimeSpan -Hours 16)" "$BOX/calls.log" && grep -qF "\$trigger.Repetition = \$hourly.Repetition" "$BOX/calls.log" && grep -qF ".Substring(0, 19)" "$BOX/calls.log"'

new_case 'install on Windows, in the MSYS shell'
FAKE_UNAME=MSYS_NT-10.0-26200 run_command install
expect 'registers the task too' eval 'exits 0 && calls powershell 1 && calls systemctl 0'

new_case 'install when the task cannot be registered'
FAKE_UNAME=MINGW64_NT-10.0-26200 FAKE_POWERSHELL_EXIT=1 run_command install
expect 'fails and sends nothing' eval '! exits 0 && calls curl 0'

new_case 'install when the timer cannot be started'
rm "$BOX/calls.log"
mkdir "$BOX/calls.log" # so the stub of systemctl cannot write its line and fails
FAKE_UNAME=Linux run_command install
expect 'fails and does not say that it is installed' eval '! exits 0 && ! grep -qF "Installed" <<< "$OUTPUT" && [ ! -s "$BOX/messages.log" ]'

new_case 'install while Discord does not answer'
: > "$BOX/discord-down"
FAKE_UNAME=Linux run_command install
expect 'says that the message failed' eval 'exits 1 && grep -qF "could not be sent" <<< "$OUTPUT"'

new_case 'install without the key'
rm "$BOX/home/.ssh/lotro-daily-report"
FAKE_UNAME=Linux run_command install
expect 'is refused' eval 'exits 2 && calls systemctl 0'

new_case 'install with a broken config'
config 'sign-in maybe 3'
FAKE_UNAME=Linux run_command install
expect 'is refused' eval 'exits 2 && calls systemctl 0 && grep -qF "daily-report.conf has a bad line 1" <<< "$OUTPUT"'

new_case 'install when the program cannot be copied'
printf 'program/daily-report.sh.part' > "$BOX/mv-fails"
FAKE_UNAME=Linux run_command install
expect 'fails before the timer' eval '! exits 0 && calls systemctl 0 && calls curl 0'

new_case 'install when the rules cannot be copied'
printf 'program/daily-report.conf.part' > "$BOX/mv-fails"
FAKE_UNAME=Linux run_command install
expect 'leaves no program without its rules' eval '! exits 0 && [ ! -e "$DATA/program/daily-report.sh" ]'

new_case 'install in a folder with a percent sign'
mv "$BOX" "$TMP_ROOT/50%"
BOX="$TMP_ROOT/50%"
FAKE_UNAME=Linux run_command install
expect 'the service has the sign twice, as systemd reads it' grep -qxF "ExecStart=/usr/bin/env bash \"$TMP_ROOT/50%%/home/lotro-daily-report/program/daily-report.sh\" run" "$BOX/$UNITS/lotro-daily-report.service"

new_case 'install on another system'
FAKE_UNAME=Darwin run_command install
expect 'is refused' exits 2
START=''

new_case 'run before install'
rm "$DATA/since"
run_command run
expect 'says what to do, and tells the phone' eval 'exits 2 && grep -qF "install" <<< "$OUTPUT" && calls ssh 0 && message_has "no report yet, because its folder has no start day (run the install again)"'

new_case 'wrong words'
for words in '' help 'run now'; do
    # shellcheck disable=SC2086 # each word is an argument.
    run_command $words
    expect "refuses '$words'" exits 2
done

# ---- 5. The config -------------------------------------------------------------------------------------

for line in 'sign-in' 'sign-in jump 3' 'sign-in jump 3 x' 'sign-in jump x 10' 'sign-in above' 'sign-in above -1' 'sign-in off 1' 'sign-in maybe 3' 'sign-in jump 3 10 5'; do
    new_case "the config line '$line'"
    config 'backup below 1' "$line"
    run_command run
    expect 'stops the run and tells the phone the line' eval 'exits 2 && calls ssh 0 && message_has "daily-report.conf has a bad line 2"'
done

new_case 'a console that takes no text'
config 'sign-in maybe 3'
STATUS=0
OUTPUT=''
(cd "$TMP_ROOT" && env -u LOTRO_REPORT_HOME -u LOTRO_REPORT_WEBHOOK_FILE PATH="$BIN:$PATH" BOX="$BOX" HOME="$BOX/home" \
    LOTRO_REPORT_TODAY="$TODAY" LOTRO_REPORT_CONFIG="$CONFIG" bash "$SCRIPT" run > /dev/full 2> /dev/null) || STATUS=$?
expect 'does not stop the run before the phone knows' eval 'exits 2 && message_has "daily-report.conf has a bad line 1"'

new_case 'a log on a full disk'
config 'sign-in maybe 3'
ln -s /dev/full "$DATA/last-run.log"
run_command run
expect 'does not stop the run before the phone knows' eval 'exits 2 && message_has "daily-report.conf has a bad line 1"'

new_case 'two rules for one group'
config 'backup below 1' 'backup off'
run_command run
expect 'stops the run' exits 2

new_case 'a config with Windows line ends and comments'
printf '# rules\r\n\r\nsign-in  jump 3 10  # a comment\r\n' > "$BOX/daily-report.conf"
CONFIG="$BOX/daily-report.conf"
quiet_week 'sign-in|success|2'
on_server 2026-12-17 'sign-in|success|12'
run_command run
expect 'works' eval 'exits 0 && calls curl 1'

new_case 'a rule that ends with a Windows line end'
printf 'oom-kills above 0\r\n' > "$BOX/daily-report.conf"
CONFIG="$BOX/daily-report.conf"
quiet_week
on_server 2026-12-17 'oom-kills|lotro-staging|1'
run_command run
expect 'leaves nothing of it in the message or in the report' eval '[ "$(message | sed -n 3p)" = "2026-12-17: Programs killed because memory ran out, lotro-staging: 1, more than 0" ] && report_has 2026-12-17 "Rule: above 0"'

for config_file in "$TMP_ROOT/no-such-file" /dev/null; do
    new_case "the config $(basename "$config_file")"
    CONFIG="$config_file"
    run_command run
    expect 'is refused' eval 'exits 2 && calls ssh 0'
done

new_case 'a config that is not there'
CONFIG="$BOX/no-such-file"
run_command run
expect 'the phone gets the reason' eval 'exits 2 && calls ssh 0 && message_has "daily-report.conf cannot be read"'

new_case 'a config with comments only'
config '# sign-in jump 3 10' ''
run_command run
expect 'is refused, and the phone gets the reason' eval 'exits 2 && calls ssh 0 && message_has "daily-report.conf holds no rule"'

CASE='the shipped config'
STATUS=0
OUTPUT=''
# Every group the server can send is a quoted first element or an argument in its script.
sent="$(grep -oE '\["[a-z0-9-]+", |\["requests-|(box_rows|print_row) [a-z0-9-]+' "$SERVER_SCRIPT" | grep -oE '[a-z0-9-]+"|[a-z0-9-]+$' | tr -d '"' \
    | grep -vxE 'requests-|day|end|frontend|lotro-prod' | sort -u)"
sent="$(printf '%s\n' "$sent" requests-2xx requests-3xx requests-4xx requests-401-404 requests-5xx | sort -u)"
named="$(sed -e 's/#.*//' "$SHIPPED_CONFIG" | awk 'NF { print $1 }' | sort -u)"
titled="$(sed -n 's/^ *title\["\([a-z0-9-]*\)"\] = .*/\1/p' "$SCRIPT" | sort -u)"
OUTPUT="$(diff <(printf '%s\n' "$sent") <(printf '%s\n' "$named"))"
expect 'has a rule for every group the server sends, and no other' test -z "$OUTPUT"
OUTPUT="$(diff <(printf '%s\n' "$titled") <(printf '%s\n' "$named"))"
expect 'every group has a title' test -z "$OUTPUT"

printf '\n%d checks, %d failed\n' "$cases" "$failures"
[ "$failures" -eq 0 ]
