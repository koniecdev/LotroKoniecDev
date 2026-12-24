#!/usr/bin/env bash
# The daily report (ADR-0088): fetches yesterday's numbers from the staging server, compares them with
# the 7 days before, writes a report file, and sends one Discord message when a number is off. It runs
# on the maintainer's computer, on Linux and in Git Bash on Windows, and uses no AI.
#
#   daily-report.sh install   once per computer system, and again after each change to this file or to
#                             daily-report.conf: the program, the timer, a first message to the phone
#   daily-report.sh run       what the timer starts, every hour from 07:10
#
# `install` copies this file and the rules out of the repo, and the timer runs the copy. A checkout can
# stand on any branch, on an old one without this file or on the branch of a stranger, and nothing from
# there may run every hour (ADR-0088).
#
# A run with nothing to do ends at once, so the hourly start is also the retry after a failure. Days
# missed while the computer was off are written by the next run, up to 13 of them: the logs on the
# server go back 14 days. To start a run by hand, start the timer's service or task and not this file,
# so that two runs never overlap (runbook, "The daily report").
#
# Files, all outside the repo. The reports hold account ids, so they never go anywhere public:
#   ~/lotro-daily-report/reports/<day>.md     the reports, kept 14 days
#   ~/lotro-daily-report/days/<day>.tsv       the numbers of a day, kept for the comparison
#   ~/lotro-daily-report/outbox/<day>.txt     what is off, until the message about it is sent
#   ~/lotro-daily-report/last-run.log         what the last runs did
#   ~/lotro-daily-report/program/             the installed copy of this file and of the rules
#   ~/.config/lotro-daily-report/webhook.env  DISCORD_WEBHOOK_URL=..., a secret
#   ~/.ssh/lotro-daily-report                 the key, which can only ask the server for a day
#
# The rules are in daily-report.conf next to this file, for the installed copy too.
#
# Exit codes: 0 = done, 1 = something failed and the next run tries again, 2 = wrong use or setup.
#
# All code is in functions, and `main` is the last line, so an install during a run does not change the
# code of that run (the rules are read again for each report). bash and plain awk only: Git Bash has no jq.

set -euo pipefail
export LC_ALL=C
umask 077

SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
TASK_NAME=lotro-daily-report

REPORT_HOME="${LOTRO_REPORT_HOME:-$HOME/lotro-daily-report}"
PROGRAM_DIR="$REPORT_HOME/program"
PROGRAM_FILE="$PROGRAM_DIR/daily-report.sh"
CONFIG_FILE="${LOTRO_REPORT_CONFIG:-$SCRIPT_DIR/daily-report.conf}"
WEBHOOK_FILE="${LOTRO_REPORT_WEBHOOK_FILE:-$HOME/.config/lotro-daily-report/webhook.env}"
KEY_FILE="$HOME/.ssh/lotro-daily-report"
LOG_FILE="$REPORT_HOME/last-run.log"

SERVER=lotro-staging
SERVER_USER=lotro-report

# Polish time as a rule and not as Europe/Warsaw: Git Bash may have no zone files, and `date` would
# then silently use UTC.
POLISH_TIME='CET-1CEST,M3.5.0,M10.5.0/3'
BASELINE_DAYS=7
# Fewer days than this say too little about a usual day.
SMALLEST_BASELINE=3
# The oldest day the server still has completely, and how long the files stay here.
OLDEST_DAY_BACK=13
KEEP_DAYS=14
# Between two reads, so that the log store on the server can free its memory first.
PAUSE_SECONDS=60
# Discord takes 2,000 characters.
MESSAGE_LIMIT=1900

today=''
reads=0
tried=''
server_down=0
# Why the last read failed, and which report this run could not write and why. All are fixed texts.
read_error=''
failure=''
failed_day=''

# ---- Small helpers ---------------------------------------------------------------------------------

