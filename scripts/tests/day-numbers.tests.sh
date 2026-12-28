#!/usr/bin/env bash
# Self-test for the box half of the daily report (.docker/observability/report/day-numbers.sh, ADR-0088).
#
# Loki and Prometheus exist nowhere in CI, so a stub `curl` answers from files. jq, awk and date are the
# real ones; only "now" is fixed.
#
# The bugs it guards:
#   1. The key of the report user can send any text as its command. Everything but one day that the logs
#      still cover is refused before the first query.
#   2. A number that could not be read looks like a zero. A source that fails gives no output at all, a
#      missing series gives `?`, and two hours with no log lines give a `log-gap`.
#   3. A day of 23 or 25 hours is cut at the wrong hour, or a slice grows past two hours and takes Loki
#      to its memory limit.
#   4. A stranger's path breaks the lines, or carries an IP address or an id into the report.
#   5. A log line of the apps gets another event id or property name, and its row silently stays empty.
# shellcheck disable=SC2016 # log templates hold `{` and `$` that must stay literal.

set -uo pipefail
export LC_ALL=C

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
REPO_ROOT="$(CDPATH='' cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)"
SCRIPT="$REPO_ROOT/.docker/observability/report/day-numbers.sh"
SRC="$REPO_ROOT/src"
AUTH_IDS="$SRC/AuthSystem/LotroKoniecDev.AuthSystem.API/EventIds.cs"
MAIL_IDS="$SRC/AuthSystem/LotroKoniecDev.AuthSystem.Infrastructure/EventIds.cs"
TMS_IDS="$SRC/TranslationSystem/LotroKoniecDev.TranslationSystem.API/EventIds.cs"
REAL_DATE="$(command -v date)"
export REAL_DATE

TMP_ROOT="$(mktemp -d)" || exit 1
trap 'rm -rf "$TMP_ROOT"' EXIT

# 2026-12-24 07:10 in Poland, when the timer first asks for the 23rd.
MORNING="$("$REAL_DATE" -u -d '2026-12-24 06:10' +%s)"
DAY=2026-12-17

cases=0
failures=0
CASE=''
ANSWERS=''
OUTPUT=''
ERRORS=''
STATUS=0

pass() {
    cases=$((cases + 1))
    printf 'PASS  [%s] %s\n' "$CASE" "$1"
}

fail() {
    cases=$((cases + 1))
    failures=$((failures + 1))
    printf 'FAIL  [%s] %s\n' "$CASE" "$1"
    printf 'exit %s\n%s\n%s\n' "$STATUS" "$ERRORS" "$OUTPUT" | sed 's/^/        /'
}

expect() {
    local description="$1"
    shift
    if "$@"; then pass "$description"; else fail "$description"; fi
}

BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"

# Names each query, and answers with <name>.<call number>.json, else <name>.json, else an empty result.
# A file <name>.fails makes the call fail as `curl --fail` does.
cat > "$BIN/curl" <<'STUB'
#!/usr/bin/env bash
output='' query='' url='' at=''
while [ $# -gt 0 ]; do
    case "$1" in
        --output) output="$2"; shift ;;
        --data-urlencode)
            case "$2" in
                query=*) query="${2#query=}" ;;
                time=* | start=* | end=*) at+=" $2" ;;
            esac
            shift ;;
        http*) url="$1" ;;
    esac
    shift
done
case "$query" in
    *'http_route!~'*) name=requests ;;
    *'sum by (service_name) (increase'*) name=services ;;
    *count_over_time*MemAvailable*) name=metric-gap ;;
    *MemAvailable*) name=memory ;;
    *pswpout*) name=swap ;;
    *node_cpu*) name=cpu ;;
    *oom_kill*) name=oom ;;
    *'deriv('*) name=days-left ;;
    *node_filesystem*) name=disk ;;
    *'resets('*) name=restarts ;;
    *container_memory_usage*) name=monitoring ;;
    *lotro_backup_last*) name=backup-database ;;
    *lotro_repo_backup_last*) name=backup-repository ;;
    *container_start_time*) name=versions ;;
    *'"@mt":"HTTP'*) name=lines ;;
    *'or sum by (container)'*) name=presence ;;
    *'TranslatorId'*) name=saves ;;
    *'"EventId"'*) name=auth ;;
    *'Sending alerts'*) name=alerts ;;
    *'Notify for alerts'*) name=alert-mails ;;
    *) echo "stub curl: no name for: $query" >&2; exit 99 ;;
esac
printf '%s %s%s | %s\n' "$name" "$url" "$at" "$query" >> "$ANSWERS/calls.log"
number=0
[ -f "$ANSWERS/$name.count" ] && read -r number < "$ANSWERS/$name.count"
number=$((number + 1))
printf '%s\n' "$number" > "$ANSWERS/$name.count"
[ ! -f "$ANSWERS/$name.fails" ] || exit 22
for file in "$ANSWERS/$name.$number.json" "$ANSWERS/$name.json"; do
    if [ -f "$file" ]; then cp "$file" "$output"; exit; fi
