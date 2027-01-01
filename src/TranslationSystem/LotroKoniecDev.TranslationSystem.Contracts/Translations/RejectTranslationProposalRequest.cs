namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The waiting proposal the reviewer saw and why it goes back to its author (spec 0014). A proposal that no
/// longer waits is a 409, except a repeat of the caller's own reject, which keeps the first reason.
/// </summary>
public sealed record RejectTranslationProposalRequest(Guid ProposalId, string Reason);
