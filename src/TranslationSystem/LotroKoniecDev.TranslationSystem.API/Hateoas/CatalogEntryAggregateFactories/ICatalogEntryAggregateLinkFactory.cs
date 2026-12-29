using LotroKoniecDev.Hateoas.Abstractions;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.CatalogEntryAggregateFactories;

/// <summary>
/// The address of an entry is public, so every caller gets its links.
/// </summary>
internal interface ICatalogEntryAggregateLinkFactory
{
    /// <summary><c>self</c>.</summary>
    ValueTask<List<LinkDto>> CreateCatalogEntryLinksAsync(string kind, int did);

    /// <summary>
    /// On a membership of a translation: <c>catalog-entry</c>, the entry that uses its text.
    /// </summary>
    ValueTask<List<LinkDto>> CreateMembershipLinksAsync(string kind, int did);

    /// <summary><c>self</c> of the category list, with the kind the caller asked for.</summary>
    ValueTask<List<LinkDto>> CreateCategoryListLinksAsync(string? kind);
}
