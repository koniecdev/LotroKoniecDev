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
# Every check runs before the key asks for its touch and PIN, and the first one that fails stops it
# with nothing signed:
#   1. the release exists, is published, has the installer and its .sha256, and has no signature;
#   2. its tag points straight at a commit, that commit is on main, and GitHub's tag list agrees;
#      every other desktop-v release tag must point straight at a commit on main too;
#   3. exactly one successful "Desktop release X.Y.Z" run built that commit from main, and every job
#      that ran in it, in any attempt, ran on GitHub's own machines (#1709);
#   4. the release's .sha256 is byte for byte the one in that run's desktop-installer artifact, and the
#      release's installer matches it;
#   5. every desktop release on main that carries the signers file trusts this key, so no
#      installed app is left on a release it cannot verify (ADR-0080, rotation).
# Then it prints the keys in the release's signers file, by fingerprint, each one the previous
# desktop release did not trust marked NEW and each one this release dropped marked DROPPED, and the
# commits since that previous release, for you to read before the touch. The previous release is the
# highest earlier one whose signature verifies with this key, whose .sha256 names its own installer,
# and whose tag points at the commit of a release run you approved (#1709). Every release it passes
# over is named, with the reason, so a tag that someone added or moved cannot start the lists. They
# are a reading aid, not a lock: once this computer runs code from a changed main, this script
# included, the lists can lie (ADR-0080, "Remaining risks").
# After the touch it checks the signature against the release's own signers file (SHA-256, touch and
# PIN) and uploads it; a failure there stops it with nothing uploaded.
#
# Exit:    0 = signed and uploaded, 1 = refused (nothing was uploaded), 2 = usage error.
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
# One line a job record of any attempt, fields split by tabs: attempt, runner id, runner group id,
# number of steps, runner group name, runner name, job name. "-" stands for an empty name, so no
# field is empty.
JOB_RECORDS='"total \(.total_count)", (.jobs[] | [.run_attempt, (.runner_id // "null"), (.runner_group_id // "null"), ((.steps // []) | length), (.runner_group_name // "" | if . == "" then "-" else . end), (.runner_name // "" | if . == "" then "-" else . end), .name] | @tsv)'

usage() {
    echo "sign-desktop-release.sh: $1" >&2
    echo "Usage: scripts/sign-desktop-release.sh <X.Y.Z> --key <private key file>" >&2
    exit 2
}

refuse() {
    echo "Not signed: $1" >&2
    exit 1
}

refuse_upload() {
    echo "Not uploaded: $1" >&2
    exit 1
}

# The higher of two versions that both match VERSION_PATTERN.
higher_of() {
    printf '%s\n%s\n' "$1" "$2" | sort -t . -k 1,1n -k 2,2n -k 3,3n | tail -n 1
}

# "<type> <key> <name>" for each key of a signers file, read the way the app reads it: blank lines
# and lines that start with # are skipped. A last line with no line feed counts too.
signer_lines() {
    local line
    local -a fields
    # A here-string always ends with a line feed, so a last line without one is read too.
    while IFS= read -r line; do
        read -r -a fields <<< "$line"
        [ "${#fields[@]}" -ge 2 ] || continue
        case "${fields[0]}" in '#'*) continue ;; esac
        printf '%s %s %s\n' "${fields[0]}" "${fields[1]}" "${fields[2]:-}"
    done <<< "$1"
}

# Text from main shown before the touch, with every byte that is not plain printable ASCII or a line
# feed turned into "?": a commit subject must not be able to move the cursor and rewrite the lists.
plain() {
    tr -c '\n -~' '?'
}

# Whether the signers file in $1 trusts the key $2, compared as the app compares it: the whole key.
trusts_key() {
    local keys
    keys="$(signer_lines "$1" | cut -d ' ' -f 2)"
    grep -qxF -- "$2" <<< "$keys"
}

