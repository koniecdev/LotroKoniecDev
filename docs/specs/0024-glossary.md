# Spec 0024: The glossary of agreed terms

- **Status:** Implemented
- **Date:** 2026-12-26
- **Author:** Claude Opus 5.6, from the owner decisions in #1369 (body, and the comments of 2026-12-09,
  2026-12-23 and 2026-12-28)
- **Ticket:** #1369
- **Related:** ADR-0090 (the shape of the data), ADR-0079 (amended for it), ADR-0032 (the data export,
  amended), ADR-0040 (links), wiki `Wersje-systemu` ("Jest glosariusz"), wiki `Słownik` (the first terms),
  #1571 (a warning stops a save once), #1488 (the Reviewer role), #385 (fills the glossary from the
  catalog), #1796 (the reverse warning), #1423 (reads the glossary), #1347, #378

## Business context

The names of peoples, classes, places and factions come back in thousands of game texts. Translators agree
on a Polish name in their chat, but the website did not know about it, so one name got several Polish
versions. On 12 November 2026 one people's name got three on the same day. In the reviews of 2–9 December
2026, 41 of 103 texts with a real slip had a name or a term that differs from an agreed one. It was the
largest group of remarks.

## Goal

A translator sees the agreed Polish of every known term next to the English text, and a text that misses it
stops the save once, before a reviewer has to send it back.

## In scope

- One glossary for the project: English term, agreed Polish, a note, other correct Polish forms, and a
  switch for the warning.
- The pages „Glosariusz” (list, search, add, change, remove) and „Historia glosariusza”.
- A panel „Terminy z glosariusza” in the editor.
- A warning before a save, in the editor and in the list's inline form.
- A one-time load of the first terms from the wiki page `Słownik`.

## Out of scope

- Terms from the game catalog, and terms with no Polish yet: #385.
- A warning when the Polish has an agreed word but the English does not: #1796.
- A second approval of a glossary change (owner decision).
- A warning on an approval or on the bulk approval. Slips have none there either.

## Owner decisions

From the ticket body (2026-11-13):

- Reviewers and the admin keep the glossary. A change applies at once and needs no second approval.
- Every change stays in the history: who, when, and the text before and after.
- A plain translator reads the glossary but does not change it.
- The first terms are the tables of the wiki page `Słownik`. The entries under „Do ustalenia” stay out.

From the comment of 2026-12-09: a warning when the Polish lacks the agreed term. It is a warning only, never
a refusal.

From the comment of 2026-12-23:

- An entry has one more optional field: other correct Polish forms, such as the feminine form of a job
  name. The warning accepts any of them. The panel still shows the agreed Polish and the note.
- In the first load, a cell with several English names becomes one entry per name. A cell with a pattern,
  such as `… Trainer`, is loaded without the warning.

From the comment of 2026-12-28:

- A row of the history points at its term, and the term does not point at its history.
- The form sends back a version number, and an old one is refused.
- Domain events write the history later, in #1917.

From #1571: the editor and the list follow one rule. A save stops once, and „Zapisz mimo to” saves. The
check adds no write, and in the editor no request.

## Business rules & edge cases

### An entry

- **Every text** is stored on one line. Characters that nobody sees, such as a zero-width space from a paste, are
  dropped.
- **English term:** 1 to 100 characters, at least one letter or digit. The sign `…`, or three dots, at an
  end stands for "any words here". The form on the page says so. The term is stored as step 1 of "Finding the
  terms of a text" reads it, so it has one spelling, whatever a phone or a keyboard typed.
- **Polish term:** 1 to 100 characters, at least one letter or digit.
- **Note:** up to 500 characters, optional.
- **Other Polish forms:** up to 20, each up to 100 characters and with a letter or a digit. One per line.
- **The warning switch:** on for a new entry. Off, the panel still shows the term, but no text stops for it.
- Every text goes on one line, without the characters no text of the game uses (ADR-0043).
- **One English term can have more than one entry,** each with its own note. The same English and Polish pair
  can be there only once. The English ignores letter case and an outer `…`; the Polish is compared exactly.
- **A removed entry** leaves the list, the search and the editor at once, and stays in the history. The same
  pair can be added again.

### Who may do what

| | Visitor | Translator | Reviewer | Admin |
|---|---|---|---|---|
| Read and search the glossary, read the history | no | yes | yes | yes |
| Add, change, remove | no | no | yes | yes |
| Load a file | no | no | no | yes |

