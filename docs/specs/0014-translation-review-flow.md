# Spec 0014: Translation review flow: proposals, rejection with a reason, history

- **Status:** Agreed (2026-11-13; every owner question answered, the last one on 2026-11-29 in
  #1384)
- **Date:** 2026-11-12, updated 2026-11-13 (owner decisions in #1345, #1368, #1369, #1372, #1373,
  the domain model, and the owner's answers to Q1–Q9) and 2026-11-21/22 (#1494: the decisions
  made after 13 November and the gaps the reviews found, see "Changes of 2026-11-21 and 2026-11-22")
  and 2026-11-24 (#1482: a post that stays on the page loads the history after its write, see
  "Change of 2026-11-24") and 2026-11-30 (#1497: the deploy window is closed, see "Change of
  2026-11-30") and 2026-12-24 (#1524: an approve refuses a text whose marker count no longer fits,
  and #1589: a save names the text it replaces, see "Change of 2026-12-24 (#1524)" and "Change of
  2026-12-24 (#1589)") and 2026-12-26 (#50: the history and the restore as built, see "Change of
  2026-12-26") and 2027-01-01 (#1345: the send-back as built, one text or many, see "Change of 2027-01-01")
- **Author:** koniecdev
- **Ticket:** covers #49 (TP-14 review workflow), #50 (TP-15 history), #1345 (rejection with a
  reason) and the review points of #1332. Implementation tickets: #1476 (trailing line breaks)
  landed first (PR #1499, 2026-11-22), then #1384 (every save is a proposal). Once #1384 runs on
  prod: #1386 (the wiki's "coming" mark), #50 (history and restore), #1345 (rejection with a reason)
  and #1385 (withdraw). #1497 removed the deploy-window freeze; its reconcile, #1388, was closed as
  not needed, because no row was ever written the old way. #1368 (the Reviewer's right to approve, reject
  and restore, and the author rule) after #50 and #1345. The Reviewer role itself, the admin page
  that gives it, and its limits come earlier, in #1488, which needs nothing from this spec (owner
  decision of 2026-11-21: #1368 is split).
- **Related:** spec 0001 (status model, approve = publish), spec 0007 (bulk approve), ADR-0040
  (authorization-aware links), ADR-0043 (text length), ADR-0047 (source digest), ADR-0065 (account
  erasure), ADR-0023 (forward-only migrations), ADR-0072 (daily save budget), #687 (SEC-09, one
  hijacked translator account), #1488 (the Reviewer role and its limits), #1368 (the Reviewer's
  right to approve; nobody approves their own text), #1476 (trailing line breaks), #1421 and #1422
  ("Nie do tłumaczenia"), #1369 (glossary), #1372 (pattern saves), #1373 (AI draft uploads), #378
  (copies of an identical text), wiki `Wersje-systemu`, `Mechanizm-diff` and `Import-do-TMS`.
  ADR-0078 records the domain model (it supersedes ADR-0073).

## Business context

The first outside translator started working on 2026-11-11. Two gaps showed up on the first day:

- Nobody can send a text back. A translator wrote "Wysoki elf" for "High Elf"; the agreed term is
  "Elf wysokiego rodu". Today the admin can only approve it or overwrite it, and the translator
  never learns why.
