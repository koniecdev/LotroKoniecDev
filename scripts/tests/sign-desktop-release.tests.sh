#!/usr/bin/env bash
# Test suite for scripts/sign-desktop-release.sh (ADR-0080), the maintainer's signing of a desktop
# release with the hardware key.
#
# Each case runs the script with STUB `gh`, `git` and `ssh-keygen` first on PATH, so no network, no
# repo and no key is needed. The stub git keeps main as an ordered list of commits and answers the
# ancestor question from that order, so a commit that exists but is not on main is refused for real.
# The stub ssh-keygen "signs" by copying a prepared signature: a real one that the maintainer's key
# made, or a copy of it with one field changed, so the script's own reading of the hash algorithm and
# the flags runs on real bytes. pr-verify and CI run this with the other self-tests, all at the same
# time (#1622).

set -euo pipefail
export LC_ALL=C

SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"
SCRIPT="$SCRIPTS_DIR/sign-desktop-release.sh"
TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT

cases=0
CASE=""
LAST_STATUS=0
OUT="$TMP_ROOT/stdout"
ERR="$TMP_ROOT/stderr"
CALLS="$TMP_ROOT/calls"
UPLOADED="$TMP_ROOT/uploaded"
ALLOWED="$TMP_ROOT/allowed_signers"

COMMIT='1111111111111111111111111111111111111111'
OLDER='2222222222222222222222222222222222222222'
OLDEST='3333333333333333333333333333333333333333'
ELSEWHERE='4444444444444444444444444444444444444444'
SIGNER_BLOB='trusted-test-signer'
OTHER_SIGNER_BLOB='other-test-signer'
INSTALLER='LotroPoPolsku-Setup-0.2.0.exe'
CHECKSUM="${INSTALLER}.sha256"

# A real signature by the maintainer's main key (tests/Shared/DesktopReleaseSignatureGoldenCases.cs):
# hash sha256, flags 0x05.
REAL_SIGNATURE='-----BEGIN SSH SIGNATURE-----
U1NIU0lHAAAAAQAAAJQAAAAic2stZWNkc2Etc2hhMi1uaXN0cDI1NkBvcGVuc3NoLmNvbQ
AAAAhuaXN0cDI1NgAAAEEEMwgAUkikxR/mEGvlqMLQNc2zhY8fDhlF+ROiGjRhTYYUSldB
rzFnO8uDyEZMcYH9VSeRtyKGInhHOnGyxVWY9AAAABlzc2g6bG90cm8tZGVza3RvcC1yZW
xlYXNlAAAAFWxvdHJvLWRlc2t0b3AtcmVsZWFzZQAAAAAAAAAGc2hhMjU2AAAAeAAAACJz
ay1lY2RzYS1zaGEyLW5pc3RwMjU2QG9wZW5zc2guY29tAAAASQAAACA/shUTtYKOqp9qt1
5K3HF6xX42SqIwNpsctNI0eChQjAAAACEAipMoNQjy6gC1FQp54U/7fDHdkDMv5FrGDvYA
kBsQiX4FAAAASQ==
-----END SSH SIGNATURE-----'

fail() {
    printf '✗ [%s] %s\n' "$CASE" "$1"
    printf '  --- stdout ---\n%s\n  --- stderr ---\n%s\n  --- calls ---\n%s\n' \
        "$(cat "$OUT")" "$(cat "$ERR")" "$(cat "$CALLS" 2>/dev/null)" | sed 's/^/    /'
    exit 1
}

pass() {
    cases=$((cases + 1))
    printf '✓ [%s] %s\n' "$CASE" "$1"
}

# --- Fixtures -----------------------------------------------------------------------------------
FIX="$TMP_ROOT/fixtures"
mkdir -p "$FIX/release" "$FIX/artifact" "$FIX/artifact-no-checksum" "$FIX/signers" "$FIX/signatures"
printf 'installer bytes' > "$FIX/release/$INSTALLER"
(cd "$FIX/release" && sha256sum "$INSTALLER" > "$CHECKSUM")
cp "$FIX/release/$CHECKSUM" "$FIX/artifact/$CHECKSUM"
cp "$FIX/release/$INSTALLER" "$FIX/artifact-no-checksum/$INSTALLER"
printf 'other installer bytes' > "$FIX/tampered-installer"

printf '# signers\nsk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com %s spare\n' \
    "$SIGNER_BLOB" "$OTHER_SIGNER_BLOB" > "$FIX/signers/trusts-key"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s spare\n' "$OTHER_SIGNER_BLOB" > "$FIX/signers/lacks-key"
printf '# sk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com %s spare\n' \
    "$SIGNER_BLOB" "$OTHER_SIGNER_BLOB" > "$FIX/signers/key-only-in-a-comment"
printf '#sk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com %s spare\n' \
    "$SIGNER_BLOB" "$OTHER_SIGNER_BLOB" > "$FIX/signers/key-in-a-comment-without-a-space"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s main\n' "$SIGNER_BLOB" > "$FIX/signers/main-only"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s spare\nsk-ecdsa-sha2-nistp256@openssh.com %sx main\n' \
    "$OTHER_SIGNER_BLOB" "$SIGNER_BLOB" > "$FIX/signers/a-longer-key"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s spare\nsk-ecdsa-sha2-nistp256@openssh.com %s main' \
    "$OTHER_SIGNER_BLOB" "$SIGNER_BLOB" > "$FIX/signers/no-final-newline"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com swapped-test-signer spare\n' \
    "$SIGNER_BLOB" > "$FIX/signers/spare-swapped"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com %sx spare\n' \
    "$SIGNER_BLOB" "$OTHER_SIGNER_BLOB" > "$FIX/signers/longer-spare"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com %s spare\033[1A\n' \
    "$SIGNER_BLOB" "$OTHER_SIGNER_BLOB" > "$FIX/signers/control-byte-name"

