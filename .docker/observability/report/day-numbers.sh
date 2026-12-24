#!/usr/bin/env bash
# The numbers of one Polish calendar day for the daily report (ADR-0088), read from Prometheus and
# Loki and printed as "group<TAB>name<TAB>value" lines. The first line names the day, and so does the
# last one, `end`: ssh does not notice when the client cannot save what it gets.
#
# It runs on the backend box as the user `lotro-report`. The key of that user can start this file and
# nothing else, and the client sends the day as its command:
#
#   ssh -l lotro-report lotro-staging 2026-12-17
#
# scripts/watch/daily-report.sh on the maintainer's computer is that client. It compares the days, so
# this file knows no rule and never says whether a number is good.
#
# Exit codes, with nothing on stdout unless it is 0:
#   0  the day is complete
#   1  a program it needs is missing
#   2  refused: no day, a day that has not ended, or one older than the logs
#   3  Loki or Prometheus gave no usable answer
#
# Values: a number, `?` when nobody knows it (Prometheus has no series for it, or the log it is counted
# from had a break in every slice), and for `version` the time of the deploy or `-`. A count of 0 is left out,
# except where a 0 is worth seeing.
#
# Loki reads: slices of two hours at most, one query at a time. Loki has a small memory limit, and a
# query over a whole day takes it close to that limit (ADR-0051, amendment of 2026-09-09).
#
# All code is in functions, and `main` is the last line, so the file also runs through `bash -s`.
# No .ps1 twin: it runs only on the Linux server.

set -euo pipefail
# Before the day is checked: the client may send its own LC_* values, and they change what [0-9] means.
export LC_ALL=C

LOKI_URL="${LOKI_URL:-http://127.0.0.1:3100}"
PROMETHEUS_URL="${PROMETHEUS_URL:-http://127.0.0.1:9090}"

# Polish time as a rule and not as Europe/Warsaw: without the zone files `date` would silently use UTC.
POLISH_TIME='CET-1CEST,M3.5.0,M10.5.0/3'
SLICE_SECONDS=7200
# Loki's own limit for one answer. A slice that reaches it is cut, and the report says so.
LINE_LIMIT=5000
# How long Loki keeps a line (loki.yaml, retention_period), and one hour more: 13 days with the hour of
# the clock change in them are that much longer, and the computer still asks for the oldest one.
KEPT_SECONDS=$((14 * 86400 + 3600))
# Prometheus keeps 15 days. For a day older than this, the 7 days before its end are not all there.
TREND_SECONDS=$((8 * 86400))
# A healthy app writes a health check every 30 seconds, so fewer lines than one in two minutes are a
# break in the logs, also when some lines came before or after it.
LONGEST_SECONDS_PER_LINE=120

# How much of a path Loki sends back. A path can have 8,000 characters, and with thousands of those
# in one slice Loki gives no answer and reaches its memory limit.
PATH_LIMIT=200
# Loki refuses a whole count when one line is not valid JSON, so a query that parses lines drops such a
# line first.
ONLY_GOOD_LINES='| __error__=""'

# The app's three containers on the live site.
APPS='environment="production",project="lotrokoniecdev",container=~".+-(frontend|tms-api|auth-api)-.+"'
AUTH='environment="production",project="lotrokoniecdev",container=~".+-auth-api-.+"'
TMS='environment="production",project="lotrokoniecdev",container=~".+-tms-api-.+"'

# Shared by every jq call. `clean` keeps a name on one line and free of terminal codes: strangers choose
# the paths. `path` also takes out ids, so one page is one name, and IP addresses.
# shellcheck disable=SC2016 # jq code, not shell.
JQ_DEFINITIONS='
def clean: gsub("[^ -~]"; "?") | .[0:120];
def path:
  gsub("[^ -~]"; "?")
  | split("/")
  | map(if test("^([0-9]+|[0-9a-fA-F]{16,}|[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})$") then "{id}" else . end)
  | join("/")
  | gsub("(?<![0-9])[0-9]{1,3}([.][0-9]{1,3}){3}(?![0-9])"; "{ip}")
  | gsub("([0-9a-fA-F]{0,4}:){2,7}[0-9a-fA-F]{0,4}"; "{ip}")
  | .[0:120];
def app: capture("-(?<app>frontend|tms-api|auth-api)-").app;
def count: .value[1] | tonumber | round;
def unseen_boxes: [.data.result[].metric.box] as $seen | ("lotro-prod", "lotro-staging") | select(. as $box | $seen | index($box) | not);
def row: map(tostring) | join("\t");
'