# Refuses a run in which a job ran anywhere but on GitHub's own machines (#1709). $1 is the answer of
# the JOB_RECORDS query. A record ran when it has a runner or a step; a job that never got a runner
# has neither. "Re-run failed jobs" lists a copy of each job it did not run again, with the same
# runner and no runner group, so such a copy passes only through its record in an earlier attempt.
check_runners() {
    local total="" line attempt runner group steps group_name runner_name name index other
    local -a attempts=() runners=() groups=() step_counts=() group_names=() runner_names=() names=()
    while IFS= read -r line; do
        [ -n "$line" ] || continue
        if [ -z "$total" ]; then
            [[ "$line" =~ ^total\ ([0-9]+)$ ]] || refuse "the jobs of run ${run_id} could not be read."
            total="${BASH_REMATCH[1]}"
            continue
        fi
        IFS=$'\t' read -r attempt runner group steps group_name runner_name name <<< "$line"
        [[ "$attempt" =~ ^[0-9]+$ && "$steps" =~ ^[0-9]+$ && "$runner" =~ ^([0-9]+|null)$ && "$group" =~ ^([0-9]+|null)$ ]] \
            && [ -n "${name:-}" ] \
            || refuse "the jobs of run ${run_id} could not be read."
        attempts+=("$attempt")
        runners+=("$runner")
        groups+=("$group")
        step_counts+=("$steps")
        group_names+=("$group_name")
        runner_names+=("$runner_name")
        names+=("$name")
    done <<< "$1"
    [ -n "$total" ] || refuse "the jobs of run ${run_id} could not be read."
    [ "${#attempts[@]}" -ge "$total" ] \
        || refuse "run ${run_id} has ${total} job records, and only ${#attempts[@]} could be read. Check its jobs by hand."
    for index in "${!attempts[@]}"; do
        # A job that never ran: no runner and no step.
        if [ "${step_counts[$index]}" -eq 0 ] && { [ "${runners[$index]}" = null ] || [ "${runners[$index]}" -eq 0 ]; }; then
            continue
        fi
        [ "${groups[$index]}" = 0 ] && [ "${group_names[$index]}" = "GitHub Actions" ] && continue
        if [ "${groups[$index]}" = null ] && [ "${runners[$index]}" != null ]; then
            for other in "${!attempts[@]}"; do
                [ "${attempts[$other]}" -lt "${attempts[$index]}" ] \
                    && [ "${names[$other]}" = "${names[$index]}" ] \
                    && [ "${runners[$other]}" = "${runners[$index]}" ] \
                    && [ "${groups[$other]}" = 0 ] \
                    && [ "${group_names[$other]}" = "GitHub Actions" ] \
                    && continue 2
            done
        fi
        refuse "$(printf 'the job "%s" of attempt %s of run %s ran on the runner "%s" in the group "%s", not on GitHub'"'"'s own machines. Find out who added that machine before you sign anything.' \
            "${names[$index]}" "${attempts[$index]}" "$run_id" "${runner_names[$index]}" "${group_names[$index]}" | plain)"
    done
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
    [ "$size" -gt 15 ] || return 1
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
key_line="$(signer_lines "$(cat "$KEY_FILE.pub")")"
read -r key_type key_blob _ <<< "$key_line"
[ "$(wc -l <<< "$key_line")" -eq 1 ] && [ "${key_type:-}" = "$KEY_TYPE" ] && [ -n "${key_blob:-}" ] \
    || usage "${KEY_FILE}.pub does not hold one ${KEY_TYPE} key."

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
[ "${tag_type:-}" = "commit" ] || refuse "the tag ${TAG} points at a ${tag_type:-nothing}, not at a commit."
git fetch --quiet origin refs/heads/main || refuse "main could not be fetched."
main_head="$(git rev-parse FETCH_HEAD)" || refuse "the fetched main could not be read."
git merge-base --is-ancestor "$commit" "$main_head" 2>/dev/null \
    || refuse "the commit ${commit} of ${TAG} is not on main."

# 3. The run that built it.
runs="$(gh run list --repo "$REPO" --workflow desktop-release.yml --event workflow_dispatch --branch main \
    --commit "$commit" --status success --limit 1000 --json databaseId,displayTitle,url,createdAt,attempt,startedAt \
    --jq ".[] | select(.displayTitle == \"Desktop release ${VERSION}\") | \"\(.databaseId) \(.url) \(.createdAt) \(.attempt) \(.startedAt)\"")" \
    || refuse "the release runs could not be read."
[ -n "$runs" ] || refuse "no successful \"Desktop release ${VERSION}\" run built ${commit} from main."
[ "$(wc -l <<< "$runs")" -eq 1 ] || refuse "more than one successful \"Desktop release ${VERSION}\" run built ${commit}."
read -r run_id run_url run_created run_attempt run_started <<< "$runs"
job_records="$(gh api "repos/${REPO}/actions/runs/${run_id}/jobs?filter=all&per_page=100" --jq "$JOB_RECORDS")" \
    || refuse "the jobs of run ${run_id} could not be read."
check_runners "$job_records"

# 4. The files against that run's build.
gh run download "$run_id" --repo "$REPO" --name desktop-installer --dir "$WORK/artifact" \
    || refuse "the build of run ${run_id} could not be downloaded. After 14 days it is gone: cut a new version. This release then stays unsigned: the next signing leaves it out of its lists and still checks that it trusts the key."
[ -f "$WORK/artifact/$CHECKSUM" ] || refuse "the build of run ${run_id} has no ${CHECKSUM}."
gh release download "$TAG" --repo "$REPO" --pattern "$INSTALLER" --pattern "$CHECKSUM" --dir "$WORK/release" \
    || refuse "the files of ${TAG} could not be downloaded."
cmp -s "$WORK/artifact/$CHECKSUM" "$WORK/release/$CHECKSUM" \
    || refuse "the ${CHECKSUM} of ${TAG} is not the one in the artifact of run ${run_id}. Someone changed the release."
(cd "$WORK/release" && sha256sum --check --status --strict "$CHECKSUM") \
    || refuse "the ${INSTALLER} of ${TAG} does not match its ${CHECKSUM}. Someone changed the release."

# 5. Every desktop-v release on main that verifies signatures must trust this key.
tags="$(gh api "repos/${REPO}/git/matching-refs/tags/desktop-v" --paginate --jq '.[] | "\(.ref) \(.object.type) \(.object.sha)"')" \
    || refuse "the list of desktop-v tags could not be read."
grep -qxF -- "refs/tags/${TAG} commit ${commit}" <<< "$tags" \
    || refuse "GitHub's list of desktop-v tags does not show ${TAG} at ${commit}. Find out why before you sign."
# "<tag> <asset>" for every signature asset, to tell a signed release from one that was not signed.
signatures="$(gh api "repos/${REPO}/releases" --paginate --jq '.[] | .tag_name as $tag | .assets[] | select(.name | endswith(".sig")) | "\($tag) \(.name)"')" \
    || refuse "the list of releases could not be read."
earlier=""
while read -r ref ref_type sha; do
    [ -n "$ref" ] || continue
    other="${ref#refs/tags/desktop-v}"
    [[ "$other" =~ $VERSION_PATTERN ]] || continue
    # As for the release's own tag: the release job makes only lightweight tags.
    [ "$ref_type" = "commit" ] \
        || refuse "the tag desktop-v${other} points at a ${ref_type}, not at a commit. Find out why before you sign."
    git merge-base --is-ancestor "$sha" "$main_head" 2>/dev/null \
        || refuse "the tag desktop-v${other} points at ${sha}, which is not on main. Find out why before you sign."
    # The release's own tag is in this list too (checked above), so this also refuses a key the
    # release itself does not trust.
    has_signers=false
    if git cat-file -e "${sha}:${SIGNERS_PATH}" 2>/dev/null; then
        has_signers=true
        trusts_key "$(git show "${sha}:${SIGNERS_PATH}")" "$key_blob" \
            || refuse "desktop-v${other} does not trust this key. Sign with a key every release trusts (ADR-0080)."
    fi
    [ "$other" != "$VERSION" ] && [ "$(higher_of "$other" "$VERSION")" = "$VERSION" ] || continue
    earlier+="${other} ${sha} ${has_signers}"$'\n'
done <<< "$tags"

# The previous release, which both lists below start at (#1709): the highest earlier release that this
# key signed, whose .sha256 names its own installer, and whose tag points at the commit of a release
# run the owner approved. A tag someone added needs a signature only this key makes, and a moved tag
# needs an approved run of that version at its new commit. A release that fails is passed over and
# named, never a refusal: run records can expire, and a write credential can delete one.
owner="${REPO%%/*}"
printf '%s namespaces="%s" %s %s\n' "$PRINCIPAL" "$NAMESPACE" "$key_type" "$key_blob" > "$WORK/key_allowed_signers"
previous_version=""
previous_commit=""
previous_run=""
passed_over=""
while read -r other sha has_signers <&3; do
    [ -n "$other" ] || continue
    other_installer="LotroPoPolsku-Setup-${other}.exe"
    if ! grep -qxF -- "desktop-v${other} ${other_installer}.sha256.sig" <<< "$signatures"; then
        if [ "$has_signers" = true ]; then
            passed_over+="desktop-v${other}: never signed."$'\n'
        else
            passed_over+="desktop-v${other}: never signed, from before signing existed."$'\n'
        fi
        continue
    fi
    dir="$WORK/previous/${other}"
    gh release download "desktop-v${other}" --repo "$REPO" --pattern "${other_installer}.sha256" \
        --pattern "${other_installer}.sha256.sig" --dir "$dir" \
        || refuse "the signature of desktop-v${other} could not be downloaded."
    # gh succeeds when only one of the two names matches, so check that both files came.
    if [ ! -f "$dir/${other_installer}.sha256" ] || [ ! -f "$dir/${other_installer}.sha256.sig" ]; then
        passed_over+="desktop-v${other}: its release lacks ${other_installer}.sha256 or its .sig."$'\n'
        continue
    fi
    other_hash="$(head -c 64 "$dir/${other_installer}.sha256")"
    if ! [[ "$other_hash" =~ ^[0-9a-f]{64}$ ]] \
        || ! cmp -s - "$dir/${other_installer}.sha256" <<< "${other_hash}  ${other_installer}"; then
        passed_over+="desktop-v${other}: its .sha256 does not name ${other_installer} alone."$'\n'
        continue
    fi
    if ! ssh-keygen -Y verify -f "$WORK/key_allowed_signers" -I "$PRINCIPAL" -n "$NAMESPACE" \
        -s "$dir/${other_installer}.sha256.sig" < "$dir/${other_installer}.sha256" > /dev/null 2>&1; then
        if other_key="$(ssh-keygen -Y check-novalidate -n "$NAMESPACE" -s "$dir/${other_installer}.sha256.sig" \
            < "$dir/${other_installer}.sha256" 2>/dev/null)"; then
            [[ "$other_key" =~ (SHA256:[A-Za-z0-9+/]+) ]] && other_key="${BASH_REMATCH[1]}" || other_key="that ssh-keygen did not name"
            passed_over+="desktop-v${other}: signed by another key, ${other_key}."$'\n'
        else
            passed_over+="desktop-v${other}: its signature does not verify."$'\n'
        fi
        continue
    fi
    run_ids="$(gh run list --repo "$REPO" --workflow desktop-release.yml --event workflow_dispatch --branch main \
        --commit "$sha" --limit 1000 --json databaseId,displayTitle \
        --jq ".[] | select(.displayTitle == \"Desktop release ${other}\") | .databaseId")" \
        || refuse "the release runs of desktop-v${other} could not be read."
    approved_run=""
    while read -r id; do
        [ -n "$id" ] || continue
        [[ "$id" =~ ^[0-9]+$ ]] || refuse "the release runs of desktop-v${other} could not be read."
        approvers="$(gh api "repos/${REPO}/actions/runs/${id}/approvals" --jq '.[] | select(.state == "approved") | .user.login')" \
            || refuse "the approvals of run ${id} could not be read."
        if grep -qxF -- "$owner" <<< "$approvers"; then
            approved_run="$id"
            break
        fi
    done <<< "$run_ids"
    if [ -z "$approved_run" ]; then
        passed_over+="desktop-v${other}: no release run you approved built ${sha}. Its tag was moved, or the run record is gone."$'\n'
        continue
    fi
    previous_version="$other"
    previous_commit="$sha"
    previous_run="$approved_run"
    break
done 3<<< "$(sort -t . -k 1,1nr -k 2,2nr -k 3,3nr <<< "$earlier")"

git cat-file -e "${commit}:${SIGNERS_PATH}" 2>/dev/null \
    || refuse "${TAG} was built from a commit with no signers file, so no app could check its signature."
release_signers="$(signer_lines "$(git show "${commit}:${SIGNERS_PATH}")")"
while read -r line_type line_blob _; do
    [ -n "$line_type" ] || continue
    printf '%s namespaces="%s" %s %s\n' "$PRINCIPAL" "$NAMESPACE" "$line_type" "$line_blob"
done <<< "$release_signers" > "$WORK/allowed_signers"

# 6. What you are about to vouch for.
echo
echo "Release:  ${TAG}"
echo "Commit:   ${commit}"
echo "Built by: ${run_url} (created ${run_created}; attempt ${run_attempt}, started ${run_started})"
# The owner signs the installer on his own computer (ADR-0082, amendment of 2026-12-14): this is the hash his
# scripts/sign-desktop-installer.ps1 printed with its MATCH line.
echo "Installer SHA-256: $(cut -d ' ' -f 1 "$WORK/release/$CHECKSUM")"
# By fingerprint, never by name: a key swapped for another under the same name must stand out. Only
# the previous release counts, the same one the commit list starts at: a key any other tag holds
# proves nothing, because anyone with write access can add a tag.
previous_keys=""
if [ -n "$passed_over" ]; then
    echo "Passed over as the previous release:"
    while IFS= read -r line; do
        [ -z "$line" ] || echo "  ${line}"
    done <<< "$passed_over" | plain
fi
if [ -n "$previous_commit" ]; then
    previous_date="$(git show -s --no-show-signature --format=%cs "${previous_commit}^{commit}" | plain)" || refuse "the commit ${previous_commit} could not be read."
    echo "Previous release: desktop-v${previous_version} (${previous_commit}, committed ${previous_date})."
    echo "This key signed it, and the run ${previous_run} that you approved built that commit. Both lists"
    echo "below start there: check that this is the last release you signed."
    if git cat-file -e "${previous_commit}:${SIGNERS_PATH}" 2>/dev/null; then
        previous_signers="$(signer_lines "$(git show "${previous_commit}:${SIGNERS_PATH}")")"
        previous_keys="$(cut -d ' ' -f 2 <<< "$previous_signers")"
    fi
else
    echo "No earlier release has all three: a signature by this key, a .sha256 that names its own"
    echo "installer, and a release run you approved at its commit."
fi
key_count="$(wc -l <<< "$release_signers")"
if [ -n "$previous_keys" ]; then
    echo "Keys in the signers file of ${TAG} (${key_count}), compared with desktop-v${previous_version}:"
elif [ -n "$previous_commit" ]; then
    echo "Keys in the signers file of ${TAG} (${key_count}). desktop-v${previous_version} has no signers file to"
    echo "compare them with, so check every fingerprint yourself:"
else
    echo "Keys in the signers file of ${TAG} (${key_count}). There is no earlier release to compare them"
    echo "with, so check every fingerprint yourself:"
fi
while read -r line_type line_blob line_name; do
    printf '%s %s %s\n' "$line_type" "$line_blob" "$line_name" > "$WORK/key.pub"
    fingerprint="$(ssh-keygen -l -f "$WORK/key.pub")" \
        || refuse "a key in the signers file of ${TAG} could not be read."
    if [ -n "$previous_keys" ] && ! grep -qxF -- "$line_blob" <<< "$previous_keys"; then
        echo "  ${fingerprint}   <- NEW"
    else
        echo "  ${fingerprint}"
    fi
done <<< "$release_signers" | plain
# A key the previous release trusted and this one dropped: no risk to the apps, but not one to miss.
if [ -n "$previous_keys" ]; then
    release_keys="$(cut -d ' ' -f 2 <<< "$release_signers")"
    while read -r line_type line_blob line_name; do
        grep -qxF -- "$line_blob" <<< "$release_keys" && continue
        printf '%s %s %s\n' "$line_type" "$line_blob" "$line_name" > "$WORK/key.pub"
        fingerprint="$(ssh-keygen -l -f "$WORK/key.pub")" \
            || refuse "a key in the signers file of desktop-v${previous_version} could not be read."
        echo "  ${fingerprint}   <- DROPPED"
    done <<< "$previous_signers" | plain
fi
if [ -n "$previous_commit" ]; then
    changes="$(git log --no-show-signature --format='  %h %cs %s' "${previous_commit}..${commit}")" \
        || refuse "the commits since desktop-v${previous_version} could not be read."
    echo "Commits since desktop-v${previous_version}:"
    echo "${changes:-  (none: both releases were built from the same commit)}" | plain
fi
echo
echo "Read the lists above. If a key or a commit in them is not yours, stop now (Ctrl-C) and do not"
echo "touch the key. A key you did not add yourself would let someone else sign every later update."
echo "Signing ${CHECKSUM}: enter the key's PIN, then touch it."

ssh-keygen -Y sign -f "$KEY_FILE" -n "$NAMESPACE" -O hashalg=sha256 "$WORK/release/$CHECKSUM" \
    || refuse "ssh-keygen did not sign."

ssh-keygen -Y verify -f "$WORK/allowed_signers" -I "$PRINCIPAL" -n "$NAMESPACE" \
    -s "$WORK/release/$SIGNATURE" < "$WORK/release/$CHECKSUM" \
    || refuse_upload "the new signature does not verify against ${TAG}'s signers file."
fields="$(signature_fields "$WORK/release/$SIGNATURE" "$WORK/signature.bin")" \
    || refuse_upload "the new signature could not be read."
read -r hash_algorithm flags <<< "$fields"
[ "$hash_algorithm" = "sha256" ] || refuse_upload "the signature is over ${hash_algorithm}, and the app accepts only sha256."
[ $((flags & 5)) -eq 5 ] \
    || refuse_upload "the key did not record both the touch and the PIN (flags ${flags}). Was it made with -O verify-required?"

gh release upload "$TAG" "$WORK/release/$SIGNATURE" --repo "$REPO" \
    || refuse_upload "the signature could not be uploaded. Check the release on GitHub: if it has no ${SIGNATURE}, run the script again."
echo "Signed and uploaded ${SIGNATURE}. Installed apps older than ${VERSION} will offer it at their next"
echo "start, unless a higher signed release is out."
