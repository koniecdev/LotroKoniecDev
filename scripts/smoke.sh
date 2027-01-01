#!/usr/bin/env bash
# Post-deploy smoke test (M6-13). One command that gives a green/red signal that a deployed
# environment came up correctly, without manual clicking — run it after every deploy (staging or
# production), or against the local prod-parity / dev stack.
#
# It exercises the seven legs that actually break on a deploy:
#   1. Health      — auth-api + tms-api /health/ready return 200; the frontend root responds (it has
#                    no /health endpoint — it is a Static-SSR app, so "the page serves" is liveness).
#   2. FE assets   — the frontend image actually shipped its static web assets. "The page serves" is
#                    NOT enough: a [StreamRendering] page returns 200 with its spinner frame before it
#                    fetches anything, so an image whose static-web-assets manifest lost `_framework/*`
#                    passes leg 1 while every asset 404s and the browser spins forever (#414). The
#                    fingerprint in `blazor.web.<hash>.js` is the tell — `@Assets[]` emits it only when
#                    it resolved the manifest, so an unfingerprinted src means the manifest is empty.
#                    The same leg also checks that the CSP we send does not block the HTML we send: an
#                    inline <script> under `script-src 'self'` is dead, the page still renders, and only
#                    the browser console says so, so no other check here can see it (#670).
#   3. Auth token  — a client-credentials token round-trip against auth-api's /connect/token. This is
#                    the only non-interactive OIDC grant available in staging/production (the web
#                    client needs a browser; the password-flow client is seeded only in Testing).
#   4. Token accept — tms-api ACCEPTS that token: an anonymous call to a protected read is 401, and
#                    the same call WITH the bearer token is NOT 401 (it is 403 — the service account
#                    has no role; every TMS endpoint is role-gated). 401-with-a-valid-token is the
#                    classic "works locally, breaks on staging" issuer/audience/JWKS mismatch
#                    (runbook → "Consistency rules that bite", rule #1), so distinguishing 403 from
#                    401 is the high-value check, not reading any particular row.
#   5. Distribution — the public translation-file endpoint serves the artifact with an ETag and
#                    honours If-None-Match with a 304 (the CLI/player relies on this; spec 0001).
#                    It proves the TMS database only right after a start of tms-api, such as a deploy:
#                    later the API answers from its memory and its disk (#1941).
#   6. Auth pages  — the auth origin sends its security headers on a page with a form (Login) and on
#                    one without (ConfirmEmail): X-Frame-Options DENY with frame-ancestors 'none',
#                    nosniff, a private Referrer-Policy. The page must also carry nothing inline that
#                    its CSP blocks: no <style> (the styles live in /account.css, #833) and no inline
#                    <script>. As in leg 2, a blocked style or script shows up only in the console (#693).
#                    style-src must admit 'self', and /account.css and /error-page.css must answer
#                    200 text/css, or the pages load unstyled.
#   7. Discovery   — every link in the TMS and auth discovery roots sits on the configured origin. The
#                    clients refuse a link to any other origin and follow no redirect (#611, #830), so an API
#                    that builds its links from the wrong address (http, an internal host, another
#                    port) breaks every page that follows one, while every leg above still passes (#898).
#
# Clear pass/fail per check; NON-ZERO exit on any failure (exit 1). Usage / configuration problems
# exit 2. A not-yet-seeded environment (no translation artifact built) WARNS on leg 5 rather than
# failing — a correctly deployed but empty environment is still "up". Keep in sync with smoke.ps1.

set -euo pipefail

