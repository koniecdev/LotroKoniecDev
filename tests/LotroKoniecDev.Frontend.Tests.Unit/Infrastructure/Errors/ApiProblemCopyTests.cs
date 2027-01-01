using System.Net;
using System.Text.Json;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Errors;

/// <summary>
/// ADR-0044: a problem from an API is looked up by its <c>errorCode</c> and its English never becomes the
/// message; a problem the Frontend wrote passes through unchanged.
/// </summary>
public sealed class ApiProblemCopyTests
{
    private const string PageFallback = "Nie udało się wczytać listy wersji gry.";

    [Fact]
    public void Describe_WhenThereIsNoProblem_UsesTheCallSiteFallback()
    {
        ApiProblemView view = ApiProblemCopy.Describe(null, PageFallback);

        view.Message.ShouldBe(PageFallback);
        view.SecondaryMessage.ShouldBeNull();
        view.TechnicalDetail.ShouldBeNull();
        view.UnmappedErrorCode.ShouldBeNull();
    }

    [Fact]
    public void Describe_ForAFrontendAuthoredProblem_KeepsBothPolishLines()
    {
        ProblemDetails problem = ApiProblemCopy.FrontendAuthored(
            "Hasła nie są zgodne",
            "Nowe hasło i jego powtórzenie muszą być identyczne.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe("Hasła nie są zgodne");
        view.SecondaryMessage.ShouldBe("Nowe hasło i jego powtórzenie muszą być identyczne.");
        view.TechnicalDetail.ShouldBeNull();
    }

    [Fact]
    public void Describe_ForAFrontendAuthoredProblemWithOnlyADetail_PromotesTheDetailToTheHeadline()
    {
        ProblemDetails problem = ApiProblemCopy.FrontendAuthored(
            title: "   ",
            detail: "Serwer nie odpowiedział w wyznaczonym czasie.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe("Serwer nie odpowiedział w wyznaczonym czasie.");
        view.SecondaryMessage.ShouldBeNull();
    }

    [Fact]
    public void Describe_ForAFrontendAuthoredProblemWithNoText_UsesTheCallSiteFallback()
    {
        ApiProblemView view = ApiProblemCopy.Describe(ApiProblemCopy.FrontendAuthored("  "), PageFallback);

        view.Message.ShouldBe(PageFallback);
        view.TechnicalDetail.ShouldBeNull();
    }

    [Theory]
    [InlineData("Unauthorized", 401, "Twoja sesja wygasła. Zaloguj się ponownie.")]
    [InlineData("Forbidden", 403, "Nie masz uprawnień do wykonania tej operacji.")]
    [InlineData("Not Found", 404, "Nie znaleziono żądanych danych.")]
    [InlineData("Method Not Allowed", 405, "Ta operacja nie jest dostępna dla tego zasobu.")]
    [InlineData("Unsupported Media Type", 415, "Serwer nie przyjmuje pliku w tym formacie.")]
    public void Describe_ForAStatusCodePagesProblemWithNoErrorCode_TranslatesInsteadOfPassingTheEnglishThrough(
        string apiReasonPhrase,
        int status,
        string expectedMessage)
    {
        // UseStatusCodePages writes a bare English phrase and no errorCode. Reading "no code" as "already
        // Polish" would print "Unauthorized" onto the page (#548).
        ProblemDetails problem = new() { Title = apiReasonPhrase, Status = status };

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe(expectedMessage);
        view.Message.ShouldNotContain(apiReasonPhrase);
        view.TechnicalDetail.ShouldBe(apiReasonPhrase);
    }

    [Fact]
    public void Describe_WhenAnApiBodyClaimsToBeFrontendAuthored_StillTranslatesIt()
    {
        // ParseProblemDetails strips the marker off anything read from the wire.
        ProblemDetails wireProblem = new()
        {
            Title = "Forbidden",
            Status = 403,
            Extensions = { [ApiProblemCopy.FrontendAuthoredExtensionKey] = true }
        };

        ApiProblemCopy.StripFrontendAuthoredMarker(wireProblem);
        ApiProblemView view = ApiProblemCopy.Describe(wireProblem, PageFallback);

        view.Message.ShouldBe("Nie masz uprawnień do wykonania tej operacji.");
    }

    [Fact]
    public async Task ParseProblemDetails_ForABodyClaimingTheFrontendMarker_StripsItAtTheHttpSeam()
    {
        HttpClient httpClient = new(StubHttpMessageHandler.RespondWith(
            HttpStatusCode.Forbidden,
            $$"""{ "title": "Forbidden", "status": 403, "{{ApiProblemCopy.FrontendAuthoredExtensionKey}}": true }"""))
        {
            BaseAddress = new Uri("https://localhost:5002/")
        };

        ApiResult result = await httpClient.DeleteApiResultAsync("api/v1/game-versions/1");
        ApiProblemView view = ApiProblemCopy.Describe(result.ProblemDetails, PageFallback);

        view.Message.ShouldBe("Nie masz uprawnień do wykonania tej operacji.");
    }

    [Theory]
    [InlineData("GameVersionEntity.LotroNotationVersion.AlreadyTaken", 422, "Taka wersja gry jest już zarejestrowana. Jeśli tamten wpis ma błędny numer, popraw go najpierw.")]
    [InlineData("GameVersionEntity.NotHigherThanEarlierVersions", 422, "Numer musi być wyższy niż numery wersji zarejestrowanych wcześniej. Jeśli któryś z nich jest błędny, popraw go najpierw.")]
    [InlineData("GameVersionEntity.NotLowerThanLaterVersions", 422, "Numer musi być niższy niż numery wersji zarejestrowanych później. Jeśli któryś z nich jest błędny, popraw go najpierw.")]
    [InlineData("GameVersionEntity.LotroNotationVersion.MoreSegmentsThanAllowed", 400, "Numer wersji gry może mieć najwyżej trzy człony, na przykład „47.1.1”.")]
    [InlineData("GameVersionEntity.LotroNotationVersion.InvalidFormat", 400, "Numer wersji gry musi składać się z liczb rozdzielonych kropkami, na przykład „48.0” albo „47.1.1”.")]
    [InlineData("GameVersionEntity.CannotDeleteReferencedVersion", 422, "Tej wersji gry nie można usunąć, bo są z nią powiązane tłumaczenia.")]
    [InlineData("GameVersionEntity.ProcessedCannotBeDeleted", 422, "Tej wersji gry nie można usunąć, bo zaimportowano już do niej teksty.")]
    [InlineData("TranslationEntity.CannotApproveWithoutTranslation", 422, "Nie można zatwierdzić pustego tłumaczenia — najpierw wpisz polski tekst.")]
    [InlineData("TranslationEntity.CannotEditNothingToTranslate", 422, "Tego wiersza nie można tłumaczyć — w tekście angielskim nie ma nic do przetłumaczenia.")]
    [InlineData("TranslationEntity.StaleProposal", 409, "Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono. Sprawdź aktualny tekst i zatwierdź go ponownie.")]
    [InlineData("TranslationEntity.CannotRejectRemoved", 422, "Tego tekstu nie można odesłać, bo został usunięty z gry.")]
    [InlineData("TranslationProposal.OwnProposal", 403, "To Twój własny tekst, więc musi go sprawdzić ktoś inny.")]
    [InlineData("TranslationProposalEntity.RejectionReason.NullOrEmpty", 400, "Wpisz powód odesłania.")]
    [InlineData("TranslationProposalEntity.RejectionReason.LongerThanAllowed", 400, "Powód odesłania może mieć najwyżej 1000 znaków.")]
    [InlineData("TranslationEntity.ChangedMeanwhile", 409, "Dane zostały w międzyczasie zmienione przez kogoś innego. Odśwież stronę i spróbuj ponownie.")]
    [InlineData("Translations.StaleText", 412, "Tekst tego wiersza zmienił się po otwarciu strony. Poniżej widać, co jest w nim teraz. Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.")]
    [InlineData("Translations.TextTagRequired", 428, "Nie wiadomo, czy tekst tego wiersza zmienił się po otwarciu strony. Poniżej widać, co jest w nim teraz. Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.")]
    [InlineData("Translations.Validation", 400, "Tłumaczenie nie może być puste i nie może przekraczać dozwolonej długości.")]
    [InlineData("TranslationEntity.TranslatedText.PlaceholderCountMismatch", 400, "Tłumaczenie musi mieć tyle samo znaczników <--DO_NOT_TOUCH!--> co tekst angielski. Popraw liczbę znaczników i zapisz ponownie.")]
    [InlineData("Translations.SaveBudgetExhausted", 429, "Wykorzystano limit zapisów tłumaczeń. Spróbuj ponownie później.")]
    [InlineData("Translations.OverwriteBudgetExhausted", 429, "Wykorzystano limit poprawek istniejących tłumaczeń. Spróbuj ponownie później. Teksty bez tłumaczenia możesz tłumaczyć dalej.")]
    [InlineData("Translations.UnknownSearchMatch", 400, "Nieznany sposób dopasowania wyszukiwania. Wybierz „Zawiera”, „Całe słowo” albo „Cały tekst”.")]
    [InlineData("CatalogEntries.UnknownProgress", 400, "Nieznany filtr postępu. Wybierz jeden z filtrów z listy.")]
    [InlineData("CatalogEntry.NotFound", 404, "Tego wpisu nie ma już w katalogu.")]
    [InlineData("CompanionDataset.Label.NullOrEmpty", 400, "Podaj etykietę danych.")]
    [InlineData("CompanionDataset.Label.LongerThanAllowed", 400, "Etykieta jest za długa. Może mieć najwyżej 100 znaków.")]
    [InlineData("CatalogImport.Validation", 400, "Podane dane importu katalogu są nieprawidłowe.")]
    [InlineData("CatalogImport.NotAZip", 422, "To nie jest plik zip albo zip jest uszkodzony. Katalog został bez zmian.")]
    [InlineData("CatalogImport.NoKnownFile", 422, "W zipie nie ma żadnego pliku, który import umie odczytać. Katalog został bez zmian.")]
    [InlineData("CatalogImport.SameFileTwice", 422, "Zip ma ten sam plik więcej niż raz, więc nie wiadomo, który odczytać. Katalog został bez zmian.")]
    [InlineData("CatalogImport.CategoryListMissing", 422, "W zipie brakuje listy kategorii. Katalog został bez zmian.")]
    [InlineData("CatalogImport.UnpackedTooLarge", 422, "Pliki z zipa są po rozpakowaniu za duże. Katalog został bez zmian.")]
    [InlineData("CatalogImport.DamagedFile", 422, "Jednego z plików nie da się rozpakować: zip jest uszkodzony, ma hasło albo nieznaną kompresję. Katalog został bez zmian.")]
    [InlineData("CatalogImport.ParseFailed", 422, "W plikach z zipa są błędy. Katalog został bez zmian.")]
    [InlineData("CatalogImport.NoEntries", 422, "Jeden z plików nie daje żadnych wpisów, więc import tylko usunąłby te, które mamy. Katalog został bez zmian.")]
    [InlineData("Auth.InvalidCurrentPassword", 400, "Aktualne hasło jest nieprawidłowe.")]
    [InlineData("Auth.PasswordFoundInBreaches", 400, "To hasło pojawiło się w wyciekach danych, wybierz inne.")]
    [InlineData("Auth.PasswordConfirmationThrottled", 429, "Zbyt wiele prób potwierdzenia hasła. Odczekaj kwadrans i spróbuj ponownie.")]
    [InlineData("Auth.RegistrationMailboxThrottled", 429, "Na tę skrzynkę pocztową było ostatnio zbyt wiele prób rejestracji. Odczekaj kwadrans i spróbuj ponownie.")]
    [InlineData("Auth.EmailChangeRecipientThrottled", 429, "Na tę skrzynkę pocztową wysłano niedawno zbyt wiele linków do zmiany adresu e-mail. Odczekaj kwadrans i spróbuj ponownie.")]
    [InlineData("Auth.DeletionScheduleThrottled", 429, "Usunięcie tego konta zaplanowano ostatnio zbyt wiele razy. Odczekaj godzinę i spróbuj ponownie.")]
    [InlineData("Auth.ReviewerRoleNotAllowed", 422, "Rolę Recenzent można nadać tylko kontu tłumacza, które nie jest kontem administratora i nie czeka na usunięcie.")]
    [InlineData("Auth.ReviewerRoleChangeFailed", 500, "Nie udało się zmienić roli Recenzent. Spróbuj ponownie.")]
    [InlineData("Auth.AccountListPageInvalid", 400, "Numer strony musi być równy 1 lub większy.")]
    [InlineData("GrantReviewerRole.Validation", 400, "Nie udało się rozpoznać konta, któremu ma zostać nadana rola.")]
    [InlineData("RemoveReviewerRole.Validation", 400, "Nie udało się rozpoznać konta, któremu ma zostać odebrana rola.")]
    [InlineData("GlossaryEntry.NotFound", 404, "Tego terminu nie ma już w glosariuszu.")]
    [InlineData("GlossaryEntry.AlreadyExists", 422, "Glosariusz ma już ten termin z tym samym polskim odpowiednikiem.")]
    [InlineData("GlossaryEntry.ChangedMeanwhile", 409, "Ktoś zmienił ten termin po otwarciu formularza. Otwórz go jeszcze raz, żeby zobaczyć obecną treść.")]
    [InlineData("GlossaryEntry.EnglishTerm.NullOrEmpty", 400, "Podaj termin angielski.")]
    [InlineData("GlossaryEntry.EnglishTerm.LongerThanAllowed", 400, "Termin angielski jest za długi. Może mieć najwyżej 100 znaków.")]
    [InlineData("GlossaryEntry.EnglishTerm.NoLetterOrDigit", 400, "Termin angielski musi mieć co najmniej jedną literę lub cyfrę.")]
    [InlineData("GlossaryEntry.PolishTerm.NullOrEmpty", 400, "Podaj uzgodniony polski odpowiednik.")]
    [InlineData("GlossaryEntry.PolishTerm.LongerThanAllowed", 400, "Polski odpowiednik jest za długi. Może mieć najwyżej 100 znaków.")]
    [InlineData("GlossaryEntry.PolishTerm.NoLetterOrDigit", 400, "Polski odpowiednik musi mieć co najmniej jedną literę lub cyfrę.")]
    [InlineData("GlossaryEntry.Note.Blank", 400, "Notatka nie może być pusta.")]
    [InlineData("GlossaryEntry.Note.LongerThanAllowed", 400, "Notatka jest za długa. Może mieć najwyżej 500 znaków.")]
    [InlineData("GlossaryEntry.OtherPolishForms.TooMany", 400, "Termin może mieć najwyżej 20 innych form.")]
    [InlineData("GlossaryEntry.OtherPolishForms.LongerThanAllowed", 400, "Jedna z innych form jest za długa. Forma może mieć najwyżej 100 znaków.")]
    [InlineData("GlossaryEntry.OtherPolishForms.NoLetterOrDigit", 400, "Każda inna forma musi mieć co najmniej jedną literę lub cyfrę.")]
    [InlineData("Glossary.Validation", 400, "Podane dane glosariusza są nieprawidłowe.")]
    [InlineData("Glossary.InvalidImportEntry", 400, "Plik ma termin, którego nie można dodać. Nie dodano żadnego terminu.")]
    [InlineData("Validation.FluentValidation", 400, "Formularz zawiera nieprawidłowe dane.")]
    [InlineData("Internal.UnhandledException", 500, "Wystąpił nieoczekiwany błąd serwera. Spróbuj ponownie za chwilę.")]
    public void Describe_WhenTheErrorCodeIsMapped_ShowsThePolishCopy(
        string errorCode,
        int status,
        string expectedMessage)
    {
        ProblemDetails problem = ApiProblem(errorCode, status, "Validation Error", "The English wording.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe(expectedMessage);
        view.UnmappedErrorCode.ShouldBeNull();
    }

    [Theory]
    [InlineData("Import.ParseFailed", "The upload has 3 unparseable line(s); first failure — line 42: unexpected pipe.")]
    [InlineData("Import.InvalidRow", "Row (620756992, 1001) is invalid: args_order must be NULL or dash-separated positions.")]
    [InlineData("Import.DuplicateFragmentKey", "The upload contains more than one row for fragment (620756992, 1001).")]
    [InlineData("Import.MassRemovalBlocked", "The upload would remove 812 of 1000 active row(s) (81%), exceeding the 30% safety threshold.")]
    [InlineData("Glossary.InvalidImportEntry", "Entry 2 ('Bounder'): The polishterm must hold a letter or a digit.")]
    [InlineData("CatalogImport.NoKnownFile", "The zip has none of the files the import can read: quests.xml, deeds.xml.")]
    [InlineData("CatalogImport.SameFileTwice", "The zip has quests.xml more than once, so it is not clear which one to read.")]
    [InlineData("CatalogImport.CategoryListMissing", "The zip has no complete list of the category names. Missing files: enums/QuestCategory.xml.")]
    [InlineData("CatalogImport.UnpackedTooLarge", "The files the import reads have more than 134217728 bytes when they are unpacked.")]
    [InlineData("CatalogImport.DamagedFile", "The zip is damaged, or it uses a password or an unknown compression: quests.xml cannot be unpacked.")]
    [InlineData("CatalogImport.ParseFailed", "The upload has at least 1 error(s), so nothing was imported. The first ones:\nquests.xml: Broken. (line 2)")]
    [InlineData("CatalogImport.NoEntries", "deeds.xml gives no entries, so the import would only delete the ones we have.")]
    public void Describe_WhenTheMappedCodesApiMessageCarriesData_KeepsItAsTechnicalDetailOnly(
        string errorCode,
        string apiMessage)
    {
        // Line numbers, row keys and removal counts live only in the API's message (ADR-0044 §4).
        ProblemDetails problem = ApiProblem(errorCode, 422, "Data Conflict", apiMessage);

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldNotContain(apiMessage);
        view.TechnicalDetail.ShouldBe($"{errorCode} — {apiMessage}");
        // Without this the theory would also pass for an unmapped code, which keeps its detail too.
        view.UnmappedErrorCode.ShouldBeNull();
    }

    [Theory]
    [InlineData("Auth.InvalidCurrentPassword", 400, "The current password is incorrect.")]
    [InlineData("Auth.PasswordFoundInBreaches", 400, "This password appears in known data breaches. Choose a different one.")]
    [InlineData("Translations.Validation", 400, "'Translated Text' must not be empty.")]
    [InlineData("GameVersionEntity.LotroNotationVersion.AlreadyTaken", 422, "The lotronotationversion value '48.0' is already taken.")]
    [InlineData("Import.EmptyUpload", 422, "The upload contains no translatable rows.")]
    [InlineData("Import.Validation", 400, "'File' must not be empty.")]
    [InlineData("CompanionDataset.Label.LongerThanAllowed", 400, "The label is longer than 100 characters.")]
    [InlineData("CatalogImport.NotAZip", 422, "The upload is not a zip file, or the zip is damaged.")]
    [InlineData("Internal.UnhandledException", 500, "An unexpected error occurred.")]
    public void Describe_WhenTheMappedCodesApiMessageOnlyRestatesThePolish_HidesTheTechnicalDetail(
        string errorCode,
        int status,
        string apiMessage)
    {
        // #703: the Polish sentence is the whole message unless the API's wording carries data.
        ProblemDetails problem = ApiProblem(errorCode, status, "Validation Error", apiMessage);

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.TechnicalDetail.ShouldBeNull();
    }

    [Fact]
    public void Describe_WhenADataCarryingCodeSendsNoDetail_FallsBackToTheApiTitleForTheTechnicalDetail()
    {
        ProblemDetails problem = ApiProblem("Import.ParseFailed", 422, "Data Conflict", detail: null);

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.TechnicalDetail.ShouldBe("Import.ParseFailed — Data Conflict");
    }

    [Fact]
    public void Describe_WhenADataCarryingCodeSendsNeitherTitleNorDetail_UsesTheBareCodeAsTechnicalDetail()
    {
        ProblemDetails problem = ApiProblem("Import.ParseFailed", 422, title: null, detail: null);

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.TechnicalDetail.ShouldBe("Import.ParseFailed");
    }

    [Theory]
    [InlineData(400, "Przesłane dane są nieprawidłowe.")]
    [InlineData(401, "Twoja sesja wygasła. Zaloguj się ponownie.")]
    [InlineData(403, "Nie masz uprawnień do wykonania tej operacji.")]
    [InlineData(404, "Nie znaleziono żądanych danych.")]
    [InlineData(422, "Operacja jest w konflikcie z aktualnym stanem danych.")]
    [InlineData(500, "Wystąpił nieoczekiwany błąd serwera. Spróbuj ponownie za chwilę.")]
    public void Describe_WhenTheErrorCodeIsUnmapped_DegradesToThePolishStatusCopyAndReportsTheCode(
        int status,
        string expectedMessage)
    {
        ProblemDetails problem = ApiProblem("Catalog.SomethingNobodyMappedYet", status, "Validation Error", "English.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe(expectedMessage);
        view.UnmappedErrorCode.ShouldBe("Catalog.SomethingNobodyMappedYet");
        view.TechnicalDetail.ShouldBe("Catalog.SomethingNobodyMappedYet — English.");
    }

    [Fact]
    public void Describe_WhenTheErrorCodeAndTheStatusAreBothUnmapped_UsesTheCallSiteFallback()
    {
        ProblemDetails problem = ApiProblem("Catalog.SomethingNobodyMappedYet", 418, "Error", "English.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe(PageFallback);
        view.UnmappedErrorCode.ShouldBe("Catalog.SomethingNobodyMappedYet");
    }

    [Fact]
    public void Describe_WhenTheErrorCodeIsUnmappedAndTheProblemCarriesNoStatus_UsesTheCallSiteFallback()
    {
        ProblemDetails problem = new()
        {
            Title = "Validation Error",
            Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = "Catalog.SomethingNobodyMappedYet" }
        };

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe(PageFallback);
        view.UnmappedErrorCode.ShouldBe("Catalog.SomethingNobodyMappedYet");
    }

    [Theory]
    [InlineData("TranslationEntity.CannotEditRemoved", true)]
    [InlineData("TranslationEntity.CannotEditNothingToTranslate", true)]
    [InlineData("TranslationEntity.ChangedMeanwhile", false)]
    [InlineData("Translations.SaveBudgetExhausted", false)]
    public void IsReadOnlyRowRefusal_ForASaveRefusal_IsTrueOnlyWhenTheRowTakesNoSave(string errorCode, bool expected)
    {
        ProblemDetails problem = new() { Status = 422, Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = errorCode } };

        ApiProblemCopy.IsReadOnlyRowRefusal(problem).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Translations.StaleText", true)]
    [InlineData("Translations.TextTagRequired", true)]
    [InlineData("TranslationEntity.ChangedMeanwhile", false)]
    [InlineData("Translations.SaveBudgetExhausted", false)]
    [InlineData(null, false)]
    public void IsStaleTextRefusal_IsTrueOnlyWhenTheSaveDidNotNameTheShownText(string? errorCode, bool expected)
    {
        ProblemDetails problem = new() { Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = errorCode } };

        ApiProblemCopy.IsStaleTextRefusal(problem).ShouldBe(expected);
        ApiProblemCopy.IsStaleTextRefusal(null).ShouldBeFalse();
    }

    [Theory]
    [InlineData("CompanionDataset.Label.NullOrEmpty", true)]
    [InlineData("CompanionDataset.Label.LongerThanAllowed", true)]
    [InlineData("CatalogImport.Validation", false)]
    [InlineData("CatalogImport.NotAZip", false)]
    [InlineData(null, false)]
    public void IsDatasetLabelRefusal_IsTrueOnlyForTheTwoCodesOfTheLabel(string? errorCode, bool expected)
    {
        ProblemDetails problem = new() { Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = errorCode } };

        ApiProblemCopy.IsDatasetLabelRefusal(problem).ShouldBe(expected);
        ApiProblemCopy.IsDatasetLabelRefusal(null).ShouldBeFalse();
    }

    [Fact]
    public void IsReadOnlyRowRefusal_WithNoProblemOrNoErrorCode_IsFalse()
    {
        ApiProblemCopy.IsReadOnlyRowRefusal(null).ShouldBeFalse();
        ApiProblemCopy.IsReadOnlyRowRefusal(ApiProblemCopy.StatusOnly(422)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Describe_WhenTheErrorCodeIsBlank_DegradesByStatusRatherThanShowingTheEnglish(string blankErrorCode)
    {
        ProblemDetails problem = new()
        {
            Title = "Service Unavailable",
            Status = 503,
            Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = blankErrorCode }
        };

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe("Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.");
        view.UnmappedErrorCode.ShouldBeNull();
    }

    [Fact]
    public void Describe_WhenTheErrorCodeIsNotAString_DegradesByStatusRatherThanShowingTheEnglish()
    {
        ProblemDetails problem = new()
        {
            Title = "Service Unavailable",
            Status = 503,
            Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = 42 }
        };

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe("Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.");
        view.UnmappedErrorCode.ShouldBeNull();
    }

    [Theory]
    [InlineData(500, "Wystąpił nieoczekiwany błąd serwera. Spróbuj ponownie za chwilę.")]
    [InlineData(502, "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.")]
    [InlineData(503, "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.")]
    [InlineData(504, "Serwer nie odpowiedział w wyznaczonym czasie. Spróbuj ponownie.")]
    [InlineData(401, "Twoja sesja wygasła. Zaloguj się ponownie.")]
    public void Describe_ForAStatusOnlyProblem_ShowsTheStatusCopy(int status, string expectedCopy)
    {
        // A stopped upstream's proxy body leaves nothing to translate (#637).
        ApiProblemView view = ApiProblemCopy.Describe(ApiProblemCopy.StatusOnly(status), PageFallback);

        view.Message.ShouldBe(expectedCopy);
        view.TechnicalDetail.ShouldBeNull();
        view.SecondaryMessage.ShouldBeNull();
    }

    [Theory]
    [InlineData(501)]
    [InlineData(418)]
    public void Describe_ForAStatusOnlyProblemWhoseStatusHasNoCopy_FallsBackToTheCallSiteSentence(int status)
    {
        ApiProblemCopy.Describe(ApiProblemCopy.StatusOnly(status), PageFallback).Message.ShouldBe(PageFallback);
    }

    [Fact]
    public void Describe_ForAnEmptyProblemBodyOffTheWire_ConvergesOnTheSameCopyAsTheStatusOnlySynthesis()
    {
        // "{}" parses, so it takes the other branch of ParseProblemDetails, and must read the same.
        ProblemDetails parsedFromEmptyObject = new() { Status = 502 };

        ApiProblemCopy.Describe(parsedFromEmptyObject, PageFallback).Message
            .ShouldBe(ApiProblemCopy.Describe(ApiProblemCopy.StatusOnly(502), PageFallback).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Describe_WhenTheCallSiteFallbackIsBlank_FloorsOnTheGenericMessage(string blankFallback)
    {
        // No call site can render an empty red box.
        ApiProblemCopy.Describe(null, blankFallback).Message.ShouldBe(ApiProblemCopy.GenericMessage);
        ApiProblemCopy.Describe(ApiProblemCopy.FrontendAuthored("  "), blankFallback).Message
            .ShouldBe(ApiProblemCopy.GenericMessage);
        ApiProblemCopy.Describe(ApiProblem("Catalog.Unmapped", 418, "Error", "English."), blankFallback).Message
            .ShouldBe(ApiProblemCopy.GenericMessage);
    }

    [Fact]
    public void Describe_WhenTheErrorCodeArrivesAsAJsonElement_StillResolvesTheCopy()
    {
        // Off the wire, unknown members land in Extensions as JsonElement, not string.
        JsonElement wireErrorCode = JsonSerializer.Deserialize<JsonElement>("\"Auth.UserAlreadyExistsByEmail\"");
        ProblemDetails problem = new()
        {
            Title = "Data Conflict",
            Detail = "A user with this email address already exists.",
            Status = 422,
            Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = wireErrorCode }
        };

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe("Konto z tym adresem e-mail już istnieje.");
        view.UnmappedErrorCode.ShouldBeNull();
    }

    [Fact]
    public async Task Describe_OnAProblemParsedFromARealApiResponse_ShowsThePolishCopy()
    {
        // The body ErrorExtensions.ToProblemDetails writes for a rejected save.
        const string apiResponseBody = """
            {
              "type": "https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/400",
              "title": "Validation Error",
              "status": 400,
              "detail": "'Translated Text' must not be empty.",
              "errorCode": "Translations.Validation"
            }
            """;
        HttpClient httpClient = new(StubHttpMessageHandler.RespondWith(HttpStatusCode.BadRequest, apiResponseBody))
        {
            BaseAddress = new Uri("https://localhost:5002/")
        };

        ApiResult result = await httpClient.PutApiResultAsync("api/v1/translations/620756992/1001", new { });
        ApiProblemView view = ApiProblemCopy.Describe(result.ProblemDetails, "Nie udało się zapisać tłumaczenia.");

        result.IsFailure.ShouldBeTrue();
        view.Message.ShouldBe("Tłumaczenie nie może być puste i nie może przekraczać dozwolonej długości.");
        view.TechnicalDetail.ShouldBeNull();
    }

    [Fact]
    public void Localize_ForAnUnmappedErrorCode_LogsTheGapAndKeepsTheTraceIdAndType()
    {
        // The download routes have no component, so the gap must be logged here (ADR-0044 §3).
        ProblemDetails problem = ApiProblem("Catalog.SomethingNobodyMappedYet", 403, "Forbidden", "Not your row.");
        problem.Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4";
        problem.Extensions[ApiProblemCopy.TraceIdExtensionKey] = "00-abc-def-01";
        CapturingLoggerProvider loggerProvider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(loggerProvider));

        ProblemDetails localized = ApiProblemCopy.Localize(loggerFactory, problem, PageFallback, 502);

        localized.Title.ShouldBe("Nie masz uprawnień do wykonania tej operacji.");
        localized.Status.ShouldBe(403);
        localized.Type.ShouldBe("https://tools.ietf.org/html/rfc9110#section-15.5.4");
        localized.Extensions[ApiProblemCopy.TraceIdExtensionKey].ShouldBe("00-abc-def-01");
        loggerProvider.Entries.ShouldContain(entry =>
            entry.Level == LogLevel.Warning && entry.Message.Contains("Catalog.SomethingNobodyMappedYet"));
    }

    [Fact]
    public void Localize_ForAMappedErrorCode_LogsNothing()
    {
        CapturingLoggerProvider loggerProvider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(loggerProvider));

        ApiProblemCopy.Localize(
            loggerFactory,
            ApiProblem("TranslationFiles.NotFound", 404, "Not Found", "No translation file yet."),
            PageFallback,
            502);

        loggerProvider.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void Localize_ForAMappedErrorCode_DropsTheEnglishButKeepsTheTraceId()
    {
        // With the English removed (#703), the trace id is all that links a report to the server log.
        ProblemDetails problem = ApiProblem("TranslationFiles.NotFound", 404, "Not Found", "No translation file yet.");
        problem.Extensions[ApiProblemCopy.TraceIdExtensionKey] = "00-abc-def-01";
        ProblemDetails localized = ApiProblemCopy.Localize(
            NullLoggerFactory.Instance, problem, PageFallback, 502);

        localized.Extensions.ShouldNotContainKey(ApiProblemCopy.TechnicalDetailExtensionKey);
        localized.Extensions[ApiProblemCopy.TraceIdExtensionKey].ShouldBe("00-abc-def-01");
    }

    [Fact]
    public void Describe_WhenTheCodeDiffersOnlyByCase_TreatsItAsUnmappedRatherThanHidingTheEnglish()
    {
        // Lookups are Ordinal, so a mis-cased code is unknown and must keep its detail.
        ProblemDetails problem = ApiProblem("import.parsefailed", 422, "Data Conflict", "Line 42 is bad.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.UnmappedErrorCode.ShouldBe("import.parsefailed");
        view.TechnicalDetail.ShouldBe("import.parsefailed — Line 42 is bad.");
    }

    [Fact]
    public void Describe_WhenADataCarryingCodeSendsOnlyBlankText_UsesTheBareCodeAsTechnicalDetail()
    {
        ProblemDetails problem = ApiProblem("Import.ParseFailed", 422, "   ", "  ");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.TechnicalDetail.ShouldBe("Import.ParseFailed");
    }

    [Theory]
    [InlineData("ChangePassword.Validation", "Password must contain at least one special character.")]
    [InlineData("ChangePassword.Validation", "Password must not exceed 128 characters.")]
    [InlineData("ResetPassword.Validation", "Password must contain at least one special character.")]
    [InlineData("RegisterUser.Validation", "Password must contain at least one special character.")]
    [InlineData("Auth.PasswordChangeFailed", "Passwords must have at least one non alphanumeric character.")]
    [InlineData("Auth.PasswordResetFailed", "Passwords must have at least one digit ('0'-'9').")]
    [InlineData("Auth.RegistrationFailed", "Passwords must have at least one uppercase ('A'-'Z').")]
    public void Describe_ForACodeThatRejectsAPassword_NamesEveryRuleInPolish(string errorCode, string apiMessage)
    {
        // The English is hidden (#703), so the Polish must name every rule, both length bounds included.
        ProblemDetails problem = ApiProblem(errorCode, 400, "Validation Error", apiMessage);

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldContain("od 8 do 128 znaków");
        view.Message.ShouldContain("mała i wielka litera");
        view.Message.ShouldContain("cyfra");
        view.Message.ShouldContain("znak specjalny");
    }

    [Theory]
    [InlineData("Auth.EmailChangeSameAddress", 400, "Podany adres e-mail jest taki sam jak obecny.")]
    [InlineData("Auth.InvalidEmailChangeToken", 400, "Link zmieniający adres e-mail jest nieprawidłowy lub wygasł. Poproś o nowy.")]
    [InlineData("Auth.EmailChangeFailed", 500, "Nie udało się zmienić adresu e-mail. Spróbuj ponownie później.")]
    [InlineData("RequestEmailChange.Validation", 400, "Podany adres e-mail jest nieprawidłowy.")]
    public void Describe_ForAnEmailChangeCode_ShowsThePolishCopyInsteadOfDegrading(
        string errorCode,
        int status,
        string expectedMessage)
    {
        // With the drawer hidden (#703), these e-mail change codes must have copy.
        ProblemDetails problem = ApiProblem(errorCode, status, "Validation Error", "English.");

        ApiProblemView view = ApiProblemCopy.Describe(problem, PageFallback);

        view.Message.ShouldBe(expectedMessage);
        view.UnmappedErrorCode.ShouldBeNull();
    }

    private static ProblemDetails ApiProblem(string errorCode, int status, string? title, string? detail)
        => new()
        {
            Title = title,
            Detail = detail,
            Status = status,
            Extensions = { [ApiProblemCopy.ErrorCodeExtensionKey] = errorCode }
        };
}
