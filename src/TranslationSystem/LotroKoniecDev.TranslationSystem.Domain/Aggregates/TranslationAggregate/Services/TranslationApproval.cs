using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

/// <summary>
/// What an approve did. <see cref="TookEffectBefore"/> is a repeat of the caller's own approve that
/// already took effect, so nothing changed and nothing is saved (spec 0014, "Retries").
/// <see cref="AddedCopy"/> is the new approved proposal of an approval again, for the caller to insert.
/// </summary>
public sealed record TranslationApproval(bool TookEffectBefore, TranslationProposal? AddedCopy)
{
    public static TranslationApproval Repeat { get; } = new(true, null);
}
