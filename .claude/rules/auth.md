---
paths:
  - "src/AuthSystem/**"
  - "tests/LotroKoniecDev.AuthSystem.*/**"
  - "scripts/**/check-ssr-purity*"
  - "scripts/smoke.*"
  - "tests/LotroKoniecDev.Frontend.E2E.Tests/**"
---

# Sign-in server (AuthSystem) — detail

The rules are in the root `CLAUDE.md` → "Project house rules". This file holds the detail a
session needs when it changes the sign-in server, its Razor Pages or its tests.

## Registration: no anonymous request creates an account or looks the address up (ADR-0093, #1151)

- The sign-up form and `auth/register` queue the same `RegistrationRequested` for every address. Never add
  an account lookup, a reservation check or a branch there. What depends on the address goes into
  `RegistrationRequestedProcessor`, which decides when it sends.
- Only `CompleteRegistration`, the page behind the mailed link, creates an account, and it starts
  confirmed. The sealed link holds the address and the time of the consents, so there is no row for a
  started registration.
- On that page a taken address always wins over a taken username, also after an insert that lost at a
  unique index. Otherwise a double click says that the name of the account it just made is taken (#1877).
  A reserved address (#684) answers like a taken one.
- An outbox contract with no `IdentityUserId` needs a route with `ErasePayloadOnceSent`, because an
  erasure finds rows by that id. `OutboxMessageRoutingTests` checks it.
- `ConfirmEmail`, `ResendConfirmation`, the unconfirmed branch of the sign-in page,
  `EmailConfirmationRequested` and `RegistrationAttemptedOnExistingAccount` serve only accounts and rows
  from before #1151. In tests, `UserFactory.RegisterRandomUserUnconfirmedAsync` makes such an account by
  hand.

## A request body holds at most 1 MB

`AuthSystemApiLimits.MaxRequestBodyBytes` holds for every page, `connect/token` and every JSON endpoint. The
website refuses a longer JSON body before it sends it (`JsonBodyLimitDelegatingHandler`).

## Caller values in `asp-route-*` (#681, #682)

Razor writes a tag-helper attribute through `WriteLiteral`, the page-output sink CodeQL's
`cs/web/xss` recognises, so `asp-route-returnUrl="@Model.ReturnUrl"` raised two high alerts that
blocked every merge. It was never exploitable, but that does not clear an alert, and neither does a
sanitizer that returns its input. Use a plain attribute:
`<input type="hidden" name="returnUrl" value="@Model.ReturnUrl" />` is HTML-encoded and not a sink.
A `<form>` with no `asp-*` attribute still emits its antiforgery token and posts to the current
URL, and handler binding reads the form field before the query string. `LocalReturnUrl.Sanitize`
only answers "is this target local"; the encoding at each print site keeps these pages safe.
(`Html.Raw` is a sink of its own.)

## The auth origin's own CSP (#693, #833)

`AuthSystem.API/Middleware/SecurityHeadersMiddleware` adds CSP, `X-Frame-Options: DENY`, nosniff
and `Referrer-Policy: no-referrer` outside Development. `style-src` and `script-src` are plain
`'self'`, with no nonce.

- The account pages share `wwwroot/account.css`. A rule that changes a shared class for one page
  goes at its end under that page's body class (`page-login`, `page-register`, `page-privacy`); a
  class only one page uses needs no prefix. The error pages that `BrowserErrorPage` writes use
  `wwwroot/error-page.css`. Page script goes in a file under `wwwroot` too (`login.js`). An inline
  `<style>` is dropped and the page loads unstyled.
- `form-action` lists the web client's origins, because the login POST ends in a redirect to the
  frontend's `/callback` and Chrome checks every redirect of a form. That makes the frontend's
  `ResponseMode.Query` load-bearing: OpenIddict's form_post page uses an inline script this CSP
  blocks.
- Guards: `check-ssr-purity` scans `src/AuthSystem/**/*.cshtml` (inline script and event handlers,
  any `<style>`, a `style=` attribute); smoke leg 6 (the deployed pages, and that both stylesheets
  are served); the integration suite on every Razor page endpoint; and the auth flows of the Frontend
  E2E suite (auth runs in Testing there, with the CSP on, and since #1683 the website does too), which
  fail on any `securitypolicyviolation` or a stylesheet that did not load.

## Razor Pages are rate limited by default (#692)

`app.MapRazorPages().RequireRateLimitingByDefault("auth-page-limit")` covers every account page, so
a new page needs no attribute to be covered. A page that needs a different budget says
`[EnableRateLimiting]`, one that needs none says `[DisableRateLimiting]`, and the convention leaves
both alone.

- **Never replace it with a plain `RequireRateLimiting` on that group:** `GetMetadata` returns the
  last match, and a group convention is appended *after* a PageModel attribute, so the group would
  silently eat the page's own policy (on a minimal-API endpoint the winner is the other way round).
- A page budget counts **POSTs only**: a Razor Page is one endpoint for GET and POST, so a
  send-sized budget would be spent on page views (ADR-0046's lesson, also in
  `forgot-password-limit`). The pages behind a mailed link are the exception: `auth-endpoint-limit`
  counts their views too, because such a view can read the database.
- **Mail sent to a caller-typed address gets a second budget keyed by the recipient's inbox**, not
  the IP, because an attacker rotating IPs gets a fresh IP budget every time (ADR-0055;
  registration, password reset, resend confirmation and e-mail change each have one). The key is a
  **`MailboxKey`** (ADR-0057, #835): it folds a `+tag`, Gmail's dots and googlemail.com, since
  those spellings reach one inbox. Build it from Identity's normalized form, never from the typed
  text: `ApplicationUser.NormalizedEmail` where an account exists, `UserManager.NormalizeEmail` in
  the handler where none does (the normalizer is scoped).
- **The one exception is a confirmed account's password reset, which keys on the account id:** only
  the inbox owner can confirm an account, so every permit a stranger spends mails her a working
  link, and an inbox key would let a stranger's unconfirmed `anna+x@` account use up her recovery
  budget.
- Take the permit as the last check before the send, never in the dispatch leg.

## One column, several kinds of lock (ADR-0053, #1661)

`LockoutEnd` holds the five-minute lock after wrong passwords, the lock of a scheduled deletion or an
erased account, and an operator's freeze. A password reset ends the first one on every reset path (owner
decision, 2026-12-06). That it keeps a freeze is derived, not ruled (the ADR's amendment names the
sources). `EndWrongPasswordLock` tells them apart by the time the lock ends.

The method changes the account in memory before the token is checked, and the reset's one save writes it
(#874). So nothing may save the request's `AuthDbContext` after a refused reset. A path that has to
(an audit row, for example) clears the change tracker first.

## A page that sends the reader to look for our e-mail (#1640)

The text carries `EmailNotArrivedText.Sentence`, the owner's wording about the Spam folder and the
other Gmail tabs. Never write such a hint by hand. The website has its own copy of the class.

## Time floor for answers that hide an account (ADR-0059, #840)

Login's general-failure answers, forgot-password, reset-password, confirm-email and cancel-deletion
(500 ms) and resend-confirmation (3 s), page and API alike, hand the work from the address lookup
onward to `IResponseTimeFloor.HoldAsync`. It starts the clock before the
work and waits on every exit, a throw included. Every path after the lookup still verifies exactly
one password hash (a dummy one where there is no real one) as the second layer. ADR-0059 says why
"make every branch do the same work" is not enough (#314, ADR-0056 §4). A new anonymous page or
endpoint joins the list with a test in `ResponseTimeFloorEndpointTests`. The integration host runs
a no-op floor, so only those tests see the real one. The sign-up form waits 1 s too, by the owner's
decision on #860, although it looks nothing up any more (ADR-0093 §7).

The page and the endpoint of forgot-password, reset-password and confirm-email share one service per
flow in `Services/Accounts/` (#862), which holds the lookup, the hash and the floor. Each caller writes
its log line in the answer function it hands to the service, which runs inside the floor, never after
the call: some lines exist only for a real account (ADR-0059, amendment of 2027-01-02).

## The sign-in cookie (ADR-0062, ADR-0087)

- It is `SameSite=Lax` on purpose: with Strict, a user who comes back through a link on another site is
  unknown here. A link on another site then carries the cookie too, so a new GET must not change data
  because of it. The standard sign-out (`connect/logout`) is the one that does.
- Every use at `connect/authorize` starts its lifetime again: 30 days with "Zapamiętaj mnie", 30 minutes
  without.
- The claim `remembered_sign_in` goes into the ID token only (`UserClaimDestinations`), and only for a
  remembered sign-in. The website reads that it is there, never its value.
