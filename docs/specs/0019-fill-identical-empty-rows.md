# Spec 0019: Save one text in every row with the same English and no approved translation

- **Status:** Implemented
- **Date:** 2026-11-27, changed 2026-12-24 (#1648: the copy also goes into drafts; before that it filled
  only empty rows, as the file name still says)
- **Author:** Claude Opus 5.5, from the owner decisions in #1587 (body and gate comment); Claude Opus 5.6
  for #1648
- **Ticket:** #1587, #1648
- **Related:** #378 (TP-01, the full copy feature this is the first step of), wiki `Wersje-systemu`
  ("Wersje 1.x: praca tłumaczy", 2026-11-27 and 2026-12-05), ADR-0040 (amended here), ADR-0072 (amended here),
  ADR-0078 §5 and spec 0014 (writes go through `Translation`), spec 0018 (the editor's save row),
  #1347 (the panel of identical rows), #1489 (slip warnings), #1437 (placeholder count), #1384, #1421,
  #1571, #1588, #1589

## Business context

Many game texts repeat word for word in dozens or thousands of rows ("Talk to Langhár" in 41 rows,
"Wooden Spear" in 45, "Interrupted!" in 1,720). A translator who has the Polish for one of them still
opens and saves every other row by hand. On 26 November 2026 a translator pasted one text into about 40
rows and asked on Discord for a way to do it in one go. On prod, rows that repeat an identical English
text hold about 285,000 saves that a copy makes unnecessary.

The first version filled only empty rows. A translator who wanted one text in a whole group still had to
open and save each draft by hand. On 5 December 2026 prod had 523 drafts in 121 groups of identical texts,
up to 66 in one group (#1648).

## Goal

From the editor, a translator saves the typed text in this row and in every other row with the same
English that has no approved translation, in one click: empty rows and drafts, whoever wrote them. Each
copy waits for approval like any other save.

## In scope

- A new endpoint `POST /api/v1/translations/{id}/fill-identical` with its own rel `fill-identical`.
- The count of identical rows to fill and the `fill-identical` link on the panel of identical rows.
- A button „Zapisz we wszystkich identycznych (N)” in the editor's save row, with a slip check before it
  sends anything.
- One permit of the daily save budget per saved row, and one overwrite permit per replaced draft
  (ADR-0072 amendments of 2026-11-27 and 2026-12-24).

## Out of scope

- An automatic copy, a copy over approved rows, one approval for the whole group: all stay in #378.
- The button on the translation list (owner decision: the editor only).
- Holding back texts that #1421 will mark as "nothing to translate" (owner decision 1 of the gate).
- A change to „Zapisz”, „Zapisz i następny” or „Następny”.

## Owner decisions

From the ticket body (2026-11-27):

- A first step now, in 0.x, before #378.
- Copies go only into rows with no Polish text. The button never changes a row that has Polish. (Changed on
  2026-12-05, below: drafts too.)
- The button works for a text of any length.
- The button lives in the editor, next to the panel of identical rows.
- Each copied row counts as one save in a plain translator's daily limit. When the copy does not fit,
  the whole save is refused with the usual limit answer, and the typed text stays. The admin and a
  Reviewer have no limit.
- The copy is its own endpoint with its own link, never an option on the normal save. The rule reaches
  past this ticket, so ADR-0040 carries it as an amendment.

From the gate comment (2026-11-27):

1. Texts that #1421 will mark as "nothing to translate" are not held back. A row filled that way keeps
   its Polish, and #1421 will not give it its status. The owner accepts that.
2. The fill button checks the typed text for slips first, with the same checks as the slip warnings
   (#1489). With no slip it saves at once. With a slip it saves nothing, keeps the text, and shows the
   warnings, the line „Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.” and a button
   „Zapisz we wszystkich mimo to”, which fills the rows with the text as it stands. „Zapisz” keeps
   today's behaviour until #1571 changes it.

From the ticket body of #1648 (2026-12-05; the wiki page `Wersje-systemu` says the same):

1. **Which rows.** Empty rows and drafts („Wersja robocza”), by any author. Approved rows (with or without
   a waiting correction), rows in „Do ponownego sprawdzenia” and removed rows never change. A draft that
   already holds exactly the typed text is skipped: no write, no permit.
2. **Daily limit.** For a plain translator, a copy into a draft takes one save permit and one overwrite
   permit. The admin and a Reviewer have no limit, as before.
3. **Words.** The button keeps its label and one number N (empty rows + drafts). The messages say
   „wiersze bez zatwierdzonego tłumaczenia” in place of „puste wiersze”.

## Business rules & edge cases

- **Identical** means the same English text and the same `ArgsOrder` and `ArgsId`: the triple that
  `SourceHash` covers. A different grammar mark is a different text (`Wooden Spear[E]` and
  `Wooden Spear[n]`). The panel's list still matches on the English only, as it does today.
- **A row to fill** is a live row (not removed by a game update) with no approved translation: its status
  is `Untranslated` (no Polish) or `Draft` (Polish nobody approved yet, whoever wrote it). An approved row,
  also one with a waiting correction, and a row in „Do ponownego sprawdzenia” are never filled.
- **N** counts every identical row to fill except this one, not only the 50 rows the panel shows. It counts
  every draft, also one that already holds this row's text: the panel cannot know what the translator will
  type. So after a fill the button stays, with the same N. The server finds the rows again at the moment
  of the save; the client never sends a list of rows.
- **A draft that already holds the text** is left out of the fill: no new proposal, no permit, and the
  filled count does not include it. The comparison is exact and uses the text as the save stores it.
- **A replaced draft** stays in the proposal history as replaced. The row stays a draft, with the copy as
  its waiting proposal and the person who pressed the button as its author.
- **This row** is saved only when the typed text differs from its stored Polish. The comparison uses
  the text as the save stores it (without the characters no text of the game uses, ADR-0043, and with
  trailing line breaks removed for this English, #1476), compared
  exactly. So pressing the button with an unchanged text on an approved row keeps it approved, spends
  no overwrite and starts no rebuild.
- **Nothing to do.** When this row is unchanged and every row to fill already holds the text, or there is
  no such row, the answer is a success with no write and no permit.
- **One action.** The permits, this row and every copy are one action: every row gets the text or
  none does. A parallel save or approve on one of those rows gives the usual 409, and no row changes. A
  row approved between the page load and the press is not a row to fill any more. A row that got a draft
  in that time is one, and the copy replaces that draft.
- **Checks.** The length check and the placeholder count check (#1437) run once, on the typed text.
  Every copy has the same English, so they hold for every copy. A removed row answers 422, as the save
  does.
- **Save budget (ADR-0072 amendments).** A plain translator spends one permit per saved row: the filled
  rows, plus one when this row changes. A permit is an overwrite for each replaced draft, and for this row
  when it replaced Polish. When the permits do not fit either limit, the answer is
  `Translations.SaveBudgetExhausted` (or `Translations.OverwriteBudgetExhausted`), every permit is handed
  back and no row changes, the empty rows of the group included. A fill that cannot fit is refused on two
  counts (its rows to fill and the account's window) before it loads a row or writes a permit, so a refused
  fill stays cheap however large its group. A fill that fails after its permits were taken (a 409, a
  database error) hands every permit back too.
- **A text that was sent back (#1345).** A row whose only text was sent back counts as an empty row, so a copy
  fills it, and the copy can be the very text that was rejected. Accepted: nobody blocks a row, and the copy waits
  for a reviewer like every other save.
- **Game file.** A copy never starts a rebuild: an empty row and a draft are not in the file, and a copy is
  not approved. Since #1384 no fill starts one: a changed text on an approved row is a waiting proposal,
  and the approved text stays in the file (spec 0014).
- **Log.** One Information line per fill: the account, the row, the number of filled rows and how many of
  them were drafts. Its text starts with neither alert prefix (`Translation save budget:`,
  `Translation overwritten:`). One overwrite line (`Translation overwritten:`) is written per replaced
  draft, and one for this row when it replaced Polish, all after the commit. A fill refused before it spent
  anything writes an Information line too (`Identical rows fill refused:`), with the numbers of the budget
  that refused it, not the budget Warning.

### Editor

- The button „Zapisz we wszystkich identycznych (N)” is the last button of the save row. It shows only
  when the panel carries the `fill-identical` link, and N comes from the panel. It is never in the
  „Zapisz ponownie” recovery form.
- **Slip stop.** On a press, the editor checks the typed text with the slip checker first, with no
  request. With slips it sends nothing and stays on the row: the typed text stays, the line „Tekst nie
  jest jeszcze zapisany. Popraw go albo zapisz mimo to.” sits right above the slip warnings (drawn once),
  and the save row gets „Zapisz we wszystkich mimo to”, and, for a changed text, „Zapisz mimo to”, which
  saves this row alone (#1571). Each button carries its own `SaveAction` value (`fill-anyway`,
  `save-anyway`), never a hidden field, so a later press of the plain fill button checks again. The stop
  is a warning (yellow). „Zapisz” stops on slips the same way since #1571, and its stop offers both „mimo
  to” buttons too while the panel carries the link, „Zapisz we wszystkich mimo to” before the fill
  button.
- **The link.** With no slip (or after „mimo to”), the editor reads the panel and posts to the href of
  its `fill-identical` link. The fill button needs the link, so this read comes before the write; it is
  the post's only panel read, unless the outcome is unknown (below). When the panel has no link any
  more, no row to fill is left, so the rule above applies to this row alone: a changed text goes through
  the plain save, which writes what the fill would, and an unchanged text writes nothing. The page then
  shows the N = 0 line below. When the panel cannot be read, nothing is saved, the page says „Tekst nie
  jest jeszcze zapisany.” (for the stored text: „Tekstu nie wpisano jeszcze w wiersze bez zatwierdzonego
  tłumaczenia.”) and the panel's own failure line shows. When the row itself cannot be loaded, nothing is
  saved and the recovery form says so.
- **The slip stop reads the panel too.** The stored text stops only when the fill would write another row.
  When every row to fill already holds it, or no such row is left, nothing would be written, so the page
  shows the N = 0 line instead of a stop. That is the case of a second press after „Zapisz we wszystkich
  mimo to”. The panel says how many rows to fill hold another text than this row's form shows, so the page
  knows this for a group of any size. While at least one row holds another text, the stored text stops, and
  the only „mimo to” button is „Zapisz we wszystkich mimo to”. With no fill link and a changed text the page
  shows the stop's line, „Nie ma już wierszy bez zatwierdzonego tłumaczenia z tym samym tekstem angielskim.”
  and „Zapisz mimo to” (#1571: „Zapisz” would stop again). When the panel cannot be read on a slip stop, a
  changed text gets the stop's line and „Zapisz mimo to”, and the stored text keeps „Tekstu nie wpisano
  jeszcze w wiersze bez zatwierdzonego tłumaczenia.” with no „mimo to”: a save of an unchanged text would
  change nothing (#1589).
- **Success.** The editor redirects to the same row (spec 0018's address) and shows, only on that GET:
  (N here is the number of rows the fill wrote; a skipped draft is not in it)
  - this row saved, N ≥ 1: „Tłumaczenie zapisano. Ten sam tekst wpisano też w N wierszach bez
    zatwierdzonego tłumaczenia z tym samym angielskim tekstem.” (N = 1: „w 1 wierszu bez zatwierdzonego
    tłumaczenia”);
  - this row unchanged, N ≥ 1: „Ten sam tekst wpisano w N wierszach bez zatwierdzonego tłumaczenia z tym
    samym angielskim tekstem. Ten wiersz już go miał, więc się nie zmienił.”;
  - N = 0 and the panel has no fill link: „Tłumaczenie zapisano. Nie było już wierszy bez zatwierdzonego
    tłumaczenia z tym samym tekstem angielskim.”, or, when nothing was written, „Nie było już wierszy bez
    zatwierdzonego tłumaczenia z tym samym tekstem angielskim. Ten wiersz już miał ten tekst, więc nic nie
    zapisano.”;
  - N = 0 in every other case (the link is there, or the panel or the row cannot be read): the rows left
    are drafts that already hold the text, so „Tłumaczenie zapisano. Pozostałe wiersze, które wypełnia
    „Zapisz we wszystkich identycznych”, już miały ten tekst.”, or, when nothing was written, „Wszystkie
    wiersze, które wypełnia „Zapisz we wszystkich identycznych”, już miały ten tekst, więc nic nie
    zapisano.”. Both name the button, because the panel also lists rows it never fills (other args, „Do
    ponownego sprawdzenia”).
  The panel then shows the copied rows with their new Polish. A success line in the address never shows
  on a post that stays on the page.
- **Refusal.** The typed text stays. When someone saved this row after the page was shown, no row changes,
  and the page shows the save's message, the current text under „Teraz w wierszu:” and its tag (#1589). As
  after any refusal there is no „mimo to”, so the next press checks the slips again. `Translations.SaveBudgetExhausted` shows „Kopia do N wierszy nie
  mieści się w dziennym limicie zapisów. Sam ten wiersz możesz zapisać przyciskiem „Zapisz”.” (N = 1:
  „Kopia do 1 wiersza…”). N there is the number of rows the copy would write: for the stored text, the
  drafts that already hold it are not in it. Every other refusal (the overwrite budget, a 409, a 400)
  shows its usual text. A server error or a timeout can come after the commit, so it adds „Nie wiadomo,
  czy tekst zapisano.” and reads the panel again; „Panel niżej pokazuje wiersze po tej próbie.” follows
  only when that read works. While the outcome is unknown, the fill may still be running, so that page
  offers no fill button. A failure the website made before the request left (a connection that was never
  made) adds no such line.
- **Requests.** The website never retries a fill and never counts it toward the circuit breaker: each
  attempt would spend N + 1 permits, and a retry after a committed fill would report "nothing to write"
  for a fill that worked. It gets the long time limit of an upload (5 minutes).
- **Phone.** At 390 px every button of the save row stays inside the form with its label on one line,
  with a five-digit N and on the stop page's six buttons, „Zapisz mimo to” included (spec 0018's rule).

## Contract

- **Trigger:** `POST /api/v1/translations/{id:guid}/fill-identical`, rel `fill-identical`, policy
  `RequireTranslatorRole` (the save's). The link sits on `SameSourceTextTranslationsResponse`, only when
  `FillableIdenticalCount ≥ 1`; `ILinkFactory` replays the policy. It is not in the discovery document.
- **Input:** `FillIdenticalTranslationsRequest(string TranslatedText)` and this row's `translatedTextETag` in
  `If-Match` (#1589); the endpoint maps both to `FillIdenticalTranslations.Command`.
- **Output:** `200` with `FillIdenticalTranslationsResponse(TranslationDetailResponse Translation, int
  FilledCount, bool TranslationSaved)`. `TranslationSaved` says whether this row was written.
- **Errors:** the save's: 400 (`Translations.Validation`,
  `TranslationEntity.TranslatedText.PlaceholderCountMismatch`), 403, 404 (`TranslationEntity.NotFound`),
  409 (a parallel change), 412 (`Translations.StaleText`), 428 (`Translations.TextTagRequired`), 422 (`TranslationEntity.CannotEditRemoved`, and since #1421
  `TranslationEntity.CannotEditNothingToTranslate`), 429
  (`Translations.SaveBudgetExhausted`, `Translations.OverwriteBudgetExhausted`).
- **Panel:** `SameSourceTextTranslationsResponse` gains `FillableIdenticalCount` (named
  `EmptyIdenticalCount` until #1648), `FillableWithOtherTextCount` (since #1648) and `Links`.
- **Files touched:** none. No migration.

## Acceptance criteria

- [ ] On a row whose English is in N other rows with no approved translation, the button writes the typed
      text into all of them in one action, and each copy is a draft waiting for approval. A draft that
      already holds the text is not written and spends no permit.
- [ ] A replaced draft stays in the history as replaced, whoever wrote it.
- [ ] Approved rows (with or without a waiting correction), removed rows, rows in „Do ponownego
      sprawdzenia”, rows with different args and rows with a different grammar mark never change.
- [ ] An unchanged text on an approved row keeps it approved, takes no overwrite permit, starts no
      rebuild, and fills the other rows.
- [ ] A plain translator spends one permit per saved row and one overwrite permit per replaced draft; a
      fill that does not fit either limit changes no row and leaves no permit; the admin and a Reviewer are
      not limited.
- [ ] One `Translation overwritten:` line per replaced draft, none for a fill that failed.
- [ ] A 409 changes no row and leaves no permit; a lost commit answer counts as a success.
- [ ] A row approved after the page load is not touched and the count is the real one; with no row to fill
      left the row alone is saved (if changed) and the message says so.
- [ ] When the rows left already hold the text, the message says that, never that no row was left.
- [ ] The game file does not change because of a copy.
- [ ] The panel's link is absent when N is 0, for a removed row and for a caller without the role.
- [ ] The editor's slip stop, „mimo to”, success, limit and "unknown" lines behave as above.
- [ ] The website never retries a fill and gives it 5 minutes.
- [ ] At 390 px the save row keeps every label on one line, with N = 14000 and on the stop page (six
      buttons since #1571).
- [ ] A fill of about 14,000 rows is timed locally, and the time is in the PR.

## Duties for #1571

Done in #1571, as "Editor" above says. #1571 moves the slip check before „Zapisz”. This ticket already
does it for the fill button. When #1571 lands, use one stop for both: the same line, the same yellow box,
and „Zapisz mimo to” next to „Zapisz we wszystkich mimo to” only when the fill link is there. The two
„mimo to” values differ from `next`, `skip`, `fill` and each other.

## Duties for #1588 and #1589

Done in both. #1588 moves the normal save to the row's own address. Whichever ticket lands second keeps the shared
save steps (`TranslationSaveBudgetGate`) as the one place for the budget and the overwrite log. #1589
refuses a save when the row changed after the page was loaded: the fill takes the same check for this
row only; the copies keep this spec's rule for rows that changed in the meantime ("One action": an
approved row is left alone, a draft is replaced).

## Duties for #1384

Done in #1384 (spec 0014, "Change of 2026-11-28"): each write is a waiting proposal, and each copy has
the origin "a copy of an identical text" and a link to the proposal it copies. The fill compares the
typed text with the text the form shows (the waiting proposal, else the live text), never rebuilds the
file, and answered 409 before any permit on a row the previous app revision wrote, until #1497
removed that freeze. It writes every row through `Translation` (load, change, save). #1497 removed the
deploy-window reason against a set-based `UPDATE` of `Translations`, but a shortcut around the
aggregate still needs a measured bottleneck (`CLAUDE.md`, "The domain model stays whole").

## Duties for #1421

Done in #1421. It gives its status only to rows with no Polish, so a row filled by this button keeps its
Polish (owner decision 1). A row with that status is not a row to fill: the fill query and the panel's
count name the two statuses they take, so a new status is left out with no extra line. The panel and its
other numbers leave such a row out too, and the panel of such a row is a 404.

## Open questions

None. The owner answered both gate questions on 2026-11-27, and the rules of #1648 on 2026-12-05.

## Assumptions

- The sentences the tickets do not give (in #1587: this row unchanged, no empty row left, the "unknown"
  line, the recovery line, the N = 1 forms; in #1648: the two "already had this text" lines) are written from
  the tickets' own sentences.
- With no link on the fresh panel, a changed text goes through the plain save: for this row it writes
  exactly what the fill would (a draft of the caller, one permit, an overwrite only when the row had
  Polish), and the ticket asks for this row to be saved when no row to fill is left.
- The button keeps the ticket's label; only the phone CSS changes so it fits.
- The slip check also runs when the text is unchanged: the owner's answer names no exception, and „mimo
  to” keeps it from being a dead end.
- Handing permits back on a failure is for the fill only; the normal save keeps ADR-0072 §4.
