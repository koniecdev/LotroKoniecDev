using System.Collections.Frozen;
using System.Text.Json;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.AspNetCore.Mvc;

namespace LotroKoniecDev.Frontend.Infrastructure.Errors;

/// <summary>
/// The one place the Polish text for a failed API call comes from (ADR-0044). The APIs write English:
/// a domain message with an <c>errorCode</c>, or a bare phrase with no code from
/// <c>UseStatusCodePages</c>. So everything is translated, and only a <see cref="ProblemDetails"/> the
/// Frontend wrote itself, through <see cref="FrontendAuthored"/>, is shown as it is.
/// <para>
/// A problem we do not recognise still comes out in Polish, so no page can show English. Getting the
/// marker wrong only shows a general Polish sentence instead of a specific one.
/// </para>
/// </summary>
internal static partial class ApiProblemCopy
{
    internal const string ErrorCodeExtensionKey = "errorCode";

    /// <summary>
    /// Marks a <see cref="ProblemDetails"/> the Frontend wrote itself: already Polish, already meant for
    /// the user, nothing to translate. Only <see cref="FrontendAuthored"/> sets it, and it is removed
    /// from anything read off the wire, so an API response can never claim it.
    /// </summary>
    internal const string FrontendAuthoredExtensionKey = "frontendAuthored";

    /// <summary>
    /// Where <see cref="Localize"/> puts the API's own wording. A plain problem body has nowhere to hide
    /// it, so it moves out of <c>Detail</c> instead of being thrown away.
    /// </summary>
    internal const string TechnicalDetailExtensionKey = "technicalDetail";

    internal const string TraceIdExtensionKey = "traceId";

    /// <summary>
    /// Marks a transport failure that never reached the API: an open circuit breaker, or a connection that
    /// was never made. Only <see cref="FrontendAuthored"/> sets it, so a wire answer cannot claim it (#1587).
    /// It speaks of the last attempt only, so it proves nothing for a retried request. An open breaker refuses
    /// only calls that may be retried, so never the fill.
    /// </summary>
    internal const string NeverSentExtensionKey = "neverSent";

    /// <summary>
    /// The three codes the export download route redirects on instead of rendering a problem (#690, #813).
    /// Named once, so the route and the map below cannot drift.
    /// </summary>
    internal const string InvalidCurrentPasswordCode = "Auth.InvalidCurrentPassword";

    /// <inheritdoc cref="InvalidCurrentPasswordCode"/>
    internal const string ExportPasswordRequiredCode = "Auth.ExportPasswordRequired";

    /// <inheritdoc cref="InvalidCurrentPasswordCode"/>
    internal const string PasswordConfirmationThrottledCode = "Auth.PasswordConfirmationThrottled";

    /// <summary>
    /// The editor gives a refused copy into identical rows its own sentence (#1587). Named once, so the editor
    /// and the map below cannot drift.
    /// </summary>
    internal const string SaveBudgetExhaustedCode = "Translations.SaveBudgetExhausted";

    /// <summary>
    /// The approve named a proposal it may no longer take, or the row changed since the page was loaded
    /// (spec 0014). The editor also shows its copy itself when the fresh row offers no approve at all.
    /// </summary>
    internal const string StaleProposalCode = "TranslationEntity.StaleProposal";

    /// <summary>
    /// A restore can get this refusal too. The editor gives a refused restore its own sentence
    /// (<c>TranslationRestoreProblems</c>, #50).
    /// </summary>
    internal const string CannotApproveRemovedCode = "TranslationEntity.CannotApproveRemoved";

    /// <summary>The code of a send-back with no reason (#1345).</summary>
    internal const string RejectionReasonMissingCode = "TranslationProposalEntity.RejectionReason.NullOrEmpty";

    /// <summary>The code of a send-back whose reason is too long (#1345).</summary>
    internal const string RejectionReasonTooLongCode = "TranslationProposalEntity.RejectionReason.LongerThanAllowed";

    /// <summary>
    /// The API's answer to a save on a removed row. The website gives it too, through
    /// <see cref="ReadOnlyRowRefusal"/>, when the row it loaded offers no save (#1588).
    /// </summary>
    internal const string CannotEditRemovedCode = "TranslationEntity.CannotEditRemoved";

    /// <summary>
    /// The API's answer to a save on a row with nothing to translate (#1421). The website gives it too, like
    /// <see cref="CannotEditRemovedCode"/>.
    /// </summary>
    internal const string CannotEditNothingToTranslateCode = "TranslationEntity.CannotEditNothingToTranslate";

    /// <summary>
    /// The API's answer to a save and to an approve of a text whose marker count differs from the English
    /// (#1437, #1524). The editor gives a refused old text and a refused restore (#50) their own sentences.
    /// </summary>
    internal const string PlaceholderCountMismatchCode = "TranslationEntity.TranslatedText.PlaceholderCountMismatch";

