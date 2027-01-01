# ADR-0040: Authorization-aware HATEOAS link emission, and an anonymous TMS service document

**Status:** Accepted (amended 2026-11-27 — see "Amendment: a write that changes more than its address names"; amended 2026-12-05 — see "Amendment: a save goes to the address of the row's text"; amended 2026-12-24 — see "Amendment: a second state rule drops the save link" and "Amendment: a save names the text it replaces"; amended 2026-12-26 and 2027-01-01, the last two amendments)
**Date:** 2026-08-05
**Decision-makers:** Solo maintainer
**Related:** #608 (the ticket), #309 (anonymous translation browsing), #153 (link-driven frontend affordances), ADR-0031 (deletion grace window — the auth link set this must not disturb), `LinkFactory`, `DiscoveryLinkFactory` (both systems), `DiscoveryCache` (frontend)

## Context

The TMS advertised one link — `self` — from a root that required a bearer token. Two consequences,
both load-bearing:

1. **Nothing was discoverable.** `TranslationSystem.Contracts/Hateoas/Rels.cs` carried actions
   (`upsert`, `approve`, `register`, `delete`) and pagination, but no vocabulary for entry points. So
   every client hardcodes paths: the frontend six of them, the CLI
   `api/v1/translation-files/pl` in `TranslationFileDownloader`.
