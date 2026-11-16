# Spec 0015: Security event audit trail

- **Status:** Agreed
- **Date:** 2026-11-16
- **Author:** koniecdev
- **Ticket:** #695 (SEC-16)
- **Related:** **ADR-0075** (how the trail is written, guarded and read), ADR-0048 (the e-mail change
  undo this trail must let the owner reconstruct), ADR-0054 (the website's key, amended), ADR-0065
  (where an erased account's data lives, amended), ADR-0052 (the data export, amended), #837 (SEC-23,
  which will read the sign-in rows), #687 (corpus mass edits: its own ledger, out of scope here).

## Business context

When a user writes "someone took my account", the only answer today is to grep container logs on a box.
Loki keeps them for 14 days, they are readable only through an ssh tunnel, and a log line is not saved
together with the change it describes. A breach assessment under GDPR starts with "what exactly
happened and when", and the takeover flow of ADR-0048 needs the owner to see who changed the address
and what happened next.

## Goal

The admin opens one page, types an account's e-mail or username, and sees what happened to that
account in the last 90 days, newest first. Every listed event is saved in the same database save as the
change it describes, so a change without its record cannot happen.

## In scope

The owner decision of 2026-11-16 on #695 settles the four business questions:

1. **Retention:** 90 days for every row. A daily job deletes older rows. Section 07 of the privacy
   policy names the store and its limit, says the rows stay after an account is deleted, and says copies
   live up to 30 more days in the nightly backups.
2. **Events:** sign-in server events for existing accounts only:
   - account created, e-mail confirmed;
   - sign-in succeeded (the password was verified and the session is about to be made), sign-in
     refused for a wrong password, lockout started;
   - password changed, password reset requested, password reset completed;
   - e-mail change requested, confirmed, reverted;
   - deletion scheduled, cancelled, finalized;
   - data export downloaded, data export refused.
3. **Deleted accounts:** their rows stay unchanged until the 90 days end.
4. **Readers:** only the admin, read-only, on a website page that finds an account by its exact
   username or exact current e-mail. The events are not in the self-service export.

## Out of scope

- Corpus actions (approve, bulk approve, import, version delete): #687 has its own ledger and alerts,
  and #50 keeps the history of every save.
- Attempts on addresses with no account, sign-outs and token refreshes: they stay in the logs.
- Role changes: no feature changes a role today. They join the list when the 1.0 Reviewer-role feature
  ships (wiki "Wersje systemu", point 4).
- Finding an erased account: its username and e-mail are anonymized, so the agreed search keys cannot
  reach it. Its rows are kept and reachable by account id in the database. A masked-address search or a
  stored lookup key is a possible follow-up for the owner.

## Business rules & edge cases

- **One row per event**, with: the account id, the kind, who caused it (the actor), the time, the IP
  address, the browser (user agent, at most 512 characters), the account's masked address at that
  time, the masked new address on e-mail change events, and a reason code on refusals. An address is
  always masked as in the logs (first character, three stars, the domain); a raw address or username is
  never stored.
- **Actors:** a visitor who proved nothing yet, a signed-in user who did not prove the password, a
  password holder, a mail link holder, and the system (the erasure job, the admin seed).
- **Same save:** an event that changes the account is saved in the change's own save. An event that
  changes nothing (sign-in succeeded, data export downloaded or refused, a wrong password while the
  account waits for deletion) is saved on its own, before its effect. A failed change leaves no row.
- **A wrong password that loses a save race** (two guesses at once) is still recorded, in a save of its
  own.
- **Refusals are recorded only after a password check or a spent permit.** A throttled request (the
  export budget, the login budget of an account waiting for deletion) is not: the export endpoint has no
  per-IP limit, so a row per throttled request would let any token holder write rows without end.
- **Reset requested and e-mail change requested** are recorded only when the mail is queued.
- **Not recorded:** a wrong current password on change-password, delete or change-email; a refusal while
  the account is locked or unconfirmed; a correct password while the account waits for deletion; a
  successful password grant (Testing only); the admin's own reads; the emergency lock after a failed
  erasure.
- **Address and browser:** on the four endpoints the website calls for its visitor (change password,
  schedule deletion, request e-mail change, data export), the row takes the visitor's address and
  browser that the website forwards, and only next to the website's key. Everywhere else the browser
  talks to the sign-in server directly, so the row takes the connection's own address and browser.
  System events carry neither.
- **Erasure:** adds a "deletion finalized" row with the address the account had before. The earlier
  rows stay.

## Contract

- `POST auth/admin/security-events/search` on the sign-in server, admin token only, body
  `{ account, olderThanOccurredAt?, olderThanId?, hideSignIns }`. It answers 200 with
  `{ accountId, userName, email, events[], hasOlder }` (100 events per page, newest first), 400 for a
  blank account or half a cursor, 403 for a non-admin, 404 when no account matches.
- The sign-in server's discovery document offers the rel `security-events` only to an admin.
- The website's page `/security-events` follows that rel. No other page links to it yet: a link that
  waits for the sign-in server's discovery would slow a page that does not need that server today
  (ADR-0067 §7). The admin opens the address directly.
- The website forwards the visitor's browser to the sign-in server in `X-LOTRO-Client-User-Agent`
  (printable ASCII, at most 512 characters), next to the key and the visitor's address.

## Acceptance criteria

- Every listed event lands in `authsystem.SecurityEvents` with its change, and a failed change leaves no
  row.
- A save that changes what the trail watches on an account and records no event for it is refused, and
  so is any change or delete of an event row.
- The admin finds an account by exact e-mail or username and reads its events without ssh.
- A daily job deletes rows older than 90 days.
- An erased account's rows stay; the erasure adds its own row; the ADR-0065 scan stays green.
- The privacy policy's section 07 names the store, its limit and its backup copies.

## Open questions

None. The owner decision of 2026-11-16 answers the four business questions.

## Assumptions

- The admin search also takes a username that contains `@`: names from before #334 may (ADR-0022), so
  the search tries the e-mail first, then the username.
- The page shows 100 events at a time with an "older" button and a switch that hides sign-ins, because a
  guessing attack writes up to about 1,700 rows per account per day.
