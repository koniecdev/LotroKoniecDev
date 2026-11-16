# ADR-0075: Security events are saved with the change they describe, and a save-time guard enforces it

**Status:** Accepted
**Date:** 2026-11-16
**Decision-makers:** Solo maintainer (owner decision recorded in #695, 2026-11-16)
**Related:** spec 0015; `AuthSystem.Persistence/SecurityEvents/`, `AuthSystem.API/SecurityEvents/`,
`Features/SecurityEvents/SearchSecurityEvents.cs`, `Services/Maintenance/SecurityEventPruneService.cs`,
the website's `Components/Pages/SecurityEvents/`; ADR-0023, ADR-0040, ADR-0048, ADR-0049, ADR-0052
(amended), ADR-0054 (amended), ADR-0059, ADR-0062, ADR-0065 (amended), ADR-0067

## Context

Security-relevant events of the sign-in server were written only to the logs. Loki keeps them for 14
days, nobody can read them without an ssh tunnel, and a log line is not saved with the change it
describes, so a change can happen with no record. The owner agreed the list of events, a 90-day limit
and an admin-only reader (spec 0015). This ADR decides how the rows are written, how a forgotten record
is made impossible, and how the admin reads them.

## Decision

### 1. One append-only table in the auth database

`authsystem.SecurityEvents`: a Guid v7 id made by the app, the time, the account id (no foreign key, so
an erased account's rows stay and the trail never blocks a change), the kind and actor by name, the IP
(`inet`), the user agent (cut to 512 characters), the masked address and the masked new address, and a
reason code. The entity has only get-only properties and no method that changes it. One index on
(account id, time, id) serves the admin's page. The migration only adds the table (ADR-0023).

### 2. An explicit writer joins the change's own save

`SecurityEventWriter` is the only way to write a row, as `OutboxWriter` is for the outbox:

- `Record` adds the row; the caller's own save commits it with the change. `RecordWithAsync` wraps an
  Identity call and takes the rows out again when the call fails or throws, so a later save in the same
  request cannot commit an event that did not happen. Each `UserManager` write used here ends in exactly
  one `SaveChanges` (checked against the ASP.NET Core 10 source), and registration and the admin seed
  run inside their own transaction.
- `RecordNowAsync` saves a row on its own, in a fresh scope, for an event that changes nothing: sign-in
  succeeded (saved before the session is made, so no session exists without its row), the data export,
  and a wrong password whose counting save lost a race. A lost commit answer makes EF retry the insert
  with the same id; the unique violation on the key is then caught, as in the session store (#962). It
  is never cancelled: a visitor who drops the connection must not take the event with them.
- **A wrong sign-in password** goes through `WrongPasswordRecorder`, shared by the login page and the
  Testing-only password grant. It predicts the lockout before `AccessFailedAsync` (lockout on and the
  count plus one reaching the limit), so the refusal and the lockout land in the save that counts and
  locks. The grant now calls `CheckPasswordSignInAsync` with `lockoutOnFailure: false` and counts the
  failure through the recorder, so it still counts toward the lockout.
- **Write rules:** add a row right before the call that commits the change, and after any
  `CheckPasswordAsync`, because a password rehash saves too. Never read the change tracker between the
  account edit and Identity's save (`Entries()`, `HasChanges()`, `Entry(user)`): see §3.

### 3. A save-time guard makes a forgotten record fail

`SecurityEventGuardInterceptor` runs on every save of the auth context. It calls `DetectChanges` and
compares each watched column's loaded value with its current one (`UserStore.UpdateAsync` marks every
column modified, so `IsModified` says nothing). It refuses the save when an account is added, or its
`NormalizedEmail` changes, `EmailConfirmed` becomes true, `DeletionScheduledAt` is set or cleared,
`LockoutEnd` is set, `AccessFailedCount` goes up, or `PasswordHash` is set or removed, and the same save
adds no security event for that account. It also refuses any change or delete of an event row. The rule
is "an event of any kind": a rule per kind would turn a wrong lockout prediction into a failed
wrong-password save, and the lockout would never apply. Tests never switch the guard off; their setup
adds the event production would write.

What it cannot see: a password changed from one value to another (a rehash looks the same), an event
that writes nothing, `ExecuteUpdate`/`ExecuteDelete` (the emergency lock, the prune), and an edit hidden
by a change detection between the edit and Identity's save. In that last case the guard lets the save
through; it never refuses a save by mistake.

### 4. Where the address and the browser come from

On the four endpoints the website calls for its visitor (change password, schedule deletion, request
e-mail change, data export; marked with `WebsiteVisitorOrigin`), the row takes the visitor's address and
browser that the website forwards, and only next to the website's key (ADR-0054, amended). Everywhere
else the browser talks to the sign-in server directly, so the row takes the connection's address and
the request's own `User-Agent`. A leaked key therefore cannot name the address of a sign-in. The website
sends `X-LOTRO-Client-User-Agent` from its auth client only, printable ASCII and cut to 512 characters.
System events carry neither value.

### 5. A daily job enforces the 90 days

`SecurityEventPruneService` mirrors the session prune: a minute after start, then once a day, an
`ExecuteDelete` of rows older than 90 days. A row can live up to a day longer. It logs and carries on
after a failure.

### 6. The admin reads the trail through the website

`POST auth/admin/security-events/search` takes the account in the body, so a typed address stays out of
URLs and access logs. A new `AdminTokenPolicy` (a user token with the admin role) guards it. It looks
the account up by its exact current e-mail, then by its exact username (no `@` test: a username from
before #334 may hold one), and returns 100 events per page, newest first, with a keyset cursor on
(time, id) and a switch that hides sign-ins. The discovery document offers the `security-events` rel,
and `ILinkFactory` hides it from anyone the endpoint's policy refuses (ADR-0040). The website's page
`/security-events` follows the rel; a missing rel is a refusal. An erased account cannot be found by
these keys; its rows stay reachable by id in the database.

## Consequences

- A change of a watched account column without its event fails in tests and is refused in production.
- The admin answers "what happened to account X" without ssh, for 90 days back.
- A new event writer must follow the write rules in §2; the guard catches the common mistake.
- The website-called endpoints now take the forwarded browser too. Logs keep the connection's address
  (ADR-0054 §2).
- A row keeps the masked address and the IP of an erased account for up to 90 days (ADR-0065, amended).

## Alternatives considered

- **Longer log retention instead of a table.** A log line is not in the same save as the change and
  cannot be read from the app.
- **An interceptor that derives the events from account changes.** Half the events change no account
  row, and it cannot tell a change from a reset or a rehash, or a confirmation from a revert. The guard
  in §3 keeps the explicit kinds and still makes a forgotten record fail.
- **A guard per event kind.** A wrong lockout prediction would then fail the wrong-password save.
- **A guard bypass for tests, or a test-only guard.** Production would carry a bypass of an audit guard,
  or get nothing.
- **A Postgres trigger.** It cannot see the actor, the IP or the browser, and as a guard it would refuse
  the emergency lock's `ExecuteUpdate`.
- **The sign-in row inside the session store's save.** It would couple the trail to ADR-0062's store and
  make the #962 replay a two-row save. Saving it first gives the same guarantee.
- **A database-made key.** A retried insert would duplicate the row.
- **Honouring the forwarded address on every request.** A leaked key could then fake the address of a
  sign-in on the login page (ADR-0054 §3).
- **Passing the origin into each command** instead of the endpoint marker. It works as well, but about
  ten commands and their hand-built unit tests would change.
- **An admin page on the sign-in server.** It has no signed-in admin area and a strict CSP of its own;
  every admin screen lives on the website.
- **Events in the self-service export.** Out by the owner decision: only the password protects that
  export, and a hijacker who has it would learn where and when the owner signs in.
