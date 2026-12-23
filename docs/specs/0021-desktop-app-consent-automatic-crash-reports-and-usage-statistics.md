# Spec 0021: Desktop app consent: automatic crash reports and usage statistics

- **Status:** Implemented
- **Date:** 2026-12-14
- **Author:** koniecdev
- **Ticket:** #1675 (M4-22); #1737 (M4-31) added the delete after a failed write, with the owner's text
  for the question window in its `Owner decision` comment of 2026-12-21; #1791 made a close of the question
  save nothing, by the owner decision of 2026-12-22 in that ticket's body.
- **Related:** ADR-0081 (the sender of our own, the legal reasoning; amended for this spec), spec 0020
  (the report, the crash marker and the question), spec 0016 (the start of the app and its files),
  ADR-0033 (Polish texts), ADR-0069 (the app writes only under its own folder), ADR-0067 §7 (files and
  answers from outside are checked), wiki `Wersje-systemu` (1.0, point 6), #1673 (the privacy policy's
  desktop app section). The owner's answers: the `Owner decision` comment of 2026-12-14 on #1675.

## Business context

With the report button of spec 0020 we hear only about the errors a player decides to send. We also do
not know how many players run each version of the app, or how often it crashes: GitHub counts downloads,
not players. Sending anything without a click needs the player's consent (ADR-0081, "The legal
reasoning"), and the app never asks for it.

## Goal

At its first start the app asks for two separate consents. With the first, a crash is reported at the
next start with no question. With the second, Sentry's Release Health shows how many players run each
version and how many runs end in a crash. Both can be changed in the settings at any time.

## In scope

- The consent file, the question after the main window opens, and two switches in the settings window.
- One gate that every automatic send asks right before its request.
- The automatic crash report, tagged `send=auto`.
- Usage statistics as Sentry `session` items, built and sent by our own sender.
- The privacy policy, ADR-0081, spec 0020, spec 0016 and the runbook.

## Out of scope

- Automatic sending of errors that do not end the app. They keep "Wyślij raport" (owner decision 3).
- The Windows version in the statistics. Sentry's session items have no field for it, and reports keep
  sending it.
- A retry of a failed automatic crash report at a later start. The failed report stays on the main window
  with "Wyślij ponownie".
- The 90-day retention text of reports sent during Sentry's trial. It goes in its own change after
  2027-04-10, when no such report is left.

## Business rules & edge cases

### The consent file

- `data\consent.json`, next to `config.json`, written at once through the same atomic writer:

  ```json
  {
    "textVersion": 1,
    "askedAt": "2026-12-14T10:00:00Z",
    "crashReports": { "allowed": false, "changedAt": "2026-12-14T10:00:00Z" },
    "usageStatistics": { "allowed": false, "changedAt": "2026-12-14T10:00:00Z" }
  }
  ```

- It is the record of what the player agreed to and when (GDPR art. 7(1)), together with the texts in this
  repo for each `textVersion`. Nothing about the consent is sent to us.
- It is read strictly, once per run, at start. A missing file, a file that cannot be read, a file with a
  missing or wrong value, or a `textVersion` other than the app's own means both purposes are off and the
  question is due.
- `textVersion` goes up only when what a box covers changes. Then the old consents have ended, both boxes
  start unticked, and the app asks again.