    /// <summary>
    /// Somebody changed the glossary entry after the form was opened (spec 0024). The glossary page adds a
    /// link that opens the entry again.
    /// </summary>
    internal const string GlossaryEntryChangedMeanwhileCode = "GlossaryEntry.ChangedMeanwhile";

    /// <summary>
    /// The save named a text the row no longer shows (#1589). The page then shows the text that is in the row
    /// now, next to this sentence.
    /// </summary>
    internal const string StaleTextCode = "Translations.StaleText";

    /// <summary>
    /// The save named no text, for example from a page drawn before the form carried its tag (#1589). It is
    /// shown like <see cref="StaleTextCode"/>.
    /// </summary>
    internal const string TextTagRequiredCode = "Translations.TextTagRequired";

    /// <summary>
    /// Another write changed a row while this one was being saved. The page of a catalog entry gives a refused
    /// approve its own sentence (#370).
    /// </summary>
    internal const string ConcurrencyConflictCode = "Db.ConcurrencyConflict";

    /// <summary>
    /// The API refused the label of a catalog upload (spec 0008). The page shows this one and
    /// <see cref="DatasetLabelTooLongCode"/> at the label's field.
    /// </summary>
    internal const string DatasetLabelMissingCode = "CompanionDataset.Label.NullOrEmpty";

    /// <inheritdoc cref="DatasetLabelMissingCode"/>
    internal const string DatasetLabelTooLongCode = "CompanionDataset.Label.LongerThanAllowed";

    /// <summary>
    /// The last resort, for a code with no text here and a status with none either. Reaching it means
    /// <see cref="PolishByErrorCode"/> is missing an entry; <see cref="ReportUnmappedErrorCode"/> logs it.
    /// </summary>
    internal const string GenericMessage = "Operacja nie powiodła się. Spróbuj ponownie za chwilę.";

    /// <summary>
    /// The English detail of a password failure is hidden (#703), so this sentence is the only place a
    /// user learns which rule they broke. It must list every rule. The change-password hint shares it.
    /// <para>
    /// The API states the same rules in <c>PasswordConstants</c>, <c>PasswordValidationRules</c> and the
    /// Identity options. The contexts share no code, so keep them in step by hand.
    /// </para>
    /// </summary>
    internal const string PasswordRules =
        "od 8 do 128 znaków, mała i wielka litera, cyfra oraz znak specjalny.";

    /// <summary>
    /// Covers every code <c>TranslationSystem.API</c> and <c>AuthSystem.API</c> can produce: domain
    /// errors, per-slice validation errors and the shared exception handlers. A missing code falls back to
    /// <see cref="PolishByStatusCode"/>, never to the API's English.
    /// </summary>
    private static readonly FrozenDictionary<string, string> PolishByErrorCode =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // ── TMS · game versions ────────────────────────────────────────────────────────────
            ["GameVersionEntity.NotFound"] =
                "Nie znaleziono wskazanej wersji gry.",
            ["GameVersionEntity.LotroNotationVersion.AlreadyTaken"] =
                "Taka wersja gry jest już zarejestrowana. Jeśli tamten wpis ma błędny numer, popraw go najpierw.",
            ["GameVersionEntity.NotHigherThanEarlierVersions"] =
                "Numer musi być wyższy niż numery wersji zarejestrowanych wcześniej. Jeśli któryś z nich jest błędny, popraw go najpierw.",
            ["GameVersionEntity.NotLowerThanLaterVersions"] =
                "Numer musi być niższy niż numery wersji zarejestrowanych później. Jeśli któryś z nich jest błędny, popraw go najpierw.",
            ["GameVersionEntity.LotroNotationVersion.NullOrEmpty"] =
                "Podaj numer wersji gry.",
            ["GameVersionEntity.LotroNotationVersion.LongerThanAllowed"] =
                "Numer wersji gry jest za długi.",
            ["GameVersionEntity.LotroNotationVersion.MoreSegmentsThanAllowed"] =
                "Numer wersji gry może mieć najwyżej trzy człony, na przykład „47.1.1”.",
            ["GameVersionEntity.LotroNotationVersion.InvalidFormat"] =
                "Numer wersji gry musi składać się z liczb rozdzielonych kropkami, na przykład „48.0” albo „47.1.1”.",
            ["GameVersionEntity.SupersededCannotBeProcessed"] =
                "Ta wersja gry została zastąpiona nowszą i nie może już zostać przetworzona.",
            ["GameVersionEntity.ProcessedCannotBeSuperseded"] =
                "Ta wersja gry jest już przetworzona i nie można oznaczyć jej jako zastąpionej.",
            ["GameVersionEntity.ProcessedCannotBeDeleted"] =
                "Tej wersji gry nie można usunąć, bo zaimportowano już do niej teksty.",
            ["GameVersionEntity.CannotDeleteReferencedVersion"] =
                "Tej wersji gry nie można usunąć, bo są z nią powiązane tłumaczenia.",
            ["GameVersions.Validation"] =
                "Podane dane wersji gry są nieprawidłowe.",