printf '%s\n' "$REAL_SIGNATURE" > "$FIX/signatures/good"
printf '%s\n' '-----BEGIN SSH SIGNATURE-----' 'not base64 at all!' '-----END SSH SIGNATURE-----' \
    > "$FIX/signatures/unreadable"

# Writes a copy of the real signature with the bytes at one offset replaced.
sed '1d;$d' "$FIX/signatures/good" | tr -d '\n' | base64 -d > "$TMP_ROOT/good.bin"
patched_signature() {
    local name="$1" offset="$2" bytes="$3" blob="$TMP_ROOT/blob"
    cp "$TMP_ROOT/good.bin" "$blob"
    printf '%b' "$bytes" | dd of="$blob" bs=1 seek="$offset" conv=notrunc 2>/dev/null
    { echo '-----BEGIN SSH SIGNATURE-----'; base64 -w 70 < "$blob"; echo '-----END SSH SIGNATURE-----'; } \
        > "$FIX/signatures/$name"
}
blob_size="$(wc -c < "$TMP_ROOT/good.bin")"
patched_signature no-pin $((blob_size - 5)) '\x01'
patched_signature no-touch $((blob_size - 5)) '\x04'
# The hash name "sha256" is the blob's first "sha256": the key type reads "sha2-nistp256".
hash_matches="$(grep -abo 'sha256' "$TMP_ROOT/good.bin")"
patched_signature sha512 "${hash_matches%%:*}" 'sha512'

KEY="$TMP_ROOT/key/lotro-desktop-release-main"
mkdir -p "$(dirname "$KEY")"
printf 'stub private key\n' > "$KEY"
GOOD_PUB="sk-ecdsa-sha2-nistp256@openssh.com ${SIGNER_BLOB} lotro-desktop-release-main"
printf '%s\n' "$GOOD_PUB" > "$KEY.pub"