day=''
day_start=0
day_end=0
day_seconds=0
now=0
work=''

refuse() {
    printf 'day-numbers.sh: %s\n' "$*" >&2
    exit 2
}

check_tools() {
    local tool
    for tool in curl jq awk; do
        if ! command -v "$tool" > /dev/null; then
            printf 'day-numbers.sh: %s is not installed on this server\n' "$tool" >&2
            exit 1
        fi
    done
}

# The one value a caller controls. Everything else in the queries below is fixed text.
read_day() {
    local asked="$1" next_day

    [[ "$asked" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || refuse 'give one day as YYYY-MM-DD'
    next_day="$(date -u -d "$asked + 1 day" +%F 2> /dev/null)" || refuse "$asked is not a day"

    day="$asked"
    day_start="$(TZ="$POLISH_TIME" date -d "$day 00:00" +%s)"
    day_end="$(TZ="$POLISH_TIME" date -d "$next_day 00:00" +%s)"
    day_seconds=$((day_end - day_start))

    now="$(date +%s)"
    [ "$day_end" -le "$now" ] || refuse "$day has not ended yet"
    [ "$day_start" -ge $((now - KEPT_SECONDS)) ] || refuse "$day is older than the 14 days of logs"
}

# ask <loki|prometheus> <url> <name=value>...  The answer goes to $work/answer.json.
ask() {
    local source="$1" url="$2" parameter
    local arguments=()
    shift 2

    for parameter in "$@"; do
        arguments+=(--data-urlencode "$parameter")
    done

    if ! curl --fail --silent --get --max-time 60 --retry 2 --retry-delay 10 --retry-connrefused \
        --output "$work/answer.json" "${arguments[@]}" "$url" < /dev/null \
        || ! jq -e '.status == "success"' "$work/answer.json" > /dev/null 2>&1; then
        printf 'day-numbers.sh: cannot read %s\n' "$source" >&2
        exit 3
    fi
}

# rows <jq filter>: turns the last answer into lines of the report.
rows() {
    if ! jq -r "$JQ_DEFINITIONS $1" "$work/answer.json" >> "$work/rows"; then
        printf 'day-numbers.sh: an answer had an unexpected shape\n' >&2
        exit 3
    fi
}

print_row() { printf '%s\t%s\t%s\n' "$1" "$2" "$3" >> "$work/rows"; }

ask_prometheus() { ask prometheus "$PROMETHEUS_URL/api/v1/query" "query=$1" "time=$day_end"; }

# box_rows <group> <query>: one line per server, `?` for a server that sent nothing.
box_rows() {
    ask_prometheus "$2"
    # shellcheck disable=SC2016 # jq code, not shell.
    rows '(.data.result | map({key: .metric.box, value: (.value[1] | tonumber * 10 | round / 10)}) | from_entries) as $values
        | ("lotro-prod", "lotro-staging") as $box
        | ["'"$1"'", $box, ($values[$box] // "?")] | row'
}

read_answers() {
    local requests='http_server_request_duration_seconds_count{service_namespace="lotrokoniecdev",deployment_environment="production"'
    # shellcheck disable=SC2016 # jq code, not shell.
    local service='{"LotroKoniecDev.Frontend": "frontend", "LotroKoniecDev.TranslationSystem.API": "tms-api", "LotroKoniecDev.AuthSystem.API": "auth-api"} as $apps'

    # Only the good answers and the redirects. increase() does not count the first value of a new series,
    # and every path with a new error is one, so the errors are counted from the logs. Without the health
    # checks: they are most of the 2xx answers and would hide a real change.
    ask_prometheus "sum by (service_name, http_response_status_code) (increase($requests,http_route!~\"/health/.*\"}[${day_seconds}s]))"
    # shellcheck disable=SC2016 # jq code, not shell.
    rows "$service"' | .data.result[]
        | $apps[.metric.service_name] as $app
        | (.metric.http_response_status_code // "") as $code
        | select($app and ($code | test("^[23][0-9]{2}$")) and count > 0)
        | ["requests-" + $code[0:1] + "xx", $app, count] | row'

    # With the health checks: an app that sent nothing at all is a gap, a quiet one is not.
    ask_prometheus "sum by (service_name) (increase($requests}[${day_seconds}s]))"
    # shellcheck disable=SC2016 # jq code, not shell.
    rows "$service"' | [.data.result[].metric.service_name] as $seen
        | $apps | to_entries[] | select(.key as $name | $seen | index($name) | not)
        | ("2xx", "3xx") as $class | ["requests-" + $class, .value, "?"] | row'
}

read_servers() {
    local window="${day_seconds}s"

    box_rows memory-free-min "min by (box) (min_over_time(node_memory_MemAvailable_bytes[$window])) / 1048576"
    box_rows swap-out-peak "max by (box) (max_over_time(rate(node_vmstat_pswpout[5m])[$window:1m]))"
    # Minutes without metrics. The other numbers of the server come from what is left of the day.
    box_rows metric-gap "$((day_seconds / 60)) - 5 * count_over_time(max by (box) (node_memory_MemAvailable_bytes)[$window:5m])"
    box_rows cpu-peak "100 * max by (box) (max_over_time((1 - avg by (box) (rate(node_cpu_seconds_total{mode=\"idle\"}[10m])))[$window:5m]))"
    box_rows oom-kills "round(sum by (box) (increase(node_vmstat_oom_kill[$window])))"
    box_rows disk-free 'max by (box) (node_filesystem_avail_bytes{mountpoint="/"}) / 1073741824'
    # 999 = the disk is not filling.
    [ $((now - day_end)) -gt "$TREND_SECONDS" ] || box_rows disk-days-left 'clamp_max(max by (box) (node_filesystem_avail_bytes{mountpoint="/"}) / clamp_min(-max by (box) (deriv(node_filesystem_avail_bytes{mountpoint="/"}[7d])), 1) / 86400, 999)'

    # resets() and not the start time: the start time does not move when a container restarts in place.
    ask_prometheus "max by (box, name) (resets(container_cpu_usage_seconds_total{project=~\"lotrokoniecdev|observability\",name!=\"\"}[$window]))"
    rows '(.data.result[] | select(count > 0) | ["restarts", (.metric.box | clean) + " " + (.metric.name | clean), count] | row),
        (unseen_boxes | ["restarts", ., "?"] | row)'

    # Without the file cache, which the kernel takes back when it needs it. The resident set alone would
    # miss memory that the kernel holds for the container (ADR-0088).
    ask_prometheus "max by (box, name) (max_over_time((100 * (container_memory_usage_bytes{project=\"observability\"} - container_memory_total_active_file_bytes - container_memory_total_inactive_file_bytes) / (container_spec_memory_limit_bytes > 0))[$window:1m]))"
    rows '(.data.result[] | ["monitoring-memory", (.metric.box | clean) + " " + (.metric.name | clean), (.value[1] | tonumber * 10 | round / 10)] | row),
        (unseen_boxes | ["monitoring-memory", ., "?"] | row)'
}

# backup_row <name> <metric>: 1 when a good copy arrived on that day, 0 when the last one is older.
backup_row() {
    ask_prometheus "max by (box) (max_over_time($2{box=\"lotro-prod\"}[${day_seconds}s])) >= bool $day_start"
    rows '["backup", "'"$1"'", (if .data.result == [] then "?" elif any(.data.result[]; .value[1] == "1") then 1 else 0 end)] | row'
}

read_versions() {
    # shellcheck disable=SC2016 # jq code, not shell.
    local created='(.value[1] | tonumber | floor)'

    ask_prometheus "max by (name, image) (max_over_time(container_start_time_seconds{box=\"lotro-prod\",name=~\"lotro-.+-(frontend|tms-api|auth-api)-.+\"}[${day_seconds}s]))"
    rows '.data.result[] | ["version", (.metric.name | app) + " " + (.metric.image | split(":") | last | clean), '"$created"'] | row'

    # The creation time becomes the time of the deploy when it is on that day.
    local group name value
    while IFS=$'\t' read -r group name value; do
        if [ "$group" = version ]; then
            if [ "$value" -ge "$day_start" ] && [ "$value" -lt "$day_end" ]; then
                value="$(TZ="$POLISH_TIME" date -d "@$value" +%H:%M)"
            else
                value='-'
            fi
        fi
        printf '%s\t%s\t%s\n' "$group" "$name" "$value"
    done < "$work/rows" > "$work/rows.new"
    mv "$work/rows.new" "$work/rows"
}

ask_loki() { ask loki "$LOKI_URL/loki/api/v1/query" "query=$1" "time=$2"; }

read_log_slice() {
    local from="$1" to="$2"
    local window="$((to - from))s"

    # Too few lines are a break in the logs, never a quiet site: the health checks alone write hundreds of
    # lines in two hours. Without this, a break would read as a day with no errors.
    ask_loki "sum by (container) (count_over_time({$APPS}[$window])) or sum by (container) (count_over_time({container=\"obs-grafana\"}[$window]))" "$to"
    # shellcheck disable=SC2016 # jq code, not shell.
    rows '(reduce .data.result[] as $one ({}; .[$one.metric.container | if . == "obs-grafana" then "grafana" else app end] += ($one | count))) as $lines
        | ("frontend", "tms-api", "auth-api", "grafana") | select(($lines[.] // 0) * '"$LONGEST_SECONDS_PER_LINE < $((to - from))"')
        | ["log-gap", ., 1] | row'

    # The lines and not a count by path: scanners ask for more different paths than one count may return.
    # shellcheck disable=SC2016 # LogQL code, not shell.
    ask loki "$LOKI_URL/loki/api/v1/query_range" \
        "query={$APPS}"' |= `"@mt":"HTTP {RequestMethod}` | json code="StatusCode", ms="Elapsed", path="RequestPath" '"$ONLY_GOOD_LINES"' | code >= 400 or ms > 3000 | line_format `{{.code}} {{.ms}} {{.path | trunc '"$PATH_LIMIT"'}}` | keep container' \
        "start=${from}000000000" "end=${to}000000000" "limit=$LINE_LIMIT" direction=forward
    # shellcheck disable=SC2016 # jq code, not shell.
    rows '.data.result[]
        | (.stream.container | app) as $app
        | .values[][1] | split(" ")
        | .[0] as $code | (.[1] | tonumber? // 0) as $ms | (.[2:] | join(" ") | path) as $path
        | (if $code == "499" then ["path-499", $app + " " + $path]
           elif $code == "401" or $code == "404" then ["path-401-404", $app + " " + $code + " " + $path]
           elif $code >= "500" then ["path-5xx", $app + " " + $code + " " + $path]
           elif $code >= "400" then ["path-4xx", $app + " " + $code + " " + $path]
           else empty end),
          (if $code == "401" or $code == "404" then ["requests-401-404", $app]
           elif $code >= "500" then ["requests-5xx", $app]
           elif $code >= "400" and $code != "499" then ["requests-4xx", $app]
           else empty end),
          (select($ms > 3000) | ["path-slow-3s", $app + " " + $path]),
          (select($ms > 10000) | ["path-slow-10s", $app + " " + $path])
        | . + [1] | row'
    rows 'select(([.data.result[].values | length] | add // 0) >= '"$LINE_LIMIT"') | ["request-lines-cut", "-", 1] | row'

    # 2339, 2282, 2332, 2342 and 2343 are the ways a mail is given up: it waits in the dead-letter queue,
    # and a failed resend (2282) is gone. 2333 and 2334 are tries that failed; the broker repeats them
    # until 2339. 3100, one attempt inside a try, is in neither.
    # shellcheck disable=SC2016 # LogQL code, not shell.
    ask_loki "sum by (id, step, reason) (count_over_time({$AUTH}"' |~ `"EventId":\{"Id":(2274|2282|233[2-49]|234[23]|239[0-8]|262[0-4]|3104),` | json id="EventId.Id", step="Step", reason="Reason" '"$ONLY_GOOD_LINES [$window]))" "$to"
    # shellcheck disable=SC2016 # jq code, not shell.
    rows '{"2623": ["sign-in", "success"], "2622": ["sign-in", "wrong-password"], "2620": ["sign-in", "unknown-address"],
           "2624": ["sign-in", "unconfirmed"], "2621": ["sign-in", "locked-out"], "2274": ["account-new", "-"],
           "3104": ["mail-sent", "-"], "2333": ["mail-retried", "-"], "2334": ["mail-retried", "-"],
           "2339": ["mail-failed", "-"], "2282": ["mail-failed", "-"], "2332": ["mail-failed", "-"],
           "2342": ["mail-failed", "-"], "2343": ["mail-failed", "-"]} as $events
        | {"2390": "no user id", "2391": "the account is gone", "2392": "account deletion is scheduled", "2393": "the account is locked",
           "2394": "old security stamp", "2395": "expired", "2397": "the stored token cannot be read", "2398": "the roles changed"} as $refusals
        | .data.result[]
        | (.metric.step // "" | clean) as $step
        | (if $refusals[.metric.id] then ["token-refused", $step + ": " + $refusals[.metric.id]]
           elif .metric.id == "2396" then ["token-refused", $step + ": " + (.metric.reason // "" | clean)]
           else $events[.metric.id] end) + [count] | row'

    # A fill saves FilledCount rows, and its own row when TranslationSaved is true.
    # shellcheck disable=SC2016 # LogQL code, not shell.
    ask_loki "sum by (id, translator, filled, own) (count_over_time({$TMS}"' |~ `"EventId":\{"Id":(1800|1802|1805),` | json id="EventId.Id", translator="TranslatorId", filled="FilledCount", own="TranslationSaved" '"$ONLY_GOOD_LINES [$window]))" "$to"
    # shellcheck disable=SC2016 # jq code, not shell.
    rows '.data.result[]
        | (.metric.translator // "-" | clean) as $translator
        | (if .metric.id == "1800" then ["overwrites", $translator, count]
           elif .metric.id == "1805" then ["saves", $translator, count]
           else ["saves", $translator, count * ((.metric.filled | tonumber) + (if .metric.own == "true" then 1 else 0 end))] end)
        | row'

    # Grafana writes these two lines itself, so no login is needed. With `msg=` in front, a logged query
    # that holds the same words does not match. Only our own rules are kept.
    # shellcheck disable=SC2016 # LogQL code, not shell.
    ask_loki 'sum by (rule_uid) (count_over_time({container="obs-grafana"} |= `msg="Sending alerts to local notifier"` | logfmt rule_uid '"$ONLY_GOOD_LINES [$window]))" "$to"
    rows '.data.result[] | (.metric.rule_uid // "") | select(test("^(lotro|fleet)-")) | ["alert", clean, 1] | row'
    # shellcheck disable=SC2016 # LogQL code, not shell.
    ask_loki 'sum(count_over_time({container="obs-grafana"} |= `msg="Notify for alerts failed"` '"[$window]))" "$to"
    rows '.data.result[] | ["alert-mail-failed", "-", count] | row'
}

# mark_unknown <source>: `?` for every count that comes from the log of a source.
mark_unknown() {
    local group
    case "$1" in
        auth-api) for group in sign-in token-refused account-new mail-sent mail-retried mail-failed; do print_row "$group" - '?'; done ;;
        tms-api) for group in saves overwrites; do print_row "$group" - '?'; done ;;
        grafana) for group in alert alert-mail-failed; do print_row "$group" - '?'; done ;;
    esac
    [ "$1" != grafana ] || return 0
    for group in requests-4xx requests-401-404 requests-5xx path-4xx path-401-404 path-5xx path-499 path-slow-3s path-slow-10s; do
        print_row "$group" "$1" '?'
    done
}

read_logs() {
    local from="$day_start" to name slices=0

    for name in frontend tms-api auth-api grafana; do
        print_row log-gap "$name" 0
    done
    print_row request-lines-cut - 0
    print_row alert-mail-failed - 0

    while [ "$from" -lt "$day_end" ]; do
        to=$((from + SLICE_SECONDS))
        [ "$to" -le "$day_end" ] || to="$day_end"
        read_log_slice "$from" "$to"
        from="$to"
        slices=$((slices + 1))
        sleep 1
    done

    # A source with a break in every slice: its counts are unknown, not 0.
    for name in frontend tms-api auth-api grafana; do
        if [ "$(grep -c "^log-gap"$'\t'"$name"$'\t'"1$" "$work/rows")" -eq "$slices" ]; then mark_unknown "$name"; fi
    done
}

# Adds up the lines that several slices gave for the same name. A `?` replaces what was counted before it.
add_up() {
    awk -F '\t' '
        {
            key = $1 FS $2
            if (!(key in value)) { order[++count] = key; value[key] = $3 }
            else if ($3 == "?") value[key] = "?"
            else value[key] += $3
        }
        END { for (i = 1; i <= count; i++) printf "%s\t%s\n", order[i], value[order[i]] }
    ' "$work/rows"
}

main() {
    read_day "${SSH_ORIGINAL_COMMAND:-}"
    check_tools

    work="$(mktemp -d)"
    trap 'rm -rf "$work"' EXIT

    print_row day - "$day"
    read_versions
    read_answers
    read_servers
    backup_row database lotro_backup_last_success_timestamp_seconds
    backup_row repository lotro_repo_backup_last_success_timestamp_seconds
    read_logs
    print_row end - "$day"

    add_up
}

main "$@"