            // ── TMS · translations ─────────────────────────────────────────────────────────────
            ["TranslationEntity.NotFound"] =
                "Nie znaleziono tego tłumaczenia.",
            [CannotEditRemovedCode] =
                "Tego tłumaczenia nie można edytować — odpowiadający mu tekst został usunięty z gry.",
            [CannotEditNothingToTranslateCode] =
                "Tego wiersza nie można tłumaczyć — w tekście angielskim nie ma nic do przetłumaczenia.",
            ["TranslationEntity.CannotApproveWithoutTranslation"] =
                "Nie można zatwierdzić pustego tłumaczenia — najpierw wpisz polski tekst.",
            [CannotApproveRemovedCode] =
                "Tego tłumaczenia nie można zatwierdzić — odpowiadający mu tekst został usunięty z gry.",
            ["TranslationEntity.CannotRejectRemoved"] =
                "Tego tekstu nie można odesłać, bo został usunięty z gry.",
            ["TranslationProposal.OwnProposal"] =
                "To Twój własny tekst, więc musi go sprawdzić ktoś inny.",
            [RejectionReasonMissingCode] =
                "Wpisz powód odesłania.",
            [RejectionReasonTooLongCode] =
                "Powód odesłania może mieć najwyżej 1000 znaków.",
            [StaleProposalCode] =
                "Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono. "
                + "Sprawdź aktualny tekst i zatwierdź go ponownie.",
            ["TranslationEntity.ChangedMeanwhile"] =
                "Dane zostały w międzyczasie zmienione przez kogoś innego. Odśwież stronę i spróbuj ponownie.",
            ["TranslationEntity.FileId.Invalid"] =
                "Nieprawidłowy identyfikator pliku.",
            ["TranslationEntity.GossipId.Invalid"] =
                "Nieprawidłowy identyfikator fragmentu.",
            [PlaceholderCountMismatchCode] =
                "Tłumaczenie musi mieć tyle samo znaczników <--DO_NOT_TOUCH!--> co tekst angielski. "
                + "Popraw liczbę znaczników i zapisz ponownie.",
            [StaleTextCode] =
                "Tekst tego wiersza zmienił się po otwarciu strony. Poniżej widać, co jest w nim teraz. "
                + "Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.",
            [TextTagRequiredCode] =
                "Nie wiadomo, czy tekst tego wiersza zmienił się po otwarciu strony. Poniżej widać, co jest w nim teraz. "
                + "Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.",
            ["Translations.Validation"] =
                "Tłumaczenie nie może być puste i nie może przekraczać dozwolonej długości.",
            [SaveBudgetExhaustedCode] =
                "Wykorzystano limit zapisów tłumaczeń. Spróbuj ponownie później.",
            ["Translations.OverwriteBudgetExhausted"] =
                "Wykorzystano limit poprawek istniejących tłumaczeń. Spróbuj ponownie później. "
                + "Teksty bez tłumaczenia możesz tłumaczyć dalej.",
            ["Translations.UnknownSearchMatch"] =
                "Nieznany sposób dopasowania wyszukiwania. Wybierz „Zawiera”, „Całe słowo” albo „Cały tekst”.",

            // ── TMS · catalog (spec 0008) ──────────────────────────────────────────────────────
            ["CatalogEntries.UnknownProgress"] =
                "Nieznany filtr postępu. Wybierz jeden z filtrów z listy.",
            ["CatalogEntry.NotFound"] =
                "Tego wpisu nie ma już w katalogu.",

            // ── TMS · catalog import (spec 0008) ───────────────────────────────────────────────
            [DatasetLabelMissingCode] =
                "Podaj etykietę danych.",
            [DatasetLabelTooLongCode] =
                "Etykieta jest za długa. Może mieć najwyżej 100 znaków.",
            ["CatalogImport.Validation"] =
                "Podane dane importu katalogu są nieprawidłowe.",
            ["CatalogImport.NotAZip"] =
                "To nie jest plik zip albo zip jest uszkodzony. Katalog został bez zmian.",
            ["CatalogImport.NoKnownFile"] =
                "W zipie nie ma żadnego pliku, który import umie odczytać. Katalog został bez zmian.",
            ["CatalogImport.SameFileTwice"] =
                "Zip ma ten sam plik więcej niż raz, więc nie wiadomo, który odczytać. Katalog został bez zmian.",
            ["CatalogImport.CategoryListMissing"] =
                "W zipie brakuje listy kategorii. Katalog został bez zmian.",
            ["CatalogImport.UnpackedTooLarge"] =
                "Pliki z zipa są po rozpakowaniu za duże. Katalog został bez zmian.",
            ["CatalogImport.DamagedFile"] =
                "Jednego z plików nie da się rozpakować: zip jest uszkodzony, ma hasło albo nieznaną kompresję. "
                + "Katalog został bez zmian.",
            ["CatalogImport.ParseFailed"] =
                "W plikach z zipa są błędy. Katalog został bez zmian.",
            ["CatalogImport.NoEntries"] =
                "Jeden z plików nie daje żadnych wpisów, więc import tylko usunąłby te, które mamy. "
                + "Katalog został bez zmian.",

