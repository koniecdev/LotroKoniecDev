using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Common;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// What the category list says about the asked query. The category field waits for it, and so does the list of a
/// query that names a category.
/// </summary>
/// <param name="Options">Only the asked category when the categories did not load.</param>
/// <param name="CheckedQuery">
/// The asked query without a category that the kind does not have, for example one left in the form after a change
/// of the kind. The asked query as it is when the categories did not load.
/// </param>
public sealed record CatalogCategories(IReadOnlyCollection<string> Options, CatalogListQuery CheckedQuery, bool Failed)
{
    public static CatalogCategories From(CatalogListQuery query, ApiResult<CollectionResponse<string>> loaded)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(loaded);

        if (loaded.IsFailure)
        {
            return new CatalogCategories(query.Category is { } asked ? [asked] : [], query, Failed: true);
        }

        IReadOnlyCollection<string> options = loaded.Value.Items;
        bool isOfAnotherKind = query.Category is { } category && !options.Contains(category);

        return new CatalogCategories(options, isOfAnotherKind ? query.WithoutCategory() : query, Failed: false);
    }
}