done
printf '{"status":"success","data":{"result":[]}}' > "$output"
STUB
printf '#!/usr/bin/env bash\nif [ "$*" = +%%s ]; then echo "$FAKE_NOW"; else exec "$REAL_DATE" "$@"; fi\n' > "$BIN/date"
printf '#!/usr/bin/env bash\necho "sleep $*" >> "$ANSWERS/sleeps.log"\n' > "$BIN/sleep"
chmod +x "$BIN"/*

# A result with one series: labels as JSON, value.
series() { printf '{"metric":%s,"value":[0,"%s"]}' "$1" "$2"; }
answer() {
    local name="$1"
    shift
    local IFS=,
    printf '{"status":"success","data":{"result":[%s]}}' "$*" > "$ANSWERS/$name.json"
}
both_boxes() { answer "$1" "$(series '{"box":"lotro-prod"}' "$2")" "$(series '{"box":"lotro-staging"}' "$3")"; }

# A healthy, quiet day.
new_answers() {
    CASE="$1"
    ANSWERS="$TMP_ROOT/${1//[^a-zA-Z0-9]/-}"
    mkdir -p "$ANSWERS"
    : > "$ANSWERS/calls.log"
    answer presence "$(series '{"container":"lotro-prod-frontend-1"}' 250)" "$(series '{"container":"lotro-prod-tms-api-1"}' 250)" \
        "$(series '{"container":"lotro-prod-auth-api-1"}' 250)" "$(series '{"container":"obs-grafana"}' 900)"
    answer services "$(series '{"service_name":"LotroKoniecDev.Frontend"}' 3000)" \
        "$(series '{"service_name":"LotroKoniecDev.TranslationSystem.API"}' 3000)" \
        "$(series '{"service_name":"LotroKoniecDev.AuthSystem.API"}' 3000)"
    both_boxes memory 1576.04 1199.06
    both_boxes swap 0 12.93
    both_boxes cpu 21.8 25.5
    both_boxes metric-gap 0 0
    both_boxes oom 0 0
    both_boxes disk 26.9 16.4
    both_boxes days-left 999 28.84
    answer monitoring "$(series '{"box":"lotro-prod","name":"obs-alloy"}' 81.93)" "$(series '{"box":"lotro-staging","name":"obs-loki"}' 71.6)"
    answer backup-database "$(series '{"box":"lotro-prod"}' 1)"
    answer backup-repository "$(series '{"box":"lotro-prod"}' 1)"
    answer restarts "$(series '{"box":"lotro-prod","name":"lotro-prod-caddy-1"}' 0)" "$(series '{"box":"lotro-staging","name":"obs-loki"}' 0)"
}

# run_script <command text>: as sshd does, with the client's words in one variable.
run_script() {
    STATUS=0
    OUTPUT="$(PATH="$BIN:$PATH" ANSWERS="$ANSWERS" FAKE_NOW="${NOW:-$MORNING}" SSH_ORIGINAL_COMMAND="$1" \
        bash "$SCRIPT" 2> "$ANSWERS/stderr")" || STATUS=$?
    ERRORS="$(cat "$ANSWERS/stderr")"
}

has_row() { grep -qxF -- "$1"$'\t'"$2"$'\t'"$3" <<< "$OUTPUT"; }
has_no_group() { ! grep -q -- "^$1"$'\t' <<< "$OUTPUT"; }
is_refused() { [ "$STATUS" -eq 2 ] && [ -z "$OUTPUT" ] && [ -n "$ERRORS" ] && [ ! -s "$ANSWERS/calls.log" ]; }
is_silent_failure() { [ "$STATUS" -eq 3 ] && [ -z "$OUTPUT" ] && grep -qF -- "$1" <<< "$ERRORS"; }
is_complete() { [ "$STATUS" -eq 0 ] && [ -z "$ERRORS" ]; }

# ---- 1. The one value a caller controls ---------------------------------------------------------------

new_answers 'refused commands'
for asked in '' id 'bash -i' "$DAY; id" "$DAY"$'\n''id' "$DAY " '2026-13-40' '2026-02-30' '17-12-2026' '$(id)' \
    '2026-12-24' '2027-01-01' '2026-12-10' '2025-12-17'; do
    run_script "$asked"
    expect "refuses '${asked//$'\n'/\\n}' before any query" is_refused
done

# sshd leaves the variable out when the client sends no command.
STATUS=0
OUTPUT="$(env -u SSH_ORIGINAL_COMMAND PATH="$BIN:$PATH" ANSWERS="$ANSWERS" FAKE_NOW="$MORNING" bash "$SCRIPT" 2> "$ANSWERS/stderr")" || STATUS=$?
ERRORS="$(cat "$ANSWERS/stderr")"
expect 'refuses a login with no command at all' is_refused

new_answers 'the first and the last day'
NOW="$("$REAL_DATE" -u -d '2026-12-23 22:59:59' +%s)" run_script 2026-12-23
expect 'refuses a day one second before it ends' is_refused
NOW="$("$REAL_DATE" -u -d '2026-12-23 23:00:00' +%s)" run_script 2026-12-23
expect 'takes it when it has ended in Poland' is_complete
NOW="$("$REAL_DATE" -u -d '2026-12-23 22:59:59' +%s)" run_script 2026-12-10
expect 'takes the 13th day back, the oldest one the computer asks for' is_complete

# ---- 2. Slices and days of 23, 24 and 25 hours ---------------------------------------------------------

# check_slices <day> <hours> <first second, UTC>
check_slices() {
    local start end first previous='' longest=0 slices=0 seconds=$(($2 * 3600))
    first="$("$REAL_DATE" -u -d "$3" +%s)"
    while read -r start end; do
        start="${start:0:10}" end="${end:0:10}"
        [ "$start" = "${previous:-$first}" ] || return 1
        [ $((end - start)) -le "$longest" ] || longest=$((end - start))
        previous="$end"
        slices=$((slices + 1))
    done < <(sed -n 's/^lines .* start=\([0-9]*\) end=\([0-9]*\) .*/\1 \2/p' "$ANSWERS/calls.log")
    [ "$longest" -le 7200 ] && [ "$previous" = "$((first + seconds))" ] && [ "$slices" -eq $((($2 + 1) / 2)) ] \
        && grep -q "^requests .*\[${seconds}s\]" "$ANSWERS/calls.log" \
        && [ "$(grep -c '^sleep 1$' "$ANSWERS/sleeps.log")" -eq "$slices" ]
}

new_answers 'a day of 24 hours'
run_script "$DAY"
expect 'is complete' is_complete
expect 'reads 12 slices of two hours, with a pause after each' check_slices "$DAY" 24 '2026-12-16 23:00'
expect 'names the day first and last' test "$(sed -n '1p;$p' <<< "$OUTPUT")" = $'day\t-\t'"$DAY"$'\nend\t-\t'"$DAY"
expect 'has three fields in every line' test -z "$(awk -F '\t' 'NF != 3' <<< "$OUTPUT")"
expect 'has no ? when every app and server answered' test -z "$(awk -F '\t' '$3 == "?"' <<< "$OUTPUT")"
expect 'prints 0 for the counts that are worth a 0' eval 'has_row log-gap frontend 0 && has_row log-gap grafana 0 && has_row request-lines-cut - 0 && has_row alert-mail-failed - 0 && has_row oom-kills lotro-prod 0'
expect 'leaves out groups with nothing to count' eval 'has_no_group requests-5xx && has_no_group path-5xx && has_no_group sign-in && has_no_group restarts'
expect 'asks only Loki and Prometheus, on the loopback address' test -z "$(grep -vE '^[a-z-]+ http://127\.0\.0\.1:(3100/loki|9090/api)/' "$ANSWERS/calls.log")"