usage() {
    cat <<'EOF'
Post-deploy smoke test for a LotroKoniecDev environment.

Usage:
  scripts/smoke.sh --auth-url URL --tms-url URL --frontend-url URL [--client-secret SECRET] [options]

Required (flag or env var):
  --auth-url      URL    auth-api base URL          (env SMOKE_AUTH_URL)
  --tms-url       URL    tms-api base URL           (env SMOKE_TMS_URL)
  --frontend-url  URL    frontend base URL          (env SMOKE_FRONTEND_URL)
  --client-secret SECRET OpenIddict API client secret (env SMOKE_CLIENT_SECRET)
  The auth and tms URLs need a plain ASCII host name or IPv4 address: leg 7 compares the API
  links with them. Any other value exits 2.

Options:
  --client-id     ID     OIDC client id             (env SMOKE_CLIENT_ID,  default lotrokoniecdev-api)
  --scope         SCOPE  token scope                (env SMOKE_SCOPE,      default service)
  --lang          LANG   translation-file language  (env SMOKE_LANG,       default pl)
  --timeout       SECS   per-request timeout        (env SMOKE_TIMEOUT,    default 15)
  --insecure, -k         skip TLS verification (local CA / dev cert stacks; env SMOKE_INSECURE=1)
  --require-csp          a frontend or auth page with no Content-Security-Policy FAILS instead
                         of warning (env SMOKE_REQUIRE_CSP=1). CD passes it: only a Development
                         stack legitimately serves no CSP, and CD never smokes one.
  -h, --help             show this help

Examples:
  # A real environment (publicly-trusted ingress cert — no --insecure):
  SMOKE_CLIENT_SECRET=… scripts/smoke.sh \
    --auth-url https://auth.lotro-translator.pl \
    --tms-url  https://tms.lotro-translator.pl \
    --frontend-url https://lotro-translator.pl

  # The local dev stack (host Kestrels + untrusted dev cert):
  scripts/smoke.sh \
    --auth-url https://localhost:5003 --tms-url https://localhost:5002 \
    --frontend-url https://localhost:7017 \
    --client-secret dev-api-secret-min-32-characters-long --insecure
EOF
}

AUTH_URL="${SMOKE_AUTH_URL:-}"
TMS_URL="${SMOKE_TMS_URL:-}"
FRONTEND_URL="${SMOKE_FRONTEND_URL:-}"
CLIENT_ID="${SMOKE_CLIENT_ID:-lotrokoniecdev-api}"
CLIENT_SECRET="${SMOKE_CLIENT_SECRET:-}"
SCOPE="${SMOKE_SCOPE:-service}"
LANG_CODE="${SMOKE_LANG:-pl}"
TIMEOUT="${SMOKE_TIMEOUT:-15}"
INSECURE="${SMOKE_INSECURE:-0}"
REQUIRE_CSP="${SMOKE_REQUIRE_CSP:-0}"

# A value-taking flag given as the last token (no value follows) must be a clean usage error (exit 2),
# not a raw `set -u` "unbound variable" abort. $1 = flag, $2 = remaining arg count ($#).
require_value() {
    if [ "$2" -lt 2 ]; then
        echo "smoke: option $1 requires a value" >&2
        echo >&2
        usage >&2
        exit 2
    fi
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --auth-url)      require_value "$1" "$#"; AUTH_URL="$2"; shift 2 ;;
        --tms-url)       require_value "$1" "$#"; TMS_URL="$2"; shift 2 ;;
        --frontend-url)  require_value "$1" "$#"; FRONTEND_URL="$2"; shift 2 ;;
        --client-id)     require_value "$1" "$#"; CLIENT_ID="$2"; shift 2 ;;
        --client-secret) require_value "$1" "$#"; CLIENT_SECRET="$2"; shift 2 ;;
        --scope)         require_value "$1" "$#"; SCOPE="$2"; shift 2 ;;
        --lang)          require_value "$1" "$#"; LANG_CODE="$2"; shift 2 ;;
        --timeout)       require_value "$1" "$#"; TIMEOUT="$2"; shift 2 ;;
        --insecure|-k)   INSECURE=1; shift ;;
        --require-csp)   REQUIRE_CSP=1; shift ;;
        -h|--help)       usage; exit 0 ;;
        *) echo "Unknown argument: $1" >&2; echo >&2; usage >&2; exit 2 ;;
    esac
done

if ! command -v curl >/dev/null 2>&1; then
    echo "smoke: 'curl' is required but not on PATH." >&2
    exit 2
fi

missing=""
[ -z "$AUTH_URL" ]      && missing="$missing --auth-url"
[ -z "$TMS_URL" ]       && missing="$missing --tms-url"
[ -z "$FRONTEND_URL" ]  && missing="$missing --frontend-url"
[ -z "$CLIENT_SECRET" ] && missing="$missing --client-secret"
if [ -n "$missing" ]; then
    echo "smoke: missing required value(s):$missing" >&2
    echo >&2
    usage >&2
    exit 2
fi

# Strip a single trailing slash so "$URL/path" never doubles up.
AUTH_URL="${AUTH_URL%/}"
TMS_URL="${TMS_URL%/}"
FRONTEND_URL="${FRONTEND_URL%/}"

