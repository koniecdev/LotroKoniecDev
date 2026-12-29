# ADR-0092: The Sign-in Server Stays Its Own Service, and While It Is Separate Each API Gets Its Own Access Token

**Status:** Accepted
**Date:** 2026-12-29
**Decision-makers:** Solo maintainer. One access token per API is his own decision (#1024, 2026-12-02,
and again on 2026-12-29). Decisions 1 and 4 are the session's recommendation, which he agreed to write
down on 2026-12-29.
**Related:** AuthSystem.API, TranslationSystem.API, Frontend (`Infrastructure/Auth/`); ADR-0002 §6,
ADR-0032, ADR-0049, ADR-0054, ADR-0062, ADR-0065, ADR-0067, ADR-0074, ADR-0087; tickets #1024, #1086,
#1023, #1849, #1346

## Context

The sign-in server (`AuthSystem.API`) is its own service: its own container, web address and database.
ADR-0002 §6 took it over whole from another project and gave two main reasons: no paid outside
service, and "portfolio material in this public repo". It compared the server with an outside
provider, but never with a module inside another service of ours. On 2026-12-29 the owner asked that
question: is a separate server needed at all, or should sign-in be a module of the translation system?

At this scale it is not needed:

- **The website is the only program that signs people in.** The CLI and the desktop app use no token.
  The API client `lotrokoniecdev-api` is used only by our smoke scripts.
- **The split makes work.** The first ticket with the `area-auth` label is from 6 September 2026, and
  196 tickets have the label. Going by their titles, about 48 of them, about 13 a month, exist mostly
  because the website and the translation API get their sign-in from another service: renewals,
  sign-outs, timeouts, client secrets, token checks. ADR-0067 tells the story of the longest chain.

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

### 2. While it is separate, a token for one API does not open the other one

The owner's reason: since we have the split, we follow its rules. We pay for it, so we also take what
it gives. Today this covers one thing, which API an access token is for (decision 3). Separate broker
and database accounts are #1086.

It does not mean that we build everything the OAuth documents recommend, and it is not a reason for a
review finding. These limits stay:

- who checks what, and what is not a finding (ADR-0067 §2 and §8)
- library behaviour before our own protocol code, and a library default changes only for a harm that a
  real user can meet in normal use or an attacker can cause (ADR-0067 §5)
- no introspection (ADR-0049)
- one caller key per box (ADR-0054)
- no tokens tied to a certificate or a key (ADR-0074, alternative F)

### 3. One access token per API

The owner decided this in #1024 on 2026-12-02 and confirmed it on 2026-12-29:

- The website holds two access tokens, one for the translation API and one for the account API.
- It renews both together, in the cookie check that renews the one token today.
- Each API refuses the token of the other one.

#1024 builds it and chooses the technique. Its plan has to answer five things:

- **How the website asks for one API.** The refresh branch of `TokenEndpoint` already sets the
  audiences again at every renewal, so the server can narrow them there. OpenIddict 7.10.1 accepts two
  ways to ask on a refresh. This was read in its code on 2026-12-29, and nobody has run it yet:
  - `scope` (RFC 6749 §6): only scopes the session already has. The access token gets just those, and
    the new refresh token keeps all of them. The code exchange refuses `scope`.
  - `resource` (RFC 8707): each value must be a full address, so today's two audience names do not
    fit. It must be registered, and the client needs a permission for it.
- **Where the second token comes from at the first sign-in.** The code exchange returns one access
  token, and the OpenID Connect handler stores only that one.
- **What happens when only one of the two renewals works.** Every renewal returns a new refresh token,
  so the second call must use the one that the first call returned. ADR-0067 §3 says which failures
  are temporary and which end the session. Two calls in a row can also hold a page twice as long when
  the sign-in server is stuck (30 seconds each today).
- **What happens on the day of the deploy.** The seeder writes a client's permissions only when it
  creates the client. So a new scope or resource is missing on every box that runs today, OpenIddict
  would refuse every sign-in or renewal that asks for it, and smoke would stay green, because it signs
  in as another client. ADR-0074 §2 solved this with a new client id. A session from before the deploy
  has one token for both APIs, so the plan also says if it renews or ends.