# --- Stubs --------------------------------------------------------------------------------------
# STUB_FAIL           — the one call that fails: release-view, tag-ref, run-list, tag-list,
#                       release-list, run-download, release-download, release-upload, fetch,
#                       rev-parse, show-date or log
# STUB_RELEASE        — what `gh release view` prints (draft=… then the asset names)
# STUB_TAG_REF        — what the tag ref prints ("<type> <sha>")
# STUB_RUNS           — what `gh run list` prints, one run a line
# STUB_TAGS           — what the desktop-v tag list prints ("<ref> <type> <sha>" a line)
# STUB_SIGNED         — what the release list prints: "<tag> <signature asset>" a line
# STUB_ARTIFACT_DIR   — the folder `gh run download` copies from
# STUB_RELEASE_DIR    — the folder `gh release download` copies from
# STUB_MAIN           — the commits on main, oldest first; the last one is main's head
# STUB_SIGNERS        — "<sha>=<fixture>" pairs: the signers file at that commit
# STUB_SIGNATURE      — the file the stub ssh-keygen writes as the signature (missing: sign fails)
# STUB_VERIFY_FAIL    — `ssh-keygen -Y verify` exits 1
# STUB_FINGERPRINT_FAIL — `ssh-keygen -l` exits 1
# STUB_FINGERPRINT_FAIL_FOR — `ssh-keygen -l` exits 1 for this one key
# STUB_LOG            — what `git log` prints (printf %b; default: one plain commit)
# STUB_DATE           — what the previous release's date read prints (printf %b; default: a date)
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
printf 'gh %s\n' "$*" >> "$STUB_CALLS"
failing() { [ "${STUB_FAIL:-}" != "$1" ] || { echo "stub: $1 failed" >&2; exit 1; }; }
last_value_of() {
    local flag="$1" previous=""
    shift
    for argument in "$@"; do
        [ "$previous" != "$flag" ] || { printf '%s' "$argument"; return; }
        previous="$argument"
    done
}
case "$1 $2" in
    'release view') failing release-view; printf '%b\n' "$STUB_RELEASE" ;;
    'api repos/koniecdev/LotroKoniecDev/git/ref/tags/desktop-v0.2.0') failing tag-ref; printf '%s\n' "$STUB_TAG_REF" ;;
    'api repos/koniecdev/LotroKoniecDev/git/matching-refs/tags/desktop-v') failing tag-list; printf '%b\n' "$STUB_TAGS" ;;
    'api repos/koniecdev/LotroKoniecDev/releases') failing release-list; [ -z "$STUB_SIGNED" ] || printf '%b\n' "$STUB_SIGNED" ;;
    'run list') failing run-list; [ -z "$STUB_RUNS" ] || printf '%b\n' "$STUB_RUNS" ;;
    'run download')
        failing run-download
        dir="$(last_value_of --dir "$@")"
        mkdir -p "$dir" && cp "$STUB_ARTIFACT_DIR"/* "$dir"/
        ;;
    'release download')
        failing release-download
        dir="$(last_value_of --dir "$@")"
        mkdir -p "$dir" && cp "$STUB_RELEASE_DIR"/* "$dir"/
        ;;
    'release upload') failing release-upload; cp "$4" "$STUB_UPLOADED" ;;
    *) echo "stub gh: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
cat > "$BIN/git" <<'STUB'
#!/usr/bin/env bash
printf 'git %s\n' "$*" >> "$STUB_CALLS"
read -r -a main <<< "$STUB_MAIN"
position() {
    local index
    for index in "${!main[@]}"; do
        [ "${main[$index]}" != "$1" ] || { echo "$index"; return 0; }
    done
    return 1
}
signers_of() {
    for pair in $STUB_SIGNERS; do
        [ "${pair%%=*}" != "$1" ] || { printf '%s' "${pair#*=}"; return 0; }
    done
    return 1
}
case "$1" in
    fetch)
        [ "${STUB_FAIL:-}" != fetch ] || { echo 'stub: fetch failed' >&2; exit 1; }
        [ "$*" = 'fetch --quiet origin refs/heads/main' ] || { echo "stub git: fetch of '$*'" >&2; exit 1; }
        ;;
    rev-parse)
        [ "${STUB_FAIL:-}" != rev-parse ] || { echo 'stub: rev-parse failed' >&2; exit 1; }
        [ "$*" = 'rev-parse FETCH_HEAD' ] || { echo "stub git: rev-parse of '$*'" >&2; exit 1; }
        echo "${main[${#main[@]} - 1]}"
        ;;
    merge-base)
        ancestor="$(position "$3")" || exit 1
        descendant="$(position "$4")" || exit 1
        [ "$ancestor" -le "$descendant" ]
        ;;
    cat-file)
        # Every commit the test names exists in the checkout, on main or not: only the ancestor
        # question tells them apart.
        case "$3" in
            *'^{commit}') ;;
            *) signers_of "${3%%:*}" > /dev/null ;;
        esac
        ;;
    show)
        if [ "$2" = "-s" ]; then
            [ "${STUB_FAIL:-}" != show-date ] || { echo 'stub: show failed' >&2; exit 1; }
            printf '%b\n' "${STUB_DATE-2026-12-01}"
        else
            cat "$STUB_FIXTURES/signers/$(signers_of "${2%%:*}")"
        fi
        ;;
    log)
        [ "${STUB_FAIL:-}" != log ] || { echo 'stub: log failed' >&2; exit 1; }
        printf '%b' "${STUB_LOG-  1111111 2026-12-07 A change on main\n}"
        ;;
    *) echo "stub git: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
cat > "$BIN/ssh-keygen" <<'STUB'
#!/usr/bin/env bash
printf 'ssh-keygen %s\n' "$*" >> "$STUB_CALLS"
if [ "$1" = "-l" ]; then
    [ -z "${STUB_FINGERPRINT_FAIL:-}" ] || { echo 'stub: not a key' >&2; exit 1; }
    read -r _ blob name < "$3"
    [ "${STUB_FINGERPRINT_FAIL_FOR:-}" != "$blob" ] || { echo 'stub: not a key' >&2; exit 1; }
    echo "256 SHA256:fp-${blob} ${name} (ECDSA-SK)"
    exit 0
fi
case "$2" in
    sign)
        [ -f "$STUB_SIGNATURE" ] || { echo 'stub: the key did not sign' >&2; exit 1; }
        cp "$STUB_SIGNATURE" "${*: -1}.sig"
        ;;
    verify)
        cp "$4" "$STUB_ALLOWED"
        [ -z "${STUB_VERIFY_FAIL:-}" ]
        ;;
    *) echo "stub ssh-keygen: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
chmod +x "$BIN/gh" "$BIN/git" "$BIN/ssh-keygen"

# Signs version 0.2.0 with the test key; `VAR=value` arguments win, `--args …` replaces the arguments.
run_sign() {
    local arguments=(0.2.0 --key "$KEY")
    if [ "${1:-}" = "--args" ]; then
        shift
        arguments=()
        while [ "$#" -gt 0 ] && [ "$1" != "--" ]; do arguments+=("$1"); shift; done
        [ "${1:-}" != "--" ] || shift
    fi
    : > "$CALLS"
    rm -f "$UPLOADED" "$ALLOWED"
    LAST_STATUS=0
    env PATH="$BIN:$PATH" \
        STUB_CALLS="$CALLS" \
        STUB_UPLOADED="$UPLOADED" \
        STUB_ALLOWED="$ALLOWED" \
        STUB_FIXTURES="$FIX" \
        GH_REPO='koniecdev/LotroKoniecDev' \
        STUB_FAIL='' \
        STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig" \
        STUB_RELEASE="draft=false\n${INSTALLER}\n${CHECKSUM}" \
        STUB_TAG_REF="commit ${COMMIT}" \
        STUB_RUNS="47 https://github.com/koniecdev/LotroKoniecDev/actions/runs/47 2026-12-07T10:00:00Z" \
        STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
        STUB_ARTIFACT_DIR="$FIX/artifact" \
        STUB_RELEASE_DIR="$FIX/release" \
        STUB_MAIN="$OLDEST $OLDER $COMMIT" \
        STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key" \
        STUB_SIGNATURE="$FIX/signatures/good" \
        "$@" \
        bash "$SCRIPT" "${arguments[@]}" > "$OUT" 2> "$ERR" || LAST_STATUS=$?
}

expect_status() {
    [ "$LAST_STATUS" -eq "$1" ] || fail "expected exit $1, got $LAST_STATUS"
}

expect_refused() {
    expect_status 1
    grep -qF -- "$1" "$ERR" || fail "expected the reason: $1"
    [ ! -e "$UPLOADED" ] || fail 'a refused run must upload nothing'
}

expect_not_signed() {
    expect_refused "$1"
    grep -qF -- 'Not signed: ' "$ERR" || fail 'expected the "Not signed" prefix'
    if grep -qF -- 'ssh-keygen -Y sign' "$CALLS"; then
        fail 'a check before the touch must stop before ssh-keygen signs'
    fi
}

expect_not_uploaded() {
    expect_refused "$1"
    grep -qF -- 'Not uploaded: ' "$ERR" || fail 'expected the "Not uploaded" prefix'
}

# --- signs --------------------------------------------------------------------------------------

CASE='a release every check accepts'
run_sign
expect_status 0
cmp -s "$UPLOADED" "$FIX/signatures/good" || fail 'expected the new signature to be uploaded'
grep -qF -- "ssh-keygen -Y sign -f $KEY -n lotro-desktop-release -O hashalg=sha256 " "$CALLS" \
    || fail 'expected a SHA-256 signature in the release namespace'
grep -qE -- "^ssh-keygen -Y sign .*/release/${CHECKSUM}\$" "$CALLS" \
    || fail 'expected the compared copy of the .sha256 to be signed'
