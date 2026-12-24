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
  never `'unsafe-inline'`. That is also why `App.razor` has no import-map component.
- `scripts/check-ssr-purity.sh` (+ `.ps1` twin) gates all of it in **both** `pr-verify` and `ci`,
  and its self-test proves the guard still fires. Smoke leg 2 fails if a deployed page serves an
  inline script its own CSP blocks.
- A page that draws a named form only after its data loaded puts `<PostedFormTarget>` in its
  load-failure branch (#1122).
- A page whose row forms change after a post (the admin's account list, #1488) also redirects
  after a success, and puts `<PostedFormTarget>` in its loaded branch for its own forms the fresh
  list no longer draws, so a second click shows the list.
- A page anyone may read that draws forms for a signed-in user carries
  `[Authorize(Policy = ReadOnlyForVisitorsPolicy.Name)]`, not `[AllowAnonymous]`. The sign-in
  check then runs before the form's token check, so a post from an ended session goes to sign-in
  and back instead of a blank 400 (#1493).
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