# Echoes "scheme://host:port" for the absolute URL in $1: scheme and host lower-cased, the default port
# filled in, any user:password@ part dropped. Those are the parts the frontend compares (#830). Both
# twins read the URL with this same strict pattern, so they agree by construction. It takes only plain
# ASCII host names and IPv4 addresses, because our domains are plain ASCII. Anything else (an IPv6
# address, a non-ASCII host, a backslash, a second @, white space) gets nothing, like a relative URL.
# That errs on the safe side: the leg may fail a link the frontend would follow, but it never passes
# one the frontend reads as another origin.
ORIGIN_PATTERN='^([A-Za-z][A-Za-z0-9+.-]*)://([A-Za-z0-9._~:-]*@)?([A-Za-z0-9.-]+)(:([0-9]*))?([/?#].*)?$'
origin_of() {
    # Bracket ranges such as A-Z can take in other letters outside the C locale.
    local LC_ALL=C scheme host port
    if ! [[ "$1" =~ $ORIGIN_PATTERN ]]; then
        return 0
    fi
    scheme="$(printf '%s' "${BASH_REMATCH[1]}" | tr '[:upper:]' '[:lower:]')"
    host="$(printf '%s' "${BASH_REMATCH[3]}" | tr '[:upper:]' '[:lower:]')"
    # An empty label (a.., .a) is not a host name for [Uri] either.
    case "$host" in
        .*|*..*) return 0 ;;
    esac
    # Leading zeros go first, so 000443 is 443. A longer number could wrap around in bash arithmetic and
    # come out as 443.
    port="${BASH_REMATCH[5]}"
    port="${port#"${port%%[!0]*}"}"
    if [ -z "${BASH_REMATCH[5]}" ]; then
        case "$scheme" in
            https) port=443 ;;
            http)  port=80 ;;
        esac
    elif [ "${#port}" -gt 5 ] || [ "$((10#${port:-0}))" -gt 65535 ]; then
        return 0
    else
        port=$((10#${port:-0}))
    fi
    printf '%s://%s:%s' "$scheme" "$host" "$port"
}

# Leg 7 compares the links with the scheme, host and port of these two URLs, so a URL it cannot read is
# a usage problem, like a missing one. $1 = flag, $2 = its value.
require_origin() {
    if [ -z "$(origin_of "$2")" ]; then
        echo "smoke: $1 '$2' is not an absolute URL with a plain host name (scheme://host[:port])" >&2
        exit 2
    fi
}

require_origin --auth-url "$AUTH_URL"
require_origin --tms-url "$TMS_URL"

# Empty by default; "-k" when --insecure. Used UNQUOTED in curl calls so the empty case vanishes
# (a single token never word-splits) — keeps this bash-3.2 safe (macOS system bash) without arrays.
TLS_FLAG=""
[ "$INSECURE" = "1" ] && TLS_FLAG="-k"

PASS=0
FAIL=0
WARN=0
# The trap comes first, so a failed second mktemp does not leave the first file behind.
HDR_FILE=""
BODY_FILE=""
trap 'rm -f "$HDR_FILE" "$BODY_FILE"' EXIT
HDR_FILE="$(mktemp)"
BODY_FILE="$(mktemp)"

pass() { PASS=$((PASS + 1)); printf '  \xe2\x9c\x93 %s\n' "$1"; }
fail() { FAIL=$((FAIL + 1)); printf '  \xe2\x9c\x97 %s\n' "$1"; }
warn() { WARN=$((WARN + 1)); printf '  \xe2\x9a\xa0 %s\n' "$1"; }

# Echoes the HTTP status code of a GET (000 on a connection/TLS failure). No -f, so a 4xx/5xx is a
# normal 0-exit response we inspect — only a transport failure yields 000.
get_status() {
    local code
    code="$(curl -s -o /dev/null -w '%{http_code}' --max-time "$TIMEOUT" $TLS_FLAG "$@" 2>/dev/null)" || code="000"
    echo "$code"
}

echo "== LotroKoniecDev post-deploy smoke test =="
echo "Targets:"
echo "  auth     = $AUTH_URL"
echo "  tms      = $TMS_URL"
echo "  frontend = $FRONTEND_URL"
[ "$INSECURE" = "1" ] && echo "  (TLS verification disabled: --insecure)"
echo

echo "[1/7] Health"
code="$(get_status "$AUTH_URL/health/ready")"
[ "$code" = "200" ] && pass "auth /health/ready -> 200" || fail "auth /health/ready -> $code (expected 200)"
code="$(get_status "$TMS_URL/health/ready")"
[ "$code" = "200" ] && pass "tms /health/ready -> 200" || fail "tms /health/ready -> $code (expected 200)"
# Static-SSR app: no /health endpoint. "The page serves" is the liveness signal — 2xx (home) or
# 3xx (redirect to login) both mean up; 4xx/5xx/000 mean down.
code="$(get_status "$FRONTEND_URL/")"
if [ "$code" -ge 200 ] 2>/dev/null && [ "$code" -lt 400 ] 2>/dev/null; then
    pass "frontend / -> $code (serving)"
else
    fail "frontend / -> $code (expected 2xx/3xx)"
fi
echo

echo "[2/7] Frontend static web assets + CSP consistency (#414, #670)"
: > "$HDR_FILE"
home_html="$(curl -s -D "$HDR_FILE" --max-time "$TIMEOUT" $TLS_FLAG "$FRONTEND_URL/" 2>/dev/null || true)"
# `@Assets["_framework/blazor.web.js"]` renders a fingerprinted src ONLY when MapStaticAssets
# resolved the publish manifest. A bare `blazor.web.js` means the manifest shipped empty.
asset_path="$(printf '%s' "$home_html" | grep -oE '_framework/blazor\.web\.[A-Za-z0-9]+\.js' | head -n 1 || true)"
if [ -z "$asset_path" ]; then
    fail "frontend / has no fingerprinted _framework/blazor.web.<hash>.js (image built without its static web assets)"
else
    pass "frontend / references $asset_path (manifest resolved)"
    code="$(get_status "$FRONTEND_URL/$asset_path")"
    [ "$code" = "200" ] && pass "frontend /$asset_path -> 200" || fail "frontend /$asset_path -> $code (expected 200)"

    # Only runs once the fingerprint above proved the body is real HTML: an empty body has no inline
    # script either, so this check would otherwise go green exactly when the site is down.
    # Keep the VALUE only, like leg 5 does for the ETag, so the twins compare the same string.
    csp="$(grep -i '^content-security-policy:' "$HDR_FILE" | head -n 1 | tr -d '\r' | sed -E 's/^[^:]*:[[:space:]]*//' || true)"
    script_src="$(printf '%s' "$csp" | tr ';' '\n' | grep -i 'script-src' | head -n 1 || true)"
    if [ -z "$csp" ]; then
        # Development skips the whole security-headers middleware, so a local dev stack lands here.
        if [ "$REQUIRE_CSP" = "1" ]; then
            fail "frontend / sends no Content-Security-Policy header (--require-csp)"
        else
            warn "frontend / sends no Content-Security-Policy header (expected only on a Development stack)"
        fi
    elif grep -qi "unsafe-inline" <<< "$script_src"; then
        fail "frontend / script-src allows 'unsafe-inline' — injected script is no longer blocked (#670)"
    elif grep -qiE "nonce-|sha(256|384|512)-" <<< "$script_src"; then
        # A nonce or hash is the documented way to allow one specific inline script, so the count below
        # would prove nothing.
        pass "frontend / script-src admits inline script only by nonce or hash"
    else
        # HTML tag and attribute names are case-insensitive, so match them that way. Newlines are
        # folded first, because grep works line by line and a tag may be split over two lines.
        inline_scripts="$(printf '%s' "$home_html" | tr '\n' ' ' | grep -oiE '<script[^>]*>' | grep -c -iv 'src=' || true)"
        if [ "$inline_scripts" = "0" ]; then
            pass "frontend / serves no inline <script> (nothing for script-src to block)"
        else
            fail "frontend / serves $inline_scripts inline <script> element(s), which its own script-src blocks (#670)"
        fi
    fi
fi
echo

echo "[3/7] OIDC token round-trip (client_credentials)"
TOKEN=""
token_out="$(curl -s --max-time "$TIMEOUT" $TLS_FLAG \
    -X POST "$AUTH_URL/connect/token" \
    -H "Content-Type: application/x-www-form-urlencoded" \
    --data-urlencode "grant_type=client_credentials" \
    --data-urlencode "client_id=$CLIENT_ID" \
    --data-urlencode "client_secret=$CLIENT_SECRET" \
    --data-urlencode "scope=$SCOPE" \
    -w $'\n%{http_code}' 2>/dev/null)" || token_out=$'\n000'
token_code="${token_out##*$'\n'}"
token_body="${token_out%$'\n'*}"
# JWT chars are base64url + '.', all safe inside "[^"]*".
TOKEN="$(printf '%s' "$token_body" | tr -d '\r\n' | grep -o '"access_token"[[:space:]]*:[[:space:]]*"[^"]*"' | head -1 | sed -E 's/.*"access_token"[[:space:]]*:[[:space:]]*"([^"]*)".*/\1/' || true)"
if [ "$token_code" = "200" ] && [ -n "$TOKEN" ]; then
    pass "POST auth/connect/token -> 200, access_token received (client '$CLIENT_ID', scope '$SCOPE')"