# The stub answers by name and filters nothing, so what a query leaves out is checked in its text.
expect 'reads only refused, failed and slow requests' test "$(grep -c '^lines .* | code >= 400 or ms > 3000 | ' "$ANSWERS/calls.log")" -eq 12
expect 'leaves the health checks out of the answers' grep -qF 'http_route!~"/health/.*"}' "$ANSWERS/calls.log"
expect 'cuts each path inside Loki' test "$(grep -c '^lines .* | line_format `{{.code}} {{.ms}} {{.path | trunc 200}}` | keep container$' "$ANSWERS/calls.log")" -eq 12
expect 'drops a line that is not whole before it can fail a count' test "$(grep -cE '^(lines|auth|saves|alerts) .* \| (json|logfmt) [^|]*\| __error__="" ' "$ANSWERS/calls.log")" -eq 48
expect 'asks only for containers with a memory limit' grep -qF '/ (container_spec_memory_limit_bytes > 0))' "$ANSWERS/calls.log"
expect 'gives a disk that is not filling 999 days' grep -qE '^days-left .* \| clamp_max\(.*, 999\)$' "$ANSWERS/calls.log"
expect 'gives the time until the disk is full in days, as its fixed line needs it' grep -qF ', 1) / 86400, 999)' "$ANSWERS/calls.log"
expect 'gives the memory of the monitoring in percent, as its fixed line needs it' grep -qF '(100 * (container_memory_usage_bytes{' "$ANSWERS/calls.log"
expect 'gives the free memory in MiB, the free disk in GiB and the CPU in percent, as their titles say' eval 'grep -qE "^memory .* / 1048576$" "$ANSWERS/calls.log" && grep -qE "^disk .* / 1073741824$" "$ANSWERS/calls.log" && grep -qE "^cpu .* \| 100 \* max by \(box\) \(max_over_time\(\(1 - avg by" "$ANSWERS/calls.log"'
expect 'counts the killed programs of the whole day' grep -qF 'increase(node_vmstat_oom_kill[86400s])' "$ANSWERS/calls.log"
expect 'takes the highest memory of the whole day, without the file cache' grep -qF 'max_over_time((100 * (container_memory_usage_bytes{project="observability"} - container_memory_total_active_file_bytes - container_memory_total_inactive_file_bytes) / (container_spec_memory_limit_bytes > 0))[86400s:1m])' "$ANSWERS/calls.log"
expect 'measures how fast a disk fills over 7 days' grep -qF 'clamp_min(-max by (box) (deriv(node_filesystem_avail_bytes{mountpoint="/"}[7d])), 1)' "$ANSWERS/calls.log"
expect 'counts the answers of the live site only' test "$(grep -cE '^(requests|services) .*\{service_namespace="lotrokoniecdev",deployment_environment="production"' "$ANSWERS/calls.log")" -eq 2
expect 'reads the logs of the live site only' test "$(grep -cE '^(presence|lines|auth|saves) .*\{environment="production",project="lotrokoniecdev",container=' "$ANSWERS/calls.log")" -eq 48
expect 'asks for the restarts of every container, so that 0 restarts is no silent server' grep -qE '^restarts .* \| max by \(box, name\) \(resets\(.*\[86400s\]\)\)$' "$ANSWERS/calls.log"
expect 'and of both projects on the servers' grep -qF 'resets(container_cpu_usage_seconds_total{project=~"lotrokoniecdev|observability",name!=""}[' "$ANSWERS/calls.log"
expect 'asks for the lowest free memory and the highest swap-out' eval 'grep -qF "| min by (box) (min_over_time(node_memory_MemAvailable_bytes[" "$ANSWERS/calls.log" && grep -qF "| max by (box) (max_over_time(rate(node_vmstat_pswpout[5m])[" "$ANSWERS/calls.log"'
expect 'takes the copies and the versions of the live server' test "$(grep -cE '^(backup-database|backup-repository|versions) .*\{box="lotro-prod"' "$ANSWERS/calls.log")" -eq 3
expect 'reads the fields that the names of the rows come from' test "$(grep -cE '^(lines .* json code="StatusCode", ms="Elapsed", path="RequestPath" |auth .* json id="EventId.Id", step="Step", reason="Reason" |saves .* json id="EventId.Id", translator="TranslatorId", filled="FilledCount", own="TranslationSaved" )' "$ANSWERS/calls.log")" -eq 36
expect 'does not count a line of Grafana that only quotes such an alert line' test "$(grep -cE '^alert(s|-mails) .* \|= `msg="' "$ANSWERS/calls.log")" -eq 24

# The stub returns every line it has, so the limit is read from the calls that bash prints.
TRACE="$(PATH="$BIN:$PATH" ANSWERS="$ANSWERS" FAKE_NOW="$MORNING" SSH_ORIGINAL_COMMAND="$DAY" bash -x "$SCRIPT" 2>&1 > /dev/null)"
expect 'asks Loki for 5,000 request lines in each slice' test "$(grep -c '^+* curl .*query_range.*' <<< "$(grep -F 'limit=5000' <<< "$TRACE")")" -eq 12

new_answers 'the day the clocks go forward'
NOW="$("$REAL_DATE" -u -d '2026-03-30 06:10' +%s)" run_script 2026-03-29
expect 'covers 23 hours with no gap and no overlap' check_slices 2026-03-29 23 '2026-03-28 23:00'

new_answers 'the day the clocks go back'
NOW="$("$REAL_DATE" -u -d '2026-10-26 06:10' +%s)" run_script 2026-10-25
expect 'covers 25 hours with no gap and no overlap' check_slices 2026-10-25 25 '2026-10-24 22:00'
expect 'takes the minutes without metrics from the minutes of that day' grep -qF ' | 1500 - 5 * count_over_time(' "$ANSWERS/calls.log"

# Each counting query of Loki looks back over its own slice, from the end of that slice.
counts_cover_the_slices() {
    local name slices
    slices="$(sed -n 's/^lines .* start=\([0-9]\{10\}\)0* end=\([0-9]\{10\}\)0* .*/\1 \2/p' "$ANSWERS/calls.log" \
        | while read -r start end; do echo "$end $((end - start))"; done)"
    for name in presence auth saves alerts alert-mails; do
        [ "$(sed -n "s/^$name .* time=\([0-9]*\) | .*\[\([0-9]*\)s\].*/\1 \2/p" "$ANSWERS/calls.log")" = "$slices" ] || return 1
    done
}
CASE='the time of each query'
expect 'on a day of 25 hours every count covers its own slice' counts_cover_the_slices
expect 'and every Prometheus query ends with the day' test "$(sed -n 's/^.*9090.* time=\([0-9]*\) | .*/\1/p' "$ANSWERS/calls.log" | sort -u)" = "$("$REAL_DATE" -u -d '2026-10-25 23:00' +%s)"

# ---- 3. The numbers ------------------------------------------------------------------------------------

