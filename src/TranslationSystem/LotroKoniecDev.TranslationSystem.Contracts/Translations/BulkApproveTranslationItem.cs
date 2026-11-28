namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>One row of a <see cref="BulkApproveTranslationsRequest"/>.</summary>
public sealed record BulkApproveTranslationItem(Guid Id, Guid ProposalId, DateTimeOffset UpdatedAt);
