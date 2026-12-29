using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// A text that is in the entry's own file and that the entry does not name. The members are properties, because
/// EF Core cannot filter on a positional record after a <c>Select</c>.
/// </summary>
internal sealed record CatalogEntryOtherTextRow
{
    public required CatalogEntryReadModel Entry { get; init; }

    public required TranslationReadModel Translation { get; init; }
}
