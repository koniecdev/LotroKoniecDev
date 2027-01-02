# ADR-0093: No Anonymous Form Creates an Account, and the Sign-Up Form Never Looks the Address Up

**Status:** Accepted
**Date:** 2027-01-02
**Decision-makers:** Solo maintainer. His rulings: e-mail-first registration, the form takes only the
address and the consents, a taken address gets the notice (#1151, 2026-12-02); the link works for 24
hours and old accounts keep their old link (#1151, 2027-01-01); the one-second wait (#860, 2026-10-11).
Everything else here is the session's choice for #1151.
**Related:** AuthSystem.API (`Features/Auth/{RequestRegistration,CompleteRegistration}`,
`Services/Accounts/RegistrationLink*`, `Services/Emails/RegistrationRequestedProcessor`), spec 0025;
amends ADR-0059 §8–11 and §14, ADR-0022 §2, ADR-0035, ADR-0036 §5, ADR-0037 §6, ADR-0038 §2 and §4,
ADR-0046, ADR-0048 rule 4, ADR-0055 §3, ADR-0057 §4, ADR-0063, ADR-0065, ADR-0066; tickets #1151, #1877,
#860, #1418

## Context

Since #860 the sign-up form answers the same for a free and a taken address. But on a free address it
still created an account, with the name and the password the caller typed. So a second request told the
two apart (ADR-0059 §14):

1. Register X with password P, then sign in with X and P. "Not activated yet" means that X was free.
2. Register X with a new name U, then any other address with U. "Name taken" means that X was free. Sent
   at the same moment, the second probe left no trace at a free address.

The cause is one step that does two things: it proves nothing about the inbox, yet it leaves a lasting
account that holds a name and a password the caller chose.

The e-mail change form already works another way (ADR-0059 §12). Its request never looks the new address
up, and the mail worker decides what to send. Registration could not copy that while the request itself
had to create the account.

## Decision

### 1. The form queues one message for every address, and looks nothing up

`RequestRegistration` validates, writes one `RegistrationRequested(Email, DocumentsAcceptedAt)`, takes the
permit of the inbox (ADR-0057) and commits. The permit comes last, so an outage of the database uses up
nobody's tries, and a replay takes no second one. It reads no account and no reservation. So the
answer, its time, the budget and a failed write are the same for a free, a taken and a reserved address
by construction, not by three branches that a parity test holds level. There is no dummy hash either: the
rule of ADR-0059 §5 is about paths after an address lookup, and there is none.

### 2. The mail worker decides, on the state when it sends

`RegistrationRequestedProcessor` sends the "finish registration" link to a free address, the notice of
#860 to the owner of a taken one, and nothing to a reserved one or to the anonymized address of an erased
account. A message can wait for hours, or for
days in the dead-letter queue, so the state at the form would be stale (ADR-0038 §2).

One thing a stranger could still try to see: a reserved address sends no mail, and the consumer handles
one message at a time, so the next mail in the queue leaves a little sooner. It was so before, and it
never separates a free address from a taken one.

### 3. The link holds the whole state of a started registration

The token is the address, the time of the consents and the end of the lifetime, sealed with Data
Protection under a purpose of its own (`RegistrationLinkTokens`). There is no row, so nothing has to be
pruned, and nothing ever needs to be revoked: the unique address makes the link create one account at
most, and a token that outlives its account only lets the same inbox register again. The token is made
when the mail is sent, so the 24 hours start there. The link carries neither the address nor the return
address of the form, because a stranger can start a registration for somebody else's inbox.

It is our own small format and not `ITimeLimitedDataProtector`, because that one compares with the
system clock when it reads, so no test could reach the end of the lifetime. `UsedLinkNextStepCookie`
keeps its own end time for the same reason.

### 4. The page behind the link creates the account, already confirmed

`CompleteRegistration` asks for the name and the password, and "name taken" and "password leaked" appear
only there. The page looks the account up, which ADR-0063 refused for the other link pages. There the
answer would have gone to anybody who holds a user id and an address. Here the sealed token proves the
inbox before the lookup, so the lookup tells nobody else anything and needs no time floor. A page view
reads the database, so the page counts its views too (`auth-endpoint-limit`), like the other link pages.

### 5. On that page a taken address always wins over a taken name

A double click sends one link twice, and the second send finds both the address and the name taken by the
account the first one made (#1877). So the link is checked before the fields, Identity's "address taken"
is read before its "name taken", and after an insert that lost at a unique index the address is looked up
again. That last lookup matters when two links hold the address in two letter cases: then the index on
the name reports first. A reserved address answers like a taken one, with one text that is true for both.

### 6. The typed address leaves the outbox once the message is sent

Sent rows stay for ever (ADR-0037 §6), and an erasure finds them by the account id (ADR-0065). This
message has no account id, so its address would stay for good. Its route therefore says
`ErasePayloadOnceSent`, and the relay writes `{}` in the same save that marks the row sent. The consumer
reads the broker's copy and finds duplicates in `InboxMessages`, so neither needs the row. A contract
with no account id must use this flag, and `OutboxMessageRoutingTests` says so.

### 7. The form still waits for about a second

The wait hides nothing any more. It stays because the owner asked for it on #860, and only he drops it.

### 8. The old activation flow stays for old accounts

`ConfirmEmail`, `ResendConfirmation` and the sign-in page's message for a not activated account serve the
accounts made before this release. `EmailConfirmationRequested` and
`RegistrationAttemptedOnExistingAccount` keep their routes and processors for the rows and the parked
messages an older release left behind. All of it can go after #1418.

The sign-in page lost its plain link to the resend page on purpose: it would send a new person, who has no
account yet, to a page that can mail them nothing. An old account still reaches it after the right
password, from a dead activation link and through the notice of #860. Somebody who forgot the password too
resets it first.

## Consequences

### Positive

- Both probes and the race are gone, because no anonymous request leaves anything behind that a later
  answer could depend on.
- Nobody can hold an address or a name without reading the inbox.
- A person who lost the mail fills in the same form again. Before, the form said that their own name was
  taken.
- The breach check runs only for somebody who proved an inbox.

### Negative / Accepted Trade-offs

- **A new person has one way to a new mail: the form.** The direct resend, which the owner kept as a way
  out when the mail queue is stuck (ADR-0038 §4), needs an account. A new send of the form wakes the
  relay, and a consumer that lost its queue already raises an alert.
- **The alert on sign-ins to not activated accounts (#1510) no longer sees new people.** A person whose
  mail is lost has no account to sign in to. The log shows links sent (2774) next to finished accounts
  (2274).
- **The consents may come from somebody else.** A stranger can tick the boxes for another person's
  address, and that person then finishes. The account stores the time of the ticks. The old activation
  link had the same gap.
- The username of a finished registration can lose to another one between the form and the link. The link
  keeps working, so the person picks another name.

## Alternatives Considered

### A. The request decides, as before, without creating the account

Three branches, a dummy hash and a parity suite in an anonymous request, a decision that can be stale
when the mail goes out, and a failed write that tells a reserved address apart, because it writes
nothing. Rejected.

### B. Close only the sign-in probe (option 2 of the ticket)

The name probe and the race stay, and a real user who did not activate gets a vaguer message. Rejected by
the owner.

### C. Accept both probes (option 3 of the ticket)

Strangers could keep making accounts on other people's addresses. Rejected by the owner.

### D. A `PendingRegistrations` table with a row id in the mail

An entity, a migration and a daily prune for a one-time use that the unique address already gives, and
the address stays for a day instead of seconds. Rejected.

### E. A finished token in the outbox row

ADR-0038 §2 keeps live tokens out of rows and parked messages, and the 24 hours would start at the form.
Rejected.

### F. Send the mail from the request, or publish without the outbox

A slow SMTP relay takes 4 to 30 s (ADR-0059 §3), far past any floor. A direct publish would need no cut
(decision 6), but a broker that is down would refuse sign-ups, and today it only delays their mails.
Rejected.

### G. Delete the sent row, or encrypt the address in it

The type and the times of a row help to find out what happened to a mail (ADR-0065), and an encrypted
address whose key we hold is still a stored address. Rejected.

### H. The consents on the page behind the link

It would close the consent gap above. The owner put them on the form, and the wiki says so. Rejected.

## Implementation Notes

- `Features/Auth/RequestRegistration.cs` keeps the route `auth/register` and the rel `register`.
  `CompleteRegistration.cs` is a handler with a page and no endpoint, like `ConfirmEmailChange`.
- `RegistrationLinkService` gives the page and the handler one answer: dead, address unavailable, usable.
- Log lines: 2273 (budget spent) on the form; 2774 to 2777 in the worker; 2271, 2272 and 2274 on
  the page behind the link. 2271 and 2272 are Information now, because a second send causes them (#977).
  2275 is retired.
- Tests: `RegistrationProbeTests` (both probes), `RegisterEndpointTests` (the request reads no account),
  `CompleteRegistrationPageTests`, `CompleteRegistrationSaveFailureTests` (the races),
  `EmailChangeRevertReservationTests` (both doors to a reserved address), `SignUpSecondSendTests`
  (browser).

## References

- #1151 and the owner's answers on it, #1877 (the second send), #860, #1418 (old accounts), #1510.
- Wiki page "Rejestracja i zmiana adresu e-mail".
- ADR-0059 §12: the e-mail change request that this copies.