grep -qE -- "^gh release upload desktop-v0\.2\.0 .*/release/${CHECKSUM}\.sig --repo koniecdev/LotroKoniecDev\$" "$CALLS" \
    || fail 'expected one upload of the .sig, without --clobber'
grep -qxF -- "gh run list --repo koniecdev/LotroKoniecDev --workflow desktop-release.yml --event workflow_dispatch --branch main --commit ${COMMIT} --status success --limit 1000 --json databaseId,displayTitle,url,createdAt --jq .[] | select(.displayTitle == \"Desktop release 0.2.0\") | \"\\(.databaseId) \\(.url) \\(.createdAt)\"" "$CALLS" \
    || fail 'expected the run query to ask for one successful dispatch of this workflow on main, for this commit and title'
grep -qE -- "^gh run download 47 --repo koniecdev/LotroKoniecDev --name desktop-installer --dir " "$CALLS" \
    || fail 'expected the build artifact of that run'
grep -qxF -- 'git fetch --quiet origin refs/heads/main' "$CALLS" || fail 'expected the fetch of main by its full name'
grep -qxF -- "git show ${COMMIT}:src/Patcher/LotroKoniecDev.Application/Features/AppUpdating/desktop-release-signers.pub" "$CALLS" \
    || fail "expected the release's own signers file to be read"
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDER}, committed 2026-12-01)." "$OUT" \
    || fail 'expected the lists to name their start tag, commit and date'
grep -qxF -- "Installer SHA-256: $(cut -d ' ' -f 1 "$FIX/release/$CHECKSUM")" "$OUT" \
    || fail 'expected the installer hash, to compare with the MATCH line of the owner'"'"'s signing script'
grep -qF -- 'Commits since desktop-v0.1.0:' "$OUT" || fail 'expected the commit list'
grep -qF -- 'A change on main' "$OUT" || fail 'expected the commits'
grep -qF -- 'can be moved by anyone with write access' "$OUT" || fail 'expected the warning that a tag can move'
grep -qF -- 'that this is the last release you signed.' "$OUT" || fail 'expected the ask to check the start'
grep -qF -- 'stop now (Ctrl-C) and do not' "$OUT" || fail 'expected the ask to stop on a key or commit that is not yours'
grep -qF -- "git log --no-show-signature --format=  %h %cs %s ${OLDER}..${COMMIT}" "$CALLS" || fail 'expected the range from the previous release'
grep -qF -- 'Keys in the signers file of desktop-v0.2.0 (2), compared with desktop-v0.1.0:' "$OUT" \
    || fail 'expected the number of keys and what they are compared with'
grep -qxF -- "  256 SHA256:fp-${SIGNER_BLOB} main (ECDSA-SK)" "$OUT" || fail 'expected each key by its fingerprint'
grep -qF -- '<- NEW' "$OUT" && fail 'a key an earlier release trusts is not new'
grep -qF -- '<- DROPPED' "$OUT" && fail 'a release that keeps every key drops none'
pass 'it signs the compared .sha256 over SHA-256, shows the keys and the changes, and uploads'

CASE='allowed signers'
run_sign
expect_status 0
[ "$(cat "$ALLOWED")" = "desktop-release-signer namespaces=\"lotro-desktop-release\" sk-ecdsa-sha2-nistp256@openssh.com ${SIGNER_BLOB}
desktop-release-signer namespaces=\"lotro-desktop-release\" sk-ecdsa-sha2-nistp256@openssh.com ${OTHER_SIGNER_BLOB}" ] \
    || fail 'expected the release signers, comment lines left out, as the allowed signers'
pass 'the signature is checked against the release signers, read as the app reads them'

CASE='a signers file with no final newline'
run_sign STUB_SIGNERS="${COMMIT}=no-final-newline ${OLDER}=no-final-newline"
expect_status 0
grep -qF -- " ${SIGNER_BLOB}" "$ALLOWED" || fail 'expected the last key to count'
pass 'the last key of a file with no final line feed still counts'

CASE='a .pub with no final newline'
printf '%s' "$GOOD_PUB" > "$KEY.pub"
run_sign
printf '%s\n' "$GOOD_PUB" > "$KEY.pub"
expect_status 0
pass 'a public key file with no final line feed is read'

