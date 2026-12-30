---
paths:
  - "src/**"
  - "scripts/**/check-client-hypermedia*"
  - "tests/**/Hateoas/**"
  - "tests/**/QueryOptions/**"
  - "tests/**/HttpClients/**"
  - "tests/**/Discovery/**"
---

# Hypermedia, discovery and client addresses — detail

The rules are in the root `CLAUDE.md` → "Hypermedia links are authorization-aware", "No API
gateway", "No client hardcodes an API path" and "A client's query options live in one Contracts
record". This file holds the detail.

## Links (ADR-0040)

`ILinkFactory` replays the *target* endpoint's own policy (`IAllowAnonymous` →
`AuthorizationPolicy.CombineAsync` incl. the fallback → `IAuthorizationService`) before it emits a
link, so a rel is never advertised to a caller who would get 401/403 following it. A link factory
encodes *state* rules only (removed, `NothingToTranslate`, `Draft`/`NeedsReview`, `Unprocessed`). A write that changes
more rows than its address names gets its own endpoint and rel, and its link sits where the server
knows the state rule (`fill-identical` on the panel of identical rows; ADR-0040 amendment, #1587).
The TMS service document (`GET /`) advertises only what the caller may already reach, and it lets
the CLI (and M4) boot without hardcoded paths. Id-keyed affordances (`upsert`, `approve`,
`delete`, `import`) live on the representation that carries the id.

## No gateway (ADR-0041)

Caddy owns transport, each API's discovery root owns semantics, the SSR frontend owns aggregation;
nothing sits in the request path between them. A service split does **not** justify a gateway: the
departing service hosts its own root, and the one it left links to it with one configured absolute
URI. Reopening triggers are listed in the ADR.

## Client addresses (#610 frontend, #611 CLI)

The Frontend resolves through `IDiscoveryCache.ResolveTranslationSystemHrefAsync(Rels.<Name>)`, the
CLI through `ITranslationFileEndpointResolver`. A missing rel is a failure (`ProblemDetails` in the
Frontend, a `Result` error in the CLI), never a locally composed path: an absent rel means the
server does not offer that affordance to this caller.

- An href off the client's configured origin is refused: by the CLI's resolver, and in the
  frontend by `SameOriginDelegatingHandler`, the first handler on the TMS and auth typed clients
  (#830) and on the token client, whose sign-out revoke follows the discovery document's
  `revocation_endpoint` (#964). No frontend client to either API follows a redirect, so no bearer
  token, refresh token or caller key leaves for another host. These guards decide where our
  secrets go (ADR-0067 decision 4); they never judge what our own server answered.
- Every client `IHttpClientFactory` builds in the frontend starts on `CreatePrimaryHandler`
  (`AddHttpClientDefaults`, #922), so a new client needs no setting of its own. A client given its
  own `SocketsHttpHandler` or `HttpClientHandler` keeps it, with redirects and cookies switched
  off. The OIDC back-channel (#899) starts on `CreatePrimaryHandler` too; a back-channel handler
  that other code set first is kept, and the standard transport at its end gets the same switch (a
  test's stand-in server is left as it is). `CreatePrimaryHandler` keeps no cookies (#924): one
  handler serves every visitor.
- The same holds for the sign-in server (#1114): the website reads its token, revoke and
  end-session addresses from the OIDC discovery document through `SignInServerDiscovery`, never
  from a `connect/…` path, and `AuthSystem:BaseUrl` must share `AuthSystem:Authority`'s origin (a
  startup check).
- `scripts/check-client-hypermedia.sh` (+ `.ps1` twin) flags an API path in any string literal
  under `src/Frontend/` **and** `src/Patcher/`, and a sign-in server path (`connect/…`,
  `.well-known/openid-configuration`) in one under `src/Frontend/`, in **both** `pr-verify` and
  `ci`, after its self-test; prose in comments stays allowed. There are two bounded exceptions. One is a
  row's detail URI (`{discovered translations href}/{id}`): the editor's `/editor/{id}` route and
  the list's save form hand over an id, not a link (#1588), as `TranslationDetailUri` documents.
  The save itself follows the `upsert` link of the row read there. The other is a catalog entry's
  (`{discovered catalog-entries href}/{kind}/{did}`, `CatalogEntryDetailUri`, #370): the page's own address
  holds a kind and a DID, not a link. The kind is text a reader typed, so it is escaped into one segment (Kestrel takes `.` and `..` out of an
  address before routing), and
  `EndpointOf` masks it, or every invented kind would add a circuit breaker for good.

## Query options in one Contracts record (#1478)

The template is `ListTranslationsRequest`. The endpoint binds the record with `[AsParameters]` and
maps it to its own `Query`/`Command`; never `[FromQuery]`, a plain lambda parameter or a hand-read
`Request.Query`. The client builds the address with the record's `ToQueryParameters()`, whose keys
come from `nameof`, so no API option name is a string literal in the website. A record gets
`ToQueryParameters()` when its first client needs it. The website's own page addresses
(`/translations?…`) and OIDC parameters are not API options and keep their own names.
`QueryOptionContractTests` (TMS integration suite) reads ApiExplorer and fails when an endpoint
binds a query option outside a Contracts record, or when a record's `ToQueryParameters()` misses an
option the API binds from it. It cannot see a hand-read `Request.Query` or a hand-written key in the
website: review covers those two.
