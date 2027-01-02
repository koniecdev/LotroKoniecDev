# ADR-0038: One dispatch pipeline for every transactional e-mail

**Status:** Accepted (amended 2026-10-11 by #1115: §6 — the wake-up moves into an interceptor pair; §2 — the cancel-deletion link follows ADR-0031, not delivery; and 2027-01-02 by #1799: §2 — the e-mail change message also carries a digest of the security stamp; see the in-body notes)
**Date:** 2026-08-04
**Decision-makers:** Solo maintainer
**Related:** AuthSystem messaging, epic #578 (MSG-00), ticket #579 (MSG-01), ADR-0001 (no
mediator), ADR-0035 (signal-driven outbox relay), ADR-0036 (broker-enforced dead-lettering),
ADR-0037 (consumer-side inbox dedup)

## Context

Since #575/#577 the outbox → relay → RabbitMQ → consumer → inbox pipeline exists and is proven
end-to-end, but it carries exactly one message type: `EmailConfirmationRequested`, written only
by `RegisterUser`. Every other transactional e-mail still goes out synchronously, in-request,
straight to SMTP. All of them live in AuthSystem (TMS, Frontend and the patcher send no e-mail).

Code facts that constrain the generalization (verified against HEAD; where epic #578's table
disagrees, these win):

- **Password reset** (`ForgotPassword.Handler` + its SSR twin
  `Pages/Account/ForgotPassword.cshtml.cs` — two call sites, one flow): mints the reset token
  in-request, sends, logs a failure and returns success regardless (anti-enumeration). The send
  only happens for existing accounts, so response time leaks account existence despite the
  dummy-hash equalization.
- **Deletion scheduled** (`DeleteAccount.Handler`): mints the cancel token via
  `GenerateUserTokenAsync` (bound to the security stamp, so it must be minted *after* the stamp
  rotation) and **compensates on send failure** — `TryUnwindScheduleAsync` reverts the schedule
  and the request fails, because a locked account without its emailed cancel link would be
  unrecoverable by the owner.
- **Deletion cancelled** (`CancelAccountDeletion.Handler`): the e-mail is a courtesy notice and
  **carries no token at all** — the forced password-reset token travels in the API response
  (`CancelledDeletion.PasswordResetToken`), not in the e-mail (epic #578's table overstates
  this). Send failure is logged and ignored.
- **Resend confirmation** (`ResendEmailConfirmation.Handler`): deliberately outbox-independent —
  ADR-0035 priced its 6 h orphan tail on exactly this fallback existing.
- The consumer's ack/reject contract is already type-agnostic: poison parking, unusable-id
  parking, the redelivery backoff ladder, the broker delivery limit (ADR-0036) and inbox dedup
  (ADR-0037) never look at the payload type. Only two things are type-specific: `TryDeserialize`
  hard-targets `EmailConfirmationRequested`, and the processor is resolved concretely.
- **No type discriminator travels on the wire today.** `RabbitMqMessagePublisher` stamps
  message id, content type, encoding, persistence and timestamp — not the outbox row's `Type`.
  The consumer can only deserialize blind because one type exists.
- `OutboxMessageRouting` already keeps `Type` (payload contract name) and routing key as
  separate concepts, precisely so a contract rename cannot silently unroute a live queue.
- ADR-0035 §2 made after-commit `OutboxSignal.Notify()` a per-writer convention and set an
  escalation trigger: "if writers multiply (≥3), promote to an interceptor pair via a follow-up
  ADR". This migration takes the outbox from one writing flow to four (five call sites,
  counting the `ForgotPassword` SSR twin) — the trigger fires and must be answered here.