else
    fail "POST auth/connect/token -> $token_code, no access_token (check client id/secret + scope grant)"
fi
echo

echo "[4/7] Token accepted by tms-api (authenticated read)"
# Reads are role-gated; a client-credentials token has no role, so the value here is proving the
# token is VALIDATED (403), not that it is rejected (401). Pair with an anonymous call (must 401)
# so the check also proves the endpoint is genuinely protected.
anon_code="$(get_status "$TMS_URL/api/v1/game-versions")"
[ "$anon_code" = "401" ] && pass "GET tms/api/v1/game-versions (no token) -> 401 (protected)" \
    || fail "GET tms/api/v1/game-versions (no token) -> $anon_code (expected 401)"
if [ -n "$TOKEN" ]; then
    auth_code="$(get_status "$TMS_URL/api/v1/game-versions" -H "Authorization: Bearer $TOKEN")"
    case "$auth_code" in
        200|403) pass "GET tms/api/v1/game-versions (bearer) -> $auth_code (token validated by tms)" ;;
        401)     fail "GET tms/api/v1/game-versions (bearer) -> 401 TOKEN REJECTED — issuer/audience/JWKS mismatch, or a token type other than at+jwt (runbook: Consistency rules #1/#2)" ;;
        *)       fail "GET tms/api/v1/game-versions (bearer) -> $auth_code (expected 200/403)" ;;
    esac