- A save overwrites the text in place. Nothing keeps the previous text, so a mistake or a vandal
  cannot be undone (#50), and the translator cannot see what was there before (#1332).

A third problem is less visible: when a translator edits an approved text, the row becomes a draft
and leaves `polish.txt` until the admin approves it again. Players would see English in the
meantime, and the approved counter drops. It also means any translator account can pull approved
texts out of the game just by editing them (#687).

On 2026-11-13 the owner decided more of the flow:

- Approval is no longer admin-only. A new Reviewer role ("Recenzent"), granted by the admin,
  approves texts, and nobody approves their own text, the admin included (#1368). On 2026-11-21
  the owner split this in two: #1488 brings the role and its limits first, and #1368 later gives
  the role the right to approve, reject and restore.
- The same people send a text back, always with a reason, and never their own text (#1345).
- Proposals will also come in bulk: one pattern save fills a whole group of rows (#1372), and the
  admin uploads AI drafts (#1373). Both must show in the history where a text came from.

## Goal

A translator can propose a text and later see whether it was approved or rejected, and why. The
text players get changes only when a reviewer or the admin approves a new one, and a text that
was never live is never approved by its own author. Every version of every text is kept, with
its author, its origin and its outcome, and a reviewer or the admin can put an older version
back.

## In scope

- **Every save is a proposal.** A save no longer overwrites the text. It adds a proposal (text,
  author, time, origin). Proposals are never edited or deleted. A save of the text the row already shows
  has nothing to propose and adds nothing (#1589).
- **The game keeps the approved text.** Each row has at most one live text: the last approved
  proposal. `polish.txt` is built from live texts. A new proposal does not change the file.
- **Approve a proposal.** A reviewer or the admin who is not the proposal's author approves one
  specific proposal (the one on their screen). It becomes the live text and the file is rebuilt.
  For a text that was already live, see the exception under Business rules.
- **Reject a proposal with a reason.** A reviewer or the admin who is not the proposal's author
  rejects one specific proposal and writes why. The reason is required. The translator sees the
  reason in the editor and can find their rejected proposals on the list. There is no e-mail (Q3).
- **Bulk reject.** A reviewer or the admin sends up to 100 proposals back in one request, each with its own
  reason (owner decision of 2026-12-11). On the website it is a view of the list of its own, with a reason field
  under every text that can go back, no ticks and one button (owner decision of 2026-12-28).
- **Withdraw.** The author of a waiting proposal withdraws it, for example after saving by
  mistake (Q7). It goes to the history as "withdrawn", and the row has no waiting proposal any more.
- **History.** The editor shows the history of a row. It has more than one kind of entry. Every
  proposal is one: text, author, time, origin (a person's save, a pattern save, "szkic AI z wgrania
  nr N", a copy of an identical text, the backfill, a restore, an approval again) and outcome
  (waiting, approved, rejected with the reason, replaced, withdrawn). From #1422, every manual
  status change by the admin ("Nie do tłumaczenia" set or taken off) is one too, with who did it and
  when (wiki `Mechanizm-diff`). Every translator sees the history of every row (Q5).
- **Restore.** A reviewer or the admin puts an older approved proposal back (Q9 (a)), also one they
  wrote themselves, because that text was already in the game (Q9 (b)). It becomes the live text
  and the file is rebuilt. This is the undo path #50 asks for. A restore does not touch a waiting
  proposal: it stays waiting.
- **Bulk approve (spec 0007)** approves, for each selected row, the proposal named by its id: the
  waiting proposal, or the live one of a row in "Do ponownego sprawdzenia" (approve again, as bulk
  approve does today). It skips a waiting proposal the caller wrote and counts it in its summary
  (#1368), and so it does with a text whose marker count no longer fits the English (#1524).
- **Proposals in bulk.** A pattern save (#1372) and an AI upload (#1373) add one proposal per row,
  each marked with its origin and the save or upload it came from. A copy of an identical long text
  (#378, owner decision of 2026-11-13) is a proposal too, marked as a copy, with a link to the
  proposal it copies.
- **List and counters.** New labels and filters for "waiting for review", "change waiting" (live
  text plus a newer proposal) and "rejected". A row with no live text whose last proposal was
  rejected shows "Odrzucone" until the next save (Q8). Editing an approved text no longer lowers
  the approved counter.
- **Backfill.** Every existing row with Polish (`TranslatedText` is not NULL, removed rows included)
  gets its current text as its first proposal, with the origin "backfill", so the history starts
  with what is there today. A removed row it skipped would keep Polish with no proposal for it, and
  an import that brings it back would bring that back too. An `Approved` row's text becomes an
  approved proposal and stays live. A `Draft` row's text becomes the waiting proposal. A "Do
  ponownego sprawdzenia" row's text becomes the waiting proposal too: today's data cannot tell
  whether that text was ever approved, because an edit after an approval keeps the approver. A
  backfill proposal's author is the row's `SubmittedById`; an approved one is decided by the row's
  `ApprovedById`. Both are required on a proposal: on 2026-11-22 prod (4,336 rows with Polish) and
  staging had no row with Polish and a NULL `SubmittedById`, no `Approved` row with a NULL
  `ApprovedById` and no text of only whitespace (a read-only count), and every write since the
  columns came (2026-06-13) sets them. #1384 counts again on staging and prod before it merges; its
  migration then fails rather than invent an author. Approve, restore and approve again refuse a
  blank text, as `Translation.Approve` does today. Its created at, and for an approved one its
  decided at, are the row's `UpdatedAt`. That time can be later than the save (an import, an
  approval or a removal also moves it), so the history marks backfill times as approximate. The
  backfill keeps every row's status. One cost of the safe mapping: a "Do ponownego sprawdzenia" text
  that was live before the migration is not covered by the Q9 (b) exception, so its author cannot
  approve it again alone, and once a newer save replaces it or a reviewer rejects it, nobody can
  restore it, because restore takes only approved proposals. On 2026-11-22 prod had no such rows
  (staging had 3); an import before #1384 can make some, so #1384 counts them too and writes the
  numbers in its PR.

## Out of scope

- Glossary (#1369, now spec 0024).
- E-mail or other push notifications. The translator learns about a rejection in the app only
  (Q3).
- Discussion threads. A rejection carries one reason; there are no replies.
- A "Sprawdzone w grze" mark, and a preview file with waiting proposals for testing in the game
  (Q4 chose option A).
- The pattern save and the AI upload themselves (#1372, #1373). This spec gives them the proposal
  they write.
- AI review (#51), per-language roles (#48).
- Any change to the `||` file format or the patcher.

## Business rules & edge cases

- **A save never changes what players get (Q1).** Only an approve does: of a new proposal, of an
  older one (restore), or of the live text again after the English changed. This is criterion 2 of
  1.0 in the wiki (`Wersje-systemu`: "Zapis tworzy propozycję"). It reverses the old wiki rule in
  `Mechanizm-diff` ("Kiedy tłumacz zapisze poprawkę, wiersz wraca do statusu Wersja robocza"). The
  wiki already says the new rule, marked as coming with #1384 (wiki-first rule).
- **Approve and reject name the proposal.** The request carries the proposal id the reviewer saw.
  Reject takes only the waiting proposal. Approve takes the waiting proposal, an approved proposal
  other than the live one (restore), or the live one of a row in "Do ponownego sprawdzenia" (approve
  again). An approve also carries the row's `UpdatedAt` that the reviewer's page showed. Every write
  to the row moves it: a save, an approval, a reject, a withdraw and an import. When the row's
  `UpdatedAt` is another one now, the row changed since the page was loaded, and the request fails
  with a conflict, so an old page never approves or restores over a text, or under English, that the
  reviewer has not seen. Any other id (a proposal a newer save replaced, one someone else already
  decided, a withdrawn or rejected one, the live one of a row that is not in "Do ponownego
  sprawdzenia") fails with a conflict, and nothing changes. The one exception is a repeat of the
  caller's own request that already took effect, which answers 204 (see "Retries"). So nobody
  approves a text they have not seen. Today this can happen: approve takes only the row id.
- **Every approval is a row in the history.** A restore, and an approval of the live text again
  after an English change, add a new proposal with that text, approved at once, whose origin names
  what happened ("restore of proposal N", "approved again after an English change") and links to the
  proposal it copies. Its author is the author of the copied proposal; it is decided by the person
  who approved it, at that moment. So the history stays append-only, an outcome is still set once,
  and the live text is always the approved proposal with the latest decision time; the row's
  `LiveProposalId` names it (owner decision of 2026-11-28, #1384). Two decisions on
  one row never share a decided-at in production: they are serialized by the row's `xmin`, and the
  clock moves between them. A test that decides twice on one row uses a clock that moves.
- **Nobody approves or rejects their own text that has never been live,** the admin included
  (#1368, #1345). "Author" is the proposal's author, not `Translation.SubmittedById`. A single
  approve or reject refuses it with its own error. Bulk approve skips it and counts it.
- **Exception (Q9 (b)): a text that was already live.** Its author may restore it, and may approve
  their own live text again after an English change. Such a text brings in nothing new.
- **Withdraw names the proposal too.** Only its author may withdraw it. If it is no longer the one
  waiting, the request fails with a conflict and nothing changes, except a repeat (see "Retries").
  A withdrawn proposal is never approved later; restore takes only proposals that were approved
  before.
- **Retries.** The website sends a JSON write up to two more times after a 5xx answer or a timeout
  (`HttpClientsDependencyInjectionExtensions.MayRetry`, `MaxRetryAttempts = 2`), and a person may
  also click again after a lost answer. So a repeat of the caller's own request that already took
  effect answers 204 and changes nothing:
  - an approve of a waiting proposal, when the named proposal is now the live one, the caller
    decided it, and decided it after the `UpdatedAt` the request carries;
  - a restore or an approval again, when the live proposal is the caller's copy of the named one
    (its copy link names it), decided after the `UpdatedAt` the request carries;
  - a reject, when the caller already rejected the named proposal (the first reason stays);
  - a withdraw by its author, when the named proposal is already withdrawn (the author check runs
    first, so anyone else gets the 403);
  - in bulk approve and in bulk reject, such an item is skipped and counted, as spec 0007 skips a row that is
    already approved. So a retried bulk approve whose first attempt took effect reports its rows as skipped,
    and the list shows the real state.

  These rules need a row's `UpdatedAt` to come after every decision on it. The import takes its time
  before its long transaction, so a write whose time is earlier than the stored `UpdatedAt` moves it
  one microsecond forward instead (#1384). That one time also goes into every proposal the write adds,
  replaces or decides, so a decision always carries the row's new `UpdatedAt`. An equal time is safe:
  a repeat needs a decision strictly after the `UpdatedAt` the request carries.

  For an approve, a restore and an approval again, these repeat rules apply only when the row's
  `UpdatedAt` is no longer the one the request carries. When it is the same, nothing happened since
  the page was loaded, the request is new, and "Approve and reject name the proposal" decides. So a
  retried approve that meets a row an import made "Do ponownego sprawdzenia" in the meantime answers
  204, and a retry whose first attempt did not take effect, or an old page, gets 409 after any
  change: neither approves a text under English the reviewer did not see.

  A retried save finds its own text in the row, answers 200 and adds nothing (#1589, "Change of
  2026-12-24"). When another person saved in between, it is refused and shows their text. Everything
  else stays a 409. These rules cover an answer lost
  after the request committed. A retry that overlaps an attempt still running can still get a 409
  from the row's `xmin`, because a timed-out attempt may still be served; the editor shows the
  conflict, and the reload shows the real state.
- **The English changes (import, spec 0001).** Unchanged rule: the row becomes "Do ponownego
  sprawdzenia" and its live text leaves `polish.txt` (ADR-0047). A waiting proposal stays waiting.
  A reviewer or the admin can approve the waiting proposal, or approve the live text again ("the
  old Polish still fits"). Any approval, a restore included, clears the invalidation, as approve
  does today, and leaves a waiting proposal waiting. The one exception (owner decision of
  2026-12-22, #1524): a text with another number of `<--DO_NOT_TOUCH!-->` markers than the current
  English cannot be approved until someone saves a corrected one (ADR-0043).
- **A removed row (soft removal, spec 0001)** takes no new proposals, as today. Its proposals and
  live text are kept, so a restored row comes back with them.
- **Import writes no proposals.** An import changes only the English and the status (wiki
  `Mechanizm-diff`), so the history does not grow with imports. (#50 feared 780k history rows per
  import; that cannot happen in this model.) From #1421 the import also gives "Nie do tłumaczenia"
  to a row with no Polish whose English has nothing to translate (the #1421 rule; see the status
  rules below).
- **Account erasure (ADR-0065).** Proposals and rejection reasons stay, credited to the profile that
  becomes "Usunięte konto". The data export of a translator includes their proposals and their own
  decisions: the proposals they approved or rejected, with the reasons they wrote (today's export
  already lists the rows they approved).
- **The daily save budget (ADR-0072) stays.** A save on a row that already has Polish, live or
  waiting, still counts as an overwrite. ADR-0072 allows deleting the overwrite budget once the
  review flow ships; that is a separate decision. Two sentences of ADR-0072 go stale with #1384, and
  #1384 amends them: §1 says a save with the same text takes an approved row out of the game file,
  and §7 says bulk approve never changes a text. #1368 checks §7 ("the admin endpoints need no such
  guard") against the #687 threat of one hijacked account and amends it, because from #1368 a
  Reviewer approves, restores and bulk approves, and has no daily save limit (#1488). A bad approval
  destroys no text, because every proposal stays. On a row that was in the game before it, one
  restore puts the earlier text back (#50). On any other row (no earlier approved text, or a row in
  "Do ponownego sprawdzenia" before the approval) the fix is to approve a better proposal, because
  nothing takes a live text out of the game.
- **This spec adds no status value.** A new `TranslationStatus` value would break the previous app
  revision, which reads the status as a string (ADR-0023). The fifth status, "Nie do tłumaczenia"
  (`NothingToTranslate`), comes with #1421, which plans that step itself.
  - In this spec, a row **has Polish** when it has a live text or a waiting proposal.
  - A row in "Nie do tłumaczenia" has no live text and no waiting proposal. It takes no save (wiki
    `Mechanizm-diff`), and it is outside the proposal status rules below. The admin's manual status
    change (#1422) is refused on a row with Polish, and it goes into the history (see "History").
    Whichever of #1384 and #1421 lands second adapts its code to the other.
  - **`NeedsReview` wins while the row has Polish.** A row in "Do ponownego sprawdzenia" keeps that
    status through saves, rejects and withdraws, as long as it has Polish, until an approval clears
    it. So stale Polish never goes back into `polish.txt` under changed English (ADR-0047). This
    replaces spec 0001's rule that a save on `NeedsReview` gives `Draft`.
  - **A row that loses its last Polish** (its waiting proposal was rejected or withdrawn, and
    nothing is live) becomes `Untranslated`, also when its English has nothing to translate (owner decision of
    2026-12-28), because "Do ponownego sprawdzenia" means that Polish
    exists (`Mechanizm-diff`). Its `PreviousSourceText` is cleared, because there is nothing left to
    compare (`Mechanizm-diff`: the column is filled only when there is something to compare). It
    shows "Odrzucone" while its latest proposal is rejected (Q8). The cost: a translator who writes
    that text again no longer sees the old English panel.
  - Any other row takes its status from the proposals: a live text is `Approved`, shown with
    "change waiting" while a proposal waits; no live text and a waiting proposal is `Draft`
    ("waiting for review"); no live text and nothing waiting is `Untranslated`, shown as
    "Odrzucone" while its latest proposal is rejected.
  - No code may assume that `PreviousSourceText` is set on a `NeedsReview` row. Only the closed
    deploy window below could have left one without it, and it never did.
- **Dates** in the history and on rejections are shown in Polish time, like every other date.
- **Who may do what.**
  - A translator proposes, withdraws their own waiting proposal, and reads the history of every
    row.
  - A reviewer does what a translator does, approves or rejects other people's proposals, and
    restores older versions.
  - The admin does what a reviewer does, and grants or removes the Reviewer role (#1488).
  - **Until #1368, only the admin approves, rejects and restores,** although the Reviewer role
    exists from #1488. #1488 gives the role only higher limits: 300 requests a minute, counted per
    account, and no daily save limit (ADR-0072). #1368 changes the approve, reject and restore
    policy from Admin to Reviewer or Admin.
  - Nobody approves or rejects their own text that has never been live (the exception for a text
    that was live is above).
  - Owner principle (2026-11-13), the reason reviewers restore too: the admin is never the only
    person who can do a routine step. In the owner's words: "Generalnie nie powinienem jako admin
    bottleneckować czegokolwiek co relatywnie mało istotne."
  - Links follow ADR-0040: `approve` and `reject` appear on a waiting proposal, and `approve` also
    on an approved proposal other than the live one (restore) and on the live text of a row in
    "Do ponownego sprawdzenia", only for a caller the policy allows. On a waiting proposal they
    never appear for its author. `withdraw` appears only on a waiting proposal, and only for its
    author. The role rule lives in the policy; the author rules are state rules (the proposal's
    author is or is not the caller), so they live in the link factory (#1368). A wrong marker count
    does not take `approve` away, although the approve refuses it (#1524), for two reasons. The list
    draws a checkbox only for a row with the link, and bulk approve has to skip such a row and count
    it (wiki `Mechanizm-diff`). And the editor keeps the button on an old live text under a waiting
    one, which the list never sends, because the refusal tells the reviewer why and a missing button
    tells nothing.
- **Length.** A proposal keeps the current limit (32767, ADR-0043), with a `CHECK` constraint on the
  proposal table like the one on `Translations` (ADR-0043 §2), because the set-based paths skip the
  validator. A rejection reason has its own limit: 1000 characters.
- **Characters no text of the game uses (ADR-0043 amendment of 2026-12-13).** Every path that stores a
  proposal's text takes them out first (`UnsupportedCharacters.RemoveFrom`), before the checks below.
- **Trailing line breaks (#1476, owner decision of 2026-11-18).** On a save, a pattern save and an
  AI upload, the domain removes the run of CR and LF characters at the end of the text when the
  row's English does not end with a line break (`TranslationSource.RemoveTrailingLineBreaksFrom`),
  and the proposal stores the trimmed text. The empty and the length checks count the text as sent,
  as `SaveTranslatedText.Validator` and `Translation.Propose` do since #1476. A set-based
  path compares each row with that row's own English. #1476 landed before #1384, so its one-off
  cleaning of the saved rows runs before the backfill turns them into proposals. #1384 starts only
  when prod runs a release with #1476, and its migration runs #1476's cleaning `UPDATE` once more
  right before the backfill (the `UPDATE` is safe to run twice), so rows the older revision saved
  before that release are clean too, with no hand step. After that, a proposal's text never changes
  (ADR-0078 §1), and nobody runs that `UPDATE` by hand again: it would change `TranslatedText`
  without its proposal and without `UpdatedAt`, so the row would stay in step while its text matches
  no proposal. #1384 changes the migration's N-1 note and the runbook's restore section, whose other
  steps break with #1384 too: a raw `UPDATE` of `Translations` (never again, because it leaves a
  `TranslatedText` that no proposal holds; the copy-back moves to proposals for good), and "save it
  unchanged" to take a row out of the game or to make it a draft before an approval (a save no
  longer does either).

## Contract

- **Trigger:** TMS API and the editor (`/editor/{id}`), translations list (`/translations`).
- **Save:** `PUT /api/v1/translations/{id}/translated-text` (`SaveTranslatedText.Command`, rel `upsert`; the address moved to the row in #1588), with the tag of the
  text the page showed in `If-Match` (#1589; 412 when the row shows another text, 428 with no tag). It
  adds a proposal, unless the row already shows the text. It no longer changes an `Approved` row to `Draft` and no longer schedules a
  rebuild. Response: `TranslationDetailResponse` with the live proposal and the waiting proposal,
  each with its id and text, and the row's `UpdatedAt` (it has it today).
- **Approve:** `POST /api/v1/translations/{id}/approve`, body `{ proposalId, updatedAt }`
  (`ApproveTranslation.Command(TranslationId, TranslationProposalId, DateTimeOffset UpdatedAt)`, rel
  `approve`, Reviewer or Admin; Admin only until #1368). The id names the waiting proposal, an
  approved proposal other than the live one (restore), or the live one of a row in "Do ponownego
  sprawdzenia" (approve again). `updatedAt` is the row's `UpdatedAt` the page showed, compared as
  stored. The editor posts the proposal id and `updatedAt` it rendered as form fields (the date in
  the round-trip format); after its reload it takes only the href from the fresh data, never these
  two values, or the check would compare the current row with itself. When the posted proposal is
  already the live text of an approved row that the game still has, or that live text is a copy of it that
  an approval again or a restore made (a double click, another admin), the editor redirects as approved, or as restored after a
  restore, and sends nothing. So each proposal in the
  detail names the proposal it copies (`copiedFromProposalId`). When the fresh data has no `approve` link any more, it says so („Ten
  wiersz nie ma już nic do zatwierdzenia.”), never a blank page (#1384). The
  removed-row 422 is tested before the repeat rules. 204, also for a repeat that
  already took effect ("Retries"); 403 for a plain translator; 403 with the error code
  `TranslationProposal.OwnProposal` when the caller wrote the waiting proposal (from #1368, which
  brings the author rule for approve); 409 for any other id, a proposal of another row included, and
  when the row's `UpdatedAt` is not `updatedAt` and the request is not a repeat; 404 for an unknown
  translation and 422 for a removed row, as today; 400 with the save's code
  `TranslationEntity.TranslatedText.PlaceholderCountMismatch` when the marker count of the named text
  is not that of the current English (#1524), a restore's text included, tested last.
- **Errors.** Every 409 above that comes from the domain needs a new error type: today
  `ErrorExtensions.ToProblemDetails` maps `DataConflict` to 422, the code of a removed row, and only
  the `xmin` conflict gives 409. #1384 adds the type, with one error code for a proposal the request
  may not take (a row that changed since the page was loaded included), so the editor can tell it
  apart from the `xmin` conflict.
- **Reject (new):** `POST /api/v1/translations/{id}/reject`, body `{ proposalId, reason }`
  (`RejectTranslationProposal.Command`, rel `reject`, Reviewer or Admin; Admin only until #1368;
  never the proposal's author). 204, also for a repeat ("Retries"); 400 for an empty reason or one
  over 1000 characters; 403 for a plain translator; 403 with `TranslationProposal.OwnProposal`
  when the caller wrote the proposal; 409 when the proposal is not the one waiting; 422 for a
  removed row. #1345 adds that error code, and #1368, which depends on #1345, reuses it. The checks run in this
  order: a removed row, the named proposal is the waiting one (then the author rule), a repeat, a conflict.
- **Bulk reject (new):** `POST /api/v1/translations/reject`, body `{ items: [{ translationId, proposalId, reason }] }`
  with 1 to 100 items (`BulkRejectTranslationProposals.Command`, rel `bulk-reject` on the list, the same policy as
  `reject`). One missing or too long reason refuses the whole request with 400. Every item goes through the same
  domain step as a single reject, and an item it refuses is skipped and counted, a repeat included. One
  transaction: another write that changes a row of the request after its read gives 409 and sends nothing back.
  Summary `{ requested, rejected, skipped, skippedOwn }`, where `skippedOwn` is the part of `skipped` that the
  caller wrote. Only the first item for a row counts.
- **Withdraw (new):** `POST /api/v1/translations/{id}/withdraw`, body `{ proposalId }`
  (`WithdrawTranslationProposal.Command`, rel `withdraw`, the proposal's author only). 204, also
  for a repeat ("Retries"); 403 when the caller is not the author; 409 when the proposal is not the
  one waiting; 422 as for approve (removed row).
- **History (new):** `GET /api/v1/translations/{id}/history` (`ListTranslationHistory.Query`, rel
  `history`, every signed-in translator), newest first. It holds more than one kind of entry: each
  proposal and, from #1422, each manual status change by the admin. Each entry carries `kind` as a
  plain string in the contract (`proposal`; #1422 adds its own), never an enum: the frontend reads
  enums with `JsonStringEnumConverter`, which fails the whole answer on a name it does not know, so
  a new kind would break the previous frontend. A client shows a kind it does not know as a plain
  line with its time and author. The history only grows, so the answer is paged, newest first, 20
  entries on a page (#50 picked the size: a technical choice, not a question for the owner). Every entry
  stays reachable. An unknown translation is a 404; every other row has a history, a removed one too.
  Restore is the `approve` rel on an approved proposal other than the live one, for a caller the
  policy allows. It passes the marker check of #1524 like every approve. A refused restore needs its
  own sentence in the editor, because the older text is not in the text field (#50).
  - **Request budget.** The editor loads the history on a GET, like the panel of rows with the same
    text. A post that stays on the page (a refused save or approve) loads it after its write, so
    the answer shows the page as a GET would (#1482); a good post redirects to a GET that loads it,
    so it costs no extra request. A restore takes its href from the history, so the restore POST
    loads the history once, before its write, and a refused restore shows that read without a
    second one. The detail answer carries no history links. The history costs one request
    on every editor view, the reload after a save included.
    Putting the history into the detail answer would cost no request, but every detail and save
    answer would then carry a list that only grows, and a failed history read would fail the editor.
- **Bulk approve:** `POST /api/v1/translations/approve`, body
  `{ items: [{ id, proposalId, updatedAt }] }`, where each id names the waiting proposal or the live
  one of a row in "Do ponownego sprawdzenia", and `updatedAt` follows the rule of a single approve.
  The list item (`TranslationListItemResponse`) carries the id, the text and the author of the
  proposal a bulk approve would send (the author only for a caller with a user, #1544). The list
  shows that text next to the checkbox: the waiting proposal when one waits, also on a row in "Do
  ponownego sprawdzenia" that has a live text, and otherwise the live text of a row in "Do ponownego
  sprawdzenia" (approve again). A signed-in user sees that text's author in the "Zapisane przez"
  column after "Status". A row shows a checkbox only when
  that proposal has an `approve` link for the caller (spec 0007), and the page posts the ids and
  `updatedAt` it rendered as form fields. So nobody bulk approves a text the list did not show.
  Summary `{ requested, approved, skipped, skippedOwn }`: `skipped` stays the total, so
  `approved + skipped = requested` still holds (INV-8.12), and `skippedOwn` is the part of it the
  caller wrote (#1368). Any other id (a stale one, or an approved proposal that is not the live
  one), a row that changed since the list was loaded, a text with another marker count than the
  current English (#1524) and a repeat ("Retries") are skipped. The page shows how many, also when it
  approved none, and one sentence names every reason; #1368 adds its reason there. Items are
  distinct by row id, as the ids are today: only the first item for a row counts, and `requested`
  counts rows, so the sum still holds.
- **Domain (owner decisions of 2026-11-13 and 2026-11-29): `TranslationProposal` is an entity inside
  the `Translation` aggregate, reached through two references, not a separate aggregate root and not
  a collection.** ADR-0078 records it; it supersedes ADR-0073, the separate root of 2026-11-13
  (#1600).
  - `TranslationProposal`: text, author, created at, origin (a person's save, a pattern save, an AI
    draft, a copy of an identical text, the backfill, a restore, an approval again after an English
    change) with a link to the pattern save (#1372), the AI upload (#1373) or the proposal it copies
    (a copy of an identical text #378, a restore, an approval again) where there is one, outcome,
    decided by, decided at, rejection reason. Proposals are only appended: the text never changes,
    and the outcome is set once (waiting → approved, rejected, replaced or withdrawn).
  - #1384 defines every origin value and every outcome value at once, in the domain enum and in
    the `TranslationSystem.Contracts` enum. EF reads an enum stored as a string and throws on a name
    it does not know, and so does the frontend's JSON reader, so a value added later would break the
    previous revision.
  - `Translation` keeps the live text (as today), `WaitingProposalId` and `LiveProposalId` as plain
    columns (`LiveProposalId`: owner decision of 2026-11-28, #1384), each with its navigation
    (`WaitingProposal`, `LiveProposal`; #1600). It
    enforces "at most one waiting proposal" and "approve, reject and withdraw name a proposal they
    may take, and an approve carries the row's `UpdatedAt` the caller saw, otherwise 409, except a
    repeat (Retries)" itself, on its own `xmin`. The repository loads the row with both proposals in
    one statement, and an approve passes the id of the proposal the reviewer saw; `Translation`
    decides. A restore also passes the older proposal itself, read on its own (#50, ADR-0078 §2). `WaitingProposalId` is cleared when the waiting proposal is approved, rejected or
    withdrawn, and an approve points `LiveProposalId` at the proposal it makes live.
  - Names in code: the proposal's origin is not called "source" (`TranslationSource` is the
    English), and the restore step is not called `Restore` (`Translation.Restore` undoes a soft
    removal).
  - Why: a row works with two proposals only, the waiting one and the live one. Two references cost
    every load two joins on indexed keys, the import's chunks included (about 40 ms per 5,000 rows in
    the worst case, ADR-0078 "Context"), and EF includes both in every query of the row, so no load
    returns half an aggregate. No write rule reads the row's whole history (a restore reads the one older
    proposal it names), so a child collection would
    only add an `Include` of a history that only grows. The bulk paths of #1372 and #1373 insert new proposal rows set-based and never load a
    row's history (ADR-0078 §5).
  - Save, approve, reject and withdraw change one aggregate in one PostgreSQL transaction, and a
    proposal has no repository, so no code deletes one through the domain (#1600).
  - Database guards: foreign keys from `WaitingProposalId` and `LiveProposalId` to the proposal, a
    partial unique index
    "at most one waiting proposal per translation", and the length `CHECK` on the proposal text. The
    foreign key does not tie the proposal to the same row; `Translation` does, because it sets
    `WaitingProposalId` only to a proposal it adds for itself, and the set-based paths of #1372 and
    #1373 test that they do the same. A composite key (`Id`, `WaitingProposalId`) to
    (`TranslationId`, `Id`) would make the database say it too, at almost no cost: the unique key
    (`TranslationId`, `Id`) it needs is the index that the history and the live-proposal lookup need
    anyway. #1384 did not take it; the rule holds either way. The partial unique index is checked on
    every row change and cannot be deferred, so on every path the old proposal is marked "replaced"
    by a statement that runs before the insert of the new waiting one. A data-modifying CTE does not
    fix the order of its parts, so it never does both. The index is declared in the EF configuration
    with `Outcome` in its key, so EF itself orders the "replaced" update before the insert in one
    `SaveChanges`, and a test pins that order. Two saves at once can still meet the index; the API
    answers the second one 409 `Db.ConcurrencyConflict` through a handler that matches that one index
    by its name, never a 500 (owner decision of 2026-11-28, #1384).
  - The `COPY` column list in `BulkTranslationInserter` gets the new columns (`WaitingProposalId`
    and `LiveProposalId`, with the entity's values, NULL on a new row). The columns are nullable, so
    a list that misses one silently writes NULL; #1384 adds a test that the list matches the model.
    #1497 took the two stamp columns out of the model and of the list.
- **Files touched:** TMS database (new table; `WaitingProposalId`, `LiveProposalId` and two stamp
  columns on `Translations`; three migrations: expand, backfill, keys, ADR-0023; see "Change of
  2026-11-28"). The `polish.txt` artifact keeps its
  format, and the projector does not change: it still builds the file from `TranslatedText` of
  `Approved` rows that are not removed (`PrecomputedTranslationFileProjector`). On every
  `Approved` row, that text is the live text.
- **`TranslatedText` keeps today's meaning, for good:** the live text, or the waiting text on a row
  with nothing live; NULL when there is neither (after a reject or a withdraw on such a row). So
  the previous app revision can read every row, and no later step changes the column's meaning.
  The neighbouring columns keep today's meaning too (#1347):
  - "Empty" means NULL. The panel of rows with the same text, the `conflictsOnly` filter and the
    daily save budget keep testing `TranslatedText` for NULL.
  - `SubmittedById` is the author of the proposal whose text is in `TranslatedText`, and NULL when
    `TranslatedText` is NULL. A save on a row with a live text does not change it.
    - The list's "Tylko moje" filter (#1491) no longer reads this column. Since #1384 it lists the
      rows whose shown proposal (the waiting one when there is one, else the one sent back (#1345), else the
      live one) the caller
      wrote, newest written first. "Written" is the proposal's `WrittenAt`: a copy made by an
      approval keeps the time of the text it copies, so an approval does not move a row up: the
      order is by save time, as the #1491 decision of 2026-11-23 asked. The place of this order has a
      new tag, so an old "Tylko moje" place gets 400 (0.x, no shims).
  - `ApprovedById` is the approver of the live text. On a row with no live text it may keep an
    older value, as a `Draft` row does today, so the data export takes a translator's approvals
    from the proposals, not from this column (#1384).
  - A waiting change on an approved row does not show in the panel of rows with the same text: the
    panel reads `TranslatedText`, which holds the live text.
- **The deploy window (closed on 2026-11-30, #1497).** During the deploy of #1384, and after a
  rollback, the previous revision could still write the old way: its save wrote `TranslatedText`
  and set `Draft` with no proposal, its approve set `Approved` with no approved proposal, and its
  import changed the English and the status. So #1384 stamped every row it wrote itself
  (`Translations.ProposalStampAt` and `ProposalStampNeedsReview`), froze every row with Polish that
  something else had written (409 on save, approve and fill, no links, left out of „Poprawka czeka”
  and "Tylko moje", skipped by bulk approve), and planned a reconcile step (#1388) to put those rows
  in order. No row was ever written the old way: on 2026-11-30 a read-only count of rows out of step
  was 0 on prod and on staging, and the previous revision ran nowhere. So the reconcile step and its
  exception to the status rules never ran, and #1388 was closed as not needed. #1497 removed the
  freeze and the stamp writes, and the model no longer maps the two columns. They stay in the
  database until #1625 drops them, because the release before #1497 still maps them (ADR-0023 §3).
  What a rollback costs after #1497 is in "Change of 2026-11-30 (#1497)".

## Acceptance criteria

- [ ] Saving a text on an approved row leaves `polish.txt` unchanged and the row still counts as
      approved; the editor shows the live text and the waiting proposal.
- [ ] A reviewer or the admin approving someone else's waiting proposal makes it the live text and
      rebuilds `polish.txt`.
- [ ] Approving or rejecting a proposal that is no longer the waiting one returns 409 and changes
      nothing (except approve of an approved proposal other than the live one, which is a restore,
      approve of the live one on a row in "Do ponownego sprawdzenia", which is an approval again,
      and a repeat of the caller's own request that already took effect). An approve, a restore or
      an approval again from a page loaded before the row changed (a save, an approval, a reject, a
      withdraw or an import since) returns 409, unless it is a repeat of the caller's own request
      that already took effect.
- [ ] A repeat of the caller's own approve, restore, approval again, reject or withdraw that already
      took effect, with no later decision on the row since, answers 204 and changes nothing: no
      second history row, and a reject keeps its first reason. An approve from an old page whose
      live text the caller decided before the page was loaded is no repeat: it gets 409.
- [ ] Neither a reviewer nor the admin can approve or reject their own waiting proposal: the button
      is not shown, and a direct call is refused. A plain translator gets 403 on approve and
      reject.
- [ ] A reviewer or the admin who wrote a text that was live restores it, or approves it again
      after an English change, without a second person.
- [ ] A save that arrives while a proposal waits replaces it; the old one shows as "replaced" in
      the history.
- [ ] Rejecting needs a reason; the translator sees the reason in the editor, with the rejected text
      ready to edit, and finds the row with the "rejected" filter. No e-mail is sent.
- [ ] A row with no live text whose last proposal was rejected shows "Odrzucone" and the date of the send-back
      on the list until the next save, and it is in the "Nieprzetłumaczone" filter.
- [ ] A row whose live text stays while a newer proposal was rejected keeps its status and shows "Poprawka
      odrzucona" with the date.
- [ ] One submit in the send-back view sends back every row with a typed reason, each with its own. Own rows and
      rows no longer waiting are skipped and counted. One bad reason refuses the whole request.
- [ ] The author withdraws their waiting proposal: it shows as "withdrawn" in the history, the row
      has no waiting proposal, and nobody else can withdraw it.
- [ ] Every save of a new text adds a proposal; no proposal is ever changed except for its outcome.
- [ ] The database refuses a second waiting proposal for one translation.
- [ ] The editor shows the full history of a row with author, origin, Polish time and outcome, to
      every signed-in translator. A history entry of a kind the editor does not know shows as a
      plain line.
- [ ] A reviewer or the admin restores an approved proposal other than the live one in one action,
      and `polish.txt` reflects it. The restore shows in the history as a new approved proposal,
      and a waiting proposal stays waiting.
- [ ] An import that changes English adds no proposals; the row goes to "Do ponownego sprawdzenia",
      its live text leaves `polish.txt`, and approving the live text again puts it back when its
      marker count fits the new English.
- [ ] Approving a waiting or a live text with another marker count than the current English answers
      400 and changes nothing; bulk approve skips the row, counts it and approves the rest (#1524).
- [ ] Bulk approve approves only the proposals named in the request, whose texts the list showed,
      approves again the live text of rows in "Do ponownego sprawdzenia", and skips and counts the
      caller's own waiting proposals.
- [ ] The editor and the list post the proposal ids and the `UpdatedAt` they rendered: a test that
      changes the row between the render and the post gets the conflict message in the editor (when
      the fresh data has no `approve` link any more, the message that nothing is left to approve) and
      a skipped row in the list's summary, and nothing is approved.
- [ ] After the backfill, every row that had Polish, removed rows included, has exactly one proposal
      with that text and the origin "backfill", and a stamp, and `polish.txt` is byte-identical to
      the one before the migration, apart from the rows whose trailing line breaks the re-run of
      #1476's cleaning removed.
- [ ] A save on a row in "Do ponownego sprawdzenia" keeps the row in that status and its old Polish
      out of `polish.txt` until an approval.
- [ ] A row in "Do ponownego sprawdzenia" that loses its last Polish (a reject or a withdraw, with
      nothing live) becomes `Untranslated`, its `PreviousSourceText` is cleared, and it shows
      "Odrzucone" after a reject.
- [ ] A save whose text ends with line breaks, on a row whose English does not, stores the proposal
      without them (#1476).
- [ ] Save, approve and fill work on every row, whatever the two stamp columns hold, and bulk
      approve and the list filters treat every row the same (#1497).
- [ ] The previous app revision keeps working against the migrated schema (the N-1 proof,
      ADR-0024).
- [ ] Account erasure leaves proposals in place under "Usunięte konto"; the data export lists the
      translator's proposals.
- [ ] Integration tests against PostgreSQL cover save, approve, reject, restore, the conflict, the
      repeats, the withdraw, the author rule, the import path and the backfill. A
      test that plays a write of the previous revision, or writes one row twice, uses a clock that
      moves: a fixed clock would give two writes the same `UpdatedAt` and hide the case.

## Open questions

### Business decisions (owner)

None open.

### Business decisions (answered)

All answers below are the owner's, given on 2026-11-13.

- **The old English after a new translation (owner decision of 2026-11-29 on #1384, found in its
  review).** A save keeps a "Do ponownego sprawdzenia" row in that status, so `PreviousSourceText`
  does not move on to the English the new Polish was written for: Polish for English A, the English
  becomes B, a translator saves Polish for B, the English becomes C, and the editor's panel
  "Poprzednia wersja angielska" shows A next to the Polish for B. The owner accepted this („zrób co
  uważasz”, on the recommended answer). The wiki page `Mechanizm-diff` says so. An exact panel would
  need a new column (the English each proposal was written for) and is not planned.

- **Q2. Several proposals.** Option (a): a new save replaces the waiting proposal, and the old one
  goes to the history as "replaced". It stays visible there instead of disappearing. An AI draft
  (#1373) never replaces a waiting proposal of a person: the upload skips that row.
- **Q9 (b). Restoring your own version.** Allowed. A text that was already live may be restored by
  its own author, and the author may approve their own live text again after an English change.
  The author rule covers only text that has never been live.
- **Q1. A save never changes the game file.** Yes. The live text stays in `polish.txt` until a new
  proposal is approved. The wiki rule in `Mechanizm-diff` flips first, before any code.
- **Q3. How the translator learns about a rejection.** In the app only: the editor and the
  "rejected" filter. No e-mail for now.
- **Q4. What "Zatwierdzone" means.** Option (A): reviewed by a reviewer or the admin who is not the
  author, as the wiki says (`Wersje-systemu`, the point "Tekst zatwierdza ktoś inny niż jego autor"
  under "Wersje 1.x"). No "Sprawdzone w grze" mark and no preview file.
- **Q5. Who sees the history.** Every translator sees the history of every row.
- **Q7. Withdraw.** Yes. The author may withdraw their own waiting proposal, for example after a
  save by mistake. The proposal gets the outcome "withdrawn", and `WaitingProposalId` is cleared.
- **Q8. Rejected with nothing live.** The row shows "Odrzucone" on the list until the next save.
- **Q9 (a). Who may restore.** Reviewers and the admin, not only the admin. The reason is the
  owner's principle: the admin is never the only person who can do a routine step.
- **Who may reject.** A reviewer or the admin, never the author of the text (owner decision in
  #1345, 2026-11-13; wiki `Wersje-systemu`, the point "Tekst zatwierdza ktoś inny niż jego autor"
  under "Wersje 1.x").
- **Is the reason required.** Yes: a send-back needs a reason (#1345; the wiki: "odsyła je z
  powodem").
- **Does every approve and rejection go into the history.** Yes (#1345).
- **Q6. "Zapisz i zatwierdź" for the admin.** No. It would mean approving your own new text, and
  #1368 says nobody does that, the admin included.
- **Domain model.** `TranslationProposal` is an entity inside the `Translation` aggregate, reached
  through `WaitingProposal` and `LiveProposal` (owner decision of 2026-11-29, #1600, which replaced
  the separate aggregate root of 2026-11-13; see Contract → Domain).

### Changes of 2026-11-21 and 2026-11-22 (#1494)

The owner decisions made after 13 November, and the gaps the reviews of this spec found on
2026-11-21 and 2026-11-22:

- **Owner decisions this spec now follows.** The fifth status "Nie do tłumaczenia" and the admin's
  manual status change in the history (wiki `Mechanizm-diff`, #1421, #1422). The trailing line
  break rule on the domain side (#1476, 2026-11-18). The split of #1368: the Reviewer role and its
  limits first in #1488, the right to approve, reject and restore later in #1368 (2026-11-21). The
  author's right to restore and approve again a text that was already live, which the wiki
  `Wersje-systemu` states since 2026-11-21 (2026-11-13, #1368).
- **Changed from the text agreed on 2026-11-13.** A "Do ponownego sprawdzenia" row with nothing
  live and nothing waiting no longer stays in that status: it becomes `Untranslated`, because the
  wiki says that status means the Polish exists. The status section, the deploy window, the 409
  rules and the history path changed with it.
- **Design choices made in #1494, not owner decisions** (each checked twice by `/buddy`):
  - The history is one answer with more than one kind of entry, not a separate log for #1422 that
    the panel joins with the proposals: that would cost two requests per editor view and a merge
    in the client.
  - A repeat that already took effect answers 204, because a lost answer is the normal case of a
    retry. Stopping the website's retry for these writes was not taken: short server errors would
    reach the translator, who clicks again (ADR-0072, alternative I), and a double click would
    still give a 409.
  - The deploy window records which rows the new revision wrote (the stamp) instead of testing
    whether a row's text and status fit its proposals. The state test cannot see a same-text save
    on a backfilled "Do ponownego sprawdzenia" row or an approval again by the previous revision,
    and both change the history. A database trigger that marks the previous revision's writes was
    not taken: it adds hidden database logic and a later drop for a short window.
  - #1388 was never to publish a row the previous revision left unpublished, so the file would stay
    byte-identical and stale Polish could not come back. It was closed as not needed (see "The
    deploy window").
  - An approve carries the row's `UpdatedAt` that the page showed (2026-11-22, from the second
    review pass), and the repeat rules apply only when it changed. Without it, an old page restores
    an older text over a newer approval, and an old page or a retry approves a text under English
    nobody checked. Not taken: the id of the live proposal the page showed (it misses an import that
    changed the English), and an action flag or a separate restore endpoint (an old restore page
    could still restore over a newer approval). The cost: any write to the row, a translator's save
    included, makes an open reviewer page stale, and the reviewer reloads it.
  - A repeat in bulk approve is skipped and counted, as spec 0007 already skips an approved row, so
    its summary keeps its meaning after a retry.

### Change of 2026-11-24 (#1482)

- **A design choice made in #1482, not an owner decision.** A post that stays on the page loads
  the history after its write (Contract → History → Request budget). Loading the panel of rows
  with the same text on a GET only hid that panel after a refused save, and the owner reported it
  as a bug. Every editor form posts through one helper of the page, which loads these parts after
  the write when the post does not redirect. Loading them on every request, a post included, was
  weighed and not taken: it needs no helper, but every good save would pay one more request, the
  write would wait for the read, and a read that keeps failing right before the write could open
  the website's shared circuit breaker and get the save refused. (That last reason ended with
  #1549: each endpoint has its own circuit breaker now. The other two stand.) The cost of this
  choice is the rule that a new editor form posts through that helper.

### Change of 2026-11-28 (#1384)

- **`LiveProposalId` (owner decision of 2026-11-28).** `Translation` points at its live proposal as
  it points at its waiting one. Approve, the 204 repeat, the "Poprawka czeka" filter and "Tylko moje"
  compare ids, and nothing looks up "the approved proposal with the latest decision time". The cost was
  one more pointer that the previous revision left alone. ADR-0078 §2 records it.
- **The guard for "one waiting proposal" stays in the EF model (owner decision of 2026-11-28).** A
  deferrable constraint written only in a migration was weighed and not taken: "Wolę mimo wszystko by
  nie trzeba było zapamiętywać która migracja sql co customowego wprowadza, więc wolę explicit handler
  i konfig w EF". The partial unique index is declared in the EF configuration, and its name lives in
  `TranslationProposalIndexNames`. `TranslationProposalConflictExceptionHandler` answers a broken
  index 409 `Db.ConcurrencyConflict`. The rule now applies to every database rule (`CLAUDE.md`, EF
  Core). A deferrable exclusion constraint stays the fallback if EF ever stops ordering the two
  statements.
- **The label is „Poprawka czeka” (owner decision of 2026-11-28 on #1384).** It is a badge next to
  the status, and the status itself stays „Zatwierdzone”. The wiki page `Mechanizm-diff` has the
  label. Two choices of #1384, not owner decisions: the filter is an option of the list's status
  filter, right after „Zatwierdzone”, because one more checkbox moved the filter button to a second
  line at 1366 px (#1477); and a `Draft` row keeps the label „Wersja robocza”, because this spec's
  "waiting for review" is that status, not a new label.
- **The data export (owner decision of 2026-11-28).** It lists the proposals the translator wrote and
  the ones they decided, with the exact written-at and decided-at times, because a proposal records
  each person's own act. A copy made by an approval again shows the time its text was written, not the
  approval's. A backfill proposal shows no times, because its time is the row's last change, and a copy
  of one shows no written time for the same reason.
  The list of rows the translator approved stays, because a backfilled `Draft` row can keep an older
  approver with no approved proposal behind it. ADR-0032 has the sentence.
- **Three migrations, not one.** `AddTranslationProposals` adds the table and the nullable columns.
  `BackfillTranslationProposals` runs #1476's cleaning again, stops when a row cannot become a
  proposal (no author, no approver, another status, only whitespace), and backfills in one statement.
  It takes row locks and no table lock: a table lock asked for after its row locks deadlocked with a
  save of the previous revision that waited for one of those rows (a test pins it).
  `AddTranslationProposalPointerKeys` holds no row lock; it adds the two pointer keys and builds their
  indexes, and a save of the previous revision only waits for it (about 0.2 s; reads never wait). A
  write of the previous revision that locks many rows in another order (an import chunk, a bulk
  approve) can still meet the backfill's row locks; PostgreSQL then stops one of them and EF runs it
  again, so the runbook says not to import or bulk approve during this deploy. Measured on a local copy the size
  of prod: about 10 ms, 1.2 s (1.1 s of it the backfill of 13,990 rows) and 0.2 s. On 2026-11-28 prod
  had 13,990 rows with Polish (12,149 `Approved`, 1,841 `Draft`, none "Do ponownego sprawdzenia") and
  staging 39 (27, 9 and 3), and neither had a row the stop would refuse (a read-only count).
- **What the fill (#1593) writes.** A fill adds a waiting proposal on this row when the text changed,
  and one on each other row with the same English that has no approved translation (empty rows, and drafts
  since #1648, whose waiting proposal it replaces), with the origin "copy of an identical text" and a
  link to the proposal it copies: this row's new proposal, or the waiting or live proposal whose text
  the form showed. The fill compares the typed text with that shown text, so an unchanged fill adds
  nothing to this row and spends no overwrite on it. A fill never rebuilds the file.
- **Costs this release accepts.**
  - (Ended with #1589, "Change of 2026-12-24".) A save with the same text as the waiting proposal still
    added a proposal and spent an overwrite, and a plain „Zapisz” with the text in the game made the row
    show „Poprawka czeka” with that same text.
  - A waiting change on an approved row cannot be found by the search, which reads `TranslatedText`
    (the live text). The "Poprawka czeka" filter finds every such row.
  - After a new translation and one more English change, the panel of the old English keeps the
    English of the first invalidation (owner decision of 2026-11-29, under "Business decisions
    (answered)").
  - "Tylko moje" now scans the table: 43 ms for the first page and 41 ms for its count on the local
    copy, for an author who wrote every one of the 13,990 texts. "Poprawka czeka" uses the index on
    `WaitingProposalId` (1 ms). "Change of 2027-01-01" has the numbers on all 843,500 rows.
- **Duties the next tickets inherit.** #1368 changes the
  approve and bulk approve policies, and the link factory with them. #1345 and #1385 clear
  `WaitingProposalId` in their own write and never touch `LiveProposalId`. A ticket that adds an origin
  value or a column to the proposal reads "Contract → Domain" first: the enums are complete, the
  columns are not.
  - **#1345 and #1385, a row that loses its last Polish (added by #1421, 2026-12-24).** It becomes
    `Untranslated` (the status rules above), also when its English has nothing to translate: the wiki
    gives `NothingToTranslate` only in an import or by the admin. Such a row is then back on the
    translators' list, where its text cannot be translated. On 2026-12-24, 534 live rows on prod had Polish and an
    English that matches the rule. **Answered on 2026-12-28 (#1345, for #1385 too):** it stays `Untranslated`,
    shown as "Odrzucone" after a reject, like any other row. So the step of #1822 leaves a sent-back row alone.

### Change of 2026-11-30 (#1497)

- **The deploy window is closed.** No row was written the old way (0 rows out of step on prod and on
  staging, 2026-11-30), so #1388 was closed as not needed (owner decision on #1388), and #1497
  removed the freeze and the stamp writes. Save, approve, fill, bulk approve, „Poprawka czeka”,
  "Tylko moje", the panel of rows with the same text and the links treat every row the same. The
  error code `TranslationEntity.OutOfStep` is gone (0.x, no shims). The two stamp columns stay in
  the database until #1625 drops them.
- **A rollback to a release without #1497 freezes rows there (owner decision on #1497: accepted).**
  Such a release (one with #1384 and not #1497) still tests the stamp, and since #1497 no release
  moves it. So it treats every row with Polish that a release from #1497 on changed in any way (a
  save, an approve or a bulk approve, a fill, an import that changed its English, a removal or a
  restore) as out of step, and the set grows with every write. Nothing heals these rows except
  moving forward, and they stay out of step in that release for good. CD's own rollback after a
  failed deploy counts too: the box has no 0%-traffic candidate, so users can save in the minutes
  before the smoke. The operator rules are in the runbook ("What `deploy.yml` does").
- **Never roll back below #1384 once #1497 runs.** Such a release writes texts without proposals,
  and since #1497 nothing catches it: on a row with an approved text its save leaves a draft whose
  text is not the live proposal, and the next save on the newer release marks the row approved with
  that text, which the next rebuild puts into the game.
- **Set-based writes.** The deploy-window reason that kept every write to `Translations` going
  through `Translation` is gone. #1372 and #1373 keep the set-based bulk paths ADR-0078 §5 decided
  for them. Any other shortcut around the aggregate still needs a measured bottleneck (`CLAUDE.md`,
  "The domain model stays whole").

### Change of 2026-12-24 (#1524)

An import can change the number of `<--DO_NOT_TOUCH!-->` markers under Polish that already exists,
and the approve did not look at it. Now it refuses such a text with the save's code, and bulk approve
skips and counts the row (owner decision of 2026-12-22, wiki `Mechanizm-diff`; the decision and the
options it dropped are in the ADR-0043 amendment of 2026-12-24). The bulk answer keeps its one total,
`skipped`. In the editor the refused text is usually the one in the text field, so the sentence of a
refused save fits. It does not fit when the refused text is the old live one and a newer text waits:
the field shows the newer text, so the editor has its own sentence there.

### Change of 2026-12-24 (#1589)

- **A save names the text it replaces (owner decision of 2026-11-27, in the ticket).** When someone saved
  the row after the page was loaded, the save is refused, the translator sees the other person's text, and
  their own text stays in the field. "Someone saved" means that the Polish the row shows changed: the
  waiting proposal, else the live text. An approval, or an import that changes the English or the status,
  never refuses a translator. The HTTP side is in the ADR-0040 amendment of the same date.
- **The second press saves.** After the refusal the page carries the tag of the text it now shows. The next
  press checks the slips again, as after any refused save (#1571).
- **A save of the text the row already shows changes nothing.** The rule is the ticket's, not a quote of the
  owner, and it names no status. Visible effects: „Zapisz” with an unchanged text on an approved row no
  longer makes „Poprawka czeka”, and on a "Do ponownego sprawdzenia" row it leaves no proposal and no trace
  of who pressed it. The reviewer approves such a row without it. The page still says „Tłumaczenie
  zapisano.”; #1886 asks the owner what it should say. The decision of 2026-11-25 on #1384 only
  said that no such rule comes before that ticket.
- **Back in the browser.** Chromium gives a typed text back after Back, but it never gives back a hidden
  field, so an old text could stand next to the tag of a newer one. The editor's save form therefore starts
  with a field whose name holds the tag. Chromium then gives the text back only while the row still shows
  the same Polish. When the Polish changed, the field shows the current text and the typed one is gone, as
  a link inside the site already drops it (#1585). A browser test pins both halves in Chromium. A trial on a
  small page with the same fields showed the same rule in Playwright's WebKit, the engine of Safari, while
  Firefox gives nothing back from a page sent with `no-store`, as the editor is. The list needs nothing: its
  cell shows the current text right above the field.
- **A page can name the wrong person.** A page the browser brings back whole, or one whose answer was lost,
  carries the tag from before the translator's own save. A changed text is then refused with „Ktoś zapisał…”
  about their own save. One more press saves. Accepted.
- **Two saves in the same split second** still end in a 409 for the second one, from the row's `xmin`. Its
  sentence tells the translator to refresh the page (#1887).
- **Duty of #1345 and #1385.** A reject and a withdraw change the text the row shows, so an open page gets
  this refusal, and the current text can be empty. „Ktoś zapisał ten wiersz…” is then not exact: choose the
  sentence in that ticket.

### Change of 2026-12-26 (#50)

- **The history and the restore are built.** The endpoint, the rel and the panel follow "Contract →
  History". The page size is 20. Until #1368 only the admin gets the restore's link.
- **The marker rule covers a restore.** The owner decided on #1524 (2026-12-22) that an approve refuses
  Polish whose number of `<--DO_NOT_TOUCH!-->` markers differs from the current English. A restore is
  the same request, so the one check in `Translation.Approve` covers it too.
- **What a history entry says about a copy.** A restore and an approval again name the time of the
  version they copy (`copiedFromCreatedAt`), because the history gives its versions no number. A copy of
  a backfilled text names none, because that time is only approximate, and neither does a copy of an
  identical text, whose copied proposal is in another row's history.
- **„W grze” means the game file.** The history and the editor call the live text „W grze” only on an
  approved row that the game still has. On a row in "Do ponownego sprawdzenia" and on a removed row it is
  „Poza grą”. The website tells a removed row by the `upsert` link it no longer has.
- **No button on the version that is back.** After a restore, the version whose copy is in the game gets no
  restore button in the editor: a click could change nothing. The API still links it, by the rule above.
- **A restore and an approval again copy the stored text as it is.** They do not remove a trailing line break
  or a character no text of the game uses: every path that stored the text did that already (#1476, ADR-0043
  amendment of 2026-12-13), and prod held no such text when it was measured.
- **What a restore cannot bring back.** Only a text that was approved once. A waiting text that a newer
  save replaced was never in the game: it stays in the history as "replaced", and a translator copies
  it from there and saves it again.
- **The editor's restore post.** It reads the history before its write, because the address of the
  restore is there. When the history cannot be read, or the row offers none, the post sends nothing and
  the page says so. A refused restore has its own sentences.

### Change of 2027-01-01 (#1345)

- **The send-back is built, for one text and for many.** The endpoints, the rels and the answers follow "Contract".
  Until #1368 only the admin sends a text back.
- **Owner decisions of 2026-12-28.** (1) A row that loses its last Polish and has nothing to translate becomes
  `Untranslated`, shown as "Odrzucone". The same holds for #1385. (2) A sent-back row with nothing in the game stays
  in "Nieprzetłumaczone", with the label "Odrzucone" and the date of the send-back. The 14 days of the wiki
  (`Zasady-tłumaczenia`, point 4) count from that date, and the website reserves the row for nobody. (3) A row whose
  approved text stays keeps its status and shows "Poprawka odrzucona" in the place of "Poprawka czeka". The same
  holds for a row in "Do ponownego sprawdzenia" with an approved text. (4) The bulk send-back is a view of the list of
  its own, with no ticks.
- **The row points at the text that was sent back** (`RejectedProposalId`, ADR-0078 §2). Every label, the filter
  and "Tylko moje" read that pointer. A new save ends it, and so does any approval, a restore included. Its one other end
  is an exception to Q8: an import whose new English has nothing to translate, because such a row takes no text.
- **The author's editor starts with the sent-back text**, and the reason and the date stand above the field. The live
  text, when there is one, stays above them. The tag of a save still names the row's own Polish, without the
  sent-back text (#1589).
- **The sentence of a stale save is neutral now** („Tekst tego wiersza zmienił się po otwarciu strony.”), because a
  send-back changes the row's text too. That was the duty #1589 left here.
- **A reject never touches the game's file**, so it starts no rebuild. It changes a number on the home page, so it
  asks for a new count.
- **"Tylko moje" keeps its speed.** Measured on a local copy with 843,500 rows and 33,265 proposals, with the SQL
  that EF sends: for an author who wrote 32,660 texts the first page takes 102 ms and its count 83 ms (101 ms and
  102 ms before this change), and about 1 ms for an author of 205 texts. On a quarter of a CPU the first author
  waits about 2 s for both, before and after the change.
- **Costs this release accepts.**
  - A copy into identical rows (#1587) can bring a rejected text back in one click, because a sent-back row with
    nothing live counts as empty. The website blocks nobody, and a reviewer sees the text again.
  - Saving the live text on a row with "Poprawka odrzucona" writes nothing (#1589), so the label stays until another
    text is saved or a text is approved.
  - The list shows no reason, only the label and the date, so "Edytuj tutaj" can save without reading it.
  - An import that changes the English keeps the sent-back text, with no sign that it was written for the old
    English (#1906 has that class of problem).
  - The search reads `TranslatedText`, so it does not find a sent-back text with nothing live. The filter does.
  - When two reviewers send the same text back, the first reason stays. The editor says so to the second one and
    shows their reason to copy.

### Empirical (answered)

- **Does the `||` format change?** No. One Polish text per key, as now; only the choice of text
  changes. Source: `PrecomputedTranslationFileProjector.RebuildAsync`, README "Translation file
  format".
- **Does the patcher change?** No. The digest is still computed from the current English at build
  time (ADR-0047).
- **Can a reviewer approve a text they did not see today?** Yes. `ApproveTranslation` takes only the
  row id; the `xmin` token protects the save, not what the admin saw.
- **Can a translator pull approved texts out of the game today?** Yes. `UpsertTranslation` sets
  `Draft` on an approved row and schedules a rebuild (`wasApproved`), so the row leaves the file.
- **Does an import touch Polish?** No. `TranslationDiffService` only plans the change, and
  `Translation.ApplySourceChange` changes the English and the status only.
- **Does the website retry a write?** Yes. A JSON write is sent up to two more times after a 5xx
  answer or a timeout (`HttpClientsDependencyInjectionExtensions.MayRetry`,
  `MaxRetryAttempts = 2`); only a file upload and a password confirmation are never retried.
- **Does every write of the previous revision move `UpdatedAt`?** Yes. Every write method of
  `Translation` sets it, and nothing writes `Translations` with set-based SQL today; new rows come
  through `COPY` (`BulkTranslationInserter`).

## Assumptions

- One language (Polish) and three roles (Translator, Reviewer, Admin). #1488 adds the Reviewer
  role; a reviewer may approve, reject and restore from #1368 on.
- #1368 depends on #50 and #1345, which this spec covers: the owner wants the history before more
  people can approve. So the first implementation tickets land while only the admin approves,
  rejects and restores, although the Reviewer role exists from #1488. The rules are written for
  three roles; #1368 changes the policy from Admin to Reviewer or Admin.
- Proposal rows are small (most texts are short). Measured in #1384 on a local copy the size of
  prod (792,500 rows, 13,990 with Polish of 43 bytes on average): the backfill makes 4.1 MiB of
  proposals with their indexes, and 1000 saves add about 0.36 MiB of proposals and 0.07 MiB to
  `Translations` after a vacuum.
- The column names in "The deploy window" are the ones #1384 uses.
- The wiki is updated with the verdicts before any code (wiki-first rule), starting with the
  `Mechanizm-diff` rule that Q1 flips. Until that change reaches prod, the wiki marks the new rule
  as coming with the ticket that ships it. ADR-0078 records the model.