            // ── TMS · glossary (spec 0024) ─────────────────────────────────────────────────────
            ["GlossaryEntry.NotFound"] =
                "Tego terminu nie ma już w glosariuszu.",
            ["GlossaryEntry.AlreadyExists"] =
                "Glosariusz ma już ten termin z tym samym polskim odpowiednikiem.",
            [GlossaryEntryChangedMeanwhileCode] =
                "Ktoś zmienił ten termin po otwarciu formularza. Otwórz go jeszcze raz, żeby zobaczyć obecną treść.",
            ["GlossaryEntry.EnglishTerm.NullOrEmpty"] =
                "Podaj termin angielski.",
            ["GlossaryEntry.EnglishTerm.LongerThanAllowed"] =
                "Termin angielski jest za długi. Może mieć najwyżej 100 znaków.",
            ["GlossaryEntry.EnglishTerm.NoLetterOrDigit"] =
                "Termin angielski musi mieć co najmniej jedną literę lub cyfrę.",
            ["GlossaryEntry.PolishTerm.NullOrEmpty"] =
                "Podaj uzgodniony polski odpowiednik.",
            ["GlossaryEntry.PolishTerm.LongerThanAllowed"] =
                "Polski odpowiednik jest za długi. Może mieć najwyżej 100 znaków.",
            ["GlossaryEntry.PolishTerm.NoLetterOrDigit"] =
                "Polski odpowiednik musi mieć co najmniej jedną literę lub cyfrę.",
            ["GlossaryEntry.Note.Blank"] =
                "Notatka nie może być pusta.",
            ["GlossaryEntry.Note.LongerThanAllowed"] =
                "Notatka jest za długa. Może mieć najwyżej 500 znaków.",
            ["GlossaryEntry.OtherPolishForms.TooMany"] =
                "Termin może mieć najwyżej 20 innych form.",
            ["GlossaryEntry.OtherPolishForms.LongerThanAllowed"] =
                "Jedna z innych form jest za długa. Forma może mieć najwyżej 100 znaków.",
            ["GlossaryEntry.OtherPolishForms.NoLetterOrDigit"] =
                "Każda inna forma musi mieć co najmniej jedną literę lub cyfrę.",
            ["Glossary.Validation"] =
                "Podane dane glosariusza są nieprawidłowe.",
            ["Glossary.InvalidImportEntry"] =
                "Plik ma termin, którego nie można dodać. Nie dodano żadnego terminu.",

            // ── TMS · translation file ─────────────────────────────────────────────────────────
            ["TranslationFiles.NotFound"] =
                "Plik z tłumaczeniami nie został jeszcze zbudowany. Zatwierdź przynajmniej jedno tłumaczenie i spróbuj ponownie.",
            ["TranslationFiles.UnsupportedLanguage"] =
                "Ten język nie jest obsługiwany — dostępny jest wyłącznie polski.",

            // ── TMS · import ───────────────────────────────────────────────────────────────────
            ["Import.Validation"] =
                "Podane dane importu są nieprawidłowe.",
            ["Import.ParseFailed"] =
                "Plik zawiera wiersze, których nie udało się odczytać. Import został odrzucony w całości, "
                + "żeby uszkodzony plik nie skasował istniejących tłumaczeń.",
            ["Import.InvalidRow"] =
                "Plik zawiera nieprawidłowy wiersz.",
            ["Import.DuplicateFragmentKey"] =
                "Plik zawiera ten sam fragment więcej niż raz.",
            ["Import.EmptyUpload"] =
                "Plik nie zawiera żadnych tekstów do zaimportowania.",
            ["Import.MassRemovalBlocked"] =
                "Import usunąłby zbyt dużą część aktywnych tekstów i został wstrzymany. "
                + "Jeśli to zamierzone, powtórz import z zaznaczoną opcją wymuszenia.",

            // ── TMS · translator profile ───────────────────────────────────────────────────────
            ["TranslatorEntity.NotFound"] =
                "Nie znaleziono profilu tłumacza.",
            ["TranslatorEntity.DisplayName.NullOrEmpty"] =
                "Podaj nazwę wyświetlaną.",
            ["TranslatorEntity.DisplayName.LongerThanAllowed"] =
                "Nazwa wyświetlana jest za długa.",
            ["TranslatorEntity.Email.LongerThanAllowed"] =
                "Adres e-mail jest za długi.",
            ["TranslatorEntity.Email.InvalidFormat"] =
                "Adres e-mail jest nieprawidłowy.",
            ["Translators.Unauthenticated"] =
                "Twoja sesja wygasła. Zaloguj się ponownie.",