- **What it costs in limits.** The session cookie grows (#1024 puts today's three tokens at about
  3 KB). A sign-in with no click takes two calls to the sign-in server today. ADR-0087 §7 removed a
  third one, because four tabs opened at once used up the visitor's 10 calls a minute. The second
  token brings a third call back. The owner has decided on a limit of 60 for these calls (#1849), but
  it is not built yet, so #1849 comes before #1024.

### 4. When this question opens again

After 1.0, if new tickets that exist only because of the split keep coming at a similar rate (about 13
a month before this ADR). Until then no plan proposes a move, unless a new fact breaks a reason given
here, for example 1.0 moves by many months. A second program that signs people in would be a reason to
keep the split.

If it opens, the first design to look at is alternative B, where the website is inside too, and not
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

### A. A modular monolith without the website: sign-in as a module of the translation API

One container fewer, the erasure becomes a call inside one process, and one API gives the whole data
export. But most of the 48 tickets are about the website and the sign-in server, not about the
translation API. The website would still be a separate OAuth client, so OpenIddict, the tokens, the
renewal and the two sessions (ADR-0062) would all stay. And a break-in at the translation API would at
once be a break-in at the accounts. Rejected. It takes the risk of a move and leaves most of the cost.

### B. A modular monolith with the website in it: sign-in, translations and the pages in one process

The browser gets a plain ASP.NET Core Identity cookie. OpenIddict, the access tokens, the renewal and
most of `Infrastructure/Auth/` on the website (about 2,300 lines) go away. The accounts already have
their own database, so they would not have to move. For one website and no other client, this would be
the simplest design to start from. It has weak sides too: one break-in reaches everything, and the
pages could reach past a module's contract, so the architecture tests would have to stop that.
Rejected for now. It rewrites the sign-in and a large part of its tests just before 1.0. Decision 4
says when to look again. It would then go in steps in this repo, not as a rewrite from zero.

### C. Stay separate and keep one token for both APIs

It costs nothing, and the account API asks for the password before every sensitive action on a user's
own account (ADR-0052), so a stolen copy of a translator's token gets little there. An admin's token
gets more. Rejected. It keeps the cost of the split and gives up a part of what the split is for.

### D. Ask for the account token only when an account page opens

One token fewer on most pages. Rejected in #1024. A page that has already started to stream cannot
write the new refresh token into the cookie.

## Implementation Notes

No code changes here. #1024 touches at least these places:

- `AuthSystem.API/Features/Auth/`: `UserTokenAudiences`, `TokenEndpoint`, `AuthorizeEndpoint`
- `Frontend/Infrastructure/Auth/TokenRefresh/`: `CookieTokenRefresher`, `TokenEndpointClient` (builds
  the renewal request) and `AccessTokenRefreshSchedule` (keeps one expiry time and one renewal time)
- `Frontend/Infrastructure/Auth/AuthenticationDependencyInjectionExtensions.cs`, where the first
  sign-in stores its tokens
- the bearer handlers of the two API clients in `Frontend/Infrastructure/HttpClients/`
- the dead-session marker (`IDeadSessionRegistry`). Its key is the access token, so a refusal from
  either API has to end the same session. `Frontend/Infrastructure/Discovery/DiscoveryCache.cs` sets
  it too, when an API answers a signed-in user with the links for a guest.
- the texts that describe one token for both APIs: `docs/API.md`, `docs/auth-tutorial.md`, and the doc
  comments of `UserTokenAudiences` and `AuthContentNegotiationAndAuthDelegatingHandler`

Both API-side audience checks exist and stay as they are.

## References

- ADR-0002 §6 (why the server was taken over), ADR-0032 (data export), ADR-0049 (token lifetime, no
  introspection), ADR-0052 (password on sensitive account actions), ADR-0054 (the caller key), ADR-0062
  (the sign-in server's session), ADR-0065 (account erasure), ADR-0067 (who checks what), ADR-0074
  (confidential client), ADR-0087 (silent sign-in and the 10 calls a minute)
- Tickets: #1024 (one token per API), #1849 (the limit for sign-in calls), #1086 (separate credentials
  for each service), #1023 (the account API checks the audience), #1346 (1.0)
- RFC 9700 §2.3 (https://www.rfc-editor.org/rfc/rfc9700#section-2.3), RFC 8707
  (https://www.rfc-editor.org/rfc/rfc8707), RFC 6749 §6
  (https://www.rfc-editor.org/rfc/rfc6749#section-6)
