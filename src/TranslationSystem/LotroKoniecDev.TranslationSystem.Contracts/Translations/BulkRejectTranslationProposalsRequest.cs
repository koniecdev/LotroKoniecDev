namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// Each item names the waiting proposal the page showed for that row and why it goes back (spec 0014). One
/// missing or too long reason refuses the whole request. A row whose text can no longer be sent back is skipped,
/// not an error (see <see cref="BulkRejectTranslationProposalsResponse"/>).
/// </summary>
public sealed record BulkRejectTranslationProposalsRequest(IReadOnlyList<BulkRejectTranslationProposalItem> Items)
{
    /// <summary>The same limit as a bulk approve, for the same reason: each request is one write.</summary>
    public const int MaxItems = BulkApproveTranslationsRequest.MaxItems;
}