            // ── Auth · accounts ────────────────────────────────────────────────────────────────
            ["Auth.UserAlreadyExistsByEmail"] =
                "Konto z tym adresem e-mail już istnieje.",
            ["Auth.UserAlreadyExistsByUsername"] =
                "Konto z tą nazwą użytkownika już istnieje.",
            ["Auth.RegistrationFailed"] =
                "Nie udało się założyć konta. Sprawdź adres e-mail, nazwę użytkownika oraz wymagania hasła: "
                + PasswordRules,
            // Shown by the auth server's own registration page. Kept because this map covers every code.
            ["Auth.RegistrationMailboxThrottled"] =
                "Na tę skrzynkę pocztową było ostatnio zbyt wiele prób rejestracji. Odczekaj kwadrans i spróbuj ponownie.",
            ["Auth.UserNotFound"] =
                "Nie znaleziono konta.",

            // ── Auth · account administration (#1488) ──────────────────────────────────────────
            ["Auth.AccountListPageInvalid"] =
                "Numer strony musi być równy 1 lub większy.",
            ["Auth.ReviewerRoleNotAllowed"] =
                "Rolę Recenzent można nadać tylko kontu tłumacza, które nie jest kontem administratora i nie czeka na usunięcie.",
            ["Auth.ReviewerRoleChangeFailed"] =
                "Nie udało się zmienić roli Recenzent. Spróbuj ponownie.",
            ["GrantReviewerRole.Validation"] =
                "Nie udało się rozpoznać konta, któremu ma zostać nadana rola.",
            ["RemoveReviewerRole.Validation"] =
                "Nie udało się rozpoznać konta, któremu ma zostać odebrana rola.",
            [InvalidCurrentPasswordCode] =
                "Aktualne hasło jest nieprawidłowe.",
            // The export page keeps its own copy behind its "password-throttled" marker, because its route
            // redirects and a redirect carries no problem body. Change both together.
            [PasswordConfirmationThrottledCode] =
                "Zbyt wiele prób potwierdzenia hasła. Odczekaj kwadrans i spróbuj ponownie.",
            // The export page keeps its own copy, for the same reason. Kept because this map covers every code.
            [ExportPasswordRequiredCode] =
                "Podaj obecne hasło, aby pobrać swoje dane.",
            ["Auth.PasswordChangeFailed"] =
                "Nie udało się zmienić hasła. Nowe hasło musi spełniać wymagania: " + PasswordRules,
            // Only the password change reaches it here. Registration and reset show the same sentence on
            // the auth server's own pages (ADR-0066).
            ["Auth.PasswordFoundInBreaches"] =
                "To hasło pojawiło się w wyciekach danych, wybierz inne.",
            ["Auth.InvalidPasswordResetToken"] =
                "Link do zmiany hasła jest nieprawidłowy lub wygasł. Poproś o nowy.",
            ["Auth.PasswordResetFailed"] =
                "Nie udało się ustawić nowego hasła. Musi ono spełniać wymagania: " + PasswordRules,
            ["Auth.InvalidEmailConfirmationToken"] =
                "Link potwierdzający adres e-mail jest nieprawidłowy lub wygasł. Poproś o nowy.",
            ["Auth.EmailConfirmationFailed"] =
                "Nie udało się potwierdzić adresu e-mail.",
            ["Auth.DeletionAlreadyScheduled"] =
                "Usunięcie konta jest już zaplanowane.",
            ["Auth.DeletionScheduleThrottled"] =
                "Usunięcie tego konta zaplanowano ostatnio zbyt wiele razy. Odczekaj godzinę i spróbuj ponownie.",
            ["Auth.DeletionSchedulingFailed"] =
                "Nie udało się zaplanować usunięcia konta. Twoje konto pozostaje bez zmian — spróbuj ponownie później.",
            ["Auth.AccountDeletionFailed"] =
                "Nie udało się usunąć konta. Spróbuj ponownie później.",
            ["Auth.InvalidCancelDeletionToken"] =
                "Link anulujący usunięcie konta jest nieprawidłowy lub wygasł.",
            ["Auth.CancelDeletionFailed"] =
                "Nie udało się anulować usunięcia konta. Spróbuj ponownie później.",
            ["Auth.EmailChangeSameAddress"] =
                "Podany adres e-mail jest taki sam jak obecny.",
            ["Auth.EmailChangeRecipientThrottled"] =
                "Na tę skrzynkę pocztową wysłano niedawno zbyt wiele linków do zmiany adresu e-mail. Odczekaj kwadrans i spróbuj ponownie.",
            ["Auth.InvalidEmailChangeToken"] =
                "Link zmieniający adres e-mail jest nieprawidłowy lub wygasł. Poproś o nowy.",
            ["Auth.EmailChangeFailed"] =
                "Nie udało się zmienić adresu e-mail. Spróbuj ponownie później.",

