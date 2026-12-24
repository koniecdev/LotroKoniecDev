# ADR-0049: The revocation window is the access-token lifetime — five minutes, not introspection

**Status:** Accepted (amended 2026-09-27 by #848 — a refresh now also checks the security stamp;
2026-10-07 by #1025 — the lifetime has a floor of two minutes; 2026-10-11 by #933 — the TMS
allows no clock skew and accepts only access tokens; and 2026-11-21 by #1488 — a changed role set ends
the refresh too; see the amendments below)
**Date:** 2026-08-21
**Decision-makers:** Solo maintainer
**Related:** #686 (SEC-08, the defect), #701 (QA-FE-24 S03 TC06/TC07, where a tester hit it), ADR-0048 (the e-mail-change undo this protects), ADR-0041 (no API gateway), ADR-0031 (deletion grace period), `OpenIddictSettings`, `IUserSessionRevoker`, `SecurityStampCookieValidator`, `CookieTokenRefresher`, `DeadSessionRegistry`

## Context

Four flows end every session a user has: `RevertEmailChange`, `ConfirmEmailChange`, `ResetPassword`
and `ChangePassword`. They all do the same two things — `IUserSessionRevoker.RevokeAllAsync` revokes
the OpenIddict tokens and authorizations, and the rotated security stamp makes
`SecurityStampCookieValidator` drop the auth-server cookie on its very next request.

Both are correct, and neither reaches an access token that has already been handed out.

The TMS validates access tokens on its own. `ApiDependencyInjection` registers a plain
`AddJwtBearer()` against the authority's JWKS, so the only things checked are the signature, the
issuer, the audience and `exp`. A revoked row in the auth database is invisible to it. And the
frontend never notices either: `CookieTokenRefresher` only calls the token endpoint 60 seconds
before the access token expires, so a page refresh checks nothing at all.

So the revocation is real but **latent**. Nothing presents the revoked credential until the access
token runs out. With the old 60-minute lifetime, someone who had taken an account over kept full API
access for up to an hour *after* the owner clicked "to nie ja" — which is the one moment the undo
exists for. A QA tester found it from the other side: they changed their address, were told every
session was closed, and watched their other browser stay logged in.

**The access-token lifetime is the fuse length on every revocation in this system.** That is the
whole finding, and it reframes the setting: `AccessTokenLifetimeMinutes` is not a performance knob,
it is a security parameter.

One consequence is worth stating, because it changes what has to be built. Once the TMS refuses a
token, the frontend needs no new code: the delegating handler already turns a `401` into a
`DeadSessionRegistry` marker, and the next `OnValidatePrincipal` signs the user out cleanly with the
session-expiry notice. The same happens when a refresh finally fails. The frontend half of this
problem is already solved and waiting for a signal.

## Decision

**Cut `AccessTokenLifetimeMinutes` from 60 to 5, accept the residual five-minute window, and do not
build introspection.**

A five-minute JWT reaches the same end state as introspection. The attacker loses the API, and their
failed refresh drives the existing dead-session path so their browser is signed out too. The only
difference is *when*: about five minutes instead of about thirty seconds.

The cost of the shorter lifetime is small and was measured rather than assumed. Reference refresh
tokens write one row per refresh, so an active user produces twelve rows an hour and
`OpenIddictPruneService` keeps fourteen days of them. A translator working two hours a day leaves
roughly 340 rows inside the retention window. At fifty translators that is about 17 000 rows. This
is not a load a small Postgres notices.

### What the tests pin

Two facts, both against real artefacts rather than against reasoning:

1. A token minted by the real token endpoint reports a lifetime of five minutes
   (`TokenEndpointTests.PasswordGrant_ShouldMintAnAccessTokenThatExpiresInFiveMinutes`). The test
   host deliberately no longer pins its own lifetime, so it runs whatever ships in
   `appsettings.json` — a test host cannot keep proving an old window after production moved.
