# Spec 0020: Error reports from the desktop app

- **Status:** Implemented
- **Date:** 2026-12-13
- **Author:** koniecdev
- **Ticket:** #1674 (M4-21); the failed update: #1723 (M4-26)
- **Related:** ADR-0081 (why Sentry, why a sender of our own, the legal reasoning), spec 0016 (the
  start of the app and the files it keeps), ADR-0033 (the two desktop projects, Polish texts),
  ADR-0069 (the app writes only under its own folder), ADR-0067 §7
  (Sentry's answers are input from outside), wiki `Wersje-systemu` (1.0, point 6), #1672 (errors no
  code catches), #1673 (the privacy policy's desktop app section), #1675 (automatic reports with
  consent). Sibling slice to mirror: `Application/Features/AppUpdating/`.

## Business context

When the desktop app fails, the player gets a sentence that names a log file. Most players never open
it, and the few who do must send the file on Discord by hand. So we hear about almost none of the
errors, and 1.0 puts the app on many computers (wiki `Wersje-systemu`, 1.0 point 6).

## Goal

A player sends us an error with one click, sees exactly what goes out, and gets a number to quote.
After a crash the app asks once, at its next start. With no click nothing leaves the computer.

## In scope

- A report, a scrubber that removes the player's names, and a sender for Sentry.
- A control with "Wyślij raport" next to every error the app could not expect, and one window with the
  preview and the comment.
- The crash marker and the question at the next start.
- The privacy policy, the runbook section and ADR-0081.

## Out of scope