            // ── Auth · per-slice request validation ────────────────────────────────────────────
            // Registration and password reset live on the auth server's own pages, so the Frontend cannot
            // reach these three today. They stay because this map covers every code.
            ["RegisterUser.Validation"] =
                "Formularz rejestracji zawiera nieprawidłowe dane. Sprawdź adres e-mail, nazwę użytkownika "
                + "i wymagane zgody, a hasło musi mieć " + PasswordRules,
            ["ChangePassword.Validation"] =
                "Nowe hasło nie spełnia wymagań: " + PasswordRules,
            ["ForgotPassword.Validation"] =
                "Podany adres e-mail jest nieprawidłowy.",
            ["ResetPassword.Validation"] =
                "Nowe hasło nie spełnia wymagań: " + PasswordRules,
            ["ConfirmEmail.Validation"] =
                "Link potwierdzający adres e-mail jest niekompletny lub nieprawidłowy.",
            ["ResendEmailConfirmation.Validation"] =
                "Podany adres e-mail jest nieprawidłowy.",
            ["DeleteAccount.Validation"] =
                "Formularz usunięcia konta zawiera nieprawidłowe dane.",
            ["CancelAccountDeletion.Validation"] =
                "Link anulujący usunięcie konta jest niekompletny lub nieprawidłowy.",
            ["RequestEmailChange.Validation"] =
                "Podany adres e-mail jest nieprawidłowy.",

            // ── Shared exception handlers (both APIs) ──────────────────────────────────────────
            ["Validation.FluentValidation"] =
                "Formularz zawiera nieprawidłowe dane.",
            [ConcurrencyConflictCode] =
                "Dane zostały w międzyczasie zmienione przez kogoś innego. Odśwież stronę i spróbuj ponownie.",
            ["Http.BadRequest"] =
                "Serwer nie przyjął żądania — dane są nieprawidłowe lub niekompletne.",
            ["Http.PayloadTooLarge"] =
                "Wysyłany plik jest za duży.",
            ["Http.InvalidArgument"] =
                "Żądanie zawiera nieprawidłowe dane.",
            ["Internal.UnhandledException"] =
                "Wystąpił nieoczekiwany błąd serwera. Spróbuj ponownie za chwilę."
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The mapped codes whose English message carries data the Polish text cannot: a line number, a row
    /// key, a duplicate fragment key, the removal counters, the place of a glossary entry in its file, the
    /// file of a catalog upload with its errors or its limit. Only for those is the API wording shown
    /// (ADR-0044 §4, #703); elsewhere it only restates the Polish headline.
    /// <para>
    /// A few other codes carry a runtime message too (the Identity failures behind <c>Auth.*Failed</c>,
    /// the rule names behind <c>*.Validation</c>). Hiding those is the accepted cost, paid back in Polish
    /// copy such as <see cref="PasswordRules"/>. Do not add them here: the drawer is English.
    /// </para>
    /// </summary>
    private static readonly FrozenSet<string> CodesWhoseApiMessageCarriesData =
        FrozenSet.ToFrozenSet(
        [
            "Import.ParseFailed",
            "Import.InvalidRow",
            "Import.DuplicateFragmentKey",
            "Import.MassRemovalBlocked",
            "Glossary.InvalidImportEntry",
            "CatalogImport.NoKnownFile",
            "CatalogImport.SameFileTwice",
            "CatalogImport.CategoryListMissing",
            "CatalogImport.UnpackedTooLarge",
            "CatalogImport.DamagedFile",
            "CatalogImport.ParseFailed",
            "CatalogImport.NoEntries"
        ], StringComparer.Ordinal);

    /// <summary>
    /// The fallback for a code with no text yet. It wins over the call site's own fallback, which only
    /// says that something went wrong.
    /// </summary>
    private static readonly FrozenDictionary<int, string> PolishByStatusCode =
        new Dictionary<int, string>
        {
            [StatusCodes.Status400BadRequest] = "Przesłane dane są nieprawidłowe.",
            [StatusCodes.Status401Unauthorized] = "Twoja sesja wygasła. Zaloguj się ponownie.",
            [StatusCodes.Status403Forbidden] = "Nie masz uprawnień do wykonania tej operacji.",
            [StatusCodes.Status404NotFound] = "Nie znaleziono żądanych danych.",
            [StatusCodes.Status405MethodNotAllowed] = "Ta operacja nie jest dostępna dla tego zasobu.",
            [StatusCodes.Status408RequestTimeout] = "Serwer nie doczekał się całego żądania. Spróbuj ponownie.",
            [StatusCodes.Status409Conflict] = "Operacja jest w konflikcie z aktualnym stanem danych.",
            [StatusCodes.Status415UnsupportedMediaType] = "Serwer nie przyjmuje pliku w tym formacie.",
            [StatusCodes.Status413PayloadTooLarge] = "Wysyłane dane są za duże.",
            [StatusCodes.Status422UnprocessableEntity] = "Operacja jest w konflikcie z aktualnym stanem danych.",
            [StatusCodes.Status429TooManyRequests] = "Zbyt wiele żądań. Odczekaj chwilę i spróbuj ponownie.",
            [StatusCodes.Status500InternalServerError] = "Wystąpił nieoczekiwany błąd serwera. Spróbuj ponownie za chwilę.",
            [StatusCodes.Status502BadGateway] = "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.",
            [StatusCodes.Status503ServiceUnavailable] = "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.",
            [StatusCodes.Status504GatewayTimeout] = "Serwer nie odpowiedział w wyznaczonym czasie. Spróbuj ponownie."
        }.ToFrozenDictionary();