2. A session minted *after* an account was taken over cannot renew itself once the owner clicks the
   undo (`EmailChangePageTests.RevertPage_Post_ShouldLeaveTheTakeoverSessionUnableToRenewItself`).

Together they bound the takeover: the ability to mint a new token dies immediately, and the token
already held dies within five minutes.

### The pages stop over-promising

Three screens told the user every session was closed, full stop. That was never true for an app
session still inside its token's lifetime. `ConfirmEmailChange`, `ResetPassword` and the frontend's
`DeleteAccount` now say the sessions were invalidated and that any other device is signed out within
a few minutes. A security promise that is wrong for five minutes is worse than a smaller promise
that is always right.

## Rejected alternatives

**Introspection on the TMS.** Swap `AddJwtBearer()` for OpenIddict validation with
`UseIntrospection()`. It closes the window down to whatever the response cache allows, and it is the
textbook answer. Rejected because it puts auth-api on the critical path of *every* TMS request to
buy four and a half minutes. That is a real availability coupling — auth down means TMS answers 401
— and it runs against ADR-0041's rule that nothing sits in the request path. At a few dozen
translators the security gain does not pay for the coupling.

**`EnableTokenEntryValidation` over a shared token table.** Have the TMS read the OpenIddict token
entries directly, with no HTTP hop. Rejected on a fact rather than on taste: `lotro_auth` and
`lotro_translation` are **separate databases**, so the TMS would need a second connection into the
auth database and a hard dependency on the OpenIddict schema. That is the bounded-context isolation
`Architecture.Tests.Unit` exists to protect.

**A monotonic stamp claim checked by the TMS.** Put the security stamp in the access token and have
the TMS reject any token carrying a stamp older than the newest it has seen. Rejected because the
TMS only learns of a new stamp when a new token arrives, so the protection depends on the victim
logging in promptly — security that waits for the person who was just attacked. A `Guid` stamp is
also not ordered, so it would need a version counter, which is new state in the wrong context.

**Redis plus a shared revocation cache.** Rejected as new infrastructure for one feature. There is
no `IDistributedCache` anywhere in the stack today; both `HybridCache` registrations are in-memory.

**Leaving the lifetime at 60 and documenting the window.** Rejected: the undo's entire purpose is to
end a takeover now, and an hour is not now.

## Consequences

- **The window is five minutes and it is real.** Someone holding a live access token keeps API
  access for up to five minutes after the owner revokes everything. This is accepted, not fixed.
  It is written on the page the user reads, in this ADR, in ADR-0048's undo section and in the
  runbook.
- **The setting is now load-bearing.** Raising `AccessTokenLifetimeMinutes` lengthens the window on
  every credential change, deletion and undo in the system. Nobody should raise it without reading
  this ADR, which is why the property carries the reason in its doc comment.
- **The test host follows production.** Token lifetimes were removed from
  `AuthSystemApiFactory`'s in-memory configuration, so integration tests exercise the shipped value.
- **More refresh traffic and more token rows.** Twelve refreshes an hour per active user instead of
  one. `OpenIddictPruneService` already handles the rows; if the table ever becomes a problem, the
  prune interval is the knob, not the lifetime.
- **The frontend needed no change.** The `DeadSessionRegistry` path already converts a failed
  refresh, or any 401, into a clean sign-out with the expiry notice.

**Reopen this decision when:** five minutes is judged too long — most likely once there are real
users and a real takeover — or a second consumer of user access tokens appears outside the frontend,
which would make one shared introspection point cheaper than it is today.

## Amendment (2026-09-27, #848): a changed security stamp ends the refresh, not only the revoke