- Owner decisions (2026-08-04, extracted per ticket #579, not invented): resend stays
  synchronous; `DeleteAccount` drops its compensation in favor of pipeline-owned delivery.

## Decision

### 1. One consumer, per-type processors selected by the payload contract name

`EmailConfirmationConsumer` generalizes into the single e-mail dispatch consumer. Each message
type gets an `IEmailMessageProcessor` implementation that owns its payload deserialization,
token minting and send; the consumer selects it from an **explicitly DI-registered** registry —
no mediator, no assembly scanning (ADR-0001: wiring stays a compile-visible inventory). The
publisher starts stamping the outbox row's `Type` into the AMQP `type` basic property; the
consumer selects by that property, never by routing key (the type says what the payload *is*,
the routing key says which bindings *receive* it — `OutboxMessageRouting`'s separation, now
end-to-end). A delivery with a missing or unregistered type is poison: no redelivery can fix it,
so it parks in the DLQ immediately, exactly like an unusable message id. (In-flight messages
published before the `type` stamp existed are a deploy-transition concern, not a steady-state
one — see the promotion precondition in Implementation Notes.)

The ack/reject contract, the redelivery ladder and the delivery limit stay type-agnostic and
unchanged. The inbox wrapper (`EmailConfirmationDeliveryProcessor`) generalizes with the
consumer; the inbox table stays one undiscriminated table (ADR-0037 §5 holds — message ids are
outbox row ids, unique across types). At-least-once delivery is unchanged, so **every new
processor must re-earn idempotency** before it ships, as `EmailConfirmationRequestProcessor`'s
remarks already demand.

### 2. Payloads carry identifiers only; tokens and state are minted at delivery

Every payload contract carries the user id and nothing secret or derivable. Identity tokens
(confirmation, password reset, deletion cancel) are generated inside the processor at send time
— the pattern `EmailConfirmationRequested` set. A live reset token must never persist in an
outbox row, a broker frame, or a DLQ-parked message; minting at delivery also keeps tokens valid
against the *current* security stamp (for the e-mail change link that is not enough, see the #1799
note below) and makes "the countdown starts now" true in every e-mail
no matter how long the message waited. The same rule covers derivable state: the
deletion-scheduled processor recomputes `finalizesAt` from `ApplicationUser.DeletionScheduledAt`
plus `GdprSettings.DeletionGracePeriod` instead of snapshotting it into the payload. The
deletion-cancelled e-mail needs no token at all (see Context) — its payload is the user id alone.

> **Exception (2026-10-11, #947, #1115): the cancel-deletion link follows ADR-0031, not delivery.**
> Its token is still minted at delivery, but its time limit is not "one grace period from now". It
> stops working at `AccountDeletionSchedule.CancellableUntil(DeletionScheduledAt)`, the scheduled
> time plus the grace period, however late the e-mail went out. #947 built that check and amended
> ADR-0031 (see its #947 amendment). "The countdown starts now" holds for every other link.

Minting against the *current* stamp is only safe while nothing rotates the stamp after the
outbox row becomes visible — and the relay is signal-driven, so "after commit" can mean
milliseconds. Hence a hard rule: **a handler that both writes an e-mail outbox row and rotates
the security stamp commits both in one `SaveChangesAsync`** — rotate by assigning a fresh stamp
value before that single save (a separate `UpdateSecurityStampAsync` call is a second save),
never in a later one. Otherwise a fast delivery can mint the emailed token against the doomed
stamp and the request's own rotation kills the link — for `DeleteAccount` that would recreate
the exact "locked account, dead cancel link" state this ADR exists to eliminate.

> **Amendment (2027-01-02, #1799): the e-mail change message also carries a digest of the security
> stamp.** The paragraph above is about a stamp change that kills a link the user needs. The e-mail
> change link has the opposite danger. It goes to an address the requester typed, and any change of the
> security stamp after the request (password change or reset, address change, undo, deletion step) has to
> stop it. A token made at delivery is tied to the stamp *after* that change, so a request that waited in
> the queue, or in the dead-letter queue, got a link that worked again.
>
> So `EmailChangeRequested` holds a SHA-256 digest of the stamp at the request. The processor compares it
> with the present stamp right before it makes the token. When they differ, or the message has no digest,
> it makes no token and sends no link. Both steps read the user that the delivery loaded at its start, and
> never load it again: a change that lands during the delivery passes the check, but the token then carries
> the old stamp, so that link is dead. The digest cannot be worked out at delivery, because the row then
> holds only the present stamp. It is safe to store: the stamp has at least 122 random bits, so nobody can
> guess it from its digest, and a token needs the data-protection keys as well. A live token still never
> lands in an outbox row, a broker frame or a parked message.
>
> No other mail needs this. The password reset, the account confirmation and the deletion notice go only
> to the account's own addresses, and the undo link leaves the security stamp out on purpose (ADR-0048).

Recomputing state at delivery also means the state may have *vanished* by delivery: the
precondition a message was written under can be gone by the time it is processed (or replayed
from the DLQ much later). A processor whose precondition no longer holds acks and skips — the
`EmailConfirmationRequestProcessor` user-gone/already-confirmed pattern. Concretely: the
password-reset processor sends only while `DeletionScheduledAt` is null (this check's single
home from now on — today the API handler has it and the SSR page forgot it), and the
deletion-scheduled processor acks-and-skips a gone schedule instead of computing `finalizesAt`
from a null.

> **Amended by ADR-0093 (2027-01-02, #1151).** One payload carries no account id: `RegistrationRequested`
> holds the typed address, because no account exists yet. The relay cuts that payload in the save that
> marks the row sent. Every other contract still names its account.

### 3. Topology unchanged: one queue, three new routing keys

`lotro.emails` + `emails.send` + the existing DLX/DLQ stay exactly as declared. New types bind
by adding `email.password-reset`, `email.deletion-scheduled` and `email.deletion-cancelled` to
`RabbitMqTopology` and `OutboxMessageRouting` — the `email.#` binding already routes them with
zero binding changes (that was the point of `#`). No queue-argument changes: arguments are
immutable (`PRECONDITION_FAILED` — the ADR-0036 runbook trap), and one queue keeps prefetch-1
serial sending, one delivery limit and one parking lot. If a type ever needs its own consumer,
the topic exchange lets it bind its own subset then — not now.

### 4. Resend confirmation stays synchronous — the documented escape hatch

Owner decision. `ResendEmailConfirmation` keeps its direct `IEmailService` send: it is the
user-driven fallback ADR-0035's 6 h orphan tail is priced on, and it must keep working when the
pipeline itself is the thing that is stuck (relay dead, broker down, consumer wedged). It is the
**only** intentional direct-SMTP call on a request path; rate limiting already bounds its abuse.
MSG-05 (#583) reduces to documenting this in code so a future cleanup doesn't "helpfully"
migrate it and silently invalidate ADR-0035's pricing.

> **Amended by ADR-0093 (2027-01-02, #1151).** The direct send stays, for accounts made before that ADR.
> A new person has no account until the mailed link is used, so their only retry is the sign-up form,
> which goes through the pipeline. Accepted there.

### 5. Request success means "outbox row committed" — delivery failure is the pipeline's

After migration no user-facing request observes SMTP. Per flow:

- **`RegisterUser`** — already the pattern (#575); unchanged.
- **`ForgotPassword`** (both call sites) — observable behavior unchanged (always success,
  anti-enumeration). The SMTP round-trip paid only for existing accounts leaves the request
  path — but the leak only closes if the equalization is re-balanced, not dropped: a cheap
  outbox insert against the deliberate PBKDF2 dummy on the not-found branch would *invert* the
  oracle (existing accounts answering measurably faster — the trap `CancelAccountDeletion`'s
  every-path-pays comment already documents). MSG-03 runs the dummy verify on **both**
  branches, `CancelAccountDeletion`-style.

  > **Amended by ADR-0059 (2026-09-24):** the equal dummy hash is now the second layer. The main guard
  > is a fixed time floor on every answer that hides whether an address has an account, because the
  > outbox insert itself (a database write) has no equal-cost twin.

- **`CancelAccountDeletion`** — observable behavior unchanged (it already ignored send
  failures); the courtesy e-mail merely becomes reliable instead of best-effort.
- **`DeleteAccount`** — **behavior change, owner-accepted.** The unwind compensation is deleted.
  The outbox row must commit **atomically with the schedule mutation** (one transaction), so
  "scheduled but no e-mail ever recorded" cannot exist; a database failure still fails the whole
  request before anything is scheduled. That same save carries the security-stamp rotation
  (decision 2's same-save rule) — the stamp must be final before the row is visible, or the
  handler's own rotation races the delivery and kills the emailed cancel link. After commit, the account locks immediately and the
  cancel e-mail is *eventually delivered*: the redelivery ladder rides out SMTP outages, and a
  message that exhausts the delivery limit parks in the DLQ for manual replay (ADR-0036 §5).
  The failure mode "locked account, no cancel link" changes from *prevented by unwinding* to
  *healed by guaranteed delivery or an operator replay*.

### 6. The after-commit `Notify()` stays explicit — ADR-0035 §2's trigger answered

Writing flows grow from one to four, meeting ADR-0035's ≥3 escalation trigger. Ruling: keep the explicit
per-writer call, do not build the interceptor pair. The new writers commit through a single
`SaveChangesAsync` (decision 2's same-save rule folds the deletion flows' stamp rotations into
that save; none reproduces `RegisterUser`'s explicit-transaction trap), a forgotten
call is a soft failure bounded by the 6 h sweep, and an interceptor pair is machinery a
four-writer inventory doesn't earn (YAGNI). Revisit only if a forgotten notify actually bites.

> **Amendment (2026-10-11, #1115): an interceptor pair replaces the hand-kept call.** This ruling
> did not hold. The writers kept growing: `OutboxWriter.NotifyEnqueuedCommitted` is called in ten
> places today, and each new writer is one more place to forget it. #781 asked for a test that scans
> the compiled code for the second call, and PR #952 built one: a hand-written IL reader of about
> 140 lines plus a 115-line test. It caught a missing call, but not a call in the wrong order or a
> row written without `OutboxWriter`, and it raised a false alarm when the two calls sat on two sides
> of a lambda. The owner closed it unmerged: a guard nobody can read on the first pass is more
> machinery than the interceptor this section turned down, which is about 50 lines of plain EF Core
> API. So:
>
> - The wake-up moves into the `SaveChangesInterceptor` + `IDbTransactionInterceptor` pair that
>   ADR-0035 §2 named. It notices the outbox rows a save adds, and signals the relay after the commit:
>   after the save when no transaction is open, after the transaction's commit when one is (the
>   `RegisterUser` trap). It also signals when a save or a commit that carried outbox rows fails,
>   because the write may have landed without its answer (ADR-0065 §1); a needless wake-up finds
>   nothing to send. `NotifyEnqueuedCommitted` and its ten call sites go. The pair sees every outbox
>   row added through EF Core, whoever adds it. A raw-SQL insert would wait for the sweep, and none
>   exists.
> - Until #781 lands, every writer keeps its explicit call. *(#781 landed: no writer calls it.)*
> - No test polices a hand-kept call that a mechanism can remove. A guard on a convention is priced
>   against the mechanism it stands in for (`CLAUDE.md` → "Right-size the design").
> - #781 builds the pair. #951 is triaged again against this note: its wake-up half goes away with
>   the pair.

### 7. Future senders publish to the broker

No bounded context outside AuthSystem sends e-mail today. Any future TMS notification (post-MVP
TP-00 ideas) publishes a new contract to `lotro.emails` instead of growing its own SMTP path:
new payload record + processor + routing-key registration. `IEmailService`/SMTP remains a
delivery detail behind the consumer (plus the decision-4 exception).

## Consequences

### Positive

- One delivery semantic for every e-mail: retry ladder, DLQ parking, inbox dedup, replay — no
  per-flow ad-hoc error handling.
- An SMTP outage stops failing user-facing requests (`DeleteAccount` today) and stops silently
  dropping courtesy mail (`CancelAccountDeletion` today).
- `ForgotPassword` loses its dominant timing signal (the SMTP round-trip paid only for existing
  accounts); the residual insert-vs-dummy asymmetry is equalized in MSG-03 (decision 5).
- No live token can leak via an outbox row, broker frame or parked DLQ message; tokens are
  always fresh against the current security stamp. (For the e-mail change link, fresh alone would be a
  hole: see the #1799 note in §2.)
- `DeleteAccount` can no longer end in the unmonitored worst case of its compensation
  (`LogScheduleUnwindFailed`: locked, scheduled, no e-mail, manual intervention) — the pipeline
  owns exactly that state.

### Negative / Accepted Trade-offs

- **`DeleteAccount` loses synchronous certainty.** The user can sit locked while the cancel
  e-mail rides the retry ladder (~30 min ceiling before DLQ). MTTR of a parked message is
  operator response time, and DLQ depth is only visible in logs and the management UI — a
  monitoring gap accepted at current scale. (Closed on 2026-12-24 by #1087: a parked message mails at
  once, ADR-0036 §7.)
- The decision-4 exception must be actively defended: one deliberately non-migrated sender is
  the kind of "inconsistency" reviews love to erase. Mitigated by MSG-05's in-code documentation.
- E-mail content must be derivable at delivery time; anything request-scoped that a future
  e-mail wants to show has to be re-derivable from the aggregate or it forces a payload-design
  discussion here.
- A new e-mail costs payload record + processor + routing key + registry line where it used to
  cost one sender call — plus a per-processor idempotency argument. Accepted: that ceremony IS
  the delivery guarantee.
- Four explicit `Notify()` call sites instead of one interceptor (decision 6) — a forgotten one
  costs up to 6 h of latency until the sweep. *(Reversed by the §6 amendment, #1115.)*

## Alternatives Considered

### A. Status quo — only the confirmation e-mail through the broker

Two delivery semantics forever; SMTP outages keep failing `DeleteAccount` and dropping
cancellation notices; the timing leak stays. Rejected.

### B. One queue per message type

Per-type delivery limits and parking lots — and per-type immutable queue arguments, each a
standing commitment (ADR-0036), multiplying the ops surface for a message volume near zero. The
topic exchange already allows a future consumer to bind its own subset without republishing.
Rejected.

### C. Select the processor by routing key instead of an AMQP type property

Saves one property stamp, but fuses "what the payload is" to "which bindings receive it" — the
exact drift `OutboxMessageRouting` exists to prevent; a key rename would silently mis-select
processors on in-flight messages. Rejected.

### D. Assembly-scanned or convention-based processor registry

Runtime-discovered wiring is the complaint that produced ADR-0001; the explicit registration
list doubles as the message-type inventory. Rejected.

### E. Migrate resend too (uniformity over the escape hatch)

Leaves the pipeline with no bypass when the pipeline itself is stuck, and re-opens ADR-0035's
6 h tail pricing — the tail is only acceptable *because* resend bypasses it; tightening the
sweep instead would buy back the Neon CU-h burn that ADR designed away. Rejected by owner.

### F. Keep `DeleteAccount` synchronous like resend

Preserves the unwind, but keeps a user-facing request hostage to SMTP and adds a second
permanent exception with a weaker reason than resend's (resend is the *pipeline's* fallback;
this would merely distrust the pipeline). The state the unwind protected against is eliminated
more strongly by the atomic outbox commit. Rejected by owner.

## Implementation Notes

Recorded here, implemented by MSG-02..05 — this ADR changes no code.

- **MSG-02 (#580), no behavior change:** `IEmailMessageProcessor` + explicit registry; consumer
  generalization (deserialization moves behind the processor seam); publisher stamps the AMQP
  `type` property; unknown-type poison path; `EmailConfirmationDeliveryProcessor` generalizes;
  `EmailConfirmationRequestProcessor` becomes the first registry entry.
- **MSG-03 (#581):** `PasswordResetRequested(Guid)` + processor + `email.password-reset`;
  `ForgotPassword.Handler` and `Pages/Account/ForgotPassword.cshtml.cs` write outbox rows, keep
  the dummy verify on every branch (decision 5) and stop minting tokens; the
  `DeletionScheduledAt` guard moves into the processor (decision 2), which also fixes the SSR
  page having skipped it.
  > **Since 2027-01-02 (#862):** the handler and the page share `PasswordResetRequestService`, which
  > writes the outbox row and runs the dummy verify.
- **MSG-04 (#582):** `AccountDeletionScheduled(Guid)` + `AccountDeletionCancelled(Guid)` +
  processors + routing keys; `DeleteAccount` swaps send+unwind for an atomic outbox write with
  the stamp rotation folded into the same save (decision 2); `CancelAccountDeletion` swaps its
  fire-and-forget send and folds its stamp rotation the same way (the response's reset token is
  minted after that single save, against the committed stamp); `finalizesAt` recomputed at
  delivery, ack-and-skip when the schedule is gone (decision 2).
- **MSG-05 (#583):** in-code documentation of the resend exception (decision 4), pointing here.
- **Promotion precondition (one-off):** production has run the pre-`type` pipeline since #575,
  so the generalization reaches prod only as the finished MSG-02..05 batch, and the promotion
  carrying it must find `emails.send` **and** `emails.send.dlq` empty (management UI check —
  trivially true at current volume). A message published without the `type` property but
  consumed after the cutover parks as unknown-type poison, and a *replay* of a pre-`type` DLQ
  message parks again — a loop only hand-editing the message escapes. Staging deploys per push
  and will traverse the intermediate states; parked staging messages from the transition are
  expected noise — purge them.
- Touched types: `EmailConfirmationConsumer`, `RabbitMqMessagePublisher`, `RabbitMqTopology`,
  `OutboxMessageRouting`, `EmailConfirmationDeliveryProcessor`, the three e-mail senders behind
  the processors, the four feature slices above.
- Every migrated writer follows ADR-0035 §2: `OutboxSignal.Notify()` after its commit. *(#781 moved
  the call into the interceptor pair, `Outbox/OutboxWakeUpInterceptor.cs`, §6 amendment.)*

## References

- Epic #578 (MSG-00) — inventory and motivation; ticket #579 (MSG-01) — the six decision points.
- ADR-0035 — outbox relay, orphan-tail pricing, the `Notify()` convention this ADR's decision 6
  answers.
- ADR-0036 — dead-lettering, delivery limit, queue-argument immutability, manual replay.
- ADR-0037 — inbox dedup; its §5 single-table constraint is unaffected (decision 1).
- ADR-0001 — explicit wiring; why the processor registry is hand-registered.
- ADR-0031 — the GDPR deletion flow whose compensation decision 5 retires.
- PR #575 — the single-type pipeline this ADR generalizes; #577 — the edge-test suite proving it.
