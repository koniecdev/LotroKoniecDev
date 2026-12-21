# ADR-0081: The desktop app sends error reports to Sentry, on a click, with a sender of its own

**Status:** Accepted
**Date:** 2026-12-13
**Decision-makers:** Solo maintainer (owner decisions of 2026-12-07, in the body of #1674, and of
2026-12-13, in its "Owner decision" comment)
**Related:** spec 0020 (what a report holds and how the app behaves); ADR-0067 §5 and §7 (a written
reason for own protocol code; input from outside our trust boundary); ADR-0069 (what the app may
read and change); ADR-0033 (the desktop app); ADR-0008 §2 (no cloud SDK in the deployed services);
tickets #1672, #1673, #1674, #1675; spec 0021 (the amendment of 2026-12-14); #1723 (the amendment of
2026-12-20)

## Context

The desktop app (ADR-0033) writes a log and, since #1672, every error no code caught. The log stays on
the player's computer, so we learn about an error only when a player finds the file and sends it on
Discord. The wiki makes error reports a condition for 1.0 (`Wersje-systemu`, 1.0 point 6).

Three things limit the design:

- **The law.** Sending anything from a player's computer falls under the ePrivacy rules, personal data
  or not. The sources are in "The legal reasoning" below.
- **The privacy policy names exactly what the app sends** (#1673, and `.claude/rules/patcher.md`). So
  every field that leaves the app must be one we chose.
- **The exe is tested only on Windows**, in a workflow that is not a required check (#1450). The patcher's
  Application and Infrastructure are tested on Linux in the required one.

## Decision

### 1. Reports go to Sentry, in the EU

They go to Sentry's free Developer plan, in an organization that stores its data in the EU (Frankfurt).
The plan takes 5,000 errors a month. Past that limit Sentry drops reports and sends no bill. The data
processing agreement (DPA) is accepted, and no report is sent under an account without it: Sentry's terms
forbid personal data before that.

### 2. A report goes out only on a click

"Wyślij raport" is the one thing that sends. The control next to it names what goes and to whom, links
to the policy and offers the exact text. Automatic reports need a consent of their own and come in #1675
(amendment of 2026-12-14 below: a crash, with consent, goes out at the next start with no click).

### 3. The app builds and sends the report itself, without the Sentry SDK

`SentryErrorReportSender` posts Sentry's documented envelope with its own `HttpClient`. The report, the
scrubber and the payload are a slice in the patcher's Application. ADR-0067 §5 asks for a written reason
for own protocol code. There are five:

- **It sends only what we list.** The SDK adds more by default, and a later version can add something new
  without a change of ours. The policy promises an exact list.
- **It is tested in the required check, on Linux.** The ticket allowed the SDK only in the exe.
- **It fits the two separate consents of #1675.** In the SDK, a dropped event also skips the crash mark of
  its session, so "statistics yes, reports no" would need our own crash marker anyway.
- **It adds no package.** The SDK is a 70 MB restore and an 860 KB library for one request.
- **Sentry allows it.** Its terms say: "Customer may create its own SDKs or select from reference SDKs".

### 4. The address of the Sentry project is built in

The DSN is a constant, like the translation server's address. It is public by design: it only lets a
caller add reports. A test pins its host to Sentry's EU ingest domain, so a project in another region
cannot slip in.

### 5. The policy states both retention times, and nothing waits for the trial

The Sentry account has trial limits until 2026-12-27. Reports sent up to that day are kept for 90 days, and
later ones for 30 days. Sentry's backups keep them for up to 14 days more. The policy ties each number to the
day a report was sent, so the text stays true after the trial.

### The legal reasoning

Nobody with legal training checked this part. It is the reasoning the owner accepted in #1674.

- EDPB Guidelines 2/2023 on ePrivacy art. 5(3), version 2.0: software that calls an API over the network
  is covered (§33), and so is information the software makes on the device and sends to a server (§53).
  Whether the data is personal does not matter (§12). So every send needs consent or an exemption.
- The Polish PKE act, art. 399 ust. 3 pkt 2: no consent is needed for a service the user asked for. A click
  on "Wyślij raport" is that request. An informed click also looks like consent under ust. 1.
- GDPR: the legal basis is art. 6(1)(f), our interest in fixing the app. Art. 13 asks us to tell the player
  before the send. The note, the policy link and the preview all stand next to the button.

## Consequences

### Positive

- One click replaces "find a file and send it on Discord".
- The player can read every byte that describes them before it goes out.
- The sender can be tested against a stub server on any OS. No test needs Sentry.

### Negative / Accepted Trade-offs

- **We maintain the envelope code.** It is about 100 lines over a published, versioned format.
- **#1675 must be planned again.** Its technical part is written around the SDK's sessions and offline
  cache. Done in the amendment of 2026-12-14 below.
- **Some crashes stay unseen:** a fault inside `datexport.dll`, a stack overflow, a killed process, and a
  fault before the crash handler is attached. None of them raises a managed exception we can record.
- **Strangers can use up the monthly quota**, because the DSN is public. Then honest reports are dropped
  until the next month.
- **A 2xx answer does not prove that Sentry kept the report.** Its limits work with a short delay.
- **Some names can stay in a report** (spec 0020, "Scrubbing"). The preview shows them, and the policy says so.
- **Deleting one report deletes its whole Sentry issue.** Sentry cannot delete a single event.
- **The policy relies on settings of the Sentry project, which no test of ours sees.** The first real report
  (2026-12-13) came back with the sender's country and city, although the report asked for no IP address and
  the storing of addresses was off. Sentry documents it: the location needs a scrubbing rule of its own.
  The runbook lists the settings.

ADR-0008 §2 still holds: it forbids cloud SDKs in the deployed services, and this decision adds none.

## Alternatives Considered

### A. The Sentry SDK in the exe

It works. A probe against a local stub showed that a transport of our own can see a failed send, that
`BeforeSend` can remove the added data, and that a crash of an earlier run can be rebuilt by hand. It takes
about 30 lines of settings plus that transport. It also brings an offline cache and session counting.
Rejected by the owner for the reasons in §3.

### B. The SDK only to build the envelope, with our own HTTP call

It saves 60 to 80 lines of JSON code. Rejected: the whole package for a small part of the work. It is the
best fallback if the format ever becomes hard to follow.

### C. An endpoint in our translation API

Rejected. Error reports are not the translation system's job, and we would have to build storage, grouping
and alerts.

### D. A self-hosted tracker (Bugsink)

Rejected. It is one more server to run, update and secure, for the same result.

### E. Automatic sending, backed only by the policy or the terms

Rejected. A line in a policy is not consent.

### F. Only "copy the report", with no tracker

Rejected. It needs no new recipient, but few players would paste the text, so the problem stays.

### G. A marker the app deletes when it ends cleanly

It is the only design that would also notice a native crash. Rejected for now: it asks wrongly after a power
cut, a killed process or an update that closes the app by force.

### H. A merge or a release that waits for the end of the trial

One number in the policy instead of two. Rejected by the owner: two weeks with no merge or no release.

## Amendment (2026-12-14): automatic crash reports and usage statistics, with consent

**Ticket:** #1675 (M4-22). **Owner decisions:** the body of #1675 (2026-12-07) and its "Owner decision"
comment of 2026-12-14. **Spec:** 0021.

### Why

§2 kept every send behind a click, and "Negative" above said #1675 must be planned again without the SDK.
The wiki asks for two separate consents at the first start, for automatic reports and for usage statistics,
both withdrawable in the settings (`Wersje-systemu`, 1.0 point 6).

### What changes

1. **§2 now reads:** a report goes out on a click, or, for a crash only, at the next start with no question
   when the player ticked "Wysyłaj raporty o błędach automatycznie". Other errors keep the button (owner
   decision 3). Such a report carries the tag `send=auto`; a report with no `send` tag was sent by a click,
   so a click report keeps the exact text spec 0020 pins.
2. **Usage statistics are Sentry `session` items, built by our own sender** (§3 holds). A session starts
   after the update and after the question, so an update that closes the app by force leaves no false
   `abnormal`: alternative G's objection does not reach sessions. The crash marker of spec 0020 tells a
   crash from a killed process at the next start.
3. **A random installation id**, new for each app version, goes only with the statistics, and only while
   they are on (owner decision 2). Release Health counts players only by that id.
4. **One gate.** Every automatic send asks the consent store right before its request, so a switch turned
   off stops the next send by construction.
5. **The consent lives in its own file**, `data\consent.json` (owner decision 1). `config.json` stays as it
   was.

### The legal reasoning, for the two consents

Nobody with legal training checked this part either.

- A send with no click is access to the device under ePrivacy art. 5(3) (EDPB Guidelines 2/2023, §33 and
  §53), so it needs prior consent: PKE art. 399 ust. 1. Ust. 1 also asks that the player is told before
  that they can change the choice in the software's settings, and ust. 2 lets the consent be given there.
- GDPR: the legal basis of both purposes is art. 6(1)(a), consent. One box per purpose (EDPB Guidelines
  05/2020 on granularity), never ticked in advance (CJEU C-673/17, Planet49). Withdrawing is one switch,
  as easy as giving (art. 7(3)). `data\consent.json` with its text version and times, together with the
  texts kept in this repo, shows what the player agreed to (art. 7(1)).
- A random id sent next to the IP address is an online identifier (GDPR recital 30), so the policy names
  it. Sentry hashes it before it stores it, which makes it pseudonymous, not anonymous.

### Consequences

- **The player cannot read an automatic report before it goes out.** "Positive" above holds for a click
  report only. The question window says that names may stay in an automatic report.
- **Anyone with the DSN can add sessions too**, as they can add reports (§4). Release Health numbers can be
  inflated by a stranger, and nothing of ours can tell.
- **Some runs are counted wrongly** (spec 0021, "Known gaps"): a crash before the hand-over, a marker that
  cannot be read, a player back after more than five days.
- **The policy cannot name how long Sentry keeps session data.** Sentry publishes no period for it, so the
  policy states the criterion, the period Sentry sets for our plan (owner decision of 2026-12-14, which replaces
  decision 4 of the same day). A later ticket writes the number in when a person at Sentry gives it.

### Implementation notes

- Consent: `src/Player/LotroKoniecDev.DesktopApp.Presentation/Consent/`.
- Sessions: `src/Patcher/LotroKoniecDev.Application/Features/UsageStatistics/`, the adapters
  `SentryUsageSessionSender` and `UsageSessionStore` in `LotroKoniecDev.Infrastructure`, and the envelope
  framing they share with `SentryErrorReportSender`: `SentryEnvelope`.

## Amendment (2026-12-20): a failed update sends the installer's log

**Ticket:** #1723 (M4-26). **Owner decisions:** the "Owner decision" comment on #1723 of 2026-12-20 (the
length of the log, the policy's wording, the app's texts). **Spec:** 0020, "A failed update".

### Why

A failed update showed a line with no "Wyślij raport". Its cause is in Inno Setup's own log, and a report
with the app's log would carry nothing useful, so spec 0020 left it out. We never heard about failed updates.

### What changes

1. **Two lines offer the report:** the installer that ended with an error while the app still ran, and the
   start that the installer made after a failed install. The report carries `updates\update-install.log` in
   place of the app's log, as the attachment `update-install.log`.
2. **The whole log of the last attempt, within 256 KB** (owner decision 2). Inno Setup writes a new log for
   each attempt, and the last 200 lines can lose the cause: a failed restore writes a line per file per try.
3. **A report carries one log, picked together with its texts.** One value holds the reader, the attachment
   name, the limit, the note, the preview label and the line for a missing log, so the installer's log never
   shows under the texts of the app's log.
4. **The app deletes or empties the old log before each Setup.** The line after the installer's restart needs
   no check: Setup restarts the app only after its install step, long after it opened and overwrote its log.
   For the other line, a delete before the start is simpler than comparing times, and it makes "the log is
   missing" true.
5. **§2 holds:** only a click sends this report. The consent to automatic reports covers crashes only.

### Alternatives considered

- **Both logs as two attachments.** The app's log adds only what the message already says (the exit code and
  the versions), and it sends more data.
