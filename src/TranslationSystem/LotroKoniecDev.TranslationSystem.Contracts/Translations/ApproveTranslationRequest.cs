namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The proposal the reviewer saw and the row's <c>UpdatedAt</c> their page showed. A row that changed
/// since is a 409, except a repeat of the caller's own approve that already took effect (spec 0014).
/// </summary>
public sealed record ApproveTranslationRequest(Guid ProposalId, DateTimeOffset UpdatedAt);
