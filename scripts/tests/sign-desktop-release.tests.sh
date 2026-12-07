#!/usr/bin/env bash
# Test suite for scripts/sign-desktop-release.sh (ADR-0080), the maintainer's signing of a desktop
# release with the hardware key.
#
# Each case runs the script with STUB `gh`, `git` and `ssh-keygen` first on PATH, so no network, no
# repo and no key is needed. The stub ssh-keygen "signs" by copying a prepared signature: a real one
# that the maintainer's key made, or a copy of it with one field changed, so the script's own reading
# of the hash algorithm and the flags runs on real bytes. pr-verify and CI run this with the other
# self-tests, all at the same time (#1622).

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
mkdir -p "$FIX/release" "$FIX/artifact" "$FIX/signers" "$FIX/signatures"
printf 'installer bytes' > "$FIX/release/$INSTALLER"
(cd "$FIX/release" && sha256sum "$INSTALLER" > "$CHECKSUM")
cp "$FIX/release/$CHECKSUM" "$FIX/artifact/$CHECKSUM"
printf 'other installer bytes' > "$FIX/tampered-installer"

printf '# signers\nsk-ecdsa-sha2-nistp256@openssh.com %s main\nsk-ecdsa-sha2-nistp256@openssh.com %s spare\n' \
    "$SIGNER_BLOB" "$OTHER_SIGNER_BLOB" > "$FIX/signers/trusts-key"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s spare\n' "$OTHER_SIGNER_BLOB" > "$FIX/signers/lacks-key"

printf '%s\n' "$REAL_SIGNATURE" > "$FIX/signatures/good"

# Writes a copy of the real signature with the bytes at one offset replaced.
patched_signature() {
    local name="$1" offset="$2" bytes="$3" blob="$TMP_ROOT/blob"
    sed '1d;$d' "$FIX/signatures/good" | tr -d '\n' | base64 -d > "$blob"
    printf '%b' "$bytes" | dd of="$blob" bs=1 seek="$offset" conv=notrunc 2>/dev/null
    { echo '-----BEGIN SSH SIGNATURE-----'; base64 -w 70 < "$blob"; echo '-----END SSH SIGNATURE-----'; } \
        > "$FIX/signatures/$name"
}
blob_size="$(sed '1d;$d' "$FIX/signatures/good" | tr -d '\n' | base64 -d | wc -c)"
patched_signature no-pin $((blob_size - 5)) '\x01'
patched_signature no-touch $((blob_size - 5)) '\x04'
# The hash name "sha256" sits right before the signature string: 6 bytes, then a 4-byte length.
sed '1d;$d' "$FIX/signatures/good" | tr -d '\n' | base64 -d > "$TMP_ROOT/good.bin"
hash_matches="$(grep -abo 'sha256' "$TMP_ROOT/good.bin")"
hash_offset="${hash_matches%%:*}"
patched_signature sha512 "$hash_offset" 'sha512'

KEY="$TMP_ROOT/key/lotro-desktop-release-main"
mkdir -p "$(dirname "$KEY")"
printf 'stub private key\n' > "$KEY"
printf 'sk-ecdsa-sha2-nistp256@openssh.com %s lotro-desktop-release-main\n' "$SIGNER_BLOB" > "$KEY.pub"

