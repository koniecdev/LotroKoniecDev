using LotroKoniecDev.Frontend.Infrastructure.Errors;
using Microsoft.AspNetCore.Mvc;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// The sentences of a refused restore (#50). A restore goes through the approve endpoint, whose own sentences
/// ask the reviewer to approve the current text, which is not what they tried to do.
/// </summary>
internal static class TranslationRestoreProblems
{
    /// <summary>The row changed after the page was loaded, so the page's version list is out of date.</summary>
    public static ProblemDetails Stale() =>
        ApiProblemCopy.FrontendAuthored(
            "Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie przywrócono.",
            "Sprawdź aktualny tekst i historię, a potem spróbuj ponownie.",
            StatusCodes.Status409Conflict);

    /// <summary>The fresh history has this version, but offers no restore of it.</summary>
    public static ProblemDetails NotOffered() =>
        ApiProblemCopy.FrontendAuthored(
            "Tej wersji nie można teraz przywrócić.",
            "Ta próba niczego nie zmieniła. Poniżej widać aktualny stan wiersza.",
            StatusCodes.Status409Conflict);

    /// <summary>The restore's address comes only from the history, so nothing was sent.</summary>
    public static ProblemDetails HistoryUnavailable() =>
        ApiProblemCopy.FrontendAuthored(
            "Nie udało się wczytać historii tego wiersza, więc niczego nie przywrócono.",
            "Spróbuj ponownie za chwilę.",
            StatusCodes.Status503ServiceUnavailable);

    /// <summary>Any other refusal keeps the shared sentence.</summary>
    public static ProblemDetails? From(ProblemDetails? problem) =>
        problem is null
            ? null
            : ApiProblemCopy.ReadErrorCode(problem) switch
            {
                ApiProblemCopy.StaleProposalCode => Stale(),
                ApiProblemCopy.PlaceholderCountMismatchCode => ApiProblemCopy.FrontendAuthored(
                    "Tej wersji nie można przywrócić, bo ma inną liczbę znaczników <--DO_NOT_TOUCH!--> niż obecny tekst angielski.",
                    "Skopiuj jej tekst do pola tłumaczenia, popraw znaczniki i zapisz.",
                    StatusCodes.Status400BadRequest),
                ApiProblemCopy.CannotApproveRemovedCode => ApiProblemCopy.FrontendAuthored(
                    "Tej wersji nie można przywrócić, bo odpowiadający jej tekst został usunięty z gry.",
                    status: StatusCodes.Status422UnprocessableEntity),
                _ => problem
            };
}
