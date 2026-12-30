namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// Each item names the proposal the list showed for that row and the row's <c>UpdatedAt</c>, as a
/// single approve does (spec 0014). A row that can no longer be approved that way is skipped, not an
/// error (#322, see <see cref="BulkApproveTranslationsResponse"/>).
/// </summary>
public sealed record BulkApproveTranslationsRequest(IReadOnlyList<BulkApproveTranslationItem> Items)
{
    /// <summary>
    /// A client with more rows sends them in parts. Each part is one write, which a change of any of its rows in
    /// the same moment fails, so a bigger part would lose more (spec 0007).
    /// </summary>
    public const int MaxItems = 100;
}
