# ADR-0082: The release workflow signs the desktop app with the owner's Certum certificate

**Status:** Accepted
**Date:** 2026-12-13
**Decision-makers:** Solo maintainer (the "Owner decision" comments on #1443 of 2026-12-06,
2026-12-11 and 2026-12-13)
**Related:** ADR-0070 (desktop releases, amendments of 2026-12-07 and 2026-12-13); ADR-0080 (the
hardware-key signature on updates); ADR-0067 §7 (third-party services are outside our trust
boundary); spec 0016 (the installer and its workflow); tickets #1443, #1637, #1709

## Context

Windows tells a player who made a program only when the program carries a code signature. The desktop
app had none, so Windows warned about an unknown publisher at the install and at every start. The wiki
makes a signed app and installer a condition of 1.0 (`Wersje-systemu`, condition 3).

The owner chose a Certum Open Source Code Signing certificate in the cloud, used by the release
workflow. With it, the private key never leaves Certum. Whoever wants a signature logs in with the
account's e-mail and a 6-digit one-time code, and Certum's client, SimplySign Desktop, then offers the
certificate to Windows. That login is made for a person with a phone. Certum describes no way to log in
from a build server.

## Decision

### 1. Inno Setup signs our three files

The compiler signs `LotroPoPolsku.exe`, the uninstaller and the installer through one `SignTool`
command (`installer/LotroPoPolsku.iss`). It is the only place that can sign the uninstaller, which is
made during the compile. The other files in the installer are other makers' work, `datexport.dll`
included, and we never sign them. Every signature carries a timestamp, so it stays valid after the
certificate ends. The `.sha256` is written after the signing, because the signature changes the file.

### 2. Certum's own client logs in with no person present

The `sign` job installs one pinned version of SimplySign Desktop, checks its SHA-256 and its publisher,
and starts it with `/autologin <account> <code>`. The code is computed from the seed inside the QR code
that Certum gives for the phone app.

Certum does not document `/autologin`. We rely on it because:

- Public projects use it on the same runner image. g-lite's own script signed in run 48848119192 of
  `csmarvz/g-lite` (2026-12-11). Another script signed in run 48294018627 of
  `vi-translator/vi-translator-desktop` (2026-12-09, the version we pin). Two earlier attempts of that
  run could not log in, on the same commit, for a reason we do not know.
- The version is pinned, so a newer client cannot take the switch away without a change of ours.
- When it fails, no release goes out (§5).

Nobody can answer a window on a build machine, so the client's login and PIN windows are switched off
before the login. A lost session then fails the signing instead of hanging the job.

### 3. Four jobs, and the login meets nothing it does not need

| Job | Sees the login | May write to the repository | Runs our app or a NuGet package |
|---|---|---|---|
| `build` | no | no | NuGet packages, in the build |
| `sign` | yes, in one step | no | no |
| `install-test` | no | no | our app |
| `release` | no | yes | no |

The login is two secrets of the `desktop-release` environment: `CERTUM_EMAIL` and `CERTUM_OTPAUTH_URI`,
the whole `otpauth://` line of the QR code. Only the login step reads them, and it clears them from its
environment before it starts any program. Nothing prints the account, the seed or a code.

The `sign` job checks out only the few files it uses, so the files that run next to the login are a short
list that the owner can read before the first approval. The installer's SHA-256 goes to the later jobs as
a job output, which no other job can change, so the file that is published is the file that was signed and
tested.