else
    fail "GET tms/api/v1/game-versions (bearer) -> skipped, no access token from step 2"
fi
echo

echo "[5/7] Translation-file distribution (ETag / 304)"
# Two of the 5 download calls an address may make in a minute (#697): a third run inside one minute
# fails this leg on a 429.
: > "$HDR_FILE"
file_code="$(curl -s -o /dev/null -D "$HDR_FILE" -w '%{http_code}' --max-time "$TIMEOUT" $TLS_FLAG "$TMS_URL/api/v1/translation-files/$LANG_CODE" 2>/dev/null)" || file_code="000"
if [ "$file_code" = "200" ]; then
    etag="$(grep -i '^etag:' "$HDR_FILE" | head -1 | sed -E 's/^[Ee][Tt][Aa][Gg]:[[:space:]]*//' | tr -d '\r' || true)"
    if [ -n "$etag" ]; then
        pass "GET tms/api/v1/translation-files/$LANG_CODE -> 200, ETag $etag"
        revalidate_code="$(get_status "$TMS_URL/api/v1/translation-files/$LANG_CODE" -H "If-None-Match: $etag")"
        [ "$revalidate_code" = "304" ] && pass "revalidate with If-None-Match -> 304 (not modified)" \
            || fail "revalidate with If-None-Match -> $revalidate_code (expected 304)"
    else
        fail "GET tms/api/v1/translation-files/$LANG_CODE -> 200 but no ETag header"
    fi
elif [ "$file_code" = "404" ]; then
    warn "GET tms/api/v1/translation-files/$LANG_CODE -> 404 (endpoint up, but no '$LANG_CODE' artifact built yet — import/seed has not run)"
else
    fail "GET tms/api/v1/translation-files/$LANG_CODE -> $file_code (expected 200, or 404 if unseeded)"
fi
echo

# Echoes the value of every $1 header line in $HDR_FILE, joined by ", " (empty when absent). Keeps the
# VALUE only, so the twins compare the same string.
header_values() {
    grep -i "^$1:" "$HDR_FILE" | tr -d '\r' | sed -E 's/^[^:]*:[[:space:]]*//' | paste -sd ',' - | sed 's/,/, /g' || true
}

