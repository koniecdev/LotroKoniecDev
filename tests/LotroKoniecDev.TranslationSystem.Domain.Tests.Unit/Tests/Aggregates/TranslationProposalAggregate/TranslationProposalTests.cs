using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationProposalAggregate;

/// <summary>An outcome is set once (spec 0014): a decided proposal never changes again.</summary>
public sealed class TranslationProposalTests
{
    private static readonly DateTimeOffset Created = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Saved = new(2026, 6, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Decided = new(2026, 6, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MarkApproved_OnAnApprovedProposal_ShouldThrow()
    {
        // Arrange
        TranslationProposal proposal = WaitingProposal();
        proposal.MarkApproved(TranslatorId.Create(), Decided);

        // Act
        Action approveAgain = () => proposal.MarkApproved(TranslatorId.Create(), Decided.AddHours(1));

        // Assert
        approveAgain.ShouldThrow<InvalidOperationException>();
        proposal.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        proposal.DecidedAt.ShouldBe(Decided);
    }

    [Fact]
    public void MarkReplaced_OnAnApprovedProposal_ShouldThrow()
    {
        // Arrange
        TranslationProposal proposal = WaitingProposal();
        proposal.MarkApproved(TranslatorId.Create(), Decided);

        // Act
        Action replace = () => proposal.MarkReplaced(Decided.AddHours(1));

        // Assert
        replace.ShouldThrow<InvalidOperationException>();
        proposal.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
    }

    [Fact]
    public void MarkApproved_OnAReplacedProposal_ShouldThrow()
    {
        // Arrange
        TranslationProposal proposal = WaitingProposal();
        proposal.MarkReplaced(Decided);

        // Act
        Action approve = () => proposal.MarkApproved(TranslatorId.Create(), Decided.AddHours(1));

        // Assert
        approve.ShouldThrow<InvalidOperationException>();
        proposal.Outcome.ShouldBe(TranslationProposalOutcome.Replaced);
        proposal.DecidedById.ShouldBeNull();
    }

    private static TranslationProposal WaitingProposal()
    {
        Translation translation = Translation.CreateUntranslated(
            FragmentKey.Create(620756992, 1001).Value,
            TranslationSource.Create("Hello", null, null).Value,
            GameVersionId.Create(),
            Created).Value;

        return translation.Propose("Witaj", TranslatorId.Create(), TranslationProposalOrigin.Save, null, null, Saved).Value;
    }
}
