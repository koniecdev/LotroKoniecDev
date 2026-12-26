namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// One line of a row's history (#50, spec 0014). A client shows a <see cref="Kind"/> it does not know as a
/// plain line with <see cref="CreatedAt"/> and <see cref="Author"/>.
/// </summary>
/// <param name="Author">
/// Who wrote the text. For a restore and an approval again it is the author of the copied text, not the
/// person who acted at <paramref name="CreatedAt"/>.
/// </param>
public sealed record TranslationHistoryEntryResponse(
    string Kind,
    DateTimeOffset CreatedAt,
    TranslatorSummaryResponse Author)
{
    /// <summary>Set on every entry of the kind <see cref="TranslationHistoryEntryKinds.Proposal"/>.</summary>
    public TranslationHistoryProposalResponse? Proposal { get; init; }
}
