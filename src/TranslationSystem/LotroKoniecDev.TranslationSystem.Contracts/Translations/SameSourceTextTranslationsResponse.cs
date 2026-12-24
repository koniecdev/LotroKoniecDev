using LotroKoniecDev.Hateoas.Abstractions;

namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The other live rows whose English text is exactly the same as one row's (#1347). <see cref="Items"/>
/// holds at most a page of them, rows with Polish first; <see cref="TotalCount"/> counts them all.
/// <see cref="HasConflictingTranslations"/> covers the whole live group, the asked row included.
/// </summary>
/// <param name="FillableIdenticalCount">
/// The other live rows with no approved translation (empty rows and drafts) whose args match too, which the
/// <c>fill-identical</c> link can fill (#1587, #1648).
/// </param>
/// <param name="FillableWithOtherTextCount">
/// How many of them hold another text than the asked row's form shows. An empty row counts, unless the asked
/// row has no Polish either. At 0 a copy of the asked row's own text would write nothing (#1648).
/// </param>
public sealed record SameSourceTextTranslationsResponse(
    IReadOnlyCollection<SameSourceTextItemResponse> Items,
    int TotalCount,
    bool HasConflictingTranslations,
    int FillableIdenticalCount = 0,
    int FillableWithOtherTextCount = 0) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}
