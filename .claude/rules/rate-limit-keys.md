---
paths:
  - "src/TranslationSystem/**"
  - "src/AuthSystem/**"
  - "src/Frontend/**"
  - "src/Utilities/**"
  - ".env*.example"
  - "compose*.yaml"
  - "scripts/up-prod.*"
  - "scripts/gen-openiddict-keys.*"
  - "tests/**/RateLimiting/**"
  - "tests/**/HttpClients/**"
---

# Per-address rate limits behind the frontend — detail

The rule is in the root `CLAUDE.md` → "A per-address rate limit the frontend can reach is keyed on
the visitor" (ADR-0054, #819, #823). Every frontend→API call arrives through Caddy from the
frontend container, so `Connection.RemoteIpAddress` there is one address for every user.

- The TMS API's two policies (`fixed-by-ip`, and `translation-file-download` on the download, #697)
  and the three auth policies that traffic reaches (`fixed-by-ip`, `auth-endpoint-limit`,
  `change-email-limit`) take their key from each API's own copy of
  `RateLimitPartitionKeyResolver`: the visitor's address the frontend forwards in
  `X-LOTRO-Client-Address`, honoured only next to the per-environment `X-LOTRO-Frontend-Key`
  (SHA-256 digests, constant-time compare, exactly one value each, the address must parse);
  otherwise the connection's own address.
- The one account key (#1488): on the TMS API's `fixed-by-ip`, a checked token with `Reviewer`
  counts per account (`account:{sub}`, 300 a minute) and one with `Admin` has no limit
  (`admin:{sub}`; `RequestRateLimitPartitioner`). So that limiter runs after authentication and
  before authorization, which still counts the 401s and 403s (#829; ADR-0054 amendment of
  2026-11-21). Every other caller keeps the address key.
- Every address becomes a key through that class's `KeyFor`: an IPv6 address counts as its /64 and
  `::ffff:a.b.c.d` as plain IPv4 (#831). A new per-address policy keys through it too, never
  through `RemoteIpAddress.ToString()`.
- The browser-facing page policies and `register-limit` stay on the connection's address on
  purpose: the frontend never posts to a Razor page nor to `auth/register`, and the key must never
  become a bypass for the login brake or a fresh mail budget per invented address.
- A new outgoing path from the frontend to either API carries `FrontendCallerDelegatingHandler`
  with that API's key, outside any resilience handler, so a retry never repeats a header. The
  header names live once, in `Hateoas.Abstractions`.
- The key is one `FRONTEND_CALLER_KEY` per box `.env`, read by all three services. Compose refuses
  to render without it and every app refuses to boot without it outside Development/Testing, so it
  lands on the staging box before a change that needs it merges.
