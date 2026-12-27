namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The answer of the copy into identical rows (#1587). <see cref="TranslationSaved"/> is <c>false</c> when
/// the row already had this text, so only the other rows were written.
/// </summary>
/// <param name="FilledCount">
/// The other rows that got the text: empty rows and drafts with the same English (#1648). A draft that
/// already had it is not counted.
/// </param>
public sealed record FillIdenticalTranslationsResponse(
    TranslationDetailResponse Translation,
    int FilledCount,
    bool TranslationSaved);
