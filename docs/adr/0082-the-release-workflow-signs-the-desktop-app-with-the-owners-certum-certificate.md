# ADR-0082: The release workflow signs the desktop app with the owner's Certum certificate

**Status:** Accepted (amended 2026-12-14, #1731: the owner signs on his own computer, and no workflow logs in
to Certum; see the amendment below)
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
- A certificate lasts about a year and then has to be bought again (runbook, "The signing login", now "The signing computer").

### Remaining risks

- **A stolen login.** Whoever has both secrets can sign any file in the owner's name until the owner
  replaces the seed, and those files stay trusted unless the certificate is revoked with a date before
  their timestamps (runbook, "The signing login", now "The signing computer"). The owner accepted this on 2026-12-11. It does not reach installed apps: an update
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
  cannot protect the login. (The login is gone since the amendment of 2026-12-14, and #1709 added the
  check to the owner's Certum script too: see "Remaining risks, as they stand now".)
- **The account and the code are on the client's command line** for as long as it runs. The machine
  belongs to one job and is thrown away after it.
- **An old run started again.** For 30 days GitHub can re-run a release run from before this change,
  with the old workflow, and it would publish an unsigned installer. It still needs the owner's
  approval (#1709, case F5.4; see "Remaining risks, as they stand now").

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

## Amendment (2026-12-14): the owner signs on his own computer

**Ticket:** #1731 (M4-29). **Owner decisions:** the two "Owner decision" comments on #1731 of 2026-12-14.
They replace the 2026-12-11 ruling that ruled out alternative E.

### Why

The login of §2 needs the seed inside the QR code that Certum shows once, when the phone app is set up.
That QR code was not kept. Certum's SimplySign manual (section 6.3) gives a new one only through a helpline
reset with an identity check, and the Certum panel has no such option. The owner chose not to reset it, and
to sign on his own computer instead, where he logs in to SimplySign Desktop with the code from his phone, as
every Certum user does. So nothing stored can sign in his name, which is the safety of alternative D,
without D's problem of getting a 30-second code into a running job.

### What changes

1. **The installer is compiled on the owner's computer.** Inno Setup makes and signs the uninstaller during
   the compile (§1), so the compile runs where the certificate is. This replaces, for the installer, point 1
   of the first owner decision of 2026-11-16 on #45 ("built in GitHub Actions"); it follows from the owner
   decision of 2026-12-14. The run still builds the exe on GitHub's runner, and the owner's computer only
   compiles the installer around it and signs.
2. **One build script**, `scripts/ci/desktop-release-build-installer.ps1`, runs the compile and the signing
   for both legs: a pull request runs it with a throwaway certificate, the owner with his Certum
   certificate. It writes a stamp, `X.Y.Z+<12 digits of the commit>.<run id>`, into the installer's product
   version text, so the signed file names the run it was made for. Inno Setup keeps only 50 characters of
   that text, hence the short commit; the run id names one run and so one commit.
3. **The owner's script**, `scripts/sign-desktop-installer.ps1 <run id>`, checks that the run is a release run
   of `main` that he started and that waits at its first approval, and that his checkout is clean and at the
   run's commit, and it refuses a `gh` token with the `repo` or `public_repo` scope, which could approve. It
   refuses to start while SimplySign Desktop runs, downloads the run's exe, waits until he has logged in, builds
   and signs, and closes SimplySign Desktop in any case. While a renewed certificate and the old one are both
   valid, it asks which one (`-Thumbprint`), because the run accepts only the pinned one. It uploads the installer and
   its `.sha256` to a draft release tagged `signed-installer-run-<run id>`, with no target commit. It never
   approves anything. After the first approval it downloads what the run took and compares it with its own
   files byte for byte; when the run did not take it, it deletes the draft.
4. **The `signed-installer` job** replaces `sign` in a release run. After the first approval it takes the
   installer from that draft and refuses it unless exactly one such draft holds exactly the two files, the
   `.sha256` matches, the stamp names this run, and the signature is valid, timestamped, from Certum, holds
   its issuer's certificate and was made with the certificate whose thumbprint is the `desktop-release`
   environment variable `DESKTOP_SIGNER_THUMBPRINT`. It hands the file on as the `desktop-installer`
   artifact, as `sign` did, and deletes the draft. It checks only the installer's signature: `install-test`
   checks the exe's and the uninstaller's before anything is published, as before.
5. **The transport draft is not the "draft for a manual check" that #45 ruled out:** it has no `desktop-v`
   tag, it is never published, and the run deletes it. The release itself is still created published, by the
   `release` job.
6. Both Certum scripts, their self-test and the two secrets are gone. The environment holds no secret.

### §3, as it stands now

| Job | Holds a login | May write to the repository | Runs our app or a NuGet package |
|---|---|---|---|
| `build` | no | no | NuGet packages, in the build |
| `sign`, pull request only | no | no | no |
| `signed-installer`, release only | no | yes: GitHub lists draft releases only to a token that may push | no |
| `install-test` | no | no | our app |
| `release` | no | yes | no |

### §6, as it stands now

A pull request runs the build script with its own certificate, and the self-test of the owner's script and of
the script that takes his installer, with a stand-in for `gh`. It proves the build script on the runner's
Inno Setup, the three signed files, the stamp, the install, the update and the uninstall. It cannot prove the
owner's computer (his Inno Setup, his signing tools, his certificate and his login), the draft as GitHub
hands it to the run's token, or the job states GitHub reports. The first release after this change is the
proof of those.

### Consequences of the amendment

- Positive: nothing stored can sign in the owner's name. No undocumented `/autologin`, no 280 MB client in
  every run, and no client on a machine where nobody can answer its windows.
- Negative: every release needs the owner at his Windows computer with his phone, and a one-time setup
  there: PowerShell 7, Inno Setup 6 for all users, the Signing Tools of the Windows SDK, SimplySign Desktop
  with its autostart off, and `gh` (runbook, "The signing computer").
- Negative: his Inno Setup may be another minor version than the runner's. The install test runs on the
  file he built, but nothing compares the two compilers.
- Negative: the thumbprint must be set again when the certificate is renewed (it ends on 2027-12-13). A
  forgotten update stops the release at `signed-installer`, before anything is published.

### Remaining risks, as they stand now

- **Code from `main` next to the open session.** The build script, the installer script (its preprocessor
  can run programs at compile time) and the owner's script run on the owner's computer while SimplySign
  Desktop is logged in, and with no PIN window any program of his can sign then. So before he runs the
  script he reads what changed in those files and in the workflow since the last run he approved (runbook,
  "Cutting a desktop release"), and the session is open only for the signing. Reading is a help, not a lock,
  as in ADR-0080.
- **Another certificate in the draft.** Anyone who may write to the repository can change the draft. The
  pinned thumbprint stops a file signed with any other certificate, and the stamp stops one signed for
  another run. The variable keeps the owner's name out of the repository. GitHub's docs say that only the
  owner may set the variables of an environment in a repository of a personal account ("Store information
  in variables"); its REST reference speaks of "collaborator access" for the same calls, and nobody has
  tried them with a collaborator's account. If someone else could change the pin, the owner's script still
  compares the file the run took with the one it signed (`MATCH`), the install test prints the holder's
  name before the second approval, and no app takes an update without the hardware-key signature
  (ADR-0080). This replaces "Another Certum account in the secrets" above.
- **A signed installer that no run took.** The draft of a rejected run holds a signed installer that never
  passed the install test, and everyone who may write to the repository can download it. The owner's script,
  still waiting, deletes it when the run does not take it, and the drafts of ended runs at its next start; the
  runbook says to delete it by hand when neither happens.
- **A machine that is not GitHub's** (above) could now be given `signed-installer` and its write token. It
  still needs admin rights on the repository: any credential with them, such as a classic token with the
  `repo` scope (#1709, case F5.5). Since #1709 both of the owner's scripts read every job record of every
  attempt and refuse a run in which a job ran outside GitHub's hosted runner group: the Certum script
  before it signs the exe and again before `MATCH` (a later job whose runner has no group yet is left to
  the next check), and the hardware-key script, on every job, before the touch. Such a machine can still change what its job builds; the
  scripts stop the run before the owner signs it.
- **A run started again.** Since #1709 a re-run never builds and is never signed: the build job and the
  take job refuse every re-run, the owner's Certum script refuses to sign one, and the release job takes one only while its
  commit is still the head of `main` (ADR-0070, amendment of 2026-12-21). A re-run of a release run from
  before #1709 runs its own older checks, so the runbook says never to re-run one.
- Gone with the stored login: a stolen login, the account and the code on the client's command line, and a
  client window that nobody can answer.

### Alternatives considered for this amendment

- **The helpline reset, keeping the login in the workflow.** Ruled out by the owner. It would also keep a
  stored second factor that can sign in his name.
- **D, a code typed into the run.** The job would need a channel to receive a 30-second code in time, while
  this design uses Certum's normal login.
- **A self-hosted runner on the owner's computer**, so the run itself signs. GitHub advises against
  self-hosted runners for public repositories, and a repository runner of a personal account serves every
  workflow. Rejected.
- **Digest signing** (`signtool /dg`, then `/ds` on the owner's computer, then `/di`). It keeps the
  repository's code off the signing computer, but Inno Setup signs the uninstaller during the compile, so the
  run would need three round trips to the owner, and he would sign digests blind. Rejected for now; it is the
  next step if reading the diff ever proves too little.
- **Sign only the installer that the run built.** The exe and the uninstaller inside would stay unsigned,
  and Windows would show an unknown publisher at the app's start (wiki `Wersje-systemu`, condition 3).
  Rejected.
- **The approval comment must equal the installer's SHA-256.** It binds the file with no setting to keep, at
  the cost of a 64-character paste in every release. The owner chose the pinned thumbprint.
- **A draft bound only by its name and target.** Anyone who may write can change those, so the binding sits
  in the signed stamp instead.
- **The owner's computer also builds the exe.** NuGet packages and MSBuild would run next to the open
  session, and the run's pinned SDK would no longer decide the build. Rejected.

## Implementation Notes

- `.github/workflows/desktop-release.yml`; `installer/LotroPoPolsku.iss` (`SignToolName`, `BuildStamp`).
  Since the 2026-12-14 amendment: `scripts/ci/desktop-release-build-installer.ps1`,
  `scripts/ci/desktop-release-take-signed.ps1`, `scripts/ci/desktop-release-shared.ps1` and
  `scripts/sign-desktop-installer.ps1`, with one self-test, `scripts/tests/desktop-release-signing.tests.ps1`.
  The two Certum scripts below went with that amendment.
- The login script checks its code generator against the vectors of RFC 6238 before every login. A wrong
  generator would look exactly like a refused login.
- It refuses an `otpauth://` line with no `algorithm`. The common default is SHA-1, Certum uses SHA-256,
  and the public scripts guess differently.
- The method comes from public scripts, mainly `TIANLI0/codesign` and `learn-more/certum-signing`. The
  code is our own.

## References

- #1443 (the options, the owner's decisions), wiki `Wersje-systemu`
- #1731 (the 2026-12-14 amendment and its owner decisions)
- `docs/deployment/runbook.md`, "Cutting a desktop release" and "The signing computer"
- [Certum: SimplySign manual for Android](https://files.certum.eu/documents/manual_en/SimplySign-Instruction-manual-Android-6-1-2.pdf),
  section 6.3 (a new QR code only through a helpline reset)
- [Inno Setup: VersionInfoProductTextVersion](https://jrsoftware.org/ishelp/topic_setup_versioninfoproducttextversion.htm)
- `docs/security/pre-launch-review.md`, "The signing step"
- [RFC 6238](https://www.rfc-editor.org/rfc/rfc6238) (one-time codes)
- [Inno Setup: SignTool](https://jrsoftware.org/ishelp/topic_setup_signtool.htm)
- [DigiCert: best practices for timestamping](https://www.digicert.com/best-practices-timestamping/) (a
  timestamp older than the revocation date keeps the signature valid)
- [GitHub: deployments and environments](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments)