The history shows names, because every signed-in user sees authors in the list too (INV-0.7).

### Two people change one entry

The form sends the version it was opened with (`version`). When somebody changed the entry in the
meantime, the answer is 409, the typed text stays, and a link opens the entry again. The same text sent
twice is a success and makes one row of the history, because the website sends a PUT again when it gets no
answer. That holds for a double click too, when both requests read the entry before either of them saves.

A removal sends no version, on purpose: it needs a second click, the history keeps the last text, and the
pair can be added again.

A form can be posted for a term the page no longer lists: somebody removed it, or this is the second click of
a double click and the first one worked. The page cannot tell which, so it does not say that nothing changed.
It says that the term is no longer on this page, and links to its history.

When the page draws no form for a posted text (the list did not load, the term is not listed, or the person
lost the role), it shows the typed text in a box to copy and says that it did not send it.

### Finding the terms of a text

1. The term and the text are read in the same way. The typed pairs `\n` and `\q` become a space, a curly
   apostrophe becomes a straight one, three dots become `…`, and the marker `<--DO_NOT_TOUCH!-->` becomes `…`
   too, because the game puts other words there. Then every run of white space becomes one space. Letter case
   does not count.
2. A term is found when no letter or digit stands right before it and right after it. An ending `s` or `es`
   may stand in between, so `Bounders` finds `Bounder`. A grammar mark such as `[D]` needs no rule of its
   own.
3. Where two terms overlap, the longer one wins: `Rangers of the North` over `Ranger`.
4. The terms come in their order in the text, and two entries of one term in the order of their Polish.

The API does this on every read of a row, so a new term shows at once. The search on the page reads the typed
text as step 1 does too, and ignores an outer `…`, so it finds a term however its apostrophe or its dots were
typed.

### Checking the Polish

Entries with the same English term form one group. A group warns when all its entries have the warning on,
and none of its forms (the agreed Polish or another form, of any entry) is in the text. The line says:
„W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”.” With two entries it
ends „… ustalonego „A” albo „B”.”

A form is in the text when it has at least one word, and every one of its words has a word in the text that
starts with its stem. The order of the words does not count. Both sides are first read like this:

- The text is the one the save stores. A blank text gives no warning.
- Step 1 above. Lower case. `ą` and `ę` both become `e`, `ł` becomes `l`, and every other accent goes.
  U+FFFE and half of a surrogate pair count as no letter.
- A word is a run of letters or digits.

The stem of a word, where the first line that fits wins:

| Word | Letters kept |
|---|---|
| up to 3 letters | all |
| 6 or more, ends with `iec` | all but 3 |
| 5 or more, ends with `ec` or `ek` | all but 2 |
| 4 or 5, ends with a vowel | all but 1 |
| 4 or 5, any other ending | all |
| 6 letters | 4 |
| 7 or more | all but 2 |

### Where the warning stands

- **Editor:** „Zapisz”, „Zapisz i następny” and the copy into identical rows stop once, next to the slip
  warnings. „Zapisz mimo to” saves.
- **List, „Edytuj tutaj”:** the post reads the row first, because the row carries its terms and its save
  address. So a good save costs no extra request, and the check reads the English as it is now. After
  „Zapisz mimo to” the note under the row points to the editor, which shows the warning.

## The first load

The file `scripts/glossary/wiki-terms.json` holds 342 entries. The admin uploads it once on the page
„Glosariusz”. An upload adds all new pairs or none. It leaves out a pair the glossary already has, so the
same file can be sent twice, by a double click too. One upload holds at most 1,000 entries. When the answer of an upload is lost, the
website sends the file again, so the page can say "0 added" for terms that this upload did add.

It was made from the wiki page `Słownik` at the wiki commit `ee544a7`, by these rules:

1. Every row of every table outside „Do ustalenia”. Backticks are dropped from the notes.
2. An English cell with commas becomes one entry per name. The Polish cell is split the same way when it has
   as many parts; otherwise every name gets the whole cell. All of them get the same note. Two titles with a
   comma inside, `Book 1, Chapter 4: …` and `Epic - Vol. I, Book 10: …`, are not split.
3. A bracket in the English moves to the start of the note: `Ranger (Dúnedain)` becomes `Ranger`. The one
   exception is `Master (of Duillond)`, which becomes the term `Master of Duillond`.
