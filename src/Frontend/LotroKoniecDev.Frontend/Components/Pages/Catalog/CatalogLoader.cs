using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The catalog page's calls to the TMS (spec 0008). A thin class, so a bUnit test can drive the page through a
/// substituted client.
/// </summary>
internal sealed class CatalogLoader
{
    private readonly IDiscoveryCache _discoveryCache;
    private readonly ITranslationSystemClient _client;

    public async Task<ApiResult<CollectionResponse<string>>> LoadCategoriesAsync(
        ListCatalogCategoriesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.CatalogCategories,
            cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<CollectionResponse<string>>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<CollectionResponse<string>>(
            QueryHelpers.AddQueryString(href.Value, request.ToQueryParameters()),
            cancellationToken);
    }

    public async Task<ApiResult<PaginationResponse<CatalogEntryListItemResponse>>> LoadEntriesAsync(
        ListCatalogEntriesRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ApiResult<string> href = await _discoveryCache.ResolveTranslationSystemHrefAsync(
            Rels.CatalogEntries,
            cancellationToken);
        if (href.IsFailure)
        {
            return ApiResult.Failure<PaginationResponse<CatalogEntryListItemResponse>>(href.ProblemDetails!);
        }

        return await _client.GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(
            QueryHelpers.AddQueryString(href.Value, request.ToQueryParameters()),
            cancellationToken);
    }

    public CatalogLoader(IDiscoveryCache discoveryCache, ITranslationSystemClient client)
    {
        _discoveryCache = discoveryCache;
        _client = client;
    }
}