- Automatic reports, usage statistics and the two consents: spec 0021 (#1675). Where this spec says "only
  a click sends", spec 0021 adds the automatic crash report a player agreed to.
- A crash that raises no managed exception: a fault inside `datexport.dll`, a stack overflow, a killed
  process. Also a fault before the crash handler is attached (ADR-0081, "Accepted trade-offs").
- The CLI.

An installer that fails was out of scope until #1723, because its cause is in its own log, not in the app's.
It is in scope now, with that log: see "A failed update" below.

## Business rules & edge cases

### What a report holds

| Field | Value |
|---|---|
| Report number | A random id, made when the error is offered. A retry sends the same number, so Sentry never counts it twice |
| Time | When the error happened, in UTC. For the update line it is when the main window opens, a moment later |
| Level | `fatal` for a crash, `error` for anything else |
| Release | `lotro-po-polsku@X.Y.Z`, from the stamped `DesktopVersion` |
| Environment | `development` for version 0.0.0 (a developer build), else `production` |
| Step and code | What the app was doing, and the error's code (see the table below) |
| Versions | Windows and .NET |
| Error | The exception with its inner exceptions and stack frames (type, method, file name with no folder, line). With no exception: the error's message |
| Comment | The player's own text, up to 1,000 characters, optional |
| Log | The last 200 lines of `data\LotroPoPolsku.log` up to the moment of the error, at most 256 KB, as the attachment `LotroPoPolsku.log`. A line is kept whole or left out, because a path cut in the middle would hide a name from the scrubber. The log always has this one name, so the report finds it (#1716). A failed update carries the installer's log instead (below) |
| Sent automatically | The tag `send=auto`, only on a crash report the app sent with the player's consent (spec 0021). A report with no `send` tag was sent by a click |

- Nothing else is sent: no user, no installation id, no computer name, no list of loaded libraries. The
  installation id of the usage statistics (spec 0021) never goes in a report. The
  report tells Sentry never to keep the player's IP address from the connection (`infer_ip: never`).
  Sentry still works out a country and a city from that address, and no field of a report can stop it.
  A data scrubbing rule of the project removes them before they are stored (runbook, "Error reports from
  the desktop app").
- An error with no exception is grouped by its step and code, because its message may hold a path.
- A log that cannot be read gives a report with no attachment, and the window says so. The same holds
  when the log is now shorter than it was at the crash: then it is not the same file.
- The report is two texts: the error as indented JSON, and the log lines. The same two texts are shown in
  the preview, copied by "Skopiuj raport" and sent. There is no second rendering.

### Steps and codes

| Where | Step | Code |
|---|---|---|
| A step of „Graj” that failed or threw | the step's name in the log, or `run` outside the steps | the error's code, or `PatchAndPlay.Unexpected` |
| „Graj”: nothing was applied | `launch` | `PatchAndPlay.NothingApplied`, with the numbers as the message |
| „Graj”: the repair failed | `launch` | `PatchAndPlay.RepairFailed`, with the patcher's message |
| „Graj”: the downloaded file was refused and there is no earlier one | `download the translation file` | `PatchAndPlay.DownloadRefused`, with the sync's detail |
| „Graj”: the file on the server is over the app's size limit and there is no earlier one (#1381) | `download the translation file` | `PatchAndPlay.DownloadTooLarge`, with the sync's detail |
| The folder picker of the first run | `choose the game folder` | `GameFolder.ChooseFailed` |
| The pickers of the settings window | `choose a path in the settings` | `Settings.PickerFailed` |
| Saving the settings, in both windows | `save the settings` | `Settings.SaveFailed` |
| The update at start: a disk error or an unexpected error | `update the app` | the error's code, or `AppUpdate.Unexpected` |
| The update at start: the installer ended with an error while the app still ran (#1723) | `update the app` | `AppUpdate.InstallerFailed`, with the exit code and the version that did not install |
| The update at start: the start the installer made after a failed install (#1723) | `update the app` | `AppUpdate.InstallerFailedBefore`, with the version that did not install, or `unknown` when its record holds no version |
| A crash. The wrapper that reflection puts around an exception of a click handler is taken off | `crash` | `App.Crashed` |
| The main window could not be built | `open the main window` | `App.MainWindowFailed` |
| Saving a consent, in the question or the settings (spec 0021) | `save the consent` | `Consent.SaveFailed` |

- The disk search of the first run that throws gets no button: the panel falls back to choosing the folder by
  hand, and the player can go on.
- A text that asks the player to fix something gets no button: the game is running, the launcher or the
  game file is missing, no network, a missing file of the player's own. A text that only names a common
  cause keeps its button: the two lines about a failed install say that an antivirus is a common cause, and
  the player cannot know whether it was (#1723).
- In „Graj”, the sentence that names the log file is added exactly when a report is offered. One method
  does both, so the two cannot drift apart.

### A failed update (#1723)

- Two lines offer the report: the installer that ended with an error while the app still ran, and the start
  that the installer made after a failed install (`/after-failed-update`). A skipped update after a failed
  download and an installer that did not start keep no button: their cause is not in the installer's log.
- The report carries `updates\update-install.log` in place of the app's log, as the attachment
  `update-install.log`. It holds the whole log of the last attempt, within the 256 KB limit, because
  Inno Setup writes a new log for each attempt and the cause can sit above the last 200 lines (owner decision
  on #1723). Inno Setup starts the file with the UTF-8 mark, which the app leaves out.
- Before it starts Setup, the app deletes the log of the last attempt, or empties it when another program
  holds it open. It tries for about five seconds, and then the update fails as a disk error. So a log that a
  report sends was always written by the attempt that failed. Inno Setup overwrites the file too, but a Setup
  that fails before it opens its log would leave the old one.
- The window and the note name the installer's log, and "Otwórz folder z logiem" opens `updates`.
- Only a click sends it, also when the player agreed to automatic reports: that consent covers crashes only
  (spec 0021).

### Scrubbing

The app replaces the player's names before the texts are built, in the error's message, in every
exception message, in the comment and in the log. One expression does it in one pass, ignoring case, so
a replacement is never scrubbed again. In this order:

1. The path of the Windows user folder becomes `%USERPROFILE%`.
2. The name after `Users` and any run of `\` or `/` becomes `<user>`, with or without a drive letter
   (also on a network share).
3. Whole words, longest first: the Windows account name and the name of the user folder become
   `<user>`; the computer's NetBIOS name and its DNS name become `<machine>`.

- Exception types, modules and methods are code, so no rule touches them.
- The game folder stays, with its user part replaced.
- When a rule cannot tell where a name ends, it removes the rest of the line. An ordinary quoted path
  keeps the rest of its line.
- **Limits.** A name glued to other letters, the name of a network share, the bare name of another
  Windows account and the names of the player's own files stay. So do folder names inside the user folder,
  such as a OneDrive folder named after a company or a school in the path of a desktop shortcut in the
  installer's log, and the short 8.3 form of a user folder that is not under a folder named `Users`, which
  that log can hold in the path of its temp folder. So does the content of a rejected line:
  the patcher's messages quote it, and with a wrong file chosen in the settings it can be any text. A
  message quotes at most 200 characters of the line, so half of a name can stay at the cut (#1716). It shows
  a hidden character by its code, so a name that holds one, such as a zero-width joiner, stays too. The
  preview of a click report shows all of this, and the privacy policy says so. No text of the app promises
  more. An automatic crash report (spec 0021) has no preview, so the question window says names may stay.

### The control next to an error

- It shows what goes and to whom, a link to the privacy policy (`#desktop-app`), "Wyślij raport" and
  "Pokaż, co wyślemy (możesz dodać komentarz)".
- **"Wyślij raport" sends at once** (wiki `Wersje-systemu`: "jednym kliknięciem"). The result shows in the
  control itself.
- "Pokaż, co wyślemy" opens the report window and sends nothing.
- Places: under the „Graj” status, under the first run's status, in the settings window, and under the
  update line. A new run, a new edit or a new status removes the old report.
- **A report on its way keeps its place until the answer**, half a minute at most, so the player can send it
  again when it fails. A new run or status does not take it away, and the report of a newer error in the
  same place comes after it. The settings window stays open meanwhile.
- **The number of a sent report has a line of its own, which nothing clears.** It stays until the next report
  is sent from the same place, so no order of clicks, answers and new errors can lose it. A newer error's
  report stands under it.
- A player who closes the app itself during a send does not see the number. Windows may end the send too.

### The report window

- It shows both texts, the comment field and the same control without "Pokaż, co wyślemy". A change of the
  comment changes the preview.
- It grows after a failed send, so it stays inside the screen's work area and scrolls, like the main window
  (#1463). The settings window does the same.
- It says that Sentry also gets the IP address, the time of sending and the program's fixed name (the
  `User-Agent`, the same on every computer).

### After a send

- **Sent:** the buttons and the comment field go, and the line with the report number and "Podaj ten numer na
  Discordzie…" stays.
- **Failed:** the reason, "Wyślij ponownie", "Skopiuj raport" and "Otwórz folder z logiem". The comment can
  still be changed.
- One text covers every refusal but the limit. The app cannot tell a short outage from a report that Sentry
  will never take, so it always offers the other two ways as well.
- A copied report stays on the clipboard after the app closes, also when the app crashes. Any other text the
  player marked and copied in the app stays too, but a crash loses it.
- A 2xx answer means that Sentry took the report, not that it kept it: near the monthly limit it may still
  drop it.
- The link and the folder open through Windows Explorer, as if the player had opened them, so a browser
  never gets admin rights from the app, also on a PC with UAC turned off. When Explorer does not start, the
  control shows the address or the path.

### The crash marker and the question

- Every path that ends the app on an error writes `data\crash-report.json`: the error, the time, the three
  versions and the length of the log at that moment. The last write wins. It holds raw values, and the
  scrubber runs when the report is built. A marker that cannot be written is logged and never throws.
- A start of the app moves a log over 10 MB to `data\LotroPoPolsku.old.log` and begins a new one (#1716). It
  does not while a marker waits: the marker holds the length of that log, so the report would find no line.
  The move happens only at a start, before the log opens, so a run never loses the lines it wrote.
- **The next start:**
  1. The update runs first (spec 0016). When the app ends for it, the marker waits for the start after it.
  2. The app reads the marker and deletes it.
  3. With the player's consent to automatic reports (spec 0021), it sends the report with no question and
     goes on to the main window. Otherwise it opens the report window over the start window, with "Ostatnio aplikacja zamknęła się z błędem.
     Wysłać raport?" and "Nie wysyłaj".
  4. Every way to close that window opens the main window. Closing it or "Nie wysyłaj" before a send sends
     nothing. While a send is on its way the player cannot close the window, for half a minute at most:
     no other window would show the report's number.
- It asks at most once per crash: a marker that could not be deleted or read gives no question.
- A crash while the question is open writes its log line but no marker. So a broken report window can never
  stop the app from opening at the next start.
- A fault in this step is logged, and the main window still opens.

### Logging

A sent report and a failed send are Information: the network and a full quota are normal. A marker that
cannot be written, read or deleted is a Warning. A log line never holds the report's text.

### Polish texts

| Where | Text |
|---|---|
| Note | Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows oraz ostatnie 200 wierszy logu. |
| Note with no log | Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu oraz wersję programu i systemu Windows. |
| Note of a failed update (#1723) | Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows oraz log instalatora z ostatniej próby aktualizacji. |
| Link | Polityka prywatności |
| Buttons | Wyślij raport · Pokaż, co wyślemy (możesz dodać komentarz) |
| Window title | Raport o błędzie |
| After a crash | Ostatnio aplikacja zamknęła się z błędem. Wysłać raport? |
| Start window meanwhile | Czekam na Twoją odpowiedź w oknie raportu… |
| Comment label | Komentarz (opcjonalnie, do 1000 znaków) |
| Preview labels | Opis błędu · Ostatnie wiersze logu; for a failed update: Log instalatora |
| Under the preview | Sentry otrzyma też Twój adres IP, czas wysłania raportu i stałą nazwę programu. |
| No log lines | Nie udało się odczytać logu, więc raport go nie zawiera. For a failed update: Nie udało się odczytać logu instalatora, więc raport go nie zawiera. |
| Sending | Wysyłam raport… |
| Sent | Raport wysłany. Numer raportu: {id}. Podaj ten numer na Discordzie, jeśli chcesz coś dopisać albo poprosić o usunięcie raportu. |
| No network | Nie udało się wysłać raportu. Sprawdź połączenie z internetem i spróbuj ponownie. |
| Limit (429) | Sentry nie przyjmuje teraz więcej raportów. Spróbuj ponownie później. |
| Other refusal | Nie udało się wysłać raportu. Spróbuj ponownie później. |
| With a newer report that took the place of one that was not sent | Poprzedniego raportu nie udało się wysłać. |
| Added to each failure | Możesz też skopiować raport i wysłać go nam na Discordzie. |
| Failure buttons | Wyślij ponownie · Skopiuj raport · Otwórz folder z logiem |
| Copied | Raport skopiowany. |
| Copy failed | Nie udało się skopiować raportu. |
| Explorer did not start | Nie udało się otworzyć: {address or path} |
| Close | Zamknij. After a crash it is "Nie wysyłaj" until the player clicks "Wyślij raport", and again after a failed send |

## Contract

- **Trigger:** a click on "Wyślij raport", in the control or in the report window.
- **Input:** `SendErrorReportCommand(ErrorReportPayload Payload)`: the report number and the two texts.
- **Output:** `Result`. `DomainErrors.ErrorReport`: `NetworkError`, `LimitReached` (429) or `Refused`
  (any other answer, a redirect included).
- **On the wire:** one `POST https://{host}/api/{project}/envelope/`, in Sentry's envelope format, with the
  error as one `event` item and the log as one `attachment` item. The lengths count UTF-8 bytes. No redirect
  is followed, and only the status of the answer is read.
- **Files touched:** `data\crash-report.json` (written at a crash, deleted at the next start). A report
  only reads the log, shared with the writer that holds it open.

## Acceptance criteria

- [ ] With no click and no consent (spec 0021), the app sends no request to Sentry and writes no file for
      it. An open preview sends nothing either.
- [ ] One click sends one event with the log attachment. No user name, profile path or computer name
      appears in it.
- [ ] The preview and "Skopiuj raport" hold the two texts that go out.
- [ ] After a crash, also one on the UI thread, the next start asks once, after the update and before the
      main window, and never again for that crash. Declining sends nothing.
- [ ] The crash report carries the version and the log lines of the run that crashed, also when an update
      ran in between.
- [ ] A report window that breaks never stops the app from opening at the next start.
- [ ] A failed send offers "Skopiuj raport" and "Otwórz folder z logiem".
- [ ] On Windows, a forced error and a forced crash each reach the EU project in Sentry, with no user name
      or computer name.

## Open questions

None. The owner answered the gate on 2026-12-13 (#1674, "Owner decision").

## Assumptions

- A main window that cannot be built counts as a crash: the player sees the app vanish.
- The 200 lines may reach back into an earlier run, but not past the last move of the log (#1716).
- Deleting one report in Sentry deletes its whole issue, with the same error of other players.
