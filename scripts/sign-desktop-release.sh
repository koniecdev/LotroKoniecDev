#!/usr/bin/env bash
#
# Signs a published desktop release with the maintainer's hardware key and uploads the signature
# (ADR-0080, spec 0016). The app installs an update only when this signature verifies.
#
# Usage:   scripts/sign-desktop-release.sh <X.Y.Z> --key <private key file of the FIDO2 key>
#          The key's public half must sit next to it as <key file>.pub.
#
# Run it on your own computer, from a checkout of this repo, after you approved the release run and
# it published desktop-vX.Y.Z, and within 14 days of that run's build (the artifact it compares with
# is gone after that; then cut a new version). `gh` must be able to read workflow runs and their
# artifacts and to upload release files.
#
# Every check runs before the key asks for its touch and PIN, and the first one that fails stops it:
#   1. the release exists, is published, has the installer and its .sha256, and has no signature yet;
#   2. its tag points straight at a commit, and that commit is on main;
#   3. exactly one successful "Desktop release X.Y.Z" run built that commit from main;
#   4. the release's .sha256 is byte for byte the one that run built, and the release's installer
#      matches it;
#   5. every earlier desktop release that carries the signers file trusts this key, so no installed
#      app is left on a release it cannot verify (ADR-0080, rotation);
#   6. it prints the commits since the previous desktop release. Read them before you touch the key:
#      the checks above prove the files come from main, not that main holds only your changes.
# Then it signs the .sha256 it compared, checks the signature against the release's own signers
# file (SHA-256, touch and PIN), and uploads it.
#
# Exit:    0 = signed and uploaded, 1 = refused (nothing was signed or uploaded), 2 = usage error.
#
# Only the maintainer runs it, on Linux, so it has no .ps1 twin. Its self-test is
# scripts/tests/sign-desktop-release.tests.sh.
set -euo pipefail
export LC_ALL=C

REPO="${GH_REPO:-koniecdev/LotroKoniecDev}"
SIGNERS_PATH='src/Patcher/LotroKoniecDev.Application/Features/AppUpdating/desktop-release-signers.pub'
NAMESPACE='lotro-desktop-release'
KEY_TYPE='sk-ecdsa-sha2-nistp256@openssh.com'
PRINCIPAL='desktop-release-signer'
VERSION_PATTERN='^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$'

usage() {
    echo "sign-desktop-release.sh: $1" >&2
    echo "Usage: scripts/sign-desktop-release.sh <X.Y.Z> --key <private key file>" >&2
    exit 2
}

refuse() {
    echo "Not signed: $1" >&2
    exit 1
}

# The big-endian uint32 at a byte offset of a file.
uint32_at() {
    local bytes
    read -r -a bytes <<< "$(od -An -v -tu1 -j "$2" -N 4 "$1")"
    [ "${#bytes[@]}" -eq 4 ] || return 1
    echo $(((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]))
}

# The hash algorithm name and the flags byte of an armored SSHSIG file (OpenSSH PROTOCOL.sshsig and
# PROTOCOL.u2f): "<hashalg> <flags>". The flags and the counter are the blob's last five bytes.
signature_fields() {
    local blob="$2" size offset field length
    sed '1d;$d' "$1" | tr -d '\r\n' | base64 -d > "$blob" 2>/dev/null || return 1
    size="$(wc -c < "$blob")"
    offset=10
    for field in public_key namespace reserved; do
        length="$(uint32_at "$blob" "$offset")" || return 1
        offset=$((offset + 4 + length))
    done
    length="$(uint32_at "$blob" "$offset")" || return 1
    [ $((offset + 4 + length)) -le "$size" ] || return 1
    printf '%s %s\n' \
        "$(dd if="$blob" bs=1 skip=$((offset + 4)) count="$length" 2>/dev/null)" \
        "$(od -An -tu1 -j $((size - 5)) -N 1 "$blob" | tr -d ' ')"
}

[ "$#" -eq 3 ] && [ "$2" = "--key" ] || usage "expected a version and --key <file>."
VERSION="$1"
KEY_FILE="$3"
[[ "$VERSION" =~ $VERSION_PATTERN ]] && [ "$VERSION" != "0.0.0" ] \
    || usage "the version must be three plain numbers such as 0.1.0, and not 0.0.0."