new_answers 'the numbers'
answer requests "$(series '{"service_name":"LotroKoniecDev.Frontend","http_response_status_code":"200"}' 300.4)" \
    "$(series '{"service_name":"LotroKoniecDev.Frontend","http_response_status_code":"204"}' 2)" \
    "$(series '{"service_name":"LotroKoniecDev.Frontend","http_response_status_code":"302"}' 94)" \
    "$(series '{"service_name":"LotroKoniecDev.Frontend","http_response_status_code":"400"}' 594.6)" \
    "$(series '{"service_name":"LotroKoniecDev.TranslationSystem.API","http_response_status_code":"401"}' 5)" \
    "$(series '{"service_name":"LotroKoniecDev.TranslationSystem.API","http_response_status_code":"404"}' 6)" \
    "$(series '{"service_name":"LotroKoniecDev.AuthSystem.API","http_response_status_code":"503"}' 1)" \
    "$(series '{"service_name":"LotroKoniecDev.AuthSystem.API","http_response_status_code":"500"}' 0)" \
    "$(series '{"service_name":"Another.App","http_response_status_code":"500"}' 7)"
answer restarts "$(series '{"box":"lotro-prod","name":"lotro-prod-tms-api-1"}' 3)" "$(series '{"box":"lotro-staging","name":"obs-loki"}' 0)"
answer backup-repository "$(series '{"box":"lotro-prod"}' 0)"
answer versions "$(series '{"name":"lotro-prod-frontend-1","image":"ghcr.io/x/frontend:sha-8a79cb2"}' "$("$REAL_DATE" -u -d '2026-12-17 14:05' +%s)")" \
    "$(series '{"name":"lotro-prod-tms-api-1","image":"ghcr.io/x/tms-api:sha-1111111"}' "$("$REAL_DATE" -u -d '2026-12-16 22:59' +%s)")"
printf '{"status":"success","data":{"result":[{"stream":{"container":"lotro-prod-frontend-1"},"values":[%s]},{"stream":{"container":"lotro-prod-tms-api-1"},"values":[%s]}]}}' \
    '["1","400 1.5 /_framework/opaque-redirect"],["2","400 1.5 /_framework/opaque-redirect"],["3","404 3 /a"],["4","200 3000.5 /slow"],["5","500 12000 /slower"]' \
    '["6","499 10001.2 /api/v1/translations"],["7","401 2 /.env"],["8","409 2 /x y"]' > "$ANSWERS/lines.1.json"
printf '{"status":"success","data":{"result":[{"stream":{"container":"lotro-prod-frontend-1"},"values":[["9","400 1 /_framework/opaque-redirect"]]}]}}' > "$ANSWERS/lines.2.json"
answer auth.1 "$(series '{"id":"2623"}' 4)" "$(series '{"id":"2622"}' 3)" "$(series '{"id":"2620"}' 2)" "$(series '{"id":"2624"}' 1)" \
    "$(series '{"id":"2621"}' 5)" "$(series '{"id":"2274"}' 6)" "$(series '{"id":"3104"}' 7)" "$(series '{"id":"2333"}' 1)" \
    "$(series '{"id":"2334"}' 2)" "$(series '{"id":"2339"}' 1)" "$(series '{"id":"2282"}' 1)" "$(series '{"id":"2332"}' 1)" \
    "$(series '{"id":"2342"}' 1)" "$(series '{"id":"2343"}' 1)" "$(series '{"id":"2395","step":"Refresh"}' 8)" \
    "$(series '{"id":"2390","step":"Refresh"}' 11)" "$(series '{"id":"2391","step":"Refresh"}' 12)" "$(series '{"id":"2392","step":"Refresh"}' 13)" \
    "$(series '{"id":"2393","step":"Refresh"}' 14)" "$(series '{"id":"2394","step":"Refresh"}' 15)" "$(series '{"id":"2397","step":"Refresh"}' 16)" \
    "$(series '{"id":"2398","step":"Refresh"}' 17)" \
    "$(series '{"id":"2396","step":"Refresh","reason":"The specified refresh token has already been redeemed."}' 9)"
answer auth.2 "$(series '{"id":"2623"}' 10)"
answer saves.1 "$(series '{"id":"1805","translator":"t-1"}' 5)" "$(series '{"id":"1800","translator":"t-1"}' 2)" \
    "$(series '{"id":"1802","translator":"t-1","filled":"3","own":"true"}' 2)" \
    "$(series '{"id":"1802","translator":"t-2","filled":"4","own":"false"}' 1)"
answer alerts.1 "$(series '{"rule_uid":"lotro-5xx-rate"}' 60)" "$(series '{"rule_uid":"guest-rule"}' 60)"
answer alerts.2 "$(series '{"rule_uid":"lotro-5xx-rate"}' 60)"
answer alert-mails.3 "$(series '{}' 2)"
run_script "$DAY"
expect 'is complete' is_complete
expect 'adds the good codes of a class and rounds them' eval 'has_row requests-2xx frontend 302 && has_row requests-3xx frontend 94'
expect 'counts the errors of an app from the log lines, over the slices, and 401 and 404 apart' test "$(grep -E '^requests-(4|5)' <<< "$OUTPUT" | sort)" = "$(printf '%s\n' \
    $'requests-401-404\tfrontend\t1' $'requests-401-404\ttms-api\t1' $'requests-4xx\tfrontend\t3' $'requests-4xx\ttms-api\t1' $'requests-5xx\tfrontend\t1')"
expect 'counts no other app' eval '! grep -qi "another" <<< "$OUTPUT"'
expect 'adds up a path over the slices' has_row path-4xx 'frontend 400 /_framework/opaque-redirect' 3
expect 'sorts the other answers by path' eval 'has_row path-401-404 "frontend 404 /a" 1 && has_row path-401-404 "tms-api 401 /.env" 1 && has_row path-5xx "frontend 500 /slower" 1 && has_row path-499 "tms-api /api/v1/translations" 1 && has_row path-4xx "tms-api 409 /x y" 1'
expect 'counts a slow request in each line it crosses, whatever its code' eval 'has_row path-slow-3s "frontend /slow" 1 && has_row path-slow-3s "frontend /slower" 1 && has_row path-slow-10s "frontend /slower" 1 && has_row path-slow-3s "tms-api /api/v1/translations" 1 && has_row path-slow-10s "tms-api /api/v1/translations" 1'
expect 'has these slow requests and no others' test "$(grep '^path-slow-' <<< "$OUTPUT" | sort)" = "$(printf '%s\n' \
    $'path-slow-10s\tfrontend /slower\t1' $'path-slow-10s\ttms-api /api/v1/translations\t1' \
    $'path-slow-3s\tfrontend /slow\t1' $'path-slow-3s\tfrontend /slower\t1' $'path-slow-3s\ttms-api /api/v1/translations\t1')"
