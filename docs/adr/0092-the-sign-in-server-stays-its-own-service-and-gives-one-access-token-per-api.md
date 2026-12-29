# ADR-0092: The Sign-in Server Stays Its Own Service, and While It Is Separate Each API Gets Its Own Access Token

**Status:** Accepted
**Date:** 2026-12-29
**Decision-makers:** Solo maintainer (2026-12-29; one access token per API was already his decision in
#1024 on 2026-12-02)
**Related:** AuthSystem.API, TranslationSystem.API, Frontend (`Infrastructure/Auth/`); ADR-0002 §6,
ADR-0032, ADR-0049, ADR-0062, ADR-0065, ADR-0067, ADR-0074, ADR-0087; tickets #1024, #1086, #1023,
#1346

## Context

The sign-in server (`AuthSystem.API`) is its own service: its own container, web address and database.
ADR-0002 §6 took it over whole from another project and gave two main reasons: no paid outside
service, and "portfolio material in this public repo". It compared the server with an outside
provider, but never with a module inside another service of ours. On 2026-12-29 the owner asked that
question: is a separate server needed at all, or should sign-in be a module of the translation system?

At this scale it is not needed:

- **The website is the only program that signs people in.** The CLI and the desktop app use no token.
  The API client `lotrokoniecdev-api` is used only by our smoke scripts.
- **The split makes work.** On 2026-12-29, 196 of our 1054 tickets had the `area-auth` label. Going by
  their titles, about 48 of them exist mostly because the website and the translation API get their
  sign-in from another service: renewals, sign-outs, timeouts, client secrets, token checks. ADR-0067
  tells the story of the longest chain.

But most of that price is paid. 38 of those 48 tickets are closed. The server works in production, and
about 48,000 lines of test code cover it.

The split also breaks one of its own rules. A sign-in gives the website one access token, and that
token names both APIs (`UserTokenAudiences.All`), so a copy taken from one API also opens the other.
RFC 9700 §2.3 says an access token should be meant for one resource server, or for a small set only
when one is not feasible. Here one is feasible. Both APIs already check that a token names them: the
translation API with `ValidAudience` (`ApiDependencyInjection.AddJwtBearerAuthentication`), the
account API with `AddAudiences` (`OpenIddictExtensions`). Only the token is too wide.

## Decision

### 1. The sign-in server stays its own service

It is not moved into the translation API or into the website now. 1.0 (#1346) is close, a move
rewrites the part where a mistake costs the most, and neither a translator nor a player would get
anything from it.

### 2. While it is separate, it follows the OAuth rules for a separate server

A shortcut is not excused with "both services are ours". We pay for the split, so we also take what it
gives: a leak or a break-in at one API should not open the other one.

This is no licence for new checks or new protocol features. The limits already set stay:

- who checks what, and what is not a finding (ADR-0067 §2 and §8)
- library behaviour before our own protocol code (ADR-0067 §5)
- no sender-constrained tokens (ADR-0074, alternative F)

### 3. One access token per API

The owner decided this in #1024 on 2026-12-02 and confirmed it on 2026-12-29:

- The website holds two access tokens, one for the translation API and one for the account API.
- It renews both together, in the cookie check that renews the one token today.
- Each API refuses the token of the other one.

#1024 builds it and chooses the technique. Its plan has to answer four things:

- **How the website asks for one API.** The refresh branch of `TokenEndpoint` already sets the
  audiences again at every renewal, so the server can narrow them there. The choice is between a scope
  (RFC 6749 §6) and the `resource` parameter (RFC 8707). OpenIddict 7.10.1 has handlers for `resource`
  at the token endpoint, but nobody has checked that they accept it on a refresh.
- **Where the second token comes from at the first sign-in.** The code exchange returns one access
  token, and the OpenID Connect handler stores only that one.
- **What happens when only one of the two renewals works.** Every renewal returns a new refresh token,
  so the second call must use the one that the first call returned. ADR-0067 §3 says which failures
  are temporary and which end the session.
- **What it costs in limits.** The session cookie grows (#1024 puts today's three tokens at about
  3 KB). A second call to the sign-in server also takes from the visitor's 10 calls a minute
  (ADR-0087).

### 4. When this question opens again

After 1.0, if tickets that exist only because of the split keep coming. The count in Context is the
number to compare with. Until then, no plan proposes a move.

If it opens, the first design to look at is alternative B, one host for all three parts, and not
alternative A.

## Consequences

### Positive

- The question has a written answer, so the next session does not start it from zero.
- After #1024, a token taken from the translation API does not open the account API, and the other way
  round.

### Negative / Accepted Trade-offs

- We keep paying for a design that is bigger than we need: one more container, the token renewal on
  the website, the erasure event over RabbitMQ (ADR-0065), and a data export that the website puts
  together from two APIs (ADR-0032).
- #1024 makes that design a little bigger: a second token in the cookie and a second call at every
  renewal.
- The split protects accounts less than it looks until #1086 is done. Both APIs use the same RabbitMQ
  admin account, and nobody has checked whether they share a database user.

## Alternatives Considered

### A. Sign-in as a module of the translation API

One container fewer, the erasure becomes a call inside one process, and one API gives the whole data
export. But most of the 48 tickets are about the website and the sign-in server, not about the
translation API. The website would still be a separate OAuth client, so OpenIddict, the tokens, the
renewal and the two sessions (ADR-0062) would all stay. And a break-in at the translation API would at
once be a break-in at the accounts. Rejected. It takes the risk of a move and leaves most of the cost.

### B. One host with three modules: sign-in, translations and the website

The browser gets a plain ASP.NET Core Identity cookie. OpenIddict, the access tokens, the renewal and
most of `Infrastructure/Auth/` on the website (about 2,300 lines) go away. The accounts already have
their own database, so they would not have to move. For one website and no other client, this would be
the simplest design to start from. It has the weak side of A too: one break-in reaches everything.
Rejected for now. It rewrites the sign-in and a large part of its tests just before 1.0. Decision 4
says when to look again.

### C. Stay separate and keep one token for both APIs

It costs nothing, and the account API asks for the password before every sensitive action (ADR-0052),
so a stolen copy gets little there. Rejected. It keeps the cost of the split and gives up a part of
what the split is for.

### D. Ask for the account token only when an account page opens

One token fewer on most pages. Rejected in #1024. A page that has already started to stream cannot
write the new refresh token into the cookie.

## Implementation Notes

- No code changes here. #1024 changes:
  - `AuthSystem.API/Features/Auth/`: `UserTokenAudiences`, `TokenEndpoint`, `AuthorizeEndpoint`
  - `Frontend/Infrastructure/Auth/TokenRefresh/CookieTokenRefresher.cs`
  - `Frontend/Infrastructure/Auth/AuthenticationDependencyInjectionExtensions.cs`, where the first
    sign-in stores its tokens
  - the bearer handlers of the two API clients in `Frontend/Infrastructure/HttpClients/`
- The dead-session marker is keyed by the access token (`IDeadSessionRegistry`), so with two tokens a
  401 from either API has to end the same session.
- Both API-side audience checks exist and stay as they are.

## References

- ADR-0002 §6 (why the server was taken over), ADR-0032 (data export), ADR-0049 (token lifetime),
  ADR-0052 (password on sensitive account actions), ADR-0062 (the sign-in server's session), ADR-0065
  (account erasure), ADR-0067 (who checks what), ADR-0074 (confidential client), ADR-0087 (silent
  sign-in and the 10 calls a minute)
- Tickets: #1024 (one token per API), #1086 (separate credentials for each service), #1023 (the
  account API checks the audience), #1346 (1.0)
- RFC 9700 §2.3 (https://www.rfc-editor.org/rfc/rfc9700#section-2.3), RFC 8707
  (https://www.rfc-editor.org/rfc/rfc8707), RFC 6749 §6
  (https://www.rfc-editor.org/rfc/rfc6749#section-6)