- A write that fails keeps the new answer for this run. The player sees an error with a report offer.
- After a failed write the app deletes the file instead (#1737). No file means no answer, so the next start
  asks again with both boxes unticked and sends nothing before the answer: a consent the player took back
  stays off although its write failed. A delete needs no free space, so it works on a full disk. A delete
  that fails too is a Warning, and the old answer comes back at the next start. The error says which of
  the two happened.
- This holds for every failed write, the "asked" write included. The app writes "asked" only when the
  question is due, so that file already reads as no answer. A delete also ends the consent of the box the
  player did not touch.
- `config.json`, its save and the game-folder flow do not change (owner decision 1).
- A hand edit can turn a consent on. That is accepted: a program that can write this file already runs as
  the player (ADR-0067 §7). The read checks only the file's shape.

### The question

- The app asks after the main window opened, so the update (spec 0016), the crash step (spec 0020) and the
  hand-over line of the log come first. The release workflow's install test waits for that line.
- Before the window shows, the app writes "asked, both off" for the current `textVersion`. The window shows
  only when that write succeeded, so a window that breaks can never come back at every start.
- Both boxes start unticked, and "Dalej" works with none ticked. "Dalej" saves the ticks.
- Any other close (the window's X, a Windows log-off) writes nothing and deletes nothing. With no "Dalej"
  before it, both consents stay off, with no new question until `textVersion` goes up or a failed write
  deletes the file. The switches in the settings stay available.
- After a "Dalej" whose write failed, a close keeps the boxes as the player last saw them until the app
  closes, and the next start does what the error said (#1791). A player who wants to try the save again
  presses "Dalej" again. A switch changed in the settings later in the same run is a new click: it saves
  both boxes as the settings show them, so when that save works, the next start follows it and does not ask.
- A fault while opening the window is logged and means no consent.
- A move from 0.2.x and an update from a version without the question both ask once: those versions never
  wrote `consent.json`.
- An uninstall leaves `data\` (spec 0016), so a reinstall keeps the answer.

### The settings switches

- The settings window shows the same two boxes. Each saves the moment it is toggled, also while „Graj”
  runs and with no valid game folder: withdrawing must be as easy as giving (GDPR art. 7(3)).
- "Anuluj" does not undo them, and a line in the window says so. Opening the window shows the answer in use.
- Turning one off stops it at once: the gate below reads the live answer.

### The gate

- Every automatic send asks the consent store right before its request. A switch turned off during a
  queue of sends stops the rest of the queue.

### Automatic crash reports

- With the reports box ticked, the crash marker of spec 0020 goes out at the next start with no question.
  Everything else of spec 0020's crash step stays: the marker is taken and deleted first, and a new crash
  during the send leaves no marker.
- The send runs in the start window, with the line "Wysyłam raport o ostatnim błędzie…", within the
  sender's half-minute limit. A player who closes the start window meanwhile ends the app, as during the
  question.
- The main window shows "Ostatnio aplikacja zamknęła się z błędem." with the report's control under it: the
  number when the send worked, or the reason with "Wyślij ponownie", "Skopiuj raport" and "Otwórz folder z
  logiem" when it failed. A retry keeps the number and the tag.
- The report is the same text as a click report, plus the tag `send=auto`. A report with no `send` tag was
  sent by a click, so a click report stays byte for byte as spec 0020 has it.
- A crash recorded before any consent, at the first start of a new version, is asked about as today: the
  question comes after the crash step.

### Usage statistics

- The app keeps `data\session.json` only while the statistics box is ticked:

  ```json
  {
    "appVersion": "0.4.0",
    "installationId": "…",
    "current": { "sessionId": "…", "startedAt": "…", "endedAt": null, "isInitSent": false },
    "pending": [ { …one session update… } ]
  }
  ```

- **The installation id** is a random GUID (version 4), made when the statistics are on and the file holds
  no id for the running app version. Each app version gets a new one, so a player cannot be linked across
  versions (owner decision 2). It goes only in session items, never in a report.
- **A session starts** at the hand-over when the box is already ticked, at a "Dalej" that saved with the box
  ticked, when the question closes with the box ticked after a "Dalej" whose write failed, or when the switch
  is turned on in the settings. A run has one session while the box stays ticked; turning the switch off and on again
  starts a new one with a new installation id. A session that starts sends its first
  update (`init: true`, `status: ok`).
- **A clean end** (the app's normal exit) only writes `endedAt` into the file. It sends nothing.
- **The next start**, right after the crash marker was taken, closes the last run's session:
  - `crashed` with `errors: 1`, when this start took a crash marker and the session had no clean end;
  - `abnormal`, when it had no clean end and there was no marker (a power cut, a killed process);
  - nothing, after a clean end whose first update reached Sentry. After a clean end whose first update did
    not, one `exited` update.
  - The closing update carries `init: true` when the first update never reached Sentry, so the run is
    counted. A first update still waiting in the queue is replaced by it.
- **Each update** carries the session's own id, the installation id, its start, its release and its
  environment, so a session of an older version is closed under that version.
- **The queue.** Updates wait in `pending` and go out one envelope each, oldest first, after the question.
  A 2xx answer or a refusal that would come back the same (a 4xx other than 429) removes one. Only a 2xx counts
  the session as sent; after a refusal the closing update carries `init: true` instead. A 429, a 5xx
  or a network failure stops the run and keeps the rest. A switch turned off and on during a send lets the
  queue go on with the new session's first update. An update whose start is more than five days old is dropped, because Sentry refuses it. The
  queue holds at most 100 updates and drops the oldest past that.
- **Turning statistics off** deletes `data\session.json`: the id, the session and the queue. A send already
  on its way finishes, and nothing is written after it.
- With the box off nothing reads or writes `data\session.json`, and a file left from an earlier run is
  deleted at start.

### Known gaps

- A crash before the hand-over of a run, or a crash marker that cannot be read or deleted, is counted
  against the last open session, or not at all. The marker names no session.
- A player who comes back after more than five days loses the closing update of the last session. Its
  first update was counted, so that session counts as healthy.
- A main window that cannot be built ends the app before any session starts.
- Anyone with the public address of the Sentry project can add sessions and reports (ADR-0081 §4).
- A player who turns the statistics off and on again counts as a new player in that version.
- A first update whose answer was lost (the app ended during the send) is counted again by the closing update.
- Sentry answers 200 and later drops an update from a computer whose clock runs a few minutes ahead, so such a
  player is not counted.
- A write and a delete of `consent.json` that both fail (a file another program holds, a read-only file)
  leave the old answer on disk. At the next start it comes back: a crash from that run goes out with no
  question when the old answer allowed reports, and the statistics start again. The error said so.
- A failed write whose delete worked ends both consents. A run with statistics on is then never closed,
  because the next start forgets its session before the question: its waiting updates are dropped, and a
  player who ticks the statistics again gets a new installation id, so counts as a new player in that version.
  The same happens after a "Dalej" whose write and delete both failed, because "asked, both off" stays on disk.
- When the next start cannot write "asked" either (a disk that is still full), the question does not show,
  and both consents stay off until a start can write it.

### Logging

A sent session update and a failed one are Debug: they come at every start, and the network is normal. A
consent file or a session file that cannot be read, written or deleted is a Warning. A failed automatic
crash report is Information, as a failed click report is (spec 0020).

### Polish texts

| Where | Text |
|---|---|
| Question window title | Zgody |
| Question intro | Czy LOTRO po Polsku może wysyłać nam dane bez Twojego kliknięcia? Obie zgody są dobrowolne, a program działa tak samo bez nich. |
| First box | Wysyłaj raporty o błędach automatycznie |
| Under the first box | Gdy program zamknie się z błędem, przy następnym uruchomieniu sam wyśle raport o tym błędzie, bez pytania. Raport zawiera to samo, co raport wysyłany przyciskiem: opis błędu, wersję programu, systemu Windows i .NET oraz ostatnie 200 wierszy logu. Mogą w nim zostać nazwy, których program nie rozpozna. Inne błędy nadal wysyłasz przyciskiem „Wyślij raport”. |
| Second box | Wysyłaj statystyki użycia |
| Under the second box | Przy każdym uruchomieniu program wysyła wersję programu i czas startu, a przy następnym także to, czy poprzednie uruchomienie zakończyło się błędem i kiedy się zakończyło. Dołącza do tego losowy numer instalacji i losowy numer uruchomienia. Dzięki temu wiemy, ilu graczy ma daną wersję i jak często program się wywraca. Numer instalacji jest nowy przy każdej wersji programu, a żaden z tych numerów nie powstaje z danych o Tobie ani o komputerze. |
| Under both | Dane trafiają do Sentry, usługi, w której zbieramy błędy, na serwery w UE. Sentry otrzymuje też Twój adres IP. Każdą zgodę możesz w każdej chwili zmienić w ustawieniach programu. Cofnięcie zgody nie usuwa tego, co już wysłano. |
| Link | Polityka prywatności |
| Button | Dalej |
| Settings heading | Zgody |
| Under the settings boxes | Zmiana działa od razu i zostaje zapisana. „Anuluj” jej nie cofa. (then the link "Polityka prywatności") |
| A consent that could not be saved, file deleted (question and settings) | Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa. |
| A consent that could not be saved, file kept (settings) | Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu wróci poprzedni wybór. |
| A consent that could not be saved, file kept (question; owner decision on #1737) | Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu obie zgody będą wyłączone. Możesz je włączyć w ustawieniach programu. |
| Start window during the automatic report | Wysyłam raport o ostatnim błędzie… |
| Main window above the automatic report | Ostatnio aplikacja zamknęła się z błędem. |

### Steps and codes (added to spec 0020's table)

| Where | Step | Code |
|---|---|---|
| Saving a consent, in the question or the settings | `save the consent` | `Consent.SaveFailed` |

## Contract

- **Trigger:** the hand-over to the main window, "Dalej", a close of the question after a failed "Dalej", a
  switch in the settings, the next start.
- **Input:** `SendUsageSessionCommand(UsageSessionUpdate Update)`; the crash report goes through
  `SendErrorReportCommand` as in spec 0020.
- **Output:** `Result`. `DomainErrors.ErrorReport`: `NetworkError`, `LimitReached` (429), `ServerError` (any 5xx,
  only for a session update; a report keeps `Refused` for it) or `Refused` (any other answer). The queue tries the
  first three again at a later start.
- **On the wire:** `POST https://{host}/api/{project}/envelope/`, one envelope per update. Its header holds
  only `sent_at`, and its one item is `{"type":"session"}` with `sid`, `did`, `init`, `started`,
  `timestamp`, `status`, `errors` and `attrs` (`release`, `environment`). The same client as the reports:
  no cookies, no redirects, half a minute.
- **Files touched:** `data\consent.json` (written at the question and at a switch, deleted when such a
  write fails), `data\session.json`
  (only while statistics are on; deleted when they go off).

## Acceptance criteria

- [ ] A fresh install shows the question once, after the main window opened, with both boxes unticked.
      "Dalej" works with none ticked. It never shows again until `textVersion` goes up or a failed write
      deleted `consent.json`.
- [ ] The question shows only when the "asked" write succeeded.
- [ ] A failed write deletes `consent.json`, so the next start that can write "asked" shows the question
      with both boxes unticked and sends nothing before the answer. A failed delete keeps the old file, and
      the error says which of the two happened (#1737, tested).
- [ ] After a "Dalej" whose write failed, any other close of the question writes nothing and deletes nothing.
      The next start does what the error said, and this run follows the boxes as the player last saw them
      (#1791, tested).
- [ ] With no consent, the app sends nothing without a click and writes no `data\session.json` (tested).
- [ ] Each box turns on only its own purpose (tested). The installation id never appears in a report.
- [ ] A switch saves the moment it is toggled, also during a run and with no game folder. Off stops the
      next send, and statistics off deletes `data\session.json`.
- [ ] With the reports box ticked, a crash goes out at the next start with no question, tagged
      `send=auto`. A click report carries no `send` tag.
- [ ] A run that crashed is closed as `crashed` at the next start, one that was killed as `abnormal`, and a
      clean run sends nothing more when its first update got through.
- [ ] The privacy policy describes both purposes, what each sends, the legal basis, the retention, and how
      to withdraw.
- [ ] On Windows: with statistics on, the Sentry project shows a session for the test release; with
      automatic reports on, a forced crash arrives at the next start with no question.

## Open questions

None. How long Sentry keeps session data is not published anywhere: not in the subscription settings, not in the
docs, and Sentry's AI support answered about other data. So the policy states the criterion, the period Sentry
sets for our plan (owner decision of 2026-12-14 on #1675, which replaces the earlier "number before the PR"). A
later ticket writes the number in when a person at Sentry gives it.

## Assumptions

- Showing the question once counts as asking, whatever the player did with it. A player who closed it by
  accident finds the switches in the settings.
- Each Windows account has its own install (#1707), so each account is asked on its own.
- Release Health counts a session only from an update with `init: true`, counts players only by `did`, and
  takes a `crashed` or `abnormal` update from a later process (Sentry's session protocol and Relay's
  session processing, checked on 2026-12-14).
