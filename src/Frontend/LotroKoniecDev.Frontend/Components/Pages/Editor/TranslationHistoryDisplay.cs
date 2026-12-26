using LotroKoniecDev.Frontend.Infrastructure.Formatting;
using LotroKoniecDev.Frontend.Infrastructure.Hateoas;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>The Polish words of a row's history (#50, spec 0014).</summary>
internal static class TranslationHistoryDisplay
{
    /// <summary>
    /// The restore: the <c>approve</c> link on an approved proposal that is not live. On the waiting proposal
    /// and on the live one the same link is the approve form's.
    /// </summary>
    public static LinkDto? RestoreLink(TranslationHistoryEntryResponse entry) =>
        entry.Proposal is { Outcome: TranslationProposalOutcome.Approved, IsLive: false } proposal
            ? proposal.Links.FindLink(Rels.Approve)
            : null;

    public static string OutcomeLabel(TranslationProposalOutcome outcome) => outcome switch
    {
        TranslationProposalOutcome.Waiting => "Czeka na zatwierdzenie",
        TranslationProposalOutcome.Approved => "Zatwierdzona",
        TranslationProposalOutcome.Rejected => "Odrzucona",
        TranslationProposalOutcome.Replaced => "Zastąpiona",
        TranslationProposalOutcome.Withdrawn => "Wycofana",
        _ => "Nieznany stan"
    };

    public static string OutcomeBadgeClass(TranslationProposalOutcome outcome) => outcome switch
    {
        TranslationProposalOutcome.Waiting => "badge-info",
        TranslationProposalOutcome.Rejected => "badge-danger",
        _ => "badge-neutral"
    };

    /// <summary>
    /// A "Do ponownego sprawdzenia" row is out of the game file until someone approves it again (ADR-0047).
    /// </summary>
    public static string LiveLabel(TranslationStatus rowStatus) =>
        rowStatus is TranslationStatus.NeedsReview ? "Poza grą" : "W grze";

    public static string LiveBadgeClass(TranslationStatus rowStatus) =>
        rowStatus is TranslationStatus.NeedsReview ? "badge-danger" : "badge-success";

    /// <summary>Null for a plain save, which needs no line of its own.</summary>
    public static string? OriginLine(TranslationHistoryProposalResponse proposal) => proposal.Origin switch
    {
        TranslationProposalOrigin.Save => null,
        TranslationProposalOrigin.PatternSave => "Zapis wzorem dla grupy tekstów",
        TranslationProposalOrigin.AiDraft => "Szkic AI",
        TranslationProposalOrigin.IdenticalTextCopy => "Kopia z innego wiersza z tym samym tekstem angielskim",
        TranslationProposalOrigin.Backfill => "Tekst sprzed włączenia historii",
        TranslationProposalOrigin.OlderVersionPutBack => $"Przywrócona starsza wersja{FromTime(proposal)}",
        TranslationProposalOrigin.ApprovedAgain => $"Ponowne zatwierdzenie wersji{FromTime(proposal)} po zmianie tekstu angielskiego",
        _ => "Inne pochodzenie"
    };

    /// <summary>
    /// A restore and an approval again are not a save by the author at that time, so the line only says whose
    /// text it is.
    /// </summary>
    public static string AuthorLine(TranslationHistoryEntryResponse entry) =>
        entry.Proposal?.Origin is TranslationProposalOrigin.OlderVersionPutBack or TranslationProposalOrigin.ApprovedAgain
            ? $"Autor tekstu: {entry.Author.DisplayName}"
            : $"Zapisane przez: {entry.Author.DisplayName}";

    /// <summary>What became of the proposal, who decided it and when. Null while it waits.</summary>
    public static string? DecisionLine(TranslationHistoryProposalResponse proposal)
    {
        if (proposal.DecidedAt is not { } decidedAt)
        {
            return null;
        }

        string by = proposal.DecidedBy is { } decider ? $" przez: {decider.DisplayName}" : string.Empty;
        string when = TimeText(decidedAt, proposal);

        return (proposal.Origin, proposal.Outcome) switch
        {
            // The approval made this entry, so its time is the entry's own.
            (TranslationProposalOrigin.OlderVersionPutBack, _) => $"Przywrócone{by}",
            (TranslationProposalOrigin.ApprovedAgain, _) => $"Ponownie zatwierdzone{by}",
            (_, TranslationProposalOutcome.Approved) => $"Zatwierdzone{by}, {when}",
            (_, TranslationProposalOutcome.Rejected) => $"Odrzucone{by}, {when}",
            (_, TranslationProposalOutcome.Replaced) => $"Zastąpione nowszym zapisem, {when}",
            (_, TranslationProposalOutcome.Withdrawn) => $"Wycofane, {when}",
            _ => null
        };
    }

    /// <summary>The times of a backfilled proposal are only approximate (spec 0014 "Backfill").</summary>
    public static string TimeText(DateTimeOffset time, TranslationHistoryProposalResponse? proposal) =>
        proposal?.Origin is TranslationProposalOrigin.Backfill
            ? $"około {time.ToPolandTimeText()}"
            : time.ToPolandTimeText();

    private static string FromTime(TranslationHistoryProposalResponse proposal) =>
        proposal.CopiedFromCreatedAt is { } copiedFrom ? $" z {copiedFrom.ToPolandTimeText()}" : string.Empty;
}
