# ADR-0072: A translator account has a daily save budget, kept in the database

**Status:** Accepted (amended 2026-11-21 — see "Amendment: a Reviewer has no budget either"; amended 2026-11-27 — see "Amendment: a copy into identical rows counts each saved row"; two sentences amended 2026-11-28, #1384; amended 2026-12-24 — see "Amendment: a copy into a draft is an overwrite" and "Amendment: a save that changes nothing spends nothing"; the lines about the alert rules' deploy amended 2026-12-26, #1910; amended 2027-01-02, #1693 — see "Amendment: the alert shows in the daily report, and the total alert is gone")
**Date:** 2026-11-13
**Decision-makers:** Solo maintainer (owner decision recorded in #687, 2026-11-13)
**Related:** `TranslationSystem.API/Features/Translations/UpsertTranslation.cs`,
`TranslationSaveBudget*.cs`, `TranslationSystem.Persistence/SaveBudget/`, the Grafana rules in
`.docker/observability/grafana/provisioning/alerting/lotrokoniecdev-alerts.yaml`; tickets #687
(SEC-09), #50 (change history), #688 (off-site backup), #1345; ADR-0004, ADR-0008 §3, ADR-0023,
ADR-0038 §7, ADR-0050, ADR-0053, ADR-0054

## Context

Every new account gets the Translator role, and a translator can save Polish text on any row. A save
replaces the old text in place, and a save on an approved row also takes it out of the game file until
an admin approves it again. Nothing keeps the old text: there is no change history yet (#50), the
published file is refreshed in place, and the database backup reaches back only a few hours (#688).

The only limit in front of the save was 100 requests a minute per visitor address. That is about
6,000 saves an hour from one address, and an attacker gets a new budget with every new address. On
2026-11-13 the whole of prod held 705 rows with Polish, so one stolen or newly registered account
could overwrite all of it in minutes, and nothing would notice.

The rate limiter cannot fix this by itself. It runs before authentication on purpose (#829), so it
never knows the account. The TMS sends no mail of its own either: ADR-0038 §7 says a future TMS mail
would go through the broker, and nothing builds that path today.

The design that removes the problem is a review flow where a save is only a proposal and never
replaces the live text (tracked by #1345 and #50). Then an overwrite cannot destroy anything. It is a
larger change with a new model, migrations and screens. The owner ruled to build this guard now and
the review flow later.

Measured on prod, read-only, on 2026-11-13 (totals only): the busiest account made at most 9 saves in
a minute, 62 in 10 minutes, 86 in an hour and 216 in 24 hours, about 300 when the saves an approval
hid are counted. Nothing recorded whether a save replaced text, so the number of overwrites could not
be measured.

## Decision

### 1. Two budgets per account, in a rolling window, for non-admins only

A non-admin account may make **1,000 saves** in the window. Of those, **100 may replace Polish that is
already on the row** (an overwrite). The window is **24 hours, rolling**. Past either budget the save
is refused. An admin is not limited: an admin can already approve, import and delete versions, so an
edit cap protects nothing there, and a stolen admin account is a sign-in problem.

Every save on a row that already has Polish is an overwrite, whoever wrote the old text, and even when
the new text is the same. Every save adds a proposal, also one with the same text (spec 0014, amended
2026-11-28 in #1384: a save no longer takes an approved row out of the game file), and in a stolen
account "own" text belongs to the victim.

The 1,000 is more than three times the measured busiest day, so a normal session never reaches it.
The 100 is the owner's starting value, not a measured one. A translator's own corrections and the
rework after a game update count as overwrites too, so the owner may raise it for the days after a
large update.

### 2. All five numbers are settings

`TranslationSaveBudget:SaveLimit`, `SaveAlertThreshold`, `OverwriteLimit`, `OverwriteAlertThreshold`
and `WindowHours` are app settings, passed through both production compose files with their defaults,
so the owner can change them in the box `.env` without a release. A startup check stops the boot when
a limit is below 1, an alert threshold is outside 1 to its limit, or the window is below 1 hour. Each
of those would switch the guard or its alert off without any sign (ADR-0008 §3). The window also has an
upper bound of 720 hours: 30 days is what the privacy policy names for technical data, and a longer
window would make the table a history.

### 3. The count is kept in the database, not in memory

Each budgeted save writes one row to a new table, `TranslationSaves` (the account, the time, and
whether it replaced Polish). The budget counts the account's rows in the window. Rows older than the
window are deleted on the next budgeted save, so the table is not a history (#50 is) and holds nothing
for the GDPR export. When no budgeted save comes for longer than the window, the old rows wait for the
next one. They hold only an account id, a time and a flag, and nothing reads them.

ADR-0053 keeps its per-account budget in memory and accepts that a restart empties it. That is fine for
15 minutes. Here the window is a day, and every deploy recreates the container (no blue/green), so an
in-memory budget would start again at zero several times a day. No existing column can give the count
either: `UpdatedAt` also moves on approve, import and removal, `SubmittedById` is replaced by the next
saver, and nothing records an overwrite.

### 4. The permit is taken first: insert, count, then hand back on a refusal

The handler loads the row, provisions the translator, and then, before the text changes:

1. deletes every row older than the window,
2. inserts this save (a raw `INSERT … ON CONFLICT DO NOTHING`, committed at once). EF Core does not
   retry raw SQL by itself, so the insert runs through the execution strategy like the other two
   statements, and `ON CONFLICT` makes a retry after a lost commit answer add nothing,
3. counts the account's saves and overwrites in the window, this one included.

Over a limit, it deletes its own row and answers 429. That delete does not use the request's
cancellation, so a client that leaves at that moment does not keep a refused permit. None of this runs
in a transaction. The insert is committed before the count, so the last of any parallel requests always
sees all the others, and parallel requests can never pass more saves than the limit. Counting first and
inserting after would let every parallel request through, and a script can run as many in parallel as it
likes. The price is on the safe side: in a burst near the limit, parallel requests can count each
other's rows before those are handed back, so fewer saves than the limit allows may pass.

ADR-0053 §2 keeps a spent permit because a fixed window cannot hand one back. This table can, and
does on a refusal. A permit taken before a save that then fails (a 409 conflict, a database error, a
cancelled request) stays spent: handing it back would need a delete on every exit path, it cannot run
when the database is what failed, and a failed save changed no text.

### 5. The refusal is a 429 with its own error code, and the save answer wins

`Translations.SaveBudgetExhausted` when the save budget is spent, `Translations.OverwriteBudgetExhausted`
when only the overwrite budget is. When both are spent, the answer names the save budget: the editor's
overwrite sentence says that rows with no Polish can still be saved, which would then be false. The
editor shows a Polish sentence for each code and keeps the typed text. The 429 carries no
`Retry-After`: in a rolling window a permit comes back when the oldest save ages out, and there is no
single moment to name.

### 6. The owner learns about it from log lines, one Grafana rule and the daily report

The TMS sends no mail, so the alert is a log line that a Grafana rule counts. The rule shows in the daily
report (ADR-0088) and sends no mail (changed 2027-01-02, #1693).

- Every saved overwrite, by any account, admins included, writes an **Information** line
  `Translation overwritten: …`, after the save is committed. A refused or conflicting save writes none.
- Every save at or above an alert threshold, and every refusal, writes a **Warning** line
  `Translation save budget: …` with the account, the budget and the outcome as properties. It is
  written on every such save, not only the one that crosses: two parallel saves can both skip the exact
  number, and the rule looks back one hour.
- Rule `lotro-translation-save-budget` makes one alert per account, budget and outcome from the Warning
  lines. The daily report counts the saves and the overwrites of every translator on the live site from
  the Information lines, so several accounts that each stay under their own budget are seen there. A second
  rule for the overwrites of all accounts together is deleted (changed 2027-01-02, #1693).

The rule matches the template key (`"@mt":"Translation …`), never the bare text. tms-api writes a
caller's `X-Correlation-ID` header and request path into its log lines, so a bare-text filter would let
any anonymous request fire the rule. A unit test ties the rule file to the C# text, and the rule file
is a code input in `scripts/ci/classify-changes.sh`, so an edit to either runs the test.

### 7. The admin endpoints need no such guard

- `BulkApproveTranslations` changes at most 100 rows per call. Since #1384 it can change the text in
  the game, but only to a proposal that someone already saved within the save budget, and every
  older proposal stays in the history (amended 2026-11-28). #1368 checks this section again when a
  Reviewer may approve, and the amendment of 2027-01-02 with it.
- `ImportExportedTexts` never touches Polish text and keeps its 20 % removal check.
- `DeleteGameVersion` deletes only a version that no translation uses.

## Consequences

### Positive

- One account, stolen or new, can replace at most 100 Polish texts a day, and save at most 1,000.
- The owner sees it in the next daily report: the alert, and the saves and overwrites of each account
  (changed 2027-01-02, #1693).
- The budget survives deploys and restarts, and parallel requests cannot pass it.
- The overwrite budget and its alert can be deleted as a unit once the review flow ships.

### Negative / Accepted Trade-offs

- **A translator's own corrections spend the overwrite budget.** A busy day after a game update can
  reach 100. The owner raises `TMS_OVERWRITE_LIMIT` for such days.
- **A retried first save counts as an overwrite.** The frontend retries a save on a 5xx or a timeout.
  When the first attempt committed and its answer was lost, the retry finds Polish on the row and spends
  an overwrite permit. This needs a lost answer after a commit, so it is rare.
- **Every budgeted save costs three small statements** and deletes old rows of every account. The
  table holds one window of saves, so this stays cheap.
- **The alerts are best effort.** They depend on the log shipping.
  tms-api logs every request before its rate limiter, so a flood can delay or drop lines on the way to
  Loki. The block itself is in the database and does not depend on the log.
- **A changed log prefix needs a rule that matches both texts.** The rule changes on the staging box
  at the merge and watches prod too, and prod writes the old text until its next release (#1910).
- **A Warning line on every save above a threshold** can mean up to 500 Warning lines a day for one
  account. That is the price of an alert that stays up while the account keeps going.

## Alternatives Considered

### A. Partition the rate limiter by account

The ticket's first idea. The limiter runs before authentication on purpose (#829, ADR-0053
Alternative C), so it never sees the account. The handler does the same job.

### B. An e-mail through the outbox

The outbox belongs to the sign-in server. ADR-0038 §7 would send a TMS mail through the broker, which
is a new mail path for one alert. The owner chose the log line and the Grafana rule.

### C. Rely on recovery (#50 history, #688 backup)

Both repair after the damage, and both are still open. Neither limits how much one account can
destroy in a day. They are the other half of the problem, not a replacement for the cap.

### D. A save is only a proposal (#1345, #50)

The design that removes the problem: nothing to cap and nothing to recover. It is much larger. The
owner ruled to build this guard first.

### E. An in-memory per-account counter, like ADR-0053's

The least code. Every deploy resets it, so the daily cap would multiply by the number of deploys, and
a fixed window is not the rolling one the owner ruled.

### F. Counter columns on `Translators`, updated in one statement

Atomic and with no new table, but a fixed window: an account could save twice the limit across the
boundary in two minutes. It also puts budget state on the profile row.

### G. Count from the existing `Translations` columns, or add a flag there

Wrong counts: a bulk approve would look like hundreds of saves, a row saved twice counts once, and an
overwrite cannot be seen. A flag column puts guard state on a table of about 790,000 rows and still
needs a lock.

### H. One transaction with a per-account lock, the budget row committed with the save

Exact, and a failed save would spend nothing. It needs a transaction with its retry rules around a
tracked aggregate, plus a lock held during the save, which is more to get wrong than three plain
statements for a guard meant to stay small.

### I. Stop the frontend from retrying a save, as ADR-0053 §6 does for password confirmations

One click would then be exactly one request. ADR-0053 protects a budget of 10 per 15 minutes, where
three requests per click is 30 % of it. Here three is 0.3 % of the save budget and 3 % of the overwrite
budget, and without the retry every short server error would reach the translator, who would click
again and spend the same permit.

## Implementation Notes

- `UpsertTranslation.Handler` decides `isBudgeted` with `ICurrentUserAccessor.HasOnlyRegularUserPrivileges()`
  and calls `ITranslationSaveLedger` (Persistence, `SaveBudget/`) right before `ProvideTranslation`.
  `TranslationSaveBudget.Judge` is the pure decision.
- The log text lives in `TranslationSaveBudgetLogText`; event ids 1800 and 1801.
- Migration `AddTranslationSaveLedger` only creates the table (ADR-0023). Its foreign key to
  `Translators` cascades, unlike the `Restrict` keys on `Translations`: a budget row is not work.
- The deploy after the merge brings the rule to the staging box (#1910). Setting a
  threshold of 1 in staging's `.env` for a moment proves the rule end to end. The proof is in the rule's
  history in Grafana, no longer in a mail (changed 2027-01-02, #1693).

## Amendment: a Reviewer has no budget either (2026-11-21, #1488)

The owner ruled on 2026-11-16 (#1368) and again in #1488: a **Reviewer** (Recenzent), a role only the
admin gives and takes away, has no daily save budget, like the admin. §1 now reads "for plain
translators only": the budget applies to an account that holds neither Admin nor Reviewer.
`ICurrentUserAccessor.HasDailySaveBudget()` decides it and replaces `HasOnlyRegularUserPrivileges()`
(Implementation Notes). A Reviewer keeps Translator, which the save endpoint asks for.

- **What the alerts see (§6).** A Reviewer, like the admin, writes no `Translation save budget`
  Warning line, so the per-account rule never fires for one. Its overwrites still write the
  `Translation overwritten` Information line, which ignores the budget, so the daily report still counts
  them. No alarm of its own is left for a stolen Reviewer account with 300 requests a minute and no daily
  cap: the numbers are there a day later, and nothing pings for them (changed 2027-01-02, #1693). A
  stolen Reviewer is a sign-in problem, as a stolen admin is (§1).
- **Saves made while exempt are not in the ledger.** A Reviewer whose role is taken away starts with
  a full budget.
- **Every save deletes the expired rows, budgeted or not (§3).** §3 accepted that old rows wait for
  the next budgeted save. With the role that is no longer a short wait: once every regular translator
  is a Reviewer, no budgeted save may come for months, and the rows would outlive the 30 days the
  privacy policy names. A Reviewer's or the admin's save now deletes them as well. Rows still wait
  when nobody saves at all.
- **Context and Alternative A said the limiter runs before authentication (#829).** Since #1488 it
  runs after authentication and before authorization; it counts a Reviewer per account and sets no
  limit for the admin (ADR-0054 amendment of 2026-11-21). Alternative A's reason no longer holds as
  written. The budget stays in the handler anyway: a per-minute limiter cannot keep a 24-hour count
  that survives a restart (§3), and plain accounts stay per address by the owner's ruling.

Tests: `TranslationSaveBudgetTests` (a Reviewer is never refused and spends nothing; its save deletes
rows older than the window; its overwrite still writes the line the daily report counts),
`CurrentUserAccessorTests`.

## Amendment: a copy into identical rows counts each saved row (2026-11-27, #1587)

The owner ruled on #1587 that the editor's „Zapisz we wszystkich identycznych (N)” (spec 0019) counts
each saved row as one save of a plain translator's budget, and that a copy which does not fit is refused
as a whole. A fill saves this row (only when its text changes) and N empty rows with the same English.

- **A refusal first, on two counts.** Before it loads a row or writes a permit, the fill counts its empty
  rows and the account's saves in the window, and refuses at once when the copy cannot fit. A refused
  fill then costs two counts however large its group, so a client that sends it again and again cannot
  make the server load thousands of rows each time. Parallel fills can all pass this check; the permits
  below still decide. Nothing was spent, so this refusal writes an Information line
  `Identical rows fill refused: …`, not the budget Warning (§6): a group larger than the limit is the
  normal result of pressing the offered button (#977). A refusal by the permits themselves, after a
  parallel race, is still the Warning.
- **One permit per saved row, in one statement (§4).** The fill then loads its rows and takes N permits,
  plus one when this row changes, in one `INSERT … SELECT … FROM unnest(…)` through the execution
  strategy, before any text changes. It counts once, and `TranslationSaveBudget.Judge` needs no change,
  because the counts already include the new permits. Only this row's permit can be an overwrite: a copy
  goes only into a row with no Polish (changed by the amendment of 2026-12-24). The refusal is the usual
  429 code, every permit is handed back, and its English message names the number of rows.
- **This reverses §4's last paragraph, for the fill only.** A fill hands every permit back on any
  failure between the insert and the commit (a 409, a database error), not only on a refusal. One 409 on
  one of the rows would otherwise burn up to N + 1 permits for a fill that changed nothing, and the ticket
  makes the permits and the rows one action. §4's reasons do not hold here: the fill has one exit path
  around its write, and the hand-back runs through the execution strategy. A database that is down at the
  hand-back still leaves the permits spent, as before. The normal save keeps §4.
- **No cancellation from the insert to the commit.** The rows are saved in one transaction that the
  execution strategy runs. When the commit's answer is lost, the strategy first asks whether the first
  proposal the fill wrote is stored (#1384): a commit that landed counts as a success and
  gives nothing back. Accepted leftovers: when that check read fails too, the fill ends with a server
  error while its rows stay saved, and it hands back their permits; a process stopped during a fill (a
  deploy waits 30 s for open requests) leaves its permits spent until the window ends.
- **Alternative H stays rejected.** Permits taken inside the rows' transaction stay invisible to other
  saves until the commit, so parallel fills could each pass the limit by up to N, unless every save took
  a per-account lock.
- **Alternative I does not hold for a fill.** One attempt costs N + 1 permits, not one, and a retry after
  a committed fill would report "no empty row left" for a fill that worked. So the website never retries a
  fill and never counts it toward its circuit breaker, and it gives a fill the 5-minute time limit of an
  upload.
- **Alerts (§6).** A fill writes the overwrite line for this row only, when this row replaced Polish
  (changed by the amendment of 2026-12-24). A
  fill at or above the alert threshold writes one Warning line for the whole fill, so a fill of 1,500 rows
  by one plain translator shows as the alert in the daily report; that is wanted (changed 2027-01-02, #1693).
  Each fill writes one Information line `Identical rows filled: …`, which the rule does not match.

Tests: `FillIdenticalTranslationsTests` (one permit per saved row, a refusal and a 409 leave none, a lost
commit answer, the admin and a Reviewer), `FillIdenticalTranslationsHandlerTests`.

## Amendment: a copy into a draft is an overwrite (2026-12-24, #1648)

The owner ruled on 2026-12-05 that „Zapisz we wszystkich identycznych (N)” also writes into drafts,
whoever wrote them (wiki `Wersje-systemu`, spec 0019), and that each such copy counts as the overwrite it
is: "every save on a row that already has Polish is an overwrite, whoever wrote the old text". Approved
rows and rows in "Do ponownego sprawdzenia" are still never filled.

- **An overwrite permit per replaced draft.** A plain translator's fill takes one permit per saved row, as
  before. It marks one of them as an overwrite for each draft it replaces, plus one when this row replaced
  Polish. This replaces the sentence "Only this row's permit can be an overwrite" of the amendment of
  2026-11-27. A draft that already holds the typed text is not written, so it costs nothing.
- **The first refusal covers both budgets.** The fill counts its rows and the drafts among them in one
  statement, and refuses before it loads a row or writes a permit when the copy does not fit the save
  limit or the overwrite limit. The group is refused as a whole, so a translator whose overwrites are used
  up cannot fill the empty rows of a group that holds a different draft either. The Information line
  `Identical rows fill refused: …` gives the numbers of the budget that refused.
- **One overwrite line per replaced draft (§6).** This replaces the "Alerts (§6)" bullet of the amendment
  of 2026-11-27. After the commit, a fill writes one `Translation overwritten:` line per replaced draft, and
  one for this row when it replaced Polish. A fill that fails writes none. What one press can then do:
  - The rule for one account (the budget Warning): a fill writes at most one Warning per budget, so at most
    two, never one per row. A plain translator whose press reaches the overwrite threshold (50 by default)
    fires the alert, as the same number of single saves would. It shows in the daily report
    (changed 2027-01-02, #1693).
  - The rule for all accounts is deleted (changed 2027-01-02, #1693). The daily report counts every one of
    these lines under the account that pressed the button.
- **Not taken: a permit that counts only as a save.** A replaced draft leaves the reviewer's queue, and
  nobody can put the old text back with one click yet (#50), so the overwrite limit still protects
  something.

Tests: `FillIdenticalTranslationsHandlerTests` (the permits of a mixed group, the refusal on overwrites
alone, one line per draft, one Warning per budget), `FillIdenticalTranslationsTests` (the same limits and
the parallel approve and save against PostgreSQL).

## Amendment: a save that changes nothing spends nothing (2026-12-24, #1589)

Since #1589 a save names the text it replaces, and a save of the text the row already shows writes nothing
(ADR-0040, amendment of the same date). Both checks run before the permit, so:

- **A save with the same text spends nothing.** This replaces "even when the new text is the same" and "also
  one with the same text" in §1. A save that adds a proposal still spends a permit.
- **A save refused because the row's text changed (412), or because it names no text (428), spends nothing**,
  as every refusal before the permit (§4).
- **The retried save.** A retry after a first attempt that committed finds its own text in the row and spends
  nothing, so the trade-off "A retried first save counts as an overwrite" is gone. A retry that overlaps an
  attempt still running can still spend a second permit and end as a 409.
- **The second press after a refusal** is a save over Polish, so it counts as an overwrite.

## Amendment: the alert shows in the daily report, and the total alert is gone (2027-01-02, #1693)

In the 30 days to 2026-12-11 both rules of §6 mailed, and no mail needed an action: 12 mails about more
than 100 overwrites were normal work, such as many drafts fixed after a review, and 7 about the save budget
came before the live limit was raised. The owner decided on 2026-12-11 (#1693):

- **The save budget rule sends no mail.** It still fires, with the same numbers, and shows in the daily
  report (ADR-0088 §9).
- **The rule for the overwrites of all accounts is deleted.** The daily report shows the saves and the
  overwrites of each account instead. The Information line stays, because the report counts it.

**What this costs.** Many overwrites by a Reviewer, or by several accounts that each stay under their
budget, are seen the next morning at the earliest, and nothing pings for them. Before, one mail came the
same day. This is accepted because a save no longer changes the text in the game: it is a proposal
(ADR-0078), only the admin approves one today, and the older proposals stay in the history. **#1368 lets a
Reviewer approve, so it has to look at this again.**

What stops a stolen translator account is unchanged: the budget in the database refuses the save.

## References

- #687 and its owner decision of 2026-11-13
- ADR-0053 (the per-account budget in the sign-in server), ADR-0050 (alerts), ADR-0038 §7 (TMS mail)
- `docs/deployment/runbook.md` → tms-api settings, Observability → "Which alerts mail"