[ -f "$KEY_FILE" ] || usage "no key file at ${KEY_FILE}."
[ -f "$KEY_FILE.pub" ] || usage "no public key at ${KEY_FILE}.pub."
read -r key_type key_blob _ < "$KEY_FILE.pub"
[ "$key_type" = "$KEY_TYPE" ] || usage "${KEY_FILE}.pub is not a ${KEY_TYPE} key."

TAG="desktop-v${VERSION}"
INSTALLER="LotroPoPolsku-Setup-${VERSION}.exe"
CHECKSUM="${INSTALLER}.sha256"
SIGNATURE="${CHECKSUM}.sig"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

echo "Checking ${TAG} in ${REPO} ..."

# 1. The release.
release="$(gh release view "$TAG" --repo "$REPO" --json isDraft,assets --jq '"draft=\(.isDraft)", (.assets[].name)')" \
    || refuse "the release ${TAG} could not be read."
grep -qxF -- 'draft=false' <<< "$release" || refuse "${TAG} is a draft or has no release."
grep -qxF -- "$INSTALLER" <<< "$release" || refuse "${TAG} has no ${INSTALLER}."
grep -qxF -- "$CHECKSUM" <<< "$release" || refuse "${TAG} has no ${CHECKSUM}."
if grep -qxF -- "$SIGNATURE" <<< "$release"; then
    refuse "${TAG} already has ${SIGNATURE}."
fi

# 2. The tag and main. A lightweight tag points at a commit; anything else was not made by the
# release job.
tag_ref="$(gh api "repos/${REPO}/git/ref/tags/${TAG}" --jq '"\(.object.type) \(.object.sha)"')" \
    || refuse "the tag ${TAG} could not be read."
read -r tag_type commit <<< "$tag_ref"
[ "$tag_type" = "commit" ] || refuse "the tag ${TAG} points at a ${tag_type}, not at a commit."
git fetch --quiet origin refs/heads/main || refuse "main could not be fetched."
main_head="$(git rev-parse FETCH_HEAD)"
git merge-base --is-ancestor "$commit" "$main_head" 2>/dev/null \
    || refuse "the commit ${commit} of ${TAG} is not on main."

# 3. The run that built it.
runs="$(gh run list --repo "$REPO" --workflow desktop-release.yml --event workflow_dispatch --branch main \
    --commit "$commit" --status success --json databaseId,displayTitle,url,createdAt \
    --jq ".[] | select(.displayTitle == \"Desktop release ${VERSION}\") | \"\(.databaseId) \(.url) \(.createdAt)\"")" \
    || refuse "the release runs could not be read."
[ -n "$runs" ] || refuse "no successful \"Desktop release ${VERSION}\" run built ${commit} from main."
[ "$(wc -l <<< "$runs")" -eq 1 ] || refuse "more than one successful \"Desktop release ${VERSION}\" run built ${commit}."
read -r run_id run_url run_created <<< "$runs"

# 4. The files against that run's build.
gh run download "$run_id" --repo "$REPO" --name desktop-installer --dir "$WORK/artifact" \
    || refuse "the build of run ${run_id} could not be downloaded. After 14 days it is gone: cut a new version."
[ -f "$WORK/artifact/$CHECKSUM" ] || refuse "the build of run ${run_id} has no ${CHECKSUM}."
gh release download "$TAG" --repo "$REPO" --pattern "$INSTALLER" --pattern "$CHECKSUM" --dir "$WORK/release" \
    || refuse "the files of ${TAG} could not be downloaded."
cmp -s "$WORK/artifact/$CHECKSUM" "$WORK/release/$CHECKSUM" \
    || refuse "the ${CHECKSUM} of ${TAG} is not the one run ${run_id} built. Someone changed the release."
(cd "$WORK/release" && sha256sum --check --status --strict "$CHECKSUM") \
    || refuse "the ${INSTALLER} of ${TAG} does not match its ${CHECKSUM}. Someone changed the release."

