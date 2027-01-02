# ADR-0047: Stale Polish never lands over changed English — the patcher checks the row's source per row, at write time

**Status:** Accepted (amended 2026-12-19: #1728 adds the older approved texts of a row as a fourth
source, and the API rebuilds the stored file at every start; amended 2027-01-02: #1901, the import
counts every older approved text of a row as ours, with no time limit; amended 2027-01-02: #1857, the
import refuses a file with a damaged last column; see the amendments at the end)
**Date:** 2026-08-17
**Decision-makers:** Solo maintainer
**Related:** Patcher (`Features/Patching/PatchingService`, `Parsers/*`, `Infrastructure/Storage/TranslationFileCache`), TMS distribution (`Parsing/TranslationFileSerializer`, `Features/TranslationFiles/PrecomputedTranslationFileProjector`), `TranslationSystem.Domain` `SourceHash`, `docs/specs/0001-game-update-lifecycle-and-translation-invalidation.md` (§"Invalidation & fallback-to-English" — amended), `docs/specs/0012-update-resilience.md` (Tier 0 + Tier 1 — amended), ADR-0045 (one Consequences bullet superseded, the verdict demoted), ADR-0039/0042/0043 (the `||` contract), tickets #659 (UR-27, the implementation), #563 (UR-20, `SourceHash`), #565 (UR-10), #566 (UR-11), #660 (UR-28)

## Context