CASE='a key swapped under the same name'
run_sign STUB_SIGNERS="${COMMIT}=spare-swapped ${OLDER}=trusts-key"
expect_status 0
grep -qxF -- "  256 SHA256:fp-swapped-test-signer spare (ECDSA-SK)   <- NEW" "$OUT" \
    || fail 'expected the swapped key marked NEW, whatever its name'
grep -qxF -- "  256 SHA256:fp-${SIGNER_BLOB} main (ECDSA-SK)" "$OUT" || fail 'expected the old key without a mark'
pass 'a key the previous release did not trust is marked NEW, even under an old name'

for extra in "refs/tags/desktop-v0.0.5 commit ${OLDEST}" "refs/tags/desktop-v0.3.0 commit ${OLDEST}"; do
    CASE="a swapped key and an extra tag '${extra%% *}'"
    # The extra tag is signed too, so only the version order keeps it from being the previous release.
    run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\n${extra}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
        STUB_SIGNERS="${COMMIT}=spare-swapped ${OLDER}=trusts-key ${OLDEST}=spare-swapped" \
        STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.0.5 LotroPoPolsku-Setup-0.0.5.exe.sha256.sig\ndesktop-v0.3.0 LotroPoPolsku-Setup-0.3.0.exe.sha256.sig"
    expect_status 0
    grep -qxF -- "  256 SHA256:fp-swapped-test-signer spare (ECDSA-SK)   <- NEW" "$OUT" \
        || fail 'a tag other than the previous release must not hide the mark'
    grep -qF -- "Previous release: desktop-v0.1.0 (${OLDER}" "$OUT" || fail 'expected the highest lower release as the start'
    pass 'only the previous release decides what is NEW, so an added tag cannot hide a key'
done

CASE='a key the previous release held only as a longer key'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=longer-spare"
expect_status 0
grep -qxF -- "  256 SHA256:fp-${OTHER_SIGNER_BLOB} spare (ECDSA-SK)   <- NEW" "$OUT" \
    || fail 'expected the key marked NEW: keys are compared whole'
pass 'the NEW mark compares whole keys, not parts of longer ones'

CASE='a swapped key, previous release without signers'
run_sign STUB_SIGNERS="${COMMIT}=spare-swapped"
expect_status 0
grep -qF -- 'desktop-v0.1.0 has no signers file to' "$OUT" || fail 'expected the notice that nothing was compared'
grep -qF -- '<- NEW' "$OUT" && fail 'with nothing to compare, no key is marked'
pass 'with no signers file in the previous release, the script says it compared nothing'

CASE='first release'
run_sign STUB_TAGS="refs/tags/desktop-v0.2.0 commit ${COMMIT}"
expect_status 0
grep -qF -- 'GitHub shows no earlier signed desktop release' "$OUT" || fail 'expected the first-release line'
grep -qF -- 'There is no earlier signed release to compare' "$OUT" || fail 'expected the notice that nothing was compared'
grep -qF -- 'Commits since' "$OUT" && fail 'with no earlier release, there is no commit list'
grep -qF -- '<- NEW' "$OUT" && fail 'with no earlier release, no key is marked new'
pass 'the first release has no earlier one to compare with and still signs'

CASE='the previous release is the highest one below'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.10 commit ${OLDER}\nrefs/tags/desktop-v0.1.9 commit ${OLDEST}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key"
expect_status 0
grep -qF -- 'Commits since desktop-v0.1.10' "$OUT" || fail 'expected version order, 0.1.10 above 0.1.9'
pass 'the commit list starts at the highest earlier version, in version order'

CASE='an empty commit list'
run_sign STUB_LOG=''
expect_status 0
grep -qF -- '  (none: both releases were built from the same commit, or the previous tag was moved)' "$OUT" \
    || fail 'expected the empty list to say why it can be empty'
pass 'an empty commit list says why it can be empty'

CASE='main is ahead of the release'
NEWER='5555555555555555555555555555555555555555'
run_sign STUB_MAIN="$OLDEST $OLDER $COMMIT $NEWER" STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${NEWER}=lacks-key"
expect_status 0
grep -qF -- " ${SIGNER_BLOB}" "$ALLOWED" || fail "expected the release's own signers, not main's head"
pass "the keys are read at the release's commit, whatever main holds now"

CASE='the previous release was never signed'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=spare-swapped ${OLDER}=spare-swapped ${OLDEST}=trusts-key"
expect_status 0
grep -qF -- 'Skipped as never signed: desktop-v0.1.1.' "$OUT" || fail 'expected the unsigned release named'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the lists to start at the last signed release'
grep -qxF -- "  256 SHA256:fp-swapped-test-signer spare (ECDSA-SK)   <- NEW" "$OUT" \
    || fail 'an unsigned release in between must not hide a swapped key'
pass 'the lists start at the last signed release, and an unsigned one in between is named'

CASE='a key the release dropped'
run_sign STUB_SIGNERS="${COMMIT}=main-only ${OLDER}=trusts-key"
expect_status 0
grep -qxF -- "  256 SHA256:fp-${OTHER_SIGNER_BLOB} spare (ECDSA-SK)   <- DROPPED" "$OUT" \
    || fail 'expected the key the previous release trusted and this one dropped'
grep -qxF -- "  256 SHA256:fp-${SIGNER_BLOB} main (ECDSA-SK)" "$OUT" || fail 'a key the release kept has no mark'
[ "$(grep -cF -- '<- DROPPED' "$OUT")" -eq 1 ] || fail 'only the dropped key is marked DROPPED'
pass 'a key the release no longer trusts is shown as DROPPED'