# 5. Every earlier release that verifies signatures must trust this key.
tags="$(gh api "repos/${REPO}/git/matching-refs/tags/desktop-v" --paginate --jq '.[] | "\(.ref) \(.object.sha)"')" \
    || refuse "the list of desktop-v tags could not be read."
previous_version=""
previous_commit=""
while read -r ref sha; do
    [ -n "$ref" ] || continue
    other="${ref#refs/tags/desktop-v}"
    [[ "$other" =~ $VERSION_PATTERN ]] || continue
    if ! git cat-file -e "${sha}^{commit}" 2>/dev/null; then
        refuse "the tag desktop-v${other} points at ${sha}, which is not on main. Find out why before you sign."
    fi
    if git cat-file -e "${sha}:${SIGNERS_PATH}" 2>/dev/null; then
        signers="$(git show "${sha}:${SIGNERS_PATH}")"
        if ! grep -qF -- "$key_blob" <<< "$signers"; then
            refuse "desktop-v${other} does not trust this key. Sign with a key every release trusts (ADR-0080)."
        fi
    fi
    if [ "$other" != "$VERSION" ] \
        && [ "$(printf '%s\n%s\n' "$other" "$VERSION" | sort -t . -k 1,1n -k 2,2n -k 3,3n | tail -n 1)" = "$VERSION" ] \
        && { [ -z "$previous_version" ] \
            || [ "$(printf '%s\n%s\n' "$other" "$previous_version" | sort -t . -k 1,1n -k 2,2n -k 3,3n | tail -n 1)" = "$other" ]; }; then
        previous_version="$other"
        previous_commit="$sha"
    fi
done <<< "$tags"

git cat-file -e "${commit}:${SIGNERS_PATH}" 2>/dev/null \
    || refuse "${TAG} was built from a commit with no signers file, so no app could check its signature."
git show "${commit}:${SIGNERS_PATH}" | while read -r line_type line_blob _; do
    case "$line_type" in
        '' | '#'*) ;;
        *) printf '%s namespaces="%s" %s %s\n' "$PRINCIPAL" "$NAMESPACE" "$line_type" "$line_blob" ;;
    esac
done > "$WORK/allowed_signers"
grep -qF -- "$key_blob" "$WORK/allowed_signers" || refuse "${TAG} itself does not trust this key."

# 6. What you are about to vouch for.
echo
echo "Release:  ${TAG}"
echo "Commit:   ${commit}"
echo "Built by: ${run_url} (started ${run_created})"
if [ -n "$previous_commit" ]; then
    echo "Changes since desktop-v${previous_version}:"
    git log --format='  %h %cs %s' "${previous_commit}..${commit}"
else
    echo "This is the first desktop release: no earlier one to compare with."
fi
echo
echo "Read the list above. If anything in it is not yours, stop now (Ctrl-C) and do not touch the key."
echo "Signing ${CHECKSUM}: enter the key's PIN, then touch it."

ssh-keygen -Y sign -f "$KEY_FILE" -n "$NAMESPACE" -O hashalg=sha256 "$WORK/release/$CHECKSUM" \
    || refuse "ssh-keygen did not sign."

ssh-keygen -Y verify -f "$WORK/allowed_signers" -I "$PRINCIPAL" -n "$NAMESPACE" \
    -s "$WORK/release/$SIGNATURE" < "$WORK/release/$CHECKSUM" \
    || refuse "the new signature does not verify against ${TAG}'s signers file."
fields="$(signature_fields "$WORK/release/$SIGNATURE" "$WORK/signature.bin")" \
    || refuse "the new signature could not be read."
read -r hash_algorithm flags <<< "$fields"
[ "$hash_algorithm" = "sha256" ] || refuse "the signature is over ${hash_algorithm}, and the app accepts only sha256."
[ $((flags & 5)) -eq 5 ] || refuse "the key did not record both the touch and the PIN (flags ${flags}). Was it made with -O verify-required?"

gh release upload "$TAG" "$WORK/release/$SIGNATURE" --repo "$REPO" \
    || refuse "the signature could not be uploaded."
echo "Signed and uploaded ${SIGNATURE}. Installed apps will offer ${VERSION} at their next start."