    /// <summary>
    /// Turns a failure into what the page shows. <paramref name="fallbackMessage"/> is the page's own
    /// Polish sentence for this situation, used when there is no problem object at all, or when a problem
    /// the Frontend wrote carries no text.
    /// </summary>
    public static ApiProblemView Describe(ProblemDetails? problem, string fallbackMessage)
    {
        string fallback = FirstNonBlank(fallbackMessage) ?? GenericMessage;

        if (problem is null)
        {
            return new ApiProblemView(fallback, null, null, null);
        }

        if (IsFrontendAuthored(problem))
        {
            // Already Polish, and both the title and the detail are meant for the user.
            return FirstNonBlank(problem.Title) is { } polishTitle
                ? new ApiProblemView(polishTitle, FirstNonBlank(problem.Detail), null, null)
                : new ApiProblemView(FirstNonBlank(problem.Detail) ?? fallback, null, null, null);
        }

        string? errorCode = ReadErrorCode(problem);
        string? technicalDetail = BuildTechnicalDetail(errorCode, problem);

        if (errorCode is not null && PolishByErrorCode.TryGetValue(errorCode, out string? mapped))
        {
            return new ApiProblemView(mapped, null, technicalDetail, null);
        }

        // No code is what UseStatusCodePages produces ("Unauthorized"). It is handled like an unknown
        // code: the text for the status covers both.
        string degraded = problem.Status is { } status && PolishByStatusCode.TryGetValue(status, out string? byStatus)
            ? byStatus
            : fallback;

        return new ApiProblemView(degraded, null, technicalDetail, errorCode);
    }

    /// <summary>
    /// A problem the Frontend created itself: a transport failure from Polly, a rel the server does not
    /// send, or a check inside a form. It is Polish already and is never translated.
    /// </summary>
    public static ProblemDetails FrontendAuthored(string title, string? detail = null, int? status = null, bool neverSent = false)
    {
        ProblemDetails problem = new()
        {
            Title = title,
            Detail = detail,
            Status = status,
            Extensions = { [FrontendAuthoredExtensionKey] = true }
        };

        if (neverSent)
        {
            problem.Extensions[NeverSentExtensionKey] = true;
        }

        return problem;
    }

    /// <summary>
    /// A failure with a missing or unreadable body, such as the HTML a reverse proxy sends when the
    /// service behind it is down. It stays unmarked so <see cref="Describe"/> falls back through the
    /// status texts (ADR-0044 §3, #637).
    /// </summary>
    public static ProblemDetails StatusOnly(int status)
        => new()
        {
            Status = status
        };