- **Automatic sending.** Owner decision 3 on #1675 keeps every error but a crash on the button.
- **Copy the installer's log into the app's log at the next start.** The installer's lines, with the names of
  other programs, would then ride in every later automatic crash report, which has no preview.
- **The installer posts the report itself, from its Pascal code.** No preview and no click (§2), and a
  second sender (§3).
- **Counts in the usage statistics.** They need consent, and they say that something failed, not why.
- **Compare file times to find an old log, or a log name per attempt in the update record.** See point 4.
  The second needs a change to the record and a clean-up step, and removes nothing the delete leaves.
- **A flag that the report's control checks in several places.** The label, the note, the folder and the
  limit change together, so one value picked once leaves no way to mix them.
- **The last 200 lines, as for the app's log.** See point 2.

### Consequences

- **The installer's log holds more kinds of data:** the time zone, the versions of Windows and Inno Setup,
  paths of the app's files and the temp folder, and the names of programs that used the app's files. The
  scrubber removes the user folder and the names it knows. A OneDrive folder named after a company or a
  school stays (spec 0020, "Limits"). The preview shows it all, and the policy lists these kinds of data.
- **A log that another program holds for more than about five seconds fails the update** as a disk error,
  which can be reported with the app's log. Setup could not create its log then either.

### Implementation notes