The owner stated the rule on 2026-08-17, after an adversarial review of the Tier-1 orchestrator
ticket (#566), as an **invariant of the system**:

> If SSG changed a row's English in game version N+1 and the newest approved translation in the
> TMS is still the one for version N, the player sees English. Whatever path writes the DAT.

The reason is not cosmetic: a quest text that says the old thing lies to the player about what to
do in the game. English is a degraded session; stale Polish is a broken one.

Spec 0001 already codifies the rule as "physics" (§"Invalidation & fallback-to-English"): the
launcher chunk-patches fresh English into the player's DAT, and the TMS excludes invalidated rows
from the translation file, so `patch` never re-applies stale Polish. That mechanism is correct
**after** the new export has been imported. Between the SSG update and that import — hours to days,
the exact window in which players update and launch — nothing on the client side stops a patch from
writing the pre-update artifact over the post-update DAT. Code facts that pin the hole:

- The patcher writes unconditionally: `PatchingService.ApplyTranslations` loads the SubFile,
  `TryGetFragment`, then `fragment.Pieces = [.. pieces]` (`PatchingService.cs:157-160`). It never
  looks at what the fragment holds. Nothing in the `||` row tells it what English the translation
  was made against.
- Three paths patch inside the window. (1) The routine `launch` re-patches whenever the artifact
  hash changed (`SimplifiedGameLaunchingStrategy.cs:56-63`, `:85-99`) — one unrelated approve rebuilds
  the artifact and re-injects every pre-update row; ADR-0045 Consequences recorded this as
  "Accepted for now — revisit if a real update day shows it hurting". (2) The Tier-0 sentinel is
  gated on the server's staleness verdict, but the verdict reads "current" until an admin registers
  the new version (ADR-0045 §Context, the "window that matters most" paragraph) — the sentinel repairs
  with pre-update Polish there. (3) The Tier-1 orchestrator (#566) patches **after** the launcher's
  apply burst, on update day, by construction — with the artifact it synced at launch, which is the
  pre-update one.
- The echo-guard (#563, spec 0012) makes that window *silent* on the TMS side: an export taken
  after such a write carries our Polish for the row, the import hash-matches it as an echo of our
  own patch and treats it as Unchanged, so the row stays Approved and the artifact keeps shipping
  the stale translation. Before the echo-guard the same export at least invalidated the row
  (wrongly, with a poisoned source — the #564 class) and the artifact dropped it. The echo-guard is
  right — mass false invalidation was the larger defect — but it moves the only remaining defence
  to the write itself, which is this ADR. Until #659 lands, the manual ceremony after an SSG
  update is therefore **export and import first, patch afterwards** (a hash-changing `launch` or a
  manual `patch` between the update and the export is what writes the stale row).
- The verdict cannot close the hole, structurally: it depends on the TMS *knowing* about the new
  version (manual registration or the #85 watcher), and the client is forbidden from finding out
  itself (ADR-0045 §1: no lotro.com read; `vnum-observations.md`: the DAT carries no content version).
- The information needed to decide per row exists on both sides. The TMS computes `SourceHash` —
  a framed SHA-256 over the source triple `(Text, ArgsOrder, ArgsId)`, 128 bits kept — as the
  import diff's equality unit (`TranslationSystem.Domain/.../Services/SourceHash.cs`, #563 / spec
  0006). The patcher composes the very same triple when it exports: `text =
  string.Join(DatFileConstants.PieceSeparator, fragment.Pieces)`, args = identity `1-2-…-n` when
  `fragment.HasArguments`, else `null` (`ExportTextsQueryHandler.cs:76-90` writes the literal `NULL`
  to the file; `SourceHash.Compute` takes the persisted form, `null` — the digest is over the
  value-object form on both sides, never the wire literal). A loaded fragment
  therefore yields the digest of the English it currently holds, in milliseconds, offline.
- Once the patcher has written a row, the fragment holds Polish, not the English the digest
  describes. Re-patching an already-Polish row (a newer translation for the same English, or a
  no-op re-run) must stay possible, so "current text == expected English" alone is not enough:
  the patcher also needs to recognise **its own** earlier write.
- The `||` file is the inter-context contract (CLAUDE.md, ADR-0039/0042/0043): a column added to
  it needs golden fixtures on both sides in the same change. There are no real users yet, so the
  format change itself is free; the discipline is not.

## Decision

### 1. The invariant is enforced per row, at write time, in the patcher — nowhere else

Version bookkeeping (verdicts, registrations, watchers) tells the client that *something* may
have changed; only the row itself can tell whether *this* row did. The patcher becomes the single
point of enforcement: before it writes a fragment it checks what the fragment holds, and it writes
only when that content is one it is allowed to overwrite. Every path — `patch`, `launch`, the
sentinel, the orchestrator's branches A/B and its convergent loop — goes through the same
`PatchingService` and is covered by construction. No path is trusted to "know it is safe".

### 2. The artifact carries the source digest per row

The translation-file grammar gains a trailing seventh column, `source_digest`: the first 8 bytes
of the framed SHA-256 the TMS already computes as `SourceHash`, as 16 lowercase hex characters.

```
file_id||gossip_id||translated_text||args_order||args_id||approved||source_digest
620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||3f9a1c0e7b2d4a55
```

The projector computes it from the row's stored `TranslationSource` at generation time — an
Approved row's stored source *is* the English it was approved against, because a source change
invalidates the row (spec 0001) and approval clears the invalidation. Nothing new is persisted; the
digest that "is never persisted" for the diff becomes a wire value here, so its framing turns into a
cross-context contract and is pinned by a parity fixture (§6). The 16 hex characters are the first eight **bytes** of the digest in digest order
(`Convert.ToHexString(digest[..8])`, lower-cased) — not the `High` `ulong`'s `x16` rendering, which
is a different byte order; the parity fixture (§6) pins this. 64 bits is deliberate: the check
asks "is the current text the one specific English this row was translated from", so a collision
needs the changed English to hash to the old value — 2⁻⁶⁴ per changed row — while the full 128 bits
would add ~30% to an artifact that every approve re-ships.

**Both files carry the column.** `export` writes, per row, the digest of the very triple it just
exported (its own English + identity args) — so a translator who edits `exported.txt` by hand still
ends up with a patchable file, and the TMS import, when the column is present, recomputes
`SourceHash` over the parsed triple and rejects the row on mismatch (ADR-0042 per-row rejection):
a runtime parity check that fails loudly at import instead of as 800k `source moved` on players'
boxes. Six-column input stays readable on both ends (older exports, hand-made files, the existing
fixtures) — the last field tells them apart without ambiguity: `approved` is `0`/`1`, a digest is
16 hex characters, nothing else can occupy that slot. So both carvers keep their shape (ADR-0042:
forward two, backward *n*) with *n* sniffed from the last field (3 or 4), and the digest, being hex,
can never hold a `|`. What differs is what a *missing* digest means: on the import side it is merely
"no parity check for this row"; on the patch side it is "not patchable" (§3). *(Changed by #1857: on
import a missing digest is fine only when no row of the file has one. See the amendment at the end.)*

### 3. The write rule

Before `fragment.Pieces = …`, the patcher computes the digest of the fragment's export-form triple
exactly as `export` would compose it, and writes iff:

- it equals the row's `source_digest` — the fragment holds the English this translation was made
  for (pristine, or collaterally reverted by the launcher — the case Tier 0/1 exist to repair); or
- it equals the ledger's entry for `(FileId, GossipId)` (§4) — the fragment holds what this
  patcher last wrote there, so a newer translation for the same English goes through; or
- it equals the digest of **this row's own translation** in export form (the Polish text with
  identity args taken from the fragment's `ArgRefs.Count`, exactly the function §4 applies after a
  write — never from the row's own `args_order`, which may be `NULL` on a hand-made row) — the
  fragment already holds exactly what the row would write. The write is a no-op and always safe (only our own patch puts that
  text there, unless a later English is exactly that Polish; see the 2026-12-19 amendment), and it
  (re)seeds the ledger entry. This clause is what makes a DAT patched
  before the ledger existed bootstrap by itself for every row on its current translation; a row
  holding an *older* Polish still needs the ledger (§4).

Anything else means the English moved under us: the row is **skipped and reported** as
`source moved`, alongside the existing per-row warnings (ADR-0042 style), and counted in
`PatchSummaryResponse`. Skipping writes nothing — "fallback to English requires no write of
English into the Polish field" (spec 0001) still holds; the launcher already put the English there.

A row **without** `source_digest` (a six-column translation file — hand-made, or an artifact from
before this ADR) is not patchable: **skipped by the guard with a `no source digest` warning**, never
written unguarded — and never rejected by the parser. The distinction is load-bearing: a parser
rejection of every line is `NoTranslationsEveryLineRejected`, which the launch path turns into
`RepatchFailed` and refuses to launch, and it would also break the ~30 existing parser tests that
assert six-column lines parse (patcher house rule: assertions untouched). A wholly digest-less
artifact therefore patches nothing, reports it, and lets the game start; the CLI's cached
`polish.txt` re-downloads by itself once the server regenerates with the column (ETag).

### 4. A local ledger remembers what the patcher wrote

A sidecar next to the translation file, `<file>.ledger` — the `.etag`/`.endpoint` pattern of
`TranslationFileCache` — holds `file_id||gossip_id||digest` for every row written, where `digest`
is the export-form digest of the fragment **after** the write (its Polish text with identity args —
the same function as §3, applied to what the patcher just put there). It is **upserted, never rebuilt**: a
successful write of a row upserts that row's entry; entries for rows *absent* from the current
artifact (a row edited back to Draft, a soft-removed row) or skipped in this run are **kept**. A
stale entry over-admits only when a later English is exactly the Polish it names (the accepted case
of the 2026-12-19 amendment); otherwise its text sits on the fragment only if we put it there —
whereas dropping one strands a fragment holding our older Polish: edit an Approved row (Draft, out of the
artifact), let every player's next `launch` re-patch, re-approve it as P2, and a rebuilt ledger no
longer knows P1, so P2 matches nothing and the row is `source moved` on every box until SSG replaces
its SubFile. Rows whose `PutSubfileData` failed are not upserted (the DAT does not hold them). The
file is written once after the loop, atomically (temp file + rename).

A missing or unreadable ledger is treated as empty. The consequence is bounded and safe in the
invariant's direction: rows currently holding an *older* Polish are then unknown text and get
skipped with warnings until an update reverts their SubFile or the DAT is restored pristine
(the E2 restore path); rows holding the *current* translation still pass (§3, third bullet — the
no-op clause re-seeds the ledger); rows holding English still pass. Losing the ledger
can never *cause* masking, only under-patching. Nor can the mechanism *remove* a mask written before
this ADR (our Polish over new English by an unguarded patch): no clause admits a write and it never
writes English, so such a row stays stale until SSG replaces its SubFile — a legacy state, bounded
to boxes patched before #659 (today: the maintainer's). Failing toward English is the correct side.

### 5. The staleness verdict stops gating repair; the routine path needs no gate

With §1–4 in place the ADR-0045 verdict is no longer load-bearing for correctness. The Tier-0
sentinel repairs from the local artifact regardless of the verdict and regardless of connectivity —
offline repair of a collateral revert becomes safe, which the verdict design had to forbid. The
Tier-1 orchestrator's post-apply patch is safe for the same reason. The verdict and the artifact's
GameVersion metadata (#562) stay: they feed the preflight/update-check channel and the M4 UI ("your
translation file is for 49.1; the game may be newer"), they just no longer decide whether a row may
be written. Superseded in ADR-0045: the Consequences bullet that accepted routine-path masking "for now"; in
**§3** the Tier-0 rule ("force-patch only when the server says the artifact is current" and "unknown
means do not repair" *as a repair gate* — they survive only as preflight/UI semantics); and in **§4**
the sentence making #85 a dependency of #565 that "ships before the sentinel reaches players" — #85
keeps its value for the update-check channel and for the TMS learning versions early, it no longer
gates client repair. ADR-0045 §1, §2 and §5–9 stand unchanged.

### 6. Digest parity is a test, not a convention

The two contexts share the file, not code (CLAUDE.md): the patcher gets its own digest
implementation over its own triple composition. A golden fixture — a handful of triples (with and
without args, with placeholders, with the ADR-0039 escape characters in the text) and their
expected 16-hex digests — is pinned by a unit test in **both** `LotroKoniecDev.Tests.Unit` and
`TranslationSystem.Domain.Tests.Unit`, next to the `||` round-trip fixtures. The framing (marker +
UTF-16 length + UTF-16 bytes per field, `null` ≠ empty) is documented on both types. Drift fails a
build, not an update day.

## Consequences

### Positive

- The invariant holds by construction on every write path, including the two that were built to
  patch on update day (Tier 0 repair, Tier 1 orchestrator) — no path can mask, whether or not the
  TMS has learned about the new version yet.
- Correctness no longer depends on the freshness of a version registration, on the #85 watcher's
  liveness, or on being online. The "no Polish at all" window that gating everything on the verdict
  would have opened (ADR-0045 Consequences) does not open.
- The check is local and cheap: one SHA-256 over ~100 bytes per row on data already in memory —
  noise against the 14.7 s full-corpus patch (E3).
- The orchestrator's convergent loop is safe to re-run after every apply burst, and the Tier-0
  repair (E5 iteration snapshot, #565) can write the whole wiped set blindly, because admission is
  decided per row at write time — detection and admission stay separate layers.
- The bootstrap on an already-patched DAT is automatic for rows on the current translation (§4).

### Negative / Accepted Trade-offs

- A `||` format change on **both** files: both parsers (accepting six and seven columns), both
  serializers, both golden fixture sets, plus a new parity fixture — one ticket (#659), landed
  together. `translations/polish.txt`, `example_polish.txt` and the E2E artifacts get real digests
  (the `export` header keeps saying "translate this file", and now that still works).
- Every artifact grows by 18 bytes per row (`||` + 16 hex).
- A lost ledger under-patches rows that hold an older Polish that the server's history of approved
  texts does not list (2026-12-19 amendment) until an SSG update touches their SubFile or the DAT is
  restored; a crash mid-patch leaves the rows written after the last ledger
  swap in the same state on the next run. Both fail toward English, never toward masking. Accepted.
- Six-column translation files stop patching (they still parse and still launch). There is no
  `--unguarded` switch, deliberately — the invariant has no operator override.
- **The other direction is silent: a pre-ADR CLI reading a seven-column artifact patches nothing.**
  Its carver takes three separators from the end, so the digest lands in `approved`, the value is not
  `1`, and every row is skipped as unapproved — without a warning, because an unapproved row has
  always been skipped silently. Acceptable only because there are no real users yet and the CLI is
  run from source by the maintainer; once a CLI is distributed, the artifact's format change needs a
  version signal the client can act on (the discovery document, not a guess).
- **Poisoning can recur, and the guard fossilises it.** *Since #1901 (amendment of 2027-01-02) the
  echo-guard also recognises every older approved text of the row, so only the limits listed there are
  left. Until then it knew only the current one:* a row edited between the admin's last patch and their
  export came back as the older Polish, was filed as a source change and re-poisoned the source. A
  poisoned row that is approved again ships `source_digest = digest(Polish)`, so a pristine or
  collaterally-reverted fragment (English) never matches — that row is lost for Tier-0 repair on
  every such box, with a false `source moved` diagnosis, until repaired the #564 way. The ceremony
  "re-patch with the current artifact immediately before every export" now helps only with the first
  two limits of that amendment. The eight rows of #564 were not poisoned this way: the first import came
  from a game that already held our Polish, and this database had no Polish for them yet.
- **Deploy ordering.** The stored artifact is regenerated only on the next approve/import signal
  (`TranslationFileRebuildWorker`), so without a one-time regeneration every upgraded CLI would sit
  on a six-column artifact — patching nothing — until someone approves something. #659 ships the
  regeneration with the deploy (Implementation Notes). Since the 2026-12-19 amendment every API
  start schedules a rebuild of each stored file, not only one that predates the column.
- The English text is still not present on the wire, so a translator-facing "the source changed"
  diagnosis on the client is impossible; that stays the TMS's job (spec 0001's
  `PreviousSourceText`).

## Alternatives Considered

### A. Gate every patch path on the ADR-0045 verdict

Closes the routine-path hole ADR-0045 accepted, but not the window before the new version is
registered — the verdict reads "current" there — and it depends on the watcher's liveness (its own
listed failure mode). It also widens the "no Polish at all" window: a stale verdict blocks the
collateral repair too. Rejected. It enforces the invariant only when the server already knows,
which is exactly when it is least needed.

### B. Detect the update on the client and refuse to patch until the TMS catches up

The orchestrator sees the apply burst and the sentinel sees reverts, so update *day* is
detectable; the routine launch the day after is not, and the client is forbidden from reading the
forum (ADR-0045 §1) and cannot read a content version from the DAT. Rejected. Partial coverage of an
invariant is no coverage.

### C. Ship the source English in the artifact and compare text

Same decision as taken, with the comparison in clear text. Doubles the artifact (the source
corpus is ~83 MB exported) for no gain: equality of a digest is equality of the text. Rejected in
favour of the digest.

### D. Keep the ledger inside the TMS (per-client history) instead of a local sidecar

Turns an offline, per-machine fact ("what did *this* patcher write into *this* DAT") into server
state keyed by a client identity the system does not have and does not want (no accounts on the
player side). Rejected.

### E. Skip the ledger — compare against the source digest (and the row's own translation) only

The no-op clause (§3, third bullet) covers the re-run, but an updated translation for unchanged
English could still never land: the fragment holds the older Polish, which matches neither the
English digest nor the new translation. Only a record of what *we* wrote admits that write.
Rejected.

### F. Keep the ledger inside the DAT (the Russians' NinjaMark pattern)

A marker SubFile would travel with the DAT through restores and reinstalls, which the sidecar does
not (a `-d` DAT swap or a reinstall leaves a ledger describing another file — safe direction,
under-patching only). But it is a write into the game's archive on every patch, it is wiped by the
very chunk replacements it would need to survive, and it puts our bookkeeping where SSG's launcher
can and does rewrite. Rejected; the sidecar is keyed to the translation file next to it, and the
"ledger describes another DAT" case degrades to warnings, not masking.

## Implementation Notes

- **Contract:** `TranslationLineCarver` (both contexts) — backward search for **three or four**
  trailing separators, decided by sniffing the last field (`0`/`1` ⇒ six columns, 16 lowercase hex ⇒
  seven; anything else stays a per-row rejection as today — *this was not true for either parser before
  #1857; since then it holds for the import, see the amendment at the end*); `Translation` (patcher) and
  `ArtifactRow` (TMS) gain a nullable `SourceDigest`; the patcher `TranslationFileParser` accepts
  both widths and **does not** reject a missing digest — that is the guard's `no source digest`
  skip in `PatchingService` (§3); the TMS `TranslationExportParser` accepts both widths and, when a
  digest is present, verifies it against `SourceHash.Compute` of the parsed triple (mismatch =
  per-row rejection, ADR-0042 style — a wrong-file upload or an implementation drift fails loudly);
  `ParserContractParityTests` gets a seven-column line; golden fixtures + round-trip tests on both
  sides; the format block (in CLAUDE.md then, in `README.md` → "Translation file format" now) shows
  seven columns.
- **Export:** `ExportTextsQueryHandler` writes the digest of the exported triple as the seventh
  column (same function as the guard's — one `SourceDigest` type shared by export and guard, so they
  cannot drift).
- **TMS:** `PrecomputedTranslationFileProjector` computes `SourceHash` from the row's
  `TranslationSource` and passes the 16-hex prefix to `TranslationFileSerializer`. `SourceHash`
  gains the hex-prefix accessor and a doc line saying it is now a wire value.
- **Patcher:** a small `SourceDigest` twin in `LotroKoniecDev.Application` (or Domain) that composes
  the export-form triple from a `Fragment` — shared with `ExportTextsQueryHandler`, so export and
  guard cannot drift; the guard in `PatchingService.ApplyTranslations` between `TryGetFragment` and
  the write; `source moved` / `no source digest` warnings and counters in `PatchSummaryResponse`.
- **Ledger:** `ITranslationLedger` port in `Application/Abstractions`, `TranslationFileCache`-style
  implementation in `Infrastructure/Storage` (`<file>.ledger`, atomic swap); read once before the
  loop, **merged** after it — upsert written rows, keep everything else, never upsert a row whose
  `PutSubfileData` failed (§4).
- **Regeneration on deploy:** the API regenerates the stored artifact once at startup when it
  predates the column (a format stamp in the artifact header comment, or the absence of the column
  in its first data row) — otherwise upgraded CLIs patch nothing until the next approve. Replaced
  by the 2026-12-19 amendment: every start schedules a rebuild of each stored file, and the
  first-row probe is gone.
- **Parity:** one fixture file linked into `tests/LotroKoniecDev.Tests.Unit` and
  `tests/LotroKoniecDev.TranslationSystem.Domain.Tests.Unit`.
- **Docs:** spec 0001 §"Invalidation & fallback-to-English" names the pre-import window and points
  here; spec 0012 Tier 0 (verdict no longer gates repair; offline repair allowed) and Tier 1 (loop
  and branch B patch only through the guard); ADR-0045 Consequences bullet marked superseded;
  CLAUDE.md house rule (the invariant, one line).
- **Poisoned sources first (#564):** a row whose stored source is our Polish (the rows #564
  repairs) gets `source_digest = digest(Polish)`, so a pristine fragment (English) never matches
  and an already-patched one always does — the guard fossilises the poisoning for pristine and
  reverted boxes. #564 is an owner-run data repair (the English lives in the gitignored exports),
  not a code dependency of #659: land it **before the first guarded artifact reaches a player**.
  What can still poison a row after #1901 is in the amendment of 2027-01-02.
- **Warnings are aggregated, not streamed — inside `PatchingService`, not the CLI:** `source moved`
  / `no source digest` can hit thousands of rows in one run (a major that changed 1,644 sources — U49;
  a whole six-column artifact); today `PatchSummaryResponse.Warnings` is a flat list that
  `PatchCommand` prints and `SimplifiedGameLaunchingStrategy` logs one by one, so the count + bounded
  sample must be produced where both paths meet (precedent: the parser's 100-warning cap +
  "…and N more").
  *Note of 2026-12-23 (#1716):* every kind of per-row warning is reported this way now, not only the
  guard's. `PatchWarnings` holds the limit.
- **Tickets:** #659 (UR-27) implements this ADR and blocks #565 and #566; #564 (UR-21) precedes the
  first guarded artifact in production (ordering, not a code dependency); #660 (UR-28 / E6) is the
  separate branch-B quiesce question and is unaffected by this decision.

## References

- Spec 0001 — `docs/specs/0001-game-update-lifecycle-and-translation-invalidation.md`,
  §"Invalidation & fallback-to-English (the physics)"
- Spec 0012 — `docs/specs/0012-update-resilience.md`, Tier 0 / Tier 1 / Q4 (amended 2026-08-17)
- ADR-0045 — the game version reaches clients through our API (verdict; §Consequences bullet
  superseded here)
- ADR-0039 (content escape), ADR-0042 (carving, per-row rejection), ADR-0043 (DAT bounds) — the
  `||` contract this ADR extends
- `docs/knowledge-base/update-49/RESULTS.md` — E1-F1 (launcher writes on every start), E2
  (download leaves the DAT free; apply is a ~1 s burst; the forced-downgrade replay), E3 (14.7 s
  full-corpus patch)
- `docs/knowledge-base/vnum-observations.md` — no content version in the DAT
- Tickets #659, #563, #565, #566, #660; #656 (E5 per-SubFile snapshot — detection of *where* the
  launcher wrote, complementary to this ADR's *whether a row may be written*)

## Amendment 2026-12-19 (#1728): the server names the older approved texts of each row

**Why.** Each copy of the patcher keeps its own ledger (§4), so a game that one copy patched keeps our
older Polish when another copy patches it: the desktop app after the command-line patcher, a CLI in a
new folder, a moved game folder, a deleted ledger. That copy cannot tell the older Polish from changed
English, so it skips the row as `source moved`. The trade-off above was written when the maintainer
was the only user; on 2026-12-13 one player's first „Graj” after installing the app skipped 134 rows,
a corrected button label among them. The owner decided (2026-12-13) that the server fixes it: the
players' file carries the fingerprints of each row's older approved texts, the patcher looks for no
other copy's ledger, and the player does nothing. The proposals table (ADR-0078) already holds every
approved text since 2026-11-29.

**The line (§2).** A row may be followed by one line

```
#older||<file_id>||<gossip_id>||<digest>[||<digest>…]
620756992||1001||Panel Wtyczek||NULL||NULL||1||3f9a1c0e7b2d4a55
#older||620756992||1001||9c02e4d1a7f0b366
```

Each digest is the export-form digest of an older approved Polish text of that row: the same function
as §3 and §4, with identity args counted from the row's own English `args_order`, never from the
file's `args_order` column (#1532 may put a translator's order there). The digests are sorted
ordinally with no duplicates, and the line is written only when the row has at least one. It is not a
translation line: it has no content field, only digits and hex, so the CARVE rule of ADR-0042 (which
protects content) does not apply and the line is cut on `||`. Every released reader skips a line whose
trimmed start is `#` (the patcher's parser since its first commit, and the TMS import), so a released
CLI patches the same rows as before, and the format change needs no version signal (this answers the
"pre-ADR CLI" bullet above for every later in-comment addition). A broken line is ignored whole and
reported as a warning after the row warnings, in its own list with its own cap: it never rejects a
row, never counts as a rejected line and never becomes the reason of `NoTranslationsEveryLineRejected`.

**Which texts.** The row's proposals with outcome Approved, minus the live text and minus a text equal
to the row's English, both compared in the export form the line uses (clauses (c) and (a) already admit
those two). **The cutoff** (owner decision 2026-12-19): a row whose English never changed
(`LastSourceChangeInVersion` empty) keeps all of them; any other row keeps only the texts decided at or
after the `DetectedAt` of that version. So a text written for an older English does not open a fragment
that now holds a newer one, and the case "SSG brings back an older English that equals one of our older
Polish texts" stays closed, except for texts approved inside the register→import window (below).

**The write rule (§3) gets a fourth clause:**

- (d) it equals one of the row's older digests: the fragment holds an older approved Polish text of
  this row, written by our patcher, whatever copy wrote it.

The write is recorded in the ledger like any other. One rule in `PatchingService` covers the CLI, the
desktop app and the Tier-0 repair. **This is not Alternative D.** D was per-client history keyed by a
client identity; this is the server's own approval history, the same for every client, so no client
identity is needed and the ledger stays the local record of what this copy wrote.

**Accepted trade-off: content alone** (owner decision 2026-12-19). A fingerprint recognises our text
by its content, like the ledger (§4) and clause (c) already did for the last text one copy wrote. If
SSG ships a new English that is exactly an older approved Polish of the same row, written for the
current English, and a player patches before we import that update, clause (d) writes today's Polish
over that English. The cutoff keeps this to texts written for the current English. Closing it fully
would need the history of every row's English, which the server does not keep. The wiki page
"Opóźniony import" says so. Since #1901 our import does not end this case either (amendment of
2027-01-02).

**Known limits** (all fail toward `source moved`, never toward masking, except the case above and the
register→import window). They are about the players' file and the patcher. The import has no cutoff, so
the window, a second import into an older version and a repaired row change nothing there:

- Texts replaced before 2026-11-29 are not in the history (8 of the 134 rows of 2026-12-13).
- A text that went into a DAT with a trailing line break before #1476 cleaned it never matches its
  cleaned proposal (`BackfillTranslationProposals`).
- **The register→import window.** `DetectedAt` is the time the version was registered; no import time
  is stored. A text approved between registering the version that last changed a row and the end of
  that import counts as approved after the change. A second import into an older processed version
  (`GameVersion.MarkAsProcessed` allows it, as a repair) widens this, for the rows it changes, back to
  that version's registration, which can be weeks. Backfilled texts carry as their decision time the
  row's last update before 2026-11-29, so a version registered before that day and imported after it
  can count such a text as after the change.
- A poisoned row (above) or one repaired by a later import gets a new `LastSourceChangeInVersion` and
  loses its older digests; it stays `source moved`, as before.
- Waiting texts and a player's own hand-edited texts get no digest.

**Rejected anchors for the cutoff.** The earliest `CreatedAt` of the rows a version added is a real
import time with no migration, but it is a rule nobody wrote down, it gives nothing for an import that
added no rows, and it can land after the change when only a re-import added rows. A
`GameVersion.ProcessedAt`, a per-row time of the last English change, or the English stored on each
proposal would close the window, but each needs a migration and still needs a time anchor for the
proposals decided before it. The owner accepted the window instead.

**Rejected carriers.** An eighth column: a released carver reads the last field as `source_digest` or
`approved`, so released copies would skip or reject every row. A second download under its own rel
(ADR-0041): one more endpoint, rel, cache and client call, and two files that can disagree; the owner
decided that the players' file carries the digests.

**The stored file is rebuilt at every API start** (replaces "Deploy ordering" and "Regeneration on
deploy" above). `TranslationFileFormatUpgradeService` schedules one rebuild per stored language through
the rebuild worker, which retries a failed rebuild; with no stored file it schedules nothing, and only
an unreadable list of stored files at start leaves the file to the next approve or import. The file's
content alone cannot show missing digests (most rows have none), so a first-row probe cannot replace
this, and a header stamp would be a constant every later format change must remember to bump. With the
same data and code the rebuild writes the same bytes and the same ETag (the ETag is the content's
SHA-256), so clients re-download nothing. This keeps the owner decision of 2026-06-11 (wiki
`Import-do-TMS`): the file is still built in advance and never on request, once per process start; the
rebuild never changes which rows or texts the file holds; its bytes change only when the code writes
the same approved rows in a new form (as the format upgrade above already did at start) or when a
rebuild scheduled by an approve or an import was lost at shutdown. Spec 0001's list of rebuild triggers
names it.

**Deploy order.** The desktop app gets clause (d) only in a new desktop release, and a downloaded CLI
only in a copy taken after it. Releasing the app first repairs players sooner: the app re-patches only
when the players' file changes, so if the server goes first, the old app re-patches once with the same
rows and the new app waits for the next change of the file, usually the next approve. **The first
deploy can race CD's smoke leg 5** (`scripts/smoke.sh`: a download, then `If-None-Match` expecting
304): the start-up rebuild lands about two seconds after the start and changes the ETag once. If it
lands between the two requests, the leg sees 200, the smoke goes red and CD rolls the box back. That is
a timing race, not a broken release: run the deploy again. An approve during a smoke can cause the
same race today.

**Docs.** Spec 0023 (the rules), spec 0001 (the guard's sources and the rebuild triggers), spec 0012,
spec 0016, spec 0022, `README.md` → "Translation file format", the `CLAUDE.md` format bullet, and the
wiki pages `Opóźniony-import`, `Import-do-TMS` and `Import-eksportu-z-gry-(exported.txt)`.

## Amendment 2027-01-02 (#1901): the import counts every older approved text of a row as ours

**The gap.** The admin exports from a game that our patch changed, so many "English" texts in the
export are our own Polish. The import recognised only the row's current Polish. When a newer text was
approved after the admin's last patch, the game still held the older one. The import took it for a
change made by SSG, wrote our Polish over the English and sent the row to review, so the row left the
players' file. On 2027-01-02 production had 4,263 rows that an export from such a game would
have broken. No row is known to have broken this way so far.

**The rule.** An incoming text that differs from the stored English, and equals the row's current Polish
or any text of the row that was ever approved, is our own text. The current Polish is the live text, or
the waiting text of a row with nothing live, as before. The row's args count in the comparison. The
English and the status stay, and the row counts as an echo; a removed row is restored. A replaced draft
and a text that waits next to a live one do not count, because neither ever reached a players' file.
There is **no time limit**: the cutoff of the amendment above belongs to the players' file.

**Why the two sides differ.** They fail in opposite directions, so never align them:

| | In the patcher | In the import |
|---|---|---|
| An older text of ours is missed | English stays in the game: safe | our Polish is stored as the English, and the row leaves the players' file |
| A new English is taken for ours | Polish made for another English goes over it | the previous English stays in the database |
| So the list must be | strict (the cutoff) | generous (no cutoff) |

With the cutoff, one false English change (a wrong import) and its repair would take the protection of
every older text away from the row for good, and the same game would break the row again after every
repair. One row is known to be in that state (620757027/103943794, from the list of #564). Four more
would break only if a game that was not updated is exported. No cutoff is also less code: no game
version is read, and the builder of the players' file does not change. This is a decision of #1901, and
the owner was not asked: his decision of 2026-12-19 is about what the server sends to players, and that
stays as it is.

**What it costs.** With the live text a wrong match changes nothing for the player. With an older text
the player sees English although we have Polish, or gets a Polish made for another English.

- **SSG brings back an earlier English** that equals, letter for letter, one of our older approved texts
  of the row, such as a name once left in English. The row keeps the English of the version in between,
  and its status. The patcher skips it as `source moved`, and no import corrects it. It takes two
  changes by SSG that end on exactly that text. Nobody knows how many rows could get there, because the
  database does not keep a row's earlier English.
- **The case accepted on 2026-12-19** (a new English equal to an older approved text written for the
  current English) now outlives our import too. Until now an import from a game without our patch ended
  it; an export taken after the admin had patched already did not. The patcher reports no `source moved`
  there. This follows from the rule above; it is not an owner decision.
- **A row whose real English equals one of its older approved texts** (3 rows on 2027-01-02) cannot be
  repaired by an import if it ever gets a wrong English. The same was already true for a row whose
  current Polish equals its real English (1,405 rows).

**The sign and the way out.** On an export from a game without our patch the tile „W tym echo patcha”
should show 0. Any other number means such a wrong match. The import does not name the row: compare the
uploaded file with the approved texts in the database to find it. A row that lost its Polish in the
first case gets it back when the admin restores the older text and then restores the current one: the
copy of the older text is then decided after the cutoff, so it goes into the players' file. Do it only
when the current Polish fits the English that came back: the database still shows the other one.

**What can still put our Polish in the English:**

- A text replaced before 2026-11-29 is not in the database. The backfill of that day could not tell
  whether a draft had been approved before, so a backfilled text that was later replaced (491 on
  production) counts as a draft, and one of them may have shipped.
- A text that went into a game with a trailing line break before #1476 removed those.
- A text this database never had: a first import from a patched game (the eight rows of #564), or a game
  patched with the file of another environment.
- Waiting texts, once a players' file for reviewers holds them (#1531). Not possible today; that ticket
  has to settle it.
- An older text approved for an English with another number of arguments, in an export from a game that
  was not updated. The args are a part of the comparison, and the row keeps only those of its current
  English.

An export from an updated game without our patch is free of all five.

**How the import reads them.** `TranslationRepository.StreamSourceDigestsAsync` reads the older approved
texts in the same statement as the row and keeps only their hashes, so spec 0006's memory limit holds.
Measured with a full import of 824,000 rows, 65,000 of them translated: the diff pass went from 0.80 s
to 0.93 s (median of ten runs each), with the same peak heap of 238 MB under the 384 MB limit. With all
824,000 rows translated and a quarter of a CPU for the database it went from about 1.7 s to 4.2 s.

**Alternatives.**

- *A signal of the whole file*: count an older text as ours only when the same file also holds a current
  text of ours. A patched game gives thousands of those and a clean one none, so a clean export would
  still correct the rare cases above. Not taken: a matched row would have to wait until the whole table
  was read, the result of one row would depend on the others, and it fails on a small database. A number
  above 0 on the tile after a clean export is the reason to come back to it.
- *Ask for the older texts only for rows that matched nothing*: a second phase in the diff and a second
  count, to save about a tenth of a second.
- *Read all older texts first, as the builder of the players' file does*: two statements to keep
  consistent and more code.
- *The English stored on each proposal*: needs a migration and cannot fill in the past. The owner chose
  on 2026-11-29 to live without it (#1384).
- *The exporter marks the texts the patcher wrote*: only the copy that patched the game knows them, and
  the command-line tool will keep only `export` (#1784).
- *Always export from a game without our patch* (spec 0012, "Pristine-source direction"): it would remove
  the problem, but it is a manual step for every import, and the wiki allows both ways.

## Amendment 2027-01-02 (#1857): the import checks the columns of the whole file

**The gap.** §2 says that nothing else can stand in the last column. That holds only for a line that is
not damaged. A `source_digest` that is not 16 hex characters, for example one that was cut, is read as
`approved` of a six-column line. Every other column then moves by one place, `||NULL` becomes a part of
the English text, and the check of the digest does not run. The import stored such a row with no error.

**Rule 1, for one row.** On import `approved` must be `0` or `1`, in a six-column and in a seven-column
line. Spaces around it are allowed. Any other value refuses the row, so the import refuses the file and
names the line. The import still does not use the value. This is the owner's decision of 2026-12-24 (the
last column) and the wiki page about `exported.txt` (the column as such).

**Rule 2, for the whole file.** When one good row has a digest, every good row must have one. The error
names the first row without it, and the import stops reading there, so it does not count the damaged
lines after that point. Rule 1 cannot see this case: a digest cut down to its first character, when that
is `0` or `1`, and a line cut right before its digest are letter for letter legal six-column rows, because
content may hold `||` (ADR-0042). The owner was not asked about rule 2. It follows from what #1857
promises (a cut export is refused) and from the truncation guard of spec 0001. It refuses no file that the
exporter writes, because the exporter writes the digest on every row.

**The patcher does not change.** Its files may mix both widths: `translations/polish.txt` does, and its
header tells the maintainer to paste the digests row by row. The patcher writes no text from a damaged
row, because such a row is not approved or has no digest. It skips a row with a damaged `approved` without
a warning, which the wiki says it should give. #1992 asks the owner about that.

**What the import still does not see:**

- A cut exactly between two lines. The 20% limit stops it only when more than a fifth of the rows is
  missing. Otherwise the missing rows count as removed until the next good import. The first import into
  an empty database has no such limit.
- A file in which no good row kept its digest, such as a cut file with only one row.
- A changed digit of an id, and a `1` changed to `0`. The digest covers only the text and the args.
- A `#` at the start of a line. It makes the line a comment, so the row counts as removed.

Only a check of the whole file could see all of these. #1996 asks the owner whether they are worth one.

**Alternatives.**

- *A digest on every row, so the import reads no six-column file.* This removes the guess about the width.
  The exporter has written only seven columns since 2026-08-17 (#665). Not taken: #1857 promises that older
  six-column files still work, so a change needs the owner. The import tests and the E2E seeds also write
  six columns. Compared with the two rules it adds only the files in which no good row kept its digest.
- *The width fixed once per file, and every row cut at that width.* It refuses the same files with a
  clearer message, but it changes both copies of the carver.
- *The width read from the `# Format:` line.* It also covers a file with one row, but it makes a comment a
  part of the contract.
- *`args_id` different from `args_order` as the sign of a moved row*, because the exporter always writes
  them equal. It misses every row with one argument, which moves to `1` and `1`. It also refuses legal rows
  such as `1-2||3-4` in the golden fixture.
- *A closing line with the number of rows.* It is the only one that catches a cut between two lines. The
  number alone does not catch a changed character, and it is a new feature (#1996).
- *The check in the carver.* The carver only cuts a line, and the parsers judge the columns, as they do for
  the args. Tests in both copies pin that such a field stays `approved`.
- *The patcher's parser refuses such rows too.* No wrong text reaches the game, so it would only add a
  report. A file in which every line is refused would also stop the game from starting.
