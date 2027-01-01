using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using Microsoft.AspNetCore.Mvc;

namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// The sentences of a refused send-back (#1345), for the editor and for the send-back page. The shared sentences of
/// the same codes speak of an approve.
/// </summary>
internal static class TranslationRejectProblems
{
    private const string NothingSentBack = "Niczego nie odesłano.";

    /// <summary>The field was empty, so nothing was sent.</summary>
    public static ProblemDetails BlankReason() =>
        ApiProblemCopy.FrontendAuthored(
            $"Wpisz powód odesłania. {NothingSentBack}",
            status: StatusCodes.Status400BadRequest);

    /// <summary>The fresh row offers no send-back any more, so nothing was sent.</summary>
    public static ProblemDetails NotOffered() =>
        ApiProblemCopy.FrontendAuthored(
            $"W tym wierszu nie ma już tekstu, który możesz odesłać. {NothingSentBack}",
            status: StatusCodes.Status409Conflict);

    /// <summary>The same text was sent back before, with another reason. The first one stays (spec 0014).</summary>
    public static ProblemDetails AlreadySentBack() =>
        ApiProblemCopy.FrontendAuthored(
            "Ten tekst odesłano już wcześniej, z powodem, który widać poniżej. Twojego powodu nie zapisano.",
            status: StatusCodes.Status409Conflict);

    /// <summary>The list came without its <c>bulk-reject</c> link, so nothing was sent.</summary>
    public static ProblemDetails RoleLost() =>
        ApiProblemCopy.FrontendAuthored(
            "Serwer nie pozwala teraz temu kontu odsyłać tekstów. Zaloguj się ponownie i spróbuj jeszcze raz.",
            status: StatusCodes.Status403Forbidden);

    /// <summary>A refused send-back of one text. Any other refusal keeps the shared sentence.</summary>
    public static ProblemDetails? FromEditor(ProblemDetails? problem) =>
        ApiProblemCopy.IsStaleProposalRefusal(problem)
            ? ApiProblemCopy.FrontendAuthored(
                "Tego tekstu nie można już odesłać, bo zmienił się po wczytaniu strony.",
                "Poniżej widać aktualny stan wiersza.",
                StatusCodes.Status409Conflict)
            : FromEither(problem);

    /// <summary>A refused send-back of many texts, which changes none of them.</summary>
    public static ProblemDetails? FromBulk(ProblemDetails? problem) =>
        problem is not null && ApiProblemCopy.ReadErrorCode(problem) == ApiProblemCopy.ConcurrencyConflictCode
            ? ApiProblemCopy.FrontendAuthored(
                "Ktoś zmienił w tej chwili jeden z tekstów, więc niczego nie odesłano.",
                "Sprawdź teksty i kliknij „Odeślij z powodem” jeszcze raz.",
                StatusCodes.Status409Conflict)
            : FromEither(problem);

    private static ProblemDetails? FromEither(ProblemDetails? problem) =>
        problem is null
            ? null
            : ApiProblemCopy.ReadErrorCode(problem) switch
            {
                ApiProblemCopy.RejectionReasonMissingCode => BlankReason(),
                ApiProblemCopy.RejectionReasonTooLongCode => ApiProblemCopy.FrontendAuthored(
                    $"Powód odesłania może mieć najwyżej {TranslationRejectionLimits.MaxReasonLength} znaków. {NothingSentBack}",
                    status: StatusCodes.Status400BadRequest),
                _ => problem
            };
}
