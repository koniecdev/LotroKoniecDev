# Spec 0005: Game versions management UI (Frontend) + guarded delete

- **Status:** Implemented (2026-06-28, #216 — `/game-versions` page: list/register/delete + guarded API DELETE)
- **Date:** 2026-06-28
- **Author:** koniecdev
- **Ticket:** #209 (FE — CRUD UI for managing GameVersion)
- **Related:** Spec 0001 (game-update lifecycle), ADR-0003 (LotroNotationVersion canonical form),
  #107/M2-19 (GameVersion endpoints), #158/M3-12 (HATEOAS-driven affordances), `Components/Pages/ImportExport/` (sibling slice)

> **Amendment 2026-08-08 (#624 / UR-23) — the delete guard is `not Processed`, not `Unprocessed`.**
> Every "only `Unprocessed` may be deleted" statement below now reads "everything except
> `Processed`". A `Superseded` row was registered and then skipped — `MarkSuperseded` refuses a
> processed version, so no import ever landed against it and nothing references it — and refusing to
> delete it burned its version number forever (it could not be deleted, imported into, or registered
> again). The error is now `GameVersionEntity.ProcessedCannotBeDeleted`. The register duplicate check
> and the cross-aggregate reference check are unchanged.

> **Amendment 2026-12-26 (#722 / UR-30, ADR-0089): a version moves forward, and a wrong number can be
> corrected.**
>
> - The list is ordered by version number, the highest first.
> - A register is refused when the number is not higher than every registered one
>   (`GameVersionEntity.NotHigherThanEarlierVersions`, 422).
> - Each row has a "Popraw numer" link for an admin, on every status, when the item carries the `renumber`
>   rel. It opens a form in its own row under the version, at `/game-versions?renumber={id}`: "Nowy numer"
>   with the current number in it, "Zapisz numer" and "Anuluj". Only one row has the form at a time.
> - "Zapisz numer" sends `PUT /api/v1/game-versions/{id}/version`. The new number must be free, higher than
>   the versions registered before this one and lower than the ones registered after it
>   (`GameVersionEntity.NotLowerThanLaterVersions`, 422). The number the version already has is accepted.
> - A success redirects to `/game-versions?renumbered=true`. A refusal keeps the form with the typed number
>   and shows the reason. After any failure the page reads the list again, because a timeout does not say
>   whether the number was saved.
> - A post for a form the fresh list no longer draws shows the list and sends nothing (#1488).

## Business context

After a LOTRO update the admin reacts to detected game versions (spec 0001): a forum watcher
(deferred, #85) creates **unprocessed** `GameVersion` rows, and the admin imports a fresh
`exported.txt` against the relevant version. Today the only place versions surface in the Frontend
is the import/export page's target `<select>` — there is **no dedicated screen** to review every
known version (detected vs processed vs superseded) and **no UI to manually register** a version
when the forum scrape is down (spec 0001's "degenerate fallback", exposed by `POST
/api/v1/game-versions` in #107 but never wired into the UI). A manual register is also error-prone
(a typo'd version string), so the admin needs a way to **remove a mistaken, not-yet-used entry**.
#209 closes that gap.

## Goal

An authenticated translator can review every known game version (newest-first, with detection time
and lifecycle status). An admin can manually register a new version when the forum is unavailable,
and delete a still-unprocessed version they registered by mistake.

## In scope

- New Blazor **Static SSR** page `/game-versions` (`Components/Pages/GameVersions/`): lists
  `GET /api/v1/game-versions` newest-first — version string, detected-at, status badge.
- Admin-only **register-version** form (plain `<form method="post">` SSR idiom), shown only when the
  collection advertises the admin-only `register` rel (#158 affordance pattern), POSTing to
  `POST /api/v1/game-versions` through the typed client.
- Admin-only **delete** affordance per row, shown only when the item advertises a `delete` rel
  (emitted for admins on **Unprocessed** versions), POSTing to a new `DELETE /api/v1/game-versions/{id}`.
- **New backend delete slice** `Features/GameVersions/DeleteGameVersion.cs` with a domain guard:
  delete only when the version is `Unprocessed` **and** referenced by no translation; otherwise a
  `Result` conflict failure. `IGameVersionRepository.Delete` + an
  `ITranslationRepository`/read-side "is any translation bound to this version?" check.
- A `GameVersionsLoader` (thin injectable client seam, mirrors `ImportExportLoader`):
  `ListGameVersionsAsync` + `RegisterGameVersionAsync` + `DeleteGameVersionAsync`.
- `Rels.Delete` + the link factory emitting `delete` (item-level, admin + Unprocessed).
- Sidebar nav entry, DI registration, handler/endpoint integration tests + bUnit render tests + loader tests.

## Out of scope

- **Manual status edit** (mark Processed/Superseded) — status is lifecycle-driven by import/approve
  (spec 0001), not manually editable; the version string is the aggregate's identity. Exposing
  manual status edits would contradict the lifecycle model. *(Amendment 2026-12-26, #722: the identity is
  `GameVersionId`. The version string is a unique label, and an admin can correct it.)*
- **Deleting a Processed/Superseded or referenced version** — domain-unsafe: a `GameVersion` is
  referenced by translations (`IntroducedInVersion`, `LastSourceChangeInVersion`, `RemovedInVersion`).
  The guard refuses it.
- **Triggering a forum scrape** — no public trigger endpoint in MVP (spec 0001 §contract); the
  watcher runs server-side. The FE only displays its output plus the manual fallback.

## Business rules & edge cases

- The list is open to any translator; the register form / delete buttons show **only** when the
  resource advertises the admin-only `register` / `delete` rel — never a locally recomputed role (#158).
- Duplicate version (normalized per ADR-0003: `48` ≡ `48.0` ≡ `48.0.0`) → the API returns a
  conflict; surface the `ProblemDetails` and keep the list intact.
- **Delete guard (server-side, authoritative):** load the version → not found ⇒ 404; status is
  `Processed` ⇒ conflict (`ProcessedCannotBeDeleted`); any translation references it ⇒ conflict
  (`CannotDeleteReferencedVersion`); else remove + save ⇒ 204. Under the lifecycle neither an
  Unprocessed nor a Superseded version has ever been imported against, so the referenced check is
  defense-in-depth (it should not normally trigger).
- The `delete` rel is emitted per item for admins **when `Status != Processed`** (cheap, status is on
  the response); the referenced check stays server-side.
- Empty list → friendly empty state; the register form (when admin) still shows so the first version
  can be added.
- Failed list fetch → surface the error; the register form / delete buttons cannot show (rels can't
  be read), mirroring import/export.
- After a successful register or delete, **refresh the list** so it reflects the new state.
  *(Amendment 2026-11-13, #549: a delete asks first. "Usuń" is a link that opens a question naming
  the version ("Na pewno usunąć wersję 48.0?"), with "Tak, usuń" and "Anuluj"; only "Tak, usuń" posts
  the delete. The question gets its own row under the version, and "Usuń" stays in its place,
  inactive, so a double click on it cannot reach "Tak, usuń". A successful delete redirects to `/game-versions?deleted=true`, and that GET is the
  refresh, so a reload cannot send the delete again. The register on the same page still answers in
  place, without a redirect, on purpose: it is outside #549.)*
- Version input is trimmed; the field carries the same `maxlength` as
  `LotroNotationVersion.VersionMaxLength` (11). Real format validation is server-side (ADR-0003 grammar
  plus the three-segment cap of its 2026-08-28 amendment).

## Contract

- **Page route:** `GET /game-versions` (`[Authorize]`), Static SSR.
- **List:** `GameVersionsLoader.ListGameVersionsAsync` → `GET /api/v1/game-versions` →
  `CollectionResponse<GameVersionResponse>` (keep `Links`).
- **Register:** `GameVersionsLoader.RegisterGameVersionAsync(string version)` →
  `POST /api/v1/game-versions` body `RegisterGameVersionRequest(string Version)` →
  `GameVersionResponse` (201) or `ProblemDetails` (400 / 409-conflict / 422).
- **Delete:** `GameVersionsLoader.DeleteGameVersionAsync(GameVersionId id)` →
  `DELETE /api/v1/game-versions/{id}` (admin) → 204, or `ProblemDetails`
  (404 not found / 409 conflict when Processed/Superseded/referenced).
- **Errors:** new `DomainErrors.GameVersionEntity.OnlyUnprocessedCanBeDeleted` (covers Processed
  **and** Superseded) and `CannotDeleteReferencedVersion` (both `TypeOfError.DataConflict` → 422).
  *(Amendment 2026-08-08, #624/UR-23: the status guard was too wide. `MarkSuperseded` refuses a
  processed version, so a superseded row is one that was registered and then skipped — never
  imported against, referenced by nothing — and blocking its deletion sealed its version number
  forever. Only `Processed` is blocked now, and the error is
  `GameVersionEntity.ProcessedCannotBeDeleted`. The duplicate check on register and the
  cross-aggregate reference check are unchanged.)*
- **Files touched:** new `Features/GameVersions/DeleteGameVersion.cs`, repository `Delete` +
  referenced-check, `Rels.Delete`, the GameVersion link factory; new
  `Components/Pages/GameVersions/{GameVersions.razor, GameVersionsLoader.cs}`; nav link in
  `Components/Layout/NavMenu.razor`; DI in API + `DependencyInjection.cs`; tests on both sides.

## Acceptance criteria

- [ ] `/game-versions` lists versions **newest-first** with version, detected-at, and a status badge.
- [ ] A non-admin translator sees the list but **no register form and no delete buttons**.
- [ ] An admin sees the register form; submitting a valid version POSTs and the new row appears.
- [ ] An admin sees a delete button on every row except **Processed** ones; deleting removes the row.
      *(Amendment 2026-11-13, #549: the button opens a question that names the version, only "Tak, usuń"
      deletes, "Anuluj" deletes nothing, and a successful delete redirects to the list with its
      confirmation; see the business rule on refreshing the list.)*
- [ ] `DELETE` on a Processed version ⇒ conflict; on an unknown id ⇒ 404; on a referenced version ⇒
      conflict — each surfaced as `ProblemDetails`, list preserved.
- [ ] A duplicate/invalid register surfaces the API `ProblemDetails` without losing the list.
- [ ] An empty list shows the empty state; a failed fetch surfaces the error.
- [ ] The sidebar shows a "Wersje gry" link.
- [ ] Tests: `DeleteGameVersion` handler unit tests (guard matrix) + endpoint integration test (real
      PostgreSQL); `GameVersionsLoader` tests; bUnit render tests (list, admin gating, register, delete, errors).

## Open questions

Resolved with the user (2026-06-28):

1. **Scope** → List + manual Register **+ guarded Delete** of a still-`Unprocessed`, unreferenced
   version (option B). Manual status edit (full CRUD) is rejected — contradicts the lifecycle.
2. **Visibility** → dedicated `/game-versions` page visible to **all translators** (read-only list);
   register **and** delete are admin-only, gated by the `register` / `delete` HATEOAS rels.
3. **Delete guard** → "delete only when `Unprocessed` **and** unreferenced by any translation",
   enforced server-side; the `delete` rel is emitted item-level for admins on Unprocessed versions.

## Assumptions

- Forum-watch auto-detection (#85) stays deferred; versions appear via that future watcher plus the
  manual register. This work does not depend on the watcher existing.
- Polish UI copy, consistent with the existing pages.
