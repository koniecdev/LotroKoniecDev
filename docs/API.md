# LotroKoniecDev TMS — API reference for frontend & CLI integrators

> **The code is the source of truth.** When a route here disagrees with
> `TranslationSystem.API/Features/**` or `AuthSystem.API/Features/**`, read the slice and fix this doc.
> Companion docs: [DOMAIN.md](DOMAIN.md) (the model behind these endpoints),
> [INVARIANTS.md](INVARIANTS.md) (the rules they enforce), [auth-tutorial.md](auth-tutorial.md)
> (the sign-in setup end to end).

The TMS is **two backend services** that share one OpenIddict issuer. `auth-api` (the authorization
server) issues tokens. `tms-api` (a resource server) serves the translation domain and validates those
tokens. The Blazor SSR frontend (the OIDC client) and the patcher CLI are the clients.

## Table of contents

1. [Service topology](#1-service-topology)
2. [Authentication & authorization model](#2-authentication--authorization-model)
3. [Strongly-typed IDs and enums](#3-strongly-typed-ids-and-enums)
4. [Content negotiation: HATEOAS opt-in](#4-content-negotiation-hateoas-opt-in)
5. [Error contract (`ProblemDetails`)](#5-error-contract-problemdetails)
6. [Pagination](#6-pagination)
7. [AuthSystem endpoints (`auth-api`)](#7-authsystem-endpoints-auth-api)
8. [TranslationSystem endpoints (`tms-api`)](#8-translationsystem-endpoints-tms-api)
9. [Workflow primers](#9-workflow-primers)
10. [HATEOAS rel catalogue](#10-hateoas-rel-catalogue)
11. [Quick conventions checklist](#11-quick-conventions-checklist)
12. [Where to read more](#12-where-to-read-more)

---

## 1. Service topology

| Service | Role | Dev URL (host, HTTPS) | Container port |
|---|---|---|---|
| `auth-api` | OpenIddict authorization server + ASP.NET Identity user store | `https://localhost:5003` | `8080` |
| `tms-api` | Translation domain resource server (JwtBearer) | `https://localhost:5002` | `8080` |
| Frontend (Blazor SSR) | OIDC client | `https://localhost:7017` | `8080` |

In dev, `compose.yaml` runs only the infrastructure, and the three apps run on the host (ADR-0006).
In the containerized stacks (`compose.prod.yaml`, the Hetzner boxes) Caddy gives each app its own
HTTPS origin, and `tms-api` and the frontend reach `auth-api` through that public origin
(`Auth:Authority` / `AuthSystem:Authority`), so the token `iss` matches on every leg. The full setup
is in `docs/deployment/runbook.md` ("Bringing the stack up"); the commands are in `CLAUDE.md` → "Commands".

- `tms-api` domain routes are under **`/api/v1/...`**. Its root `GET /` is the discovery document.
- `auth-api` routes live at the root: **`connect/*`** (OpenIddict) and **`auth/*`** (our own).
- Health (both APIs): `GET /health/live` and `GET /health/ready` are anonymous and run no checks. The
  full `GET /health` runs the checks only for a caller that sends the health check key in
  `X-LOTRO-Health-Key`; anyone else gets 404 (ADR-0058). When no key is set (allowed only in
  Development and Testing), it is open.
- OpenAPI/Scalar (`tms-api`, Development only, anonymous): `GET /openapi` and the Scalar UI.

---

## 2. Authentication & authorization model

### 2.1 Token issuance — `auth-api` (OpenIddict)

`auth-api` is a self-hosted **OpenIddict** server backed by **ASP.NET Core Identity**. It signs **JWT
access tokens** without encryption, so resource servers validate them as plain signed JWTs. The
public signing key is published through JWKS.

| Grant | Used by | Enabled |
|---|---|---|
| `authorization_code` + **PKCE** | the Blazor frontend (interactive login) | always (`RequireProofKeyForCodeExchange`) |
| `refresh_token` | the frontend (silent renewal) | always; **reference, rolling** tokens (stored in the database, revocable) |
| `client_credentials` | service to service (`lotrokoniecdev-api`) | always |
| `password` | integration and E2E tests only | **Testing environment only** |

OAuth clients seeded at startup (`DatabaseSeederExtensions.cs`):

| `client_id` | Type | Grants | Notes |
|---|---|---|---|
| `lotrokoniecdev-frontend` | confidential | auth code + PKCE, refresh | the frontend (ADR-0074); secret `OpenIddict:FrontendClientSecret`, sent on the code exchange, the refresh and the revoke; redirect and post-logout URIs from config |
| `lotrokoniecdev-web` | public | auth code + PKCE, refresh | the frontend's old client, kept for one release after ADR-0074, then removed; same URIs |
| `lotrokoniecdev-api` | confidential | client credentials | service to service; secret from config; may call introspection |
| `lotrokoniecdev-test` | public | password, refresh | seeded only in `Testing` |

Each access token names the APIs it is for in `aud`. A user's token names both `lotrokoniecdev-api`
(`tms-api`) and `lotrokoniecdev-auth-api` (the bearer endpoints of `auth-api`), because the website
sends the same token to both. Sign-in, code exchange and every refresh set this list
(`UserTokenAudiences`). The service's client credentials token names `lotrokoniecdev-api` only
(#1023).

Token lifetimes (`OpenIddictSettings.cs`): access **5 min** (ADR-0049), refresh **9 h**. Every refresh
issues a new refresh token with the full 9 h. The 9 h is the frontend cookie's 8-hour idle timeout plus
a margin, because the token lives in that cookie (#1014). E-mail confirmation and password-reset tokens
live **24 h**. Development and Testing use throwaway signing keys. Every other environment must supply
an RSA-2048 signing key and a 256-bit encryption key in config, with room for one previous signing key
during rotation.

### 2.2 Authorization — `tms-api` (JwtBearer)

`tms-api` validates issuer, audience, lifetime (no clock skew) and signing key against the `auth-api`
discovery document at `{authority}/.well-known/openid-configuration` (`ApiDependencyInjection.cs`).
`MapInboundClaims` is **off**, so claims keep their OpenIddict names (`sub`, `name`, `email`, `role`).
`NameClaimType=name`, `RoleClaimType=role`.

**Endpoints are authorized by default.** A fallback policy requires an authenticated user, so an
endpoint without its own metadata returns **401** to an anonymous caller. Public endpoints opt out with
`AllowAnonymous`.

| Policy | Rule | Applied to |
|---|---|---|
| (fallback) | authenticated user | every endpoint without its own metadata |
| `RequireAuthenticatedUser` | authenticated user, any role | `GET /api/v1/translators/me/data-export` |
| `RequireTranslatorRole` | role `Admin` **or** `Translator` | the translation list, a translation's detail, the stats, game-version reads, translation save, glossary reads, the catalog list, its start page and one catalog entry |
| `RequireReviewerRole` | role `Admin` **or** `Reviewer` | add, change and remove a glossary entry (#1369) |
| `RequireAdminRole` | role `Admin` | approve, bulk approve, reject, bulk reject, register, renumber and delete a game version, import, the catalog import, the glossary's file upload |
| `ApiScope` / `RequireServiceScope` | `scope` contains `api` / `service` | defined for service paths, used by no endpoint today |

Anonymous by explicit opt-out: the discovery document `GET /` (ADR-0040), `GET /api/v1/translation-files/{lang}`
and `GET /api/v1/progress`. The game's texts are only for signed-in people (#1955). An answer to a caller with no
user (no token, a refused (for example expired) token, or a service token) carries no person's name or id (#1543).
Every state change needs a login. On every authenticated request a middleware creates the caller's TMS
`Translator` profile if it is missing (ADR-0004, amended 2026-06-24); write handlers also do it before they
stamp the author.

**Roles** (`AuthConstants.Roles`): `Admin` (approves, imports, registers versions), `Translator`
(edits Polish) and `Reviewer` (Recenzent, #1488: a trusted translator, always next to `Translator`;
it keeps the glossary (#1369) and lifts the limits — 300 requests a minute per account and no daily save
budget — and cannot approve until #1368). A self-registered user gets **`Translator`**; the seeded admin gets
`Admin`; only the admin gives or takes away `Reviewer` (§7.2). **Scopes** (`AuthConstants.Scopes`):
`api`, `service` (plus the OIDC `openid email profile roles offline_access`).

### 2.3 Request headers the client should send

```
Authorization: Bearer <access_token>      # every tms-api endpoint except the anonymous ones
Accept: application/json                   # default — responses without HATEOAS links
Accept: application/vnd.dev-lotrokoniecdev.hateoas.json   # opt into HATEOAS links (§4)
Content-Type: application/json             # JSON request bodies
Content-Type: multipart/form-data          # the two file uploads only (§8.3, §8.9)
```

Both APIs read a request body of at most **1 MB**, and refuse a larger one with **413**
`Http.PayloadTooLarge`. Only the import of `exported.txt` (§8.3) and the catalog import (§8.9) take more. A refusal also closes the
connection, so a client that still sends the body can get a **502** from the proxy, or a broken connection, in
place of the 413. Sending it again does not help.

### 2.4 Rate limiting

Both APIs turn the limiter off in Development and Testing. Elsewhere:

| API | Policy | Limit | Applies to |
|---|---|---|---|
| `tms-api` | `fixed-by-ip` | 100 / min per address; 300 / min per account for a token with `Reviewer`; no limit for a token with `Admin` (#1488) | every other endpoint. The limiter runs after authentication and before authorization, so a call refused with 401 or 403 also spends the bucket (#829), and only a checked token can pick an account bucket (ADR-0054 amendment of 2026-11-21) |
| `tms-api` | `translation-file-download` | 5 / min | `GET translation-files/{lang}` only, in place of `fixed-by-ip` (#697, ADR-0064). Every call counts, a 304 and a 400 included, because the limiter answers before the endpoint knows the result |
| `auth-api` | `fixed-by-ip` | 20 / min | the `auth/*` group by default |
| `auth-api` | `auth-endpoint-limit` | 10 / min | `connect/*`, `auth/confirm-email`, `auth/reset-password`, `auth/account/cancel-deletion`, `GET auth/account/data-export`, and the four link-landing pages (`ConfirmEmail`, `ConfirmEmailChange`, `RevertEmailChange`, `CancelDeletion`) |
| `auth-api` | `register-limit` | 10 / min | `auth/register`, keyed on the connection's own address |
| `auth-api` | `forgot-password-limit` | 3 / 15 min | `auth/forgot-password` and its page, one shared budget |
| `auth-api` | `resend-confirmation-limit` | 3 / 15 min | `auth/resend-email-confirmation` and its page |
| `auth-api` | `change-email-limit` | 3 / h | `auth/account/change-email` |
| `auth-api` | `auth-page-limit` | 10 / 15 min, **POSTs only**, per page and client | every other account page (the default for the whole Razor group, #692) |
| `auth-api` | none | — | `auth/change-password`, `auth/account/delete` and `POST auth/account/data-export` (braked per account instead, ADR-0053); the health probes; the OpenIddict discovery and JWKS documents |

**Which client a bucket belongs to (ADR-0054).** Every frontend call leaves from one container. So for
both `tms-api` policies and the three `auth-api` policies the frontend reaches (`fixed-by-ip`,
`auth-endpoint-limit`, `change-email-limit`), each API's `RateLimitPartitionKeyResolver` keys on the
visitor's address that the frontend sends in `X-LOTRO-Client-Address`, but only next to the
environment's key in `X-LOTRO-Frontend-Key`. Without a valid key and a parseable address, the call is
metered on the connection's own address. The key only picks the bucket: it opens no endpoint and skips
no budget. The page policies and `register-limit` always key on the connection's own address. An IPv6
address counts as its whole /64, and `::ffff:a.b.c.d` counts as the plain IPv4 address (#831).

**Budgets inside the handlers.** Mail sent to a typed address has a second budget, because an attacker
who rotates IP addresses gets a fresh IP budget every time (ADR-0055). It is keyed on the **inbox**
(`MailboxKey`: Identity's normalized address without a `+tag`, and without Gmail's dots and the
`googlemail.com` difference — ADR-0057). The mail still goes to the typed address.

| Flow | Budget | When it is spent | Refusal |
|---|---|---|---|
| Registration | 3 / 15 min per inbox | last check before the confirmation mail is queued | 429 `Auth.RegistrationMailboxThrottled`, no account |
| Resend confirmation | 3 / 15 min per inbox | before the send | silent (same neutral answer) |
| Password reset | 3 / 15 min **per confirmed account**, or per inbox across unconfirmed accounts (ADR-0057 §3) | before the send | silent (same neutral answer) |
| E-mail change | 3 / 15 min per inbox of the **new** address, whichever account asks | before the link is queued | 429 `Auth.EmailChangeRecipientThrottled` |
| Current-password confirmation | 10 / 15 min per account (change password, change e-mail, delete, GDPR export) | before the password check | 429 `Auth.PasswordConfirmationThrottled` |
| Account deletion schedule | 3 / h per account (#811) | last check before the schedule is saved | 429 `Auth.DeletionScheduleThrottled` |
| Translation save (`tms-api`, plain translators only: not `Admin`, not `Reviewer`) | 1,000 saves per account per rolling 24 h; of those, 100 on a row that already has Polish (ADR-0072) | after the row is loaded, before the text changes | 429 `Translations.SaveBudgetExhausted`, or `Translations.OverwriteBudgetExhausted` when only the second budget is spent |

A silent refusal keeps the neutral "if the account exists" answer, so it cannot reveal a recent
request. The `auth-api` budgets live in process memory, so two running containers would mean two
budgets — the same trade-off the IP policies make. The translation save budget is the exception: its
window is a day, longer than the time between two deploys, so it is kept in the database (ADR-0072).
All its numbers are settings (`TranslationSaveBudget__*`, runbook).

Every 429 from a limiter policy carries `Retry-After` (the window length, so an upper bound — #892),
and a browser gets a Polish page instead of the bare status text. The 429s from the handler budgets
carry no `Retry-After`; their window is fixed (one hour for the deletion schedule, 15 minutes for the
rest). The translation save budget's window is rolling, so it has no single moment to name, and its
429 carries no `Retry-After` either.

---

## 3. Strongly-typed IDs and enums

### 3.1 IDs — serialize as bare GUID strings

`TranslationId`, `GameVersionId`, `TranslatorId`, `PrecomputedTranslationFileId` and the shared
`IdentityId` are hand-written record structs over **GUID v7** (`Guid.CreateVersion7()`, time-ordered;
ADR-0010). In JSON they are a **bare GUID string** — `"0190f3a2-..."`, not `{ "value": "..." }`. Route
ids use the `:guid` constraint.

### 3.2 Enums — serialize as strings

`JsonStringEnumConverter` is registered, so enums are **strings** on the wire.

- **`TranslationStatus`**: `Untranslated`, `Draft`, `Approved`, `NeedsReview`,
  `NothingToTranslate` (plus `Unset`, never sent). See [DOMAIN.md §state machine](DOMAIN.md#maszyna-stanów-translation--cykl-aktualizacji-spec-0001).
- **`GameVersionStatus`**: `Unprocessed`, `Processed`, `Superseded` (plus `Unset`, never sent).
- **`GlossaryChangeKind`**: `Created`, `Changed`, `Removed` (plus `Unset`, never sent).
- **`CatalogEntryProgressFilter`**: `Untouched`, `InProgress`, `Complete` (only in a request, §8.8).

---

## 4. Content negotiation: HATEOAS opt-in

Hypermedia links are **opt-in** (`Hateoas.Abstractions/MediaTypes.cs`, spec 0002):

- `Accept: application/json` (default) → the resource **without** a `links` array. Empty link
  collections are left out of plain JSON.
- `Accept: application/vnd.dev-lotrokoniecdev.hateoas.json` → the same resource **with** a `links`
  array of `{ "href", "rel", "method" }`.

A link appears only when the caller may follow it (ADR-0040): the link factory replays the target
endpoint's own policy, and the slice adds the state rules (a soft-removed translation and one with
nothing to translate (#1421) get only `self` and `history` (#50); `approve` sits on the proposal a reviewer may approve, spec 0014). Pagination links appear only when they lead to
another page, so a boundary rel is left out on the page it points at (#545); an `after` answer is on
no numbered page, so it keeps `first-page`, and `last-page` while the list has rows (ADR-0077). Treat the link set as
"what can I do next", and never hard-code a URL you can read from a rel (ADR-0041).

---

## 5. Error contract (`ProblemDetails`)

Business failures return RFC 7807 **`ProblemDetails`** (`ErrorExtensions.cs`, the same mapping in
both APIs, except 412 and 428, which only the translation API sends). The HTTP status comes from the error's type, and the machine-readable code is in the
**`errorCode`** extension member:

```json
{
  "status": 422,
  "type": "https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/422",
  "title": "Data Conflict",
  "detail": "A translation cannot be approved without Polish content.",
  "errorCode": "TranslationEntity.CannotApproveWithoutTranslation"
}
```

| Error type | HTTP | Title |
|---|---|---|
| `Validation` | **400** | Validation Error |
| `NotFound` | **404** | Not Found |
| `Forbidden` | **403** | Forbidden |
| `DataConflict` | **422** | Data Conflict |
| `Conflict` | **409** | Conflict |
| `PreconditionFailed` | **412** | Precondition Failed |
| `PreconditionRequired` | **428** | Precondition Required |
| `TooManyRequests` | **429** | Too Many Requests |
| (anything else) | **500** | Internal Server Error |

Exceptions are caught by each API's `ExceptionHandlers/` and also returned as `ProblemDetails`. One of
them matters to clients: on `tms-api`, a write built on a row that changed in the meantime (for
example an import changed it) fails the concurrency check and returns **409**, and so do two saves at
once on one row (`Db.ConcurrencyConflict` from the handler of the one-waiting-proposal index). The
proposal rules of spec 0014 answer 409 too, with the type `Conflict`: `TranslationEntity.StaleProposal`.
`TranslationEntity.ChangedMeanwhile` stays in the list, but only the previous app revision can still
send it during a deploy: the API reads a row and its proposals in one statement, so a write that lands
in between is now a `Db.ConcurrencyConflict` (ADR-0078 §6). Branch on
`errorCode`, not on the `detail` text. The rules behind each `errorCode` are in [INVARIANTS.md](INVARIANTS.md).

---

## 6. Pagination

Paginated lists return a `PaginationResponse<T>`:

```json
{
  "items": [ ... ],
  "page": 1,
  "pageSize": 50,
  "totalCount": 1234,
  "totalPages": 25,
  "hasNextPage": true,
  "hasPreviousPage": false,
  "links": [ ... ]        // only with the HATEOAS media type
}
```

`page` defaults to `1` (at least 1); `pageSize` defaults to `50` and is **clamped to 1–100** on the
server. Unpaged collections (game versions and the groups of the catalog's start page — there are few) return a
`CollectionResponse<T>` (`{ items, links }`) instead.

Three list endpoints take an optional multi-field **`?sort=`** (`SortParser.cs`,
`IQueryableExtensions.ApplyMultipleSorting`): comma-separated keys, each with an optional `:asc`/`:desc`
(default ascending), e.g. `?sort=status:desc,fileId`. Keys — translations: `fileId`, `gossipId`,
`status`, `submittedAt` (orders by `UpdatedAt`); game versions: `version`, `detectedAt`, `status`; catalog
entries: `name`, `level`, `category`, `progress` (§8.8).
`status` and `version` sort by the stored **text**, not by meaning. An unknown key falls back to the
slice's first default key, in the direction it asks for (for game versions `?sort=unknown` is oldest
first, the opposite of the default order), instead of failing. Each column sorts once: when two keys
mean the same column, the first one counts. The order always holds the slice's unique keys, so it is
total. A `sort` that names no key (`?sort=,`) counts as no `sort`. Without `sort`, translations order
by `(FileId, GossipId)` (with `mine=true`: the shown proposal newest written first,
then `FileId`, then `GossipId`, #1491, #1384), game versions by
version number, the highest first (ADR-0089), and catalog entries by category, level, name and DID.
Only these two default translation orders give each row a `place` and take `after` (ADR-0077); with a
`sort`, `place` is `null` and `after` is refused.

---

## 7. AuthSystem endpoints (`auth-api`)

### 7.1 OpenIddict protocol endpoints

| Method | Route | Auth | Purpose |
|---|---|---|---|
| `GET` `POST` | `connect/authorize` | anonymous (cookie challenge) | authorization-code flow entry; sends a caller without a session to the login page, or answers `login_required` when the request says `prompt=none` |
| `POST` | `connect/token` | anonymous (client-authenticated) | token issuance (auth code / refresh / client credentials; password in Testing) |
| `GET` `POST` | `connect/userinfo` | bearer token | OIDC userinfo — `sub`, and `email`/`name`/`role` per granted scope |
| `GET` `POST` | `connect/logout` | anonymous | RP-initiated end-session for this device only: revokes the one authorization behind a valid `id_token_hint` and its tokens (#931) and clears this browser's sign-in cookie. Without a valid hint it revokes nothing |
| `POST` | `connect/revoke` | client-authenticated | token revocation |
| `POST` | `connect/introspect` | confidential client | token introspection (POST only — ADR-0061) |
| `GET` | `/.well-known/openid-configuration` | anonymous | OIDC discovery document |
| `GET` | `/.well-known/jwks` | anonymous | JSON Web Key Set (public signing key) |

A request that OpenIddict or a `connect/*` handler refuses gets the OAuth error shape, not
`ProblemDetails`: `error` and `error_description`. `connect/token` sends them as a JSON body (RFC 6749
§5.2). `connect/authorize` sends them back to the client's `redirect_uri` in the query string (RFC 6749
§4.1.2.1). Every refusal the token handler makes itself is **400** `invalid_grant` (#903): a code or
refresh token that is no longer valid, wrong credentials on the Testing-only password grant, and that
grant's `account_deletion_scheduled` answer (in `error_description`). OpenIddict's own checks can give
other codes, for example **401** `invalid_client` for a wrong client secret or **400**
`unsupported_grant_type`.

Every `auth-api` endpoint that takes a bearer token (`connect/userinfo` and the `auth/*` rows marked
"bearer token" below) takes only a token whose `aud` names `lotrokoniecdev-auth-api`. Any other token,
the service's client credentials token too, gets **401** with `error="invalid_token"` in
`WWW-Authenticate` (#1023). `connect/userinfo` answers the same way for an account that no longer
exists (#955). A 429 from the limiter and a 500 from an unhandled exception come from the shared
pipeline as `ProblemDetails`: the status code already tells a temporary failure from a final one
(ADR-0067 §8).

The sign-in UI is server-rendered Razor Pages: `/Account/Login`, `/Account/Register`,
`/Account/ConfirmEmail`, `/Account/ResendConfirmation`, `/Account/ForgotPassword`,
`/Account/ResetPassword`, `/Account/ConfirmEmailChange`, `/Account/RevertEmailChange`,
`/Account/CancelDeletion` (the landing page of the e-mailed cancel link — LEGAL-01) and
`/Account/PrivacyPolicy`.

### 7.2 Account & credential endpoints (`auth/*`)

| Method | Route | Auth | Body / result |
|---|---|---|---|
| `POST` | `auth/register` | anonymous | `RegisterRequest` → **202** with no body, whether or not the address already has an account (#860). A free address gets an account with the `Translator` role and a confirmation mail; a taken one gets a notice to its owner instead; a reserved one (#684) gets nothing. A taken username is **422** `Auth.UserAlreadyExistsByUsername`; a breached password is **400** `Auth.PasswordFoundInBreaches` (ADR-0066) |
| `POST` | `auth/confirm-email` | anonymous | `ConfirmEmailRequest { email, token }` |
| `POST` | `auth/resend-email-confirmation` | anonymous | `ResendEmailConfirmationRequest` — always succeeds (hides whether the account exists) |
| `POST` | `auth/forgot-password` | anonymous | `ForgotPasswordRequest` — always succeeds (hides whether the account exists) |
| `POST` | `auth/reset-password` | anonymous | `ResetPasswordRequest { email, token, newPassword }` |
| `POST` | `auth/change-password` | bearer token | `ChangePasswordRequest { currentPassword, newPassword }` |
| `POST` | `auth/account/delete` | bearer token | `DeleteAccountRequest { password }` — **schedules** the GDPR deletion (ADR-0031): 14-day grace window, account locked for the window, sessions and refresh tokens revoked, one-time cancel link e-mailed → **204** with `X-Deletion-Scheduled-At` / `X-Deletion-Finalizes-At` headers. The erasure runs in the finalizer after the window |
| `POST` | `auth/account/cancel-deletion` | anonymous (e-mailed one-time token) | `CancelAccountDeletionRequest { email, token }` → **200** `CancelAccountDeletionResponse { passwordResetToken }` — unlocks the account and forces a password reset (the old password may be the attacker's) |
| `POST` | `auth/account/change-email` | bearer token | `ChangeEmailRequest { newEmail, currentPassword }` — **starts** an e-mail change (ADR-0048). Nothing on the account changes yet: a warning goes to the old address, then a verification link (24 h) to the new one. The answer is the same for any new address (#860): if it already has an account, its owner gets a notice instead of the link, and a reserved address (#684) gets nothing. Confirming happens on `/Account/ConfirmEmailChange` (GET shows the form, POST applies). Then the old address gets a 14-day link to `/Account/RevertEmailChange`, which restores the address and clears the password, unless the undo link of an earlier change still works (#1789) |
| `GET` | `auth/account/data-export` | bearer token | `AccountDataExportResponse` — the **account representation** the "Moje konto" page renders, with the account's links. Not the GDPR export: it leaves out the contact details (`phoneNumber` is always `null` here) |
| `POST` | `auth/account/data-export` | bearer token | `DownloadAccountDataRequest { password }` → **200** `AccountDataExportResponse` without links — the **GDPR Art. 15 export**, contact details included, only behind the current password (#690, ADR-0052). Wrong password → **400** `Auth.InvalidCurrentPassword`, none sent → **400** `Auth.ExportPasswordRequired`. Every attempt that reaches the password check is written to the audit log |
| `GET` | `auth/admin/accounts?page=` | admin token (`AdminToken` policy) | `AccountListResponse { items, page, pageSize, totalCount }` — 50 accounts a page, ordered by username ignoring case, erased accounts left out (#1488). Each `AccountSummaryResponse { userId, username, email, roles, deletionScheduledAt }` carries the role change its state allows. A page below 1 → **400** `Auth.AccountListPageInvalid` |
| `PUT` | `auth/admin/accounts/{accountId}/reviewer` | admin token | gives `Reviewer` next to `Translator` → **204**, then revokes every session of that account (#1488). Already a reviewer → **204**, nothing changes. An account that is an admin, has no `Translator` or has a deletion scheduled → **422** `Auth.ReviewerRoleNotAllowed`; unknown id → **404**. An overlapping call that already gave the role → **204**. Identity refusing the write for another reason → **500** `Auth.ReviewerRoleChangeFailed` |
| `DELETE` | `auth/admin/accounts/{accountId}/reviewer` | admin token | takes `Reviewer` away → **204**, then revokes every session of that account. Never refused for the account's state; an account without the role → **204**, nothing changes, also when an overlapping call took it first. Identity refusing the write for another reason → **500** `Auth.ReviewerRoleChangeFailed` |
| `GET` | `/` | anonymous | discovery document (links into the account flows) |

`RegisterRequest`: `{ username, email, password, acceptedPrivacyPolicy, acceptedTermsOfService }`.
Both flags **must be `true`**; each acceptance and its time are stored and appear in the data export.
There is no data-processing consent: the account runs on the contract, not on consent (ADR-0068,
#1073). The data export still carries `dataProcessingConsentGiven`/`dataProcessingConsentDate`, set only
on older accounts, until the columns are dropped (ADR-0023, #1130).

Password rules (`PasswordValidationRules.cs`, lengths in `PasswordConstants.cs`): **8–128** characters,
at least one digit, one lowercase letter, one uppercase letter and one special character, and not in a
known data breach. The e-mail is unique (case-insensitive, enforced by the unique `EmailIndex`), ≤ 250,
regex-checked (`EmailConstants`), and it **is the login** (ADR-0022). The username is a
**display-only name**: unique (case-insensitive), letters and digits only (`UsernameConstants`), ≤ 150;
it never signs anyone in. A confirmed e-mail is **required to sign in**; lockout is **5 failed attempts
/ 5 min**, and a successful password reset ends it (ADR-0053).

> **Answers that hide whether an address has an account wait for a minimum time** (ADR-0059).
> `auth/forgot-password`, `auth/reset-password`, `auth/confirm-email` and `auth/account/cancel-deletion`
> answer no sooner than **500 ms** after the lookup starts, `auth/register` after **1 s**, and
> `auth/resend-email-confirmation` after **3 s** (it sends the mail inside the request). The matching
> auth pages and every failed sign-in on `/Account/Login` that shows the general message wait the
> same. A malformed request is refused at once.

> **No registration saga.** Registering creates only the AuthSystem user (ADR-0002 §7, ADR-0004). The
> TMS `Translator` profile is created on the caller's first authenticated request to `tms-api` (§2.2).

---

## 8. TranslationSystem endpoints (`tms-api`)

All routes are under `/api/v1` unless noted. All need a bearer token except `GET /`,
`GET /translation-files/{lang}` and `GET /progress`.

### 8.0 Discovery

| Method | Route | Auth | 200 |
|---|---|---|---|
| `GET` | `/` | **anonymous** (ADR-0040) | `DiscoveryResponse { name }` + links |

The discovery document lists every entry point that takes no id, filtered by what the caller may
reach: an anonymous caller gets `self`, `translation-file` and `progress`; a logged-in
user also gets the entry points their role allows (§10.1). Clients resolve every path from it by rel
name (ADR-0041).

### 8.1 Game versions

| Method | Route | Policy | Result |
|---|---|---|---|
| `GET` | `/api/v1/game-versions` | `RequireTranslatorRole` | **200** `CollectionResponse<GameVersionResponse>`, newest first (optional `?sort=`, §6) |
| `GET` | `/api/v1/game-versions/{id:guid}` | `RequireTranslatorRole` | **200** `GameVersionResponse` · **404** |
| `POST` | `/api/v1/game-versions` | `RequireAdminRole` | **201** `GameVersionResponse` (`Location: /api/v1/game-versions/{id}`) · **400** · **422** (version already registered, or not higher than every registered one) |
| `PUT` | `/api/v1/game-versions/{id:guid}/version` | `RequireAdminRole` | **200** `GameVersionResponse` · **400** · **404** · **409** · **422** — see below |
| `DELETE` | `/api/v1/game-versions/{id:guid}` | `RequireAdminRole` | **204** · **400** · **404** · **422** — see below |
| `POST` | `/api/v1/game-versions/{id:guid}/import` | `RequireAdminRole` | **200** `ImportSummary` · **404** (unknown version) · **413** (upload too large) · **422** (parse / empty / duplicate / mass removal / superseded) — see §8.3 |

`GameVersionResponse`: `{ id, version, detectedAt, status }`. `RegisterGameVersionRequest`:
`{ version }` (dotted notation, e.g. `"48.0"`, ≤ 11 chars, one to three segments; canonicalized —
`48` = `48.0`).

**The number moves forward** (#722, ADR-0089). `POST` refuses a number that is not higher than every
registered one, whatever their status or date: **422** `GameVersionEntity.NotHigherThanEarlierVersions`.

**`PUT /game-versions/{id}/version`** (#722) corrects a number that was typed wrong, on a version of any
status, also after an import. `RenumberGameVersionRequest`: `{ version }`, with the same format rules. The
new number must be free, higher than every version registered before this one and lower than every version
registered after it. Otherwise **422** (`GameVersionEntity.LotroNotationVersion.AlreadyTaken` /
`GameVersionEntity.NotHigherThanEarlierVersions` / `GameVersionEntity.NotLowerThanLaterVersions`). Sending
the number the version already has is a **200** that changes nothing, so a repeated request is safe. No other
row is written: translations point at the version by its id. After every success, a repeated number too, the
API counts the numbers of `GET /progress` again in the background (§8.5), so they show the new number a few
seconds later. A correction sent while an import is being saved waits until that import commits. When another
request deletes the version meanwhile, the answer is **409** (`Db.ConcurrencyConflict`).

**`DELETE /game-versions/{id}`** (#209) removes a version that was registered by mistake. A
`Processed` version is never deleted, because an import ran against it. An `Unprocessed` or
`Superseded` version with **no translation pointing at it** may be deleted, which frees its version
number (#624); it can be registered again only while it is higher than every number left. Otherwise
**422** (`GameVersionEntity.ProcessedCannotBeDeleted` /
`GameVersionEntity.CannotDeleteReferencedVersion`); an unknown id is **404**. The duplicate check on
`POST` ignores status: correcting or deleting the wrong row is the way back, not a second row with the
same version.

### 8.2 Translations

| Method | Route | Policy | Result |
|---|---|---|---|
| `GET` | `/api/v1/translations` | `RequireTranslatorRole` (#1955) | **200** `PaginationResponse<TranslationListItemResponse>` · **400** (an option value that does not bind, such as `status=Banana`, `match=foo` or an empty `match=`; a status or match name is case-sensitive. Also a `match` that binds to a number which is not a mode, such as `match=7`, `match=-1` or `match=WholeWord,WholeText` (binding adds the names of a comma list up to 3): `Translations.UnknownSearchMatch`.) |
| `GET` | `/api/v1/translations/stats` | `RequireTranslatorRole` | **200** `TranslationStatsResponse` |
| `GET` | `/api/v1/translations/{id:guid}` | `RequireTranslatorRole` | **200** `TranslationDetailResponse` · **404** |
| `GET` | `/api/v1/translations/{id:guid}/same-source-text` | `RequireTranslatorRole` | **200** `SameSourceTextTranslationsResponse` · **404** (unknown row, soft-removed row, or a row with nothing to translate) — see below |
| `GET` | `/api/v1/translations/{id:guid}/history` | `RequireTranslatorRole` | **200** `PaginationResponse<TranslationHistoryEntryResponse>` · **404** (unknown row) — see below |
| `PUT` | `/api/v1/translations/{id:guid}/translated-text` | `RequireTranslatorRole` | **200** `TranslationDetailResponse` · **400** · **403** · **404** · **409** · **412** · **422** · **428** · **429** |
| `POST` | `/api/v1/translations/{id:guid}/fill-identical` | `RequireTranslatorRole` | **200** `FillIdenticalTranslationsResponse` · **400** · **403** · **404** · **409** · **412** · **422** · **428** · **429** — see below |
| `POST` | `/api/v1/translations/{id:guid}/approve` | `RequireAdminRole` | **204** · **400** · **403** · **404** · **409** · **422** |
| `POST` | `/api/v1/translations/approve` | `RequireAdminRole` | **200** `BulkApproveTranslationsResponse` · **400** · **403** · **409** — see below |
| `POST` | `/api/v1/translations/{id:guid}/reject` | `RequireAdminRole` | **204** · **400** · **403** · **404** · **409** · **422** — see below |
| `POST` | `/api/v1/translations/reject` | `RequireAdminRole` | **200** `BulkRejectTranslationProposalsResponse` · **400** · **403** · **409** — see below |

**`GET /translations`** query parameters. They are the properties of `ListTranslationsRequest` in
`TranslationSystem.Contracts`: the endpoint binds that record and the website builds its address from
it, so a name is written once (#1478). The list holds only Polish rows and takes no language; an
unknown name, such as the old `lang`, is ignored.

| Param | Type | Default | Meaning |
|---|---|---|---|
| `search` | string? | — | case-insensitive search of the English source **or** the Polish, trimmed first; `match` decides how it must match. Every character of the term matches itself. A term made only of the digits 0–9 also matches the rows whose `FileId` or `GossipId` equals it, and `FileId:GossipId` also matches that one row (#1406). An id match only adds rows, in every `match` mode: the text match always runs |
| `match` | `TranslationSearchMatch` | `Contains` | how `search` must match (#1477): `Contains` anywhere in the text (`ILIKE`, LIKE special characters escaped); `WholeWord` with no letter, digit or `_` right before or after it; `WholeText` the whole text, ignoring white space at both edges and one grammar mark at the end (`[`, 1 to 4 ASCII letters, `]`, such as `[E]`). `WholeWord` and `WholeText` run as a PostgreSQL regex (`~*`) with every ASCII character that is not a letter or digit escaped. Without `search` it changes nothing. The pager links keep it, and leave out `Contains` |
| `status` | `TranslationStatus`? | — | filter; `NeedsReview` is the "needs retranslation" view. Without it the list leaves out the rows with nothing to translate, a search included; `NothingToTranslate` shows them (#1421) |
| `page` | int | `1` | at least 1 |
| `pageSize` | int | `50` | clamped to 1–100 |
| `sort` | string? | — | multi-field sort, §6 (`fileId`, `gossipId`, `status`, `submittedAt`) |
| `conflictsOnly` | bool | `false` | only rows with Polish whose **exactly identical** English text has two or more different Polish texts among the live rows (#1347). Untranslated rows never count as a difference and are not listed. Status and search narrow the listed rows; the conflict is judged on the whole live group. The pager links keep it |
| `mine` | bool | `false` | only rows whose shown proposal (the waiting one, else the one that was sent back, else the live one) the caller wrote; the caller's translator profile comes from the **token**, never from the address (#1491, #1384). Without `sort` the newest written text comes first, then `FileId`, then `GossipId`; an approval does not move a row, because its copy keeps the time of the text it copies, and neither does a send-back (#1345). It combines with every other filter. A caller with no token, a refused (for example expired) token or no translator profile gets **200** with an empty page, never a 401. The pager links keep it |
| `changeWaiting` | bool | `false` | only `Approved` rows with a newer waiting proposal: the website's „Poprawka czeka” filter (spec 0014). It combines with every other filter |
| `rejected` | bool | `false` | only rows whose last text was sent back, until a newer one is saved or approved, with or without a text in the game: the website's „Odrzucone” filter (#1345). It combines with every other filter |
| `after` | string? | — | a row's `place` from an earlier answer of this list (ADR-0077, #1490): the answer holds at most `pageSize` rows that come **after** that place, with the same filters and the same default order, and `page` is ignored. A blank value counts as absent. A place the API cannot read (bad text, a number out of range), a place made for the other order (`mine` on or off), and `after` together with `sort` give **400** `Translations.UnreadablePlace` or `Translations.AfterWithSort`. A save never moves a row to a later place in either default order, so the first row after a saved row's old place is its next row. The pager links never carry it |

Soft-removed rows are always left out, and rows with nothing to translate come back only with
`status=NothingToTranslate`. Default order `(FileId, GossipId)`, or newest written first with
`mine=true`.

Every item has `place`, an opaque string for `after` (ADR-0077); it is `null` when the request has a `sort`.
Clients copy it and never read it. With `after`, the response's `page` is the page
that holds the first returned row at that `pageSize` (counted from the rows that are not after the place),
or the last page that exists (at least 1) when no row follows; `totalCount` is still the size of the whole
filtered list. The `self` link is the request as sent, `after` included; the first, last, previous and next
links are numbered pages without it. The answer is on no numbered page, so it always has the first page
link, and the last page link whenever the list has a row. An `after` request runs three queries (the total, the rows after the
place, the items), so under a concurrent write `page` can be one off; it is kept inside the pages that
exist. A "Tylko moje" request with `after` from a caller with no translator profile gets an empty page 1.

**`PUT /translations/{id}/translated-text`** body `SaveTranslatedTextRequest`: `{ translatedText }`, header
`If-Match` with the row's `translatedTextETag` (#1589).
Replaces the row's Polish text: the text the edit form shows, which is the waiting proposal, else the
live text. The address names the row, and the row must already exist (it comes from an import), so a
save never creates one (#1588). Clients follow the row's `upsert` link, which carries this address;
`PUT /translations` no longer exists (405). `translatedText` must not be empty and must be at most 32767
characters, the most the DAT can hold (ADR-0043). Before every check the API takes out the characters
no text of the game uses: a control character other than a tab, CR or LF is removed, one that breaks a
line (U+000B, U+000C, U+0085, U+2028, U+2029) becomes a space, and U+001E becomes a hyphen (ADR-0043
amendment of 2026-12-13). Both checks count the line breaks at the end too, so a text of only line
breaks is empty. When the row's English does not end with a line break, the stored text drops the line
breaks (CR and LF) at its end; spaces and breaks inside the text stay (#1476, ADR-0039
amendment of 2026-11-21). The translator is taken from the **token**, never
the body. A save that changes the shown text adds a waiting proposal that replaces the waiting one (spec 0014). An `Approved`
row stays `Approved` and keeps its text in the file until someone approves the new proposal; a row
with no live text becomes `Draft`. A save never rebuilds the file. Two saves at once
on one row → **409** for the second (`Db.ConcurrencyConflict`), and so does a save after another write
changed the row it read. A soft-removed row → **422** (`TranslationEntity.CannotEditRemoved`); a row
with nothing to translate → **422** (`TranslationEntity.CannotEditNothingToTranslate`, #1421); unknown
row id → **404**. `translatedText` must hold exactly as many `<--DO_NOT_TOUCH!-->` placeholders as
the row's current English, never its previous English: otherwise → **400**
(`TranslationEntity.TranslatedText.PlaceholderCountMismatch`), because the patcher cuts the text on
the placeholder and the game puts an argument into each cut (#1437). A caller who is neither
an admin nor a reviewer spends the per-account save budget (§2.4, ADR-0072): past it → **429**
(`Translations.SaveBudgetExhausted`; `Translations.OverwriteBudgetExhausted` when only the budget for
rows that already have Polish is spent, so a row with no Polish still saves). A refused save changes
nothing and spends nothing.

The save must name the text it replaces, so nobody replaces a text they never saw (#1589, ADR-0040
amendment of 2026-12-24). `translatedTextETag`, on the row's detail and on each list item, is the entity
tag of the text the row shows: the waiting proposal, else the live text, and a fixed tag for no text. An
approval or an import does not change it. A client copies it as it is into `If-Match`. It is a quoted run of
1 to 64 ASCII letters or digits; the website sends no other shape. No readable tag, `*` included → **428**
(`Translations.TextTagRequired`). No sent tag equals the row's current one → **412**
(`Translations.StaleText`): read the row again, show its text to the person, and send the new tag if they
still want to save. The comparison is the strong one, so a weak tag never matches. Both checks come after
the 400, 404 and 422 checks and before the save budget. A save of the text the row already shows answers
**200** with any readable tag, writes nothing and spends nothing, so the PUT is idempotent. The answer
carries no `ETag` header, because the stored text can differ from the sent one; the new tag is in the body.

**`POST /translations/{id}/approve`** (admin only until #1368), body `ApproveTranslationRequest`:
`{ proposalId, updatedAt }`, the proposal the reviewer approves and the row's `updatedAt` the page
showed (spec 0014). The proposal is the waiting one, the live one on a "Do ponownego sprawdzenia" row
(an approval again), or an older approved one of the row (a restore, #50). An approval again and a
restore add a copy of the text, approved at once, whose author stays the author of the text; a waiting
proposal stays waiting. A row that changed since, or any other proposal → **409**
(`TranslationEntity.StaleProposal`). A repeat of the
caller's own approval that already took effect → **204** with no write (it schedules the rebuild
again, in case the first attempt stopped before it). Another write that changes the row after it was
read → **409** (`Db.ConcurrencyConflict`). A row with no Polish → **422**
(`CannotApproveWithoutTranslation`), a soft-removed row → **422** (`CannotApproveRemoved`), unknown id
→ **404**. A text with another number of `<--DO_NOT_TOUCH!-->` placeholders than the row's current
English, which an import can leave behind → **400** with the save's code, for a restore too
(`TranslationEntity.TranslatedText.PlaceholderCountMismatch`, #1524). Success → **204**. The clients
follow the `approve` link on the proposal; the one of an older
version is in the row's history. It schedules a background rebuild of the file (PERF-04,
ADR-0021); the response does not wait for it, so a download can trail the commit for a moment.

**`POST /translations/approve`** — bulk approve (#322), body `BulkApproveTranslationsRequest`:
`{ items: [{ id, proposalId, updatedAt }, ...] }` (1–100 items, the list's largest page; only the
first item for a row counts). Each item is decided as a single approve would decide it, with one
difference: a bulk approve never puts an older version back, so it skips an older approved proposal (#50).
Every item a single approve would refuse (and a repeat) is skipped too, so one refused row never fails the batch, and
there is no 400/404/409/422 for a single row. The batch is one transaction: another write that changes a
row this batch approves, after the request read it, fails the whole batch with **409**
(`Db.ConcurrencyConflict`, ADR-0078 §6). A row the batch skips is not written, so a write to it does
not fail the batch.
Response `BulkApproveTranslationsResponse`: `{ requested, approved, skipped }` with
`approved + skipped == requested`. One background rebuild is scheduled when a row was approved or a
repeat was skipped (the first attempt may have stopped before its rebuild).

**`POST /translations/{id}/reject`** (admin only until #1368, #1345), body `RejectTranslationProposalRequest`:
`{ proposalId, reason }`. It sends the waiting proposal back to its author. A live text stays live and the file is not
rebuilt. A row with nothing live loses its last Polish and becomes `Untranslated`, whatever its English. The API
stores the reason without the white space at its edges, with LF line breaks and without the characters no text of
the game uses; then it must have 1 to 1,000 characters. An empty one → **400**
`TranslationProposalEntity.RejectionReason.NullOrEmpty`, a longer one → **400**
`TranslationProposalEntity.RejectionReason.LongerThanAllowed`. The checks of the row run in this order: unknown id →
**404**; a soft-removed row → **422** (`TranslationEntity.CannotRejectRemoved`); the caller's own waiting text → **403**
with the code `TranslationProposal.OwnProposal` (a 403 with no code is the missing role); a repeat of the caller's own
reject → **204** with no write, and the first reason stays; any other proposal → **409**
(`TranslationEntity.StaleProposal`). Another write that changes the row after it was read → **409**
(`Db.ConcurrencyConflict`). Success → **204**. Clients follow the `reject` link on the waiting proposal.

**`POST /translations/reject`** — bulk reject (#1345), body `BulkRejectTranslationProposalsRequest`:
`{ items: [{ translationId, proposalId, reason }, ...] }` (1–100 items; only the first item for a row counts). One empty or
too long reason refuses the whole request with the codes above and changes nothing. An item a single reject would
refuse, and a repeat, is skipped, so there is no 403, 404, 409 or 422 for a single row. The batch is one transaction:
another write that changes one of its rows after the request read it gives **409** (`Db.ConcurrencyConflict`) for the
whole batch. Response `{ requested, rejected, skipped, skippedOwn }` with `rejected + skipped == requested`;
`skippedOwn` is the part of `skipped` that the caller wrote.

`TranslationDetailResponse` (the side-by-side editor):

```json
{
  "id": "0190...", "fileId": 620756992, "gossipId": 1002,
  "sourceText": "Welcome to Middle-earth, <--DO_NOT_TOUCH!-->!",
  "argsOrder": "1", "argsId": "1",
  "translatedText": "Witaj w Śródziemiu, <--DO_NOT_TOUCH!-->!",
  "previousSourceText": null,
  "submitter": { "id": "0190...", "displayName": "Aragorn" },
  "approver":  null,
  "status": "Draft",
  "createdAt": "2026-06-18T10:00:00+00:00",
  "updatedAt": "2026-06-19T08:30:00+00:00",
  "liveProposal": null,
  "rejectedProposal": null,
  "waitingProposal": {
    "id": "0193...", "text": "Witaj w Śródziemiu, <--DO_NOT_TOUCH!-->!",
    "author": { "id": "0190...", "displayName": "Aragorn" },
    "origin": "Save", "copiedFromProposalId": null, "outcome": "Waiting", "createdAt": "2026-06-19T08:30:00+00:00",
    "decidedBy": null, "decidedAt": null, "rejectionReason": null
  },
  "translatedTextETag": "\"c8fa2e4155698d28\"",
  "glossaryTerms": [
    { "entryId": "0194...", "englishTerm": "Middle-earth", "polishTerm": "Śródziemie",
      "note": null, "otherPolishForms": [], "warnsWhenMissing": true }
  ],
  "memberships": [
    { "did": 1879048439, "kind": "Quest", "name": "The Bird and Baby", "role": "Objective", "objectiveIndex": 1 }
  ]
}
```

`glossaryTerms` are the glossary entries whose term is in `sourceText`, in their order in the text (spec 0024).
The website checks the Polish against them with no request of its own, so the save and the copy into identical
rows answer with them too. The API never refuses a text for a missing term.

`memberships` are the places where a catalog entry uses this text (spec 0008), ordered by kind, name, DID and
the place in the entry. An entry that names the text in two places is there twice. A quest or a deed that
does not name the text but has it in its own file is there once, with the role `Other` (#1895). A text that an
import removed keeps only the entries that name it. An empty list means that no entry names the text or has it,
still live, in its own file. Each one has a `catalog-entry` link to the entry (§8.8). The answers of a save and of a fill carry the
same list without links, as they carry no links at all.

`translatedText` is the live text, or the waiting text on a row with nothing live (spec 0014).
`liveProposal` and `waitingProposal` are the proposals behind them. A copy names the proposal it copies in `copiedFromProposalId`, so the
editor sees that a second click of „Zatwierdź ponownie stary tekst” already took effect.
`rejectedProposal` is the text that was sent back last, with `rejectionReason`, `decidedBy` and `decidedAt`, until a newer
text is saved or approved (#1345). It is not in `translatedText`, and `translatedTextETag` does not cover it.

`TranslationListItemResponse` is the lighter `{ id, fileId, gossipId, sourceText, translatedText,
status, submitter, updatedAt, place, proposalToApprove, rejectedAt, translatedTextETag }`; `rejectedAt` is when the row's
last text was sent back, with no reason, until a newer text is saved or approved (#1345); `translatedTextETag` is what a
save from the list sends in `If-Match` (#1589); `proposalToApprove` is `{ id, text,
author, outcome }` of the waiting proposal, or of the live one on a "Do ponownego sprawdzenia" row, with
the `approve` link for an admin. When `proposalToApprove` is set, the website shows its text and its
`author`, never `submitter`: `submitter` is the author of `translatedText`, and on a row with a live text
that is the live text, which a waiting change does not replace (#1544). `submitter` is `null` for an untranslated row. Each item's `place` is the opaque value for `after` (ADR-0077); it is `null` on a text of a catalog entry (§8.8). `previousSourceText` is the **old English** kept for review after a
game update invalidated the row; it is set from the invalidation until the row is approved again.

**`GET /translations/{id}/same-source-text`** (#1347) — the editor's "other rows with the same text"
panel. It returns the other live rows whose `SourceText` is exactly the row's (the args columns do
not matter here): rows with Polish first, then `(FileId, GossipId)`, at most **50**. `totalCount`
counts all of them; `hasConflictingTranslations` is `true` when the live group, this row included,
has two or more different non-null Polish texts. `fillableIdenticalCount` counts every other live
row with no approved translation (empty rows and drafts) whose text **and** args columns are the
row's, not only the 50 shown: the rows the fill below can write (#1587, #1648). A draft that already
holds this row's text counts too. `fillableWithOtherTextCount` counts how many of them hold another
text than this row's form shows (its waiting proposal, else its live text). An empty row counts,
unless this row has no Polish either. At 0 a copy of this row's own text would write nothing.
The panel itself writes nothing. Clients follow the `same-source-text` rel on the translation rather than build
the URL. For a caller who asks for links, the answer carries `fill-identical` while
`fillableIdenticalCount` is at least 1.

```json
{
  "items": [
    { "id": "0190...", "fileId": 620756996, "gossipId": 127768437,
      "translatedText": "Krzepki Topornik", "status": "Draft",
      "submitter": { "id": "0190...", "displayName": "Gimli" } }
  ],
  "totalCount": 2,
  "hasConflictingTranslations": true,
  "fillableIdenticalCount": 2,
  "fillableWithOtherTextCount": 1
}
```

**`GET /translations/{id}/history`** (#50, spec 0014) — every proposal of the row, newest first
(`createdAt`, then the id), for every signed-in translator. A soft-removed row and a row with nothing to
translate have a history too. The query options are the properties of `ListTranslationHistoryRequest`:
`page` (from 1) and `pageSize` (1–100, default 20); a value outside the range becomes the nearest one,
and a page past the last one is empty with the true `totalCount`. Clients follow the `history` rel on
the translation.

```json
{
  "items": [
    { "kind": "proposal", "createdAt": "2026-12-20T12:30:00+00:00",
      "author": { "id": "0190...", "displayName": "Aragorn" },
      "proposal": {
        "id": "0193...", "text": "Witaj w Śródziemiu!", "origin": "OlderVersionPutBack",
        "copiedFromProposalId": "0193...", "copiedFromCreatedAt": "2026-12-18T09:00:00+00:00",
        "outcome": "Approved", "decidedBy": { "id": "0190...", "displayName": "Gandalf" },
        "decidedAt": "2026-12-20T12:30:00+00:00", "isLive": true } }
  ],
  "page": 1, "pageSize": 20, "totalCount": 1, "totalPages": 1,
  "hasNextPage": false, "hasPreviousPage": false
}
```

`kind` is plain text, never an enum: a client shows a kind it does not know as a plain line with
`createdAt` and `author`, so a new kind (#1422) breaks no older website. `author` wrote the text; on a
restore and an approval again it is the author of the copied text, and `decidedBy` is who acted.
`copiedFromCreatedAt` is the time of the entry such a copy copies; it is `null` on every other proposal,
and when that entry's own time is approximate. The times of a proposal with the origin `Backfill` are
approximate. `rejectionReason` is set exactly on a proposal with the outcome `Rejected` (#1345). For a caller who asks
for links, a proposal carries `approve` when the caller may approve it: on an older approved one, that link is the
restore. The waiting one also carries `reject` when the caller may send it back.

**`POST /translations/{id}/fill-identical`** (#1587, #1648, spec 0019) — saves one text in this row
and in every other row with the same English and no approved translation. The body is
`FillIdenticalTranslationsRequest { translatedText }`, and `If-Match` carries this row's
`translatedTextETag`, with the same **412** and **428** as the save (#1589); the server finds the rows to
fill at the moment of the save, and the client never sends a list of rows. It writes the text into every other
live row in status `Untranslated` or `Draft`, by any author, whose `SourceText`, `ArgsOrder` and
`ArgsId` equal this row's, except a draft that already holds the text, and into this row only when
the text differs from the text the form shows (its waiting proposal, else its live text; the stored
form, without the characters and the line breaks at the end that the save removes). Approved rows,
rows in `NeedsReview`, removed rows and rows with nothing to translate (#1421) never change. A
replaced draft stays in the proposal history. Every write is a waiting proposal of the caller; a copy
has the origin `IdenticalTextCopy` and links to the proposal it copies (spec 0014). A fill never
rebuilds the game file. The rows are saved in one transaction: a parallel change of a row the fill
writes is a **409** (`Db.ConcurrencyConflict`), no row changes, and every permit is handed back. This
row is one of them only when its text changed. A plain translator spends one save permit per written
row and one overwrite permit per replaced draft (ADR-0072 amendments of 2026-11-27 and 2026-12-24): a
copy that does not fit is a **429** `Translations.SaveBudgetExhausted` or
`Translations.OverwriteBudgetExhausted`, and every permit is handed back, also after a 409. The checks
and the other answers are the save's (**400** for an empty or too long text or a different placeholder
count, **404**, **422** for a removed row or a row with nothing to translate). The answer is
`FillIdenticalTranslationsResponse { translation, filledCount, translationSaved }`, where
`translationSaved` says whether this row was written. Clients follow the panel's `fill-identical` rel.

`TranslationStatsResponse` (mini dashboard): `{ total, translated, approved, remaining,
nothingToTranslate }` over the active (non-removed) catalog. `total` = the rows with something to
translate, `translated` = rows with Polish (Draft + Approved + NeedsReview), `remaining` =
`total - approved`. `nothingToTranslate` counts the rows every other number leaves out (#1421). It comes from a **30 s server-side cache** (`HybridCache`,
AUDIT-EF-04), so the numbers can lag a write by up to 30 s.

### 8.3 Import (`POST /game-versions/{id}/import`)

Upload of a fresh `exported.txt` for one version (spec 0001), **admin only**, `multipart/form-data`:

- form field `file` — the `||`-format export. The size limit is **256 MB** by default
  (`ImportUploadLimits.MaxUploadBytes`, configurable as `Import:MaxUploadBytes`); a larger file →
  **413**;
- query `allowMassRemoval` (default `false`) — turns off the mass-removal guard. It is the property of
  `ImportExportedTextsRequest` in `TranslationSystem.Contracts`, which the endpoint binds and the
  website builds the address from (#1478).

The handler reads the upload **twice** (spec 0006). The first pass validates the file and compares it
with the stored sources by `(FileId, GossipId)`, hash to hash, without writing anything, so the
mass-removal guard sees the full plan first. The second pass applies the five outcomes (added — with
binary `COPY` — / source-changed / removed / restored / unchanged) and sets the version to `Processed`
in **one atomic transaction**. In the same transaction every version with a lower number that is still
`Unprocessed` becomes `Superseded`; a later import against one of them fails with
`GameVersionEntity.SupersededCannotBeProcessed` (**422**). After the commit a background rebuild of the
file is scheduled (ADR-0021). Importing again into a `Processed` version is allowed and idempotent.
Response `ImportSummary` (`echoed` counts rows whose "source" was our own Polish from a patched game,
already included in `unchanged` — spec 0012; `warnings` report restored rows and superseded versions):

```json
{ "added": 12, "sourceChanged": 3, "invalidated": 2, "removed": 0, "unchanged": 4810, "echoed": 0, "warnings": [] }
```

Failure modes (all **422 `DataConflict`** unless noted):

| `errorCode` | When |
|---|---|
| `Import.ParseFailed` | the upload has lines that cannot be parsed, is not valid UTF-8, or has a `source_digest` that does not match its row (the cut-off file guard) |
| `Import.EmptyUpload` | no translatable rows (empty or comments only) |
| `Import.InvalidRow` | a row has an invalid `(FileId, GossipId)` or source |
| `Import.DuplicateFragmentKey` | two rows share one fragment key |
| `Import.MassRemovalBlocked` | the upload would remove > **20%** of active rows without `allowMassRemoval=true` |
| `GameVersionEntity.SupersededCannotBeProcessed` | the target version was superseded by a newer processed one |
| `GameVersionEntity.NotFound` | unknown version id (**404**) |

### 8.4 Translation-file distribution (`GET /translation-files/{lang}`)

| Method | Route | Auth | Result |
|---|---|---|---|
| `GET` | `/api/v1/translation-files/{lang}` | **anonymous** | **200** `text/plain; charset=utf-8` (the `||` file) · **304** · **404** · **429** |

The CLI and the player app download the ready-made Polish file here. A background worker rebuilds it
after every write that changes the distributed set (PERF-04, ADR-0021). It is never built per request,
so a download can trail a commit for a moment. A full download streams a copy from the API's own disk,
written once per content hash (ADR-0064). HTTP caching:

- the response carries a strong **`ETag`** = the content hash (hex SHA-256 of the UTF-8 body) and
  `Cache-Control: private, no-cache`;
- send **`If-None-Match: "<etag>"`** (or `*`) to get **304 Not Modified** when nothing changed. The
  hash comes from memory, so a 304 does not wake a sleeping database (#1941, ADR-0064);
- the ETag is also the **integrity hash** (AUDIT-SEC-01): the patcher computes the SHA-256 of the
  downloaded body and refuses the file on a mismatch. The hash algorithm and the strong-ETag format
  are a contract between the two contexts;
- `lang` must be `pl` (anything else → **400**); no file built yet → **404**
  (`TranslationFiles.NotFound`);
- one address may call this endpoint **5 times a minute** (policy `translation-file-download`, §2.4).
  The 6th call gets **429** with `Retry-After`. A 304 counts too. A client that keeps its ETag asks
  once per launch, so it stays far below the limit. The CLI treats a 429 like an outage: it keeps its local file and
  the launch goes on (spec 0001 Q5).

The file holds the `Approved`, non-removed rows, sorted by `FileId` then `GossipId`, byte-compatible
with the patcher's writer (approved always `1`, CRLF line ends). `source_digest` (ADR-0047) is the
16-hex digest of the row's English source: the patcher checks the DAT against it before it overwrites
a fragment, so Polish approved for an older English never lands over a changed text. Format:
[README → Translation file format](../README.md#translation-file-format-the-inter-context-contract). Projection:
[DOMAIN.md §projection](DOMAIN.md#projekcja-precomputedtranslationfile).

### 8.5 Public progress (`GET /progress`)

| Method | Route | Auth | 200 |
|---|---|---|---|
| `GET` | `/api/v1/progress` | **anonymous** | `PublicProgressResponse` |

The landing page's public numbers (#309): `{ total, translated, approved, currentGameVersion }` over
the active catalog — the same grouping as `/translations/stats`, so `total` leaves out the rows with
nothing to translate (#1421) — plus the **Processed** game version with the highest number (`null` until
the first import). A separate public contract with totals only.

The API holds the answer in memory with no time limit, so a request without a token sends no query to the
database (#1954, ADR-0021). One with a token can still cause the profile lookup that every endpoint makes, at
most once in 5 minutes. The API counts again in the background after each write that changes a number: a save,
a copy into identical rows, an approval, a bulk approval, an import and a corrected version number. It also
counts after a start when a translation file is already stored. The answer follows the write by a few seconds.
A write from outside the API's process does not count again. Only right after a start, before the first count,
does a request count by itself.

### 8.6 Contribution data export (`GET /translators/me/data-export`)

| Method | Route | Policy | 200 |
|---|---|---|---|
| `GET` | `/api/v1/translators/me/data-export` | `RequireAuthenticatedUser` | `TranslatorDataExportResponse` |

The TMS half of the GDPR Art. 15 export (LEGAL-07, ADR-0032): the caller's translator profile
(`null` if none exists) and ids and per-status counts of every row they submitted or approved, never
the texts. It also lists the proposals they wrote (`proposals`) and the ones they decided
(`decidedProposals`), each with its row, origin, outcome, `writtenAt`, `decidedAt` and `rejectionReason`, the reason of a
send-back they got or made (spec 0014, #1345). A
backfill proposal has no times, and a copy of one has no `writtenAt`, because those times are the
row's last change, not the person's act (ADR-0032). `glossaryChanges` lists every change of the glossary they
made: the change, the entry, the kind and the time, never the terms (#1369). `catalogImports` lists every
catalog import they made: its id and time, never the label (#366). Soft-removed rows are included. No role is needed, because access to your own data must not
depend on your role. It asks for no password; the frontend calls it only after `auth-api` accepted the
password for the Art. 15 file (ADR-0052). Its rel `contribution-data-export` is also what the frontend
uses to detect a token that never reached the API — see the warning on `Rels.ContributionDataExport`.

### 8.7 Glossary

| Method | Route | Policy | Result |
|---|---|---|---|
| `GET` | `/api/v1/glossary` | `RequireTranslatorRole` | **200** `PaginationResponse<GlossaryEntryResponse>` |
| `POST` | `/api/v1/glossary` | `RequireReviewerRole` | **201** `GlossaryEntryResponse` (no `Location`: an entry has no address to read) · **400** · **403** · **409** · **422** |
| `PUT` | `/api/v1/glossary/{id:guid}` | `RequireReviewerRole` | **200** `GlossaryEntryResponse` · **400** · **403** · **404** · **409** · **422** |
| `DELETE` | `/api/v1/glossary/{id:guid}` | `RequireReviewerRole` | **204** · **400** · **403** · **404** · **409** |
| `GET` | `/api/v1/glossary/changes` | `RequireTranslatorRole` | **200** `PaginationResponse<GlossaryChangeResponse>` |
| `POST` | `/api/v1/glossary/import` | `RequireAdminRole` | **200** `{ added, alreadyPresent }` · **400** · **403** · **409** |

The agreed Polish of the names that come back in many texts (#1369; the rules are in spec 0024, the shape of
the data in ADR-0090).

- **`GET /glossary`** takes `search`, `page` and `pageSize` (default and most: 100). The search ignores letter
  case and looks in the English, the Polish, the other forms and the note. In the English a curly apostrophe
  counts as a straight one, and three dots as `…`. The order is alphabetical by the
  English term. Removed entries never come back.
- **An entry:** `{ id, englishTerm, polishTerm, note, otherPolishForms, warnsWhenMissing, version }`. `version`
  starts at 1 and goes up by one on every change.
- **`POST /glossary`** takes `{ englishTerm, polishTerm, note, otherPolishForms, warnsWhenMissing }`; only the
  two terms are required, and `warnsWhenMissing` is `true` when it is left out. A pair that is there already
  gives **422** `GlossaryEntry.AlreadyExists`.
- **`PUT /glossary/{id}`** takes the whole entry and the `version` the caller saw. When somebody
  changed the entry since, the answer is **409** `GlossaryEntry.ChangedMeanwhile`. The same text sent again is
  a **200** that writes nothing. A missing `warnsWhenMissing` means `false` here, because the body is the whole
  entry.
- **`DELETE`** keeps the entry for the history. A second one is a **204** that writes nothing.
- **`GET /glossary/changes`** takes `entryId`, `page` and `pageSize` (50 by default, 100 at most), newest
  first. Each change is `{ id, entryId, kind, author, changedAt, before, after }`. `before` is `null` for a new
  entry and `after` for a removed one.
- **`POST /glossary/import`** takes `{ entries: [ … ] }` with 1 to 1,000 entries in the shape of
  `POST /glossary`, and adds all new pairs or none. One bad entry gives **400** `Glossary.InvalidImportEntry`,
  and the message names its place in the list.
- Two writes at the same moment: when both add one pair, the second one gets **409**
  `GlossaryEntry.AlreadyExists`, but an upload reads the pairs again and leaves out the taken one. When both change or remove one entry, the second one loads the entry again and
  gets the answer it would get a moment later: a success for the same text or the same removal, **409**
  `GlossaryEntry.ChangedMeanwhile` for another text. **409** `Db.ConcurrencyConflict` is left for a third write
  in between.

### 8.8 Catalog entries

| Method | Route | Auth | Result |
|---|---|---|---|
| `GET` | `/api/v1/catalog-entries` | `RequireTranslatorRole` | **200** `PaginationResponse<CatalogEntryListItemResponse>` · **400** (a `progress` that does not bind, such as `progress=done`, an empty `progress=` or `progress=untouched`: the name is case-sensitive. Also a `progress` that is not exactly one filter, such as `progress=7` or `progress=Untouched,Complete`: `CatalogEntries.UnknownProgress`.) |
| `GET` | `/api/v1/catalog-entries/categories` | `RequireTranslatorRole` | **200** `CollectionResponse<CatalogCategoryGroupResponse>` |
| `GET` | `/api/v1/catalog-entries/{kind}/{did:int}` | `RequireTranslatorRole` (#1955) | **200** `CatalogEntryDetailResponse` · **404** `CatalogEntry.NotFound` |

One entry is a quest, a deed or another game object with its texts (spec 0008, ADR-0086). `did` is the game's own
id. Two kinds can share one, so the address of an entry always carries both. `kind` matches in any letter case,
and the answer has the stored spelling. It is plain text: show a kind you do not know as it is. The catalog tables
stay empty until an admin imports the first zip (§8.9). Until then the lists are empty and every address of an entry
is a 404.

**The list** (`GET /catalog-entries`) shows the entries of one kind.

| Option | Meaning |
|---|---|
| `kind` | the kind, in any letter case. Default: `Quest`. An unknown one gives an empty list |
| `category` | the whole name of a category, as `/categories` gives it |
| `zone` | the name of a zone, as `/categories` gives it (#1974). It takes every category of that zone. Accents, letter case and "The" at the start do not matter. An unknown one gives an empty list. With `category` both must match |
| `search` | a part of the entry's name, in any letter case |
| `progress` | `Untouched` (no approved text, also when drafts wait), `InProgress` (some approved, not all) or `Complete` (all approved). An entry with no text to translate is in none of them |
| `sort` | `name`, `level`, `category`, `progress` (§6). The default order stays behind the keys you name: category, level, name, DID |
| `page`, `pageSize` | §6 |

```json
{ "did": 1879048439, "kind": "Quest", "name": "The Bird and Baby", "category": "Shire", "level": 12,
  "progress": { "totalSlots": 2, "approved": 0, "draft": 1, "needsReview": 0, "untranslated": 1, "missingSlots": 1 } }
```

- `progress` has the same numbers as the entry's own address.
- A level code (`-1`, `-2`) and a missing level come after the real levels in both directions of `level`. In the
  same way an entry with no category comes after every category.
- `progress` sorts by approved / total. An entry with no text to translate counts as 0.
- **A `progress` filter or sort can be a few seconds behind an approval or an import.** It reads counts that the API
  holds in memory and counts again in the background (#1968). The numbers in `progress` are always counted live, so
  for a moment an entry under `progress=InProgress` can have every text approved. After an import, a new entry is in
  none of the three filters until that count ends. Right after a start of the API the first such request waits for
  the count: about 6 seconds on a quarter of a CPU.
- **Links:** `self` on each entry, and the page links on the list.

**The start page** (`GET /catalog-entries/categories`, no options) has every category of the quests and the deeds in its
zone or group, in the order the page shows them (spec 0008, #1974).

```json
{ "items": [ { "group": "Zones", "rows": [
  { "name": "Moria", "levelRange": "UpTo65", "lowestLevel": 52, "highestLevel": 60,
    "kinds": [ { "kind": "Quest", "category": null, "entries": 438, "approved": 120, "totalSlots": 4100 },
               { "kind": "Deed", "category": null, "entries": 65, "approved": 0, "totalSlots": 420 } ],
    "parts": [ { "name": "The Great Delving", "levelRange": null, "lowestLevel": 50, "highestLevel": 52,
      "kinds": [ { "kind": "Quest", "category": "Moria: The Great Delving", "entries": 34, "approved": 9, "totalSlots": 300 } ],
      "parts": [] } ] } ] } ] }
```

- **`group`** is one of `Zones`, `Story`, `Instances`, `Missions`, `ClassesAndRaces`, `Factions`, `Crafting`, `Festivals`,
  `PvP` and `Other`. **`levelRange`** is one of `UpTo50`, `UpTo65`, `UpTo95`, `UpTo105`, `UpTo129`, `UpTo139` and
  `From140`, only on a zone, and `null` for a zone with no level. Both are keys: a client has its own words for them.
  A group with no rows is left out, so an empty catalog gives an empty list.
- **`category`** is the value for the `category` option of the list. On a zone it is `null`: ask the list with `zone` and
  the row's `name`.
- **`lowestLevel` and `highestLevel`** are the 10th and the 90th percentile, from the quests, and from the deeds only in a
  row with no quest. A level code does not count. Both are `null` when no level is left.
- **`parts`** has every name inside a zone, and it is empty when the zone has only its own.
- **`approved` and `totalSlots`** come from the held counts, like the `progress` filter, so they can be a few seconds
  behind. A name that an import just brought has `0` in both until the next count. The first request after a start of
  the API waits for the first count, as above.
- An entry with no category is not in the answer. The list still has it.
- **Links:** `self`.

**One entry** (`GET /catalog-entries/{kind}/{did}`) shows its texts.
A `did` that is not a 32-bit integer matches no endpoint, so a signed-in caller gets a 404 and any other caller a 401,
as every unknown address does.

```json
{
  "did": 1879048439, "kind": "Quest", "name": "The Bird and Baby", "category": "Shire", "level": 12,
  "progress": { "totalSlots": 2, "approved": 0, "draft": 1, "needsReview": 0, "untranslated": 1, "missingSlots": 1 },
  "slots": [
    { "sortOrder": 0, "role": "Name", "objectiveIndex": null, "fileId": 620756992, "gossipId": 1,
      "translation": { "id": "0190...", "fileId": 620756992, "gossipId": 1, "sourceText": "The Bird and Baby",
        "translatedText": "Ptak i Dziecię", "status": "Draft",
        "submitter": { "id": "0190...", "displayName": "Aragorn" },
        "updatedAt": "2026-06-19T08:30:00+00:00", "place": null,
        "proposalToApprove": { "id": "0193...", "text": "Ptak i Dziecię",
          "author": { "id": "0190...", "displayName": "Aragorn" }, "outcome": "Waiting" },
        "translatedTextETag": "\"a54253c4cc422ef6\"" } },
    { "sortOrder": 1, "role": "Objective", "objectiveIndex": 1, "fileId": 620756992, "gossipId": 2, "translation": null },
    { "sortOrder": 2, "role": "Other", "objectiveIndex": null, "fileId": 620756992, "gossipId": 3,
      "translation": { "id": "0194...", "fileId": 620756992, "gossipId": 3, "sourceText": "Collected the yellowed recipe",
        "translatedText": null, "status": "Untranslated", "submitter": null,
        "updatedAt": "2026-06-19T08:30:00+00:00", "place": null, "proposalToApprove": null,
        "translatedTextETag": "\"none\"" } }
  ]
}
```

- **`slots`** are the texts that LOTRO Companion names for the object, in their order. For a quest or a deed the
  other live texts of its own file follow, in the order of `gossipId`, with the role `Other` and no
  `objectiveIndex` (#1895). Nobody knows where the game shows those.
- **`translation`** is the item `GET /translations` returns for the same row to the same caller, with the same
  links, so it has all a bulk approve needs. Only `place` is always `null`. The whole field is `null` when we have
  no live row for the text: it never came in an import, or an import removed it.
- **`progress`** counts slots, the `Other` ones too, so a row that two slots share counts twice. `totalSlots` is the sum of the four
  status counters. A slot with no live row is only in `missingSlots`, and a row with nothing to translate (#1421) is in no
  counter, so `totalSlots` can be 0.
- **`level`** below zero is a code: `-1` is the level of the character, `-2` the level of the skirmish.
- **Links:** `self` for every caller, and `bulk-approve` and `bulk-reject` for an admin. No entry point in the service document leads
  here, because the address needs a kind and a DID. Follow the `self` link of an entry in the list, or the
  `catalog-entry` link of a membership (§8.2).

The entry and its named texts are read in one SQL statement, because our own ids of the entries change on every
import (ADR-0086 §3). The `Other` texts are a second one, which looks up by kind and DID.

### 8.9 Catalog import (`POST /catalog-entries/import`)

| Method | Route | Auth | Result |
|---|---|---|---|
| `POST` | `/api/v1/catalog-entries/import` | `RequireAdminRole` | **200** `CatalogImportSummary` · **400** · **413** · **422** |

Upload of one zip with the files of LOTRO Companion (spec 0008, ADR-0086), **admin only**, `multipart/form-data`:

- form field `file`: the zip. It can be a zip of the whole `lotro-data` repository: the import reads
  `quests.xml`, `deeds.xml`, and the two files of each category list (`enums/<list>.xml` and
  `labels/en/enum-<list>.xml`), from any folder. It ignores every other file, and the copies of a data file under
  `labels/`. The size limit is **256 MB** by default (`CatalogImport:MaxUploadBytes`); a larger file → **413**.
  The files it reads may have 128 MB together when they are unpacked (`CatalogImport:MaxUnpackedBytes`);
- form field `datasetLabel`: what the admin calls this data, such as `Update 50.4`, 1 to 100 characters.

Each kind in the zip replaces all entries of that kind. A kind that is not in the zip keeps its data. All of it lands
or none of it does. A second import waits for the one that runs, and the last one wins. The import changes no
translation and schedules no rebuild of the players' file.

```json
{
  "datasetLabel": "Update 50.4",
  "perKind": [
    { "kind": "Quest", "entries": 15489, "slots": 181408, "matchedSlots": 181000, "danglingSlots": 408 },
    { "kind": "Deed", "entries": 5535, "slots": 36771, "matchedSlots": 36700, "danglingSlots": 71 }
  ],
  "warnings": [
    {
      "code": "CatalogImport.RecordWithoutTexts",
      "message": "deeds.xml: A record with no texts was left out. Count: 3, first id: 1879048195.",
      "file": "deeds.xml",
      "count": 3,
      "firstDid": 1879048195,
      "details": []
    }
  ]
}
```

- **`matchedSlots`** are the texts that have a live row at the time of the import, also a row with nothing to
  translate. **`danglingSlots`** are the others. Some are normal, because the files and our export can come from
  different game versions.
- **`warnings`** are notices, not errors. Each one has a `code`, the whole notice in English and its data, so a client
  can say it in its own language (#1952). `count` and `firstDid` are `null` for the two notices about names (#1974):

| `code` | What it says | `details` |
|---|---|---|
| `CatalogImport.RecordWithoutTexts` | records with no texts were left out | empty |
| `CatalogImport.RecordWithoutName` | records with no name were left out | empty |
| `CatalogImport.CategoryWithoutName` | the list has no English name for a category, so it kept its number | empty |
| `CatalogImport.TextInUnknownPlace` | texts in a place the import does not know were not read. At most 100 such notices per file | the one place |
| `CatalogImport.CategoryWithoutGroup` | no rule of the start page places these categories, so they stand in the group `Other` | the categories |
| `CatalogImport.NewZone` | the catalog did not have these zones before. Not sent when it had no zone at all | the zones |

No file, or a missing, blank or too long label (`CompanionDataset.Label.NullOrEmpty` / `.LongerThanAllowed`) →
**400**. Every other defect of the upload is a **422**, and nothing changes:

| `errorCode` | When |
|---|---|
| `CatalogImport.NotAZip` | the file is not a zip, or its list of files is damaged |
| `CatalogImport.NoKnownFile` | the zip has neither `quests.xml` nor `deeds.xml` |
| `CatalogImport.SameFileTwice` | the zip has a file the import reads more than once |
| `CatalogImport.CategoryListMissing` | a kind in the zip lacks one or both files of its category list. The answer names every missing file (#1974) |
| `CatalogImport.UnpackedTooLarge` | the files the import reads are over the unpacked limit |
| `CatalogImport.DamagedFile` | a file cannot be unpacked, does not match its checksum in the zip, or uses a password or an unknown compression |
| `CatalogImport.ParseFailed` | errors inside the files. The answer has their number and the first 10, each with its file, line and id |
| `CatalogImport.NoEntries` | a data file gives no entries, so the import would only delete. The answer says why its records were left out |

---

## 9. Workflow primers

### 9.1 Translator edits a string (browser, interactive)

1. Frontend redirects to `connect/authorize` (auth code + PKCE); the user signs in at `/Account/Login`.
2. `connect/token` returns the tokens; the cookie session stores them (`SaveTokens`).
3. `GET /api/v1/translations?status=Untranslated` → pick a row → `GET /api/v1/translations/{id}`.
4. `PUT` to the row's `upsert` href (`/api/v1/translations/{id}/translated-text`) with
   `{ translatedText }` and `If-Match: <the row's translatedTextETag>` → a waiting proposal; a row with no
   live text becomes `Draft`, an `Approved` row stays `Approved`. A **412** means that someone saved the row
   after step 3.

### 9.2 The admin approves & the file ships

1. `GET /api/v1/translations?status=Draft` (or `NeedsReview`).
2. `POST /api/v1/translations/{id}/approve { proposalId, updatedAt }` (Admin) → **204** — or select
   up to 100 rows and send `POST /api/v1/translations/approve { items }`. A background rebuild of the
   file follows.
3. The CLI `launch` flow does `GET /api/v1/translation-files/pl` with `If-None-Match`, saves the
   file when the server sends a new one (after it checks the body against the ETag hash), and
   re-patches only when the local file's hash changed or a game update replaced subfiles.

### 9.3 A game update lands

1. CLI `export` → `exported.txt`. Admin: `POST /api/v1/game-versions { version }` (registration stays
   manual — ADR-0030), then `POST /api/v1/game-versions/{id}/import` with the file.
2. The diff invalidates source-changed rows that had Polish (→ `NeedsReview`, old English kept) and
   soft-removes rows that are gone; the rebuilt file leaves out both.
3. Translators work the `NeedsReview` queue; approving puts rows back into the file.

---

## 10. HATEOAS rel catalogue

Sent only with `Accept: application/vnd.dev-lotrokoniecdev.hateoas.json`. **Rel names are a frozen
public contract** (ADR-0040, ADR-0041): adding one is cheap, renaming one breaks every client.

### 10.1 `tms-api` rels (`TranslationSystem.Contracts/Hateoas/Rels.cs`)

Entry points in the discovery document `GET /` (each shown only to a caller who may follow it):

| rel | Method | Target |
|---|---|---|
| `self` | GET | `/` |
| `translation-file` | GET | `/api/v1/translation-files/pl` |
| `progress` | GET | `/api/v1/progress` |
| `translations` | GET | `/api/v1/translations` |
| `translation-stats` | GET | `/api/v1/translations/stats` |
| `bulk-approve` | POST | `/api/v1/translations/approve` |
| `game-versions` | GET | `/api/v1/game-versions` |
| `register` | POST | `/api/v1/game-versions` |
| `glossary` | GET | `/api/v1/glossary` |
| `catalog-entries` | GET | `/api/v1/catalog-entries` |
| `catalog-categories` | GET | `/api/v1/catalog-entries/categories` |
| `catalog-import` | POST | `/api/v1/catalog-entries/import` |
| `contribution-data-export` | GET | `/api/v1/translators/me/data-export` |

Rels on resources and collections:

| rel | Method | Target | Appears when |
|---|---|---|---|
| `self` | GET | the resource / list page | always |
| `upsert` | PUT | `/api/v1/translations/{id}/translated-text` | caller is `Translator`/`Admin`, translation not soft-removed and with something to translate (#1421) (the save names its row, so it is not in the service document; #1588) |
| `approve` | POST | `/api/v1/translations/{id}/approve` | on a proposal (in the detail, in the list and in the history): caller is `Admin` **and** the proposal is the waiting one, an approved one that is not live (a restore, #50), or the live one on a NeedsReview row; the row is not removed (spec 0014). It also appears when the text's placeholder count is wrong, and the approve then answers 400 (#1524) |
| `history` | GET | `/api/v1/translations/{id}/history` | on every translation, a soft-removed one and one with nothing to translate too; caller is `Translator`/`Admin` (#50) |
| `same-source-text` | GET | `/api/v1/translations/{id}/same-source-text` | caller is `Translator`/`Admin`, translation not soft-removed (#1347) and with something to translate (#1421) |
| `fill-identical` | POST | `/api/v1/translations/{id}/fill-identical` | on the `same-source-text` answer: the caller passes the endpoint's policy **and** at least one other live row with no approved translation and with something to translate (#1421) has the same text and args (#1587, #1648, ADR-0040 amendment) |
| `bulk-approve` | POST | `/api/v1/translations/approve` | on the translations collection and on a catalog entry, caller is `Admin` |
| `reject` | POST | `/api/v1/translations/{id}/reject` | on the waiting proposal (in the detail, in the list and in the history): caller is `Admin` and did not write the text; the row is not removed (#1345) |
| `bulk-reject` | POST | `/api/v1/translations/reject` | on the translations collection and on a catalog entry, caller is `Admin` (#1345) |
| `catalog-entry` | GET | `/api/v1/catalog-entries/{kind}/{did}` | on each membership of a translation (spec 0008) |
| `register` | POST | `/api/v1/game-versions` | on the game-versions collection, caller is `Admin` |
| `renumber` | PUT | `/api/v1/game-versions/{id}/version` | caller is `Admin`, on a version of any status (#722) |
| `delete` | DELETE | `/api/v1/game-versions/{id}` | caller is `Admin` **and** the version is not `Processed` (#624) |
| `import` | POST | `/api/v1/game-versions/{id}/import` | caller is `Admin` **and** the version is not `Superseded` |
| `import` | POST | `/api/v1/glossary/import` | on the glossary, caller is `Admin` |
| `create` | POST | `/api/v1/glossary` | on the glossary, caller is `Reviewer`/`Admin` |
| `update` / `delete` | PUT / DELETE | `/api/v1/glossary/{id}` | on a glossary entry, caller is `Reviewer`/`Admin` |
| `history` | GET | `/api/v1/glossary/changes` | on the glossary, and on an entry with its `entryId`: every caller who may read them |
| `previous-page` / `next-page` | GET | the list page | that neighbouring page exists |
| `first-page` / `last-page` | GET | the list page | the target page exists **and is not the current one** (#545); both stay on an out-of-range page, so the caller can get back, and on a translations answer to `after`, which is on no numbered page (ADR-0077) |

### 10.2 `auth-api` rels (`AuthSystem.Contracts/Hateoas/Rels.cs`)

Discovery: `self`, `register` and `forgot-password` for an anonymous caller, `export-account-data` for
a logged-in one, and `accounts` (GET `auth/admin/accounts`) for the admin alone, because the link
factory replays the endpoint's policy. Account list (#1488): `self`, `previous-page`, `next-page`; on
each account `grant-reviewer` (PUT) while it holds `Translator`, not `Admin`, not `Reviewer`, with no
deletion scheduled, and `remove-reviewer` (DELETE) while it holds `Reviewer`. Account
representation: `self`, `download-account-data`, `change-password`, `change-email`, `delete-account`,
and `resend-email-confirmation` while the e-mail is unconfirmed.
`download-account-data` (POST `auth/account/data-export`) is the password-gated GDPR export and is not
in discovery (ADR-0052). While a deletion is scheduled the account representation emits only `self`,
`cancel-deletion` (POST `auth/account/cancel-deletion`) and `download-account-data`: every other action
is a dead end on a locked account, and a copy of your own data stays a right.

---

## 11. Quick conventions checklist

- **Base paths**: `tms-api` domain under `/api/v1`; `auth-api` under `connect/*` + `auth/*`.
- **Auth**: bearer token on every `tms-api` call except `GET /`, `GET /translation-files/{lang}`,
  `GET /progress`, and health.
- **Roles**: `Translator` reads and upserts; `Admin` also approves (single and bulk), imports, and
  registers and deletes versions.
- **IDs**: bare GUID strings (GUID v7). **Enums**: strings.
- **Errors**: RFC 7807 `ProblemDetails` on `tms-api` and `auth/*`; branch on the `errorCode`
  extension, not `detail`. A `connect/*` refusal uses the OAuth `error` / `error_description` shape
  instead (§7.1).
- **Links**: opt in with the vendor `Accept`; they follow the caller's rights and the resource state —
  drive the UI off rels.
- **Pagination**: `pageSize` clamped to 1–100; fixed default order + optional multi-field
  `?sort=key:asc,key2:desc` (§6).
- **Distribution**: respect `ETag` / `If-None-Match` on the translation-file download; the ETag is
  also the SHA-256 integrity hash of the body.

---

## 12. Where to read more

- [DOMAIN.md](DOMAIN.md) — the aggregates, value objects, state machine and CQRS split behind these endpoints.
- [INVARIANTS.md](INVARIANTS.md) — every enforced rule, tagged 🟢 Domain / 🔵 Application, with its file.
- [auth-tutorial.md](auth-tutorial.md) — the sign-in setup end to end (JWT, OAuth2/OIDC, OpenIddict, JwtBearer, lazy provisioning).
- `docs/specs/0001-game-update-lifecycle-and-translation-invalidation.md` — the update-lifecycle domain spec.
- `docs/specs/0002-hateoas-hypermedia-on-tms-endpoints.md` — the HATEOAS content-negotiation contract.
- `docs/adr/` — 0001 (no mediator), 0002 (TMS pivot), 0003 (version canonical form), 0004 (translator
  + lazy provisioning), 0007 (read projections are not aggregates), 0021 (background artifact rebuild),
  0040 (authorization-aware links, anonymous root), 0041 (no API gateway), 0067 (who checks what).
