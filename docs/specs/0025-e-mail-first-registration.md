# Spec 0025: E-mail-First Registration

- **Status:** Implemented
- **Date:** 2027-01-02
- **Author:** Claude (session for #1151), from the owner's decisions
- **Ticket:** #1151 (SEC-39), with the cases of #1877
- **Related:** ADR-0093; ADR-0059, ADR-0038, ADR-0055, ADR-0057, ADR-0066; wiki page "Rejestracja i
  zmiana adresu e-mail"; #860, #1418

## Business context

The sign-up form creates an account at once, with the name and the password that anybody typed. A
stranger can type somebody else's address and then ask about that account: a second request shows
whether the address was free. The stranger also leaves an account on an address they do not own.

## Goal

Nobody can learn from our pages whether an address has an account, and nobody can create an account on
an address whose inbox they cannot read.

## In scope

- A sign-up form that takes only the address and the two consents.
- A mail with a "Dokończ rejestrację" link, and the page behind it, where the account is created.
- The second send of both forms (#1877): a double click, a reload, the Back button.

## Out of scope

- Deleting old accounts that were never confirmed (#1418).
- Any change of the legal texts (#1134).
- An API endpoint for the page behind the link. No client needs one.

## Business rules & edge cases

Rules of the owner (#1151 on 2026-12-02 and 2027-01-01, #860 on 2026-10-11, the wiki):

- **R1.** The form takes only the address and the consents.
- **R2.** A free address gets the "Dokończ rejestrację" link. It works for 24 hours.
- **R3.** An address with an account gets the notice "Ten adres ma już konto".
- **R4.** A reserved address (#684) gets no mail.
- **R5.** The page always answers "Sprawdź skrzynkę e-mail", after about one second.
- **R6.** Three sign-ups per inbox in a quarter of an hour. The budget is the same for a free, a taken
  and a reserved address.
- **R7.** The name and the password are chosen on the page behind the link, and the account is created
  there. "Nazwa jest już zajęta" and "To hasło pojawiło się w wyciekach" appear only there.
- **R8.** An account made in the old way and not activated yet keeps its old link.

Choices of this run:

- **R9.** The form never looks the address up. The mail worker decides between R2, R3 and R4 when it
  sends the mail, on the state at that moment.
- **R10.** The link works more than once until the account exists. After "name is taken" or "password
  leaked" the same link still works.
- **R11.** When the address is taken or reserved by the time the link is used, the page says that the
  address is taken and sends the reader to the sign-in page. This answer comes before any word about
  the name, so a second send never says that the name of the account just made is taken.
- **R12.** Finishing does not sign the person in, as on the old confirm page.
- **R13.** The account stores the time when the consents were ticked on the form.
- **R14.** The typed address leaves our outbox row as soon as the message is handed to the broker.
- **R15.** The pages for old accounts stay: the activation link, the resend page and the message on the
  sign-in page (#1418 counts on them).

## Contract

- **Trigger:** `/Account/Register` and `POST auth/register` (rel `register`); then
  `/Account/CompleteRegistration?token=…`.
- **Input:** `RequestRegistration.Command(Email, AcceptedPrivacyPolicy, AcceptedTermsOfService)`;
  `CompleteRegistration.Command(Token, Username, Password)`.
- **Output:** `auth/register` answers 202 with no body. Both pages redirect to their own `Done` view.
- **Errors:** form: 400 (validation), 429 `Auth.RegistrationMailboxThrottled`. Link page:
  `Auth.InvalidRegistrationToken`, `Auth.UserAlreadyExistsByEmail`, `Auth.UserAlreadyExistsByUsername`,
  `Auth.PasswordFoundInBreaches`, `Auth.RegistrationFailed`.
- **Messages:** outbox type `RegistrationRequested(Email, DocumentsAcceptedAt)`, routing key
  `email.registration-requested`. No new table and no migration.

## Quality attributes

- None.

## Acceptance criteria

- [x] Register then sign in, and register twice with one new name, answer the same for a free and a taken
  address, also when the old request body is sent.
- [x] The request reads no account, whatever the address is.
- [x] Free: link mail. Taken: notice. Reserved: nothing.
- [x] No account exists before the link page is sent. Then it has a confirmed address, the `Translator`
  role and both consent dates, and sign-in works at once.
- [x] A changed, foreign or expired link shows a panel with a way back to the form.
- [x] Two sends of one link, one after the other or together, never answer "name is taken".
- [x] A reload after a good send posts nothing. Each form is sent once per page view.
- [x] An old account still confirms with its old link, and an old queued mail still goes out.
- [x] The outbox row holds no address after the message is sent.

## Open questions

- None.

## Assumptions

- The person who finishes may not be the one who ticked the consents. The same gap existed with the old
  activation link. Only the owner adds a legal sentence (#1134).
