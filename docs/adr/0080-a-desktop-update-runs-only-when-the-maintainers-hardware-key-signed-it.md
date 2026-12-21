# ADR-0080: A desktop update runs only when the maintainer's hardware key signed it

**Status:** Accepted
**Date:** 2026-12-07
**Decision-makers:** Solo maintainer (owner decisions of 2026-11-29 in #1598 and of 2026-12-07,
written on #1598)
**Related:** spec 0016 (the update and the installer); ADR-0070 (desktop releases, amendments of
2026-11-16, 2026-12-07 and 2026-12-13); ADR-0082 (the code signature, which is another thing);
ADR-0067 §7 (GitHub is outside our trust boundary); ADR-0033 (the desktop app); tickets #1598, #1456
(item 2), #1443 (code signing), #1637

## Context

The desktop app updates itself (spec 0016). It finds the newest `desktop-vX.Y.Z` release on GitHub,
downloads the installer and starts it (with admin rights up to 0.2.x, and with the player's own since
#1707). Before this ADR the only check was the
release's own `.sha256` file. That file comes from the same release, so whoever can publish a fake
installer can publish a matching checksum too.

Publishing a release needs only write access to the repository: the GitHub account, or a token with
the right rights. The `desktop-release` environment (ADR-0070, 2026-12-07 amendment) guards only the
workflow's path, not every way to publish. So one stolen login or token could put a program on every
player's computer, run as admin.

Code signing (#1443) does not close this. It proves a publisher name to Windows, but the update path
checks only the checksum, and a signature made in CI can be started by a hijacked account.

## Decision

### 1. The trust anchor: two pinned hardware keys

The app trusts exactly the public keys in
`src/Patcher/LotroKoniecDev.Application/Features/AppUpdating/desktop-release-signers.pub`, one key a
line, embedded in the app. Today it holds two FIDO2 keys of the type
`sk-ecdsa-sha2-nistp256@openssh.com`: one in daily use and a spare (owner decision of 2026-11-29).
The private key never leaves its device, and a signature needs a touch on the device and its PIN.
P-256 lets .NET's built-in `ECDsa` check the signature, so no crypto package is added.

`scripts/sign-desktop-release.sh` reads the same file, so the app and the signing step cannot drift
apart. The file keeps this path, because the rotation check (§5) reads it at every earlier release.

### 2. The format: an SSHSIG signature, checked strictly

The maintainer signs with `ssh-keygen -Y sign -n lotro-desktop-release -O hashalg=sha256` (OpenSSH
`PROTOCOL.sshsig` and `PROTOCOL.u2f`). `ReleaseSignatureVerifier` accepts a signature only when:

- the armored file is one SSHSIG blob of version 1, with no byte left over;
- its public key is byte for byte one of the pinned keys;
- its namespace is `lotro-desktop-release`, so a signature the same key makes for anything else is
  never read as a release signature;
- its reserved field is empty, and its hash algorithm is `sha256` (OpenSSH's default is `sha512`;
  the script asks for `sha256`, and the app refuses anything else);
- its signature type is exactly `sk-ecdsa-sha2-nistp256@openssh.com`, with two valid `mpint`
  values and nothing more;
- the flags carry both user presence (`0x01`, the touch) and user verification (`0x04`, the PIN);
- the ECDSA signature verifies over SHA-256(application) ‖ flags ‖ counter ‖ SHA-256(SSHSIG data).

`ssh-keygen -Y verify` cannot require the PIN flag (its signers file has no such option), so the
signing script reads the flags itself before it uploads.

### 3. What is signed: the `.sha256` file, not the installer

The signature covers the release's `LotroPoPolsku-Setup-X.Y.Z.exe.sha256` and is published next to
it as `LotroPoPolsku-Setup-X.Y.Z.exe.sha256.sig`. The checksum file names the installer with its
version, and the app reads only the file that names the version of the tag. So the version is signed
too.

A signature over the installer alone would let an attacker publish a higher tag with an older,
genuinely signed installer and its real signature. The installer has no downgrade guard, so every
app would install the old version and then try the "new" one again. With the checksum file signed,
an old signature names the old version and is refused under any other tag.

The checksum file is read as text. The verifier checks the UTF-8 bytes of exactly the text that the
app parses next, so a change made while the text is read can only make the check fail.

### 4. Where it is checked

- The update check installs only a release that has all three files at GitHub's own addresses. A
  release the maintainer has not signed yet is not installed, and the check shows nothing for it:
  it is waiting for the owner, not a failure. Since #1679 there is no question: a signed release
  installs at every app's next start.
- The install downloads the `.sha256` and the `.sig`, checks the signature before it parses the
  checksum and before it downloads the installer, and only then downloads, hashes and starts the
  installer. Nothing that fails the check is ever started.
- `InstallAppUpdateCommand` carries no address for the signature. The handler builds it from the
  version through `DesktopReleasePolicy.DownloadUri`, which is the only address the validator would
  accept for the other two files too.
- A refused signature logs a Warning with the exact reason and shows the player one Polish text for
  every reason (owner decision of 2026-12-07): "brak ważnego podpisu autora programu".

### 5. Key rotation and key loss

- **Every release is signed by a key that every shipped version trusts.** The app installs only the
  newest release, so a version that does not trust the signing key would refuse every later update
  and stay stuck. A new key may ship in a release (signed by a key that is already trusted), but an
  old trusted key keeps signing as long as any shipped version trusts only the old keys.
- The signing script enforces it as far as GitHub still shows the releases: before the touch, it
  refuses a key that is missing from the signers file of any `desktop-v` tag on `main` that has the
  file. A release whose tag was deleted is out of its sight.
- **One key lost:** the other one keeps signing. A release can drop the lost key from the file, but
  apps that never installed that release still trust it.
- **Both keys lost:** no update can be signed any more. Players install the next version by hand
  from the release page (owner decision of 2026-11-29). That page and its own instructions are the
  only place that says so.

### 6. The signing step

**The owner signs a release only after he installed it and started it on his own PC** (owner
decision of 2026-12-08 on #1679). Since #1679 every app installs a signed release at its next start
with no question, so the signature is the one gate before a release reaches every player. The test
catches a release that does not start or update on his PC. It cannot catch a fault that shows only
on other machines (spec 0016, "Start window").

After the owner approves the release run and it publishes, he installs and starts it, and then runs
`scripts/sign-desktop-release.sh <X.Y.Z> --key <key file>` on his own computer. Before the key asks
for its touch and PIN, the script stops at the first failed check:

1. the release exists, is published, has the installer and the `.sha256`, and has no `.sig` yet;
2. the tag points straight at a commit, that commit is on `main`, and GitHub's tag list agrees;
   every other `desktop-v` release tag must point straight at a commit on `main` too;
3. exactly one successful "Desktop release X.Y.Z" run built that commit from `main`;
4. the release's `.sha256` is byte for byte the one in that run's `desktop-installer` artifact (since
   ADR-0082's amendment of 2026-12-14, the installer the run took from the owner and checked), and the
   release's installer matches it. GitHub's API offers no way to add an artifact to a run, so a file
   swapped after the run is caught here;
5. the key is trusted by every `desktop-v` release on `main` (§5), read the way the app reads the
   file.

Then it names the previous desktop release and prints, from there, the keys in the release's signers
file, by fingerprint, each one the previous release did not trust marked NEW and each one it trusted
that this release dropped marked DROPPED, and the commits since that release. The previous release
is the highest earlier one that has its signature, or that came before signing existed; one that was
never signed (cut again after its artifact expired, say) was never offered by an app's update check,
so it is skipped and named. Only the previous release counts, because anyone with write access can
add a tag; when it has no signers file, the script says it compared nothing. Both lists are a
reading aid for the owner, not a lock (see "Remaining risks"). After the touch it checks the new
signature against the release's own signers file (the hash algorithm and both flags included) and
uploads it. The artifact is kept for 14 days after the build, so the owner signs within 14 days, or
cuts a new version.

### 7. What the app never tells a player

No app text, and nothing that answers a failed or refused update, tells a player to download an
installer by hand. That is exactly how an attacker would bring in his own file. First-install
instructions, the slow-line note in spec 0016 and the both-keys-lost path (§5) stay as they are.

## Consequences

### Positive

- A hijacked GitHub account or token can still publish a release, but no installed app runs it,
  unless the owner signs a release built from a `main` the attacker changed (see "Remaining risks").
- An old signed installer cannot come back under a higher version.
- The trust anchor lives outside GitHub, on two devices that need a touch and a PIN.

### Negative / Accepted Trade-offs

- **One manual step per desktop release.** No app installs the release until the owner installed it
  on his own PC and signed it.
- **The check protects from the version that contains it onward.** An app released before it takes
  its next update without a signature check.
- **Releases stay mutable.** The `.sig` is uploaded after the release is published, so turning on
  GitHub's immutable releases would break this step.
- **The release workflow must keep one artifact, `desktop-installer`, with the final signed installer and
  its `.sha256`** (ADR-0082), because the script compares the release with it.

### Remaining risks

- **A changed `main`.** `main` takes a pull request with no approving review, and a token with the
  right rights can approve the release environment through the API. So a stolen token alone can get
  a build from a changed `main` through every check in the script: the checks prove that the files
  are what `main` built, not that `main` holds only the owner's changes. The worst such change is
  one line: a key swapped in the signers file. After one signature by the owner, the attacker can
  sign every later update himself. The script shows the keys by fingerprint and marks a key that the
  previous release did not trust, and it lists the commits since that release. That is a reading
  aid, not a lock. Both lists start at a tag that anyone with write access can move or add. And once
  the signing computer builds, tests or runs anything from the changed `main`, the script included,
  the attacker's code decides what the owner sees. The key list also shows only what the signers
  file says: a changed `main` could make the build embed another file and leave that one alone.
  Closing this needs either a signing environment that never runs code from this repository, with a
  pinned copy of the script, or a review of every change on `main` that a GitHub login alone cannot
  give. Both are outside this ADR.
- **The signing computer.** The key has no screen. A computer under someone else's control can ask
  it to sign a file of their choice while the owner believes he signs his own.
- **A stolen key whose PIN is known** signs like the owner. Rotation (§5) races the attacker, and an
  app that never installed the rotation keeps trusting the stolen key.
- **A freeze.** Someone with write access can delete releases, or publish a higher release with a
  junk `.sig`. The app then tries that release at every start and refuses it before the installer
  download, until it is removed: each start waits for the check and two small downloads, and the
  main window says why. This stops updates; it does not run anything.
- **No player can decline a signed release** (#1679). A release the owner signed installs at every
  app's next start. Installing and starting it before the signature (§6) is the check. #1456
  reviewed it on 2026-12-13: the decision stays; the check has findings in #1709, and a case this
  text did not weigh is #1718 (`docs/security/pre-launch-review.md`, flow 2).
- **Mix and match.** Deleting newer releases makes an older signed one the newest. It is still a
  release the owner signed, and never older than the installed version.
- **A signature cannot be taken back.** A signed release that was taken down can be published again
  under its tag by anyone with write access who kept its three files, and so can a signed version
  number that is used again.
- **First installs and installs by hand** are not covered by this check (#1443, #1456 item 1). The
  #1456 review of 2026-12-13 confirmed it and added the case to #1443
  (`docs/security/pre-launch-review.md`, flow 1). Since ADR-0082 the installer carries the owner's code
  signature. The installer asks for no admin rights since #1707, so the player sees the publisher only in
  SmartScreen's warning about a downloaded file, when there is one, and in the file's properties. Windows
  does not stop a file that names another publisher or none, and a changed `main` (above) gets our
  signature too.

## Alternatives Considered

### A. Sign the installer (`.exe.sig`), as the ticket first proposed

Rejected: it lets a signed old installer come back under a higher tag (§3). It costs the same work.

### B. A namespace per version (`-n lotro-desktop-release-X.Y.Z`)

It binds the version too, but it uses the namespace for data, and every check would need a pattern.
Signing the checksum file binds the version with no special rule.

### C. Authenticode on the update path

Ruled out by the owner on 2026-11-29: #1443 stays about the publisher name and SmartScreen. A
certificate proves an identity that a CA issues, not a key only the maintainer holds, and signing in
CI can be started by a hijacked account.

### D. Ed25519-sk, OpenPGP, minisign, Sigstore keyless

.NET 10 has no built-in Ed25519, and OpenPGP needs a parser package. minisign keys live on disk with
no touch. Sigstore's keyless signing trusts the GitHub login, which is the very thing under attack.

### E. Check the signature in the update check and offer the newest verified release

The install must check again anyway, because the files can change between the check and the install,
and a freeze stays possible. A refusal at install time tells the player why, as the ticket asks.

### F. Draft releases with immutable releases on

It goes against the "no draft" decisions (#45, #1637) and adds nothing over the signature.

### G. Full TUF (timestamps, snapshots)

It would also stop a freeze and a mix and match, but it needs an online timestamp key and more
moving parts than one maintainer with two keys can keep.

### H. A fourth address in `InstallAppUpdateCommand`, or a computed one on the record

Every address is pinned to the version already, so a fourth one would change the contract, an
assertion and the validator for nothing the version does not already decide.

### I. Make the owner type the version before the touch

The touch and the PIN already stop him right after the commit list, and a second prompt goes against
"one manual step per desktop release".

### J. A local record of each signed release, or a pinned copy of the script

The script could keep, in the owner's checkout, the commit of every release it signed and start the
commit list there, and the owner could run the copy of the script from the last signed release. Both
stop a moved tag only until the signing computer runs code from the changed `main`; after that,
the attacker's code can change the record, the pinned copy or the tools they call. They would cost a
record protocol, a second way to start the script and a script change that takes effect one release
late, for a window the attacker chooses. The real fix is the separate signing environment named
under "Remaining risks".

### K. Check each earlier tag against the run that built it

GitHub does not keep run records for good, so a long gap between two releases would leave nothing to
check against, and a deleted and re-created release would pass anyway.

## Amendment (2026-12-21): the checks around the test install and the previous release

**Ticket:** #1709. **Owner decision:** the "Owner decision" comment on #1709 of 2026-12-21 (points 1
and 3), which answers point 3 of the "Owner decision" on #1456 of 2026-12-13.

### What changes

- **§6, the test install.** Before the owner installs the release for his test, he checks that the
  downloaded installer is the file he signed. His Certum script prints, next to `MATCH`, a `Get-FileHash`
  line with its hash, and the runbook names two fallbacks. Without that, the test install could run a
  file that a write credential swapped on the release before any check ran: code of the attacker's
  choice, which can ask for admin rights itself. Check 4 still catches a swap made after the test. This
  fixes the #1709 finding named under "No player can decline a signed release".
- **§6, check 3** also refuses a run in which a job that ran, in any attempt, was not in GitHub's hosted
  runner group, and the script prints the run's attempt and its start. The owner's Certum script makes
  the same check before it signs (ADR-0082, "Remaining risks, as they stand now").
- **§6, the previous release** is now the highest earlier release whose `.sig` verifies with the key in
  use alone, whose `.sha256` names its own installer, and whose tag points at the commit of a "Desktop
  release X.Y.Z" run on `main` that the owner approved (the approvals that runbook step 4 also reads).
  Every release it passes over is named, with the reason. A release from before signing, or one never
  signed, no longer starts the lists. So an added tag needs a signature that only the owner's key makes,
  and a moved tag needs an approved run of that version at its new commit. The ticket's first plan
  checked the signature against that release's own signers file instead; that passes once an attacker
  has put his key into `main`'s signers file, which is the attack the lists are there to show.
- **"A changed `main`"** no longer says that both lists start at a tag anyone with write access can move
  or add: they start at a release this key signed at a commit the owner approved. The rest of that risk
  stays as it is: once the signing computer runs code from a changed `main`, the script included, the
  lists can lie. **"The signing computer"** stays as it is.
- **§5:** a deleted tag still hides a release from the key check, but since the `desktop-v` tag ruleset
  (ADR-0070, amendment of 2026-12-21) only the repository admin can delete one.

### Alternative K, in part

K rejected a check of each earlier tag against the run that built it: run records are not kept for
good, and a deleted and re-created release would pass. This amendment checks only the previous release,
and answers both. A release whose run record is gone is passed over and named, never a refusal, so the
lists only get longer; a refusal would let any write credential that deletes a run record block every
signing. A re-created release would also need the owner's signature over a `.sha256` that names its own
installer, which the signature check asks for.

## Implementation Notes

- `ReleaseSignatureVerifier` and `SshWireReader` in
  `src/Patcher/LotroKoniecDev.Application/Features/AppUpdating/`; the policy constants
  (`SignatureNamespace`, `SignatureAssetName`, `MaxSignatureFileBytes`) in `DesktopReleasePolicy`;
  the error `DomainErrors.AppUpdate.SignatureInvalid`; the log event 5308.
- Tests: `ReleaseSignatureVerifierTests` in `Tests.Unit` (software keys from
  `ReleaseSignatureBuilder`, every refusal and the `mpint` edge cases) and in `Tests.Infrastructure`
  (the real keys on Windows x86). `tests/Shared/DesktopReleaseSignatureGoldenCases.cs` holds two
  signatures the real keys made over a version 0.0.0 file with an all-zero hash, which can never
  approve a real release.
- `scripts/sign-desktop-release.sh` and its self-test `scripts/tests/sign-desktop-release.tests.sh`.

## References

- OpenSSH `PROTOCOL.sshsig`, `PROTOCOL.u2f`, `ssh-keygen(1)`
- Spec 0016, "Release assets", "Update", "Signing"
- `docs/deployment/runbook.md`, "Cutting a desktop release"
