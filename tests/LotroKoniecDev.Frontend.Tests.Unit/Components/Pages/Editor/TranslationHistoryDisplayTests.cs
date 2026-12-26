using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>
/// The badge colours of the history and its words for a value the page does not know (#50). The other words are
/// checked in <see cref="TranslationHistoryPanelTests"/>.
/// </summary>
public sealed class TranslationHistoryDisplayTests
{
    [Theory]
    [InlineData(TranslationProposalOutcome.Waiting, "badge-info")]
    [InlineData(TranslationProposalOutcome.Approved, "badge-neutral")]
    [InlineData(TranslationProposalOutcome.Rejected, "badge-danger")]
    [InlineData(TranslationProposalOutcome.Replaced, "badge-neutral")]
    [InlineData(TranslationProposalOutcome.Withdrawn, "badge-neutral")]
    [InlineData(TranslationProposalOutcome.Unset, "badge-neutral")]
    public void OutcomeBadgeClass_ForEveryOutcome_ReturnsItsColour(TranslationProposalOutcome outcome, string expected)
    {
        TranslationHistoryDisplay.OutcomeBadgeClass(outcome).ShouldBe(expected);
    }

    [Theory]
    [InlineData(TranslationStatus.Approved, "badge-success")]
    [InlineData(TranslationStatus.NeedsReview, "badge-danger")]
    public void LiveBadgeClass_ForATextInTheGameAndOneOutOfIt_ReturnsItsColour(TranslationStatus rowStatus, string expected)
    {
        TranslationHistoryDisplay.LiveBadgeClass(rowStatus).ShouldBe(expected);
    }

    [Fact]
    public void OutcomeLabel_ForAnUnsetOutcome_SaysTheStateIsUnknown()
    {
        TranslationHistoryDisplay.OutcomeLabel(TranslationProposalOutcome.Unset).ShouldBe("Nieznany stan");
    }

    [Fact]
    public void OriginLine_ForAnUnsetOrigin_SaysItCameFromSomewhereElse()
    {
        TranslationHistoryProposalResponse proposal = new(
            TranslationProposalId.Create(),
            "Tekst",
            TranslationProposalOrigin.Unset,
            CopiedFromProposalId: null,
            CopiedFromCreatedAt: null,
            TranslationProposalOutcome.Waiting,
            DecidedBy: null,
            DecidedAt: null,
            IsLive: false);

        TranslationHistoryDisplay.OriginLine(proposal).ShouldBe("Inne pochodzenie");
    }
}