CASE='a dropped key whose name has control bytes'
run_sign STUB_SIGNERS="${COMMIT}=main-only ${OLDER}=control-byte-name"
expect_status 0
grep -qxF -- "  256 SHA256:fp-${OTHER_SIGNER_BLOB} spare?[1A (ECDSA-SK)   <- DROPPED" "$OUT" \
    || fail 'expected the control byte of the dropped key shown as ?'
LC_ALL=C grep -q $'\033' "$OUT" && fail 'no escape byte may reach the screen'
pass 'the name of a dropped key cannot move the cursor either'

CASE='a dropped key the release holds only as a longer key'
run_sign STUB_SIGNERS="${COMMIT}=longer-spare ${OLDER}=trusts-key"
expect_status 0
grep -qxF -- "  256 SHA256:fp-${OTHER_SIGNER_BLOB} spare (ECDSA-SK)   <- DROPPED" "$OUT" \
    || fail 'expected the key marked DROPPED: keys are compared whole'
pass 'the DROPPED mark compares whole keys'

CASE='a dropped key the script cannot read'
run_sign STUB_SIGNERS="${COMMIT}=main-only ${OLDER}=trusts-key" STUB_FINGERPRINT_FAIL_FOR="$OTHER_SIGNER_BLOB"
expect_not_signed 'a key in the signers file of desktop-v0.1.0 could not be read.'
pass "a previous release's key ssh-keygen cannot read stops the signing"

CASE='a signature asset under another name'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.1 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig"
expect_status 0
grep -qF -- 'Skipped as never signed: desktop-v0.1.1.' "$OUT" || fail 'only the exact signature name counts'
pass "a .sig under another version's name does not make a release signed"

CASE='tags that are not desktop versions'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-v0.1.9-rc1 commit ${ELSEWHERE}\nrefs/tags/desktop-vlatest commit ${ELSEWHERE}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}"
expect_status 0
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDER}" "$OUT" || fail 'expected the tags off the version grammar to be ignored'
pass 'a tag off the version grammar is ignored, even off main'

CASE="an earlier release that was never signed does not trust the key"
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=lacks-key ${OLDEST}=trusts-key"
expect_not_signed "desktop-v0.1.1 does not trust this key"
pass "a release that was never signed must trust the key too: it was published, so someone may have installed it by hand"

CASE='a release from before signing is still the previous one'
run_sign STUB_SIGNED='' STUB_SIGNERS="${COMMIT}=trusts-key"
expect_status 0
grep -qF -- 'the last release you published before signing started.' "$OUT" || fail 'expected the ask that fits a release from before signing'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDER}" "$OUT" || fail 'expected a release with no signers file to count'
grep -qF -- 'Skipped' "$OUT" && fail 'a release from before signing is not unsigned'
pass 'a release from before signing keeps its place as the previous one'

CASE='a key name with control bytes'
run_sign STUB_SIGNERS="${COMMIT}=control-byte-name ${OLDER}=trusts-key"
expect_status 0
grep -qxF -- "  256 SHA256:fp-${OTHER_SIGNER_BLOB} spare?[1A (ECDSA-SK)" "$OUT" || fail 'expected the control byte shown as ?'
LC_ALL=C grep -q $'\033' "$OUT" && fail 'no escape byte may reach the screen'
pass 'a key name cannot move the cursor either'

CASE='a commit subject with control bytes'
run_sign STUB_LOG='  1111111 2026-12-07 Fix\033[1A\033[2K a typo\r in the docs \303\251\n'
expect_status 0
grep -qF -- '  1111111 2026-12-07 Fix?[1A?[2K a typo? in the docs ??' "$OUT" \
    || fail 'expected every control byte and high byte shown as ?'
LC_ALL=C grep -q $'[\033\r\200-\377]' "$OUT" && fail 'no escape, carriage return or high byte may reach the screen'
pass 'a commit subject cannot move the cursor or rewrite the lists'

CASE='an older release without signers'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key"
expect_status 0
pass 'a release from before signing existed checks nothing, so it does not block the key'

# --- usage --------------------------------------------------------------------------------------

for arguments in '' '0.2.0' '0.2.0 --key' "0.2.0 --file $KEY" "0.0.0 --key $KEY" "02.0.0 --key $KEY" "v0.2.0 --key $KEY" \
                 "0.2.0 --key $TMP_ROOT/missing" "0.2.0 --key $KEY extra"; do
    CASE="arguments '${arguments}'"
    # shellcheck disable=SC2086
    run_sign --args $arguments --
    expect_status 2
    [ ! -s "$CALLS" ] || fail 'a usage error must call nothing'
    pass 'bad arguments are a usage error (exit 2), before any call'
done

for pub in '' 'sk-ecdsa-sha2-nistp256@openssh.com' 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5 x' '# sk-ecdsa-sha2-nistp256@openssh.com x y' \
           "${GOOD_PUB}\nsk-ecdsa-sha2-nistp256@openssh.com ${OTHER_SIGNER_BLOB} spare"; do
    CASE="public key '${pub}'"
    printf '%b\n' "$pub" > "$KEY.pub"
    run_sign
    printf '%s\n' "$GOOD_PUB" > "$KEY.pub"
    expect_status 2
    [ ! -s "$CALLS" ] || fail 'a usage error must call nothing'
    pass 'a .pub without one sk-ecdsa P-256 key is a usage error'