expect 'does not call a slow good answer refused' test "$(grep '^path-4xx' <<< "$OUTPUT" | sort)" = $'path-4xx\tfrontend 400 /_framework/opaque-redirect\t3\npath-4xx\ttms-api 409 /x y\t1'
expect 'names every way a sign-in ends' eval 'has_row sign-in success 14 && has_row sign-in wrong-password 3 && has_row sign-in unknown-address 2 && has_row sign-in unconfirmed 1 && has_row sign-in locked-out 5'
expect 'splits refused tokens by step and reason' eval 'has_row token-refused "Refresh: expired" 8 && has_row token-refused "Refresh: The specified refresh token has already been redeemed." 9'
expect 'and names every refusal of the sign-in server itself' eval 'has_row token-refused "Refresh: no user id" 11 && has_row token-refused "Refresh: the account is gone" 12 && has_row token-refused "Refresh: account deletion is scheduled" 13 && has_row token-refused "Refresh: the account is locked" 14 && has_row token-refused "Refresh: old security stamp" 15 && has_row token-refused "Refresh: the stored token cannot be read" 16 && has_row token-refused "Refresh: the roles changed" 17'
expect 'counts accounts and mails, the ones given up by every path' eval 'has_row account-new - 6 && has_row mail-sent - 7 && has_row mail-retried - 3 && has_row mail-failed - 5'
expect 'counts every saved row, and a fill as often as it happened' eval 'has_row saves t-1 13 && has_row saves t-2 4 && has_row overwrites t-1 2'
expect 'counts the slices of an alert and drops rules that are not ours' eval 'has_row alert lotro-5xx-rate 2 && ! grep -q guest-rule <<< "$OUTPUT"'
expect 'counts alert mails that failed' has_row alert-mail-failed - 2
expect 'gives a deploy of that day its Polish time and an older one none' eval 'has_row version "frontend sha-8a79cb2" 15:05 && has_row version "tms-api sha-1111111" -'
expect 'shows restarts and server numbers' eval 'has_row restarts "lotro-prod lotro-prod-tms-api-1" 3 && has_row memory-free-min lotro-prod 1576 && has_row swap-out-peak lotro-staging 12.9 && has_row disk-days-left lotro-staging 28.8 && has_row monitoring-memory "lotro-prod obs-alloy" 81.9'
expect 'shows a copy that did not arrive as 0' eval 'has_row backup database 1 && has_row backup repository 0'

new_answers 'answers that belong in no row'
answer requests "$(series '{"service_name":"LotroKoniecDev.Frontend"}' 4)" \
    "$(series '{"service_name":"LotroKoniecDev.TranslationSystem.API","http_response_status_code":"200"}' 0.2)" \
    "$(series '{"service_name":"LotroKoniecDev.TranslationSystem.API","http_response_status_code":"500"}' 9)" \
    "$(series '{"service_name":"Another.App","http_response_status_code":"200"}' 7)"
run_script "$DAY"
expect 'is complete' is_complete
expect 'no status code, a count that rounds to 0, an error and another app give no line' eval '! grep -q "^requests-" <<< "$OUTPUT"'

new_answers 'a count of one'
answer requests "$(series '{"service_name":"LotroKoniecDev.TranslationSystem.API","http_response_status_code":"302"}' 1)"
answer restarts "$(series '{"box":"lotro-prod","name":"lotro-prod-tms-api-1"}' 1)" "$(series '{"box":"lotro-staging","name":"obs-loki"}' 0)"
run_script "$DAY"
expect 'is shown' eval 'has_row requests-3xx tms-api 1 && has_row restarts "lotro-prod lotro-prod-tms-api-1" 1'

new_answers 'the temporary folder'
mkdir "$ANSWERS/tmp"
TMPDIR="$ANSWERS/tmp" run_script "$DAY"
expect 'is gone after a whole day' eval 'is_complete && [ -z "$(ls -A "$ANSWERS/tmp")" ]'
: > "$ANSWERS/disk.fails"
TMPDIR="$ANSWERS/tmp" run_script "$DAY"
expect 'and after a failed one' eval '[ "$STATUS" -eq 3 ] && [ -z "$(ls -A "$ANSWERS/tmp")" ]'

new_answers 'the last copy is older than the day'
answer backup-database "$(series '{"box":"lotro-prod"}' 0)"
run_script "$DAY"
expect 'is not the copy of that day' eval 'has_row backup database 0 && has_row backup repository 1'
expect 'a copy counts from the first second of the day' test "$(grep -cE "^backup-(database|repository) .* >= bool $("$REAL_DATE" -u -d '2026-12-16 23:00' +%s)\$" "$ANSWERS/calls.log")" -eq 2

new_answers 'log lines without a field'
printf '{"status":"success","data":{"result":[{"stream":{"container":"lotro-prod-frontend-1"},"values":[["1","404  /no-time"]]}]}}' > "$ANSWERS/lines.1.json"
answer auth.1 "$(series '{"id":"2396","step":"Refresh"}' 2)"
answer saves.1 "$(series '{"id":"1805"}' 5)"
answer alerts.1 "$(series '{}' 5)" "$(series '{"rule_uid":"fleet-disk-critical"}' 60)"
run_script "$DAY"
expect 'is complete' is_complete
expect 'counts a request with no time, and not as a slow one' eval 'has_row path-401-404 "frontend 404 /no-time" 1 && ! grep -q "^path-slow" <<< "$OUTPUT"'
expect 'counts a refused token with no reason' has_row token-refused 'Refresh: ' 2
expect 'counts a save with no translator under a name of its own' has_row saves - 5
expect 'counts a rule of the fleet, and no line without a rule' test "$(grep $'^alert\t' <<< "$OUTPUT")" = $'alert\tfleet-disk-critical\t1'

# ---- 4. What strangers can put into a path --------------------------------------------------------------