- The log source: `ErrorReportLog`, `ErrorReportLogSource` and `ErrorReportLogSources` in
  `src/Player/LotroKoniecDev.DesktopApp.Presentation/ErrorReporting/`. The exe builds them from the reader
  of its log and the keyed reader `InfrastructureDependencyInjection.InstallerLogReaderKey`.
- The file name: `DesktopReleasePolicy.InstallerLogFileName`. The delete: `AppUpdateWorkspace.PrepareInstallerLogPathAsync`.

## Implementation Notes

- Report, scrubber, payload and command: `src/Patcher/LotroKoniecDev.Application/Features/ErrorReporting/`.
- Ports: `IErrorReportSender`, `ICrashReportStore`, `IDesktopLogReader` in `Application/Abstractions/`.
- Adapters: `SentryErrorReportSender` in `LotroKoniecDev.Infrastructure/Network/`, `CrashReportStore` and
  `DesktopLogReader` in `LotroKoniecDev.Infrastructure/Storage/`.
- The DSN: `src/Patcher/LotroKoniecDev.Primitives/Constants/SentryConstants.cs`.
- The control, the window and the crash recorder:
  `src/Player/LotroKoniecDev.DesktopApp.Presentation/ErrorReporting/`.
- The policy: `PrivacyPolicy.cshtml`, sections 02, 04, 07 and 09.
- Finding and deleting a report: `docs/deployment/runbook.md`, "Error reports from the desktop app (Sentry)".

## References

- Spec 0020, spec 0016, ADR-0008, ADR-0033, ADR-0067, ADR-0069.
- Tickets #1672, #1673, #1674, #1675, #1723.
- Sentry: [envelopes](https://develop.sentry.dev/sdk/foundations/envelopes/),
  [data retention](https://docs.sentry.io/security-legal-pii/security/data-retention-periods/),
  [terms](https://sentry.io/terms/), [DPA](https://sentry.io/legal/dpa/),
  [security and backups](https://sentry.io/security/).
- EDPB Guidelines 2/2023 on the technical scope of art. 5(3) of the ePrivacy Directive, version 2.0.
- Prawo komunikacji elektronicznej, art. 399.
