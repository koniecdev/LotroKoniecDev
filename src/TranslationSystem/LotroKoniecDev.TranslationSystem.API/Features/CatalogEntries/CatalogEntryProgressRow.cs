using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// An entry with its counters, from SQL. The members are properties, because EF Core cannot filter on a
/// positional record after a <c>Select</c>.
/// </summary>
internal sealed record CatalogEntryProgressRow
{
    public required CatalogEntryReadModel Entry { get; init; }

    public required int TotalSlots { get; init; }

    public required int Approved { get; init; }

    public required int Draft { get; init; }

    public required int NeedsReview { get; init; }

    public required int Untranslated { get; init; }

    public required int MissingSlots { get; init; }
}