new_answers 'paths from strangers'
long="$(printf 'z%.0s' {1..300})"
{
    printf '{"status":"success","data":{"result":[{"stream":{"container":"lotro-prod-frontend-1"},"values":['
    printf '["1","404 1 /t/0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b/1234/deadbeefdeadbeef01"],["2","404 1 /10.20.30.40/x"],'
    printf '["3","404 1 /::ffff:10.20.30.40/x"],["4","404 1 /2001:db8:0:1:2:3:4:5"],["5","404 1 /a\\tb\\nc\\u001b[31m"],'
    printf '["6","404 1 /za\\u017c\\u00f3"],["7","404 1 /%s"],["8","404 1 /v1.2.3/chunk.1.2.3.js"],' "$long"
    printf '["9","404 1 /1.2.3.4/one-digit"],["10","404 1 /fe80::1/short"]'
    printf ']}]}}'
} > "$ANSWERS/lines.1.json"
run_script "$DAY"
expect 'is complete' is_complete
expect 'turns ids into {id}' has_row path-401-404 'frontend 404 /t/{id}/{id}/{id}' 1
expect 'turns IPv4 and IPv6 addresses into {ip}' eval 'has_row path-401-404 "frontend 404 /{ip}/x" 1 && has_row path-401-404 "frontend 404 /{ip}" 1 && ! grep -qE "10\.20|2001" <<< "$OUTPUT"'
expect 'also the short ones' eval 'has_row path-401-404 "frontend 404 /{ip}/one-digit" 1 && has_row path-401-404 "frontend 404 /{ip}/short" 1'
expect 'keeps version numbers' has_row path-401-404 'frontend 404 /v1.2.3/chunk.1.2.3.js' 1
expect 'replaces tabs, line breaks, terminal codes and other bytes' eval 'has_row path-401-404 "frontend 404 /a?b?c?[31m" 1 && has_row path-401-404 "frontend 404 /za??" 1'
expect 'cuts a long path' has_row path-401-404 "frontend 404 /${long:0:119}" 1
expect 'has three fields in every line' test -z "$(awk -F '\t' 'NF != 3' <<< "$OUTPUT")"

new_answers 'a server name with a tab'
answer restarts "$(series '{"box":"lotro\tprod","name":"lotro-prod-caddy-1"}' 3)"
answer monitoring "$(series '{"box":"lotro\tprod","name":"obs-alloy"}' 81.93)"
run_script "$DAY"
expect 'stays one field in the restarts' has_row restarts 'lotro?prod lotro-prod-caddy-1' 3
expect 'and in the memory of the monitoring' has_row monitoring-memory 'lotro?prod obs-alloy' 81.9

# ---- 5. Gaps and failures are never zeros --------------------------------------------------------------

new_answers 'a slice with more lines than Loki returns'
awk 'BEGIN { printf "{\"status\":\"success\",\"data\":{\"result\":[{\"stream\":{\"container\":\"lotro-prod-tms-api-1\"},\"values\":["
    for (i = 1; i <= 5000; i++) printf "%s[\"%d\",\"404 1 /same\"]", (i > 1 ? "," : ""), i
    print "]}]}}" }' > "$ANSWERS/lines.2.json"
run_script "$DAY"
expect 'counts what it got and says that it is cut' eval 'has_row path-401-404 "tms-api 404 /same" 5000 && has_row request-lines-cut - 1'

new_answers 'a cut slice with lines of two apps'
awk 'BEGIN { printf "{\"status\":\"success\",\"data\":{\"result\":["
    split("frontend tms-api", app, " ")
    for (a = 1; a <= 2; a++) {
        printf "%s{\"stream\":{\"container\":\"lotro-prod-%s-1\"},\"values\":[", (a > 1 ? "," : ""), app[a]
        for (i = 1; i <= 2500; i++) printf "%s[\"%d\",\"404 1 /same\"]", (i > 1 ? "," : ""), i
        printf "]}"
    }
    print "]}}" }' > "$ANSWERS/lines.2.json"
run_script "$DAY"
expect 'is cut too' has_row request-lines-cut - 1

new_answers 'slices with a break in the logs'
printf '{"status":"success","data":{"result":[%s,%s,%s]}}' "$(series '{"container":"lotro-prod-frontend-1"}' 59)" \
    "$(series '{"container":"lotro-prod-auth-api-1"}' 30)" "$(series '{"container":"lotro-prod-auth-api-2"}' 30)" > "$ANSWERS/presence.4.json"
printf '{"status":"success","data":{"result":[]}}' > "$ANSWERS/presence.5.json"
run_script "$DAY"
expect 'counts a slice with less than one line in two minutes, over all containers of an app' eval 'has_row log-gap tms-api 2 && has_row log-gap grafana 2 && has_row log-gap frontend 2 && has_row log-gap auth-api 1'

new_answers 'half of a slice on the day the clocks go back'
printf '{"status":"success","data":{"result":[%s,%s,%s,%s]}}' "$(series '{"container":"lotro-prod-frontend-1"}' 30)" "$(series '{"container":"lotro-prod-tms-api-1"}' 29)" \
    "$(series '{"container":"lotro-prod-auth-api-1"}' 125)" "$(series '{"container":"obs-grafana"}' 450)" > "$ANSWERS/presence.13.json"
NOW="$("$REAL_DATE" -u -d '2026-10-26 06:10' +%s)" run_script 2026-10-25
expect 'needs half the lines' eval 'has_row log-gap frontend 0 && has_row log-gap tms-api 1 && has_row log-gap auth-api 0'

new_answers 'a hole in the metrics'
both_boxes metric-gap 605 0
run_script "$DAY"
expect 'is counted in minutes for each server' eval 'has_row metric-gap lotro-prod 605 && has_row metric-gap lotro-staging 0'
expect 'which are the minutes of the day without the ones that have metrics' grep -qE '^metric-gap .* \| 1440 - 5 \* count_over_time\(max by \(box\) \(node_memory_MemAvailable_bytes\)\[86400s:5m\]\)$' "$ANSWERS/calls.log"

new_answers 'a day that is caught up late'
NOW="$("$REAL_DATE" -u -d '2026-12-25 23:00:00' +%s)" run_script "$DAY"
expect 'has the days until the disk is full while Prometheus has the whole week before it' has_row disk-days-left lotro-prod 999
NOW="$("$REAL_DATE" -u -d '2026-12-25 23:00:01' +%s)" run_script "$DAY"
expect 'and leaves them out after that' eval 'is_complete && has_no_group disk-days-left && has_row disk-free lotro-prod 26.9'

new_answers 'the oldest day after the clocks went back'
NOW="$("$REAL_DATE" -u -d '2026-11-07 22:10' +%s)" run_script 2026-10-25
expect 'is still taken at the last start of the day' is_complete

new_answers 'sources that wrote nothing all day'
answer presence "$(series '{"container":"lotro-prod-frontend-1"}' 250)"
answer auth.1 "$(series '{"id":"2623"}' 4)"
run_script "$DAY"
expect 'is complete' is_complete
expect 'every count from their logs is ?, also one that has a 0 or a number' test "$(grep $'\t?$' <<< "$OUTPUT" | sort)" = "$({
    for group in sign-in token-refused account-new mail-sent mail-retried mail-failed saves overwrites alert alert-mail-failed; do printf '%s\t-\t?\n' "$group"; done
    for group in requests-4xx requests-401-404 requests-5xx path-4xx path-401-404 path-5xx path-499 path-slow-3s path-slow-10s; do printf '%s\t%s\t?\n' "$group" tms-api "$group" auth-api; done
} | sort)"
expect 'and their gaps are counted' eval 'has_row log-gap tms-api 12 && has_row log-gap auth-api 12 && has_row log-gap grafana 12 && has_row log-gap frontend 0'