2. **The one client that most needs discovery could not reach it.** Three TMS endpoints are
   deliberately anonymous — `GetTranslationFile` (the CLI's download, #309-era decision),
   `GetPublicProgress` (the public home page) and `ListTranslations`. An unauthenticated client had
   no way to learn about any of them. *(2026-12-31, #1955: `ListTranslations` needs a sign-in now.)*

The frontend was already written against the fixed shape: `DiscoveryCache` keys its TMS entry by auth
state precisely because "the API tailors its HATEOAS link set per role". The API never delivered that
tailoring.

The obvious fix — branch on roles inside `DiscoveryLinkFactory` — restates each endpoint's
authorization rules in a second place. Those two places then drift, and a HATEOAS link that lies is
worse than no link: the client renders an affordance and the server answers 403.

The complication is blast radius. `LinkFactory` lives in the shared `Utilities/LotroKoniecDev.Hateoas`
project and serves **both** APIs. Auth discovery works correctly today and the frontend depends on it
hard: `DiscoveryCache` throws `AuthenticatedLinksDegradedException` and force-signs-out the session
when an authenticated caller does not get `export-account-data` back. A regression there silently
breaks the whole account section.

## Decision

### 1. A link is emitted only when the caller would be allowed to follow it

`ILinkFactory.CreateAsync` resolves the target endpoint's URI as before, then replays ASP.NET's own
authorization decision for that endpoint against the current request's caller. The endpoint's policy
stays the single source of truth; no link factory restates a role rule.

The evaluation mirrors `AuthorizationMiddleware` step for step:

1. Find the target `Endpoint` via `IEndpointAddressScheme<string>` — the same address scheme
   `LinkGenerator.GetUriByName` just used, so it is a dictionary lookup on the very endpoint whose
   URI was generated, not a second and possibly divergent match.
2. `IAllowAnonymous` metadata short-circuits to allowed, exactly as the middleware does. **The order
   matters and is not cosmetic:** `AllowAnonymousAttribute` does not implement `IAuthorizeData`, so
   under an authorized-by-default app an anonymous endpoint *still* combines to the fallback policy
   (verified against .NET 10 — a `MapGet(...).AllowAnonymous()` yields
   `DenyAnonymousAuthorizationRequirement` from `CombineAsync`). Evaluate the policy first and every
   public endpoint's link disappears for the guests it exists for.
3. `AuthorizationPolicy.CombineAsync(provider, authorizeData, policies)` folds the endpoint's
   `IAuthorizeData` with the application's **fallback** policy — verified: an endpoint with no
   authorization metadata at all combines to the fallback, not to `null`. This is what makes an
   authorized-by-default API (the TMS sets a `RequireAuthenticatedUser` fallback) fail closed for an
   endpoint that carries no metadata of its own.
4. A null policy means allowed. Otherwise `IAuthorizationService.AuthorizeAsync(user, null,
   policy.Requirements)` decides.

**Rejected: hand-rolled role checks in each discovery factory.** Simpler, and wrong for exactly the
case the tests now pin — a correctly-signed token whose role is neither `Admin` nor `Translator`
clears `RequireAuthenticatedUser` but not the role policies. A hand-written `isAuthenticated` branch
would have advertised the translator surface to it.

**Consequence accepted: the whole link-building chain became async.** `IAuthorizationService` is
asynchronous and blocking on it is not an option, so `Create` → `CreateAsync`, every aggregate/
pagination/discovery factory method gained an `Async` suffix, and `HateoasResults.Ok`'s attacher went
from `Action<T>` to `Func<T, ValueTask>`. Seven endpoint call sites across both APIs. The delegate is
still only invoked when the client asked for the HATEOAS media type, so plain-JSON callers pay
nothing.

**Consequence accepted: `ILinkFactory` is now scoped, not singleton** — it depends on the scoped
`IAuthorizationService`. DI validation (`ValidateScopes` + `ValidateOnBuild`, #572) would have caught
the captive dependency at startup; the registration was changed deliberately instead.

No per-request caching of the resolved policy. `CombineAsync` builds a small object and the
requirements in play are role/claim checks that complete synchronously; a discovery document is ten
links. Caching is available later (`IAuthorizationPolicyProvider.AllowsCachingPolicies` is the same
guard the framework uses) if a profile ever justifies it.

### 2. The TMS root is anonymous; its contents are claims-aware

`Discovery` gets `.AllowAnonymous()`. This is the one deliberate hole in the authorized-by-default
house rule, and it is safe for a specific reason: **the endpoints advertised to an anonymous caller
are themselves anonymous**, so the document leaks nothing the caller could not already reach. This is
how OIDC discovery and service documents work everywhere, and it is what lets the CLI — and the M4
Avalonia app — bootstrap without credentials. The admin surface stays hidden through claims-aware
link emission, not by walling off the root.

The endpoint is mapped through `MapEndpoints(endpointsGroup)` like every other `IEndpoint`, so it
stays inside the rate-limited group; the anonymous root is not a free unauthenticated hit in
production.

A bearer the API refuses (expired, unknown key) is simply not a caller identity on an anonymous
endpoint: the request succeeds and returns the guest link set rather than 401. Token rejection is
still enforced on every protected route.

### 3. Discovery advertises entry points; id-keyed affordances live on the resource that carries the id

Only parameterless routes belong in the service document. `import`
(`POST /api/v1/game-versions/{id}/import`), `delete` and `approve` need an id, and
`LinkGenerator.GetUriByName` cannot resolve a route whose required values are missing — it would
return null and log a warning on every request.

So the ticket's "admin sees register/delete/import" is satisfied across two representations, not one:
`register` is an entry point and ships in the document; `delete` was already on the game-version item
and `import` joins it there. That is also the correct hypermedia shape — a client learns an id by
following `game-versions`, and the affordances for that id arrive with it.

`import` is advertised to an admin on any version that is **not** `Superseded`: re-importing into an
already-processed version is legal (`MarkAsProcessed` refuses only the superseded state), so unlike
`delete` the affordance survives processing.

The alternative — templated links (`{id}` in the href plus a `templated` flag on `LinkDto`) — would
change the link contract in both bounded contexts to buy a client one round trip. Not now.

### 4. The rel vocabulary

Kebab-case, matching the existing style. These names are a frozen public contract:

| Rel | Target | Visible to |
|---|---|---|
| `self` | `GET /` | everyone |
| `translation-file` | `GET /api/v1/translation-files/pl` | everyone |
| `progress` | `GET /api/v1/progress` | everyone |
| `translations` | `GET /api/v1/translations` | translator+ (everyone until #1955, 2026-12-31) |
| `translation-stats` | `GET /api/v1/translations/stats` | translator+ |
| `game-versions` | `GET /api/v1/game-versions` | translator+ |
| `contribution-data-export` | `GET /api/v1/translators/me/data-export` | any authenticated caller |
| `bulk-approve` | `POST /api/v1/translations/approve` | admin |
| `register` | `POST /api/v1/game-versions` | admin |

`upsert` was in this table until the 2026-12-05 amendment below: it now lives on each row, at
`PUT /api/v1/translations/{id}/translated-text`, and the service document no longer offers it.

`translation-file` resolves with `lang = SupportedLanguages.Polish`. Polish is the only language the
platform serves, and the constant already exists; a second language means a second rel or a templated
link, decided then.

## Consequences

### Good

- A client can bootstrap from `GET /` with no credentials and no hardcoded paths. The CLI's
  `api/v1/translation-files/pl` and the frontend's six constants become removable in follow-ups.
- Role rules exist once, at the endpoint. A policy change on an endpoint changes its links
  automatically — the drift that made the alternative unattractive cannot happen.
- The redundant role predicates left in `TranslationAggregateLinkFactory` /
  `GameVersionAggregateLinkFactory` are now a second gate over the same truth, not the only gate.
  They stay because they also carry the **state** rules (`isRemoved`, `Draft`/`NeedsReview`,
  `Unprocessed`, `Superseded`), which authorization knows nothing about.
- Auth API output is provably unchanged: its endpoints already carry explicit `AllowAnonymous` /
  `RequireAuthorization()` metadata that matches the hand-written `isAuthenticated` branch exactly,
  and the full auth integration suite (341 tests, including `DiscoveryHateoasTests` and
  `AccountAggregateHateoasTests`) passes untouched.

### Watch

- **The frontend's TMS discovery cache has no degradation guard yet.** Its auth leg throws
  `AuthenticatedLinksDegradedException` when an authenticated caller does not get
  `export-account-data` back; the TMS leg has no equivalent, because until now a dead bearer produced
  a 401 there. With an anonymous root a dead bearer instead yields the guest link set, which the
  1-day `HybridCache` entry would freeze under the authenticated key. It is **unreachable today** —
  `GetTranslationSystemDiscoveryAsync` has no production caller; only the auth leg is consumed
  (`AccountLoader`). The follow-up that makes frontend pages read TMS discovery must add the mirror
  guard, keyed on `contribution-data-export` (the rel every authenticated caller has).
  **Resolved (2026-09-23, #825):** both legs carry the guard, and the TMS leg has production callers.
  `AuthenticatedLinksDegradedException` is gone: the cache marks the session dead and serves the
  degraded set without caching it under either key, as TheKittySaver does.
- Every link now costs one policy evaluation. Trivial at today's link counts; revisit if a
  collection ever emits links per row at a scale where it shows.

### Neutral

- Link factories read `await _linkFactory.CreateAsync(...)` inside `AddIfPresent`. The
  `AddIfPresent` collection idiom and the null-on-unresolvable behavior are unchanged.
- The link factory **fails closed**: an endpoint name that cannot be located advertises nothing.

## Amendment: a write that changes more than its address names (2026-11-27, #1587)

Owner decision on #1587: an action that changes more resources than the one its address names gets
its **own endpoint and its own rel**. It is never a flag or an option on an existing write.

- **Why.** A client learns what an action does from its rel. A flag on `upsert` would hide a write of
  many rows behind a one-row affordance: one rel would then have two budgets, two failure rules and two
  answers, and a client could not be offered the one without the other. With its own rel the server
  decides, per caller and per state, whether the bigger action exists at all (§1).
- **Where the link goes.** On the representation where the server knows the state rule that decides
  the action, which is not always the resource the address names. The first case is `fill-identical`
  (`POST /api/v1/translations/{id}/fill-identical`, spec 0019): its state rule is "at least one
  other row with the same English has no approved translation" (an empty row or, since #1648, a draft),
  which the panel of identical rows (`same-source-text`) already computes,
  so the link is on that panel and not on the row. It is id-keyed, so it stays out of the discovery
  document (§3).
- **What stays.** Every rule above: the link is replayed against the target's policy, and a link
  factory adds only state rules. Adding the rel is cheap (ADR-0041); its name is frozen once shipped.

## Amendment: a save goes to the address of the row's text (2026-12-05, #1588)

Owner decision on #1588 (written into the ticket on 2026-11-27): the save of a row's Polish moves from
`PUT /api/v1/translations`, which named the row in its body, to the row's own address,
`PUT /api/v1/translations/{id}/translated-text`, with only `{ translatedText }` in the body.

- **Why.** The old save broke §3: it changed one row, but its address was the list's, so the
  service document offered it as if it were an entry point. Its body was not what the address holds,
  so it was a function call sent with a `PUT`. Now the address names the row, the body is the whole
  text the edit form shows (the waiting proposal, else the live text), and a save is a real `PUT` on
  that small resource.
- **The rel.** It keeps the name `upsert`, because rel names are frozen (ADR-0041); only its href
  changes. It sits on each row (the detail and the list items) that is not removed, and it leaves
  the service document, as §3 requires for an id-keyed affordance. No `GET` is added on the new
  address: the row already carries its text.
- **What the website does.** It follows only the `upsert` link of the row it loaded for that request
  (#610). A row that does not load sends no save; a loaded row with no link gets the API's own 422
  sentence for a removed row, because removal is the only state rule that drops the link. The
  list's save form hands over only the row's id, so the website reads the row at its detail address
  (`{translations href}/{id}`, a bounded exception the editor already had) and follows that
  row's link. That read is the price: a list save and its redirect now cost three API requests
  instead of two, so a plain translator's 100 requests a minute per address (ADR-0054) still allow
  about 33 list saves a minute.
- **No shim.** Breaking API changes are free in 0.x (#1344), and only the website used `upsert`, so
  the old address is gone (405).
- **What stays.** Every rule above. The link is replayed against the target endpoint's policy, and
  the link factory adds only the state rule (removed).

## Amendment: a second state rule drops the save link (2026-12-24, #1421)

Until #1421, removal was the only state rule that took `upsert` and `same-source-text` off a row, and
the amendment above says so. A row with nothing to translate (status `NothingToTranslate`, wiki
`Mechanizm-diff`) takes no Polish either, so it also carries only `self`, in the detail and in the list.

- **What the website does.** A loaded row with no `upsert` link gets the API's own 422 sentence for its
  case. The website picks the sentence by the row's status: `NothingToTranslate` is "nothing to
  translate", any other status is "removed". A removed row can have the status too. Both sentences are
  then true, and the page shows the first.
- **What stays.** Every rule above. A link factory adds only state rules, and the row's own status is
  one. A later state rule that drops the link needs its own sentence on the website in the same change.

## Amendment: a save names the text it replaces (2026-12-24, #1589)

The save of #1588 is a real `PUT` on the row's text, but it carried only the new text. When two people had
one row open, the second save replaced the first one's text and told nobody. Owner decision (2026-11-27, in
the ticket): such a save is refused, the translator sees the other person's text, and their own text stays in
the field.

- **The rule.** HTTP has a standard answer to a lost update: the conditional request (RFC 9110 §13.1.1). Each
  row carries `translatedTextETag`, the entity tag of the text it shows (the waiting proposal, else the live
  text). The save sends it back in `If-Match`. A tag of another text is a **412**, and no tag is a **428**
  (RFC 6585). `*` counts as no tag, because it names no text the caller saw. The tag stands in the row and not
  in an `ETag` header, because #1588 added no `GET` on the text's address, and RFC 9110 §9.3.4 forbids a
  validator on the answer to a `PUT` whose text the server may change (#1476).
- **The tag is a hash of the shown text.** Not `xmin` and not `UpdatedAt`: both move when a reviewer approves
  the text or an import changes the English, and a translator must not be refused for that. Not the id of the
  shown proposal either: an approval again makes a new proposal with the same text.
- **The same text is never a conflict.** When the row already shows the typed text, the save answers 200 and
  writes nothing, whatever tag came with it. That covers a retry after a lost answer, a double click and two
  people who typed the same text. So the `PUT` is idempotent now.
- **The fill takes the same check for its own row.** `POST …/fill-identical` takes the same header. This is a
  deliberate deviation: RFC 9110 speaks of the resource at the request's address, and that address has no
  representation of its own. One header and one rule for both writes is worth more here.
- **Order.** The checks that need no tag come first (400, 404, 422), then the tag, then the save permit
  (ADR-0072 §4). So a refused save changes nothing and spends nothing.
- **What the website does.** Each save form carries the tag of the text it drew. The page keeps that tag after
  every stop and refusal except this one: the tag of the row it loads for the post would let the next press
  replace a text nobody showed the translator. After this refusal it shows the current text and takes that
  text's tag, so the second press saves. It sends the tag only in its own shape (`docs/API.md`).

Not taken:

- **A field in the body and a 409, as an approve does with `updatedAt`.** It is less code, but #1588 made the
  body "only the text".
- **The shown text itself in place of the tag.** A browser sends line breaks as CR LF, so a row whose text holds
  a bare LF would be refused for ever.
- **The current text in the 412 answer.** An error has no place for data, and the page has usually read the row
  already.
- **Comparing the tags on the website.** It would be a second copy of the rule, with no log line.

## Amendment: a row keeps its history link when it loses the others (2026-12-26, #50)

A translation carries `history` (`GET /api/v1/translations/{id}/history`) in the detail and in the list,
for every caller with the translator role. The two state rules above (removed, `NothingToTranslate`)
drop `upsert` and `same-source-text`, but not this link: a row that takes no Polish any more still has
the texts it had, and spec 0014 gives every row a history. So such a row now carries `self` and
`history`, not `self` alone.

- **The restore has no rel of its own.** It is the `approve` link on an older approved proposal in the
  history. A state rule adds it there: the proposal is approved, it is not the live one, and the row is
  not removed. A client tells a restore from an approval by the proposal the link sits on.
- **What stays.** Every rule above. The history's link is replayed against its endpoint's policy, and it
  stays out of the discovery document, because it is id-keyed (§3).

## Amendment: the two links of a send-back (2027-01-01, #1345)

- **`reject` sits on the waiting proposal**, in the detail, in the list and in the history, next to `approve`. Its
  state rules are: the proposal waits, the row is not removed, and the caller did not write the text. The last one is
  the first rule here that asks who the caller is. It is a state rule and no role check: the policy of the endpoint
  says who may send a text back, and the author of a text is a fact about that text (spec 0014). The link factory gets
  the caller's translator id from the endpoint (`TranslationLinkCaller`), and a caller with no profile gets no link.
- **`bulk-reject` sits on the list**, next to `bulk-approve`, because it changes more rows than an address names
  (the amendment for #1587). A catalog entry shows the same links, so it has this one too.
- **Neither is in the discovery document.** The website reads both from the list and from the row.
