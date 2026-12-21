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
PREVIOUS_ALLOWED="$TMP_ROOT/previous_allowed_signers"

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

# The .sha256 and .sig of each earlier release the stub `gh release download` can hand out, under
# previous/desktop-v<version>. Only the stub ssh-keygen reads the .sig, so its bytes do not matter.
for version in 0.0.5 0.1.0 0.1.1 0.1.5 0.1.9 0.1.10 0.3.0; do
    mkdir -p "$FIX/previous/desktop-v${version}"
    printf '%064d  LotroPoPolsku-Setup-%s.exe\n' 7 "$version" \
        > "$FIX/previous/desktop-v${version}/LotroPoPolsku-Setup-${version}.exe.sha256"
    printf 'signature of %s\n' "$version" > "$FIX/previous/desktop-v${version}/LotroPoPolsku-Setup-${version}.exe.sha256.sig"
done
# Two earlier releases that miss one of the two files: only a .sig on 0.1.2, only a .sha256 on 0.1.3.
mkdir -p "$FIX/previous/desktop-v0.1.2" "$FIX/previous/desktop-v0.1.3"
printf 'signature of 0.1.2\n' > "$FIX/previous/desktop-v0.1.2/LotroPoPolsku-Setup-0.1.2.exe.sha256.sig"
printf '%064d  LotroPoPolsku-Setup-0.1.3.exe\n' 7 > "$FIX/previous/desktop-v0.1.3/LotroPoPolsku-Setup-0.1.3.exe.sha256"
# A .sha256 on the tag desktop-v0.1.5 that names the installer of 0.1.0: a signed file moved to a tag
# it was not made for.
printf '%064d  LotroPoPolsku-Setup-0.1.0.exe\n' 7 > "$FIX/previous/desktop-v0.1.5/LotroPoPolsku-Setup-0.1.5.exe.sha256"

# The jobs of release run 47 as `gh api …/jobs --jq JOB_RECORDS` prints them, copied from the shapes
# of real runs: every job that ran has a runner in GitHub's group 0, the skipped sign job has none.
JOB_HEADER=$'total 5'
JOB_BUILD=$'1\t1000015958\t0\t10\tGitHub Actions\tGitHub Actions 1000015958\tBuild the app'
JOB_TAKE=$'1\t1000015960\t0\t7\tGitHub Actions\tGitHub Actions 1000015960\tTake the installer the owner signed'
JOB_SKIPPED=$'1\tnull\tnull\t0\t-\t-\tBuild and sign the installer'
JOB_TEST=$'1\t1000015961\t0\t7\tGitHub Actions\tGitHub Actions 1000015961\tCheck the signatures, install and uninstall'
JOB_RELEASE=$'1\t1000015963\t0\t10\tGitHub Actions\tGitHub Actions 1000015963\tTag and publish the release'
GOOD_JOBS="${JOB_HEADER}"$'\n'"${JOB_BUILD}"$'\n'"${JOB_TAKE}"$'\n'"${JOB_SKIPPED}"$'\n'"${JOB_TEST}"$'\n'"${JOB_RELEASE}"
# "Re-run failed jobs" after a failed install test: attempt 1's install test and release failed or
# were skipped, attempt 2 lists a copy of each job it did not run again (same runner, no group) and
# new runners for the two it ran.
RERUN_JOBS=$'total 10\n'"${JOB_BUILD}"$'\n'"${JOB_TAKE}"$'\n'"${JOB_SKIPPED}"$'\n'"${JOB_TEST}"$'\n'$'1\tnull\tnull\t0\t-\t-\tTag and publish the release\n'$'2\t1000015958\tnull\t10\tGitHub Actions\tGitHub Actions 1000015958\tBuild the app\n'$'2\t1000015960\tnull\t7\tGitHub Actions\tGitHub Actions 1000015960\tTake the installer the owner signed\n'$'2\tnull\tnull\t0\t-\t-\tBuild and sign the installer\n'$'2\t1000016100\t0\t7\tGitHub Actions\tGitHub Actions 1000016100\tCheck the signatures, install and uninstall\n'$'2\t1000016101\t0\t10\tGitHub Actions\tGitHub Actions 1000016101\tTag and publish the release'