new_answers 'paths in capital letters'
printf '{"status":"success","data":{"result":[{"stream":{"container":"lotro-prod-frontend-1"},"values":[["1","404 1 /2001:DB8::1/capitals"],["2","404 1 /0190A1B2-C3D4-7E5F-8A9B-0C1D2E3F4A5B/capitals"]]}]}}' > "$ANSWERS/lines.1.json"
run_script "$DAY"
expect 'lose their addresses and ids too' eval 'has_row path-401-404 "frontend 404 /{ip}/capitals" 1 && has_row path-401-404 "frontend 404 /{id}/capitals" 1'

new_answers 'a label longer than a line of the message may be'
long="$(printf 'r%.0s' {1..300})"
answer auth.1 "$(series '{"id":"2396","step":"Refresh","reason":"'"$long"'"}' 2)"
answer alerts.1 "$(series '{"rule_uid":"lotro-'"$long"'"}' 60)"
run_script "$DAY"
expect 'is cut to 120 characters' eval 'has_row token-refused "Refresh: ${long:0:120}" 2 && has_row alert "lotro-${long:0:114}" 1'

new_answers 'a source with a few lines and a break in every slice'
answer presence "$(series '{"container":"lotro-prod-frontend-1"}' 250)" "$(series '{"container":"lotro-prod-tms-api-1"}' 10)" \
    "$(series '{"container":"lotro-prod-auth-api-1"}' 250)" "$(series '{"container":"obs-grafana"}' 900)"
printf '{"status":"success","data":{"result":[{"stream":{"container":"lotro-prod-tms-api-1"},"values":[["1","500 2 /a"]]}]}}' > "$ANSWERS/lines.2.json"
run_script "$DAY"
expect 'has no total, also when a part was counted' eval 'has_row requests-5xx tms-api "?" && ! has_row requests-5xx tms-api 1'

new_answers 'a source with one whole slice'
answer presence "$(series '{"container":"lotro-prod-frontend-1"}' 250)" "$(series '{"container":"lotro-prod-tms-api-1"}' 250)" "$(series '{"container":"lotro-prod-auth-api-1"}' 250)"
printf '{"status":"success","data":{"result":[%s]}}' "$(series '{"container":"obs-grafana"}' 60)" > "$ANSWERS/presence.7.json"
run_script "$DAY"
expect 'has counts that are only too low' eval 'has_row log-gap grafana 11 && has_row alert-mail-failed - 0 && has_no_group alert'

new_answers 'the website wrote nothing on a day of 25 hours'
answer presence "$(series '{"container":"lotro-prod-tms-api-1"}' 250)" "$(series '{"container":"lotro-prod-auth-api-1"}' 250)" "$(series '{"container":"obs-grafana"}' 900)"
NOW="$("$REAL_DATE" -u -d '2026-10-26 06:10' +%s)" run_script 2026-10-25
expect 'its errors and paths are ?, and nothing else is' test "$(grep $'\t?$' <<< "$OUTPUT" | sort)" = "$(for group in requests-4xx requests-401-404 requests-5xx path-4xx path-401-404 path-5xx path-499 path-slow-3s path-slow-10s; do printf '%s\tfrontend\t?\n' "$group"; done | sort)"

new_answers 'Prometheus answers with no series'
for name in services memory swap cpu metric-gap oom disk days-left backup-database; do answer "$name"; done
answer restarts "$(series '{"box":"lotro-staging","name":"obs-loki"}' 0)"
answer monitoring "$(series '{"box":"lotro-staging","name":"obs-loki"}' 71.6)"
answer memory "$(series '{"box":"lotro-staging"}' 1000)"
run_script "$DAY"
expect 'is complete' is_complete
expect 'gives ? for both classes that come from Prometheus' test "$(grep $'^requests-[0-9x-]*\tfrontend\t?$' <<< "$OUTPUT")" = $'requests-2xx\tfrontend\t?\nrequests-3xx\tfrontend\t?'
expect 'gives ? for a copy nobody knows about, and for the restarts of a silent server' eval 'has_row backup database "?" && has_row backup repository 1 && has_row restarts lotro-prod "?" && ! grep -q "^restarts.lotro-staging" <<< "$OUTPUT"'
expect 'gives ? for each app and each server' eval 'has_row requests-2xx frontend "?" && has_row requests-2xx tms-api "?" && has_row requests-2xx auth-api "?" && has_row memory-free-min lotro-prod "?" && has_row memory-free-min lotro-staging 1000 && has_row swap-out-peak lotro-prod "?" && has_row cpu-peak lotro-staging "?" && has_row metric-gap lotro-prod "?" && has_row oom-kills lotro-prod "?" && has_row disk-free lotro-prod "?" && has_row disk-days-left lotro-prod "?" && has_row monitoring-memory lotro-prod "?" && ! has_row monitoring-memory lotro-staging "?"'

new_answers 'the staging server sends nothing about its containers'
answer restarts "$(series '{"box":"lotro-prod","name":"lotro-prod-caddy-1"}' 0)"
answer monitoring "$(series '{"box":"lotro-prod","name":"obs-alloy"}' 81.93)"
run_script "$DAY"
expect 'gives ? for that server only' eval 'has_row restarts lotro-staging "?" && has_row monitoring-memory lotro-staging "?" && ! grep -qE "^(restarts|monitoring-memory).lotro-prod.[?]" <<< "$OUTPUT"'

for missing in curl jq awk; do
    new_answers "a server without $missing"
    mkdir -p "$ANSWERS/bin"
    for tool in bash mktemp cat cp rm jq awk; do ln -s "$(command -v "$tool")" "$ANSWERS/bin/$tool"; done
    cp "$BIN/date" "$BIN/curl" "$ANSWERS/bin/"
    rm "$ANSWERS/bin/$missing"
    STATUS=0
    OUTPUT="$(env ANSWERS="$ANSWERS" FAKE_NOW="$MORNING" SSH_ORIGINAL_COMMAND="$DAY" PATH="$ANSWERS/bin" "$(command -v bash)" "$SCRIPT" 2> "$ANSWERS/stderr")" || STATUS=$?
    ERRORS="$(cat "$ANSWERS/stderr")"
    expect 'says so, and asks nothing' eval '[ "$STATUS" -eq 1 ] && [ -z "$OUTPUT" ] && grep -qF "$missing is not installed" <<< "$ERRORS" && [ ! -s "$ANSWERS/calls.log" ]'