4. The feminine forms that the notes name become other forms, for example „Licytatorka” for Auctioneer.
5. These get other forms, because the stem rule cannot reach a case, or because the wiki names another right
   wording: Monster Play, Bindbole Wood, Trollshaws, Dead City, Lake-town, Frogmorton, Silver Deep,
   Marshwater Fort, The Black Pits, Quickslot, Vitals, Mitigation, Mastery.
6. **The warning starts off** for the 13 patterns, and for a word that is also plain English when more than
   half of the approved texts with it use other Polish, or when the wiki page itself lets the translator
   choose freely. These are seven words:

| Word | Approved texts that would warn | Where the wiki limits it |
|---|---|---|
| Friend | 339 of 366 | only the list of friends |
| Tell | 308 of 320 | a chat message |
| The Dead | 27 of 31 | „Umarli” in speech |
| Stock | 36 of 52 | a village |
| Trick | 14 of 26 | Burglar skills |
| Critter | 12 of 16 | a pattern for animal names |
| Fate | 1 of 57 | "in a plain text translate it freely" |

The owner did not rule on these seven words. They are a starting value, and one tick on the page turns each
warning on.

## Measured

On the live rows of 2026-12-26, with the shipped code and the load file:

| Rows | All | With a term | Warn |
|---|---|---|---|
| Approved | 31,706 | 10,364 | 312 (0.98%) |
| Draft | 481 | 295 | 105 (21.8%) |

With the seven words on, 957 approved texts (3.0%) would warn. Most warnings on drafts are real misses, such
as „Naczelnik Poczty” for Postmaster. Most warnings on approved texts are older texts.

The lookup is one scan of the glossary table. On PostgreSQL 18 with a text of 5,959 characters, the longest
live one, it took 16 ms with 5,000 entries and 34 ms with 20,000, the matching included.

## Known misses

**Wrong Polish that passes,** because it shares the stem: „Rękawiczki” for Gauntlets, „Unikanie” for Evade,
„Strażnik” for `the Watch`, „początek” for Mail. Also any wrong Polish for a term with its warning off.

**Right Polish that still stops once:**

- „Doły” alone for The Black Pits. As another form it would pass by chance in 4.5% of long texts, because
  its stem also starts „dolina” and „dołączyć”. „Dołów” and „Dołach” pass.
- „Redukcja Cienia” for Mitigation, and a plain "raid".
- A place name that holds a class name, such as Hunter's Pond.
- A term whose stem changes inside the word („ręka”, „ręce”). A reviewer adds the case as another form.

**In the English:**

- A hyphen is a word edge: `watch-fires` finds `the Watch`, and `e-mail` finds `Mail`.
- One `Bounder of the Watch` finds `Bounder` and `the Watch`.
- An irregular plural (`Elves`) is not found unless a reviewer adds it.

## Contract

- **API:** `GET` and `POST /api/v1/glossary`, `PUT` and `DELETE /api/v1/glossary/{id}`,
  `GET /api/v1/glossary/changes`, `POST /api/v1/glossary/import`. The rows' detail answer carries
  `glossaryTerms`. Details: `docs/API.md` §8.7.
- **Links:** `glossary` in the service document; `create`, `import` and `history` on the list; `update`,
  `delete` and `history` on an entry.
- **Errors:** 400 for a text that breaks a rule, 404 for an entry that is gone, 409 when somebody changed the
  entry or added the same pair at the same moment, 422 for a pair the glossary already has.

## Acceptance criteria

- [x] A reviewer adds an entry, and it shows at once in the editor of every row whose English has the term.
- [x] One English term with two entries shows both, each with its note.
- [x] A plain translator reads and searches the glossary, gets no link to a change, and a direct write gets
  403.
- [x] Every add, change and removal leaves a history row with the author, the time, and the text before and
  after.
- [x] A Polish text without the agreed Polish of a term stops once in the editor and in the list's inline
  form, and „Zapisz mimo to” saves it. This does not hold for a term with its warning off.
- [x] The load file has one entry per English name, no entry from „Do ustalenia”, and the warning off for
  every pattern.

## Open questions

None.

## Assumptions

- "Any signed-in user" means the Translator or the Admin role, which every account has. A service token,
  which names no person, stays out.
- Between the deploy and the upload of the file the page is empty.