`install-test` runs on a machine that never saw Certum's client. So it proves what a player's Windows
sees: each of the three signatures is valid, has a timestamp and holds the certificate of its issuer.
The last point matters because of a report (`Le-Syl21/ssign` #15): without that certificate inside the
file, the Windows prompt can say "unknown publisher" although the signature is valid. We did not test
that ourselves. `signtool` puts that certificate in without being told to (no `/ac`): the published v2.1.0
exe of `vi-translator/vi-translator-desktop`, signed with the same client and runner image, holds it.

### 4. Two approvals for a release, in the browser only

Two jobs name the `desktop-release` environment, one after the other, so GitHub asks the owner twice
(owner decision of 2026-12-13). The first approval lets the run sign. The signed installer is then
installed and tested, and the second approval publishes it. So players get exactly the file that
passed the test.

The owner approves a desktop release only in the browser, and no stored access token may have the right
to approve one (owner decision of 2026-12-13, the same rule as for the website's production deploy,
#1440). GitHub lets a reviewer's token approve through the API, and a token with write access to the
repository's administration can take the approval away. With such a token and a changed `main`, someone
could take the signing login. The rule is kept by hand: nothing in the workflow can check it.

A refused second approval creates no tag and no release, and the version number stays free. But the
signed installer stays on the run page for 14 days, and anyone who is signed in to GitHub can download
it there.

### 5. No unsigned release

A missing secret, a failed login or an unsigned file ends the run before any tag. There is no switch
for an unsigned release. When Certum is down or the certificate has ended, the release waits, or a pull
request takes the signing step out.

### 6. A pull request signs with a certificate of its own

On a pull request the `sign` job names no environment, so it waits for nobody and has no secret. It
makes a self-signed certificate that lasts a day and signs with the same Inno Setup command. Nobody
trusts that certificate, so Windows reports `UnknownError` for the file instead of `Valid`, and the
install test expects exactly that.

A pull request therefore proves the signing command, the three signed files, the install, the update
and the uninstall. The two Certum scripts are tested there too, with a stand-in client and made-up values
(`scripts/tests/desktop-release-certum.tests.ps1`). What a pull request does not prove:

- that Certum accepts the login, the client's settings, or that no PIN window opens;
- the real certificate, or that its issuer's certificate is inside the file (a self-signed certificate
  is its own issuer, so that check cannot fail there);
- a damaged signature, which also reads `UnknownError`;
- the environment and its approvals, what the Windows prompts say, or an update over an unsigned
  version.

The first release after a change to the login is the proof of those.

## Consequences

### Positive

- Windows names the publisher where it warns about a downloaded file. No admin prompt names it: since
  #1707 neither the app nor its installer asks for admin rights.
- A look-alike installer that someone else built cannot carry the same publisher name. (A copy of our own
  signed exe can; see "Remaining risks".)
- The job that can sign in the owner's name cannot publish, and the job that publishes cannot sign.

### Negative / Accepted Trade-offs

- A release needs one more approval, and a desktop release now depends on Certum being up.
- The workflow relies on a switch that Certum does not document and can remove.
- Every release downloads Certum's client, about 280 MB.
- The certificate names the owner, and everyone can read it in every signed file.
- Windows SmartScreen can still warn about a new file until enough people have run it. A signature does
  not skip that, whatever the certificate costs.
- A certificate lasts about a year and then has to be bought again (runbook, "The signing login").

### Remaining risks

- **A stolen login.** Whoever has both secrets can sign any file in the owner's name until the owner
  replaces the seed, and those files stay trusted unless the certificate is revoked with a date before
  their timestamps (runbook, "The signing login"). The owner accepted this on 2026-12-11. It does not reach installed apps: an update
  also needs the owner's hardware key (ADR-0080).
- **A changed `main`.** A change to the workflow, to `scripts/ci/desktop-release-*` or to `installer/`
  runs in the `sign` job. If the owner approves the first gate without reading that change, it can take
  the login. The runbook asks the owner to read the diff of those files before the first approval. It
  starts that diff at the commit of the last run the owner approved. The last green run or a `desktop-v`
  tag would not do: a changed workflow can turn green with no approval, and anyone with write access can
  move a tag, and both would make the diff look empty.
- **Our own exe beside someone else's DLL.** The app loads its native libraries from its own folder. So a
  copy of our signed exe in another folder, next to a changed library, runs that library under our
  publisher name. If the app asked for admin rights at start, the library would get them after a prompt
  that names the owner, and a timestamped exe stays valid for good. **So the first approval of a `sign`
  job, a login try included, waits until #1707 is merged** (owner decision of 2026-12-13 there, case SG.1).
  Since #1707 the app asks for no admin rights, so the library gets only the rights of whoever started it,
  and no signed app that asks for them at start ever exists.
- **Our own uninstaller beside someone else's data file.** The uninstaller is signed too, and it does what
  the file `unins000.dat` next to it says. That file is not signed. A changed one can make a copy of our
  uninstaller ask for admin rights, under the owner's name, and then run any code (found in Inno Setup's
  source, `Setup.Uninstall.pas`; not tried). Every signed Inno Setup uninstaller of any maker works the same
  way, so leaving ours unsigned would close nothing for the player. Accepted.