done

new_answers 'Prometheus does not answer'
: > "$ANSWERS/disk.fails"
run_script "$DAY"
expect 'prints nothing and exits 3' is_silent_failure 'cannot read prometheus'

new_answers 'Loki stops in the middle of the day'
printf '{"status":"error","error":"too many outstanding requests"}' > "$ANSWERS/auth.7.json"
run_script "$DAY"
expect 'prints nothing and exits 3' is_silent_failure 'cannot read loki'

new_answers 'Loki answers with something else'
printf '<html>' > "$ANSWERS/presence.json"
run_script "$DAY"
expect 'prints nothing and exits 3' is_silent_failure 'cannot read loki'

new_answers 'an answer of another shape'
printf '{"status":"success","data":{}}' > "$ANSWERS/disk.json"
run_script "$DAY"
expect 'prints nothing and exits 3' is_silent_failure 'unexpected shape'

new_answers 'started through bash -s'
STATUS=0
OUTPUT="$(PATH="$BIN:$PATH" FAKE_NOW="$MORNING" SSH_ORIGINAL_COMMAND="$DAY" LOKI_URL=http://loki.invalid PROMETHEUS_URL=http://prometheus.invalid \
    ANSWERS="$ANSWERS" bash -s < "$SCRIPT" 2> "$ANSWERS/stderr")" || STATUS=$?
ERRORS="$(cat "$ANSWERS/stderr")"
expect 'runs to the end and uses the given addresses' eval 'is_complete && has_row log-gap grafana 0 && ! grep -qv "http://\(loki\|prometheus\).invalid/" "$ANSWERS/calls.log"'

# ---- 6. The log lines it reads are the ones the apps write ----------------------------------------------

CASE='the log lines of the apps'
STATUS=0 OUTPUT='' ERRORS=''

# <id> <constant> <file>: the script means exactly these events.
EVENTS="2274 RegisterCompleted $AUTH_IDS
2282 ResendConfirmEmailFailed $AUTH_IDS
2332 EmailConsumerPoisonMessage $AUTH_IDS
2333 EmailConsumerTransientFailure $AUTH_IDS
2334 EmailConsumerUnexpectedError $AUTH_IDS
2339 EmailConsumerRetriesExhausted $AUTH_IDS
2342 EmailConsumerMessageIdUnusable $AUTH_IDS
2343 EmailConsumerUnknownMessageType $AUTH_IDS
2390 TokenGrantRefusedNoSubject $AUTH_IDS
2391 TokenGrantRefusedUserGone $AUTH_IDS
2392 TokenGrantRefusedDeletionScheduled $AUTH_IDS
2393 TokenGrantRefusedLockedOut $AUTH_IDS
2394 TokenGrantRefusedStaleSecurityStamp $AUTH_IDS
2395 TokenGrantRefusedTokenExpired $AUTH_IDS
2396 TokenGrantRefusedByOpenIddict $AUTH_IDS
2397 TokenGrantRefusalUserLookupFailed $AUTH_IDS
2398 TokenGrantRefusedRolesChanged $AUTH_IDS
2620 LoginUserNotFound $AUTH_IDS
2621 LoginAccountLockedOut $AUTH_IDS
2622 LoginWrongPassword $AUTH_IDS
2623 LoginSuccessful $AUTH_IDS
2624 LoginEmailNotConfirmed $AUTH_IDS
3104 EmailSent $MAIL_IDS
1800 TranslationOverwritten $TMS_IDS
1802 IdenticalRowsFilled $TMS_IDS
1805 TranslationSaved $TMS_IDS"

while read -r id constant file; do
    expect "$id is $constant" grep -qE "public const int $constant = $id;" "$file"
done <<< "$EVENTS"

# The ids in the two Loki filters, tried one by one, are the ids of the table above.
matched=''
while read -r filter; do
    for id in {1000..3999}; do
        if [[ "$id" =~ ^($filter)$ ]]; then matched+="$id"$'\n'; fi
    done
done < <(sed -n 's/.*"EventId":\\{"Id":(\([^)]*\)),.*/\1/p' "$SCRIPT")
OUTPUT="$matched"
expect 'the filters ask for these events and no others' test "$(sort -n <<< "${matched%$'\n'}")" = "$(cut -d' ' -f1 <<< "$EVENTS" | sort -n)"

LOG_TEXT="$SRC/TranslationSystem/LotroKoniecDev.TranslationSystem.API/Features/Translations/TranslationSaveBudgetLogText.cs"
OUTPUT=''
template_has() { grep -A 3 -- "const string $1 =" "$LOG_TEXT" | grep -cF -- "$2" > /dev/null; }
expect 'an overwrite, a fill and a save name the translator' eval 'template_has OverwrittenTemplate "{TranslatorId}" && template_has FilledTemplate "{TranslatorId}" && template_has SavedTemplate "{TranslatorId}"'
expect 'a fill names its rows' eval 'template_has FilledTemplate "{FilledCount}" && template_has FilledTemplate "{TranslationSaved}"'
REFUSALS="$REPO_ROOT/src/AuthSystem/LotroKoniecDev.AuthSystem.API/Features/Auth/OpenIddictTokenRefusals.cs"
expect 'an expired token names its step' grep -qF '"{Step} refused for user {UserId}: the {Token} has expired"' "$REFUSALS"
expect 'a refused token names its step and reason' grep -qF '"{Step} refused for user {UserId} by OpenIddict: {Reason}"' "$REFUSALS"
TOKENS="$SRC/AuthSystem/LotroKoniecDev.AuthSystem.API/Features/Auth"
for constant in NoSubject UserGone DeletionScheduled LockedOut StaleSecurityStamp RolesChanged; do
    expect "a refusal of the sign-in server names its step ($constant)" grep -qE "EventIds\.TokenGrantRefused$constant, .*Message = \"\{Step\} refused" "$TOKENS/TokenEndpoint.cs"
done
expect 'and so does a stored token that cannot be read' grep -qE 'EventIds\.TokenGrantRefusalUserLookupFailed, .*Message = "\{Step\} refused' "$REFUSALS"
for program in Frontend/LotroKoniecDev.Frontend TranslationSystem/LotroKoniecDev.TranslationSystem.API AuthSystem/LotroKoniecDev.AuthSystem.API; do
    expect "the request line of ${program##*/}" grep -qF '"HTTP {RequestMethod} {RequestPath}{RequestQuery} responded {StatusCode} in {Elapsed' "$SRC/$program/Program.cs"
done

printf '\n%d checks, %d failed\n' "$cases" "$failures"
[ "$failures" -eq 0 ]