# Always into the file: the hidden console of the Windows task has no usable stdout. A log that cannot be
# written never stops a run.
say() {
    { printf '%s\n' "$*" >> "$LOG_FILE"; } 2> /dev/null || true
    printf '%s\n' "$*" 2> /dev/null || true
}

usage_error() {
    printf 'daily-report.sh: %s\n' "$*" >&2
    exit 2
}

# days_before <day> <n>
days_before() {
    local seconds
    seconds="$(date -u -d "$1 00:00" +%s)"
    date -u -d "@$((seconds - $2 * 86400))" +%F
}

open_report_home() {
    mkdir -p "$REPORT_HOME/reports" "$REPORT_HOME/days" "$REPORT_HOME/outbox"
    # What a stopped run left behind. A file that another program holds never stops this run.
    rm -f "$REPORT_HOME"/*.part "$REPORT_HOME"/*/*.part || true
    if [ -f "$LOG_FILE" ] && tail -n 500 "$LOG_FILE" > "$LOG_FILE.part"; then mv "$LOG_FILE.part" "$LOG_FILE" || true; fi
}

# Names the first line of the config that is not a rule, or says nothing.
config_error() {
    if [ ! -f "$CONFIG_FILE" ] || [ ! -r "$CONFIG_FILE" ]; then
        printf 'daily-report.conf cannot be read'
        return
    fi
    awk '
        function is_number(text) { return text ~ /^[0-9]+([.][0-9]+)?$/ }
        { sub(/\r$/, ""); sub(/#.*/, "") }
        NF == 0 { next }
        {
            rules++
            good = ($2 == "off" && NF == 2) ||
                (($2 == "above" || $2 == "below") && NF == 3 && is_number($3)) ||
                ($2 == "jump" && NF == 4 && is_number($3) && is_number($4))
            if (!good || $1 in seen) { printf "daily-report.conf has a bad line %d", FNR; bad = 1; exit }
            seen[$1] = 1
        }
        END { if (!bad && !rules) printf "daily-report.conf holds no rule" }
    ' "$CONFIG_FILE"
}

# ---- The phone message -----------------------------------------------------------------------------

webhook_url() {
    [ -r "$WEBHOOK_FILE" ] || return 1
    local url
    url="$(sed -n 's/^DISCORD_WEBHOOK_URL=//p' "$WEBHOOK_FILE" | sed -e 's/\r$//' -e 's/^"\(.*\)"$/\1/' -e "s/^'\(.*\)'\$/\1/")"
    [[ "$url" =~ ^https://[A-Za-z0-9./_-]+$ ]] || return 1
    printf '%s' "$url"
}

# send_message <text>. The address and the text go to curl on stdin, so the address, which is a secret,
# is in no argument list and in no log. The text holds nothing that JSON or curl would read as code:
# every caller sends fixed text or lines that `compare` cleaned. Lines go as a code block, in which
# Discord makes no link and no invite card out of a path that a stranger chose.
send_message() {
    local url text="$1"
    if ! url="$(webhook_url)"; then
        say 'The webhook file is missing or holds no address.'
        return 1
    fi
    printf 'url = "%s"\nheader = "Content-Type: application/json"\ndata = "{\\"content\\":\\"%s\\"}"\n' \
        "$url" "${text//$'\n'/\\\\n}" \
        | curl --config - --fail --silent --show-error --max-time 20 --output /dev/null
}

# Everything in the outbox as one message, the worst of all days first. It stays there until a run gets
# it through.
send_outbox() {
    local files=() file text
    for file in "$REPORT_HOME"/outbox/*.txt; do
        if [ -f "$file" ]; then files+=("$file"); fi
    done
    [ "${#files[@]}" -gt 0 ] || return 0

    # The room that stays free is for the last line, which can name 14 days.
    if ! text="$(sort -s -t $'\t' -k1,1nr "${files[@]}" | cut -f2- | awk -v room=$((MESSAGE_LIMIT - 250)) '
        BEGIN { text = "LOTRO daily report: something is off.\n```" }
        !cut && length(text) + 1 + length($0) <= room { text = text "\n" $0; next }
        { cut++; day = substr($0, 1, 10) }
        !(day in named) { named[day] = 1; days = days (days == "" ? "" : ", ") day }
        END { print text "\n```" (cut ? "\nand " cut " more in the reports of " days : "") }
    ')"; then
        say 'The message about what is off could not be put together. The next run tries again.'
        return 1
    fi

    if ! send_message "$text"; then
        say 'The message about what is off could not be sent. The next run tries again.'
        return 1
    fi
    rm -f "${files[@]}"
    say 'Sent a message about what is off.'
}

# One message a day when a report could not be made. A failed one is not kept: the next run has a new one.
send_failure_notice() {
    local notice_file="$REPORT_HOME/last-failure-notice"
    [ -n "$failure" ] || return 0
    [ "$(cat "$notice_file" 2> /dev/null || true)" != "$today" ] || return 0
    if send_message "LOTRO daily report: no report${failed_day:+ of $failed_day} yet, because $failure. It tries again every hour."; then
        printf '%s\n' "$today" > "$notice_file"
    fi
}

# ---- Reading a day ---------------------------------------------------------------------------------

# A connection that fails is tried once more after a pause: right after the computer starts, the network
# may not be up yet.
ask_server() {
    local day="$1" target="$2" status try
    for try in 1 2; do
        status=0
        ssh -n -o BatchMode=yes -o ConnectTimeout=20 -o ServerAliveInterval=30 -o IdentitiesOnly=yes \
            -i "$KEY_FILE" -l "$SERVER_USER" "$SERVER" "$day" > "$target" || status=$?
        if [ "$status" -ne 255 ] || [ "$try" -eq 2 ]; then break; fi
        sleep "$PAUSE_SECONDS"
    done
    return "$status"
}

# The last line proves that all of it was saved: ssh ends with 0 on a full disk too. Only a number, `?`,
# `-` or a time may be a value, so no other text of the server can reach the phone as one.
is_day_file() {
    awk -F '\t' -v day="$2" '
        NR == 1 && $0 != "day\t-\t" day { bad = 1 }
        NF != 3 || $1 == "" || $2 == "" || $3 == "" { bad = 1 }
        $1 != "day" && $1 != "end" && $3 !~ /^([0-9]+([.][0-9]+)?|[?]|-|[0-9][0-9]:[0-9][0-9])$/ { bad = 1 }
        { last = $0 }
        END { exit bad || NR < 3 || last != "end\t-\t" day }
    ' "$1"
}

# fetch_day <day>: leaves days/<day>.tsv, or sets read_error and returns 1. It asks for a day once in a
# run. The text of ssh can hold an IP address, so it goes to the log only and never into read_error,
# which can go to the phone.
fetch_day() {
    local day="$1" status=0
    local file="$REPORT_HOME/days/$day.tsv"
    [ ! -f "$file" ] || return 0
    [[ "$tried" != *" $day "* ]] || return 1
    tried+=" $day "

    if ! true > "$file.part"; then
        read_error='this computer could not save the numbers'
        say "Could not read $day: $read_error."
        return 1
    fi
    if [ "$reads" -gt 0 ]; then sleep "$PAUSE_SECONDS"; fi
    reads=$((reads + 1))
    ask_server "$day" "$file.part" || status=$?
    if [ "$status" -eq 0 ] && is_day_file "$file.part" "$day" && mv "$file.part" "$file"; then return 0; fi

    rm -f "$file.part"
    case "$status" in
        0) read_error='the numbers of the staging server did not arrive whole, or this computer could not save them' ;;
        3) read_error='the monitoring on the staging server gave no usable answer' ;;
        255)
            read_error='there was no connection to the staging server'
            server_down=1
            ;;
        *) read_error="the report command on the staging server failed with exit code $status" ;;
    esac
    say "Could not read $day: $read_error."
    return 1
}

# ---- The report ------------------------------------------------------------------------------------

# compare <day> <report file> <phone file> <baseline file>...
# Writes the report, and the lines for the phone as "<rank>\t<text>", the highest rank being the worst.
compare() {
    local day="$1" report="$2" phone="$3"
    shift 3
    : > "$phone" || return 1
    awk -F '\t' -v day="$day" -v phone="$phone" -v days="$#" -v smallest="$SMALLEST_BASELINE" \
        -v wanted="$BASELINE_DAYS" '
        function is_number(text) { return text ~ /^[0-9]+([.][0-9]+)?$/ }
        function short(number,    text) { text = sprintf("%.1f", number); sub(/[.]0$/, "", text); return text }
        function title_of(group) { return group in title ? title[group] : group }
        # As code: strangers choose the paths, and a viewer would load their pictures and links.
        function code(text) { gsub(/`/, "\047", text); return text == "-" ? text : "`" text "`" }
        function cell(text) { gsub(/[|]/, "\\|", text); return code(text) }

        # A gauge has no value on a day that did not send it. A count that was not sent was 0.
        function is_gauge(group) { return group ~ /^(memory-free-min|swap-out-peak|cpu-peak|disk-free|disk-days-left|monitoring-memory)$/ }
        function is_path(group) { return group ~ /^path-/ }
        function first_word(name) { sub(/ .*/, "", name); return name }
        # The log that a count comes from, or nothing for a number of Prometheus.
        function source_of(group, name) {
            if (group ~ /^(sign-in|token-refused|account-new|mail-)/) return "auth-api"
            if (group == "saves" || group == "overwrites") return "tms-api"
            if (group ~ /^alert/) return "grafana"
            return group ~ /^(path-|requests-(401|4xx|5xx))/ ? first_word(name) : ""
        }
        # An earlier day says nothing about a number that it did not know: its log had a gap, or the server
        # sent `?`. Its other numbers still count.
        function knows(earlier, group, name) {
            return !((earlier, source_of(group, name)) in log_gap) && !((earlier, group, "-") in unknown) \
                && !((earlier, group, first_word(name)) in unknown)
        }
        function days_with(group, name,    earlier, count) {
            for (earlier = 1; earlier <= days; earlier++) count += knows(earlier, group, name)
            return count
        }
        function is_unread(group, name) { return (group, name) in value && value[group, name] == "?" }
        # The server leaves out a count of 0, so a name of the earlier days still has a value today. Not when
        # the server sent `?` for the whole group, or for the app or server that the name starts with.
        function is_missing(group, name) {
            if ((group, name) in value) return 0
            return is_gauge(group) || group == "version" || is_unread(group, "-") || is_unread(group, first_word(name))
        }
        function today_of(group, name) { return (group, name) in value ? value[group, name] : 0 }
        function has_usual(group, name) {
            if (group == "version" || days < smallest) return 0
            return is_gauge(group) ? (group, name) in sent : days_with(group, name) >= smallest
        }
        function usual(group, name) { return sum[group, name] / (is_gauge(group) ? sent[group, name] : days_with(group, name)) }

        function add_group(group, text) {
            if (group in rule) return
            rule[group] = text
            groups[++group_count] = group
        }
        function add_name(group, name) {
            add_group(group, "no rule")
            if ((group, name) in listed) return
            listed[group, name] = 1
            names[group, ++name_count[group]] = name
        }

        # What is wrong with a number, or nothing. `rank` puts a number with no data first, then a crossed
        # line, then the jumps by their size.
        function problem(group, name, number,    parts, mean) {
            rank = 2e15
            if (number == "?") return "no data"
            rank = 1e15
            split(rule[group], parts, " ")
            if (parts[1] == "above" && number + 0 > parts[2] + 0) return number ", more than " parts[2]
            if (parts[1] == "below" && number + 0 < parts[2] + 0) return number ", less than " parts[2]
            if (parts[1] != "jump" || !has_usual(group, name)) return ""
            mean = usual(group, name)
            if (number + 0 <= parts[2] * mean || number - mean < parts[3] + 0) return ""
            rank = number - mean
            return number ", usually " short(mean)
        }
        function sentence(group, name, text) { return title_of(group) (name == "-" ? "" : ", " name) ": " text }

        # The message leaves this computer and the report does not. So the phone gets no account id,
        # whatever the config says, and no character that could start a link, a mention or JSON.
        function for_phone(group, name, text) {
            if (group == "saves" || group == "overwrites") name = "a translator"
            name = title_of(group) (name == "-" ? "" : ", " name)
            gsub(/:/, ",", name)
            text = day ": " name ": " text
            gsub(/[^A-Za-z0-9 .\/_{}:,()%+-]/, "?", text)
            return text
        }
        function to_phone(rank, text) { printf "%.1f\t%s\n", rank, text > phone }

        function print_row(group, name, number,    known) {
            known = has_usual(group, name) && (number != "?" || (group, name) in sent)
            printf "| %s | %s | %s |\n", cell(name), number, known ? short(usual(group, name)) : "-"
        }
        function print_paths(group,    i, best, printed) {
            for (printed = 0; printed < 10; printed++) {
                best = 0
                for (i = 1; i <= name_count[group]; i++)
                    if ((group, names[group, i]) in value && !((group, i) in done) \
                        && (!best || value[group, names[group, i]] + 0 > value[group, names[group, best]] + 0)) best = i
                if (!best) return
                done[group, best] = 1
                print_row(group, names[group, best], value[group, names[group, best]])
            }
            if (here[group] > printed) printf "\n%d more.\n", here[group] - printed
        }
        function print_group(group,    i, name, rows) {
            printf "\n## %s\n\nRule: %s\n\n", title_of(group), rule[group]
            for (i = 1; i <= name_count[group]; i++) {
                name = names[group, i]
                if ((group, name) in value) { here[group]++; rows++ }
                else if (!is_path(group) && !is_missing(group, name)) rows++
            }
            if (!rows) { print "Nothing."; return }
            print "| What | This day | Usual |"
            print "|---|---|---|"
            if (is_path(group)) { print_paths(group); return }
            for (i = 1; i <= name_count[group]; i++) {
                name = names[group, i]
                if (!is_missing(group, name)) print_row(group, name, today_of(group, name))
            }
        }

        BEGIN {
            title["requests-2xx"] = "Good answers (2xx), without health checks"
            title["requests-3xx"] = "Redirects (3xx)"
            title["requests-4xx"] = "Refused requests (4xx without 401, 404 and 499)"
            title["requests-401-404"] = "Answers 401 and 404"
            title["requests-5xx"] = "Server errors (5xx)"
            title["path-4xx"] = "Refused requests by path"
            title["path-401-404"] = "401 and 404 by path"
            title["path-5xx"] = "Server errors by path"
            title["path-499"] = "Given up by the browser (499)"
            title["path-slow-3s"] = "Slower than 3 seconds"
            title["path-slow-10s"] = "Slower than 10 seconds"
            title["sign-in"] = "Sign-ins with a password"
            title["token-refused"] = "Refused sign-in tokens"
            title["account-new"] = "New accounts"
            title["mail-sent"] = "Account mails sent"
            title["mail-retried"] = "Failed tries to send an account mail"
            title["mail-failed"] = "Account mails given up"
            title["saves"] = "Saved translations by translator"
            title["overwrites"] = "Overwritten translations by translator"
            title["oom-kills"] = "Programs killed because memory ran out"
            title["restarts"] = "Container restarts"
            title["memory-free-min"] = "Lowest free memory (MiB)"
            title["swap-out-peak"] = "Peak swap-out (pages a second)"
            title["cpu-peak"] = "Peak CPU (%)"
            title["disk-free"] = "Free disk at the end of the day (GiB)"
            title["disk-days-left"] = "Days until the disk is full (999 when it is not filling)"
            title["monitoring-memory"] = "Peak memory of the monitoring containers (% of the limit)"
            title["backup"] = "Nightly copies that arrived"
            title["alert"] = "Alerts that were active (number of two-hour slices)"
            title["alert-mail-failed"] = "Alert mails that Grafana could not send"
            title["log-gap"] = "Two-hour slices with a break in the logs"
            title["metric-gap"] = "Minutes without metrics of a server"
            title["request-lines-cut"] = "Two-hour slices with too many request lines to read them all"
            title["version"] = "Versions on the live site (with the time when deployed on that day)"
        }

        phase == "config" {
            sub(/\r$/, ""); sub(/#.*/, "")
            count = split($0, words, " ")
            if (count > 0) add_group(words[1], words[2] (count > 2 ? " " words[3] : "") (count > 3 ? " " words[4] : ""))
            next
        }
        # The earlier days are read twice: first what they did not know, then their numbers.
        FNR == 1 && (phase == "gaps" || phase == "numbers") { earlier = phase == last_phase ? earlier + 1 : 1; last_phase = phase }
        $1 == "day" || $1 == "end" { next }
        phase == "day" { add_name($1, $2); value[$1, $2] = $3; next }
        phase == "gaps" {
            if ($1 == "log-gap" && $3 + 0 > 0) { log_gap[earlier, $2] = 1; has_gap[earlier] = 1 }
            if ($3 == "?") { unknown[earlier, $1, $2] = 1; has_gap[earlier] = 1 }
            next
        }
        is_number($3) {
            add_name($1, $2)
            if (knows(earlier, $1, $2)) { sum[$1, $2] += $3; sent[$1, $2]++ }
        }

        END {
            for (g = 1; g <= group_count; g++) {
                group = groups[g]
                for (i = 1; i <= name_count[group]; i++) {
                    name = names[group, i]
                    if (is_missing(group, name)) continue
                    text = problem(group, name, today_of(group, name))
                    if (text == "") continue
                    offs++
                    off_rank[offs] = rank
                    off_text[offs] = sentence(group, code(name), text)
                    if (text != "no data") to_phone(rank, for_phone(group, name, text))
                    else if (!unread++) first_unread = for_phone(group, name, text)
                }
            }
            # A silent server leaves dozens of numbers with no data, and one line says it all.
            if (unread) to_phone(2e15, first_unread (unread > 1 ? ", and " unread - 1 " more with no data" : ""))

            printf "# LOTRO daily report, %s\n\n", day
            printf "Compared with the mean of %d earlier days.", days
            if (days < wanted) printf " The numbers of %d more are missing.", wanted - days
            for (i = 1; i <= days; i++) gaps += has_gap[i]
            if (gaps) printf " %d of the days had a gap, and the numbers it touched are left out.", gaps
            if (days < smallest) printf " That is too few, so only the fixed lines were checked."
            print "\n\n## Off\n"
            if (!offs) print "Nothing."
            for (i = 1; i <= offs; i++) {
                best = 0
                for (k = 1; k <= offs; k++)
                    if (!(k in used) && (!best || off_rank[k] > off_rank[best])) best = k
                used[best] = 1
                print "- " off_text[best]
            }
            for (g = 1; g <= group_count; g++) print_group(groups[g])
        }
    ' phase=config "$CONFIG_FILE" phase=day "$REPORT_HOME/days/$day.tsv" phase=gaps "$@" phase=numbers "$@" > "$report"
}

# fail_day <day> <reason>: the message names the first day that failed.
fail_day() {
    [ -z "$failure" ] || return 0
    failed_day="$1"
    failure="$2"
}

# save_for_phone <outbox file without its end>. A day that is quiet now also takes back older lines that
# still wait.
save_for_phone() {
    if [ -s "$1.part" ]; then mv "$1.part" "$1.txt"; else rm -f "$1.part" "$1.txt"; fi
}

# write_report <day>. The report file is the sign that the day is done, so it gets its name last. Every
# step is checked by hand: the caller asks for the status, and bash then ignores `set -e` in here.
write_report() {
    local day="$1" back earlier file unread=0 baseline=()
    local report="$REPORT_HOME/reports/$day.md" outbox="$REPORT_HOME/outbox/$day"

    if ! fetch_day "$day"; then
        fail_day "$day" "$read_error"
        return 1
    fi

    for ((back = 1; back <= BASELINE_DAYS; back++)); do
        earlier="$(days_before "$day" "$back")"
        file="$REPORT_HOME/days/$earlier.tsv"
        if [ ! -f "$file" ] && [[ ! "$earlier" < "$(days_before "$today" "$OLDEST_DAY_BACK")" ]]; then
            if [ "$server_down" -eq 1 ] || ! fetch_day "$earlier"; then unread=1; fi
        fi
        if [ -f "$file" ]; then baseline+=("$file"); fi
    done

    # One earlier day that cannot be read does not hold the report back. Too few of them do: no jump would
    # be seen, and a written report is never compared again.
    if [ "$unread" -eq 1 ] && [ "${#baseline[@]}" -lt "$SMALLEST_BASELINE" ]; then
        fail_day "$day" "$read_error"
        say "Too few earlier days to compare $day with. The next run tries again."
        return 1
    fi

    if ! compare "$day" "$report.part" "$outbox.part" "${baseline[@]}" \
        || ! save_for_phone "$outbox" \
        || ! mv "$report.part" "$report"; then
        fail_day "$day" 'this computer could not write the report'
        say "Could not write the report of $day."
        return 1
    fi
    if [ -f "$outbox.txt" ]; then
        say "Wrote the report of $day. Something is off."
    else
        say "Wrote the report of $day. Nothing is off."
    fi
}

# The lines for the phone get old too: nobody can open the report they are about any more.
delete_old_files() {
    local file name limit
    limit="$(days_before "$today" "$KEEP_DAYS")"
    for file in "$REPORT_HOME"/reports/*.md "$REPORT_HOME"/days/*.tsv "$REPORT_HOME"/outbox/*.txt; do
        name="${file##*/}"
        name="${name%.*}"
        if [[ "$name" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] && [[ "$name" < "$limit" ]]; then rm -f "$file" || true; fi
    done
}

run() {
    local problem day oldest since back failed=0
    open_report_home
    # Every error text of this run goes to the log. On Windows nobody sees it anywhere else.
    exec 2>> "$LOG_FILE" || true
    delete_old_files

    problem="$(config_error)"
    if [ -n "$problem" ]; then
        say "$problem"
        failure="$problem"
        send_failure_notice
        return 2
    fi
    if [ ! -f "$REPORT_HOME/since" ]; then
        say 'Nothing is installed here yet: run "daily-report.sh install" first.'
        failure='its folder has no start day (run the install again)'
        send_failure_notice
        return 2
    fi

    since="$(cat "$REPORT_HOME/since")"
    oldest="$(days_before "$today" "$OLDEST_DAY_BACK")"
    if [[ "$oldest" < "$since" ]]; then oldest="$since"; fi

    for ((back = OLDEST_DAY_BACK; back >= 1; back--)); do
        day="$(days_before "$today" "$back")"
        if [[ "$day" < "$oldest" ]] || [ -f "$REPORT_HOME/reports/$day.md" ]; then continue; fi
        if [ "$server_down" -eq 1 ]; then
            fail_day "$day" "$read_error"
            failed=1
            break
        fi
        write_report "$day" || failed=1
    done

    send_outbox || failed=1
    send_failure_notice
    return "$failed"
}

# ---- Install ---------------------------------------------------------------------------------------

install_on_linux() {
    local units="$HOME/.config/systemd/user"
    mkdir -p "$units"
    cat > "$units/$TASK_NAME.service" <<EOF
[Unit]
Description=LOTRO daily report

[Service]
Type=oneshot
ExecStart=/usr/bin/env bash "${PROGRAM_FILE//%/%%}" run
EOF
    cat > "$units/$TASK_NAME.timer" <<EOF
[Unit]
Description=LOTRO daily report, every hour from 07:10

[Timer]
OnCalendar=*-*-* 07..23:10:00
Persistent=true

[Install]
WantedBy=timers.target
EOF
    systemctl --user daemon-reload
    systemctl --user enable --now "$TASK_NAME.timer"
}

# conhost.exe --headless, because a console window would open every hour without it.
install_on_windows() {
    local git_root
    git_root="$(cygpath -m /)"
    # shellcheck disable=SC2016 # PowerShell, not shell.
    REPORT_BASH="${git_root%/}/bin/bash.exe" REPORT_SCRIPT="$(cygpath -m "$PROGRAM_FILE")" REPORT_TASK="$TASK_NAME" \
        MSYS2_ARG_CONV_EXCL='*' powershell.exe -NoProfile -NonInteractive -Command '
        $ErrorActionPreference = "Stop"
        $quote = [char]34
        $arguments = "--headless " + $quote + $env:REPORT_BASH + $quote + " -l " + $quote + $env:REPORT_SCRIPT + $quote + " run"
        $action = New-ScheduledTaskAction -Execute "conhost.exe" -Argument $arguments
        $trigger = New-ScheduledTaskTrigger -Daily -At "07:10"
        $hourly = New-ScheduledTaskTrigger -Once -At "07:10" -RepetitionInterval (New-TimeSpan -Hours 1) -RepetitionDuration (New-TimeSpan -Hours 16)
        $trigger.Repetition = $hourly.Repetition
        # Without the UTC offset, so it stays 07:10 when the clocks change.
        $trigger.StartBoundary = $trigger.StartBoundary.Substring(0, 19)
        $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
        Register-ScheduledTask -TaskName $env:REPORT_TASK -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
    '
}

# The rules first: a program without its rules would stop every run.
copy_program() {
    local file
    [ "$SCRIPT_DIR" != "$PROGRAM_DIR" ] || return 0
    mkdir -p "$PROGRAM_DIR"
    for file in daily-report.conf daily-report.sh; do
        cp "$SCRIPT_DIR/$file" "$PROGRAM_DIR/$file.part"
        mv "$PROGRAM_DIR/$file.part" "$PROGRAM_DIR/$file"
    done
}

install() {
    local problem
    problem="$(config_error)"
    [ -z "$problem" ] || usage_error "$problem"
    [ -f "$KEY_FILE" ] || usage_error "the key $KEY_FILE is missing"
    webhook_url > /dev/null || usage_error "$WEBHOOK_FILE is missing or holds no DISCORD_WEBHOOK_URL"

    open_report_home
    copy_program
    [ -f "$REPORT_HOME/since" ] || days_before "$today" 1 > "$REPORT_HOME/since"

    case "$(uname -s)" in
        Linux) install_on_linux ;;
        MINGW* | MSYS*) install_on_windows ;;
        *) usage_error "this system is not supported: $(uname -s)" ;;
    esac

    if ! send_message 'The LOTRO daily report is installed on this computer.'; then
        say 'The timer is set up, but the first message to the phone could not be sent.'
        return 1
    fi
    say 'Installed. A first message is on its way to the phone.'
}

main() {
    today="${LOTRO_REPORT_TODAY:-$(TZ="$POLISH_TIME" date +%F)}"
    case "$*" in
        run) run ;;
        install) install ;;
        *) usage_error 'use "daily-report.sh run" or "daily-report.sh install"' ;;
    esac
}

main "$@"; exit
