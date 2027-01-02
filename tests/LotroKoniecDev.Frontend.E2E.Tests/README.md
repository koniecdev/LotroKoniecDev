# LotroKoniecDev.Frontend.E2E.Tests

Browser end-to-end tests for the Blazor SSR Frontend, driven with **Playwright + xUnit + Shouldly**
over a full stack that the test **boots itself via Testcontainers**: no `docker compose`, no shell
scripts, no FluentDocker. Rationale and topology: **[ADR-0009](../../docs/adr/0009-browser-e2e-playwright-via-testcontainers.md)**.
The rules shared with the TMS E2E suite (off the PR gate, images by ID) are in
[`tests/CLAUDE.md`](../CLAUDE.md).

## How it works

`PlaywrightStackFixture` (one xUnit collection fixture) boots, on a single private Docker network:

```
postgres ─ migrator ─ rabbitmq ─ auth-api ─ tms-api ─ frontend ─ mailpit ─ playwright(browser)
```

- Every app service has a DNS alias and serves **HTTPS** (`https://auth-api:8443`, `https://frontend:8443`).
- The **browser is a container too**: a Playwright `run-server` container built by hand, because
  the `Testcontainers.Playwright` module hard-codes a `localhost` readiness probe and leaves out
  run-server's `--host`, and both break on Playwright v1.55+ images (see
  `PlaywrightStackFixture.StartBrowserAsync`). The host test connects to it over WebSocket
  (`Chromium.ConnectAsync(ws://host:mappedPort/)`). The browser and the Frontend's OIDC
  back-channel are on the **same** network, so `https://auth-api:8443` resolves the same way for
  both, and the single-`Authority` OIDC constraint (ADR-0006) holds.
- HTTPS is required, because the OIDC correlation cookie is `SameSite=None`. The cert is
  **generated in C#** (SAN: the service names), and the back-channel services trust it via an
  inline root entrypoint.