# Echoes the named directive of the CSP in $1, falling back to default-src like the browser does.
csp_directive() {
    local directive
    directive="$(printf '%s' "$1" | tr ';' '\n' | sed -E 's/^[[:space:]]+//' | grep -i "^$2 " | head -n 1 || true)"
    if [ -z "$directive" ]; then
        directive="$(printf '%s' "$1" | tr ';' '\n' | sed -E 's/^[[:space:]]+//' | grep -i '^default-src ' | head -n 1 || true)"
    fi
    printf '%s' "$directive"
}

# $1 = page path, $2 = its HTML. Reads the headers from $HDR_FILE.
check_auth_page() {
    local page="$1" html="$2" csp frame nosniff referrer referrer_last referrer_private script_src style_src folded count
    # Here-strings, never `printf | grep -q`: grep -q quits at the first match, and under pipefail
    # the printf still writing a 28 KB page then dies of SIGPIPE and turns a match into a failure.
    if ! grep -qi '<html' <<< "$html"; then
        # An empty body carries no inline content either, so the checks below would go green exactly
        # when the page is down.
        fail "auth $page served no HTML page"
        return
    fi

    csp="$(header_values 'content-security-policy')"
    if [ -z "$csp" ]; then
        # Development skips the whole security-headers middleware, so a local dev stack lands here.
        if [ "$REQUIRE_CSP" = "1" ]; then
            fail "auth $page sends no Content-Security-Policy header (--require-csp)"
        else
            warn "auth $page sends no Content-Security-Policy header (expected only on a Development stack)"
        fi
        return
    fi

    frame="$(header_values 'x-frame-options')"
    if [ "$frame" = "DENY" ] && grep -qi "frame-ancestors 'none'" <<< "$csp"; then
        pass "auth $page forbids framing (X-Frame-Options DENY + frame-ancestors 'none')"
    else
        fail "auth $page can be framed: X-Frame-Options '${frame}', CSP without frame-ancestors 'none' (#693)"
    fi

    nosniff="$(header_values 'x-content-type-options')"
    referrer="$(header_values 'referrer-policy')"
    # The account links carry tokens in the query string, so only no-referrer, same-origin,
    # strict-origin or strict-origin-when-cross-origin passes. For a list, the last token is checked;
    # that can only fail a list a browser would accept, never pass one it would not.
    referrer_last="$(printf '%s' "$referrer" | tr ',' '\n' | sed -E 's/^[[:space:]]+//; s/[[:space:]]+$//' | grep -v '^$' | tail -n 1 || true)"
    referrer_private=0
    case "$referrer_last" in
        no-referrer|same-origin|strict-origin|strict-origin-when-cross-origin) referrer_private=1 ;;
    esac
    if [ "$nosniff" = "nosniff" ] && [ "$referrer_private" = "1" ]; then
        pass "auth $page sends nosniff and Referrer-Policy '$referrer'"
    else
        fail "auth $page misses nosniff or a Referrer-Policy that keeps the URL private (got '$nosniff' / '$referrer') (#693)"
    fi

    # HTML tag and attribute names are case-insensitive, so match them that way. Newlines are folded
    # first, because grep works line by line and a tag may be split over two lines.
    folded="$(printf '%s' "$html" | tr '\n' ' ')"

    script_src="$(csp_directive "$csp" 'script-src')"
    if grep -qi "unsafe-inline" <<< "$script_src"; then
        fail "auth $page script-src allows 'unsafe-inline' — injected script is no longer blocked"
    elif grep -qiE "nonce-|sha(256|384|512)-" <<< "$script_src"; then
        pass "auth $page script-src admits inline script only by nonce or hash"
    else
        count="$(printf '%s' "$folded" | grep -oiE '<script[^>]*>' | grep -c -iv 'src=' || true)"
        if [ "$count" = "0" ]; then
            pass "auth $page serves no inline <script> (nothing for script-src to block)"
        else
            fail "auth $page serves $count inline <script> element(s), which its own script-src blocks (#670)"
        fi
    fi

    # The account pages take their styles from /account.css (#833), so any inline <style> is a
    # regression, whatever style-src says, and a style-src without 'self' blocks the file itself.
    # No style-src and no default-src at all restricts nothing.
    style_src="$(csp_directive "$csp" 'style-src')"
    count="$(printf '%s' "$folded" | grep -oiE '<style[^>]*>' | grep -c . || true)"
    if grep -qi "unsafe-inline" <<< "$style_src"; then
        fail "auth $page style-src allows 'unsafe-inline' (#693)"
    elif [ -n "$style_src" ] && ! grep -qi "'self'" <<< "$style_src"; then
        fail "auth $page $style_src does not admit 'self', so /account.css is blocked (#833)"
    elif [ "$count" = "0" ]; then
        pass "auth $page serves no inline <style> (#833)"
    else
        fail "auth $page serves $count inline <style> element(s); the styles belong in /account.css (#833)"
    fi
}

