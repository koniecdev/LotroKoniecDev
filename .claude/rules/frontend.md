---
paths:
  - "src/Frontend/**"
  - "tests/LotroKoniecDev.Frontend.*/**"
  - "scripts/**/check-ssr-purity*"
  - "scripts/smoke.*"
---

# Frontend (Blazor Static SSR) — detail

The rules are in the root `CLAUDE.md` → "Frontend is Static SSR, enforced". This file holds the
detail a session needs when it changes the website.

- Forms post via `<form method="post" @formname @onsubmit>` (the SSR `@onsubmit` special case) or
  `<EditForm OnValidSubmit>`. Never interactive `@on*` handlers, `@rendermode`, `StateHasChanged`
  or `AddInteractive*`.
- **No inline `<script>` (#670).** The Frontend's CSP sends `script-src 'self'`, so an inline
  script is dead and only the browser console says so. Put the code in a file under `wwwroot` and
  load it with `src=`. If one truly must be inline, add a nonce in `SecurityHeadersMiddleware`,
  never `'unsafe-inline'`. That is also why `App.razor` has no import-map component. The CSP blocks
  an inline handler (`onclick=`) too.
- **A small script file is allowed for an extra the page works without (owner decision 2026-12-09,
  #1683).** "Without" means without our file: a streamed page still needs `blazor.web.js` to show its
  rows. Interactivity a page depends on stays ADR-first. `wwwroot/js/copy-text.js`, the copy buttons
  of the translation list, is the template:
  - `App.razor` loads it with `defer`. Blazor changes pages in place, so a page's own `<script>`
    would be missed or would run again on every visit.
  - It is wired by `data-*` attributes and one listener on `document`, because Blazor replaces the
    rows. The control is rendered `hidden`, and one style rule from the script
    (`document.adoptedStyleSheets`) shows it. A class or an attribute set on `<html>` or `<body>`
    does not survive a page change, and an error in an `enhancedload` listener stops Blazor's update.
  - The control's class sets no `display`: any value would show it without the script.
  - A visible control keeps its `hidden` attribute, so a browser test looks for it by its role.
- **`wwwroot/js/submit-once.js` stops a second send of a form (#1952).** A form with `data-submit-once` is sent once
  per page view, and its button shows the words of its `data-busy-label`. It is an extra: without the file a second
  click sends the form again, so the server must stay correct then. Only the catalog upload carries the mark today;
  #1569 adds the other forms. The "sent" state is an attribute on the form, because Blazor removes it when it draws
  the page again, and a variable would leave a form that looks ready and does nothing. The browser's Stop button
  ends a send with no event on the form, so the script listens to `navigateerror` of the Navigation API too.
- **`wwwroot/js/catalog-search.js` filters the names on the catalog's start page while the reader types** (#1974). It
  is an extra: without the file every name is there and Enter still looks for quests. The names come after the page, so
  the script applies the box once at its start and after every `enhancedload`, inside a `try`. An attribute marks each
  `<details>` that the search opened, as in `submit-once.js`, so it closes only those again. The rows are hidden with
  `hidden`, so no style may set a `display` on them.
- **On a streamed page, a component that draws a form before its data came awaits nothing (#369).** A streamed
  update replaces the whole component that changed, and every field in it goes back to the server's value. So
  what the reader typed or chose while the page loaded is lost, and the next press sends the old values. Give the load
  to a component of its own below the form. `Components/Pages/Catalog/CatalogStart.razor` with `CatalogGroups.razor` is
  the template. A field that needs the loaded data waits in a small component too, and it offers no change before that.
  A page that draws its form only after its one load, such as the account pages, cannot lose anything. `/translations`
  still has the defect (#1949).
- `scripts/check-ssr-purity.sh` (+ `.ps1` twin) gates all of it in **both** `pr-verify` and `ci`,
  and its self-test proves the guard still fires. Smoke leg 2 fails if a deployed page serves an
  inline script its own CSP blocks.
- **A page is compressed in the app, and only for our own site and the person (#1568).** `PageCompressionProvider`
  compresses an answer only when `Sec-Fetch-Site` is `same-origin` or `none`, because of the BREACH attack:
  another site could load a page many times with its own guesses in the address, and read a text on it, such as
  an e-mail address, from the sizes. `same-site` stays out too, because the session cookie goes with requests from every host of our
  domain. So the page after the login form is plain, and so is the one after a silent sign-in that began with a
  click on our site, and every page for `curl`, unless it sends the header.
  - The rule holds only together with `Cross-Origin-Opener-Policy: same-origin` in `SecurityHeadersMiddleware`.
    Without it, a site that opened our page in a popup can make Blazor's script load it again as our own
    request. Never drop or loosen one of the two alone.
  - Blazor writes `Content-Encoding: identity` on a streamed page that still waits for its data, and the
    framework's compression skips every answer with an encoding. So the provider removes that value first.
  - Both levels are `Optimal`, unlike in the two APIs. Brotli's fastest level packs each part of a streamed page
    almost without the parts before it, and the list comes out twice as big.
  - Only `text/html`: the static files have compressed copies from the build, and the translation file keeps
    the length that the browser's progress bar needs.
  - No cache stands in front of the website, so an answer does not say that it depends on `Sec-Fetch-Site`. A cache
    or a CDN put there later needs that header in `Vary`, or it gives the compressed page to another site.
  - A test that asks for a compressed page uses `CompressedPage` in `Frontend.Tests.Integration`.
- **A form takes at most 1 MB** (`FormBodyLimits.MaxBytes`), which holds the biggest one the site has. A
  page that needs more raises the limit for itself and for the accounts that need it, never for the whole
  site, as `ImportUploadSizeMiddleware` does for the two imports of `/import-export`. On a page that needs a login it also
  raises it for a request with no user, because without that the proxy shows a 502 instead of the redirect
  to the sign-in. Never do that on a page anyone may read. Prove it in `FormBodyLimitTests`: the in-memory
  test server does not hold the limit, so they run on Kestrel.
- **A JSON body to either API holds at most what that API reads** (1 MB, `TranslationSystemApiLimits` and
  `AuthSystemApiLimits`). `JsonBodyLimitDelegatingHandler` answers a longer one with a 413 itself. Without it
  the API closes the connection in the middle of the body, and the resilience handler takes that for an API
  that does not answer. A new client to an API that has a limit gets the handler too, outside the resilience
  handler.
- A page that draws a named form only after its data loaded puts `<PostedFormTarget>` in its
  load-failure branch (#1122). A form that hangs on a link of the service document needs it whenever the link is
  missing, because a role can change while the page is open (`CatalogImportPanel`, #1952).
- A page whose row forms change after a post (the admin's account list, #1488) also redirects
  after a success, and puts `<PostedFormTarget>` in its loaded branch for its own forms the fresh
  list no longer draws, so a second click shows the list.
- A form for a signed-in user goes on a page with `[Authorize]`. The sign-in check then runs before the
  form's token check, so a post from an ended session goes to sign-in and back instead of the bad
  request page (#1493).
- **Blazor's script leaves for the sign-in with a full page load** (ADR-0087, amendment of 2026-12-31). Its
  fetch cannot go through another site, and on an address with a `#` it would ask again without an end. So the
  login route and `SilentSignInMiddleware` answer it with the 204 of `ScriptNavigation`. A new way to the
  sign-in server does the same first.
- **A page that sends the reader to look for our e-mail** carries `EmailNotArrivedText.Sentence`, the
  owner's wording about the Spam folder and the other Gmail tabs (#1640). Never write such a hint by
  hand. The sign-in server has its own copy of the class.
- **A form that saves a row's Polish posts the tag of the text it drew (#1589).** After a stop or a refusal
  the page draws the POSTED tag again, never the fresh row's: that one would let the next press replace a
  text nobody showed the translator. Only the refusal for a changed text shows the current text and takes
  its tag, both from one read (`StaleTextRefusal`). The field named `seen-text-…` stays the first one in the
  editor's save form: Chromium matches a form by the names of its first two fields before it gives a typed
  text back on Back.
- **A returning user is signed in silently (ADR-0087).** `SilentSignInMiddleware` runs for every page, so
  a new public page needs nothing. A new page that reports on a sign-in or an error and lives outside
  `/auth` joins its `SkippedPaths`: a sign-in started there comes back to the report. The cookie
  `.lotrokoniecdev.remembered-sign-in` is written only by a finished sign-in. Never put it back after a
  failed one: the next page would start the trip again, without an end.
