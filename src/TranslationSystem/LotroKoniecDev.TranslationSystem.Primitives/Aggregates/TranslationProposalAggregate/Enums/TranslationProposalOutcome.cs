namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;

/// <summary>
/// Set once: a proposal starts <see cref="Waiting"/> and moves to one of the other values for good
/// (spec 0014). Every value exists from #1384 on, for the same reason as the origin's (ADR-0073 §1).
/// </summary>
public enum TranslationProposalOutcome
{
    Unset,
    Waiting,
    Approved,
    Rejected,
    Replaced,
    Withdrawn
}