done

CASE='no public key'
mv "$KEY.pub" "$KEY.pub.away"
run_sign
mv "$KEY.pub.away" "$KEY.pub"
expect_status 2
pass 'a key without its .pub is a usage error'

# --- refused before the touch -------------------------------------------------------------------

CASE='draft'
run_sign STUB_RELEASE="draft=true\n${INSTALLER}\n${CHECKSUM}"
expect_not_signed 'is a draft or has no release'
pass 'a draft is not signed'

CASE='no installer'
run_sign STUB_RELEASE="draft=false\n${CHECKSUM}"
expect_not_signed "has no ${INSTALLER}"
pass 'a release without its installer is not signed'

CASE='no checksum'
run_sign STUB_RELEASE="draft=false\n${INSTALLER}"
expect_not_signed "has no ${CHECKSUM}"
pass 'a release without its .sha256 is not signed'

CASE='signed already'
run_sign STUB_RELEASE="draft=false\n${INSTALLER}\n${CHECKSUM}\n${CHECKSUM}.sig"
expect_not_signed "already has ${CHECKSUM}.sig"
pass 'a release with a signature is not signed again'

CASE='annotated tag'
run_sign STUB_TAG_REF="tag ${COMMIT}"
expect_not_signed 'points at a tag, not at a commit'
pass 'a tag the release job did not make is refused'

CASE='commit off main'
run_sign STUB_TAG_REF="commit ${ELSEWHERE}"
expect_not_signed "the commit ${ELSEWHERE} of desktop-v0.2.0 is not on main"
pass 'a release built from a commit off main is refused'

CASE='no run'
run_sign STUB_RUNS=''
expect_not_signed 'no successful "Desktop release 0.2.0" run built'
pass 'a release no successful run built is refused'

CASE='two runs'
run_sign STUB_RUNS='47 https://x/47 2026-12-07T10:00:00Z\n48 https://x/48 2026-12-07T11:00:00Z'
expect_not_signed 'more than one successful'
pass 'two runs for one release are refused'

CASE='artifact gone'
run_sign STUB_FAIL=run-download
expect_not_signed 'After 14 days it is gone: cut a new version.'
pass 'a build whose artifact expired is refused, with the way out'

CASE='build without checksum'
run_sign STUB_ARTIFACT_DIR="$FIX/artifact-no-checksum"
expect_not_signed "the build of run 47 has no ${CHECKSUM}"
pass 'a build with no .sha256 is refused'

CASE='checksum swapped'
mkdir -p "$TMP_ROOT/swapped-release"
cp "$FIX/release/$INSTALLER" "$TMP_ROOT/swapped-release/"
printf '%064d  %s\n' 0 "$INSTALLER" > "$TMP_ROOT/swapped-release/$CHECKSUM"
run_sign STUB_RELEASE_DIR="$TMP_ROOT/swapped-release"
expect_not_signed 'is not the one in the artifact of run 47'
pass 'a .sha256 that is not the built one is refused'

CASE='installer swapped'
mkdir -p "$TMP_ROOT/swapped-installer"
cp "$FIX/tampered-installer" "$TMP_ROOT/swapped-installer/$INSTALLER"
cp "$FIX/release/$CHECKSUM" "$TMP_ROOT/swapped-installer/"
run_sign STUB_RELEASE_DIR="$TMP_ROOT/swapped-installer"
expect_not_signed "does not match its ${CHECKSUM}"
pass 'an installer that does not match the .sha256 is refused'

CASE='a checksum file with a broken extra line'
mkdir -p "$TMP_ROOT/extra-line-release" "$TMP_ROOT/extra-line-artifact"
cp "$FIX/release/$INSTALLER" "$TMP_ROOT/extra-line-release/"
{ cat "$FIX/release/$CHECKSUM"; echo 'not a checksum line'; } > "$TMP_ROOT/extra-line-release/$CHECKSUM"
cp "$TMP_ROOT/extra-line-release/$CHECKSUM" "$TMP_ROOT/extra-line-artifact/$CHECKSUM"
run_sign STUB_RELEASE_DIR="$TMP_ROOT/extra-line-release" STUB_ARTIFACT_DIR="$TMP_ROOT/extra-line-artifact"
expect_not_signed "does not match its ${CHECKSUM}"
pass 'a .sha256 with a line sha256sum cannot read is refused, even when the build has it too'

CASE='the tag list lacks the release'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}"
expect_not_signed "does not show desktop-v0.2.0 at ${COMMIT}"
pass 'a tag list without the release stops the signing'

CASE='the tag list shows the release elsewhere'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${OLDER}"
expect_not_signed "does not show desktop-v0.2.0 at ${COMMIT}"
pass 'a tag list that disagrees with the tag stops the signing'

CASE='an older release does not trust the key'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=lacks-key"
expect_not_signed 'desktop-v0.1.0 does not trust this key'
pass 'a key an installed version does not trust is refused, so no app is stranded'

CASE='an older release has the key only in a comment'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=key-only-in-a-comment"
expect_not_signed 'desktop-v0.1.0 does not trust this key'
pass 'a key in a comment line is not trusted, as the app reads it'

CASE='an older release has the key only in a comment with no space'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=key-in-a-comment-without-a-space"
expect_not_signed 'desktop-v0.1.0 does not trust this key'
pass 'a line that starts with # is a comment, with or without a space'

CASE='an older release has only a longer key'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=a-longer-key"
expect_not_signed 'desktop-v0.1.0 does not trust this key'
pass 'a key is compared whole, not as a part of a longer one'

