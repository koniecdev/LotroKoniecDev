# Spec 0018: Save and open the next row

- **Status:** Implemented
- **Date:** 2026-11-25
- **Author:** Claude Opus 5.5, from the owner decisions on #1490
- **Ticket:** #1490; #1585 (2026-11-27) adds „Następny”, which opens the next row without a save; #371
  (2026-12-30) adds the catalog entry as a second place to go on in
- **Related:** ADR-0077 (the place and `after` contract), #1452 (the list state in the editor's address),
  #1489 (the warnings), #1493 (the list's inline save), #1384 (proposals, which changes the "Tylko moje"
  order), #1569 (a second click in the browser), #1571 (the slip check before the save, which extends
  this button), #1538 (every text box drops a first line break; this ticket fixes the save form's),
  ADR-0039 §6 and #1476 (line breaks at the end),
  ADR-0040, ADR-0041, ADR-0044, ADR-0072

## Business context

A translator works through a list: a search, a status filter, page after page. After every save they go
back to the list and open the next row by hand. With #1452 the way back keeps the list, but it is still
two clicks and a page load for every row, hundreds of times a day.

## Goal

From the editor, the translator saves a row and lands on the next row of the same list in one click.

## In scope

- A second button, „Zapisz i następny”, next to „Zapisz” in the editor.
- A third button, „Następny”, after „Zapisz i następny”: it opens the next row and saves nothing (#1585).
- A "place" for each row of the translation list and a new list option, `after`, that returns the rows
  after a place (ADR-0077).
- One shared rule for removing line breaks at the end of the Polish.

## Out of scope

- The list's inline save (#1493) gets no "next".
- The recovery form, which the editor shows when the row cannot load, keeps only „Zapisz ponownie”.
- Blocking a second click in the browser: #1569.
- A „Poprzedni” button: `after` goes forward only, and the owner kept the API as it is (#1585).
- The links to the previous, the next and the next untranslated text of a catalog entry: spec 0008, "Editor
  integration".

## Owner decisions

From the comments on #1490 of 2026-11-24 17:41 UTC and 2026-11-25:

- „Zapisz” keeps working as today: it saves and stays on the row.
- „Zapisz i następny” opens the row that came after the saved one in the same list: the same search,
  match, status, „Tylko rozbieżne”, „Tylko moje” and page size. After the last row of a page it opens the
  first row of the next page. After the last row of the whole list it goes back to the list.
- The list API gives each row an opaque place in its own order, and gets one new option, "rows after
  this place". The API also says which page the next row is on (Q1 (a)).
- A row opened with „Otwórz” from the panel of rows with the same English has no „Zapisz i następny”
  (Q2).
- An unchanged text is not saved: the button just opens the next row (Q4). "Unchanged" means that the
  field equals the text the form showed, after the save's trimming of line breaks at the end (decision
  of 2026-11-25). An empty field on an untranslated row stays a failed save.
- The wording (Q3):
  - On the next row: „Poprzednie tłumaczenie zapisano.”
  - On the list after the last row: „Tłumaczenie zapisano. To był ostatni wiersz tej listy.”
  - When the save worked but the next row cannot be read: the translator stays on the saved row with
    „Tłumaczenie zapisano.” and „Nie udało się otworzyć następnego wiersza. Spróbuj jeszcze raz albo
    wróć do listy.”
  - None of these lines shows after a failed save.

From the body of #1585 (2026-11-27):

- „Następny” is a third button in the save row, right after „Zapisz i następny”:
  `[Zapisz] [Zapisz i następny] [Następny]`. It was chosen over a „Następny →” link in the page head.
- Typed text that is not saved is dropped without a warning, as „← Wróć do listy” drops it. There is no
  stop and no "go on without saving" step.
- There is no „Poprzedni” button, so the translation API does not change.

## Business rules & edge cases

- **The next row** is the first row after the saved row's place, read after the save. A save never moves
  a row to a later place in either default order (a save writes a proposal with the time now, and "Tylko
  moje" shows the newest written first, spec 0014), so a second save of the same row, a save after warnings, „Zatwierdź”
  and then the button, or two posts one after the other all open the same next row.
- **In a catalog entry** (#371) the editor has no place of the list. The next row is the next text of the entry
  after this one, read after the save, and the entry's own order decides (spec 0008). A save, an approve or a copy
  never moves a text in an entry; only an import does. All the rules below hold there too, with these differences:
  - After the last text the editor opens the entry's page, with „To był ostatni tekst tego zadania.” in the note
    („czynu” for a deed).
  - A failed next read says „Nie udało się otworzyć następnego tekstu. Spróbuj jeszcze raz albo wróć do zadania.”
    An import that took the text out of the entry counts as a failed read, also for a press on a page that was
    drawn before it.
  - A page with no button to press again says „Nie udało się otworzyć następnego tekstu. Wróć do zadania i wybierz go
    tam.” That is a text the entry no longer uses, a row that became read-only, and a row that does not load.
  - A row that does not load does not say which entries use it. So a press that would only move on („Następny”, or
    an unchanged text) says that the next text did not open. In the list it still opens the next row, because the
    place is in the address.
  - A row opened with „Otwórz” from the panel of rows with the same English keeps the way back to the entry, and
    shows the buttons when the entry uses that row too. Q2 gave two reasons against them in the list. The first
    one, no place in the list, does not hold in an entry. The second one does: the row the translator came from can
    be skipped this way. „Następny nieprzetłumaczony →” finds it again while it has no Polish.
- **Only „Edytuj” on the list writes a place** into the editor's address, and the editor carries it on
  to the next row it opens. A bare `/editor/{id}`, a row opened with „Otwórz”, and a row opened with
  „Otwórz w edytorze” from the note after an inline save show no button: none of them has a place in a
  list (Q2's reason). Page 1 of the unfiltered list does show it.
- „Zapisz” and „Zatwierdź” keep the place in the address, so the button stays after them.
- **A changed text** is saved as „Zapisz” saves it (the same API call, the same save budget, the same
  checks). A failed save stays on the row with the error and the typed text. A text with warnings (#1489)
  is not saved and does not move on (#1571): the editor stays on the row with the typed text, the
  warnings, the line „Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.” and „Zapisz mimo
  to”, which saves the text as it stands and opens the next row. The check runs after the unchanged
  check, so an unchanged text with a slip still moves on with no save. A saved text has warnings only
  when the English changed during the save; then the editor stays on the row with „Tłumaczenie
  zapisano.” and the warnings. A row that did not load, or offers no save, gets no check and sends no
  save (#1588).
- **An unchanged text** is not sent. It spends nothing from the save budget and writes nothing.
  - The field is compared with the text the form showed, which the form carries in a hidden field. After
    a failed save the hidden field keeps the text first shown, so the next press still compares with it.
    That holds after a refusal for another person's text too (#1589): a text put back to the one first
    shown moves on and leaves the other person's text. „Zapisz”, which that message names, saves it.
  - Both texts go through the save's own trimming of line breaks at the end for this English.
  - A blank shown text (an untranslated row) never counts as unchanged, so an empty field reaches the save
    and its refusal.
  - When the row cannot load during the press, the English is unknown, so the comparison is exact.
- **A text that starts with a line break.** The browser drops one line break right after a `<textarea>`
  start tag. The editor's save form therefore always writes one line break before the text it shows, so
  the field holds the stored text exactly, and an untouched row compares as unchanged. This also stops
  „Zapisz” from dropping that first line break. The other option, cutting the line break from the hidden
  value instead, was rejected: it copies the browser's rule into our code, it keeps showing the text
  without its first line break, and an edit still loses it.
- **After the last row** the editor goes back to the list with its state, on the page the API names: the
  last page that exists, or page 1 when the list is empty now. The list shows „Tłumaczenie zapisano. To
  był ostatni wiersz tej listy.” after a save, and only „To był ostatni wiersz tej listy.” after an
  unchanged press. The note shows on an empty page and when the list cannot load too.
- **The next row cannot be read** (the API is down, or it refuses the place): the editor stays on the
  row with „Tłumaczenie zapisano.” (only when this press saved) and „Nie udało się otworzyć następnego
  wiersza. Spróbuj jeszcze raz albo wróć do listy.”
- **No "zapisano" line after an unchanged press**, because nothing was saved: the next row shows no line,
  the list shows only „To był ostatni wiersz tej listy.”, and a failed next read shows only the „Nie
  udało się otworzyć…” line.
- **The lines survive a failed load.** When the next row, or the list, cannot load after the redirect,
  the page still shows the line that says the save went through (as #1122 does for „Zapisz”).
- **Rows that are skipped and never revisited** (owner decision, accepted):
  - With „Tylko rozbieżne”, a save can make a whole group of rows with the same English agree, so the
    group leaves the filter. Its rows after the saved one are not offered.
  - In „Tylko moje”, a row that another person changes while the translator works moves to the top of
    the list, before the place, so it is not offered again.
- **„Następny”** (#1585) works as „Zapisz i następny” with an unchanged text, whatever the field holds:
  - It never saves: no save request, nothing spent from the save budget, no slip check. The typed text,
    an empty field on an untranslated row included, is dropped.
  - It shows only where „Zapisz i następny” shows: on a row with a save form that has a place in the list or in
    the entry it was opened from. A post of it with neither saves nothing either and shows the row again.
  - The next row shows no line; after the last row the list shows only „To był ostatni wiersz tej listy.”;
    a failed next read keeps the translator on the row with only the „Nie udało się otworzyć…” line.
  - It stays on the row after „Zapisz”, after „Zatwierdź” and after a failed save.
  - A press costs the same API reads as an unchanged „Zapisz i następny”: the row on the post, the rows
    after the place, then the next row, its panel of rows with the same English and, since #50, its history.
- **A fast double click.** Two posts one after the other open the same next row; the second one finds its
  own text in the row, so it changes nothing and spends nothing (#1589). A truly simultaneous double click can
  answer the second post with an error (409) although the first save went through, as „Zapisz” does
  today. #1569 stops the common case in the browser.

## Contract

- **Trigger:** the editor's save form at `/editor/{id}?…&place=<place>`, with the pressed button's name
  `SaveAction`: value `next` for „Zapisz i następny”, `skip` for „Następny”; „Zapisz” sends no value.
  „Zapisz mimo to” after a slip stop sends `next-anyway` after „Zapisz i następny” and `save-anyway`
  after „Zapisz” (#1571).
- **List API:** `GET /api/v1/translations` (`ListTranslationsRequest`):
  - Each item of `TranslationListItemResponse` has `place`, an opaque string, or `null` when the
    request has a `sort`.
  - New option `after=<place>`: the rows after that place in the list's default order, at most
    `pageSize` of them. `page` is ignored on the way in. On the way out, `page` is the page of the first
    returned row at that page size, or the last page (at least 1) when no row follows. `totalCount` is
    the size of the whole filtered list, as without `after`.
  - A blank `after` counts as absent.
  - `after` with `sort`, a place the API cannot read, or a place made for the other order → 400
    `Translations.AfterWithSort` or `Translations.UnreadablePlace`, never a 500.
  - The `self` link is the request as sent, `after` included. The first, last, previous and next links
    are numbered pages without `after`.
- **Editor addresses:** the list state as in #1452, plus `place`. The new flags are
  `previousSaved=true`, `nextFailed=true`, and on the list `lastRow=saved` or `lastRow=unchanged`. Each is
  read as text, so a bad value shows the page without the line, and only on a GET. From a catalog entry the
  address has `entry=<kind>/<did>` and the state of the catalog list instead, and the entry's page gets
  `lastText=saved` or `lastText=unchanged` (#371).

## Acceptance criteria

- [ ] „Zapisz i następny” saves a changed text and opens the next row of the same list, also across a
      page break. „Wróć do listy” on that row opens the page the API names.
- [ ] After the last row it returns to the list with its state, on the last page that exists, with the
      last-row note (also on an empty page and when the list cannot load).
- [ ] A text with warnings stops before the save and keeps the translator on the row; „Zapisz mimo to”
      saves it and moves on; an unchanged text with warnings moves on with no save (#1571).
- [ ] „Zapisz” still saves and stays on the row, and keeps the place.
- [ ] A failed save stays on the row with the error and the typed text, and shows no new line.
- [ ] An unchanged text is not saved and opens the next row; an empty field on an untranslated row is
      still refused.
- [ ] The next row follows the saved one after a second save, after warnings, after „Zatwierdź”, after
      two posts one after the other, when the save took the row out of the filter, and in „Tylko moje”.
- [ ] „Poprzednie tłumaczenie zapisano.” shows only when this press saved.
- [ ] A failed next read keeps the translator on the row with the two lines.
- [ ] No „Zapisz i następny” or „Następny” without a place, after „Otwórz”, after „Otwórz w edytorze”
      or on a read-only row. A text of the catalog entry the editor was opened from has a place there (#371).
- [ ] „Następny” opens the next row of the same list and saves nothing, with an empty field on an
      untranslated row and with a changed text; a post of it with no place saves nothing either.
- [ ] After the last row „Następny” returns to the list with only „To był ostatni wiersz tej listy.”, and
      a failed next read shows only the „Nie udało się otworzyć…” line.
- [ ] On a 390 px phone every button of the save row stays inside the form with its label on one line.
- [ ] The API refuses a bad `after` with a 400, never a 500.

## Duties for #1384

Done in #1384 (spec 0014):

1. "Tylko moje" orders by the shown proposal, newest written first, in `TranslationListOrder`: the
   sort, the "after" filter and the place changed together (ADR-0077 amendment of 2026-11-28).
2. The save form's hidden field carries the text the form shows, which is the waiting proposal when
   there is one, so an unchanged press still skips the save.
3. Done in #1345 for a reject: the text that was sent back still counts as the row's shown text in "Tylko moje",
   so the row keeps its place there and is not offered again as "next". An approval of the old live text, or a
   restore, then ends the send-back and moves the row to the time of that text. Left for #1385: a withdraw moves
   the row back to an older proposal. That ticket names it as a third kind of row in this spec, or keeps it out of
   the order.
4. Accepted: the new "Tylko moje" place has a new tag, so a place written before the deploy gets a
   400. An editor tab that was open across the deploy shows „Nie udało się otworzyć następnego
   wiersza…” on each press, and its way out is „Wróć do listy”, which writes fresh places (0.x, no
   shims).

## Duties for #1571

Done in #1571: the four duties below hold, and "Business rules & edge cases" and the contract above say
how. The owner decision of 2026-11-25 19:31 UTC on #1490 says #1571 moves the slip check before the save,
in the editor and on the list, and that #1571 extends this button when this ticket lands first. Then:

1. A text with slips is not saved and does not move on: the editor stays on the row with the typed text
   and the warnings, as „Zapisz” does under #1571.
2. „Zapisz mimo to” after that stop repeats the button the translator pressed: after „Zapisz i następny”
   it saves and moves to the next row.
3. A clean text still saves and moves on, and an unchanged text still moves on without a save. Keep the
   unchanged check before the slip check, so a correct text with a slip never becomes a dead end
   (`EditorSaveAndNextTests.Post_SaveAndNext_WithAnUnchangedTextThatHasSlips_MovesOnWithoutASave`).
4. „Następny” never meets the stop (#1585). Keep its branch first in `SaveOrRedirectAsync`, above the
   unchanged check and the slip check, and keep it on the stop page next to „Zapisz mimo to”. If „Zapisz
   mimo to” uses the `SaveAction` field, its value differs from `next` and `skip`. A stop page draws four
   buttons, so #1571 adds a 390 px check of that page next to the three-button one in `EditorLayoutTests`.

## Open questions

None. The owner answered every question on #1490.

## Assumptions

- The wording after an unchanged press (no "zapisano" line) is built from the owner's own sentences
  without the part that would be false.
- Every caller of the list gets a place: it holds only the row's public ids and change time, so it needs no
  signature.