- **Another Certum account in the secrets.** Nothing compares the certificate's holder with a fixed name:
  that would put the owner's full name from the certificate into this repository as a setting, for a case
  that needs admin rights on the repository or a mistake by the owner. Instead the install test prints the
  holder's name, and the owner reads it before the second approval and again before the hardware-key
  signature.
- **A machine that is not GitHub's.** Someone with admin rights on the repository could register a
  machine under the name `windows-2025`, and it might then be given the `sign` job and read the login.
  Nobody has tested this (#1709, case F5.5). The check planned there runs after the release, so it
  cannot protect the login.
- **The account and the code are on the client's command line** for as long as it runs. The machine
  belongs to one job and is thrown away after it.
- **An old run started again.** For 30 days GitHub can re-run a release run from before this change,
  with the old workflow, and it would publish an unsigned installer. It still needs the owner's
  approval (#1709, case F5.4).

## Alternatives Considered

### A. `ssign`, a community program that talks to Certum over HTTPS

It needs no Windows and no 280 MB client, and its code at the version we read sends the login only to
Certum. Not chosen: it is one more party that could sign in the owner's name, while Certum already holds
the key, so Certum's own client adds nobody new to trust. It also writes the signature itself, and two
mistakes in that code stayed unnoticed until July 2026. It is the plan B if `/autologin` goes away, and
then it gets only the 6-digit code.

### B. A ready-made GitHub Action around SimplySign Desktop

Rejected: an outside action would see the login. We use the method and not the action.

### C. Our own client for Certum's HTTPS interface

Rejected: the interface is not documented, so we would maintain a guess.

### D. The owner types a code from the phone for each release

It is the safest choice, because nothing stored could sign. Rejected by the owner's decision of
2026-12-11. A code also lives for 30 seconds, so the job would need its own way to receive it in time.

### E. Sign on the owner's computer, or with a card and a reader

Ruled out by the owner on 2026-12-11.

### F. SignPath Foundation, Azure Artifact Signing, an EV certificate

SignPath's terms exclude a project with a proprietary part, and we ship `datexport.dll`. Azure's service
takes single developers only from the US and Canada. An EV certificate costs more and has not skipped
SmartScreen since 2024.

### G. One approval, in one job that signs and publishes

The install test would run on the unsigned installer first, and one approval would then sign and
publish. It keeps ADR-0070's rule. Rejected by the owner on 2026-12-13: no run would ever install the
signed file before players do, a signing mistake would use up a version number, and the login would sit
in the job that may write to the repository.

### H. One approval before the signing, and then a release with no second one

Rejected: ADR-0070 (2026-12-07 amendment) already refused an approval that comes before the install
test.

### I. Three jobs, with the install test inside `sign`

Rejected: our own app and its packages would run beside the open Certum session, and a test that failed
for a passing reason could not run again without another signing.

### J. The `signtool` call for the exe in a step of its own

Rejected: the installer's `[Files]` line does the same with the `sign` flag, and Inno Setup already
retries a failed signing.

### K. Delivery through the Microsoft Store, where Microsoft signs

It would remove the problem. Not possible today: the app asks for admin rights, changes another
product's files and ships Turbine's library.

## Implementation Notes

- `.github/workflows/desktop-release.yml`; `scripts/ci/desktop-release-certum-install.ps1` and
  `scripts/ci/desktop-release-certum-login.ps1` with one self-test; `installer/LotroPoPolsku.iss`
  (`SignToolName`).
- The login script checks its code generator against the vectors of RFC 6238 before every login. A wrong
  generator would look exactly like a refused login.
- It refuses an `otpauth://` line with no `algorithm`. The common default is SHA-1, Certum uses SHA-256,
  and the public scripts guess differently.
- The method comes from public scripts, mainly `TIANLI0/codesign` and `learn-more/certum-signing`. The
  code is our own.

## References

- #1443 (the options, the owner's decisions), wiki `Wersje-systemu`
- `docs/deployment/runbook.md`, "Cutting a desktop release" and "The signing login"
- `docs/security/pre-launch-review.md`, "The signing step"
- [RFC 6238](https://www.rfc-editor.org/rfc/rfc6238) (one-time codes)
- [Inno Setup: SignTool](https://jrsoftware.org/ishelp/topic_setup_signtool.htm)
- [DigiCert: best practices for timestamping](https://www.digicert.com/best-practices-timestamping/) (a
  timestamp older than the revocation date keeps the signature valid)
- [GitHub: deployments and environments](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments)
