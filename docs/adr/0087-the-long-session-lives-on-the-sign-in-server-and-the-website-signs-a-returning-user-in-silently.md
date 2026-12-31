# ADR-0087: The Long Session Lives on the Sign-in Server, and the Website Signs a Returning User in Silently

**Status:** Accepted (amended 2026-12-31 — see "Amendment: the login route answers Blazor's script too")
**Date:** 2026-12-24
**Decision-makers:** Solo maintainer (ticket #1099, owner decisions of 2026-10-11 and 2026-11-16)
**Related:** Frontend (`Infrastructure/Auth/SilentSignIn/`, `AuthenticationDependencyInjectionExtensions.cs`,
`AuthEndpointsExtensions.cs`); AuthSystem.API (`Program.cs` cookie setup, `AuthorizeEndpoint.cs`,
`UserClaimDestinations.cs`, `SignInSessionCookieHandler.cs`); AuthSystem.Contracts
(`RememberedSignIn.cs`); ADR-0049, ADR-0062 (amended
by this one), ADR-0067; tickets #1014, #1099, #1208, #1814

## Context

A user who leaves the site for the night is signed out in the morning. Two sessions decide that:

- **The website's session** is a cookie that ends after 8 hours without use, and with the browser. It
  carries the refresh token, which lives 9 hours (#1014). A cookie can be copied, so nothing in it may
  live long.
- **The sign-in server's session** is a row in the auth database, and its cookie carries only a key
  (ADR-0062). With "Zapamiętaj mnie" it lasts 30 days, otherwise 30 minutes.

A page that needs a login already uses the second session: it sends the browser to the sign-in server,
which answers with no question asked. A public page (`/`, `/translations`, `/instalacja`, `/regulamin`)
asks for no login, so it showed a remembered user signed out until they clicked "Zaloguj".

Two more things were in the way. The sign-in server's cookie was `SameSite=Strict`, so a user who came
through a link on another site was unknown there. And the 30 days did not start again at each use: the
framework renews a cookie only past half of its lifetime, so a user seen on day 3 was signed out on
day 30.

## Decision

### 1. The long session stays on the sign-in server

The refresh token and the website's cookie stay short. No long-lived token enters the website's cookie.
A sign-out or a new security stamp ends the long session at once, because it is one database row.

### 2. A public page asks the sign-in server with `prompt=none`

When a remembered visitor with no website session opens a page, the website sends the browser to the
sign-in server with the standard `prompt=none` (OpenID Connect Core 1.0, section 3.1.2.1). The visitor
comes back signed in, or the server answers `login_required` and the visitor sees the page signed out.
When the return fails in another way, they also get the page they asked for: never the error page, never
a login form they did not ask for. Two returns keep the pages of an ordinary sign-in. `access_denied` is
one, because our server never sends it here (ADR-0067 §8). The other is a return whose `state` cannot be
read, for example after the key ring changed in the middle of the trip: nothing in it says that the
sign-in was silent, so it ends on "Logowanie trwało za długo".

A middleware after the authorization does this for every page, so a new public page needs no attribute
and no memory. It leaves out the pages that report on a sign-in or an error: `/auth`, `/Error`,
`/not-found` and `/bad-request`. A new page of that kind outside `/auth` joins the list.

### 3. A cookie on the website says which visitors are worth asking for

`.lotrokoniecdev.remembered-sign-in` holds the value `1` for 30 days, with no personal data. A visitor
without it is never redirected.

**Only a remembered sign-in writes it.** The sign-in server says so with one claim of its own in the ID
token, `remembered_sign_in`, present only when "Zapamiętaj mnie" was ticked. It is own protocol code, and
this is the reason ADR-0067 decision 5 asks for: no standard claim says how long the server remembers a
browser, and without it everybody who signs in would get a 30-day cookie, also a user who chose not to be
remembered. The claim never enters an access token.

**It works once.** The silent sign-in deletes the cookie on its way out, and only a finished sign-in
writes it again. So no failed trip can start a loop, and a sign-in server that is down costs a user one bad
page, not every page. Both sign-outs delete it too, so "Wyloguj" holds even when the sign-in server
cannot be reached.

One exception: a page the browser loads ahead of time (the `Sec-Purpose` header) keeps the cookie on the
way out, because the browser may drop the answer. There a failed return deletes it. Without that rule one
such page made seven trips in Chrome 158.

### 4. `SameSite=Lax` for the sign-in server's cookie, and every use renews it

With Lax a user who comes through a link on another site, such as Discord, is known. Only a top-level GET
carries the cookie, and two endpoints act on it. `connect/authorize` sends its answer to a registered
address only. `connect/logout` signs the user out, and a link on another site could do that before too:
with Strict it cleared the browser's cookie, and with Lax it also deletes the session. A form post from
another site still does not carry the cookie.

Every use starts the cookie's own lifetime again: 30 days for a remembered sign-in, 30 minutes for the
others. The framework writes the new end date while the answer starts, where an error would turn a
finished sign-in into an empty 500. `SignInSessionCookieHandler` catches it: the answer goes out, and the
session keeps its old end date.

"Zapamiętaj mnie" stays unticked by default, so the privacy policy's sentence about necessary cookies
stays true.

### 5. A link in an open tab becomes a full page load first

Blazor's script loads the next page with a fetch, and a fetch does not carry the sign-in server's cookie.
The middleware answers it with an empty 204 and the two headers the framework itself sends when a page
redirects to another site (`blazor-enhanced-nav: allow`, `blazor-enhanced-nav-redirect-location`). The
script then loads the page in full. Without the headers it also tries, but on an address with a `#` in it
that load does nothing, and it asks again: about 100 requests, and then a page that no longer works.

### 6. A page never waits long for this, and nothing checks if the sign-in server is up

The trip needs the address in the discovery document. Without a copy, the page waits at most 2 seconds
for it, then shows signed out and keeps the cookie. While that lasts (the website restarted, and the
sign-in server hangs), each public page of a remembered visitor waits again and logs a Warning. A server
that refuses the connection answers at once. With a copy, the browser goes, whether the server is
up or not: the owner ruled out a check before each sign-in (#1208).

### 7. A return costs one call to the sign-in server, not two

The website no longer calls `connect/userinfo` after it exchanges the code. That answer brought nothing:
the OIDC handler copies only `sub`, `name` and `email` from it, and the ID token already holds them, and
the roles too. The call took a permit from the 10 calls a minute that one visitor address has, and tabs
opened at the same moment make a trip each. With it, four tabs used the whole minute, two of them failed,
and the next click on "Zaloguj" got "Za dużo prób". ADR-0067 names the `sub` of the userinfo answer among
the things the handler checks: with no call there is nothing to check.

## Consequences

### Positive

- A user who ticked "Zapamiętaj mnie" and comes back within 30 days is signed in on every page, with no
  click and no password.
- A password change still signs every other browser out: the stamp check refuses the cookie, and
  `prompt=none` answers `login_required`.
- The "your session expired" message no longer shows to a user who is signed in again (the cause of
  #1814).

### Negative / Accepted Trade-offs

- **After a failed trip public pages show the user signed out**, until one click on "Zaloguj" or on a
  page that needs a login. No password is needed. While the sign-in server is down, the failed trip
  itself ends on the proxy's page „Logowanie chwilowo niedostępne”, with a link back to the website
  (#1349). It can also meet a user who is active
  right now, when their access token runs out during the outage. A trip that never comes back costs the
  same click, for example when the user closes the tab or opens another address in the middle of it.
- **Two calls per trip** (authorize and token), out of the 10 a minute that one visitor address has. Up
  to nine tabs opened at the same moment still end signed in: at least one trip gets both its calls, and
  the tabs share its session. A tab whose own trip failed may show signed out until its next page view.
  Ten or more at the same moment can all fail. Then the page after the tenth is the sign-in server's "Za
  dużo prób", and "Zaloguj" works again after a minute. #1849 asks for a bigger limit.
- When the translation API refuses fresh tokens (for example for some minutes after a hard change of the
  signing key), each page view ends the session and makes one more trip, because each trip itself ends
  well. There is no endless redirect, but each view costs three calls: the revoke of the old session's
  token, authorize and token. So about the fourth view in one minute ends on "Za dużo prób" instead of a
  public page.
- A short lock after five wrong passwords ends the long session too: `connect/authorize` ends the session
  of a locked account (ADR-0031), and a silent trip can now reach it from a public page. The user types
  the password once more when the lock is over. #1848 asks whether a short lock should keep the session.
- **An address longer than about 5,400 characters cannot make the trip.** It travels inside `state`, and
  Kestrel reads at most 8,192 characters of a request line. The normal login has the same limit.
- One more database update per sign-in, because every use renews the session.
- A page opened from a tab left open loses its `#` part, so it opens at the top.
- Users who are signed in on the day of the deploy get the cookie at their next sign-in, so they click
  "Zaloguj" once more.
- The two headers are the framework's private agreement between its server and its script. Both ship in
  the same version, and the browser suite runs on every Dependabot change of the images or packages.

## Alternatives Considered

### A. A 30-day website session (a long cookie and a long refresh token)

It needs no trip at all. Rejected by the owner and on its merits: a copied cookie would work for 30 days,
which #1014 had just ended.

### B. A session store for the website

It would make a long website session safe. Rejected. The website has no database, and the store would copy
what the sign-in server already has.

### C. The cookie for everybody who signs in

No claim would be needed. Rejected. It is a 30-day cookie for people who chose not to be remembered, and it
does almost nothing for them.

### D. `prompt=none` for every visitor

Rejected. A visitor who never signed in would be redirected on their first page.

### E. A hidden frame or a script that checks the session

Rejected. Both servers forbid framing, it needs a script of our own, and the page would show signed out
first.

### F. An attribute on each public page

Rejected. Every new page would have to remember it.

### G. Keep the cookie until `login_required`, or store a "not before" time in it

Rejected. When the sign-in server is down, nothing comes back to the website, so every public page would
end on the server's empty page until the outage is over. A time in the cookie saves one click after a rare
failure, and in a long outage it brings the bad page back after every pause.

### H. Nothing for a link in an open tab, or no script navigation on the whole site

Rejected. The first fails the main story of the ticket, a tab left open overnight. The second changes every
page change for every visitor to save about ten lines.

## Implementation Notes

- `SilentSignInMiddleware`: who makes the trip, the 204 and the time limit. Registered right after
  `UseAuthorization()`.
- `RememberedSignInCookie`, `SilentSignInMark` (in the encrypted `state`, like the restart mark of #1578)
  and `SpeculativeLoad`.
- `AuthenticationDependencyInjectionExtensions`: no `GetClaimsFromUserInfoEndpoint`;
  `OnMessageReceivedAsync` answers `login_required` before
  the OIDC handler logs it as an error; `AnswerRemoteFailureAsync` answers every other silent failure
  first; `RememberTheSignIn` writes or deletes the cookie.
- `SessionExpiryNotice.Consume` returns `false` for a signed-in user.
- Tests: `SilentSignInTests` in `Frontend.Tests.Integration` and in `Frontend.E2E.Tests`,
  `SilentSignInMiddlewareTests`, `SignInSessionTests`.

## Amendment: the login route answers Blazor's script too (2026-12-31, #1955)

`/translations` is no longer a public page: only signed-in people see the game's texts. That showed a case this
ADR had missed. Decision 5 looked at public pages only. On a page that needs a login, the redirect to the
sign-in runs before the silent sign-in, so its 204 never came into play. The script then followed the redirects
to the sign-in server with a fetch. On an address with a `#`, such as the place a save in the list ends on
(`#saved-…`), Back in a tab whose session had ended made it ask again and again, about 100 times. The glossary
and the editor redirect to such addresses too, so they must have had the defect before this change (read in the
code, not tried).

**The decision.** The login route (`/auth/login` and `/auth/register`, one method) gives the script the same 204,
with its own address in the header. Every page that needs a login passes through that route, and so does every
sign-in and sign-up link, so no other place needs to know about the script.

- The script makes one fetch of the page and one of the login route. Then the browser loads the login route in
  full, and the sign-in server is asked once.
- A click on "Zaloguj" or "Zarejestruj" used to ask the sign-in server twice, the first time for nothing. Now it
  asks once, out of the 10 calls a minute that one visitor address has.
- The 204 comes before the check that answers 503 while the sign-in server is down. So the script gets no error
  page of its own: the full load shows "Logowanie chwilowo niedostępne", and a reload there still goes on to the
  wanted page.
- The address in the header is always the request's own path and query, so it cannot lead to another site.
- `ScriptNavigation` holds the check of the `Accept` header and the answer. `SilentSignInMiddleware` uses the same
  code for public pages, which never pass through the login route.

Not taken:

- **The 204 in the cookie handler's redirect event** (`OnRedirectToLogin`). It covers the pages that need a login
  but not the sign-in links, and it wraps an event of the framework.
- **The 204 after the 503 check.** Without a copy of the discovery document, the check would run twice for one
  click.
- **The silent sign-in before the authorization.** It helps remembered users only.
- **No `#` in the address after a save.** The page would no longer scroll to the saved row.

## References

- OpenID Connect Core 1.0, section 3.1.2.1 (`prompt`) and section 3.1.2.6 (`login_required`)
- ADR-0049 (session revocation), ADR-0062 (session store), ADR-0067 (who checks what), ADR-0074
- #1014, #1099, #1208, #1578, #1814, #1848, #1849, #1955