# --- Stubs --------------------------------------------------------------------------------------
# STUB_RELEASE        — what `gh release view` prints (draft=… then the asset names)
# STUB_TAG_REF        — what the tag ref prints ("<type> <sha>")
# STUB_RUNS           — what `gh run list` prints, one run a line
# STUB_TAGS           — what the desktop-v tag list prints ("<ref> <sha>" a line)
# STUB_ARTIFACT_DIR   — the folder `gh run download` copies from (missing: the download fails)
# STUB_RELEASE_DIR    — the folder `gh release download` copies from
# STUB_MAIN           — the commits on main, space separated
# STUB_SIGNERS        — "<sha>=<fixture>" pairs: the signers file at that commit
# STUB_SIGNATURE      — the file the stub ssh-keygen writes as the signature (missing: sign fails)
# STUB_VERIFY_FAIL    — `ssh-keygen -Y verify` exits 1
BIN="$TMP_ROOT/bin"
mkdir -p "$BIN"
cat > "$BIN/gh" <<'STUB'
#!/usr/bin/env bash
printf 'gh %s\n' "$*" >> "$STUB_CALLS"
last_value_of() {
    local flag="$1" previous=""
    shift
    for argument in "$@"; do
        [ "$previous" != "$flag" ] || { printf '%s' "$argument"; return; }
        previous="$argument"
    done
}
case "$1 $2" in
    'release view') printf '%b\n' "$STUB_RELEASE" ;;
    'api repos/koniecdev/LotroKoniecDev/git/ref/tags/desktop-v0.2.0') printf '%s\n' "$STUB_TAG_REF" ;;
    'api repos/koniecdev/LotroKoniecDev/git/matching-refs/tags/desktop-v') printf '%b\n' "$STUB_TAGS" ;;
    'run list') [ -z "$STUB_RUNS" ] || printf '%b\n' "$STUB_RUNS" ;;
    'run download')
        [ -d "$STUB_ARTIFACT_DIR" ] || { echo 'stub: no artifact' >&2; exit 1; }
        dir="$(last_value_of --dir "$@")"
        mkdir -p "$dir" && cp "$STUB_ARTIFACT_DIR"/* "$dir"/
        ;;
    'release download')
        dir="$(last_value_of --dir "$@")"
        mkdir -p "$dir" && cp "$STUB_RELEASE_DIR"/* "$dir"/
        ;;
    'release upload') cp "$4" "$STUB_UPLOADED" ;;
    *) echo "stub gh: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
cat > "$BIN/git" <<'STUB'
#!/usr/bin/env bash
printf 'git %s\n' "$*" >> "$STUB_CALLS"
on_main() { [[ " $STUB_MAIN " == *" $1 "* ]]; }
signers_of() {
    for pair in $STUB_SIGNERS; do
        [ "${pair%%=*}" != "$1" ] || { printf '%s' "${pair#*=}"; return 0; }
    done
    return 1
}
case "$1" in
    fetch) ;;
    rev-parse) echo 'ffffffffffffffffffffffffffffffffffffffff' ;;
    merge-base) on_main "$3" ;;
    cat-file)
        case "$3" in
            *'^{commit}') on_main "${3%^\{commit\}}" ;;
            *:*) signers_of "${3%%:*}" > /dev/null ;;
        esac
        ;;
    show) cat "$STUB_FIXTURES/signers/$(signers_of "${2%%:*}")" ;;
    log) echo '  1111111 2026-12-07 A change on main' ;;
    *) echo "stub git: unexpected call '$*'" >&2; exit 1 ;;
esac
STUB
cat > "$BIN/ssh-keygen" <<'STUB'
#!/usr/bin/env bash
printf 'ssh-keygen %s\n' "$*" >> "$STUB_CALLS"
case "$2" in
    sign)
        [ -f "$STUB_SIGNATURE" ] || { echo 'stub: the key did not sign' >&2; exit 1; }
        cp "$STUB_SIGNATURE" "${*: -1}.sig"
        ;;
    verify) [ -z "${STUB_VERIFY_FAIL:-}" ] ;;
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
    rm -f "$UPLOADED"
    LAST_STATUS=0
    env PATH="$BIN:$PATH" \
        STUB_CALLS="$CALLS" \
        STUB_UPLOADED="$UPLOADED" \
        STUB_FIXTURES="$FIX" \
        STUB_RELEASE="draft=false\n${INSTALLER}\n${CHECKSUM}" \
        STUB_TAG_REF="commit ${COMMIT}" \
        STUB_RUNS="47 https://github.com/koniecdev/LotroKoniecDev/actions/runs/47 2026-12-07T10:00:00Z" \
        STUB_TAGS="refs/tags/desktop-v0.1.0 ${OLDER}\nrefs/tags/desktop-v0.2.0 ${COMMIT}" \
        STUB_ARTIFACT_DIR="$FIX/artifact" \
        STUB_RELEASE_DIR="$FIX/release" \
        STUB_MAIN="$COMMIT $OLDER $OLDEST" \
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
    if grep -qF -- 'ssh-keygen -Y sign' "$CALLS"; then
        fail 'a check before the touch must stop before ssh-keygen signs'
    fi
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
grep -qF -- 'Changes since desktop-v0.1.0:' "$OUT" || fail 'expected the commits since the previous release'
grep -qF -- 'A change on main' "$OUT" || fail 'expected the commit list'
grep -qF -- "git log --format=  %h %cs %s ${OLDER}..${COMMIT}" "$CALLS" || fail 'expected the range from the previous release'
pass 'it signs the compared .sha256 over SHA-256, shows the changes since the last release and uploads'

CASE='first release'
run_sign STUB_TAGS="refs/tags/desktop-v0.2.0 ${COMMIT}"
expect_status 0
grep -qF -- 'This is the first desktop release' "$OUT" || fail 'expected the first-release line'
pass 'the first release has no earlier one to compare with and still signs'

CASE='the previous release is the highest one below'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 ${OLDEST}\nrefs/tags/desktop-v0.1.10 ${OLDER}\nrefs/tags/desktop-v0.1.9 ${OLDEST}\nrefs/tags/desktop-v0.2.0 ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key"
expect_status 0
grep -qF -- 'Changes since desktop-v0.1.10:' "$OUT" || fail 'expected version order, 0.1.10 above 0.1.9'
pass 'the commit list starts at the highest earlier version, in version order'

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

CASE='no public key'
mv "$KEY.pub" "$KEY.pub.away"
run_sign
mv "$KEY.pub.away" "$KEY.pub"
expect_status 2
pass 'a key without its .pub is a usage error'

CASE='a key of another type'
cp "$KEY.pub" "$TMP_ROOT/pub.backup"
printf 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5 x\n' > "$KEY.pub"
run_sign
cp "$TMP_ROOT/pub.backup" "$KEY.pub"
expect_status 2
pass 'only an sk-ecdsa P-256 key signs'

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
run_sign STUB_ARTIFACT_DIR="$TMP_ROOT/no-such-folder"
expect_not_signed 'After 14 days it is gone: cut a new version.'
pass 'a build whose artifact expired is refused, with the way out'

CASE='checksum swapped'
mkdir -p "$TMP_ROOT/swapped-release"
cp "$FIX/release/$INSTALLER" "$TMP_ROOT/swapped-release/"
printf '%064d  %s\n' 0 "$INSTALLER" > "$TMP_ROOT/swapped-release/$CHECKSUM"
run_sign STUB_RELEASE_DIR="$TMP_ROOT/swapped-release"
expect_not_signed 'is not the one run 47 built'
pass 'a .sha256 that is not the built one is refused'

CASE='installer swapped'
mkdir -p "$TMP_ROOT/swapped-installer"
cp "$FIX/tampered-installer" "$TMP_ROOT/swapped-installer/$INSTALLER"
cp "$FIX/release/$CHECKSUM" "$TMP_ROOT/swapped-installer/"
run_sign STUB_RELEASE_DIR="$TMP_ROOT/swapped-installer"
expect_not_signed "does not match its ${CHECKSUM}"
pass 'an installer that does not match the .sha256 is refused'

CASE='an older release does not trust the key'
run_sign STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=lacks-key"
expect_not_signed 'desktop-v0.1.0 does not trust this key'
pass 'a key an installed version does not trust is refused, so no app is stranded'

CASE='a tag off main'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 ${ELSEWHERE}\nrefs/tags/desktop-v0.2.0 ${COMMIT}"
expect_not_signed "the tag desktop-v0.1.0 points at ${ELSEWHERE}, which is not on main"
pass 'a desktop-v tag off main stops the signing'

CASE='the release has no signers file'
run_sign STUB_SIGNERS="${OLDER}=trusts-key"
expect_not_signed 'was built from a commit with no signers file'
pass 'a release no app could verify is not signed'

CASE='the release does not trust the key'
run_sign STUB_SIGNERS="${COMMIT}=lacks-key"
expect_not_signed 'does not trust this key'
pass 'a key the release itself does not trust is refused'

# --- refused after the touch --------------------------------------------------------------------

CASE='the key did not sign'
run_sign STUB_SIGNATURE="$TMP_ROOT/no-such-signature"
expect_refused 'ssh-keygen did not sign.'
pass 'a failed signing uploads nothing'

CASE='verify fails'
run_sign STUB_VERIFY_FAIL=1
expect_refused "does not verify against desktop-v0.2.0's signers file"
pass 'a signature that does not verify is not uploaded'

CASE='sha512'
run_sign STUB_SIGNATURE="$FIX/signatures/sha512"
expect_refused 'the app accepts only sha256'
pass "ssh-keygen's sha512 default is caught before the upload"

CASE='no PIN'
run_sign STUB_SIGNATURE="$FIX/signatures/no-pin"
expect_refused 'did not record both the touch and the PIN (flags 1)'
pass 'a signature made without the PIN is not uploaded'

CASE='no touch'
run_sign STUB_SIGNATURE="$FIX/signatures/no-touch"
expect_refused 'did not record both the touch and the PIN (flags 4)'
pass 'a signature made without a touch is not uploaded'

printf '\nAll %d sign-desktop-release case(s) passed.\n' "$cases"