- The Frontend and the auth host run in `Testing`, not `Development`, so both send their real CSP
  (#693, #1683).
- **Mailpit** receives the "finish registration" e-mail, so registration is real and so is the page
  behind the link, where the account is made. The host test reads the link through Mailpit's HTTP API.

`ConnectAsync` drives a browser **inside a container**, so the host needs **no**
`playwright install`, only the NuGet driver, restored on build.

## Running locally

```bash
# Requires a running Docker daemon. First run builds 4 images + pulls the Playwright image (~2 GB).
dotnet test tests/LotroKoniecDev.Frontend.E2E.Tests

# Reuse the app images this worktree built last time (skip the in-fixture docker build):
SKIP_DOCKER_BUILD=true dotnet test tests/LotroKoniecDev.Frontend.E2E.Tests
```

The images are tagged per worktree as `<repository>:fe-e2e-<folder>-<hash>`: the suite name, the
worktree's folder name, and 8 hex characters of a hash of the solution path (#884). The TMS suite
uses the `e2e-` prefix. So two worktrees can run the suite at the same time, and each run tests its
own code. Never run the same suite twice at the same time in **one** worktree: the second build
takes the tag, and the first run fails with `pull access denied for sha256` (#889).

A run leaves one image set per worktree behind. When you delete a worktree, remove its images by
hand. Copy `<folder>-<hash>` from the first listing:

```bash
docker image ls --filter label=lotrokoniecdev.e2e --format '{{.Repository}}:{{.Tag}}'    # all worktrees
docker image ls --filter label=lotrokoniecdev.e2e --format '{{.Repository}}:{{.Tag}}' \
  | grep -F -- '-<folder>-<hash>' | xargs -r docker image rm                             # one worktree
```

Without Docker the suite fails fast, because it cannot boot the stack. It is **off the PR/CI gate
by name** (`*.E2E.Tests`) and runs through `.github/workflows/e2e.yml` (job `e2e-frontend`): by hand
with `workflow_dispatch`, on its own only on Dependabot PRs that touch `Directory.Packages.props`,
`.config/dotnet-tools.json`, a Dockerfile (CI-03 / #433) or `compose.hetzner.yaml`, whose RabbitMQ pin
the stack's broker runs (#1739), or as a local run.

## Look at a changed page

`/ticket` step 7 asks for pictures of a changed page (#1934). Write a test like this one in `Look/`. Git
ignores that folder and only `-p:Look=true` compiles it, so it reaches no commit and no other test run.

```csharp
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

namespace LotroKoniecDev.Frontend.E2E.Tests.Look;

public sealed class GlossaryLook : E2ETestBase
{
    [Fact]
    public async Task Look()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/glossary");
        await Page.Locator("details.glossary-add").WaitForAsync();
        await Page.SaveLookAsync("glossary-opened");

        await Page.Locator("details.glossary-add > summary").ClickAsync();
        await Page.SaveLookAsync("glossary-add-form", Page.Locator("details.glossary-add"));
    }

    public GlossaryLook(PlaywrightStackFixture fixture) : base(fixture)
    {
    }
}
```

```bash
LOOK_DIR=<scratchpad>/<n>-look-<short SHA> dotnet test tests/LotroKoniecDev.Frontend.E2E.Tests -p:Look=true --filter "FullyQualifiedName~.Look."
```

- `SaveLookAsync(name, part)` writes into `LOOK_DIR`, at 390, 1280 and 1920 px: the page from top to
  bottom as `<name>-<width>-1.png`, `-2.png` and so on, and the edges of its fields and buttons as
  `<name>-<width>.txt`. Each picture repeats the last 120 px of the one above it.
- With `part` it saves only that element, cut at its edges. Save the whole page once, then the changed
  part in each other state. A state that can push or cover something outside the part is saved whole too.
- Start each name with the page's name: a second look with the same name replaces the first one.
- Two controls of one row are level when their `top` and their `bottom` differ by at most 1 (rounding).
  Checkboxes and radio buttons are not listed: check them in the picture.
- The cookie notice lies across the first website page a test opens. Without a sign-in, open another
  page first, unless the notice is what you look at.
- Never set `SKIP_DOCKER_BUILD=true` after a change under `src/`: the pictures would show the old page.
- Wait for something only the new state shows before you save it. `Flows/` shows how to reach most
  states, and `Fixture.TranslationRows` fills the list and the editor.
- What shows only after a scroll or a jump, such as a row under the top bar, needs its own
  `Page.ScreenshotAsync`: `SaveLookAsync` scrolls to the top first.
- The sign-in pages are under `Fixture.AuthBaseUrl`. The last e-mail to an address is at
  `http://mailpit:8025/view/latest.html?query=to:<address>`. That page answers 404 until the e-mail is
  there, so open it again until it answers 200.
- Caddy's „Zaraz wracamy” page is not in this stack: pass its HTML from `.docker/hetzner/Caddyfile` to
  `Page.SetContentAsync`, with real text in place of `{args[0]}`, `{args[1]}` and `{args[2]}`.

## Locator strategy

Per Playwright's guidance: `GetByRole` / `GetByLabel` first (the form labels and the nav
buttons/links), with `data-testid` **only** where there is no stable accessible name: the two
consent checkboxes and the post-action state panels (`register-success`,
`complete-registration-success`).
See `Infrastructure/Locators.cs`.

## Flows covered

One test class per flow, in `Flows/`:

- `RegisterConfirmLoginLogoutTests`: register → username and password behind the Mailpit link → login
  (FE OIDC) → logout.
- `SignUpSecondSendTests`: a double click, a reload and Back on both steps of the sign-up send each form
  once and never say that the new account's name is taken (#1877).
- `AuthPagesContentSecurityPolicyTests`: the auth pages break no rule of their own CSP.
- `OneTimeLinkBackTests`, `OneTimeLinkReloadTests`, `OneTimeLinkDoubleClickTests`: a used one-time
  link never shows a live form again.
- `SubmitOnceButtonTests` and `ChangeEmailSuccessStyleTests`: the busy button and the success
  style of the e-mail change page.
- `CookieConsentBannerTests`, `SelfHostedFontsTests`, `AccountGdprSelfServiceTests`: the LEGAL
  pack (cookie banner, no Google font hosts, data export and account deletion under "Moje konto").
- `HomeDiscordBannerTests`: the home page's Discord band sits right on top of the footer on short and
  tall screens, and keeps its own width on a screen wider than the strip.
- `HomeLayoutTests`: the home page's player and translator boxes have the same height side by side,
  the big percentage is centred against its text, and the gap between the boxes and between the
  sections is 24 px on a wide screen and 20 px on a phone (#1572); a one-line step is as tall as its
  badge with its text centred on it, a wrapped step keeps its first line there, and on a 360 px phone
  the hero jump lands below a visitor's top bar (#1575); at
  320 px, where the Discord pill takes a row of its own, at 360 px with larger text, where the pill wraps
  too, and at 1024 px signed in, where the links take a second row, the hero jump still lands below the
  bar (#1590); at 300 px with larger text a visitor's links take two rows instead of scrolling sideways, and
  the jump lands below that bar too (#1955); every button of the hero and of both boxes keeps its label on one
  line inside its row, at 360 px for a visitor and signed in, and at 900 px signed in, where the boxes have just
  moved side by side, and the signed-in pair shares one row at 1280 px (#1582).
- `ActionRowLayoutTests`: on a 360 px phone the two buttons of the e-mail change form and the two above the
  history of one glossary term keep their labels on one line and stay in the form and on the screen, and at
  1280 px each pair shares one row (#1582), with both buttons equally tall (#1935).
- `FormRowLayoutTests`: at 1280 and 1920 px the fields and the buttons of one form row are level: the two forms of a
  glossary term, its terms file, the search on the glossary and on the catalog's start page, the catalog's filter, the
  import and both forms of „Wersje gry”, and the two buttons of a delete question; at 390 px the fields stack, each with
  its own hint, and the form that changes a term stays in view when its table is scrolled sideways; at 390 and 880 px
  „Wczytaj” stands right under the hint of its file field (#1935).
- `LinkLookTests`: a link in the text of a page, and the editor's two links to the rows with the same English, have the
  accent colour and an underline, and another colour under the mouse; menu links, cards and buttons have no underline,
  and a gold button keeps the colour of its label under the mouse (#1935).
- `TopBarLayoutTests`: the Discord pill sits at the right end of the logo's row on a 360 px phone and on
  a row of its own at 320 px, the bar never scrolls sideways, and the links take a second row only when
  they do not fit, with "Wyloguj" as tall as the other links (#1590); signed in, that second row still
  holds all of them at 900 px (#369).
- `PageWidthTests`: the page is as wide as the window up to 1920 px and centred on a wider one; the
  terms document stops at its width on a 1400 px page (#1572).
- `FooterLayoutTests`: the footer's columns sit side by side and stack on a phone, the risk note
  starts at the left edge with a readable line on every page, and the bottom row is split to both
  sides (#1575); the partner logo keeps its size in its column, with a link as big as the image, and
  loads the whole file, and no column's words spill out at 641 px, the narrowest four-column width
  (#1681).
- `SignUpFromTheTopBarTests`: the top bar's "Zarejestruj" → the sign-up form (`prompt=create`) →
  finish from the mail in a second tab → "Przejdź do logowania" → log in → back on the website, signed
  in (#1575).
- `SilentSignInTests`: a user who ticked "Zapamiętaj mnie" is signed in on a public page with no click,
  after the browser was closed, through a link in a tab left open, and on Back to an address with a `#`.
  A user who did not tick it, one who signed out and a visitor who never signed in are not sent to the
  sign-in server (#1099). Back to a saved row of the list when both sessions are over opens the sign-in form
  after one try, a click on "Zaloguj" asks the sign-in server once, and an old link to the list opens the
  same list, filters included, after the sign-in (#1955).
- `LostSignInTests`: a sign-in page left open longer than its cookie lives, and an old return address
  opened again with and without a website session: each ends signed in on the wanted page, with one
  password (#1578). The double return on Back has no flow here: Chromium stores no redirect from a site
  with a self-signed certificate, so `Frontend.Tests.Integration` pins the `no-store` header instead.
- `EditorLayoutTests`: the editor's English and Polish boxes are 24 px apart side by side and 20 px
  apart stacked on a phone (#1572); on a phone every button of the save row stays inside the form with
  its label on one line (#1585), at 360 px too with the longest label of the fill button (#1582).
- `EditorHistoryTests`: the admin saves and approves two texts on a phone, puts the older one back from
  the history, and the history shows it on top as the text in the game; a long text and the restore button
  stay inside a 390 px page (#50).
- `TranslationsFilterLayoutTests`: the translation list's filter row keeps every control inside the
  form and the search and status fields wide enough on every desktop width, shares one row on a wide
  screen, and stacks its fields on a phone.
- `TranslationListCopyTextTests`: one click on the copy icon puts the row's exact English on the
  clipboard, and „Skopiowano” shows for two seconds, for a screen reader too; the next page and Back; a
  second click; leaving the list while the label shows; a refused copy; our script file blocked, or a
  browser that cannot copy, which shows no icon; the label, whole on a phone and under the top bar, with no
  row moved, and next to its icon when the page scrolls; the icon, in high contrast too; and the website's
  own CSP, which must not block any of it (#1683).
- `TranslationListWayBackTests`: search + status + page 2 on the list → "Edytuj" → save →
  "Wróć do listy" shows the same list (#1452); a click on a FileId opens the whole file in a new tab,
  and the first tab keeps its address and an unsent tick (#1756).
- `TranslationListInlineSaveTests`: "Edytuj tutaj" on a row below the fold → save → the same list,
  scrolled to the saved row below the navbar; a refused save stays in its open row; a row the save
  took out of the status filter leaves a note in its place; bulk approve still works (#1493).
- `EditorSaveAndNextTests`: "Zapisz i następny" three times through an untranslated search opens the next
  row each time; on the last row of a page it opens the first row of the next page, and "Wróć do listy"
  shows that page; an approved row that starts with a line break, passed with no edit, stays approved
  and the press ends on the list after the last row (#1490); "Następny" on an empty untranslated row
  opens the next row, and the skipped row is still untranslated on the list (#1585).
- `EditorStaleSaveTests`: the same row open in two tabs: the second save is refused and shows the first
  one's text, and its second press saves; after a full page load, Back brings a typed text back only while
  the row still shows the same Polish (#1589).
- `GlossaryTests`: the admin adds a term, the editor lists it next to the English, a text without its
  Polish stops the save once and „Zapisz mimo to” saves it, and a text with the Polish saves at once; on a
  phone the glossary page never scrolls sideways; and Back never puts an old text into the form that changes
  a term, next to a newer version (#1369).
- `CatalogTests`: a search, a sort by „Nazwa” in both directions and the second page of `/catalog` work
  together through the address, and the page never scrolls sideways, also with a very long kind typed into the
  address; what is typed into the filter form while the list loads stays there (#369). Its quests come from
  `CatalogSeed`, which uploads a small zip through `/import-export` as the admin (#1952). An import replaces
  every quest and deed, so another flow that imports a zip must carry these too.
- `CatalogStartTests`: the start page of the catalog (#1974): from a zone to its list, to a quest and back with the
  zone kept; a zone that opens to its parts, by the keyboard too; the search box, which finds a name without its
  accent, opens what has a match and says when nothing does; Enter, which looks for quests, also with our script file
  blocked; Back, after which every name is there again; what is typed before the names load, on a full load and on a
  page that Blazor changes in place; and no sideways scroll with everything open.
- `DashboardCatalogTests`: the sums of the catalog on „Panel” (#372) have the names, the order and the numbers of the
  start page; a click on „Fabuła”, and its address on a full load, scroll to that closed group below the navbar; the
  keyboard goes on from there; and no row is cut, and no name covers a number, on a phone.
- `CatalogImportTests`: the admin sends a file that is not a zip and reads why it was refused, then sends the
  zip of `CatalogSeed` and reads its counts; a double click sends the zip once; and the button works again
  after a stopped upload, and when the page comes back from the browser's cache or Blazor draws it again (#1952).
- `CatalogEntryTests`: from the list to a quest's page, from one of its texts to the editor, and back; „Zaznacz
  gotowe” ticks the saved text and „Zatwierdź zaznaczone” approves it; Back never puts an old tick on a newer text;
  and the page never scrolls sideways on a phone (#370). Its quest has a text of every sort the page shows, and a
  token of its own, so `CatalogTests` does not count it.
- `EditorCatalogEntryTests`: a whole quest walked in the editor, from a filtered catalog list to its last text and
  back to the same list; a typed text does not follow a link to another text; and on a phone a long name breaks and
  the links to the neighbours share a line (#371). Its quest has a token of its own too.
- `CatalogQuestToPlayersFileTests`: one quest all the way (#373). The admin uploads the catalog, a translator finds the
  quest and saves two of its texts, the admin approves both on the quest's page, and the file that the players download
  with no sign-in holds these two and no other text of the quest. The upload alone changes no translation row and
  builds no players' file; no page shows that, so two SQL reads of the fixture tell. Its quest is a real one from the
  LOTRO Companion sample of the API's tests, and only this flow's zip has it, next to all the other ones of
  `CatalogSeed`.
- Both list flows, `CatalogTests`, `CatalogStartTests`, `DashboardCatalogTests`, `CatalogEntryTests`, `EditorCatalogEntryTests`, `CatalogQuestToPlayersFileTests`, `EditorLayoutTests`, `EditorSaveAndNextTests`, `EditorHistoryTests`, `EditorStaleSaveTests`, `GlossaryTests`, `FormRowLayoutTests` and `LinkLookTests` get their rows from `TranslationRowsSeed`
  (`PlaywrightStackFixture.TranslationRows`):
  the first flow that needs them signs in as the admin the auth host seeds
  (`PlaywrightStackFixture.Admin`), registers a game version and uploads one `exported.txt` built in
  memory. An import removes every row it does not carry, so the flows share that one import, and each
  flow's English carries a token no other flow uses (ADR-0009 §5 amendment).

> PL-only: the Auth pages and the FE nav are Polish-only (no culture routing), so there is no
> culture parameter.