The Context above names two things that end a session: `RevokeAllAsync` and the stamp check on the
auth-server cookie. The token endpoint only had the first. It refused a revoked token, but it never
compared the security stamp. So a refresh token that the revoke missed kept working for its whole
lifetime, which was 14 days then (9 hours since #1014). The revoke is best effort. A missed token was
held back only while the account stayed locked, and it worked again as soon as a scheduled deletion
was cancelled.

Every sign-in now writes the current stamp into the principal, with no destination. OpenIddict keeps
it in the authorization code and the refresh token, which only auth-api can read, and never puts it
into the unencrypted access token or the ID token. The code exchange and every refresh compare it
with the account's stamp (`SessionSecurityStamp`) and answer `invalid_grant` on a mismatch. One
destination selector (`UserClaimDestinations`) serves every user sign-in and refresh, so a new sign-in
path cannot send the stamp into a token by accident. A token
issued before this change has no stamp and is refused, so everyone signs in again once.

The revoke stays. It marks the rows revoked in the database, and the stamp check does not depend on
it. A token refused only by the stamp check keeps the status `valid` until it expires, so the token
table alone does not tell which sessions are live. Because the refresh is now refused either way, a
test that proves a revoke ran reads the token row (`OpenIddictTokenState`), not a refused refresh.

This amendment does not change the decision. An access token already handed out still lives up to
five minutes. Two side effects are accepted:

- Identity changes the stamp when it re-hashes a password after a hasher upgrade. A password check
  then signs out the other devices, and the current device too when the check was a password
  confirmation (data download, e-mail change). The auth cookie already behaved this way.
- A rollback to a build before this change copies the stamp into access tokens at the next refresh,
  because the older code sends unknown claims to the access token. Those tokens only reach the
  frontend's encrypted cookie and the TMS, and the next deploy stops it.

## Amendment (2026-10-07, #1025): the lifetime has a floor of two minutes

The auth API now refuses to start when `AccessTokenLifetimeMinutes` is below 2, in every
environment (`OpenIddictSettingsValidator`). A client that renews a token a minute before it runs out
renews a token of a minute or less on every page. The website did exactly that until #1025, and with
rotating refresh tokens two pages that load at once could redeem the same refresh token. A value of 0
or less hands out tokens that are already dead.

The reopen trigger above still holds. The window can go down to 2, 3 or 4 minutes with a change to
`appsettings.json` only. Going below 2 minutes means changing this floor first, after checking how
early every client renews.

The Consequences above say the frontend needed no change. That stays true for the five-minute
decision. Separately, #1025 made the website refresh at the smaller of 60 seconds and half the token's
lifetime before expiry, so a one-minute token is refreshed after 30 seconds and not on every page. The
server floor does not count on that.

## Amendment (2026-10-11, #933): the TMS allows no clock skew, so the window really is five minutes

The decision above set the token lifetime and never looked at clock skew. The TMS checks tokens with
JwtBearer, and its `TokenValidationParameters` did not set `ClockSkew`. The library default is five
minutes, and its lifetime check refuses a token only when `exp` is more than that far in the past. So
a token that expired at 12:00 still worked until 12:05. The real window was up to ten minutes, not the
five this ADR, the pages and the runbook promise.

The TMS now sets `ClockSkew` to zero, as OpenIddict's own validator and its server do. In every
environment the auth server and the TMS run on the same machine (one box per environment on Hetzner,
one host or one Docker engine everywhere else), so they read the same clock and there is no
difference to allow for. A token now stops working at its `exp`.

The same change makes the TMS accept only access tokens. `ValidTypes` is `at+jwt` and
`application/at+jwt`: RFC 9068 §4 requires this of a resource server, and OpenIddict's validator does
it by default. The auth server signs other tokens with the API's audience too. Today the only one is
an ID token for the API client itself, which gives nothing that client cannot already get, so this is
defence in depth, not the fix of an open hole.

The TMS keeps JwtBearer and sets both rules by hand. ADR-0067 decision 5 says why, and when to move
to OpenIddict validation instead. Tests pin both rules, so removing either one fails the tests. Two
facts join the list in "What the tests pin":

3. A token that expired one second, one minute, four minutes or twenty minutes ago gets 401, and a
   token that expires in one minute is accepted (`AuthorizationDefaultsTests`).
4. A correctly signed token of another type gets 401 (`AuthorizationDefaultsTests`). The real token
   endpoint writes `at+jwt` on authorization-code tokens (`AuthorizationCodeFlowTests`) and on
   password, refresh and service tokens (`TokenEndpointTests`). OpenIddict writes every access token
   the same way, whatever the client, so the rule cannot lock out the website or the deploy smoke.

`GdprSettingsValidator` kept its own copy of the old five minutes, so that the deletion grace period
outlived every token the TMS still accepted. The copy is gone, and the grace period only has to be
longer than the token lifetime (ADR-0065 §7, ADR-0067 decision 6).

**The website's calls that come late in a request.** The website renews a token at the start of a
request, when less than 60 seconds are left, and every call in that request carries that token. The
old skew hid a call that came later than that. The import page made one: after an import, which takes
minutes, it loaded the version list again with the same token. The TMS answered 401, the website
marked the session dead, and the admin was signed out on the next click. Now the page redirects after
a successful import (Post/Redirect/Get). The version list loads in the new request, which renews the
token first. The import summary and the version it went into travel in the redirect address,
protected with the website's Data Protection keys. So a link that someone else wrote can neither put
text on the page nor choose the version for the next upload, and the page still says the import
worked when the new request cannot load the list. A refused import makes no second call: the import
is all or nothing, so the list loaded at the start of the request is still right. After a timeout the
import may still finish on the TMS, and a reload shows it. The owner ruled out the other ways on
#933: no exception to the dead-session marker, and no renewal in the middle of a request. If an
import ever takes hours, the answer is a background job, not a longer token.

One case stays open in #1120. The browser sends the whole `exported.txt`, about 80 MB, before the
page makes its first call to the TMS. When that upload takes longer than the token has left, which
can be as little as 60 seconds, the first call already carries an expired token.

**Reopen this amendment when** the auth server and the TMS stop sharing a machine. Then allow a few
seconds of skew, never the library's five minutes, and count those seconds in the window.

## Amendment (2026-11-21, #1488): a changed role set ends the refresh too

The admin now gives and takes away the Reviewer role (#1488), and the ticket asks that the person is
signed out after a change, so the website signs in again with the new roles. The website keeps the
roles it signed in with: they key its cached discovery document, and a refresh updates only the
tokens. `GrantReviewerRole` and `RemoveReviewerRole` call `RevokeAllAsync` after a real change, but
that is best effort.

So the code exchange and every refresh now also compare the token's `role` claims with the account's
current roles, as ordinal sets, in `TokenEndpoint.FindUserStillAllowedAsync`. On a mismatch they answer
`invalid_grant` and log an Information line (event 2398, the #977 rule: the normal result of an
admin's change). This follows the #848 stamp check: the roles are already in every sign-in principal,
and OpenIddict keeps them in the code and the refresh token. A refresh no longer picks up a changed
role, which it did since the M2-03 lift; a role change now ends the session instead. Today only the
admin's role change and erasure write roles, and an erased account is refused earlier, so the deploy
signs nobody out.

The stamp is not rotated on a role change. A new stamp would break the links already mailed to the
account (the cancel-deletion and e-mail-change links) and end the sign-in server's cookie, which this
change does not need. So signing in again is one click while that cookie lives (30 minutes, sliding),
and needs the password after it. (Since 2026-12-24, ADR-0087: with "Zapamiętaj mnie" the cookie lives 30
days, and the website signs the user in again by itself.)

Tests: `TokenEndpointTests` (a refresh after a role change in the database is refused; signing in again
issues every role), `TokenRefreshRefusalLoggingTests` and `TokenCodeExchangeRefusalLoggingTests` (the
`RolesChanged` rows), `AccountAdministrationEndpointTests` (a grant and a removal revoke the tokens and
keep the stamp).