echo "[6/7] Auth pages: security headers + CSP consistency (#693)"
# Login renders a form; ConfirmEmail renders none. Antiforgery used to add a frame header to the first
# kind only, so both are checked.
for auth_page in /Account/Login /Account/ConfirmEmail; do
    : > "$HDR_FILE"
    auth_html="$(curl -s -D "$HDR_FILE" --max-time "$TIMEOUT" $TLS_FLAG "$AUTH_URL$auth_page" 2>/dev/null || true)"
    check_auth_page "$auth_page" "$auth_html"
done
# A page whose stylesheet is missing still answers 200 and loads unstyled, so the files are fetched too
# (#833): /account.css for the account pages, /error-page.css for the 4xx, 429 and 5xx pages.
for stylesheet in /account.css /error-page.css; do
    : > "$HDR_FILE"
    css_code="$(curl -s -o /dev/null -D "$HDR_FILE" -w '%{http_code}' --max-time "$TIMEOUT" $TLS_FLAG "$AUTH_URL$stylesheet" 2>/dev/null)" || css_code="000"
    css_type="$(header_values 'content-type')"
    if [ "$css_code" = "200" ] && grep -qi '^text/css' <<< "$css_type"; then
        pass "auth $stylesheet -> 200 $css_type"
    else
        fail "auth $stylesheet -> $css_code '$css_type' (expected 200 text/css): the pages that use it would load unstyled (#833)"
    fi
done
echo

HATEOAS_ACCEPT='application/vnd.dev-lotrokoniecdev.hateoas.json'

# $1 = label, $2 = the API's configured base URL, already checked by require_origin. A root that sends
# no links proves nothing, so that fails too.
check_discovery_links() {
    local name="$1" base="$2" expected code hrefs line origin total=0 off=0 first_off=""
    expected="$(origin_of "$base")"

    : > "$BODY_FILE"
    code="$(curl -s -o "$BODY_FILE" -w '%{http_code}' --max-time "$TIMEOUT" $TLS_FLAG \
        -H "Accept: $HATEOAS_ACCEPT" "$base/" 2>/dev/null)" || code="000"
    if [ "$code" != "200" ]; then
        fail "$name / (discovery) -> $code (expected 200)"
        return
    fi

    # JSON may write a slash as \/, so that escape is undone first. Each href gets a leading '>' so an
    # empty one still counts as a line.
    hrefs="$(tr -d '\r\n' < "$BODY_FILE" | grep -oE '"href"[[:space:]]*:[[:space:]]*"[^"]*"' \
        | sed -E 's/^"href"[[:space:]]*:[[:space:]]*"//; s/"$//; s#\\/#/#g; s/^/>/' || true)"
    if [ -z "$hrefs" ]; then
        fail "$name / sends no links with the HATEOAS Accept header (expected at least 'self')"
        return
    fi

    while IFS= read -r line; do
        origin="$(origin_of "${line#>}")"
        total=$((total + 1))
        if [ "$origin" != "$expected" ]; then
            off=$((off + 1))
            if [ -z "$first_off" ]; then
                first_off="${origin:-(not an absolute address)}"
            fi
        fi
    done <<< "$hrefs"

    if [ "$off" -eq 0 ]; then
        pass "$name / sends $total link(s), all on $expected"
    else
        fail "$name / sends $off of $total link(s) outside $expected, first $first_off — the clients refuse to follow them (#611, #830)"
    fi
}

echo "[7/7] Discovery links stay on the configured origin (#898)"
check_discovery_links tms "$TMS_URL"
check_discovery_links auth "$AUTH_URL"
echo

echo "=================================================="
if [ "$FAIL" -eq 0 ]; then
    echo "Result: PASSED — $PASS check(s) ok, $WARN warning(s)."
    exit 0
fi
echo "Result: FAILED — $FAIL failure(s), $PASS ok, $WARN warning(s)."
exit 1