    /// <summary>
    /// A row loaded fresh for a save that offers no <c>upsert</c> link. Two state rules drop it (the TMS
    /// <c>TranslationAggregateLinkFactory</c>): the row has nothing to translate, which its status says
    /// (#1421), or it is removed. This is the API's own 422 for that case and keeps one copy of its sentence.
    /// Nothing is sent (#1588).
    /// </summary>
    public static ProblemDetails ReadOnlyRowRefusal(TranslationStatus status)
        => new()
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Extensions =
            {
                [ErrorCodeExtensionKey] = status is TranslationStatus.NothingToTranslate
                    ? CannotEditNothingToTranslateCode
                    : CannotEditRemovedCode
            }
        };

    /// <summary>The refusal of a row that takes no save at all, so saving the same text again cannot work.</summary>
    public static bool IsReadOnlyRowRefusal(ProblemDetails? problem)
        => problem is not null
           && ReadErrorCode(problem) is CannotEditRemovedCode or CannotEditNothingToTranslateCode;

    /// <summary>
    /// The save did not name the text the row shows (#1589), so the page has to show that text before the
    /// next press.
    /// </summary>
    public static bool IsStaleTextRefusal(ProblemDetails? problem)
        => problem is not null
           && ReadErrorCode(problem) is StaleTextCode or TextTagRequiredCode;

    /// <summary>The named proposal is no longer one the request may take (spec 0014).</summary>
    public static bool IsStaleProposalRefusal(ProblemDetails? problem)
        => problem is not null && ReadErrorCode(problem) == StaleProposalCode;

    /// <summary>The label of a catalog upload was refused, so the message belongs to its field.</summary>
    public static bool IsDatasetLabelRefusal(ProblemDetails? problem)
        => problem is not null
           && ReadErrorCode(problem) is DatasetLabelMissingCode or DatasetLabelTooLongCode;

    /// <summary>
    /// A stale refusal whose row could not be read again, so the page has no current text to show (#1589).
    /// </summary>
    public static ProblemDetails StaleTextNotRead()
        => FrontendAuthored(
            "Tekst tego wiersza zmienił się po otwarciu strony, ale nie udało się go wczytać. "
            + "Twój tekst został w polu. Kliknij „Zapisz”, aby spróbować jeszcze raz.",
            status: StatusCodes.Status412PreconditionFailed);

    /// <summary>
    /// For a problem read off the wire, so an API response with that field cannot pass its English
    /// through untranslated.
    /// </summary>
    public static void StripFrontendAuthoredMarker(ProblemDetails problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        problem.Extensions.Remove(FrontendAuthoredExtensionKey);
    }

    /// <summary>
    /// A failure the website made before the request left, so the API did nothing (#1587). A timeout or a
    /// broken answer is not one: the API may have done the work.
    /// </summary>
    internal static bool WasNeverSent(ProblemDetails problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return IsFrontendAuthored(problem)
               && problem.Extensions.TryGetValue(NeverSentExtensionKey, out object? marker)
               && marker is true;
    }

    /// <summary>
    /// A server error or a timeout can come after the commit. Only a failure the website knows never left (a
    /// connection that was never made) is known to have changed nothing.
    /// </summary>
    internal static bool IsOutcomeUnknown(ProblemDetails? problem)
        => problem?.Status is >= StatusCodes.Status500InternalServerError
           && !WasNeverSent(problem);

    private static bool IsFrontendAuthored(ProblemDetails problem)
        => problem.Extensions.TryGetValue(FrontendAuthoredExtensionKey, out object? marker)
           && marker is true;

    /// <summary>
    /// The same translation for a route that answers with a plain problem body instead of a page, such as
    /// a file download, whose failure the browser shows as it is.
    /// </summary>
    public static ProblemDetails Localize(
        ILoggerFactory loggerFactory,
        ProblemDetails? problem,
        string fallbackMessage,
        int fallbackStatus)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);

        ApiProblemView view = Describe(problem, fallbackMessage);
        ReportUnmappedErrorCode(loggerFactory.CreateLogger(nameof(ApiProblemCopy)), view, problem?.Status);

        ProblemDetails localized = new()
        {
            Title = view.Message,
            Detail = view.SecondaryMessage,
            Status = problem?.Status ?? fallbackStatus,
            Type = problem?.Type
        };

        if (view.TechnicalDetail is { } technicalDetail)
        {
            localized.Extensions[TechnicalDetailExtensionKey] = technicalDetail;
        }

        // The trace id links a support report to the API's log, so it is passed through.
        if (problem?.Extensions.TryGetValue(TraceIdExtensionKey, out object? traceId) is true)
        {
            localized.Extensions[TraceIdExtensionKey] = traceId;
        }

        return localized;
    }

    /// <summary>
    /// Logs an API error code that has no Polish text yet. Both renderers call it, so the gap is never
    /// silent (ADR-0044 §3).
    /// </summary>
    public static void ReportUnmappedErrorCode(ILogger logger, ApiProblemView view, int? status)
    {
        ArgumentNullException.ThrowIfNull(view);

        if (view.UnmappedErrorCode is { } unmappedErrorCode)
        {
            LogUnmappedErrorCode(logger, unmappedErrorCode, status);
        }
    }

    /// <summary>
    /// The <c>errorCode</c> arrives as a <see cref="JsonElement"/> when the problem was read off the
    /// wire, and as a plain <see cref="string"/> when it was built here.
    /// </summary>
    internal static string? ReadErrorCode(ProblemDetails problem)
    {
        if (!problem.Extensions.TryGetValue(ErrorCodeExtensionKey, out object? rawErrorCode))
        {
            return null;
        }

        string? errorCode = rawErrorCode switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null
        };

        return string.IsNullOrWhiteSpace(errorCode) ? null : errorCode;
    }

    /// <summary>
    /// The code and the API's own wording, whichever the problem carries, but only when they add
    /// something to the Polish copy.
    /// </summary>
    private static string? BuildTechnicalDetail(string? errorCode, ProblemDetails problem)
    {
        if (errorCode is not null && AddsNothingToThePolishCopy(errorCode))
        {
            return null;
        }

        return (errorCode, FirstNonBlank(problem.Detail, problem.Title)) switch
        {
            (not null, { } apiMessage) => $"{errorCode} — {apiMessage}",
            (not null, null) => errorCode,
            (null, { } apiMessage) => apiMessage,
            _ => null
        };
    }

    /// <summary>
    /// True when the code has copy here and its English carries no data that copy is missing (#703). An
    /// unmapped code is never hidden: the user sees only the generic sentence, so the code is what makes
    /// the failure reportable.
    /// </summary>
    private static bool AddsNothingToThePolishCopy(string errorCode)
        => PolishByErrorCode.ContainsKey(errorCode) && !CodesWhoseApiMessageCarriesData.Contains(errorCode);

    private static string? FirstNonBlank(params string?[] candidates)
        => Array.Find(candidates, candidate => !string.IsNullOrWhiteSpace(candidate));

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "API error code {ErrorCode} (status {StatusCode}) has no Polish copy; showed the status fallback.")]
    private static partial void LogUnmappedErrorCode(ILogger logger, string errorCode, int? statusCode);
}
