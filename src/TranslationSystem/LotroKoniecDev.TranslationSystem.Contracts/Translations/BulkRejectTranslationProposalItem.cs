namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>One row of a <see cref="BulkRejectTranslationProposalsRequest"/>, with its own reason.</summary>
public sealed record BulkRejectTranslationProposalItem(Guid TranslationId, Guid ProposalId, string Reason);