KEY="$TMP_ROOT/key/lotro-desktop-release-main"
mkdir -p "$(dirname "$KEY")"
printf 'stub private key\n' > "$KEY"
GOOD_PUB="sk-ecdsa-sha2-nistp256@openssh.com ${SIGNER_BLOB} lotro-desktop-release-main"
printf '%s\n' "$GOOD_PUB" > "$KEY.pub"

# --- Stubs --------------------------------------------------------------------------------------
# STUB_FAIL           — the one call that fails: release-view, tag-ref, run-list, job-list, tag-list,
#                       release-list, run-download, release-download, previous-download,
#                       previous-runs, approvals, release-upload, fetch, rev-parse, show-date or log
# STUB_RELEASE        — what `gh release view` prints (draft=… then the asset names)
# STUB_TAG_REF        — what the tag ref prints ("<type> <sha>")
# STUB_RUNS           — what `gh run list` for the release's own commit prints, one run a line
# STUB_JOBS           — what the jobs query of run 47 prints (printf %b)
# STUB_PREVIOUS_RUNS  — "<sha>=<run id>" pairs: what `gh run list` for an earlier release's commit prints
# STUB_APPROVERS      — what the approvals query of any run prints (printf %b; default: the owner)
# STUB_UNAPPROVED_RUNS — run ids whose approvals query prints only another login
# STUB_PREVIOUS_UNVERIFIED — versions whose earlier signature does not verify with the key
# STUB_PREVIOUS_OTHER_KEY  — versions whose earlier signature another key made (check-novalidate passes)
# STUB_PREVIOUS_UNNAMED_KEY — versions whose check-novalidate passes but names no fingerprint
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
    'run list')
        if [ "$(last_value_of --commit "$@")" = "$STUB_COMMIT" ]; then
            failing run-list
            [ -z "$STUB_RUNS" ] || printf '%b\n' "$STUB_RUNS"
        else
            failing previous-runs
            for pair in $STUB_PREVIOUS_RUNS; do
                [ "${pair%%=*}" != "$(last_value_of --commit "$@")" ] || printf '%s\n' "${pair#*=}"
            done
        fi
        ;;
    'api repos/koniecdev/LotroKoniecDev/actions/runs/47/jobs?filter=all&per_page=100') failing job-list; printf '%b\n' "$STUB_JOBS" ;;
    'api repos/koniecdev/LotroKoniecDev/actions/runs/'*'/approvals')
        failing approvals
        run="${2#repos/koniecdev/LotroKoniecDev/actions/runs/}"
        if [[ " ${STUB_UNAPPROVED_RUNS:-} " == *" ${run%/approvals} "* ]]; then
            echo 'someone-else'
        elif [ -n "$STUB_APPROVERS" ]; then
            printf '%b\n' "$STUB_APPROVERS"
        fi
        ;;
    'run download')
        failing run-download
        dir="$(last_value_of --dir "$@")"
        mkdir -p "$dir" && cp "$STUB_ARTIFACT_DIR"/* "$dir"/
        ;;
    'release download')
        dir="$(last_value_of --dir "$@")"
        if [ "$3" = desktop-v0.2.0 ]; then
            failing release-download
            mkdir -p "$dir" && cp "$STUB_RELEASE_DIR"/* "$dir"/
        else
            failing previous-download
            mkdir -p "$dir" && cp "$STUB_FIXTURES/previous/$3"/* "$dir"/
        fi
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
# The version of an earlier release's signature, from its path …/previous/<version>/…; empty for the
# new signature.
signature="$(for argument in "$@"; do printf '%s\n' "$argument"; done | grep -F -- '.sig' || true)"
previous_version=""
case "$signature" in
    */previous/*) previous_version="${signature#*/previous/}"; previous_version="${previous_version%%/*}" ;;
esac
listed() { [[ " $2 " == *" $1 "* ]]; }
case "$2" in
    sign)
        [ -f "$STUB_SIGNATURE" ] || { echo 'stub: the key did not sign' >&2; exit 1; }
        cp "$STUB_SIGNATURE" "${*: -1}.sig"
        ;;
    verify)
        if [ -n "$previous_version" ]; then
            cp "$4" "$STUB_PREVIOUS_ALLOWED"
            ! listed "$previous_version" "${STUB_PREVIOUS_UNVERIFIED:-} ${STUB_PREVIOUS_OTHER_KEY:-}"
        else
            cp "$4" "$STUB_ALLOWED"
            [ -z "${STUB_VERIFY_FAIL:-}" ]
        fi
        ;;
    check-novalidate)
        if listed "$previous_version" "${STUB_PREVIOUS_UNNAMED_KEY:-}"; then
            echo 'Good "lotro-desktop-release" signature with an ECDSA-SK key'
            exit 0
        fi
        listed "$previous_version" "${STUB_PREVIOUS_OTHER_KEY:-}" || { echo 'Could not verify signature.'; exit 255; }
        echo 'Good "lotro-desktop-release" signature with ECDSA-SK key SHA256:fp+other/key'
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
    rm -f "$UPLOADED" "$ALLOWED" "$PREVIOUS_ALLOWED"
    LAST_STATUS=0
    env PATH="$BIN:$PATH" \
        STUB_CALLS="$CALLS" \
        STUB_UPLOADED="$UPLOADED" \
        STUB_ALLOWED="$ALLOWED" \
        STUB_PREVIOUS_ALLOWED="$PREVIOUS_ALLOWED" \
        STUB_FIXTURES="$FIX" \
        STUB_COMMIT="$COMMIT" \
        GH_REPO='koniecdev/LotroKoniecDev' \
        STUB_FAIL='' \
        STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig" \
        STUB_RELEASE="draft=false\n${INSTALLER}\n${CHECKSUM}" \
        STUB_TAG_REF="commit ${COMMIT}" \
        STUB_RUNS="47 https://github.com/koniecdev/LotroKoniecDev/actions/runs/47 2026-12-07T10:00:00Z 1 2026-12-07T10:00:05Z" \
        STUB_JOBS="$GOOD_JOBS" \
        STUB_PREVIOUS_RUNS="${OLDER}=71 ${OLDEST}=70" \
        STUB_APPROVERS='koniecdev' \
        STUB_UNAPPROVED_RUNS='' \
        STUB_PREVIOUS_UNVERIFIED='' \
        STUB_PREVIOUS_OTHER_KEY='' \
        STUB_PREVIOUS_UNNAMED_KEY='' \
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
grep -qxF -- "gh run list --repo koniecdev/LotroKoniecDev --workflow desktop-release.yml --event workflow_dispatch --branch main --commit ${COMMIT} --status success --limit 1000 --json databaseId,displayTitle,url,createdAt,attempt,startedAt --jq .[] | select(.displayTitle == \"Desktop release 0.2.0\") | \"\\(.databaseId) \\(.url) \\(.createdAt) \\(.attempt) \\(.startedAt)\"" "$CALLS" \
    || fail 'expected the run query to ask for one successful dispatch of this workflow on main, for this commit and title'
grep -qxF -- 'gh api repos/koniecdev/LotroKoniecDev/actions/runs/47/jobs?filter=all&per_page=100 --jq "total \(.total_count)", (.jobs[] | [.run_attempt, (.runner_id // "null"), (.runner_group_id // "null"), ((.steps // []) | length), (.runner_group_name // "" | if . == "" then "-" else . end), (.runner_name // "" | if . == "" then "-" else . end), .name] | @tsv)' "$CALLS" \
    || fail 'expected the jobs of every attempt of the run, one record a line'
grep -qxF -- "Built by: https://github.com/koniecdev/LotroKoniecDev/actions/runs/47 (created 2026-12-07T10:00:00Z; attempt 1, started 2026-12-07T10:00:05Z)" "$OUT" \
    || fail 'expected the run, its attempt and the start of that attempt'
grep -qxF -- "gh run list --repo koniecdev/LotroKoniecDev --workflow desktop-release.yml --event workflow_dispatch --branch main --commit ${OLDER} --limit 1000 --json databaseId,displayTitle --jq .[] | select(.displayTitle == \"Desktop release 0.1.0\") | .databaseId" "$CALLS" \
    || fail 'expected the release runs of the previous release at its tag commit'
grep -qxF -- 'gh api repos/koniecdev/LotroKoniecDev/actions/runs/71/approvals --jq .[] | select(.state == "approved") | .user.login' "$CALLS" \
    || fail 'expected the approvals of that run'
[ "$(cat "$PREVIOUS_ALLOWED")" = "desktop-release-signer namespaces=\"lotro-desktop-release\" sk-ecdsa-sha2-nistp256@openssh.com ${SIGNER_BLOB}" ] \
    || fail 'expected the previous signature checked against this key alone'
grep -qF -- 'Passed over' "$OUT" && fail 'nothing is passed over when the highest earlier release qualifies'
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
grep -qF -- 'This key signed it, and the run 71 that you approved built that commit.' "$OUT" \
    || fail 'expected the proof behind the start of the lists'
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
# A signed release at a commit with no signers file cannot be made by this script; the text stays honest
# if one shows up anyway.
run_sign STUB_SIGNERS="${COMMIT}=spare-swapped"
expect_status 0
grep -qF -- 'desktop-v0.1.0 has no signers file to' "$OUT" || fail 'expected the notice that nothing was compared'
grep -qF -- '<- NEW' "$OUT" && fail 'with nothing to compare, no key is marked'
pass 'with no signers file in the previous release, the script says it compared nothing'

CASE='first release'
run_sign STUB_TAGS="refs/tags/desktop-v0.2.0 commit ${COMMIT}"
expect_status 0
grep -qF -- 'No earlier release has all three: a signature by this key, a .sha256 that names its own' "$OUT" \
    || fail 'expected the first-release line'
grep -qF -- 'There is no earlier release to compare them' "$OUT" || fail 'expected the notice that nothing was compared'
grep -qF -- 'Commits since' "$OUT" && fail 'with no earlier release, there is no commit list'
grep -qF -- '<- NEW' "$OUT" && fail 'with no earlier release, no key is marked new'
grep -qF -- 'Passed over' "$OUT" && fail 'with no earlier release, nothing is passed over'
pass 'the first release has no earlier one to compare with and still signs'

CASE='the previous release is the highest one below'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.10 commit ${OLDER}\nrefs/tags/desktop-v0.1.9 commit ${OLDEST}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.9 LotroPoPolsku-Setup-0.1.9.exe.sha256.sig\ndesktop-v0.1.10 LotroPoPolsku-Setup-0.1.10.exe.sha256.sig"
expect_status 0
grep -qF -- 'Commits since desktop-v0.1.10' "$OUT" || fail 'expected version order, 0.1.10 above 0.1.9'
pass 'the commit list starts at the highest earlier version, in version order'

CASE='an empty commit list'
run_sign STUB_LOG=''
expect_status 0
grep -qF -- '  (none: both releases were built from the same commit)' "$OUT" \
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
grep -qxF -- '  desktop-v0.1.1: never signed.' "$OUT" || fail 'expected the unsigned release named'
grep -qx -- '  ' "$OUT" && fail 'the passed-over list has no empty line'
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
grep -qxF -- '  desktop-v0.1.1: never signed.' "$OUT" || fail 'only the exact signature name counts'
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

CASE='a release from before signing is not a previous release'
run_sign STUB_SIGNED='' STUB_SIGNERS="${COMMIT}=trusts-key"
expect_status 0
grep -qF -- 'No earlier release has all three' "$OUT" || fail 'expected no previous release'
grep -qF -- 'Previous release:' "$OUT" && fail 'a release this key never signed cannot start the lists'
grep -qxF -- '  desktop-v0.1.0: never signed, from before signing existed.' "$OUT" \
    || fail 'expected the release from before signing named'
pass 'a release from before signing no longer starts the lists, and is named'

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

CASE='a re-run after a failed install test'
run_sign STUB_JOBS="$RERUN_JOBS" \
    STUB_RUNS="47 https://github.com/koniecdev/LotroKoniecDev/actions/runs/47 2026-12-07T10:00:00Z 2 2026-12-07T12:30:00Z"
expect_status 0
grep -qF -- '(created 2026-12-07T10:00:00Z; attempt 2, started 2026-12-07T12:30:00Z)' "$OUT" \
    || fail 'expected the attempt and its start'
pass 'the copies a re-run lists of the jobs it did not run again pass through their first records'

for jobs in "total 2"$'\n'"${JOB_BUILD}"$'\n'$'1\t0\t0\t0\t-\t-\tBuild and sign the installer' \
            "total 2"$'\n'"${JOB_BUILD}"$'\n'$'1\tnull\tnull\t0\t-\t-\tTag and publish the release'; do
    CASE="a job that never ran: ${jobs##*$'\t'}"
    run_sign STUB_JOBS="$jobs"
    expect_status 0
    pass 'a job with no runner and no step never ran, so its empty group is not checked'
done

CASE='a self-hosted runner'
run_sign STUB_JOBS="total 2"$'\n'"${JOB_TAKE}"$'\n'$'1\t17\t1\t10\tDefault\tbuild-box\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 1 of run 47 ran on the runner "build-box" in the group "Default", not on GitHub'"'"'s own machines.'
grep -qF -- 'gh run download' "$CALLS" && fail 'the runner check comes before the artifact download'
pass 'a job that ran outside GitHub'"'"'s hosted runner group stops the signing'

CASE='a self-hosted runner named like GitHub'"'"'s group'
run_sign STUB_JOBS="total 1"$'\n'$'1\t17\t3\t10\tGitHub Actions\tGitHub Actions 17\tBuild the app'
expect_not_signed 'ran on the runner "GitHub Actions 17" in the group "GitHub Actions"'
pass 'the group name alone does not pass: the group must be 0 too'

CASE='a self-hosted runner that recorded no step'
run_sign STUB_JOBS="total 2"$'\n'"${JOB_TAKE}"$'\n'$'1\t17\t1\t0\tDefault\tbuild-box\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 1 of run 47 ran on the runner "build-box" in the group "Default", not on GitHub'"'"'s own machines.'
pass 'a job that got a runner ran, even when it recorded no step'

CASE='a runner in group 0 under another name'
run_sign STUB_JOBS="total 1"$'\n'$'1\t17\t0\t10\tDefault\tbuild-box\tBuild the app'
expect_not_signed 'ran on the runner "build-box" in the group "Default"'
pass 'group 0 alone does not pass: its name must be GitHub Actions too'

CASE='a copied job with no earlier record'
run_sign STUB_JOBS="total 2"$'\n'"${JOB_TAKE}"$'\n'$'2\t17\tnull\t10\tGitHub Actions\tGitHub Actions 17\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 2 of run 47 ran on the runner "GitHub Actions 17" in the group "GitHub Actions"'
pass 'a record with no group passes only through an earlier record of the same job and runner'

CASE='a copied job whose earlier record had another runner'
run_sign STUB_JOBS="total 2"$'\n'"${JOB_BUILD}"$'\n'$'2\t17\tnull\t10\tGitHub Actions\tGitHub Actions 17\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 2 of run 47'
pass 'the earlier record must have the same runner'

CASE='a copied job whose earlier record was self-hosted'
run_sign STUB_JOBS="total 2"$'\n'$'1\t17\t1\t10\tDefault\tbuild-box\tBuild the app'$'\n'$'2\t17\tnull\t10\tDefault\tbuild-box\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 1 of run 47 ran on the runner "build-box" in the group "Default"'
pass 'a copy of a self-hosted record does not pass'

CASE="a copied job whose earlier record is another job's"
run_sign STUB_JOBS="total 2"$'\n'"${JOB_TAKE}"$'\n'$'2\t1000015960\tnull\t10\tGitHub Actions\tGitHub Actions 1000015960\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 2 of run 47'
pass 'the earlier record must be of the same job'

CASE='more job records than were read'
run_sign STUB_JOBS="total 101"$'\n'"${JOB_BUILD}"
expect_not_signed 'run 47 has 101 job records, and only 1 could be read.'
pass 'a list longer than one page stops the signing'

for runner in null 0; do
    CASE="a job with steps and no runner (${runner})"
    run_sign STUB_JOBS="total 2"$'\n'"${JOB_TAKE}"$'\n'"1"$'\t'"${runner}"$'\t1\t5\tDefault\t-\tBuild the app'
    expect_not_signed 'the job "Build the app" of attempt 1 of run 47 ran on the runner "-" in the group "Default"'
    pass 'a job that recorded steps ran, even with no runner'
done

CASE='a copied job whose hosted record is in a later attempt'
run_sign STUB_JOBS="total 2"$'\n'$'1\t1000015958\tnull\t10\tGitHub Actions\tGitHub Actions 1000015958\tBuild the app'$'\n'$'2\t1000015958\t0\t10\tGitHub Actions\tGitHub Actions 1000015958\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 1 of run 47'
pass 'a record with no group passes only through a record of an earlier attempt'

CASE='a job record with no name'
run_sign STUB_JOBS="total 1"$'\n'$'1\t1000015958\t0\t10\tGitHub Actions\tGitHub Actions 1000015958'
expect_not_signed 'the jobs of run 47 could not be read.'
pass 'a job record with no name stops the signing'

CASE='a self-hosted record with the runner id of an earlier hosted record'
run_sign STUB_JOBS="total 2"$'\n'"${JOB_BUILD}"$'\n'$'2\t1000015958\t1\t10\tDefault\tbuild-box\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 2 of run 47 ran on the runner "build-box" in the group "Default"'
pass 'only a record with no group may pass through an earlier record'

CASE='a copied job with steps and no runner'
run_sign STUB_JOBS="total 2"$'\n'$'1\tnull\t0\t10\tGitHub Actions\t-\tBuild the app'$'\n'$'2\tnull\tnull\t10\tGitHub Actions\t-\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 2 of run 47 ran on the runner "-" in the group "GitHub Actions"'
pass 'a record with no runner cannot pass through an earlier record'

CASE='a record with steps and runner 0 after a record of the same job that never ran'
run_sign STUB_JOBS="total 2"$'\n'$'1\t0\t0\t0\t-\t-\tBuild the app'$'\n'$'2\t0\tnull\t5\t-\t-\tBuild the app'
expect_not_signed 'the job "Build the app" of attempt 2 of run 47 ran on the runner "-" in the group "-"'
pass 'the earlier record must itself be a hosted record'

CASE='one job record more than were read'
run_sign STUB_JOBS="total 2"$'\n'"${JOB_BUILD}"
expect_not_signed 'run 47 has 2 job records, and only 1 could be read.'
pass 'one record missing from the list already stops the signing'

for jobs in '' 'total x' "total 1"$'\n'$'one\t17\t0\t10\tGitHub Actions\tr\tBuild the app' "total 1"$'\n'$'1\tabc\t0\t10\tGitHub Actions\tr\tBuild the app'; do
    CASE="job records '${jobs//$'\n'/|}'"
    run_sign STUB_JOBS="$jobs"
    expect_not_signed 'the jobs of run 47 could not be read.'
    pass 'job records the script cannot read stop the signing'
done

for jobs in "total 1"$'\n'$'1\t17\t0\tx\tGitHub Actions\tr\tBuild the app' "total 1"$'\n'$'1\t17\tx\t10\tGitHub Actions\tr\tBuild the app'; do
    CASE="job records '${jobs//$'\n'/|}'"
    run_sign STUB_JOBS="$jobs"
    expect_not_signed 'the jobs of run 47 could not be read.'
    pass 'a step count or a runner group that is not a number stops the signing'
done

CASE='a job record with control bytes'
run_sign STUB_JOBS="total 1"$'\n'$'1\t17\t1\t10\tDefault\tbox\033[2K\tBuild the app'
expect_not_signed 'ran on the runner "box?[2K"'
LC_ALL=C grep -q $'\033' "$ERR" && fail 'no escape byte may reach the screen'
pass 'a runner name cannot move the cursor'

CASE='the previous release was signed by another key'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.1 LotroPoPolsku-Setup-0.1.1.exe.sha256.sig" \
    STUB_PREVIOUS_OTHER_KEY=0.1.1
expect_status 0
grep -qxF -- '  desktop-v0.1.1: signed by another key, SHA256:fp+other/key.' "$OUT" || fail 'expected the other key by its fingerprint'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release this key signed'
pass 'a release another key signed is named with that key and never starts the lists'

CASE='another key, and ssh-keygen names no fingerprint'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.1 LotroPoPolsku-Setup-0.1.1.exe.sha256.sig" \
    STUB_PREVIOUS_UNVERIFIED=0.1.1 STUB_PREVIOUS_UNNAMED_KEY=0.1.1
expect_status 0
grep -qxF -- '  desktop-v0.1.1: signed by another key, that ssh-keygen did not name.' "$OUT" \
    || fail 'expected the fixed text, not what ssh-keygen printed'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release this key signed'
pass 'when ssh-keygen names no fingerprint, the script says so instead of printing its line'

CASE='the previous signature does not verify'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.1 LotroPoPolsku-Setup-0.1.1.exe.sha256.sig" \
    STUB_PREVIOUS_UNVERIFIED=0.1.1
expect_status 0
grep -qxF -- '  desktop-v0.1.1: its signature does not verify.' "$OUT" || fail 'expected the broken signature named'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release this key signed'
pass 'a signature that verifies with no key is named and passed over'

CASE='a signed .sha256 moved to another tag'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.5 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.5 LotroPoPolsku-Setup-0.1.5.exe.sha256.sig"
expect_status 0
grep -qxF -- '  desktop-v0.1.5: its .sha256 does not name LotroPoPolsku-Setup-0.1.5.exe alone.' "$OUT" \
    || fail 'expected the release whose .sha256 names another installer'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release this key signed'
pass 'a genuine signature over another version'"'"'s .sha256 does not make a tag the previous release'

CASE='an earlier .sha256 whose hash is not lowercase hex'
previous_sha256="$FIX/previous/desktop-v0.1.1/LotroPoPolsku-Setup-0.1.1.exe.sha256"
printf '%064X  LotroPoPolsku-Setup-0.1.1.exe\n' 2748 > "$previous_sha256"
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.1 LotroPoPolsku-Setup-0.1.1.exe.sha256.sig"
printf '%064d  LotroPoPolsku-Setup-0.1.1.exe\n' 7 > "$previous_sha256"
expect_status 0
grep -qxF -- '  desktop-v0.1.1: its .sha256 does not name LotroPoPolsku-Setup-0.1.1.exe alone.' "$OUT" \
    || fail 'expected the release whose .sha256 hash is not lowercase hex'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release this key signed'
pass 'a .sha256 whose hash is not 64 lowercase hex characters does not start the lists'

for missing in 0.1.2:'only a .sig' 0.1.3:'only a .sha256'; do
    version="${missing%%:*}"
    CASE="an earlier release with ${missing#*:}"
    run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v${version} commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
        STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
        STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v${version} LotroPoPolsku-Setup-${version}.exe.sha256.sig"
    expect_status 0
    grep -qxF -- "  desktop-v${version}: its release lacks LotroPoPolsku-Setup-${version}.exe.sha256 or its .sig." "$OUT" \
        || fail 'expected the release with a missing file named'
    grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release this key signed'
    pass 'an earlier release that misses its .sha256 or its .sig is named and passed over, not a crash'
done

CASE='a moved tag: no approved run at its commit'
run_sign STUB_TAGS="refs/tags/desktop-v0.1.0 commit ${OLDEST}\nrefs/tags/desktop-v0.1.1 commit ${OLDER}\nrefs/tags/desktop-v0.2.0 commit ${COMMIT}" \
    STUB_SIGNERS="${COMMIT}=trusts-key ${OLDER}=trusts-key ${OLDEST}=trusts-key" \
    STUB_SIGNED="desktop-v0.1.0 LotroPoPolsku-Setup-0.1.0.exe.sha256.sig\ndesktop-v0.1.1 LotroPoPolsku-Setup-0.1.1.exe.sha256.sig" \
    STUB_PREVIOUS_RUNS="${OLDEST}=70"
expect_status 0
grep -qxF -- "  desktop-v0.1.1: no release run you approved built ${OLDER}. Its tag was moved, or the run record is gone." "$OUT" \
    || fail 'expected the release with no approved run named'
grep -qF -- "Previous release: desktop-v0.1.0 (${OLDEST}" "$OUT" || fail 'expected the next release with an approved run'
grep -qF -- 'the run 70 that you approved' "$OUT" || fail 'expected the approved run of the previous release'
pass 'a tag that no approved run of its version built does not start the lists'

CASE='no run anyone approved'
run_sign STUB_APPROVERS='someone-else'
expect_status 0
grep -qxF -- "  desktop-v0.1.0: no release run you approved built ${OLDER}. Its tag was moved, or the run record is gone." "$OUT" \
    || fail 'an approval by anyone but the owner does not count'
grep -qF -- 'No earlier release has all three' "$OUT" || fail 'expected no previous release'
grep -qF -- 'There is no earlier release to compare them' "$OUT" || fail 'expected the notice that nothing was compared'
grep -qF -- 'Commits since' "$OUT" && fail 'with no previous release, there is no commit list'
pass 'with no release that passes, the script compares nothing and says so'

CASE='an earlier release run named by something other than a number'
run_sign STUB_PREVIOUS_RUNS="${OLDER}=x71"
expect_not_signed 'the release runs of desktop-v0.1.0 could not be read.'
grep -qF -- '/approvals' "$CALLS" && fail 'a run id that is not a number must stop the script before it asks for approvals'
pass 'a run id that is not a number stops the signing before any approval is read'

CASE="an approver whose login only contains the owner's"
run_sign STUB_APPROVERS='koniecdev-bot'
expect_status 0
grep -qxF -- "  desktop-v0.1.0: no release run you approved built ${OLDER}. Its tag was moved, or the run record is gone." "$OUT" \
    || fail "an approval counts only under the owner's whole login"
grep -qF -- 'No earlier release has all three' "$OUT" || fail 'expected no previous release'
pass "an approval by a login that only contains the owner's does not count"

CASE='a run approved only in its second run record'
run_sign STUB_PREVIOUS_RUNS="${OLDER}=69 ${OLDER}=71" STUB_UNAPPROVED_RUNS=69
expect_status 0
grep -qF -- 'the run 71 that you approved' "$OUT" || fail 'expected the run the owner approved'
grep -qF -- 'gh api repos/koniecdev/LotroKoniecDev/actions/runs/69/approvals' "$CALLS" || fail 'expected the first run asked first'
pass 'any run of that version at that commit that the owner approved counts'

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
               job-list:'the jobs of run 47 could not be read.' \
               previous-download:'the signature of desktop-v0.1.0 could not be downloaded.' \
               previous-runs:'the release runs of desktop-v0.1.0 could not be read.' \
               approvals:'the approvals of run 71 could not be read.' \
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