CASE='a tag off main'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${ELSEWHERE}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}"
expect_not_signed "the tag desktop-v0.1.0 points at ${ELSEWHERE}, which is not on main"
pass 'a desktop-v tag on a commit that exists but is not on main stops the signing'

CASE='the release has no signers file'
run_sign STUB_SIGNERS="${OLDER}=trusts-key"
expect_not_signed 'was built from a commit with no signers file'
pass 'a release no app could verify is not signed'

CASE='the release does not trust the key'
run_sign STUB_SIGNERS="${COMMIT}=lacks-key"
expect_not_signed 'desktop-v0.2.0 does not trust this key. Sign with a key every release trusts (ADR-0080).'
pass 'a key the release itself does not trust is refused'

CASE='a key the script cannot read'
run_sign STUB_FINGERPRINT_FAIL=1
expect_not_signed 'a key in the signers file of desktop-v0.2.0 could not be read.'
pass 'a signers file with a key ssh-keygen cannot read stops the signing'

for failing in release-view:'the release desktop-v0.2.0 could not be read.' \
               tag-ref:'the tag desktop-v0.2.0 could not be read.' \
               fetch:'main could not be fetched.' \
               run-list:'the release runs could not be read.' \
               release-download:'the files of desktop-v0.2.0 could not be downloaded.' \
               tag-list:'the list of desktop-v tags could not be read.' \
               release-list:'the list of releases could not be read.' \
               rev-parse:'the fetched main could not be read.' \
               show-date:"the commit ${OLDER} could not be read." \
               log:'the commits since desktop-v0.1.0 could not be read.'; do
    CASE="${failing%%:*} fails"
    run_sign STUB_FAIL="${failing%%:*}"
    expect_not_signed "${failing#*:}"
    pass 'a read that fails stops the signing before the touch'
done

# --- refused after the touch --------------------------------------------------------------------

CASE='the key did not sign'
run_sign STUB_SIGNATURE="$TMP_ROOT/no-such-signature"
expect_refused 'Not signed: ssh-keygen did not sign.'
pass 'a failed signing uploads nothing'

CASE='verify fails'
run_sign STUB_VERIFY_FAIL=1
expect_not_uploaded "does not verify against desktop-v0.2.0's signers file"
pass 'a signature that does not verify is not uploaded'

CASE='unreadable signature'
run_sign STUB_SIGNATURE="$FIX/signatures/unreadable"
expect_not_uploaded 'the new signature could not be read.'
pass 'a signature the script cannot read is not uploaded'

CASE='sha512'
run_sign STUB_SIGNATURE="$FIX/signatures/sha512"
expect_not_uploaded 'the app accepts only sha256'
pass "ssh-keygen's sha512 default is caught before the upload"

CASE='no PIN'
run_sign STUB_SIGNATURE="$FIX/signatures/no-pin"
expect_not_uploaded 'did not record both the touch and the PIN (flags 1)'
pass 'a signature made without the PIN is not uploaded'

CASE='no touch'
run_sign STUB_SIGNATURE="$FIX/signatures/no-touch"
expect_not_uploaded 'did not record both the touch and the PIN (flags 4)'
pass 'a signature made without a touch is not uploaded'

CASE='upload fails'
run_sign STUB_FAIL=release-upload
expect_not_uploaded 'the signature could not be uploaded. Check the release on GitHub'
pass 'a failed upload says so and how to go on'

CASE="an earlier annotated tag"
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 tag ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}"
expect_not_signed "the tag desktop-v0.1.0 points at a tag, not at a commit"
pass "a desktop-v tag the release job did not make stops the signing"

CASE="a higher annotated tag"
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}\nrefs/tags/desktop-v0.3.0 tag ${OLDER}"
expect_not_signed "the tag desktop-v0.3.0 points at a tag, not at a commit"
pass "a higher desktop-v tag the release job did not make stops the signing too"

CASE="an annotated tag off the version grammar"
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-vlatest tag ${ELSEWHERE}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}"
expect_status 0
pass "an annotated tag no app reads is ignored"

CASE="a date read that prints control bytes"
run_sign STUB_DATE='tag desktop-v0.1.0\nx\033[2J\033[HPrevious release: desktop-v0.0.9.\033[8m\r\n2026-12-01'
expect_status 0
LC_ALL=C grep -q $'[\033\r]' "$OUT" && fail "no escape byte or carriage return may reach the screen"
grep -qF -- "x?[2J?[HPrevious release: desktop-v0.0.9.?[8m?" "$OUT" || fail "expected the control bytes shown as ?"
pass "the previous release line is plain text too"

CASE="a higher release does not trust the key"
HIGHER="5555555555555555555555555555555555555555"
run_sign STUB_MAIN="$OLDEST $OLDER $COMMIT $HIGHER" \
    STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}\nrefs/tags/desktop-v0.3.0 commit ${HIGHER}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${HIGHER}=lacks-key"
expect_not_signed "desktop-v0.3.0 does not trust this key"
pass "a key a higher release does not trust is refused too"

CASE="a higher tag off main"
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}\nrefs/tags/desktop-v0.3.0 commit ${ELSEWHERE}"
expect_not_signed "the tag desktop-v0.3.0 points at ${ELSEWHERE}, which is not on main"
pass "a higher desktop-v tag off main stops the signing too"

printf '\nAll %d sign-desktop-release case(s) passed.\n' "$cases"
